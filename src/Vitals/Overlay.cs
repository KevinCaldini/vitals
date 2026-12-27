using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Vitals
{
    // ======================================================================
    // Ajustes do overlay: %LocalAppData%\Vitals\overlay.json
    // ======================================================================
    public sealed class OverlaySettings
    {
        public int Schema { get; set; } = 1;
        public bool Cpu { get; set; }
        public bool Gpu { get; set; }
        public bool Ram { get; set; }
        public int Corner { get; set; }                 // versão antiga (só 4 cantos): 0 sup. esq., 1 sup. dir., 2 inf. esq., 3 inf. dir.
        public int? Position { get; set; }              // grade 3×3: 0..8 (linha × 3 + coluna); 0 = superior esquerdo
        public string BgColor { get; set; } = "#000000";
        public double BgOpacity { get; set; } = 0.55;   // 0 a 1
        public double Scale { get; set; } = 1.0;        // tamanho do texto (0,7 a 2,0)
        public string FpsColor { get; set; } = "#6CCB5F";
        public string CpuColor { get; set; } = "#4CC2FF";
        public string GpuColor { get; set; } = "#C9A0FF";
        public string RamColor { get; set; } = "#FFB04C";

        public bool AnyOn => Cpu || Gpu || Ram;

        static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vitals");
        static string FilePath => Path.Combine(Dir, "overlay.json");

        static OverlaySettings _current;
        public static OverlaySettings Current => _current ??= Load();

        static OverlaySettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var s = JsonSerializer.Deserialize<OverlaySettings>(File.ReadAllText(FilePath));
                    if (s != null)
                    {
                        s.Scale = Math.Max(0.7, Math.Min(2.0, s.Scale <= 0 ? 1 : s.Scale));
                        s.Corner = Math.Max(0, Math.Min(3, s.Corner));
                        // quem escolheu um canto na versão de 4 cantos continua no mesmo lugar
                        if (s.Position == null) s.Position = s.Corner switch { 1 => 2, 2 => 6, 3 => 8, _ => 0 };
                        s.Position = Math.Max(0, Math.Min(8, s.Position.Value));
                        s.BgOpacity = Math.Max(0, Math.Min(1, s.BgOpacity));
                        if (string.IsNullOrWhiteSpace(s.BgColor)) s.BgColor = "#000000";
                        return s;
                    }
                }
            }
            catch (Exception ex) { Log.Write("overlay: ajustes com defeito, usando o padrão (" + ex.Message + ")"); }
            return new OverlaySettings { Position = 0 };
        }

        public int Pos => Position ?? 0;

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, FilePath, true);
            }
            catch (Exception ex) { Log.Write("overlay: não consegui salvar (" + ex.Message + ")"); }
        }
    }

    // ======================================================================
    // Sessão de eventos do Windows (ETW) em tempo real, genérica
    // ======================================================================
    public sealed class EtwRealtime
    {
        readonly string _name;
        readonly (Guid Provider, byte Level, ulong Keywords, ushort[] Ids)[] _providers;
        readonly Action<IntPtr> _onEvent;
        ulong _session, _trace;
        Thread _thread;
        Callback _cb;
        IntPtr _props, _logfile, _namePtr;
        public bool Running { get; private set; }

        public EtwRealtime(string name, Action<IntPtr> onEvent, params (Guid, byte, ulong, ushort[])[] providers)
        {
            _name = name; _onEvent = onEvent; _providers = providers;
        }

        public void Start()
        {
            if (Running) return;
            try
            {
                StopNamed(_name);
                _props = Props();
                int r = StartTraceW(out _session, _name, _props);
                if (r == 183) { StopNamed(_name); r = StartTraceW(out _session, _name, _props); }
                if (r != 0) throw new Exception("StartTrace " + r);
                foreach (var (prov, level, kw, ids) in _providers)
                {
                    var g = prov;
                    int e = -1;
                    if (ids != null && ids.Length > 0)
                    {
                        // só os eventos que interessam (o provedor tem muitos outros): bem menos trabalho para a CPU
                        var par = FilterParams(ids, out var f1, out var f2);
                        try { e = EnableTraceEx2(_session, ref g, 1, level, kw, 0, 0, par); }
                        finally { Marshal.FreeHGlobal(par); Marshal.FreeHGlobal(f1); Marshal.FreeHGlobal(f2); }
                        if (e != 0) Log.Write($"{_name}: filtro de eventos recusado ({e}), ligando sem filtro");
                    }
                    if (e != 0) e = EnableTraceEx2(_session, ref g, 1, level, kw, 0, 0, IntPtr.Zero);
                    Log.Write(e == 0 ? $"{_name}: provedor {prov} ligado" : $"{_name}: provedor {prov} não ligou ({e})");
                }
                _cb = rec => { try { _onEvent(rec); } catch { } };
                _namePtr = Marshal.StringToHGlobalUni(_name);
                _logfile = Marshal.AllocHGlobal(448);
                for (int i = 0; i < 448; i += 8) Marshal.WriteInt64(_logfile, i, 0);
                Marshal.WriteIntPtr(_logfile, 8, _namePtr);
                Marshal.WriteInt32(_logfile, 28, 0x100 | 0x10000000);   // tempo real, EVENT_RECORD
                Marshal.WriteIntPtr(_logfile, 424, Marshal.GetFunctionPointerForDelegate(_cb));
                _trace = OpenTraceW(_logfile);
                if (_trace == ulong.MaxValue) throw new Exception("OpenTrace " + Marshal.GetLastWin32Error());
                var h = _trace;
                _thread = new Thread(() => { try { ProcessTrace(new[] { h }, 1, IntPtr.Zero, IntPtr.Zero); } catch { } })
                { IsBackground = true, Name = _name };
                _thread.Start();
                Running = true;
            }
            catch (Exception ex)
            {
                Log.Write($"{_name}: não consegui ligar ({ex.Message})");
                Stop();
                throw;
            }
        }

        public void Stop()
        {
            Running = false;
            try { if (_trace != 0 && _trace != ulong.MaxValue) CloseTrace(_trace); } catch { }
            _trace = 0;
            try { if (_props != IntPtr.Zero) ControlTraceW(0, _name, _props, 1); } catch { }
            _thread?.Join(1500);
            _thread = null;
            if (_props != IntPtr.Zero) { Marshal.FreeHGlobal(_props); _props = IntPtr.Zero; }
            if (_logfile != IntPtr.Zero) { Marshal.FreeHGlobal(_logfile); _logfile = IntPtr.Zero; }
            if (_namePtr != IntPtr.Zero) { Marshal.FreeHGlobal(_namePtr); _namePtr = IntPtr.Zero; }
        }

        // ENABLE_TRACE_PARAMETERS (versão 2) com um filtro EVENT_FILTER_TYPE_EVENT_ID
        static IntPtr FilterParams(ushort[] ids, out IntPtr desc, out IntPtr filter)
        {
            int fsize = 4 + 2 * ids.Length;
            filter = Marshal.AllocHGlobal(fsize);
            Marshal.WriteByte(filter, 0, 1);                       // FilterIn = só estes
            Marshal.WriteByte(filter, 1, 0);
            Marshal.WriteInt16(filter, 2, (short)ids.Length);
            for (int i = 0; i < ids.Length; i++) Marshal.WriteInt16(filter, 4 + 2 * i, (short)ids[i]);
            desc = Marshal.AllocHGlobal(16);
            Marshal.WriteInt64(desc, 0, filter.ToInt64());
            Marshal.WriteInt32(desc, 8, fsize);
            Marshal.WriteInt32(desc, 12, unchecked((int)0x80000200));   // EVENT_FILTER_TYPE_EVENT_ID
            var p = Marshal.AllocHGlobal(48);
            for (int i = 0; i < 48; i += 8) Marshal.WriteInt64(p, i, 0);
            Marshal.WriteInt32(p, 0, 2);                             // Version 2
            Marshal.WriteIntPtr(p, 32, desc);
            Marshal.WriteInt32(p, 40, 1);
            return p;
        }

        static void StopNamed(string name)
        {
            var p = Props();
            try { ControlTraceW(0, name, p, 1); } catch { }
            Marshal.FreeHGlobal(p);
        }

        static IntPtr Props()
        {
            int size = 120 + 2 * 1024;
            var p = Marshal.AllocHGlobal(size);
            for (int i = 0; i < size; i += 8) Marshal.WriteInt64(p, i, 0);
            Marshal.WriteInt32(p, 0, size);
            Marshal.WriteInt32(p, 40, 1);
            Marshal.WriteInt32(p, 44, 0x00020000);
            Marshal.WriteInt32(p, 48, 64);
            Marshal.WriteInt32(p, 64, 0x100);
            Marshal.WriteInt32(p, 68, 1);
            Marshal.WriteInt32(p, 116, 120);
            return p;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void Callback(IntPtr rec);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int StartTraceW(out ulong handle, string name, IntPtr props);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int ControlTraceW(ulong handle, string name, IntPtr props, uint code);
        [DllImport("advapi32.dll")] static extern int EnableTraceEx2(ulong handle, ref Guid provider, uint control, byte level, ulong any, ulong all, uint timeout, IntPtr param);
        [DllImport("advapi32.dll", SetLastError = true)] static extern ulong OpenTraceW(IntPtr logfile);
        [DllImport("advapi32.dll")] static extern int ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);
        [DllImport("advapi32.dll")] static extern int CloseTrace(ulong handle);
    }

    // ======================================================================
    // FPS: conta os quadros que cada programa entrega ao Windows
    // (eventos Present do DXGI, usado por DirectX 10/11/12, e do Direct3D 9), como o PresentMon.
    // ======================================================================
    public static class FpsMeter
    {
        static readonly Guid Dxgi = new Guid("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
        static readonly Guid D3d9 = new Guid("783ACA0A-790E-4D7F-8451-AA850511C6B9");
        // DxgKrnl: o kernel gráfico do Windows. Por ele passam os quadros de qualquer API (OpenGL e Vulkan também),
        // como o PresentMon faz para jogos como o Minecraft Java, que não usa DirectX.
        static readonly Guid DxgKrnl = new Guid("802EC45A-1E99-4B83-9920-87C98277BA9D");
        static readonly ushort[] KernelIds = { 166, 168, 171, 184, 215, 252 };   // Blit, Flip, PresentHistory, Present, PresentHistoryDetailed, FlipMPO

        // por processo: [0] DXGI/D3D9 e [1..6] cada tipo de evento do kernel (conta-se o maior, não a soma: são o mesmo quadro)
        static readonly ConcurrentDictionary<int, int[]> _frames = new ConcurrentDictionary<int, int[]>();
        static readonly ConcurrentDictionary<int, int> _seen = new ConcurrentDictionary<int, int>();   // diagnóstico: eventos por tipo
        static DateTime _startedAt;
        static bool _diagDone;
        static EtwRealtime _etw;
        static readonly object _lock = new object();
        public static string Error { get; private set; }
        public static bool Running => _etw?.Running == true;

        public static void Start()
        {
            lock (_lock)
            {
                if (Running) return;
                Error = null;
                if (!App.IsElevatedProcess) { Error = "admin"; Log.Write("overlay: FPS precisa do Vitals como administrador"); return; }
                try
                {
                    // palavras-chave: todas no DXGI/D3D9 (com 0 o Windows só manda eventos sem palavra-chave, e o Present tem);
                    // no DxgKrnl, Base + canal Performance, filtrando só os eventos de quadro
                    _etw = new EtwRealtime("Vitals-FPS", OnEvent,
                        (Dxgi, (byte)4, ulong.MaxValue, new ushort[] { 42, 55 }),
                        (D3d9, (byte)4, ulong.MaxValue, new ushort[] { 1 }),
                        (DxgKrnl, (byte)4, 0x1UL | 0x8000000000000000UL, KernelIds));
                    _etw.Start();
                    _startedAt = DateTime.Now;
                    _diagDone = false;
                    _seen.Clear();
                    Log.Write("overlay: contagem de FPS ligada");
                }
                catch (Exception ex) { Error = "falha"; _etw = null; Log.Write("overlay: FPS não ligou (" + ex.Message + ")"); }
            }
        }

        public static void Stop()
        {
            lock (_lock)
            {
                if (_etw == null) return;
                _etw.Stop();
                _etw = null;
                _frames.Clear();
                Log.Write("overlay: contagem de FPS desligada");
            }
        }

        static void OnEvent(IntPtr rec)
        {
            uint prov = (uint)Marshal.ReadInt32(rec, 24);
            int id = (ushort)Marshal.ReadInt16(rec, 40);
            int slot;
            if (prov == 0xCA11C036) { if (id != 42 && id != 55) return; slot = 0; }
            else if (prov == 0x783ACA0A) { if (id != 1) return; slot = 0; }
            else if (prov == 0x802EC45A)
            {
                slot = Array.IndexOf(KernelIds, (ushort)id) + 1;
                if (slot <= 0) return;
            }
            else return;
            int pid = Marshal.ReadInt32(rec, 12);
            var c = _frames.GetOrAdd(pid, _ => new int[1 + KernelIds.Length]);
            Interlocked.Increment(ref c[slot]);
            if (!_diagDone) _seen.AddOrUpdate((int)(prov == 0x802EC45A ? 10000 : prov == 0xCA11C036 ? 20000 : 30000) + id, 1, (k, v) => v + 1);
        }

        /// <summary>Quadros de cada processo desde a última chamada (e zera).</summary>
        public static Dictionary<int, int> Take()
        {
            var r = new Dictionary<int, int>();
            foreach (var kv in _frames)
            {
                var a = kv.Value;
                int runtime = Interlocked.Exchange(ref a[0], 0), kernel = 0;
                for (int i = 1; i < a.Length; i++) kernel = Math.Max(kernel, Interlocked.Exchange(ref a[i], 0));
                // DirectX conta pelo DXGI; OpenGL/Vulkan (sem DXGI) pelo kernel
                int n = runtime > 0 ? runtime : kernel;
                if (n > 0) r[kv.Key] = n; else _frames.TryRemove(kv.Key, out _);
            }
            // diagnóstico: 20 s depois de ligar, anota no log que eventos chegaram (ajuda a entender um "—")
            if (!_diagDone && Running && (DateTime.Now - _startedAt).TotalSeconds > 20)
            {
                _diagDone = true;
                var parts = _seen.OrderBy(x => x.Key).Select(x => (x.Key / 10000 == 1 ? "kernel " : x.Key / 10000 == 2 ? "dxgi " : "d3d9 ") + (x.Key % 10000) + "=" + x.Value);
                Log.Write("overlay: eventos de quadro em 20 s: " + (_seen.IsEmpty ? "nenhum" : string.Join(", ", parts)));
            }
            return r;
        }
    }

    // ======================================================================
    // Overlay na tela: só texto, sem fundo, sem clique, sempre por cima
    // ======================================================================
    public static class Overlay
    {
        static OverlayWindow _win;
        static DispatcherTimer _timer;
        static DateTime _lastTake;
        static int _pid;                       // jogo/app que está desenhando na frente
        static string _pidName;
        static double _cur, _min = double.MaxValue, _max, _sumFrames, _sumSecs;
        static DateTime _lastFrames;
        public static event Action Changed;   // ligou/desligou algo (cards e ajustes atualizam)

        public static bool IsOn(string key)
        {
            var s = OverlaySettings.Current;
            return key == "cpu" ? s.Cpu : key == "gpu" ? s.Gpu : key == "ram" && s.Ram;
        }

        public static void Toggle(string key)
        {
            var s = OverlaySettings.Current;
            if (key == "cpu") s.Cpu = !s.Cpu;
            else if (key == "gpu") s.Gpu = !s.Gpu;
            else if (key == "ram") s.Ram = !s.Ram;
            s.Save();
            Apply();
            Changed?.Invoke();
        }

        public static void ResetStats()
        {
            _min = double.MaxValue; _max = 0; _sumFrames = 0; _sumSecs = 0;
        }

        /// <summary>Liga, desliga ou redesenha conforme os ajustes. Tudo desligado: janela fecha e nada é medido.</summary>
        public static void Apply()
        {
            var s = OverlaySettings.Current;
            if (!s.AnyOn)
            {
                _timer?.Stop();
                if (_win != null) { _win.Close(); _win = null; }
                System.Threading.Tasks.Task.Run(FpsMeter.Stop);
                ((App)Application.Current).SetOverlayFast(false);
                return;
            }
            if (_win == null) { _win = new OverlayWindow(); _win.Show(); }
            _win.Rebuild();
            if (_timer == null)
            {
                _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
                _timer.Tick += (a, b) => Tick();
            }
            if (!_timer.IsEnabled)
            {
                _lastTake = DateTime.Now;
                System.Threading.Tasks.Task.Run(() => { FpsMeter.Start(); FpsMeter.Take(); });
                _timer.Start();
            }
            ((App)Application.Current).SetOverlayFast(true);
            Tick(false);
        }

        public static void Shutdown()
        {
            try { _timer?.Stop(); _win?.Close(); _win = null; FpsMeter.Stop(); } catch { }
        }

        static void Tick(bool sample = true)
        {
            if (_win == null) return;
            if (sample) SampleFps();
            _win.Update(App.LastSnapshot, _pid != 0 && (DateTime.Now - _lastFrames).TotalSeconds < 3 ? _cur : (double?)null,
                        _sumSecs > 0 ? _min : (double?)null, _sumSecs > 0 ? _sumFrames / _sumSecs : (double?)null, _sumSecs > 0 ? _max : (double?)null,
                        FpsMeter.Error);
            _win.KeepOnTop();
        }

        static void SampleFps()
        {
            var now = DateTime.Now;
            double secs = Math.Max(0.2, (now - _lastTake).TotalSeconds);
            _lastTake = now;
            var frames = FpsMeter.Take();
            // o FPS é o do programa que está na frente (o jogo); se ele não desenha nada, mostra "—"
            int fg = 0;
            try { GetWindowThreadProcessId(GetForegroundWindow(), out fg); } catch { }
            if (fg == Environment.ProcessId) fg = _pid;   // clicou no Vitals: continua no jogo de antes
            if (fg == 0 || !frames.TryGetValue(fg, out int n) || n <= 0) return;
            if (fg != _pid)
            {
                // trocou de jogo/app: começa a conta de novo
                _pid = fg;
                try { using var p = Process.GetProcessById(fg); _pidName = p.ProcessName; } catch { _pidName = null; }
                ResetStats();
            }
            _cur = n / secs;
            _lastFrames = now;
            _sumFrames += n; _sumSecs += secs;
            if (_cur < _min) _min = _cur;
            if (_cur > _max) _max = _cur;
        }

        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int pid);
    }

    sealed class OverlayWindow : Window
    {
        readonly Border _card = new Border();
        TextBlock _fps, _min, _avg, _max;
        readonly Dictionary<string, TextBlock[]> _vals = new Dictionary<string, TextBlock[]>();
        TextBlock _ramClockLabel, _status;
        IntPtr _hwnd;
        static readonly System.Globalization.CultureInfo Br = new System.Globalization.CultureInfo("pt-BR");

        public OverlayWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;           // janela em camada: fora do card não há nada
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            IsHitTestVisible = false;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            Title = "Vitals overlay";
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);   // texto nítido, sem sombra borrada
            _card.CornerRadius = new CornerRadius(12);
            _card.Padding = new Thickness(16);
            Content = _card;
            SourceInitialized += (s, e) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                int ex = GetWindowLong(_hwnd, -20);
                // camada + transparente ao mouse + nunca ativa + sem Alt+Tab
                SetWindowLong(_hwnd, -20, ex | 0x80000 | 0x20 | 0x08000000 | 0x80 | 0x8);
            };
            // a cada mudança de tamanho (número maior, fonte, peça ligada) reancora pelo lado certo
            SizeChanged += (s, e) => Place(e.NewSize);
            DpiChanged += (s, e) => Dispatcher.BeginInvoke(new Action(() => Place()), DispatcherPriority.Loaded);
        }

        static Color ParseColor(string hex, Color fallback)
        {
            try { return (Color)ColorConverter.ConvertFromString(hex); } catch { return fallback; }
        }

        static Brush Solid(Color c, byte alpha = 0xFF) { c.A = alpha; var b = new SolidColorBrush(c); b.Freeze(); return b; }

        static TextBlock T(double size, Brush fg, HorizontalAlignment h = HorizontalAlignment.Left, FontWeight? weight = null)
        {
            var t = new TextBlock { FontSize = size, Foreground = fg, HorizontalAlignment = h, VerticalAlignment = VerticalAlignment.Center, FontWeight = weight ?? FontWeights.Normal };
            t.SetValue(Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);   // números de largura fixa: não tremem
            return t;
        }

        static void Put(Grid g, UIElement el, int row, int col)
        {
            Grid.SetRow(el, row); Grid.SetColumn(el, col);
            g.Children.Add(el);
        }

        public void Rebuild()
        {
            var s = OverlaySettings.Current;
            double k = s.Scale;
            // fundo arredondado translúcido, na cor e transparência escolhidas
            _card.Background = Solid(ParseColor(s.BgColor, Colors.Black), (byte)Math.Round(s.BgOpacity * 255));
            _card.Padding = new Thickness(16);
            var root = new StackPanel();

            // ----- FPS: número grande à esquerda; "FPS" e Mín · Méd · Máx juntos à direita -----
            var fpsColor = ParseColor(s.FpsColor, Colors.White);
            var fpsBrush = Solid(fpsColor);
            var dimFps = Solid(fpsColor, 0xB8);
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _fps = T(30 * k, fpsBrush, HorizontalAlignment.Right, FontWeights.SemiBold);
            _fps.MinWidth = 50 * k;   // cabe "144" sem empurrar o resto quando muda para "—"
            _fps.TextAlignment = TextAlignment.Right;
            Put(top, _fps, 0, 0);
            var side = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10 * k, 0, 0, 0) };
            side.Children.Add(T(11 * k, dimFps, weight: FontWeights.SemiBold));
            ((TextBlock)side.Children[0]).Text = "FPS";
            var mmm = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2 * k, 0, 0) };
            TextBlock Pair(string label)
            {
                mmm.Children.Add(new TextBlock { Text = label + " ", FontSize = 10.5 * k, Foreground = dimFps, VerticalAlignment = VerticalAlignment.Center });
                var v = T(11.5 * k, fpsBrush);
                v.MinWidth = 22 * k;
                v.Margin = new Thickness(0, 0, 10 * k, 0);
                mmm.Children.Add(v);
                return v;
            }
            _min = Pair("Mín"); _avg = Pair("Méd"); _max = Pair("Máx");
            _max.Margin = new Thickness(0);
            side.Children.Add(mmm);
            Put(top, side, 0, 1);
            root.Children.Add(top);
            _status = T(10.5 * k, dimFps);
            _status.Margin = new Thickness(0, 4 * k, 0, 0);
            _status.Visibility = Visibility.Collapsed;
            root.Children.Add(_status);

            // ----- peças: uma grade só, então CPU/GPU/RAM e cada coluna começam na mesma linha vertical -----
            var rows = new List<(string Key, string Tag, string Color, string[] Labels)>();
            if (s.Cpu) rows.Add(("cpu", "CPU", s.CpuColor, new[] { "Temp", "Clock", "Uso" }));
            if (s.Gpu) rows.Add(("gpu", "GPU", s.GpuColor, new[] { "Temp", "Clock", "Uso" }));
            // mesma ordem de colunas nas 3 linhas: o "Uso" fica sempre na última, um embaixo do outro
            if (s.Ram) rows.Add(("ram", "RAM", s.RamColor, new[] { "Em uso", "Freq", "Uso" }));
            _vals.Clear();
            _ramClockLabel = null;
            if (rows.Count > 0)
            {
                var g = new Grid { Margin = new Thickness(0, 10 * k, 0, 0) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38 * k) });   // CPU / GPU / RAM
                for (int c = 0; c < 3; c++)
                {
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });      // rótulo
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });      // valor
                }
                for (int r = 0; r < rows.Count; r++)
                {
                    g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var (key, tag, color, labels) = rows[r];
                    var col = ParseColor(color, Colors.White);
                    var brush = Solid(col);
                    var dim = Solid(col, 0xB8);
                    var tg = T(12 * k, brush, weight: FontWeights.SemiBold);
                    tg.Text = tag;
                    tg.Margin = new Thickness(0, r == 0 ? 0 : 5 * k, 0, 0);
                    Put(g, tg, r, 0);
                    var vals = new TextBlock[3];
                    for (int c = 0; c < 3; c++)
                    {
                        var lb = T(10.5 * k, dim);
                        lb.Text = labels[c];
                        lb.Margin = new Thickness(c == 0 ? 0 : 14 * k, r == 0 ? 0 : 5 * k, 5 * k, 0);
                        Put(g, lb, r, 1 + c * 2);
                        var v = T(12 * k, brush, HorizontalAlignment.Right);
                        v.TextAlignment = TextAlignment.Right;
                        v.MinWidth = (c == 1 ? 64 : 40) * k;   // espaço para o maior valor comum: a largura quase não muda
                        v.Margin = new Thickness(0, r == 0 ? 0 : 5 * k, 0, 0);
                        Put(g, v, r, 2 + c * 2);
                        vals[c] = v;
                    }
                    _vals[key] = vals;
                }
                root.Children.Add(g);
            }
            _card.Child = root;
            Dispatcher.BeginInvoke(new Action(() => Place()), DispatcherPriority.Loaded);   // trocou a posição ou o tamanho: reposiciona
        }

        static string N(double? v, string fmt, string unit) => v.HasValue ? v.Value.ToString(fmt, Br) + unit : "—";

        static void Set(TextBlock t, string v) { if (t != null && t.Text != v) t.Text = v; }

        public void Update(Snapshot snap, double? fps, double? min, double? avg, double? max, string err)
        {
            Set(_fps, fps.HasValue ? Math.Round(fps.Value).ToString("0", Br) : "—");
            Set(_min, min.HasValue ? Math.Round(min.Value).ToString("0", Br) : "—");
            Set(_avg, avg.HasValue ? Math.Round(avg.Value).ToString("0", Br) : "—");
            Set(_max, max.HasValue ? Math.Round(max.Value).ToString("0", Br) : "—");
            // FPS sem medir por falta de permissão ou erro: diz o motivo em vez de só "—"
            string st = err == "admin" ? "Abra o Vitals como administrador para medir o FPS." : err != null ? "Não consegui medir o FPS neste PC." : null;
            Set(_status, st ?? "");
            _status.Visibility = st == null ? Visibility.Collapsed : Visibility.Visible;
            if (snap == null) return;
            if (_vals.TryGetValue("cpu", out var c))
            {
                Set(c[0], N(snap.CpuTemp, "0", " °C"));
                Set(c[1], snap.CpuClockMhz.HasValue ? (snap.CpuClockMhz.Value / 1000).ToString("0.0", Br) + " GHz" : "—");
                Set(c[2], N(snap.CpuLoad, "0", "%"));
            }
            if (_vals.TryGetValue("gpu", out var g))
            {
                Set(g[0], N(snap.GpuTemp, "0", " °C"));
                Set(g[1], N(snap.GpuClockMhz, "#,0", " MHz"));
                Set(g[2], N(snap.GpuLoad, "0", "%"));
            }
            if (_vals.TryGetValue("ram", out var r))
            {
                Set(r[0], snap.RamUsedGb.HasValue ? snap.RamUsedGb.Value.ToString("0.0", Br) + " de " + snap.RamTotalGb.ToString("0.0", Br) + " GB" : "—");
                // frequência: a ao vivo, se algum sensor der; senão a que a memória está rodando de fato (fixa, definida na BIOS/XMP)
                Set(r[1], snap.RamLiveClockMhz.HasValue ? snap.RamLiveClockMhz.Value.ToString("#,0", Br) + " MHz"
                        : snap.RamRunningMts.HasValue ? snap.RamRunningMts.Value.ToString("#,0", Br) + " MT/s" : "—");
                Set(r[2], N(snap.RamPct, "0", "%"));
            }
        }

        /// <summary>
        /// Uma das 9 posições da tela principal, com margem nas bordas. Usa o tamanho que o WPF acabou de calcular
        /// (e não o retângulo antigo da janela), então: coluna esquerda cresce para a direita, centro cresce para os
        /// dois lados, direita cresce para a esquerda; o mesmo na vertical (topo para baixo, meio, base para cima).
        /// </summary>
        void Place(Size? newSize = null)
        {
            if (_hwnd == IntPtr.Zero) return;
            var size = newSize ?? new Size(ActualWidth, ActualHeight);
            if (size.Width <= 0 || size.Height <= 0) return;
            var scr = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
            var dpi = VisualTreeHelper.GetDpi(this);
            int w = (int)Math.Round(size.Width * dpi.DpiScaleX), h = (int)Math.Round(size.Height * dpi.DpiScaleY);
            int pad = (int)Math.Round(16 * dpi.DpiScaleX);
            int p = OverlaySettings.Current.Pos, row = p / 3, col = p % 3;
            int x = col == 0 ? scr.Left + pad : col == 1 ? scr.Left + (scr.Width - w) / 2 : scr.Right - w - pad;
            int y = row == 0 ? scr.Top + pad : row == 1 ? scr.Top + (scr.Height - h) / 2 : scr.Bottom - h - pad;
            // só move (o tamanho continua com o WPF), em pixels inteiros: não pula 1 px entre uma atualização e outra
            SetWindowPos(_hwnd, new IntPtr(-1), x, y, 0, 0, 0x0001 | 0x0010);   // NOSIZE | NOACTIVATE
        }

        /// <summary>Jogos também pedem para ficar por cima: reafirma a cada segundo, sem roubar o foco.</summary>
        public void KeepOnTop()
        {
            if (_hwnd != IntPtr.Zero) SetWindowPos(_hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0200);
        }

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }
}
