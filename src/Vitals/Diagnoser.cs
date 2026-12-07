using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Vitals
{
    public enum Severity { Ok = 0, Info = 1, Warn = 2, High = 3 }

    public sealed class Finding
    {
        public Severity Level;
        public string Title;      // frase curta: o culpado
        public string Text;       // explicação simples
        public string Tip;        // o que fazer
        public string ActionLabel;
        public Action Action;
        public string ConfirmLabel;   // se tiver, o botão pede um segundo clique antes de agir
        public double Score;      // para ordenar
    }

    public sealed class Diagnosis
    {
        public string Headline;
        public string Summary;
        public Severity Level;
        public List<Finding> Findings = new List<Finding>();
    }

    /// <summary>
    /// "Por que o PC está lento?": observa o PC por alguns segundos e explica o culpado em português simples.
    /// </summary>
    public static class Diagnoser
    {
        sealed class ProcSample
        {
            public int Pid;
            public string Name;
            public TimeSpan Cpu;
            public ulong Io;
            public long Mem;
        }

        sealed class AppUsage
        {
            public string Key;        // nome do processo (chrome, msedge...)
            public string Friendly;   // "Google Chrome"
            public double CpuPct;     // % do processador inteiro
            public double IoMBps;     // MB/s lidos + gravados
            public double MemGb;
            public int Count;
            public bool HasWindow;
            public List<int> Pids = new List<int>();
        }

        public static Task<Diagnosis> RunAsync(Snapshot hw, int sampleMs = 2000)
            => Task.Run(() => Run(hw, sampleMs));

        static Diagnosis Run(Snapshot hw, int sampleMs)
        {
            var apps = SampleApps(sampleMs);
            var d = new Diagnosis();
            var f = d.Findings;

            // ---------- Processador ----------
            double cpu = hw?.CpuLoad ?? apps.Sum(a => a.CpuPct);
            var topCpu = apps.OrderByDescending(a => a.CpuPct).FirstOrDefault();
            if (cpu >= 75 || (topCpu != null && topCpu.CpuPct >= 40))
            {
                var lvl = cpu >= 90 ? Severity.High : Severity.Warn;
                if (topCpu != null && topCpu.CpuPct >= Math.Max(20, cpu * 0.35))
                {
                    var known = Known(topCpu.Key);
                    f.Add(new Finding
                    {
                        Level = lvl,
                        Score = cpu + topCpu.CpuPct,
                        Title = Cap($"{topCpu.Friendly} está usando {Pct(topCpu.CpuPct)} do processador"),
                        Text = known?.Text ?? $"O processador inteiro está em {Pct(cpu)}, e esse programa é o que mais gasta agora.",
                        Tip = known?.Tip ?? (topCpu.HasWindow ? "Se você não está usando esse programa, feche ele." : "Se isso continuar por muito tempo, abra o Gerenciador de Tarefas e veja se dá para fechar."),
                        ActionLabel = known == null && topCpu.HasWindow ? $"Fechar {Short(topCpu.Friendly)}" : null,
                        Action = known == null && topCpu.HasWindow ? CloseApp(topCpu) : null,
                    });
                }
                else
                {
                    var top3 = apps.OrderByDescending(a => a.CpuPct).Take(3).Where(a => a.CpuPct >= 3).Select(a => a.Friendly).ToList();
                    f.Add(new Finding
                    {
                        Level = lvl,
                        Score = cpu,
                        Title = $"O processador está em {Pct(cpu)}",
                        Text = "Não é um programa só: são vários juntos" + (top3.Count > 0 ? ", principalmente " + JoinPt(top3) + "." : "."),
                        Tip = "Feche os programas que você não está usando agora.",
                    });
                }
            }

            // ---------- Memória ----------
            double ram = hw?.RamPct ?? 0;
            if (ram >= 80)
            {
                var topMem = apps.OrderByDescending(a => a.MemGb).Take(3).Where(a => a.MemGb >= 0.3).ToList();
                bool browser = topMem.Any(a => IsBrowser(a.Key));
                var big = topMem.FirstOrDefault();
                f.Add(new Finding
                {
                    Level = ram >= 90 ? Severity.High : Severity.Warn,
                    Score = ram + 10,
                    Title = $"A memória RAM está quase cheia ({Pct(ram)})",
                    Text = "Quando a RAM enche, o Windows passa a usar o disco no lugar dela, e o disco é muito mais lento. " +
                           (topMem.Count > 0 ? "Quem mais ocupa: " + JoinPt(topMem.Select(a => $"{a.Friendly} ({Gb(a.MemGb)})").ToList()) + "." : "") +
                           (big != null && Known(big.Key) != null ? " " + Known(big.Key).Text : ""),
                    Tip = big != null && Known(big.Key) != null ? Known(big.Key).Tip
                        : browser ? "Abas do navegador gastam muita memória. Feche as abas que você não está usando."
                                  : "Feche os programas que você não está usando agora.",
                    ActionLabel = big != null && big.HasWindow && !IsBrowser(big.Key) && Known(big.Key) == null ? $"Fechar {Short(big.Friendly)}" : null,
                    Action = big != null && big.HasWindow && !IsBrowser(big.Key) && Known(big.Key) == null ? CloseApp(big) : null,
                });
            }

            // ---------- Disco ----------
            foreach (var disk in hw?.Disks ?? new List<DiskMetric>())
            {
                if (!(disk.Activity >= 85)) continue;
                var topIo = apps.OrderByDescending(a => a.IoMBps).FirstOrDefault(a => a.IoMBps >= 1);
                var known = topIo != null ? Known(topIo.Key) : null;
                string where = disk.Letters.Count > 0 ? $"({string.Join(" ", disk.Letters.Select(c => c + ":"))})" : "";
                f.Add(new Finding
                {
                    Level = Severity.High,
                    Score = 95 + (disk.IsHdd ? 5 : 0),
                    Title = $"O {(disk.IsHdd ? "HD" : "SSD")} {where} está trabalhando no máximo".Replace("  ", " "),
                    Text = (topIo != null ? $"Quem mais lê e grava agora é {topIo.Friendly} ({topIo.IoMBps:0} MB/s). " : "") +
                           (known?.Text ?? "Enquanto o disco está ocupado, tudo que precisa dele espera na fila.") +
                           (disk.IsHdd ? " HDs são bem mais lentos que SSDs, então sentem isso mais." : ""),
                    Tip = known?.Tip ?? (disk.IsHdd ? "Espere terminar. Se acontecer sempre, vale instalar o Windows e os programas no SSD." : "Espere terminar ou feche o programa que está usando o disco."),
                });
            }

            // ---------- Temperatura ----------
            if (hw != null && hw.CpuTemp >= (Settings.Current.CpuTempLimit ?? hw.CpuLimitAuto))
                f.Add(new Finding
                {
                    Level = Severity.High, Score = 90,
                    Title = $"O processador está muito quente ({hw.CpuTemp:0} °C)",
                    Text = "Quando esquenta demais, o processador diminui a velocidade sozinho para se proteger, e o PC fica lento.",
                    Tip = "Veja se os fans estão girando, limpe a poeira do gabinete e deixe espaço para o ar circular.",
                });
            if (hw != null && hw.GpuTemp >= (Settings.Current.GpuTempLimit ?? hw.GpuLimitAuto))
                f.Add(new Finding
                {
                    Level = Severity.Warn, Score = 80,
                    Title = $"A placa de vídeo está muito quente ({hw.GpuTemp:0} °C)",
                    Text = "Quente assim, a placa de vídeo diminui a velocidade e os jogos podem travar.",
                    Tip = "Limpe a poeira dos fans da placa e deixe o gabinete bem ventilado.",
                });

            // ---------- Espaço no C: ----------
            try
            {
                var c = new DriveInfo("C");
                if (c.IsReady)
                {
                    double freeGb = c.AvailableFreeSpace / (1024.0 * 1024 * 1024);
                    double pctFree = (double)c.AvailableFreeSpace / c.TotalSize * 100;
                    if (freeGb < 15 || pctFree < 8)
                        f.Add(new Finding
                        {
                            Level = freeGb < 5 ? Severity.High : Severity.Warn,
                            Score = freeGb < 5 ? 88 : 60,
                            Title = $"Pouco espaço no disco C: ({Gb(freeGb)} livres)",
                            Text = "O Windows precisa de espaço livre no C: para funcionar bem, atualizar e usar como memória extra.",
                            Tip = "Apague arquivos que não usa ou rode a Limpeza de Disco.",
                            ActionLabel = "Abrir Limpeza de Disco",
                            Action = () => Start("cleanmgr.exe", "/d C"),
                        });
                }
            }
            catch { }

            // ---------- Tempo ligado ----------
            double days = Environment.TickCount64 / 1000.0 / 3600 / 24;
            if (days >= 7)
                f.Add(new Finding
                {
                    Level = Severity.Info, Score = 30,
                    Title = $"O PC está ligado há {Math.Floor(days):0} dias sem reiniciar",
                    Text = "Com o tempo, programas e o próprio Windows vão acumulando memória e coisas presas.",
                    Tip = "Reinicie o PC. O \"Desligar\" normal não zera isso, porque a Inicialização Rápida do Windows guarda o sistema para ligar mais rápido. O \"Reiniciar\" zera de verdade. Salve seus arquivos antes.",
                    ActionLabel = "Reiniciar o PC",
                    ConfirmLabel = "Clique de novo para reiniciar agora",
                    Action = () => Start("shutdown.exe", "/r /t 5 /c \"O Vitals vai reiniciar o PC em 5 segundos.\""),
                });

            // ---------- Programas do Windows trabalhando (mesmo sem estourar) ----------
            if (f.All(x => x.Level < Severity.Warn))
            {
                var busySys = apps.Where(a => Known(a.Key) != null && (a.CpuPct >= 10 || a.IoMBps >= 15)).OrderByDescending(a => a.CpuPct + a.IoMBps).FirstOrDefault();
                if (busySys != null)
                {
                    var k = Known(busySys.Key);
                    f.Add(new Finding { Level = Severity.Info, Score = 40, Title = Cap($"{busySys.Friendly} está trabalhando agora"), Text = k.Text, Tip = k.Tip });
                }
            }

            f.Sort((a, b) => b.Score.CompareTo(a.Score));
            d.Level = f.Count > 0 ? f.Max(x => x.Level) : Severity.Ok;

            if (d.Level >= Severity.Warn)
            {
                d.Headline = "Encontrei o culpado";
                d.Summary = f[0].Title + ".";
            }
            else
            {
                d.Headline = "Está tudo tranquilo agora";
                var top = apps.OrderByDescending(a => a.CpuPct).FirstOrDefault();
                d.Summary = $"Processador em {Pct(cpu)}, memória em {Pct(ram)}" +
                            (top != null && top.CpuPct >= 2 ? $". O programa que mais usa agora é {top.Friendly} ({Pct(top.CpuPct)})." : ".") +
                            " Se o PC ficar lento de novo, clique em \"Analisar de novo\" na hora que acontecer.";
            }
            return d;
        }

        // ---------------- amostragem dos programas ----------------

        static List<AppUsage> SampleApps(int ms)
        {
            var a = Snap();
            var sw = Stopwatch.StartNew();
            Thread.Sleep(ms);
            var b = Snap();
            double secs = sw.Elapsed.TotalSeconds;
            int cores = Environment.ProcessorCount;
            int me = Environment.ProcessId;

            var byName = new Dictionary<string, AppUsage>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in b.Values)
            {
                if (p.Pid == 0 || p.Pid == me || p.Name.Equals("Idle", StringComparison.OrdinalIgnoreCase) || p.Name.Equals("Vitals", StringComparison.OrdinalIgnoreCase)) continue;
                a.TryGetValue(p.Pid, out var old);
                double cpu = old != null ? Math.Max(0, (p.Cpu - old.Cpu).TotalSeconds) / secs / cores * 100 : 0;
                double io = old != null && p.Io >= old.Io ? (p.Io - old.Io) / secs / (1024.0 * 1024) : 0;
                if (!byName.TryGetValue(p.Name, out var app))
                    byName[p.Name] = app = new AppUsage { Key = p.Name, Friendly = p.Name };
                app.CpuPct += cpu;
                app.IoMBps += io;
                app.MemGb += p.Mem / (1024.0 * 1024 * 1024);
                app.Count++;
                app.Pids.Add(p.Pid);
            }
            var list = byName.Values.ToList();
            // nomes amigáveis e janelas só para os que importam (é mais lento)
            var interesting = list.OrderByDescending(x => x.CpuPct).Take(6)
                .Concat(list.OrderByDescending(x => x.MemGb).Take(6))
                .Concat(list.OrderByDescending(x => x.IoMBps).Take(4)).Distinct();
            foreach (var app in interesting)
            {
                app.Friendly = FriendlyName(app);
                app.HasWindow = app.Pids.Any(HasMainWindow);
            }
            return list;
        }

        static Dictionary<int, ProcSample> Snap()
        {
            var dict = new Dictionary<int, ProcSample>();
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    var s = new ProcSample { Pid = p.Id, Name = p.ProcessName };
                    try { s.Cpu = p.TotalProcessorTime; } catch { }
                    try { s.Mem = p.WorkingSet64; } catch { }
                    try
                    {
                        if (GetProcessIoCounters(p.Handle, out var io)) s.Io = io.ReadTransferCount + io.WriteTransferCount;
                    }
                    catch { }
                    dict[p.Id] = s;
                }
            }
            return dict;
        }

        static bool HasMainWindow(int pid)
        {
            try { using var p = Process.GetProcessById(pid); return p.MainWindowHandle != IntPtr.Zero; } catch { return false; }
        }

        static string FriendlyName(AppUsage app)
        {
            var k = Known(app.Key);
            if (k?.Name != null) return k.Name;
            foreach (var pid in app.Pids.Take(3))
            {
                try
                {
                    using var p = Process.GetProcessById(pid);
                    var desc = p.MainModule?.FileVersionInfo?.FileDescription;
                    if (!string.IsNullOrWhiteSpace(desc) && desc.Length <= 40) return desc.Trim();
                }
                catch { }
            }
            return app.Key;
        }

        static Action CloseApp(AppUsage app) => () =>
        {
            // fecha como se clicasse no X: se tiver algo sem salvar, o próprio programa pergunta
            foreach (var pid in app.Pids)
            {
                try { using var p = Process.GetProcessById(pid); if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow(); } catch { }
            }
        };

        // ---------------- programas conhecidos ----------------

        sealed class KnownApp { public string Name, Text, Tip; }

        static readonly Dictionary<string, KnownApp> KnownApps = new Dictionary<string, KnownApp>(StringComparer.OrdinalIgnoreCase)
        {
            ["MsMpEng"] = new KnownApp { Name = "o antivírus do Windows (Defender)", Text = "O antivírus do Windows está verificando os arquivos do PC.", Tip = "É normal e passa sozinho. Espere alguns minutos." },
            ["MpDefenderCoreService"] = new KnownApp { Name = "o antivírus do Windows (Defender)", Text = "O antivírus do Windows está verificando os arquivos do PC.", Tip = "É normal e passa sozinho. Espere alguns minutos." },
            ["TiWorker"] = new KnownApp { Name = "o Windows Update", Text = "O Windows está instalando atualizações em segundo plano.", Tip = "Espere terminar. Depois, reinicie o PC se ele pedir." },
            ["TrustedInstaller"] = new KnownApp { Name = "o Windows Update", Text = "O Windows está instalando atualizações em segundo plano.", Tip = "Espere terminar. Depois, reinicie o PC se ele pedir." },
            ["MoUsoCoreWorker"] = new KnownApp { Name = "o Windows Update", Text = "O Windows está procurando ou baixando atualizações.", Tip = "Espere terminar. Depois, reinicie o PC se ele pedir." },
            ["wuauclt"] = new KnownApp { Name = "o Windows Update", Text = "O Windows está procurando ou baixando atualizações.", Tip = "Espere terminar. Depois, reinicie o PC se ele pedir." },
            ["SearchIndexer"] = new KnownApp { Name = "a pesquisa do Windows", Text = "O Windows está organizando os arquivos para a pesquisa ficar rápida.", Tip = "Costuma passar sozinho em alguns minutos." },
            ["SearchProtocolHost"] = new KnownApp { Name = "a pesquisa do Windows", Text = "O Windows está organizando os arquivos para a pesquisa ficar rápida.", Tip = "Costuma passar sozinho em alguns minutos." },
            ["Memory Compression"] = new KnownApp { Name = "a compressão de memória do Windows", Text = "O Windows está espremendo a memória porque a RAM está cheia.", Tip = "Feche programas e abas que você não está usando." },
            ["System"] = new KnownApp { Name = "o próprio Windows (Sistema)", Text = "O núcleo do Windows está trabalhando, normalmente com o disco ou um driver.", Tip = "Se durar muito, reinicie o PC. Se acontecer sempre, atualize os drivers." },
            ["dwm"] = new KnownApp { Name = "o desenho das janelas do Windows", Text = "O Windows está gastando para desenhar as janelas e efeitos na tela.", Tip = "Se acontecer sempre, atualize o driver da placa de vídeo." },
            ["OneDrive"] = new KnownApp { Name = "o OneDrive", Text = "O OneDrive está sincronizando arquivos com a nuvem.", Tip = "Espere terminar, ou pause a sincronização no ícone do OneDrive." },
            ["CompatTelRunner"] = new KnownApp { Name = "a telemetria do Windows", Text = "O Windows está coletando informações de compatibilidade.", Tip = "Passa sozinho em alguns minutos." },
            ["explorer"] = new KnownApp { Name = "o Explorador de Arquivos", Text = "O Explorador de Arquivos (que também desenha a barra de tarefas) está trabalhando, por exemplo copiando arquivos ou gerando miniaturas.", Tip = "Espere terminar. Se travar, reinicie o Explorador pelo Gerenciador de Tarefas." },
            ["vmmem"] = new KnownApp { Name = "uma máquina virtual (WSL, Docker ou Android)", Text = "Esse \"vmmem\" é a máquina virtual do WSL, do Docker Desktop ou do Subsistema Android. Ela reserva um bloco grande de memória e nem sempre devolve quando você para de usar.", Tip = "Se não está usando, feche o Docker Desktop, ou abra o Terminal e rode \"wsl --shutdown\". A memória volta na hora." },
            ["VmmemWSL"] = new KnownApp { Name = "o WSL (Linux dentro do Windows)", Text = "O WSL reserva um bloco grande de memória e nem sempre devolve quando você para de usar.", Tip = "Se não está usando, abra o Terminal e rode \"wsl --shutdown\". A memória volta na hora." },
            ["ollama"] = new KnownApp { Name = "o Ollama (IA no seu PC)", Text = "O Ollama deixa o modelo de IA carregado na memória por um tempo depois do uso, para responder mais rápido.", Tip = "Se não está usando, feche o Ollama pelo ícone dele perto do relógio." },
            ["ollama_llama_server"] = new KnownApp { Name = "o Ollama (IA no seu PC)", Text = "O Ollama deixa o modelo de IA carregado na memória por um tempo depois do uso, para responder mais rápido.", Tip = "Se não está usando, feche o Ollama pelo ícone dele perto do relógio." },
            ["llama-server"] = new KnownApp { Name = "o Ollama (IA no seu PC)", Text = "O Ollama deixa o modelo de IA carregado na memória por um tempo depois do uso, para responder mais rápido.", Tip = "Se não está usando, feche o Ollama pelo ícone dele perto do relógio." },
            ["svchost"] = new KnownApp { Name = "serviços do Windows", Text = "Algum serviço interno do Windows está trabalhando.", Tip = "Normalmente passa sozinho. Se durar muito, reinicie o PC." },
            ["audiodg"] = new KnownApp { Name = "o áudio do Windows", Text = "O Windows está processando o som, às vezes por efeitos de áudio.", Tip = "Se durar muito, desative os efeitos de som do dispositivo." },
        };

        static KnownApp Known(string key) => key != null && KnownApps.TryGetValue(key, out var k) ? k : null;

        static bool IsBrowser(string key) =>
            new[] { "chrome", "msedge", "firefox", "opera", "brave", "vivaldi" }.Contains(key, StringComparer.OrdinalIgnoreCase);

        // ---------------- texto ----------------

        static string Pct(double v) => Math.Round(Math.Clamp(v, 0, 100)).ToString("0") + "%";
        static string Gb(double gb) => (gb >= 10 ? gb.ToString("0") : gb.ToString("0.0", new System.Globalization.CultureInfo("pt-BR"))) + " GB";
        static string Cap(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0]) + s.Substring(1);
        static string Short(string s) => s.Length > 22 ? s.Substring(0, 21) + "…" : s;

        static string JoinPt(List<string> items)
        {
            if (items.Count == 0) return "";
            if (items.Count == 1) return items[0];
            return string.Join(", ", items.Take(items.Count - 1)) + " e " + items[^1];
        }

        public static void Start(string file, string args = null)
        {
            try { Process.Start(new ProcessStartInfo(file, args ?? "") { UseShellExecute = true }); } catch { }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct IO_COUNTERS
        {
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
            public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetProcessIoCounters(IntPtr hProcess, out IO_COUNTERS lpIoCounters);
    }
}
