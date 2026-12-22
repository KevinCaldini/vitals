using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Vitals
{
    // ---------------- dados guardados (%APPDATA%\Vitals\energia.json) ----------------

    public sealed class EnergyApp
    {
        public string Name { get; set; }
        public string Kind { get; set; }      // "jogo", "navegador", "" ...
        public double Wh { get; set; }
        public double Secs { get; set; }      // tempo na tela (janela em primeiro plano)
    }

    public sealed class EnergyDay
    {
        public double Wh { get; set; }
        public double[] Hours { get; set; } = new double[24];
        public Dictionary<string, EnergyApp> Apps { get; set; } = new Dictionary<string, EnergyApp>();
    }

    public sealed class EnergyFile
    {
        public Dictionary<string, EnergyDay> Days { get; set; } = new Dictionary<string, EnergyDay>();
    }

    public sealed class AppNow
    {
        public string Key, Name, Kind;
        public double Pct;
    }

    public sealed class Distributor
    {
        public string Id, Name, Uf;
        public double Base;   // R$/kWh sem impostos (tarifa B1 homologada pela ANEEL)
        public double Final => Math.Round(Base / (1 - EnergyMeter.Icms(Uf) - 0.045), 2);
    }

    // Mede quanto o PC gasta de energia e para onde ela vai.
    //  - Processador e placa de vídeo: watts lidos dos sensores (quando existem).
    //  - Placa-mãe, memória, discos e fans: valor fixo estimado.
    //  - Monitor e caixas de som: valor que o usuário ajusta.
    //  - Perda da fonte: ~13% a mais em cima de tudo.
    // A energia do processador é dividida pelo uso de processador de cada programa,
    // a da placa de vídeo pelo uso de placa de vídeo, e o resto vai para o programa
    // que está na tela. PC parado (sem mouse e teclado) vai para "PC ligado parado".
    public sealed class EnergyMeter
    {
        public static readonly EnergyMeter Instance = new EnergyMeter();
        static readonly CultureInfo Br = new CultureInfo("pt-BR");

        public const string Night = "@madrugada", Idle = "@parado", Windows = "@windows";
        const double BoardW = 30;          // placa-mãe, memória, discos e fans
        const double PsuEfficiency = 0.87;

        readonly object _lock = new object();
        EnergyFile _data;
        DateTime _lastFeed = DateTime.MinValue, _lastAttr = DateTime.MinValue, _lastSave = DateTime.Now;
        double _pCpuWh, _pGpuWh, _pBaseWh, _pSecs;
        double _cpuLoad, _gpuLoad;
        Dictionary<int, (string Name, TimeSpan Cpu)> _prevCpu = new Dictionary<int, (string, TimeSpan)>();
        DateTime _prevCpuAt = DateTime.MinValue;
        readonly Dictionary<string, (string Name, string Kind)> _names = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);

        public double NowW { get; private set; }
        public bool CpuMeasured { get; private set; }
        public bool GpuMeasured { get; private set; }
        public List<AppNow> TopCpu { get; private set; } = new List<AppNow>();
        public List<AppNow> TopGpu { get; private set; } = new List<AppNow>();

        static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Vitals", "energia.json");

        EnergyMeter() { }

        EnergyFile Data
        {
            get
            {
                if (_data != null) return _data;
                try
                {
                    if (File.Exists(FilePath)) _data = JsonSerializer.Deserialize<EnergyFile>(File.ReadAllText(FilePath));
                }
                catch (Exception ex) { Log.Write("energia: " + ex.Message); }
                _data ??= new EnergyFile();
                return _data;
            }
        }

        public void Save()
        {
            lock (_lock)
            {
                try
                {
                    var d = Data;
                    // guarda só os últimos 400 dias
                    var cut = DateTime.Today.AddDays(-400).ToString("yyyy-MM-dd");
                    foreach (var k in d.Days.Keys.Where(k => string.CompareOrdinal(k, cut) < 0).ToList()) d.Days.Remove(k);
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                    var tmp = FilePath + ".tmp";
                    File.WriteAllText(tmp, JsonSerializer.Serialize(d));
                    File.Move(tmp, FilePath, true);
                    _lastSave = DateTime.Now;
                }
                catch (Exception ex) { Log.Write("energia (salvar): " + ex.Message); }
            }
        }

        // ---------------- leitura (chamada pela thread do hardware) ----------------

        public void Feed(double? cpuW, double? gpuW, double? cpuLoad, double? gpuLoad, bool hasGpu)
        {
            var now = DateTime.Now;
            CpuMeasured = cpuW.HasValue;
            GpuMeasured = gpuW.HasValue;
            _cpuLoad = cpuLoad ?? 0; _gpuLoad = gpuLoad ?? 0;
            // sem sensor: estimativa pelo uso
            double cpu = cpuW ?? 12 + (cpuLoad ?? 5) / 100.0 * 65;
            double gpu = gpuW ?? (hasGpu ? 12 + (gpuLoad ?? 0) / 100.0 * 150 : 0);
            double extra = Math.Clamp(Settings.Current.EnergyExtraW, 0, 1000);
            double total = (cpu + gpu + BoardW) / PsuEfficiency + extra;
            NowW = total;

            double dt = _lastFeed == DateTime.MinValue ? 0 : (now - _lastFeed).TotalSeconds;
            _lastFeed = now;
            if (dt <= 0 || dt > 30) return;   // PC dormiu ou o Vitals travou: não inventa consumo
            lock (_lock)
            {
                double k = dt / 3600.0 / PsuEfficiency;
                _pCpuWh += cpu * k;
                _pGpuWh += gpu * k;
                _pBaseWh += BoardW * k + extra * dt / 3600.0;
                _pSecs += dt;
            }
            if ((now - _lastAttr).TotalSeconds >= 10) Attribute(now);
            if ((now - _lastSave).TotalMinutes >= 5) Save();
        }

        void Attribute(DateTime now)
        {
            _lastAttr = now;
            Dictionary<string, double> cpuShare = new Dictionary<string, double>(), gpuShare = new Dictionary<string, double>();
            try { cpuShare = SampleCpu(); } catch (Exception ex) { Log.Write("energia cpu: " + ex.Message); }
            try { gpuShare = SampleGpu(); } catch (Exception ex) { Log.Write("energia gpu: " + ex.Message); }
            string fg = null;
            try { fg = ForegroundKey(); } catch { }
            bool idle = IsIdle();

            TopCpu = cpuShare.Where(kv => kv.Key != Windows).OrderByDescending(kv => kv.Value).Take(5)
                .Select(kv => new AppNow { Key = kv.Key, Name = NameOf(kv.Key).Name, Kind = NameOf(kv.Key).Kind, Pct = kv.Value * Math.Max(_cpuLoad, 0) }).ToList();
            if (cpuShare.TryGetValue(Windows, out var w)) TopCpu.Add(new AppNow { Key = Windows, Name = "Resto do Windows", Kind = "windows", Pct = w * _cpuLoad });
            TopGpu = gpuShare.Where(kv => kv.Key != Windows).OrderByDescending(kv => kv.Value).Take(5)
                .Select(kv => new AppNow { Key = kv.Key, Name = NameOf(kv.Key).Name, Kind = NameOf(kv.Key).Kind, Pct = kv.Value * Math.Max(_gpuLoad, 0) }).ToList();

            lock (_lock)
            {
                double cpuWh = _pCpuWh, gpuWh = _pGpuWh, baseWh = _pBaseWh, secs = _pSecs;
                _pCpuWh = _pGpuWh = _pBaseWh = _pSecs = 0;
                double total = cpuWh + gpuWh + baseWh;
                if (total <= 0) return;
                var day = Today();
                day.Wh += total;
                day.Hours[now.Hour] += total;
                void Add(string key, double wh, double s = 0)
                {
                    if (wh <= 0 && s <= 0) return;
                    if (!day.Apps.TryGetValue(key, out var a))
                    {
                        var n = NameOf(key);
                        day.Apps[key] = a = new EnergyApp { Name = n.Name, Kind = n.Kind };
                    }
                    a.Wh += wh; a.Secs += s;
                }
                if (idle)
                {
                    Add(now.Hour < 6 ? Night : Idle, total, secs);
                    return;
                }
                double used = 0;
                foreach (var kv in cpuShare) { Add(kv.Key, cpuWh * kv.Value); used += kv.Value; }
                if (used < 1) Add(Windows, cpuWh * (1 - used));
                used = 0;
                foreach (var kv in gpuShare) { Add(kv.Key, gpuWh * kv.Value); used += kv.Value; }
                if (used < 1) Add(Windows, gpuWh * (1 - used));
                Add(fg ?? Windows, baseWh, fg != null ? secs : 0);
            }
        }

        EnergyDay Today()
        {
            var key = DateTime.Today.ToString("yyyy-MM-dd");
            if (!Data.Days.TryGetValue(key, out var d)) Data.Days[key] = d = new EnergyDay();
            if (d.Hours == null || d.Hours.Length != 24) d.Hours = new double[24];
            d.Apps ??= new Dictionary<string, EnergyApp>();
            return d;
        }

        // parte de cada programa no uso do processador desde a última leitura (0 a 1)
        Dictionary<string, double> SampleCpu()
        {
            var now = DateTime.Now;
            var cur = new Dictionary<int, (string Name, TimeSpan Cpu)>();
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    try { cur[p.Id] = (p.ProcessName, p.TotalProcessorTime); } catch { }
                }
            }
            var share = new Dictionary<string, double>();
            double secs = (now - _prevCpuAt).TotalSeconds;
            if (_prevCpuAt != DateTime.MinValue && secs > 0)
            {
                var by = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                double sum = 0;
                foreach (var kv in cur)
                {
                    if (kv.Key == 0) continue;
                    if (!_prevCpu.TryGetValue(kv.Key, out var old) || old.Name != kv.Value.Name) continue;
                    double d = (kv.Value.Cpu - old.Cpu).TotalSeconds;
                    if (d <= 0) continue;
                    string key = KeyOf(kv.Value.Name);
                    by[key] = by.GetValueOrDefault(key) + d;
                    sum += d;
                }
                if (sum > 0) foreach (var kv in by) share[kv.Key] = kv.Value / sum;
            }
            _prevCpu = cur;
            _prevCpuAt = now;
            return share;
        }

        // parte de cada programa no uso da placa de vídeo agora (0 a 1), pelos contadores do Windows
        Dictionary<string, double> SampleGpu()
        {
            var byPid = new Dictionary<int, double>();
            using (var s = new ManagementObjectSearcher(@"root\CIMV2", "SELECT Name, UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine"))
            {
                foreach (ManagementObject o in s.Get())
                    using (o)
                    {
                        var name = o["Name"]?.ToString() ?? "";
                        if (!name.StartsWith("pid_")) continue;
                        if (name.EndsWith("engtype_Copy", StringComparison.OrdinalIgnoreCase)) continue;
                        int end = name.IndexOf('_', 4);
                        if (end < 0 || !int.TryParse(name.Substring(4, end - 4), out int pid)) continue;
                        double v = Convert.ToDouble(o["UtilizationPercentage"] ?? 0);
                        if (v > 0) byPid[pid] = byPid.GetValueOrDefault(pid) + v;
                    }
            }
            var by = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in byPid)
            {
                try
                {
                    using var p = Process.GetProcessById(kv.Key);
                    string key = KeyOf(p.ProcessName);
                    by[key] = by.GetValueOrDefault(key) + kv.Value;
                }
                catch { }
            }
            double sum = by.Values.Sum();
            var share = new Dictionary<string, double>();
            if (sum > 0) foreach (var kv in by) share[kv.Key] = kv.Value / sum;
            return share;
        }

        static readonly HashSet<string> SystemProcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "svchost", "dwm", "explorer",
            "SearchHost", "SearchIndexer", "SearchProtocolHost", "StartMenuExperienceHost", "ShellExperienceHost", "RuntimeBroker",
            "MsMpEng", "MpDefenderCoreService", "NisSrv", "audiodg", "fontdrvhost", "sihost", "taskhostw", "ctfmon", "TextInputHost",
            "Memory Compression", "WmiPrvSE", "spoolsv", "conhost", "dllhost", "ApplicationFrameHost", "SecurityHealthService",
            "SecurityHealthSystray", "LockApp", "Widgets", "WidgetService", "TiWorker", "TrustedInstaller", "MoUsoCoreWorker",
            "CompatTelRunner", "smartscreen", "SgrmBroker", "UserOOBEBroker", "backgroundTaskHost", "WUDFHost", "dasHost",
            "Vitals", "PhoneExperienceHost", "SystemSettings", "SystemSettingsBroker", "CrossDeviceService", "MemCompression",
        };

        static string KeyOf(string processName) => SystemProcs.Contains(processName) ? Windows : processName.ToLowerInvariant();

        static readonly string[] Browsers = { "chrome", "msedge", "firefox", "opera", "opera_gx", "brave", "vivaldi", "arc", "zen" };
        static readonly string[] GameDirs = { @"\steamapps\", @"\epic games\", @"\riot games\", @"\xboxgames\", @"\gog galaxy\games\", @"\ea games\", @"\ubisoft game launcher\games\", @"\battle.net\", @"\games\" };

        public (string Name, string Kind) NameOf(string key)
        {
            if (key == Night) return ("PC ligado de madrugada", "noite");
            if (key == Idle) return ("PC ligado parado", "parado");
            if (key == Windows) return ("Resto do Windows", "windows");
            lock (_names)
            {
                if (_names.TryGetValue(key, out var n)) return n;
            }
            string name = key, kind = "";
            try
            {
                var procs = Process.GetProcessesByName(key);
                try
                {
                    foreach (var p in procs)
                    {
                        string path = null;
                        try { path = p.MainModule?.FileName; } catch { }
                        if (path == null) continue;
                        var info = FileVersionInfo.GetVersionInfo(path);
                        var desc = info.FileDescription?.Trim();
                        if (string.IsNullOrWhiteSpace(desc) || desc.Length > 40) desc = info.ProductName?.Trim();
                        if (!string.IsNullOrWhiteSpace(desc) && desc.Length <= 40) name = desc;
                        var lp = path.ToLowerInvariant();
                        if (GameDirs.Any(g => lp.Contains(g))) kind = "jogo";
                        break;
                    }
                }
                finally { foreach (var p in procs) p.Dispose(); }
            }
            catch { }
            if (Browsers.Contains(key)) kind = "navegador";
            if (name == key && name.Length > 0) name = char.ToUpper(name[0]) + name.Substring(1);
            lock (_names) _names[key] = (name, kind);
            return (name, kind);
        }

        string ForegroundKey()
        {
            var h = GetForegroundWindow();
            if (h == IntPtr.Zero) return null;
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == 0) return null;
            using var p = Process.GetProcessById((int)pid);
            var key = KeyOf(p.ProcessName);
            return key == Windows ? null : key;
        }

        // Parado = 15 min sem mouse e teclado, processador e placa de vídeo quase sem uso
        // e nenhum programa pedindo a tela ligada (vídeo tocando, por exemplo).
        bool IsIdle()
        {
            try
            {
                var li = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
                if (!GetLastInputInfo(ref li)) return false;
                double idleMin = (uint)Environment.TickCount - li.dwTime;
                idleMin /= 60000.0;
                if (idleMin < 15) return false;
                if (_cpuLoad > 25 || _gpuLoad > 15) return false;
                if (CallNtPowerInformation(16, IntPtr.Zero, 0, out uint state, 4) == 0 && (state & 0x2) != 0) return false; // ES_DISPLAY_REQUIRED
                return true;
            }
            catch { return false; }
        }

        // ---------------- consultas para a tela ----------------

        public double Price
        {
            get
            {
                var st = Settings.Current;
                double t = st.EnergyTariff ?? Distributors.FirstOrDefault(d => d.Id == st.EnergyDistributor)?.Final ?? 0.95;
                return t + FlagExtra(st.EnergyFlag);
            }
        }

        public static readonly string[] FlagNames = { "Verde", "Amarela", "Vermelha 1", "Vermelha 2" };
        // valores da ANEEL por kWh (R$ 1,885, R$ 4,463 e R$ 7,877 a cada 100 kWh) com os impostos aproximados
        public static double FlagExtra(int flag) => flag switch { 1 => 0.01885, 2 => 0.04463, 3 => 0.07877, _ => 0 } * 1.3;

        public EnergyDay Day(DateTime d)
        {
            lock (_lock)
            {
                if (Data.Days.TryGetValue(d.ToString("yyyy-MM-dd"), out var x)) return Clone(x);
                return null;
            }
        }

        static EnergyDay Clone(EnergyDay x) => new EnergyDay
        {
            Wh = x.Wh,
            Hours = (double[])(x.Hours ?? new double[24]).Clone(),
            Apps = (x.Apps ?? new Dictionary<string, EnergyApp>()).ToDictionary(k => k.Key, k => new EnergyApp { Name = k.Value.Name, Kind = k.Value.Kind, Wh = k.Value.Wh, Secs = k.Value.Secs }),
        };

        public double SumWh(DateTime from, DateTime to)
        {
            double s = 0;
            lock (_lock)
                for (var d = from.Date; d <= to.Date; d = d.AddDays(1))
                    if (Data.Days.TryGetValue(d.ToString("yyyy-MM-dd"), out var x)) s += x.Wh;
            return s;
        }

        // hora da primeira medição a partir de "from" (até hoje)
        public DateTime? FirstData(DateTime from)
        {
            lock (_lock)
                for (var d = from.Date; d <= DateTime.Today; d = d.AddDays(1))
                    if (Data.Days.TryGetValue(d.ToString("yyyy-MM-dd"), out var x) && x.Hours != null)
                        for (int h = 0; h < 24; h++)
                            if (x.Hours[h] > 0) return d.AddHours(h);
            return null;
        }

        public int TrackedDays(DateTime from, DateTime to)
        {
            int n = 0;
            lock (_lock)
                for (var d = from.Date; d <= to.Date; d = d.AddDays(1))
                    if (Data.Days.TryGetValue(d.ToString("yyyy-MM-dd"), out var x) && x.Wh > 1) n++;
            return n;
        }

        public Dictionary<string, EnergyApp> Apps(DateTime from, DateTime to, out int nights)
        {
            var r = new Dictionary<string, EnergyApp>();
            nights = 0;
            lock (_lock)
                for (var d = from.Date; d <= to.Date; d = d.AddDays(1))
                {
                    if (!Data.Days.TryGetValue(d.ToString("yyyy-MM-dd"), out var x) || x.Apps == null) continue;
                    if (x.Apps.TryGetValue(Night, out var nn) && nn.Wh > 5) nights++;
                    foreach (var kv in x.Apps)
                    {
                        if (!r.TryGetValue(kv.Key, out var a)) r[kv.Key] = a = new EnergyApp { Name = kv.Value.Name, Kind = kv.Value.Kind };
                        a.Wh += kv.Value.Wh; a.Secs += kv.Value.Secs;
                    }
                }
            return r;
        }

        public static string Money(double reais)
        {
            if (reais >= 100) return "R$ " + Math.Round(reais).ToString("#,0", Br);
            return "R$ " + reais.ToString("0.00", Br);
        }

        public static string Kwh(double wh) => (wh / 1000).ToString(wh >= 100000 ? "0" : "0.0", Br) + " kWh";

        // ---------------- distribuidoras ----------------

        // ICMS da conta de luz residencial por estado (aproximado)
        public static double Icms(string uf) => uf switch
        {
            "AC" => .19, "AL" => .19, "AM" => .20, "AP" => .18, "BA" => .205, "CE" => .20, "DF" => .20, "ES" => .17, "GO" => .19,
            "MA" => .23, "MG" => .18, "MS" => .17, "MT" => .17, "PA" => .19, "PB" => .20, "PE" => .205, "PI" => .225, "PR" => .195,
            "RJ" => .22, "RN" => .20, "RO" => .195, "RR" => .20, "RS" => .17, "SC" => .17, "SE" => .19, "SP" => .18, "TO" => .20, _ => .19,
        };

        // tarifas B1 (residencial) sem impostos, ANEEL, novembro de 2026
        public static readonly List<Distributor> Distributors = new List<Distributor>
        {
            new Distributor { Id = "eac", Name = "Energisa Acre", Uf = "AC", Base = 0.82971 },
            new Distributor { Id = "eqal", Name = "Equatorial Alagoas", Uf = "AL", Base = 0.85141 },
            new Distributor { Id = "ame", Name = "Amazonas Energia", Uf = "AM", Base = 0.87571 },
            new Distributor { Id = "cea", Name = "CEA Equatorial", Uf = "AP", Base = 0.82515 },
            new Distributor { Id = "coelba", Name = "Neoenergia Coelba", Uf = "BA", Base = 0.87773 },
            new Distributor { Id = "enelce", Name = "Enel Ceará", Uf = "CE", Base = 0.70175 },
            new Distributor { Id = "neodf", Name = "Neoenergia Brasília", Uf = "DF", Base = 0.83429 },
            new Distributor { Id = "edpes", Name = "EDP Espírito Santo", Uf = "ES", Base = 0.84371 },
            new Distributor { Id = "eqgo", Name = "Equatorial Goiás", Uf = "GO", Base = 0.95439 },
            new Distributor { Id = "eqma", Name = "Equatorial Maranhão", Uf = "MA", Base = 0.88884 },
            new Distributor { Id = "cemig", Name = "Cemig", Uf = "MG", Base = 0.90329 },
            new Distributor { Id = "emr", Name = "Energisa Minas Rio", Uf = "MG", Base = 0.91899 },
            new Distributor { Id = "ems", Name = "Energisa Mato Grosso do Sul", Uf = "MS", Base = 0.98660 },
            new Distributor { Id = "emt", Name = "Energisa Mato Grosso", Uf = "MT", Base = 0.89942 },
            new Distributor { Id = "eqpa", Name = "Equatorial Pará", Uf = "PA", Base = 1.04322 },
            new Distributor { Id = "epb", Name = "Energisa Paraíba", Uf = "PB", Base = 0.70970 },
            new Distributor { Id = "neope", Name = "Neoenergia Pernambuco", Uf = "PE", Base = 0.79886 },
            new Distributor { Id = "eqpi", Name = "Equatorial Piauí", Uf = "PI", Base = 0.94669 },
            new Distributor { Id = "copel", Name = "Copel", Uf = "PR", Base = 0.76802 },
            new Distributor { Id = "light", Name = "Light", Uf = "RJ", Base = 0.88056 },
            new Distributor { Id = "enelrj", Name = "Enel Rio", Uf = "RJ", Base = 1.06110 },
            new Distributor { Id = "cosern", Name = "Neoenergia Cosern", Uf = "RN", Base = 0.77580 },
            new Distributor { Id = "ero", Name = "Energisa Rondônia", Uf = "RO", Base = 0.76244 },
            new Distributor { Id = "rre", Name = "Roraima Energia", Uf = "RR", Base = 0.78947 },
            new Distributor { Id = "rge", Name = "RGE", Uf = "RS", Base = 0.94461 },
            new Distributor { Id = "ceee", Name = "CEEE Equatorial", Uf = "RS", Base = 0.82200 },
            new Distributor { Id = "celesc", Name = "Celesc", Uf = "SC", Base = 0.75975 },
            new Distributor { Id = "ese", Name = "Energisa Sergipe", Uf = "SE", Base = 0.75461 },
            new Distributor { Id = "cpflp", Name = "CPFL Paulista", Uf = "SP", Base = 0.73945 },
            new Distributor { Id = "cpflpi", Name = "CPFL Piratininga", Uf = "SP", Base = 0.75882 },
            new Distributor { Id = "cpflsc", Name = "CPFL Santa Cruz", Uf = "SP", Base = 0.81258 },
            new Distributor { Id = "enelsp", Name = "Enel São Paulo", Uf = "SP", Base = 0.78938 },
            new Distributor { Id = "edpsp", Name = "EDP São Paulo", Uf = "SP", Base = 0.80168 },
            new Distributor { Id = "elektro", Name = "Neoenergia Elektro", Uf = "SP", Base = 0.89163 },
            new Distributor { Id = "ess", Name = "Energisa Sul-Sudeste", Uf = "SP", Base = 0.81424 },
            new Distributor { Id = "eto", Name = "Energisa Tocantins", Uf = "TO", Base = 0.99278 },
        };

        // ---------------- Windows ----------------

        [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("powrprof.dll")] static extern uint CallNtPowerInformation(int level, IntPtr inBuf, uint inLen, out uint outBuf, uint outLen);
    }

    // Temperatura máxima de cada hora (últimas 12 horas) para as telas do processador e da placa de vídeo.
    /// <summary>
    /// Temperatura do processador e da placa de vídeo, hora a hora (a máxima de cada hora).
    /// Fica guardada em %LOCALAPPDATA%\Vitals\temperature_history.json, fora da pasta do programa:
    /// fechar o Vitals, reiniciar o PC ou atualizar o Vitals não apaga o gráfico.
    /// As horas em que o Vitals estava fechado ficam vazias no gráfico (nada é inventado).
    /// </summary>
    public sealed class TempHistory
    {
        public static readonly TempHistory Cpu = new TempHistory(), Gpu = new TempHistory();
        const int KeepHours = 48;                 // guarda 2 dias; o gráfico mostra as últimas 12 horas
        const int Schema = 1;
        static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vitals", "temperature_history.json");
        static DateTime _lastSave = DateTime.UtcNow;
        static bool _loaded;

        readonly object _lock = new object();
        readonly SortedDictionary<DateTime, double> _hours = new SortedDictionary<DateTime, double>();   // chave: início da hora, em UTC
        public double? MaxToday { get; private set; }
        public DateTime MaxTodayAt { get; private set; }  // hora local
        DateTime _day = DateTime.Today;
        bool _dirty;

        static DateTime HourUtc(DateTime utc) => new DateTime(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, DateTimeKind.Utc);

        public void Add(double? t)
        {
            if (!t.HasValue || double.IsNaN(t.Value)) return;
            EnsureLoaded();
            var utc = DateTime.UtcNow;
            var h = HourUtc(utc);
            lock (_lock)
            {
                _hours[h] = _hours.TryGetValue(h, out var v) ? Math.Max(v, t.Value) : t.Value;
                foreach (var k in _hours.Keys.Where(k => k < h.AddHours(-KeepHours)).ToList()) _hours.Remove(k);
                if (_day != DateTime.Today) { _day = DateTime.Today; MaxToday = null; }
                if (!MaxToday.HasValue || t.Value > MaxToday) { MaxToday = t.Value; MaxTodayAt = DateTime.Now; }
                _dirty = true;
            }
            // grava no disco no máximo a cada minuto (não a cada leitura do sensor)
            if (this == Gpu && (utc - _lastSave).TotalSeconds >= 60) { _lastSave = utc; SaveAll(); }
        }

        // 12 valores (null quando o Vitals não estava aberto), do mais antigo até a hora atual (hora local)
        public List<(DateTime Hour, double? Max)> Last12()
        {
            EnsureLoaded();
            var h = HourUtc(DateTime.UtcNow);
            var r = new List<(DateTime, double?)>();
            lock (_lock)
                for (int i = 11; i >= 0; i--)
                {
                    var k = h.AddHours(-i);
                    r.Add((k.ToLocalTime(), _hours.TryGetValue(k, out var v) ? v : (double?)null));
                }
            return r;
        }

        // ---------------- arquivo ----------------

        sealed class FileData
        {
            public int Schema { get; set; }
            public Dictionary<string, double> Cpu { get; set; }
            public Dictionary<string, double> Gpu { get; set; }
            public double? CpuMaxToday { get; set; }
            public double? GpuMaxToday { get; set; }
            public DateTime? CpuMaxTodayAt { get; set; }
            public DateTime? GpuMaxTodayAt { get; set; }
        }

        static readonly object _fileLock = new object();

        /// <summary>Lê o arquivo uma vez (arquivo faltando, vazio ou estragado: começa do zero, sem travar).</summary>
        public static void EnsureLoaded()
        {
            if (_loaded) return;
            lock (_fileLock)
            {
                if (_loaded) return;
                _loaded = true;
                try
                {
                    if (!File.Exists(FilePath)) return;
                    var json = File.ReadAllText(FilePath);
                    if (string.IsNullOrWhiteSpace(json)) return;
                    var d = JsonSerializer.Deserialize<FileData>(json);
                    if (d == null || d.Schema != Schema) return;
                    Cpu.Import(d.Cpu, d.CpuMaxToday, d.CpuMaxTodayAt);
                    Gpu.Import(d.Gpu, d.GpuMaxToday, d.GpuMaxTodayAt);
                }
                catch (Exception ex) { Log.Write("temperaturas: arquivo ignorado (" + ex.Message + ")"); }
            }
        }

        void Import(Dictionary<string, double> hours, double? maxToday, DateTime? maxAt)
        {
            if (hours == null) return;
            var limit = HourUtc(DateTime.UtcNow).AddHours(-KeepHours);
            lock (_lock)
            {
                foreach (var kv in hours)
                    if (DateTime.TryParse(kv.Key, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var k) && k >= limit && kv.Value > 0 && kv.Value < 150)
                        _hours[HourUtc(k)] = _hours.TryGetValue(HourUtc(k), out var v) ? Math.Max(v, kv.Value) : kv.Value;
                if (maxToday.HasValue && maxAt.HasValue && maxAt.Value.ToLocalTime().Date == DateTime.Today)
                { MaxToday = maxToday; MaxTodayAt = maxAt.Value.ToLocalTime(); }
            }
        }

        Dictionary<string, double> Export()
        {
            lock (_lock) { _dirty = false; return _hours.ToDictionary(kv => kv.Key.ToString("o", CultureInfo.InvariantCulture), kv => Math.Round(kv.Value, 1)); }
        }

        /// <summary>Grava (arquivo temporário e troca, para nunca ficar pela metade). Chamado a cada minuto e ao sair/atualizar.</summary>
        public static void SaveAll()
        {
            try
            {
                EnsureLoaded();
                if (!Cpu._dirty && !Gpu._dirty && File.Exists(FilePath)) return;
                var d = new FileData
                {
                    Schema = Schema, Cpu = Cpu.Export(), Gpu = Gpu.Export(),
                    CpuMaxToday = Cpu.MaxToday, GpuMaxToday = Gpu.MaxToday,
                    CpuMaxTodayAt = Cpu.MaxToday.HasValue ? Cpu.MaxTodayAt.ToUniversalTime() : null,
                    GpuMaxTodayAt = Gpu.MaxToday.HasValue ? Gpu.MaxTodayAt.ToUniversalTime() : null,
                };
                lock (_fileLock)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                    var tmp = FilePath + ".tmp";
                    File.WriteAllText(tmp, JsonSerializer.Serialize(d));
                    File.Move(tmp, FilePath, true);
                }
            }
            catch (Exception ex) { Log.Write("temperaturas: não gravou (" + ex.Message + ")"); }
        }
    }
}
