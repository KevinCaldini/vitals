using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Threading;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

namespace Vitals
{
    // Lê o hardware numa thread própria e publica "Snapshots" prontos para a tela.
    public sealed class HardwareService : IDisposable
    {
        static readonly CultureInfo Br = new CultureInfo("pt-BR");

        public event Action<Snapshot> Updated;
        public bool Fast { get; set; } // painel aberto: atualiza a cada 1 s
        public bool IsElevated { get; }
        public bool HasPawnIo { get; }

        Thread _thread;
        volatile bool _running;
        readonly AutoResetEvent _wake = new AutoResetEvent(false);
        Computer _computer;

        // informações que quase não mudam (lidas de tempos em tempos)
        List<DiskStatic> _disks = new List<DiskStatic>();
        DateTime _disksReadAt = DateTime.MinValue;
        RamStatic _ram;
        string _boardName;
        double? _cpuTjMax;
        readonly NetSpeed _net = new NetSpeed();
        double? _batDesigned, _batFull; int? _batCycles;
        DateTime _batReadAt = DateTime.MinValue;

        sealed class DiskStatic
        {
            public string Number, Name;
            public int MediaType, BusType;
            public ulong Size;
            public List<char> Letters = new List<char>();
        }

        sealed class RamStatic
        {
            public string Model;
            public string Speed;
            public string Modules;
        }

        public HardwareService(bool elevated)
        {
            IsElevated = elevated;
            HasPawnIo = CheckPawnIo();
        }

        public void Start()
        {
            _running = true;
            _thread = new Thread(Loop) { IsBackground = true, Name = "Vitals.Hardware", Priority = ThreadPriority.BelowNormal };
            _thread.Start();
        }

        public void Poke() => _wake.Set();

        void Loop()
        {
            try
            {
                _computer = new Computer
                {
                    IsCpuEnabled = true,
                    IsGpuEnabled = true,
                    IsMemoryEnabled = true,
                    IsMotherboardEnabled = true,
                    IsStorageEnabled = true,
                };
                _computer.Open();
            }
            catch { }

            try { _ram = ReadRamStatic(); } catch { _ram = new RamStatic(); }
            try
            {
                var man = ReadWmiString("Win32_BaseBoard", "Manufacturer") ?? "";
                var prod = ReadWmiString("Win32_BaseBoard", "Product") ?? "";
                man = man.Replace("ASUSTeK COMPUTER INC.", "ASUS").Replace("Micro-Star International Co., Ltd.", "MSI")
                         .Replace("Gigabyte Technology Co., Ltd.", "Gigabyte").Replace("ASRock", "ASRock");
                if (prod.StartsWith(man, StringComparison.OrdinalIgnoreCase)) man = "";
                _boardName = (man + " " + prod).Trim();
            }
            catch { }

            while (_running)
            {
                try
                {
                    var snap = Read();
                    Updated?.Invoke(snap);
                }
                catch { }
                _wake.WaitOne(Fast ? 1000 : 4000);
            }
        }

        Snapshot Read()
        {
            if (_computer != null)
            {
                foreach (var hw in _computer.Hardware) UpdateAll(hw);
            }
            if ((DateTime.Now - _disksReadAt).TotalSeconds > 60)
            {
                try { _disks = ReadDisks(); } catch { }
                _disksReadAt = DateTime.Now;
            }

            var snap = new Snapshot();
            var hws = _computer?.Hardware?.ToList() ?? new List<IHardware>();

            // ---------- Processador ----------
            var cpu = hws.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
            double? cpuTemp = null, cpuLoad = null, cpuClock = null, cpuPower = null;
            if (cpu != null)
            {
                var all = AllSensors(cpu).ToList();
                var temps = all.Where(s => s.SensorType == SensorType.Temperature && s.Value.HasValue && s.Value > 0 && s.Value < 150).ToList();
                cpuTemp = Pick(temps, "CPU Package", "Core (Tctl/Tdie)", "Core (Tctl)", "Tdie", "Core Average", "Core Max")
                          ?? (temps.Count > 0 ? temps.Max(s => (double)s.Value.Value) : (double?)null);
                cpuLoad = Pick(all.Where(s => s.SensorType == SensorType.Load).ToList(), "CPU Total");
                // limite real: processadores Intel informam a "distância até o TjMax" (temperatura máxima de fábrica)
                var dist = all.FirstOrDefault(x => x.SensorType == SensorType.Temperature && x.Name.EndsWith("Distance to TjMax") && x.Value.HasValue);
                if (dist != null)
                {
                    var core = all.FirstOrDefault(x => x.SensorType == SensorType.Temperature && x.Name == dist.Name.Replace(" Distance to TjMax", "") && x.Value.HasValue);
                    if (core != null) { _cpuTjMax = Math.Round(core.Value.Value + dist.Value.Value); }
                }
                var powers = all.Where(s => s.SensorType == SensorType.Power && s.Value.HasValue && s.Value > 0 && s.Value < 1000).ToList();
                cpuPower = Pick(powers, "CPU Package", "Package", "CPU Cores");
                var clocks = all.Where(s => s.SensorType == SensorType.Clock && s.Name.Contains("Core") && !s.Name.Contains("Bus") && s.Value > 0).ToList();
                if (clocks.Count > 0) cpuClock = clocks.Average(s => (double)s.Value.Value);
            }
            double? cpuFan = null;
            string cpuFanName = null;
            var board = hws.FirstOrDefault(h => h.HardwareType == HardwareType.Motherboard);
            if (board != null)
            {
                var fans = AllSensors(board).Where(s => s.SensorType == SensorType.Fan && s.Value.HasValue && s.Value > 0).ToList();
                var f = fans.FirstOrDefault(s => s.Name.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0) ?? fans.FirstOrDefault();
                if (f != null) { cpuFan = f.Value; cpuFanName = f.Name; }
            }
            var cpuItem = new ItemData
            {
                Key = "cpu",
                Icon = "cpu",
                HasDetail = true,
                Title = "Processador",
                Model = CleanCpuName(cpu?.Name ?? ReadWmiString("Win32_Processor", "Name") ?? "Processador"),
                BarLabel = "Uso",
                BarValue = cpuLoad.HasValue ? Pct(cpuLoad.Value) : "—",
                BarPercent = cpuLoad ?? 0,
            };
            cpuItem.Stats.Add(new StatData("Temperatura", Temp(cpuTemp), TempLevel(cpuTemp, 80, 90)));
            cpuItem.Stats.Add(new StatData("Fan", cpuFan.HasValue ? Rpm(cpuFan.Value) : "—"));
            cpuItem.Stats.Add(new StatData("Clock", cpuClock.HasValue ? (cpuClock.Value / 1000.0).ToString("0.0", Br) + " GHz" : "—"));
            snap.Items.Add(cpuItem);

            // ---------- Placa-mãe ----------
            if (board != null || !string.IsNullOrEmpty(_boardName))
            {
                var boardItem = new ItemData
                {
                    Key = "board",
                    Icon = "board",
                    Title = "Placa-mãe",
                    Model = !string.IsNullOrWhiteSpace(_boardName) ? _boardName : board?.Name ?? "",
                };
                if (board != null)
                {
                    var all = AllSensors(board).ToList();
                    var temps = all.Where(s => s.SensorType == SensorType.Temperature && s.Value.HasValue && s.Value > 5 && s.Value < 115).ToList();
                    var shown = new HashSet<ISensor>();
                    void AddTemp(string label, params string[] keys)
                    {
                        var t = temps.FirstOrDefault(s => !shown.Contains(s) && keys.Any(k => s.Name.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0));
                        if (t == null) return;
                        shown.Add(t);
                        boardItem.Stats.Add(new StatData(label, Temp(t.Value), TempLevel(t.Value, 70, 85)));
                    }
                    AddTemp("Chipset", "Chipset", "PCH");
                    AddTemp("Sistema", "System", "Motherboard", "Mainboard");
                    AddTemp("VRM", "VRM", "MOS");
                    // sensores sem nome (Temperature #1...) só se nada acima apareceu
                    if (boardItem.Stats.Count == 0)
                    {
                        foreach (var t in temps.Where(s => s.Name.StartsWith("Temperature", StringComparison.OrdinalIgnoreCase)).Take(3))
                            boardItem.Stats.Add(new StatData("Sensor " + t.Name.Replace("Temperature", "").Replace("#", "").Trim(), Temp(t.Value), TempLevel(t.Value, 70, 85)));
                    }
                    var fans = all.Where(s => s.SensorType == SensorType.Fan && s.Value.HasValue && s.Value > 0).Take(6).ToList();
                    foreach (var f in fans)
                    {
                        string n = f.Name.Replace("#", "").Trim();
                        if (n.StartsWith("Fan ", StringComparison.OrdinalIgnoreCase)) n = "Fan " + n.Substring(4).Trim();
                        else if (n.Equals("CPU Fan", StringComparison.OrdinalIgnoreCase)) n = "Fan CPU";
                        else if (n.StartsWith("System Fan", StringComparison.OrdinalIgnoreCase)) n = "Fan sistema " + n.Substring(10).Trim();
                        boardItem.Stats.Add(new StatData(n.Trim(), Rpm(f.Value.Value)));
                    }
                }
                if (boardItem.Stats.Count == 0)
                    boardItem.Stats.Add(new StatData("Sensores", IsElevated && HasPawnIo ? "Não informados" : "Indisponíveis"));
                snap.Items.Add(boardItem);
            }

            // ---------- Memória RAM ----------
            var ms = new Native.MEMORYSTATUSEX();
            Native.GlobalMemoryStatusEx(ms);
            double total = ms.ullTotalPhys, used = ms.ullTotalPhys - ms.ullAvailPhys;
            double ramPct = total > 0 ? used / total * 100 : 0;
            var ramItem = new ItemData
            {
                Key = "ram",
                Icon = "ram",
                HasDetail = true,
                Title = "Memória RAM",
                Model = string.IsNullOrWhiteSpace(_ram?.Model) ? "" : _ram.Model,
                BarLabel = "Em uso · " + Pct(ramPct),
                BarValue = Size(used) + " de " + Size(total),
                BarPercent = ramPct,
            };
            ramItem.Stats.Add(new StatData("Livre", Size(ms.ullAvailPhys)));
            ramItem.Stats.Add(new StatData("Velocidade", string.IsNullOrEmpty(_ram?.Speed) ? "—" : _ram.Speed));
            ramItem.Stats.Add(new StatData("Módulos", string.IsNullOrEmpty(_ram?.Modules) ? "—" : _ram.Modules));
            snap.Items.Add(ramItem);

            // ---------- Placa de vídeo ----------
            var gpu = hws.FirstOrDefault(h => h.HardwareType == HardwareType.GpuNvidia)
                   ?? hws.FirstOrDefault(h => h.HardwareType == HardwareType.GpuAmd)
                   ?? hws.FirstOrDefault(h => h.HardwareType == HardwareType.GpuIntel);
            double? gpuTemp = null, gpuLoad = null, gpuPower = null, gpuClock = null;
            if (gpu != null)
            {
                var all = AllSensors(gpu).ToList();
                var temps = all.Where(s => s.SensorType == SensorType.Temperature && s.Value > 0).ToList();
                gpuTemp = Pick(temps, "GPU Core") ?? temps.FirstOrDefault()?.Value;
                gpuLoad = Pick(all.Where(s => s.SensorType == SensorType.Load).ToList(), "GPU Core", "D3D 3D");
                gpuClock = Pick(all.Where(s => s.SensorType == SensorType.Clock && s.Value > 0).ToList(), "GPU Core");
                var gpow = all.Where(s => s.SensorType == SensorType.Power && s.Value.HasValue && s.Value > 0 && s.Value < 1500).ToList();
                gpuPower = Pick(gpow, "GPU Package", "GPU Power", "GPU Board Power", "GPU PPT", "GPU Total") ?? (gpow.Count > 0 ? gpow.Max(x => (double)x.Value.Value) : (double?)null);
                string fan = "—";
                var rpm = all.FirstOrDefault(s => s.SensorType == SensorType.Fan && s.Value.HasValue);
                var ctl = all.FirstOrDefault(s => s.SensorType == SensorType.Control && s.Value.HasValue);
                if (rpm != null && rpm.Value > 0) fan = Rpm(rpm.Value.Value);
                else if (ctl != null) fan = Pct(ctl.Value.Value);
                else if (rpm != null) fan = "Parado";

                var small = all.Where(s => s.SensorType == SensorType.SmallData).ToList();
                double? memUsed = Pick(small, "GPU Memory Used", "D3D Dedicated Memory Used");
                double? memTotal = Pick(small, "GPU Memory Total", "D3D Dedicated Memory Total");
                string vram = "—";
                if (memUsed.HasValue && memTotal.HasValue && memTotal > 0)
                    vram = (memUsed.Value / 1024).ToString("0.0", Br) + " de " + (memTotal.Value / 1024).ToString("0", Br) + " GB";

                var gpuItem = new ItemData
                {
                    Key = "gpu",
                    Icon = "gpu",
                    HasDetail = true,
                    Title = "Placa de vídeo",
                    Model = gpu.Name,
                    BarLabel = "Uso",
                    BarValue = gpuLoad.HasValue ? Pct(gpuLoad.Value) : "—",
                    BarPercent = gpuLoad ?? 0,
                };
                gpuItem.Stats.Add(new StatData("Temperatura", Temp(gpuTemp), TempLevel(gpuTemp, 80, 87)));
                gpuItem.Stats.Add(new StatData("Fan", fan));
                gpuItem.Stats.Add(new StatData("Memória de vídeo", vram));
                if (gpu.HardwareType == HardwareType.GpuNvidia) { snap.GpuLimitAuto = 88; snap.GpuLimitSource = "média segura para placas NVIDIA"; }
                else { snap.GpuLimitAuto = 95; snap.GpuLimitSource = "média segura para esta placa"; }
                snap.Items.Add(gpuItem);
            }

            // ---------- Discos ----------
            var storages = hws.Where(h => h.HardwareType == HardwareType.Storage).ToList();
            int idx = 0;
            foreach (var d in _disks)
            {
                idx++;
                bool nvme = d.BusType == 17;
                bool hdd = d.MediaType == 3;
                string title = nvme ? "SSD NVMe" : hdd ? "Disco Rígido" : d.MediaType == 4 ? "SSD" : "Disco";
                string icon = nvme ? "nvme" : hdd ? "hdd" : "ssd";

                double vTotal = 0, vFree = 0;
                foreach (var letter in d.Letters)
                {
                    try
                    {
                        var di = new DriveInfo(letter + ":\\");
                        if (di.IsReady) { vTotal += di.TotalSize; vFree += di.TotalFreeSpace; }
                    }
                    catch { }
                }

                var st = MatchStorage(storages, d.Name);
                double? dTemp = null, dAct = null;
                double? spare = null, spareThr = null, pctUsed = null, life = null;
                if (st != null)
                {
                    var all = AllSensors(st).ToList();
                    double? Lv(string name) => all.FirstOrDefault(x => x.SensorType == SensorType.Level && x.Value.HasValue
                        && x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;
                    spare = Lv("Available Spare"); spareThr = Lv("Available Spare Threshold");
                    pctUsed = Lv("Percentage Used"); life = Lv("Remaining Life");
                    var temps = all.Where(s => s.SensorType == SensorType.Temperature && s.Value > 0 && s.Value < 120).ToList();
                    dTemp = Pick(temps, "Composite Temperature", "Temperature") ?? temps.FirstOrDefault()?.Value;
                    dAct = Pick(all.Where(s => s.SensorType == SensorType.Load).ToList(), "Total Activity");
                }

                var item = new ItemData
                {
                    Key = "disk" + d.Number,
                    Drives = new List<char>(d.Letters),
                    Icon = icon,
                    Title = title,
                    Model = d.Name,
                };
                if (vTotal > 0)
                {
                    double usedB = vTotal - vFree;
                    item.BarPercent = usedB / vTotal * 100;
                    item.BarLabel = "Espaço usado · " + Pct(item.BarPercent.Value);
                    item.BarValue = Size(usedB) + " de " + Size(vTotal);
                }
                else
                {
                    item.BarPercent = null;
                    item.BarLabel = "Capacidade";
                    item.BarValue = Size(d.Size);
                }
                item.Stats.Add(new StatData("Temperatura", Temp(dTemp), TempLevel(dTemp, hdd ? 50 : 65, hdd ? 55 : 75)));
                item.Stats.Add(new StatData("Atividade", dAct.HasValue ? Pct(dAct.Value) : "—"));
                item.Stats.Add(new StatData(d.Letters.Count == 1 ? "Unidade" : "Unidades",
                    d.Letters.Count > 0 ? string.Join("  ", d.Letters.Select(c => c + ":")) : "Nenhuma"));
                snap.Items.Add(item);
                snap.Disks.Add(new DiskMetric
                {
                    Name = d.Name, Number = d.Number, IsHdd = hdd, IsNvme = nvme, Activity = dAct, Letters = new List<char>(d.Letters),
                    Spare = spare, SpareThreshold = spareThr, PercentUsed = pctUsed, RemainingLife = life,
                });
            }

            string cpuName = cpu?.Name ?? "";
            if (_cpuTjMax >= 80 && _cpuTjMax <= 115) { snap.CpuLimitAuto = _cpuTjMax.Value - 5; snap.CpuLimitSource = $"o máximo de fábrica deste processador é {_cpuTjMax:0} °C"; }
            else if (cpuName.IndexOf("AMD", StringComparison.OrdinalIgnoreCase) >= 0) { snap.CpuLimitAuto = 95; snap.CpuLimitSource = "média segura para processadores AMD Ryzen"; }
            else { snap.CpuLimitAuto = 95; snap.CpuLimitSource = "média segura para processadores Intel"; }
            snap.CpuLoad = cpuLoad; snap.CpuTemp = cpuTemp; snap.GpuLoad = gpuLoad; snap.GpuTemp = gpuTemp;
            snap.RamPct = ramPct; snap.RamTotalGb = total / (1024.0 * 1024 * 1024);
            snap.RamUsedGb = used / (1024.0 * 1024 * 1024);
            snap.CpuClockMhz = cpuClock; snap.GpuClockMhz = gpuClock;
            {
                // clock da memória ao vivo: só se algum sensor da RAM informar (o LibreHardwareMonitor dá uso e temperatura dos pentes, não clock)
                var mem = hws.FirstOrDefault(h => h.HardwareType == HardwareType.Memory);
                var clk = mem == null ? null : AllSensors(mem).FirstOrDefault(x => x.SensorType == SensorType.Clock && x.Value > 0);
                snap.RamLiveClockMhz = clk?.Value;
                var m = System.Text.RegularExpressions.Regex.Match(_ram?.Speed ?? "", @"(\d+) MT/s");
                snap.RamRunningMts = m.Success ? double.Parse(m.Groups[1].Value) : (double?)null;
            }
            snap.CpuPowerW = cpuPower; snap.GpuPowerW = gpuPower;

            // ---------- Conta de luz ----------
            try
            {
                TempHistory.Cpu.Add(cpuTemp);
                TempHistory.Gpu.Add(gpuTemp);
                var meter = EnergyMeter.Instance;
                meter.Feed(cpuPower, gpu != null ? gpuPower : null, cpuLoad, gpuLoad, gpu != null);
                double price = meter.Price;
                var today = DateTime.Today;
                var monthStart = new DateTime(today.Year, today.Month, 1);
                var e = new ItemData
                {
                    Key = "energy",
                    Icon = "bolt",
                    Title = "Conta de luz",
                    Model = EnergyMeter.Money(price) + " por kWh",
                    BarLabel = "Gastando agora",
                    BarValue = Math.Round(meter.NowW).ToString("0", Br) + " W · " + EnergyMeter.Money(meter.NowW / 1000 * price) + " por hora",
                    BarPercent = Math.Min(100, meter.NowW / 700 * 100),
                    HasDetail = true,
                };
                e.Stats.Add(new StatData("Hoje", EnergyMeter.Money(meter.SumWh(today, today) / 1000 * price)));
                e.Stats.Add(new StatData("Últimos 7 dias", EnergyMeter.Money(meter.SumWh(today.AddDays(-6), today) / 1000 * price)));
                e.Stats.Add(new StatData(Cap(Br.DateTimeFormat.GetMonthName(today.Month)), EnergyMeter.Money(meter.SumWh(monthStart, today) / 1000 * price)));
                snap.Items.Insert(0, e);
            }
            catch (Exception ex) { Log.Write("conta de luz: " + ex.Message); }

            // ---------- Internet ----------
            try
            {
                // mostrado no topo do painel, ao lado do lápis (o que está chegando e saindo agora)
                _net.Sample();
                snap.NetDown = _net.DownBps;
                snap.NetUp = _net.UpBps;
            }
            catch { }

            // ---------- Bateria (só notebook) ----------
            try
            {
                var ps = System.Windows.Forms.SystemInformation.PowerStatus;
                bool hasBattery = (ps.BatteryChargeStatus & System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) == 0
                                  && ps.BatteryChargeStatus != System.Windows.Forms.BatteryChargeStatus.Unknown;
                if (hasBattery)
                {
                    if ((DateTime.Now - _batReadAt).TotalSeconds > 60) { ReadBatteryStatic(); _batReadAt = DateTime.Now; }
                    double charge = Math.Clamp(ps.BatteryLifePercent * 100, 0, 100);
                    bool plugged = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
                    bool charging = (ps.BatteryChargeStatus & System.Windows.Forms.BatteryChargeStatus.Charging) != 0;
                    var bat = new ItemData
                    {
                        Key = "battery",
                        Icon = "battery",
                        Title = "Bateria",
                        Model = charging ? "Carregando" : plugged ? "Na tomada" : "Usando a bateria",
                        BarLabel = "Carga",
                        BarValue = Pct(charge),
                        BarPercent = charge,
                    };
                    double? health = _batDesigned > 0 && _batFull > 0 ? Math.Min(100, _batFull.Value / _batDesigned.Value * 100) : (double?)null;
                    bat.Stats.Add(new StatData("Saúde", health.HasValue ? Pct(health.Value) : "—", !health.HasValue ? 0 : health < 60 ? 2 : health < 80 ? 1 : 0));
                    bat.Stats.Add(new StatData("Capacidade", _batFull > 0 && _batDesigned > 0
                        ? (_batFull.Value / 1000).ToString("0.#", Br) + " de " + (_batDesigned.Value / 1000).ToString("0.#", Br) + " Wh" : "—"));
                    bat.Stats.Add(new StatData("Ciclos", _batCycles > 0 ? _batCycles.Value.ToString("#,0", Br) : "—"));
                    snap.Items.Add(bat);
                    snap.BatteryHealth = health;
                }
            }
            catch { }

            // ---------- Aviso ----------
            if (!cpuTemp.HasValue)
            {
                if (!IsElevated) snap.Notice = "O Vitals está aberto sem permissão de administrador, então a temperatura do processador e os fans não aparecem.";
                else if (!HasPawnIo) snap.Notice = "Falta o driver PawnIO para ler a temperatura do processador e os fans. Reinstalar o Vitals instala ele.";
            }

            // ---------- Dica do ícone ----------
            var tip = "Vitals";
            tip += "\nCPU " + (cpuLoad.HasValue ? Pct(cpuLoad.Value) : "—") + (cpuTemp.HasValue ? " · " + Temp(cpuTemp) : "");
            if (gpu != null) tip += "\nGPU " + (gpuLoad.HasValue ? Pct(gpuLoad.Value) : "—") + (gpuTemp.HasValue ? " · " + Temp(gpuTemp) : "");
            tip += "\nRAM " + Pct(ramPct);
            snap.Tooltip = tip;
            return snap;
        }

        // ---------------- auxiliares ----------------

        static void UpdateAll(IHardware hw)
        {
            try { hw.Update(); } catch { }
            foreach (var sub in hw.SubHardware) UpdateAll(sub);
        }

        static IEnumerable<ISensor> AllSensors(IHardware hw)
        {
            foreach (var s in hw.Sensors) yield return s;
            foreach (var sub in hw.SubHardware)
                foreach (var s in AllSensors(sub)) yield return s;
        }

        static double? Pick(List<ISensor> sensors, params string[] names)
        {
            foreach (var n in names)
            {
                var s = sensors.FirstOrDefault(x => string.Equals(x.Name, n, StringComparison.OrdinalIgnoreCase) && x.Value.HasValue);
                if (s != null) return s.Value.Value;
            }
            return null;
        }

        static IHardware MatchStorage(List<IHardware> storages, string name)
        {
            string n = Norm(name);
            if (n.Length == 0) return null;
            return storages.FirstOrDefault(s => Norm(s.Name) == n)
                ?? storages.FirstOrDefault(s => { var k = Norm(s.Name); return k.Length > 3 && (k.Contains(n) || n.Contains(k)); });
        }

        static string Norm(string s) => new string((s ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

        static string Cap(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0]) + s.Substring(1);
        static string Pct(double v) => Math.Round(Math.Clamp(v, 0, 100)).ToString("0", Br) + "%";
        static string Temp(double? v) => v.HasValue ? Math.Round(v.Value).ToString("0", Br) + " °C" : "—";
        static string Rpm(double v) => Math.Round(v).ToString("#,0", Br) + " RPM";
        static int TempLevel(double? v, double warm, double hot) => !v.HasValue ? 0 : v >= hot ? 2 : v >= warm ? 1 : 0;

        static string Size(double bytes)
        {
            double gb = bytes / (1024.0 * 1024 * 1024);
            if (gb >= 1000) return (gb / 1024).ToString("0.00", Br) + " TB";
            if (gb >= 100) return gb.ToString("0", Br) + " GB";
            return gb.ToString("0.0", Br) + " GB";
        }

        static string CleanCpuName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            name = name.Replace("(R)", "").Replace("(TM)", "").Replace("(tm)", "").Replace(" CPU", "");
            int at = name.IndexOf(" @ ");
            if (at > 0) name = name.Substring(0, at);
            foreach (var suffix in new[] { " 6-Core Processor", " 8-Core Processor", " 12-Core Processor", " 16-Core Processor", " 4-Core Processor", " Processor" })
                if (name.EndsWith(suffix)) name = name.Substring(0, name.Length - suffix.Length);
            while (name.Contains("  ")) name = name.Replace("  ", " ");
            return name.Trim();
        }

        static string ReadWmiString(string cls, string prop)
        {
            try
            {
                using var s = new ManagementObjectSearcher("SELECT " + prop + " FROM " + cls);
                foreach (ManagementObject o in s.Get())
                    using (o) { var v = o[prop]?.ToString(); if (!string.IsNullOrWhiteSpace(v)) return v.Trim(); }
            }
            catch { }
            return null;
        }

        static RamStatic ReadRamStatic()
        {
            var r = new RamStatic();
            var mods = new List<(ulong cap, string man, string part, uint speed, uint type)>();
            using (var s = new ManagementObjectSearcher("SELECT Capacity, Manufacturer, PartNumber, ConfiguredClockSpeed, Speed, SMBIOSMemoryType FROM Win32_PhysicalMemory"))
            {
                foreach (ManagementObject o in s.Get())
                    using (o)
                    {
                        ulong cap = ToU64(o["Capacity"]);
                        string man = (o["Manufacturer"]?.ToString() ?? "").Trim();
                        string part = (o["PartNumber"]?.ToString() ?? "").Trim();
                        uint speed = (uint)ToU64(o["ConfiguredClockSpeed"]);
                        if (speed == 0) speed = (uint)ToU64(o["Speed"]);
                        uint type = (uint)ToU64(o["SMBIOSMemoryType"]);
                        mods.Add((cap, man, part, speed, type));
                    }
            }
            if (mods.Count == 0) return r;
            var first = mods[0];
            string man0 = FriendlyRamMaker(first.man);
            r.Model = (man0 + " " + first.part).Trim();
            string ddr = first.type switch { 20 => "DDR", 21 => "DDR2", 24 => "DDR3", 26 => "DDR4", 34 => "DDR5", 35 => "LPDDR5", 30 => "LPDDR4", _ => "" };
            r.Speed = ((ddr + " ") + (first.speed > 0 ? first.speed + " MT/s" : "")).Trim();
            bool same = mods.All(m => m.cap == first.cap);
            r.Modules = same
                ? mods.Count + " × " + Math.Round(first.cap / (1024.0 * 1024 * 1024)) + " GB"
                : string.Join(" + ", mods.Select(m => Math.Round(m.cap / (1024.0 * 1024 * 1024)) + " GB"));
            return r;
        }

        static string FriendlyRamMaker(string m)
        {
            if (string.IsNullOrWhiteSpace(m)) return "";
            string u = m.ToUpperInvariant();
            if (u.Contains("UNKNOWN") || u.All(c => c == '0')) return "";
            var known = new Dictionary<string, string>
            {
                ["04CD"] = "G.Skill", ["CD04"] = "G.Skill", ["9E02"] = "Kingston", ["0198"] = "Kingston", ["029E"] = "Corsair", ["9E03"] = "Corsair",
                ["CE00"] = "Samsung", ["80CE"] = "Samsung", ["AD00"] = "SK Hynix", ["80AD"] = "SK Hynix", ["2C00"] = "Micron", ["802C"] = "Micron",
                ["859B"] = "Crucial", ["9B85"] = "Crucial", ["0B03"] = "XPG", ["CB04"] = "ADATA", ["04CB"] = "ADATA", ["8551"] = "Qimonda",
            };
            foreach (var k in known) if (u.Contains(k.Key)) return k.Value;
            return m;
        }

        static List<DiskStatic> ReadDisks()
        {
            var list = new List<DiskStatic>();
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DeviceId, FriendlyName, MediaType, BusType, Size FROM MSFT_PhysicalDisk")))
            {
                foreach (ManagementObject o in s.Get())
                    using (o)
                    {
                        var d = new DiskStatic
                        {
                            Number = o["DeviceId"]?.ToString() ?? "",
                            Name = (o["FriendlyName"]?.ToString() ?? "").Trim(),
                            MediaType = (int)ToU64(o["MediaType"]),
                            BusType = (int)ToU64(o["BusType"]),
                            Size = ToU64(o["Size"]),
                        };
                        if (d.BusType == 7 || d.BusType == 15 || d.BusType == 14 || d.BusType == 12) continue; // USB, virtual, SD
                        list.Add(d);
                    }
            }
            using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DiskNumber, DriveLetter FROM MSFT_Partition")))
            {
                foreach (ManagementObject o in s.Get())
                    using (o)
                    {
                        string num = o["DiskNumber"]?.ToString();
                        char letter = '\0';
                        var dl = o["DriveLetter"];
                        if (dl is char c) letter = c;
                        else if (dl != null) { try { letter = Convert.ToChar(Convert.ToUInt16(dl)); } catch { } }
                        if (!char.IsLetter(letter)) continue;
                        var disk = list.FirstOrDefault(x => x.Number == num);
                        disk?.Letters.Add(char.ToUpperInvariant(letter));
                    }
            }
            foreach (var d in list) d.Letters.Sort();
            // NVMe primeiro, depois SSD, depois HD; dentro do grupo, o que tem C: antes
            return list
                .OrderBy(d => d.BusType == 17 ? 0 : d.MediaType == 4 ? 1 : d.MediaType == 3 ? 2 : 3)
                .ThenBy(d => d.Letters.Contains('C') ? 0 : 1)
                .ThenBy(d => d.Number)
                .ToList();
        }

        // Capacidade original (de fábrica), capacidade cheia de hoje e ciclos de carga. Valores em mWh.
        void ReadBatteryStatic()
        {
            try
            {
                var scope = new ManagementScope(@"\\.\root\WMI");
                double sumDesigned = 0, sumFull = 0; int cycles = 0;
                using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DesignedCapacity FROM BatteryStaticData")))
                    foreach (ManagementObject o in s.Get()) using (o) sumDesigned += ToU64(o["DesignedCapacity"]);
                using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT FullChargedCapacity FROM BatteryFullChargedCapacity")))
                    foreach (ManagementObject o in s.Get()) using (o) sumFull += ToU64(o["FullChargedCapacity"]);
                try
                {
                    using var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT CycleCount FROM BatteryCycleCount"));
                    foreach (ManagementObject o in s.Get()) using (o) cycles += (int)ToU64(o["CycleCount"]);
                }
                catch { }
                _batDesigned = sumDesigned > 0 ? sumDesigned : null;
                _batFull = sumFull > 0 ? sumFull : null;
                _batCycles = cycles > 0 ? cycles : null;
            }
            catch { }
        }

        static ulong ToU64(object o)
        {
            if (o == null) return 0;
            try { return Convert.ToUInt64(o); } catch { return 0; }
        }

        static bool CheckPawnIo()
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var k = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
                return k != null;
            }
            catch { return false; }
        }

        public void Dispose()
        {
            _running = false;
            _wake.Set();
            try { _thread?.Join(2000); } catch { }
            try { _computer?.Close(); } catch { }
        }
    }
}
