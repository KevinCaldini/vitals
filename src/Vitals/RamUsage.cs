using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Vitals
{
    public enum RamCategory { Browsers, Games, Social, Dev, Media, System, Other }

    public sealed class RamApp
    {
        public string Key;          // nome do executável sem .exe, minúsculo
        public string Name;         // nome amigável
        public int Count;           // quantos processos
        public long Bytes;          // memória privada em uso (igual à coluna "Memória" do Gerenciador de Tarefas)
    }

    public sealed class RamGroup
    {
        public RamCategory Category;
        public long Bytes;
        public List<RamApp> Apps = new List<RamApp>();
    }

    public sealed class RamSample
    {
        public long Total, Available, Used;            // memória física
        public long Cached, CommitUsed, CommitLimit;
        public long Reserved;                          // instalada - visível ao Windows (vídeo integrado, firmware)
        public long ProcessesSum;                      // soma dos programas
        public List<RamGroup> Groups = new List<RamGroup>();
    }

    /// <summary>
    /// Quem está usando a memória. Uma única chamada ao Windows lista todos os processos com a
    /// "memória privada em uso" (o mesmo número da coluna Memória do Gerenciador de Tarefas),
    /// sem precisar abrir cada processo — então os protegidos do sistema também entram.
    /// Processos do mesmo programa (as dezenas do Chrome) viram uma linha só.
    /// </summary>
    public static class RamUsage
    {
        public static RamSample Read()
        {
            var s = new RamSample();
            var ms = new Native.MEMORYSTATUSEX();
            Native.GlobalMemoryStatusEx(ms);
            s.Total = (long)ms.ullTotalPhys;
            s.Available = (long)ms.ullAvailPhys;
            s.Used = s.Total - s.Available;
            try
            {
                var pi = new PERFORMANCE_INFORMATION { cb = (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>() };
                if (GetPerformanceInfo(out pi, pi.cb))
                {
                    long page = (long)(ulong)pi.PageSize;
                    s.Cached = (long)(ulong)pi.SystemCache * page;
                    s.CommitUsed = (long)(ulong)pi.CommitTotal * page;
                    s.CommitLimit = (long)(ulong)pi.CommitLimit * page;
                }
            }
            catch { }
            try { if (GetPhysicallyInstalledSystemMemory(out ulong kb) && kb > 0) s.Reserved = Math.Max(0, (long)kb * 1024 - s.Total); } catch { }

            var apps = new Dictionary<string, RamApp>(StringComparer.OrdinalIgnoreCase);
            var pids = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var (pid, image, bytes) in Processes())
            {
                if (pid == 0) continue; // "Ocioso" não usa memória
                string key = string.IsNullOrEmpty(image) ? "system" : Path.GetFileNameWithoutExtension(image).ToLowerInvariant();
                if (!apps.TryGetValue(key, out var a)) { apps[key] = a = new RamApp { Key = key }; pids[key] = pid; }
                a.Count++;
                a.Bytes += bytes;
            }
            s.ProcessesSum = apps.Values.Sum(a => a.Bytes);

            var groups = new Dictionary<RamCategory, RamGroup>();
            foreach (var a in apps.Values)
            {
                if (a.Bytes <= 0) continue;
                var (name, cat) = Identify(a.Key, pids[a.Key]);
                a.Name = name;
                if (!groups.TryGetValue(cat, out var g)) groups[cat] = g = new RamGroup { Category = cat };
                g.Apps.Add(a);
                g.Bytes += a.Bytes;
            }
            foreach (var g in groups.Values) g.Apps.Sort((x, y) => y.Bytes.CompareTo(x.Bytes));
            s.Groups = groups.Values.OrderByDescending(g => g.Bytes).ToList();
            return s;
        }

        // ---------------- lista de processos (NtQuerySystemInformation) ----------------

        static IEnumerable<(int Pid, string Image, long Bytes)> Processes()
        {
            int size = 1 << 20;
            IntPtr buf = IntPtr.Zero;
            var list = new List<(int, string, long)>();
            try
            {
                for (int tries = 0; tries < 6; tries++)
                {
                    buf = Marshal.AllocHGlobal(size);
                    int st = NtQuerySystemInformation(5 /* SystemProcessInformation */, buf, size, out int need);
                    if (st == 0) break;
                    Marshal.FreeHGlobal(buf); buf = IntPtr.Zero;
                    if (st != unchecked((int)0xC0000004)) return list; // não é "buffer pequeno"
                    size = Math.Max(size * 2, need + (1 << 16));
                }
                if (buf == IntPtr.Zero) return list;
                // estrutura SYSTEM_PROCESS_INFORMATION (64 bits)
                long off = 0;
                while (true)
                {
                    IntPtr p = buf + (int)off;
                    int next = Marshal.ReadInt32(p, 0);
                    long privateWs = Marshal.ReadInt64(p, 8);        // WorkingSetPrivateSize
                    ushort len = (ushort)Marshal.ReadInt16(p, 56);   // ImageName.Length (bytes)
                    IntPtr name = Marshal.ReadIntPtr(p, 64);         // ImageName.Buffer
                    int pid = (int)Marshal.ReadInt64(p, 80);         // UniqueProcessId
                    string image = len > 0 && name != IntPtr.Zero ? Marshal.PtrToStringUni(name, len / 2) : null;
                    if (pid == 4 && string.IsNullOrEmpty(image)) image = "System";
                    list.Add((pid, image, privateWs));
                    if (next == 0) break;
                    off += next;
                }
            }
            catch (Exception ex) { Log.Write("ram processos: " + ex.Message); }
            finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
            return list;
        }

        // ---------------- nome amigável e categoria ----------------

        static readonly Dictionary<string, (string Name, RamCategory Cat)> _cache = new Dictionary<string, (string, RamCategory)>(StringComparer.OrdinalIgnoreCase);

        static (string, RamCategory) Identify(string key, int pid)
        {
            lock (_cache) if (_cache.TryGetValue(key, out var hit)) return hit;
            string path = ImagePath(pid);
            var r = Classify(key, path);
            lock (_cache) _cache[key] = r;
            return r;
        }

        static string ImagePath(int pid)
        {
            IntPtr h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (h == IntPtr.Zero) return null; // protegido: tudo bem, fica pelo nome
            try
            {
                var sb = new StringBuilder(1024);
                int n = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString(0, n) : null;
            }
            finally { CloseHandle(h); }
        }

        /// <summary>Separa os programas em grupos. Fácil de aumentar: é só pôr o nome do executável na lista certa.</summary>
        public static (string Name, RamCategory Cat) Classify(string key, string path)
        {
            if (Known.TryGetValue(key, out var k)) return k;
            string lp = (path ?? "").ToLowerInvariant();
            string desc = null;
            try
            {
                if (path != null)
                {
                    var info = FileVersionInfo.GetVersionInfo(path);
                    desc = info.FileDescription?.Trim();
                    if (string.IsNullOrWhiteSpace(desc) || desc.Length > 40) desc = info.ProductName?.Trim();
                    if (string.IsNullOrWhiteSpace(desc) || desc.Length > 40) desc = null;
                }
            }
            catch { }
            string name = desc ?? (key.Length > 0 ? char.ToUpper(key[0]) + key.Substring(1) : key);

            RamCategory cat = RamCategory.Other;
            if (GameDirs.Any(g => lp.Contains(g)) || key.EndsWith("-win64-shipping") || key.EndsWith("-wingdk-shipping")) cat = RamCategory.Games;
            else if (key.StartsWith("jetbrains") || key.StartsWith("servicehub") || key.StartsWith("python") || key.StartsWith("node")) cat = RamCategory.Dev;
            else if (key.StartsWith("adobe") || lp.Contains(@"\adobe\")) cat = RamCategory.Media;
            else if (lp.StartsWith(@"c:\windows\") || lp.Contains(@"\windowsapps\microsoftwindows.") || lp.Contains(@"\nvidia corporation\") || lp.Contains(@"\amd\") || lp.Contains(@"\intel\") || lp.Contains(@"\realtek\"))
                cat = RamCategory.System;
            else if (path == null) cat = RamCategory.System; // o Windows não deixou nem ver o caminho: é do sistema
            return (name, cat);
        }

        static readonly string[] GameDirs = { @"\steamapps\", @"\epic games\", @"\riot games\", @"\xboxgames\", @"\gog galaxy\games\", @"\ea games\", @"\ubisoft game launcher\games\", @"\battle.net\", @"\games\" };

        static readonly Dictionary<string, (string, RamCategory)> Known = Build();

        static Dictionary<string, (string, RamCategory)> Build()
        {
            var d = new Dictionary<string, (string, RamCategory)>(StringComparer.OrdinalIgnoreCase);
            void Add(RamCategory c, params (string Key, string Name)[] items) { foreach (var (k, n) in items) d[k] = (n, c); }

            Add(RamCategory.Browsers,
                ("chrome", "Google Chrome"), ("msedge", "Microsoft Edge"), ("firefox", "Firefox"), ("brave", "Brave"),
                ("opera", "Opera"), ("opera_gx", "Opera GX"), ("vivaldi", "Vivaldi"), ("arc", "Arc"), ("zen", "Zen Browser"),
                ("librewolf", "LibreWolf"), ("waterfox", "Waterfox"), ("iexplore", "Internet Explorer"), ("chromium", "Chromium"),
                ("thorium", "Thorium"), ("floorp", "Floorp"), ("yandex", "Yandex Browser"));

            Add(RamCategory.Games,
                ("steam", "Steam"), ("steamwebhelper", "Steam"), ("steamservice", "Steam"),
                ("epicgameslauncher", "Epic Games"), ("epicwebhelper", "Epic Games"), ("epiconlineservices", "Epic Games"),
                ("riotclientservices", "Riot Client"), ("riotclientux", "Riot Client"), ("riotclientuxrender", "Riot Client"), ("riot client", "Riot Client"),
                ("leagueclient", "League of Legends"), ("leagueclientux", "League of Legends"), ("leagueclientuxrender", "League of Legends"), ("league of legends", "League of Legends"),
                ("valorant", "Valorant"), ("valorant-win64-shipping", "Valorant"), ("vgc", "Riot Vanguard"), ("vgtray", "Riot Vanguard"),
                ("battle.net", "Battle.net"), ("eadesktop", "EA app"), ("eabackgroundservice", "EA app"), ("easteamproxy", "EA app"),
                ("origin", "Origin"), ("upc", "Ubisoft Connect"), ("ubisoftconnect", "Ubisoft Connect"), ("uplaywebcore", "Ubisoft Connect"),
                ("galaxyclient", "GOG Galaxy"), ("galaxyclient helper", "GOG Galaxy"), ("xboxpcapp", "Xbox"), ("xboxapp", "Xbox"), ("gamingservices", "Xbox"),
                ("gamebar", "Xbox Game Bar"), ("gamebarftserver", "Xbox Game Bar"), ("playnite.desktopapp", "Playnite"), ("rockstarservice", "Rockstar Games"),
                ("hoyoplay", "HoYoPlay"), ("minecraft", "Minecraft"), ("javaw", "Java (Minecraft e outros)"),
                ("robloxplayerbeta", "Roblox"), ("robloxstudiobeta", "Roblox Studio"), ("cs2", "Counter-Strike 2"), ("dota2", "Dota 2"), ("fortniteclient-win64-shipping", "Fortnite"),
                ("r5apex", "Apex Legends"), ("gta5", "GTA V"), ("gta5_enhanced", "GTA V"), ("overwatch", "Overwatch"), ("rainbowsix", "Rainbow Six Siege"),
                ("eldenring", "Elden Ring"), ("cyberpunk2077", "Cyberpunk 2077"), ("rdr2", "Red Dead Redemption 2"), ("bg3", "Baldur's Gate 3"), ("bg3_dx11", "Baldur's Gate 3"));

            Add(RamCategory.Social,
                ("discord", "Discord"), ("discordptb", "Discord"), ("discordcanary", "Discord"), ("slack", "Slack"),
                ("ms-teams", "Microsoft Teams"), ("msteams", "Microsoft Teams"), ("teams", "Microsoft Teams"), ("whatsapp", "WhatsApp"), ("whatsapp.root", "WhatsApp"),
                ("telegram", "Telegram"), ("zoom", "Zoom"), ("cpthost", "Zoom"), ("skype", "Skype"), ("signal", "Signal"), ("element", "Element"),
                ("outlook", "Outlook"), ("olk", "Outlook"), ("thunderbird", "Thunderbird"), ("messenger", "Messenger"), ("teamspeak", "TeamSpeak"), ("ts3client_win64", "TeamSpeak"),
                ("mumble", "Mumble"), ("guilded", "Guilded"), ("instagram", "Instagram"));

            Add(RamCategory.Dev,
                ("code", "Visual Studio Code"), ("code - insiders", "VS Code Insiders"), ("cursor", "Cursor"), ("windsurf", "Windsurf"), ("devenv", "Visual Studio"),
                ("rider64", "JetBrains Rider"), ("idea64", "IntelliJ IDEA"), ("pycharm64", "PyCharm"), ("webstorm64", "WebStorm"), ("clion64", "CLion"),
                ("goland64", "GoLand"), ("phpstorm64", "PhpStorm"), ("rustrover64", "RustRover"), ("datagrip64", "DataGrip"), ("studio64", "Android Studio"),
                ("node", "Node.js"), ("python", "Python"), ("pythonw", "Python"), ("java", "Java"), ("dotnet", ".NET"), ("msbuild", "MSBuild"),
                ("docker desktop", "Docker Desktop"), ("com.docker.backend", "Docker Desktop"), ("com.docker.build", "Docker Desktop"), ("dockerd", "Docker"),
                ("vmmem", "Máquina virtual (WSL/Docker)"), ("vmmemwsl", "WSL"), ("wsl", "WSL"), ("wslhost", "WSL"), ("wslservice", "WSL"), ("wslrelay", "WSL"),
                ("windowsterminal", "Terminal do Windows"), ("wt", "Terminal do Windows"), ("openconsole", "Terminal do Windows"), ("powershell", "PowerShell"), ("pwsh", "PowerShell"),
                ("cmd", "Prompt de Comando"), ("git", "Git"), ("bash", "Git Bash"), ("sublime_text", "Sublime Text"), ("notepad++", "Notepad++"), ("postman", "Postman"),
                ("insomnia", "Insomnia"), ("githubdesktop", "GitHub Desktop"), ("ollama", "Ollama"), ("ollama_llama_server", "Ollama"), ("llama-server", "llama.cpp"),
                ("lm studio", "LM Studio"), ("unity", "Unity"), ("unity hub", "Unity Hub"), ("unrealeditor", "Unreal Engine"), ("godot", "Godot"),
                ("claude", "Claude"), ("chatgpt", "ChatGPT"), ("sqlservr", "SQL Server"), ("mysqld", "MySQL"), ("postgres", "PostgreSQL"), ("mongod", "MongoDB"),
                ("virtualboxvm", "VirtualBox"), ("vmware-vmx", "VMware"), ("vmware", "VMware"), ("qemu-system-x86_64", "QEMU"));

            Add(RamCategory.Media,
                ("spotify", "Spotify"), ("obs64", "OBS Studio"), ("obs32", "OBS Studio"), ("streamlabs obs", "Streamlabs"), ("photoshop", "Photoshop"),
                ("adobe premiere pro", "Premiere Pro"), ("afterfx", "After Effects"), ("illustrator", "Illustrator"), ("lightroom", "Lightroom"), ("indesign", "InDesign"),
                ("creative cloud", "Adobe Creative Cloud"), ("adobe desktop service", "Adobe Creative Cloud"), ("ccxprocess", "Adobe Creative Cloud"), ("acrobat", "Adobe Acrobat"),
                ("blender", "Blender"), ("vlc", "VLC"), ("resolve", "DaVinci Resolve"), ("figma", "Figma"), ("capcut", "CapCut"), ("audacity", "Audacity"),
                ("gimp-2.10", "GIMP"), ("gimp-3.0", "GIMP"), ("krita", "Krita"), ("inkscape", "Inkscape"), ("mpc-hc64", "MPC-HC"), ("mpc-be64", "MPC-BE"),
                ("potplayermini64", "PotPlayer"), ("wmplayer", "Windows Media Player"), ("music.ui", "Groove Música"), ("microsoft.media.player", "Media Player"),
                ("video.ui", "Filmes e TV"), ("applemusic", "Apple Music"), ("itunes", "iTunes"), ("tidal", "TIDAL"), ("deezer", "Deezer"), ("amazon music", "Amazon Music"),
                ("fl64", "FL Studio"), ("ableton live 12 suite", "Ableton Live"), ("reaper", "REAPER"), ("handbrake", "HandBrake"), ("clipchamp", "Clipchamp"),
                ("photos", "Fotos"), ("microsoft.photos", "Fotos"), ("canva", "Canva"), ("nvidia broadcast", "NVIDIA Broadcast"), ("medal", "Medal"));

            Add(RamCategory.System,
                ("system", "Sistema"), ("registry", "Registro do Windows"), ("memory compression", "Compressão de memória"), ("memcompression", "Compressão de memória"),
                ("secure system", "Sistema seguro"), ("smss", "Gerenciador de sessão"), ("csrss", "Processo do Windows"), ("wininit", "Inicialização do Windows"),
                ("winlogon", "Logon do Windows"), ("services", "Serviços do Windows"), ("lsass", "Segurança local (LSASS)"), ("lsaiso", "Segurança local (LSASS)"),
                ("svchost", "Serviços do Windows"), ("dwm", "Gerenciador de janelas"), ("explorer", "Explorador de Arquivos"), ("searchhost", "Pesquisa do Windows"),
                ("searchindexer", "Indexador de pesquisa"), ("searchprotocolhost", "Indexador de pesquisa"), ("searchfilterhost", "Indexador de pesquisa"),
                ("startmenuexperiencehost", "Menu Iniciar"), ("shellexperiencehost", "Experiência do Windows"), ("shellhost", "Experiência do Windows"),
                ("runtimebroker", "Agente de tempo de execução"), ("msmpeng", "Windows Defender"), ("mpdefendercoreservice", "Windows Defender"), ("nissrv", "Windows Defender"),
                ("securityhealthservice", "Segurança do Windows"), ("securityhealthsystray", "Segurança do Windows"), ("smartscreen", "SmartScreen"),
                ("audiodg", "Áudio do Windows"), ("fontdrvhost", "Fontes do Windows"), ("sihost", "Shell do Windows"), ("taskhostw", "Tarefas do Windows"),
                ("ctfmon", "Teclado e idioma"), ("textinputhost", "Teclado e idioma"), ("wmiprvse", "WMI"), ("spoolsv", "Impressão"), ("conhost", "Janela de console"),
                ("dllhost", "Host COM"), ("applicationframehost", "Host de apps"), ("lockapp", "Tela de bloqueio"), ("widgets", "Widgets"), ("widgetservice", "Widgets"),
                ("widgetboard", "Widgets"), ("tiworker", "Windows Update"), ("trustedinstaller", "Windows Update"), ("mousocoreworker", "Windows Update"),
                ("compattelrunner", "Telemetria do Windows"), ("sgrmbroker", "Monitor de integridade"), ("backgroundtaskhost", "Tarefas em segundo plano"),
                ("wudfhost", "Drivers de dispositivos"), ("dashost", "Dispositivos"), ("phoneexperiencehost", "Vincular ao Celular"), ("crossdeviceservice", "Vincular ao Celular"),
                ("systemsettings", "Configurações"), ("systemsettingsbroker", "Configurações"), ("msedgewebview2", "Edge WebView2 (usado por apps)"),
                ("onedrive", "OneDrive"), ("useroobebroker", "Configuração do Windows"), ("taskmgr", "Gerenciador de Tarefas"), ("vitals", "Vitals"),
                ("nvcontainer", "Driver NVIDIA"), ("nvdisplay.container", "Driver NVIDIA"), ("nvidia web helper", "Driver NVIDIA"), ("nvidia app", "NVIDIA App"),
                ("nvidia overlay", "NVIDIA App"), ("nvsphelper64", "NVIDIA App"), ("radeonsoftware", "AMD Software"), ("amdrsserv", "AMD Software"), ("atieclxx", "Driver AMD"),
                ("igfxem", "Driver Intel"), ("rtkauduservice64", "Áudio Realtek"), ("mdm", "Gerenciamento do dispositivo"), ("unsecapp", "WMI"), ("sppsvc", "Licença do Windows"),
                ("wlanext", "Wi-Fi"), ("searchapp", "Pesquisa do Windows"), ("cortana", "Cortana"), ("copilot", "Copilot"), ("gamebarpresencewriter", "Xbox Game Bar"));
            return d;
        }

        // ---------------- Windows ----------------

        [StructLayout(LayoutKind.Sequential)]
        struct PERFORMANCE_INFORMATION
        {
            public uint cb;
            public UIntPtr CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize;
            public uint HandleCount, ProcessCount, ThreadCount;
        }

        [DllImport("psapi.dll", SetLastError = true)] static extern bool GetPerformanceInfo(out PERFORMANCE_INFORMATION pi, uint cb);
        [DllImport("kernel32.dll")] static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalKb);
        [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int need);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
    }
}
