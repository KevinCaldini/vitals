using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Vitals
{
    /// <summary>
    /// Quanto cada programa está baixando e enviando agora.
    /// Usa o registro de eventos do próprio Windows (ETW, provedor Microsoft-Windows-Kernel-Network), o mesmo
    /// que o Monitor de Recursos usa: o Windows avisa cada pacote TCP/UDP com o número do processo e o tamanho.
    /// Só fica ligado com a tela Internet aberta; fechou, para.
    /// </summary>
    public static class NetAppMonitor
    {
        const string SessionName = "Vitals-Rede-Apps";
        static readonly Guid KernelNetwork = new Guid("7DD42A49-5329-4832-8DFD-43D979153A88");

        sealed class Counter { public long Down, Up; }
        static readonly ConcurrentDictionary<int, Counter> _bytes = new ConcurrentDictionary<int, Counter>();

        static readonly object _lock = new object();
        static ulong _session, _trace;
        static Thread _thread;
        static EventRecordCallback _cb;   // guardado para o coletor de lixo não apagar
        static IntPtr _props, _logfile, _name;
        public static bool Running { get; private set; }
        public static string Error { get; private set; }

        /// <summary>Liga a medição (fora da linha da tela). Pode chamar várias vezes.</summary>
        public static void Start()
        {
            lock (_lock)
            {
                if (Running) return;
                Error = null;
                if (!App.IsElevatedProcess) { Error = "admin"; return; }
                try
                {
                    StopStale();
                    _props = Props();
                    int r = StartTraceW(out _session, SessionName, _props);
                    if (r == 183) { StopStale(); r = StartTraceW(out _session, SessionName, _props); }
                    if (r != 0) throw new Exception("StartTrace " + r);
                    var g = KernelNetwork;
                    // palavras-chave 0x10 (IPv4) e 0x20 (IPv6): eventos de envio e recebimento TCP e UDP
                    r = EnableTraceEx2(_session, ref g, 1, 5, 0x30, 0, 0, IntPtr.Zero);
                    if (r != 0) throw new Exception("EnableTrace " + r);

                    _cb = OnEvent;
                    _name = Marshal.StringToHGlobalUni(SessionName);
                    _logfile = Marshal.AllocHGlobal(448);
                    for (int i = 0; i < 448; i += 8) Marshal.WriteInt64(_logfile, i, 0);
                    Marshal.WriteIntPtr(_logfile, 8, _name);                                  // LoggerName
                    Marshal.WriteInt32(_logfile, 28, 0x100 | 0x10000000);                     // REAL_TIME | EVENT_RECORD
                    Marshal.WriteIntPtr(_logfile, 424, Marshal.GetFunctionPointerForDelegate(_cb));
                    _trace = OpenTraceW(_logfile);
                    if (_trace == ulong.MaxValue) throw new Exception("OpenTrace " + Marshal.GetLastWin32Error());

                    var handle = _trace;
                    _thread = new Thread(() =>
                    {
                        try { ProcessTrace(new[] { handle }, 1, IntPtr.Zero, IntPtr.Zero); }
                        catch (Exception ex) { Log.Write("rede por app: " + ex.Message); }
                    }) { IsBackground = true, Name = "Vitals rede por app" };
                    _thread.Start();
                    Running = true;
                    Log.Write("rede por app: medição ligada");
                }
                catch (Exception ex)
                {
                    Error = "falha";
                    Log.Write("rede por app: não consegui ligar (" + ex.Message + ")");
                    StopLocked();
                }
            }
        }

        public static void Stop() { lock (_lock) StopLocked(); }

        static void StopLocked()
        {
            bool was = Running;
            Running = false;
            try { if (_trace != 0 && _trace != ulong.MaxValue) CloseTrace(_trace); } catch { }
            _trace = 0;
            try { if (_props != IntPtr.Zero) ControlTraceW(0, SessionName, _props, 1); } catch { }
            _session = 0;
            _thread?.Join(1500);
            _thread = null;
            if (_props != IntPtr.Zero) { Marshal.FreeHGlobal(_props); _props = IntPtr.Zero; }
            if (_logfile != IntPtr.Zero) { Marshal.FreeHGlobal(_logfile); _logfile = IntPtr.Zero; }
            if (_name != IntPtr.Zero) { Marshal.FreeHGlobal(_name); _name = IntPtr.Zero; }
            _bytes.Clear();
            if (was) Log.Write("rede por app: medição desligada");
        }

        // sessão que sobrou de uma vez em que o Vitals fechou sem desligar
        static void StopStale()
        {
            var p = Props();
            try { ControlTraceW(0, SessionName, p, 1); } catch { }
            Marshal.FreeHGlobal(p);
        }

        // EVENT_TRACE_PROPERTIES (120 bytes no Windows 64 bits) + o nome da sessão
        static IntPtr Props()
        {
            int size = 120 + 2 * 1024;
            var p = Marshal.AllocHGlobal(size);
            for (int i = 0; i < size; i += 8) Marshal.WriteInt64(p, i, 0);
            Marshal.WriteInt32(p, 0, size);              // Wnode.BufferSize
            Marshal.WriteInt32(p, 40, 1);                // Wnode.ClientContext = QPC
            Marshal.WriteInt32(p, 44, 0x00020000);       // WNODE_FLAG_TRACED_GUID
            Marshal.WriteInt32(p, 48, 64);               // BufferSize (KB)
            Marshal.WriteInt32(p, 64, 0x100);            // LogFileMode = REAL_TIME
            Marshal.WriteInt32(p, 68, 1);                // FlushTimer = 1 s
            Marshal.WriteInt32(p, 116, 120);             // LoggerNameOffset
            return p;
        }

        // chamado pelo Windows a cada pacote (na linha própria do ProcessTrace)
        static void OnEvent(IntPtr rec)
        {
            try
            {
                // EVENT_RECORD: ProviderId em 24, EventDescriptor.Id em 40, UserDataLength em 86, UserData em 96
                if (Marshal.ReadInt32(rec, 24) != 0x7DD42A49) return;
                int id = Marshal.ReadInt16(rec, 40);
                bool send, v6;
                switch (id)
                {
                    case 10: send = true; v6 = false; break;   // TCP enviado (IPv4)
                    case 11: send = false; v6 = false; break;  // TCP recebido (IPv4)
                    case 26: send = true; v6 = true; break;    // TCP enviado (IPv6)
                    case 27: send = false; v6 = true; break;   // TCP recebido (IPv6)
                    case 42: send = true; v6 = false; break;   // UDP enviado (IPv4)
                    case 43: send = false; v6 = false; break;  // UDP recebido (IPv4)
                    case 58: send = true; v6 = true; break;    // UDP enviado (IPv6)
                    case 59: send = false; v6 = true; break;   // UDP recebido (IPv6)
                    default: return;
                }
                int len = (ushort)Marshal.ReadInt16(rec, 86);
                var data = Marshal.ReadIntPtr(rec, 96);
                if (data == IntPtr.Zero || len < (v6 ? 40 : 16)) return;
                int pid = Marshal.ReadInt32(data, 0);
                int size = Marshal.ReadInt32(data, 4);
                if (size <= 0) return;
                // dentro do próprio PC (127.0.0.1 e ::1) não é internet
                if (!v6) { if (Marshal.ReadByte(data, 8) == 127 || Marshal.ReadByte(data, 12) == 127) return; }
                else if (IsLoop6(data, 8) || IsLoop6(data, 24)) return;
                var c = _bytes.GetOrAdd(pid, _ => new Counter());
                if (send) Interlocked.Add(ref c.Up, size); else Interlocked.Add(ref c.Down, size);
            }
            catch { }
        }

        static bool IsLoop6(IntPtr p, int off)
        {
            for (int i = 0; i < 15; i++) if (Marshal.ReadByte(p, off + i) != 0) return false;
            return Marshal.ReadByte(p, off + 15) == 1;
        }

        /// <summary>Bytes de cada processo desde a última chamada (e zera).</summary>
        public static Dictionary<int, (long Down, long Up)> Take()
        {
            var r = new Dictionary<int, (long, long)>();
            foreach (var kv in _bytes)
            {
                long d = Interlocked.Exchange(ref kv.Value.Down, 0), u = Interlocked.Exchange(ref kv.Value.Up, 0);
                if (d > 0 || u > 0) r[kv.Key] = (d, u);
                else _bytes.TryRemove(kv.Key, out _);
            }
            return r;
        }

        // ---------------- quem é cada processo ----------------

        public sealed class ProcInfo { public string Path, Key, Name; }
        static readonly ConcurrentDictionary<int, (ProcInfo Info, DateTime At)> _procs = new ConcurrentDictionary<int, (ProcInfo, DateTime)>();

        public static ProcInfo Identify(int pid)
        {
            if (_procs.TryGetValue(pid, out var hit) && (DateTime.Now - hit.At).TotalMinutes < 2) return hit.Info;
            ProcInfo info;
            if (pid == 4) info = new ProcInfo { Path = "System", Key = "system", Name = "Sistema do Windows" };
            else if (pid == 0) info = null;
            else
            {
                string path = ImagePath(pid);
                string key = path != null ? System.IO.Path.GetFileNameWithoutExtension(path).ToLowerInvariant() : null;
                if (key == null)
                {
                    try { using var p = Process.GetProcessById(pid); key = p.ProcessName.ToLowerInvariant(); } catch { }
                }
                if (key == null) info = null;
                else
                {
                    string name = key == "svchost" ? "Serviços do Windows" : RamUsage.Classify(key, path).Name;
                    info = new ProcInfo { Path = path, Key = path ?? key, Name = name };
                }
            }
            _procs[pid] = (info, DateTime.Now);
            return info;
        }

        static string ImagePath(int pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int n = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString(0, n) : null;
            }
            finally { CloseHandle(h); }
        }

        // ---------------- Windows ----------------

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void EventRecordCallback(IntPtr rec);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int StartTraceW(out ulong handle, string name, IntPtr props);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int ControlTraceW(ulong handle, string name, IntPtr props, uint code);
        [DllImport("advapi32.dll")] static extern int EnableTraceEx2(ulong handle, ref Guid provider, uint control, byte level, ulong any, ulong all, uint timeout, IntPtr param);
        [DllImport("advapi32.dll", SetLastError = true)] static extern ulong OpenTraceW(IntPtr logfile);
        [DllImport("advapi32.dll")] static extern int ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);
        [DllImport("advapi32.dll")] static extern int CloseTrace(ulong handle);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
    }

    /// <summary>
    /// Corta e libera a internet de um programa pelo Firewall do Windows (regras de entrada e saída com o
    /// caminho do executável). A placa de rede não é desligada. As regras levam o nome "Vitals_Block_..." e
    /// ficam anotadas nos ajustes do Vitals, para mostrar quem está cortado e liberar depois.
    /// </summary>
    public static class NetBlocker
    {
        public sealed class Blocked
        {
            public string Path { get; set; }
            public string Name { get; set; }
            public string Rule { get; set; }
        }

        public static List<Blocked> List
        {
            get
            {
                var s = Settings.Current;
                return s.BlockedApps ??= new List<Blocked>();
            }
        }

        public static Blocked Find(string path) =>
            path == null ? null : List.FirstOrDefault(b => string.Equals(b.Path, path, StringComparison.OrdinalIgnoreCase));

        static string RuleName(string name, string path)
        {
            var safe = new string((name ?? "App").Where(ch => char.IsLetterOrDigit(ch) || ch == ' ' || ch == '-' || ch == '.').ToArray()).Trim();
            if (safe.Length == 0) safe = "App";
            if (safe.Length > 40) safe = safe.Substring(0, 40).Trim();
            uint h = 2166136261;
            foreach (var ch in path.ToLowerInvariant()) { h ^= ch; h *= 16777619; }
            return $"Vitals_Block_{safe} ({h:x8})";
        }

        /// <summary>Corta a internet do programa. Roda fora da linha da tela. Devolve null se deu certo, ou o motivo.</summary>
        public static async Task<string> BlockAsync(string path, string name)
        {
            if (!App.IsElevatedProcess) return NeedAdmin;
            if (string.IsNullOrEmpty(path)) return "Não consegui ver onde este programa está instalado, então não dá para cortar.";
            var rule = RuleName(name, path);
            return await Task.Run(() =>
            {
                Netsh($"advfirewall firewall delete rule name=\"{rule}\"");
                bool ok = Netsh($"advfirewall firewall add rule name=\"{rule}\" dir=out action=block program=\"{path}\" enable=yes profile=any") == 0
                       && Netsh($"advfirewall firewall add rule name=\"{rule}\" dir=in action=block program=\"{path}\" enable=yes profile=any") == 0;
                if (!ok)
                {
                    Netsh($"advfirewall firewall delete rule name=\"{rule}\"");
                    return "O Firewall do Windows não aceitou a regra. Confira se ele está ligado.";
                }
                lock (List)
                {
                    List.RemoveAll(b => string.Equals(b.Path, path, StringComparison.OrdinalIgnoreCase));
                    List.Add(new Blocked { Path = path, Name = name, Rule = rule });
                    Settings.Current.Save();
                }
                Log.Write($"rede por app: internet cortada de {name}");
                return null;
            });
        }

        public static async Task<string> UnblockAsync(Blocked b)
        {
            if (!App.IsElevatedProcess) return NeedAdmin;
            return await Task.Run(() =>
            {
                Netsh($"advfirewall firewall delete rule name=\"{b.Rule}\"");
                // conferência: a regra sumiu mesmo?
                if (RuleExists(b.Rule)) return "O Firewall do Windows não deixou tirar a regra.";
                lock (List)
                {
                    List.RemoveAll(x => x.Rule == b.Rule);
                    Settings.Current.Save();
                }
                Log.Write($"rede por app: internet liberada de {b.Name}");
                return null;
            });
        }

        /// <summary>Confere com o Firewall quem ainda está cortado (alguém pode ter tirado a regra por fora).</summary>
        public static void Reconcile()
        {
            if (!App.IsElevatedProcess) return;
            List<Blocked> copy;
            lock (List) copy = List.ToList();
            var gone = copy.Where(b => !RuleExists(b.Rule)).ToList();
            if (gone.Count == 0) return;
            lock (List)
            {
                foreach (var g in gone) List.RemoveAll(x => x.Rule == g.Rule);
                Settings.Current.Save();
            }
        }

        public const string NeedAdmin = "Para cortar a internet de um programa o Vitals precisa estar aberto como administrador. Feche e abra o Vitals pelo atalho dele (ele pede a permissão do Windows).";

        static bool RuleExists(string rule) => Netsh($"advfirewall firewall show rule name=\"{rule}\"") == 0;

        static int Netsh(string args)
        {
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"), args)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                };
                using var p = Process.Start(psi);
                p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } return -1; }
                return p.ExitCode;
            }
            catch (Exception ex) { Log.Write("netsh: " + ex.Message); return -1; }
        }
    }

    /// <summary>Separa as peças internas do Windows (que merecem um aviso antes de cortar) dos programas comuns.</summary>
    public static class SystemProcess
    {
        static readonly HashSet<string> CoreNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "system", "svchost", "lsass", "wininit", "services", "csrss", "smss", "winlogon", "msmpeng", "nissrv", "mpdefendercoreservice",
            "searchindexer", "spoolsv", "dashost", "dllhost", "taskhostw", "sihost", "explorer", "lsaiso", "wlanext", "dwm", "fontdrvhost",
            "registry", "memory compression", "securityhealthservice", "sgrmbroker", "wuauclt", "usoclient", "trustedinstaller", "tiworker", "mousocoreworker",
        };

        public static bool IsCore(string path, string key)
        {
            var name = key != null && key.Contains('\\') ? System.IO.Path.GetFileNameWithoutExtension(key) : key;
            if (name != null && CoreNames.Contains(name)) return true;
            if (path == null) return true;   // o Windows não deixou ver o caminho: é processo protegido do sistema
            if (path == "System") return true;
            var lp = path.ToLowerInvariant();
            var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows).ToLowerInvariant().TrimEnd('\\') + "\\";
            // System32, SysWOW64 e o antivírus do Windows. Apps da Microsoft da Loja (Fotos, Copilot...) ficam de fora
            if (lp.StartsWith(win + "system32\\") || lp.StartsWith(win + "syswow64\\") || lp.StartsWith(win + "systemapps\\")) return true;
            if (lp.Contains(@"\microsoft\windows defender\")) return true;
            return false;
        }
    }
}
