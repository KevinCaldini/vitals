using System;
using System.Linq;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Shapes;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Vitals
{
    public partial class FlyoutWindow : Window
    {
        public DateTime LastHidden { get; private set; } = DateTime.MinValue;
        public event Action VisibilityToggled;
                const double Gap = 12;          // distância da barra de tarefas, como no Windows 11

        public FlyoutWindow(FlyoutVM vm)
        {
            InitializeComponent();
            DataContext = vm;
            Deactivated += (s, e) => OnDeactivated();
            PreviewMouseWheel += OnSmoothWheel;
            // o evento de abrir dica não sobe até a janela (é "direto"), então o registro é por classe
            if (!_tipHooked)
            {
                _tipHooked = true;
                EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.ToolTipOpeningEvent,
                    new ToolTipEventHandler((s2, e2) => { if (s2 is DependencyObject d && GetWindow(d) is FlyoutWindow fw) fw.OnAnyToolTipOpening(s2, e2); }), true);
            }
            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) HideFlyout(); };
            SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                int ex = GetWindowLong(h, GWL_EXSTYLE);
                SetWindowLong(h, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW);
                ApplyBackdrop(h);
                HwndSource.FromHwnd(h)?.AddHook(DeviceHook);
            };
            SizeChanged += (s, e) =>
            {
                if (VM.Page == "main" && SizeToContent == SizeToContent.Height) _mainHeight = ActualHeight;
                if (IsVisible) Reposition();
                if (e.HeightChanged) RefreshFrame();
            };
            vm.PropertyChanged += (s, e) => { if (e.PropertyName == nameof(FlyoutVM.Page)) { HideChartTip(true); MatchMainHeight(); } };
            ApplyCardLayout();
            InitPageSlide();
            Cards.PreviewMouseLeftButtonDown += Cards_PreviewMouseLeftButtonDown;
            Cards.PreviewMouseMove += Cards_PreviewMouseMove;
            Cards.PreviewMouseLeftButtonUp += Cards_PreviewMouseLeftButtonUp;
            Cards.LostMouseCapture += (s, e) => { if (_drag != null) { _drag.IsDragging = false; _drag = null; } };
        }

        Native.POINT _anchor;

        // ---------------- abrir / fechar ----------------
        // A janela inteira desliza (o fundo acrílico vai junto), começando por baixo
        // da barra de tarefas, como o painel de configurações rápidas do Windows 11.

        int _tx, _ty;          // posição final (pixels)
        int _animGen;          // cada animação nova invalida a anterior
        bool _animating;
        IntPtr _tray;
        DateTime _shownAt;

        public void ShowFlyout()
        {
            Native.GetCursorPos(out _anchor);
            bool wasVisible = IsVisible;
            if (!wasVisible && App.LastSnapshot != null) VM.Apply(App.LastSnapshot);
            if (!wasVisible) RefreshPeripherals(false);
            if (!wasVisible) WarmNetApps();   // já começa a medir o consumo por app, para a tela Internet abrir pronta
            try
            {
                var scr = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(_anchor.X, _anchor.Y));
                double sc = Native.GetMonitorScale(_anchor);
                // no máximo 2/3 da altura da tela; o resto rola
                MaxHeight = Math.Min(scr.WorkingArea.Height / sc - 2 * Gap, scr.Bounds.Height / sc * 2 / 3);
            }
            catch { }
            _closing = false;
            _shownAt = DateTime.Now;
            if (!wasVisible)
            {
                Left = -32000; Top = -32000;
                Show();
            }
            UpdateLayout();
            double scale = Native.GetMonitorScale(_anchor);
            int px = (int)Math.Round(Math.Min(Math.Max(ActualHeight * 0.4, 90), 260) * scale);
            int from = TaskbarOnTop() ? -px : px;
            // já começa escondida atrás da barra de tarefas, antes do primeiro quadro
            if (!wasVisible) { ComputeTarget(); MoveTo(_ty + from, true, false); RaiseTaskbar(false); }
            Activate();
            var h = new WindowInteropHelper(this).Handle;
            Native.SetForegroundWindow(h);
            Focus();
            StartSlide(true, from, 0, 230, wasVisible);
            VisibilityToggled?.Invoke();
        }

        bool _closing;
        public bool IsOpen => IsVisible && !_closing;
        public bool SettingsOpen => VM.Page == "settings";

        void OnDeactivated()
        {
            // Logo depois de abrir, o Windows às vezes tira o foco por um instante
            // (o clique na bandeja). Nesse caso pega o foco de volta em vez de fechar.
            if ((DateTime.Now - _shownAt).TotalMilliseconds < 350 && !_closing)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_closing || !IsVisible) return;
                    Activate();
                    Native.SetForegroundWindow(new WindowInteropHelper(this).Handle);
                }), System.Windows.Threading.DispatcherPriority.Input);
                return;
            }
            HideFlyout();
        }

        // ---------- bateria dos aparelhos (rodapé) ----------
        System.Windows.Threading.DispatcherTimer _btTimer, _btRetry;
        DateTime _btLast = DateTime.MinValue, _btStarted = DateTime.MinValue;
        int _btBusy, _btGen, _btRetries;

        /// <summary>Lê a bateria dos aparelhos numa linha separada (a leitura do Bluetooth pode demorar).</summary>
        public void RefreshPeripherals(bool force)
        {
            if (_btTimer == null)
            {
                _btTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
                _btTimer.Tick += (_, __) => { if (IsVisible) RefreshPeripherals(true); };
                _btTimer.Start();
            }
            if (!force && (DateTime.Now - _btLast).TotalSeconds < 15) return;
            // uma leitura travada (aparelho arrancado no meio da conversa) não pode parar todas as próximas
            if (System.Threading.Interlocked.Exchange(ref _btBusy, 1) == 1)
            {
                if ((DateTime.Now - _btStarted).TotalSeconds < 25) return;
                Log.Write("bt: leitura anterior travou, começando outra");
            }
            int gen = ++_btGen;
            _btLast = _btStarted = DateTime.Now;
            VM.BeginPeripheralSearch();
            // trava de segurança: se a leitura não voltar em 20 s, a rodinha para e o aparelho fica "desligado"
            var guard = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            guard.Tick += (_, __) => { guard.Stop(); if (gen == _btGen && System.Threading.Volatile.Read(ref _btBusy) == 1) VM.EndPeripheralSearch(); };
            guard.Start();
            System.Threading.Tasks.Task.Run(() =>
            {
                System.Collections.Generic.List<PeripheralInfo> list = null;
                try { list = BluetoothBattery.Read(); }
                catch (Exception ex) { Log.Write("bt: " + ex.Message); }
                if (gen != _btGen) return; // uma leitura mais nova já assumiu
                System.Threading.Interlocked.Exchange(ref _btBusy, 0);
                if (list == null) Dispatcher.BeginInvoke(new Action(() => { if (gen == _btGen) VM.EndPeripheralSearch(); }));
                if (list != null) Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (gen != _btGen) return;
                    VM.ApplyPeripherals(list);
                    // algum aparelho não respondeu desta vez: tenta de novo logo (5 s, 10 s, 20 s)
                    if (VM.MissingPeripherals > 0 && _btRetries < 3) ScheduleBtRetry(5 << _btRetries++);
                    else if (VM.MissingPeripherals == 0) _btRetries = 0;
                }));
            });
        }

        void ScheduleBtRetry(int seconds)
        {
            _btRetry ??= new System.Windows.Threading.DispatcherTimer();
            _btRetry.Stop();
            _btRetry.Interval = TimeSpan.FromSeconds(seconds);
            _btRetry.Tick -= OnBtRetry;
            _btRetry.Tick += OnBtRetry;
            _btRetry.Start();
        }

        void OnBtRetry(object sender, EventArgs e) { _btRetry.Stop(); RefreshPeripherals(true); }

        // Um aparelho entrou ou saiu do USB/Bluetooth (cabo de carregar, receptor, pareamento):
        // lê de novo em 2 s e confere em 8 s (a troca cabo -> sem fio leva alguns segundos).
        System.Windows.Threading.DispatcherTimer _devTimer;
        int _devStep;

        IntPtr DeviceHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_DEVICECHANGE = 0x0219, WM_WINDOWPOSCHANGED = 0x0047;
            // Ordem das janelas, como nos painéis do próprio Windows:
            //  • ao abrir, o painel vai para o topo da faixa "sempre visível" (HWND_TOPMOST), acima de enfeites de tela
            //    de outros apps (como a neve do Utilo), que também são "sempre visíveis";
            //  • logo em seguida a barra de tarefas desta tela sobe para cima dele. Assim a sombra do painel
            //    nunca escurece a barra, e ele sai e entra por trás dela ao abrir e fechar.
            //  • a ordem pedida pelo Windows não é alterada (a dica que abre por cima do painel continua por cima);
            //    só a barra é posta de volta acima dele sempre que ele muda de lugar na pilha.
            // Menu Iniciar e Configurações rápidas ficam numa faixa acima de tudo isso e continuam por cima.
            if (msg == WM_WINDOWPOSCHANGED && lParam != IntPtr.Zero)
            {
                var wp = Marshal.PtrToStructure<WINDOWPOS>(lParam);
                if ((wp.flags & SWP_NOZORDER) == 0 && (wp.flags & SWP_HIDEWINDOW) == 0) RaiseTaskbar();
                return IntPtr.Zero;
            }
            if (msg == WM_DEVICECHANGE)
            {
                if (_devTimer == null)
                {
                    _devTimer = new System.Windows.Threading.DispatcherTimer();
                    _devTimer.Tick += (_, __) =>
                    {
                        _devTimer.Stop();
                        _btRetries = 0;
                        RefreshPeripherals(true);
                        if (_devStep++ == 0) { _devTimer.Interval = TimeSpan.FromSeconds(6); _devTimer.Start(); }
                    };
                }
                _devStep = 0;
                _devTimer.Stop();
                _devTimer.Interval = TimeSpan.FromSeconds(2);
                _devTimer.Start();
            }
            return IntPtr.Zero;
        }

        // Todas as dicas do painel usam a caixinha do Vitals (a mesma das colunas dos gráficos),
        // nunca a caixa branca do Windows: quando uma dica comum vai abrir, ela é trocada pela nossa.
        static bool _tipHooked;

        void OnAnyToolTipOpening(object sender, ToolTipEventArgs e)
        {
            if (sender is not FrameworkElement el) return;
            string text = el.ToolTip as string ?? (el.ToolTip as ToolTip)?.Content as string;
            e.Handled = true; // a do Windows nunca abre
            if (string.IsNullOrWhiteSpace(text) || !el.IsMouseOver) return;
            ShowChartTip(el, text);
            void Leave(object s2, System.Windows.Input.MouseEventArgs e2) { el.MouseLeave -= Leave; el.PreviewMouseDown -= Down; HideChartTip(false); }
            void Down(object s2, System.Windows.Input.MouseButtonEventArgs e2) { el.MouseLeave -= Leave; el.PreviewMouseDown -= Down; HideChartTip(true); }
            el.MouseLeave += Leave;
            el.PreviewMouseDown += Down;
        }

        // caixinha do Vitals (a mesma dos gráficos), não a do Windows
        void OnPeripheralEnter(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (sender is FrameworkElement el && el.DataContext is PeripheralVM p) ShowChartTip(el, p.Tooltip);
        }
        void OnPeripheralLeave(object sender, System.Windows.Input.MouseEventArgs e) => HideChartTip(false);

        public void HideFlyout()
        {
            if (!IsVisible || _closing) return;
            HideChartTip(true);
            _closing = true;
            LastHidden = DateTime.Now;
            EndEdit();
            double scale = Native.GetMonitorScale(_anchor);
            int px = (int)Math.Round(Math.Min(Math.Max(ActualHeight * 0.4, 90), 260) * scale);
            StartSlide(false, 0, TaskbarOnTop() ? -px : px, 160);
        }

        // A animação roda numa linha própria, no ritmo da tela (DwmFlush = 1 quadro),
        // assim não engasga quando a interface está ocupada desenhando.
        void StartSlide(bool opening, int fromOffset, int toOffset, double ms, bool fromCurrent = false)
        {
            int gen = ++_animGen;
            _animating = true;
            ComputeTarget();
            var h = new WindowInteropHelper(this).Handle;
            _tray = Native.FindWindow("Shell_TrayWnd", null);
            int startY = opening && !fromCurrent ? _ty + fromOffset : CurrentY(h);
            int endY = _ty + toOffset;
            int x = _tx;
            IntPtr tray = _tray;
            var th = new System.Threading.Thread(() =>
            {
                var sw = Stopwatch.StartNew();
                int last = int.MinValue;
                while (gen == _animGen)
                {
                    double t = Math.Min(1, sw.Elapsed.TotalMilliseconds / ms);
                    double k = opening ? 1 - Math.Pow(1 - t, 3.5)   // rápido no começo, freando no fim
                                       : t * t;                      // acelera para dentro da barra
                    int y = (int)Math.Round(startY + (endY - startY) * k);
                    if (y != last)
                    {
                        last = y;
                        // só move: a ordem das janelas (painel no topo, barra por cima) já foi acertada antes
                        Native.SetWindowPos(h, IntPtr.Zero, x, y, 0, 0,
                            Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS | SWP_NOZORDER);
                    }
                    if (t >= 1) break;
                    if (DwmFlush() != 0) System.Threading.Thread.Sleep(8);
                }
                if (gen != _animGen) return;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (gen != _animGen) return;
                    _animating = false;
                    if (opening)
                    {
                        if (_closing) return;
                        MoveTo(_ty, true, false); // fica logo abaixo da barra: a sombra não escurece a barra de tarefas
                    }
                    else if (_closing)
                    {
                        Hide();
                        _closing = false;
                        VM.Page = "main";
                        _spaceCts?.Cancel();
                        VisibilityToggled?.Invoke();
                    }
                }));
            }) { IsBackground = true, Name = "Vitals.Slide", Priority = System.Threading.ThreadPriority.AboveNormal };
            th.Start();
        }

        static int CurrentY(IntPtr h) => GetWindowRect(h, out var r) ? r.Top : 0;

        void MoveTo(int y, bool underTaskbar, bool async)
        {
            var h = new WindowInteropHelper(this).Handle;
            Native.SetWindowPos(h, Native.HWND_TOPMOST, _tx, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | (async ? SWP_ASYNCWINDOWPOS : 0));
        }

        const uint SWP_ASYNCWINDOWPOS = 0x4000;
        [StructLayout(LayoutKind.Sequential)] struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }
        [DllImport("dwmapi.dll")] static extern int DwmFlush();
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT r);

        // Onde está a barra de tarefas DESTE monitor. Antes isso era deduzido comparando a área de
        // trabalho com a tela inteira, mas outros apps (como a Barra Superior do Utilo) também
        // reservam bordas da tela, e aí o Vitals achava que a barra estava em cima.
        // Agora a própria janela da barra (Shell_TrayWnd / Shell_SecondaryTrayWnd) é a referência.
        enum Edge { Bottom, Top, Left, Right }

        IntPtr _bar;   // a barra de tarefas da tela onde o painel abre

        /// <summary>Põe a barra de tarefas desta tela logo acima do painel (sem ativar nada, sem esperar o Explorer).</summary>
        void RaiseTaskbar(bool async = true)
        {
            var bar = _bar != IntPtr.Zero && IsWindow(_bar) ? _bar : Native.FindWindow("Shell_TrayWnd", null);
            if (bar == IntPtr.Zero) return;
            SetWindowPos(bar, Native.HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER | (async ? SWP_ASYNCWINDOWPOS : 0));
        }

        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
        const uint SWP_HIDEWINDOW = 0x0080, SWP_NOOWNERZORDER = 0x0200;

        (Edge edge, System.Drawing.Rectangle rect)? FindTaskbar(System.Drawing.Rectangle screen)
        {
            foreach (var cls in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
            {
                IntPtr h = IntPtr.Zero;
                while ((h = FindWindowEx(IntPtr.Zero, h, cls, null)) != IntPtr.Zero)
                {
                    if (!GetWindowRect(h, out var r)) continue;
                    var rc = System.Drawing.Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                    var inter = System.Drawing.Rectangle.Intersect(rc, screen);
                    if (inter.Width <= 0 || inter.Height <= 0) continue;
                    Edge e;
                    if (rc.Width >= rc.Height) e = rc.Top + rc.Height / 2 < screen.Top + screen.Height / 2 ? Edge.Top : Edge.Bottom;
                    else e = rc.Left + rc.Width / 2 < screen.Left + screen.Width / 2 ? Edge.Left : Edge.Right;
                    _bar = h;
                    return (e, inter);
                }
            }
            return null;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);

        bool TaskbarOnTop()
        {
            try
            {
                var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(_anchor.X, _anchor.Y));
                var tb = FindTaskbar(screen.Bounds);
                return tb.HasValue ? tb.Value.edge == Edge.Top : false;
            }
            catch { return false; }
        }

        void ComputeTarget()
        {
            var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(_anchor.X, _anchor.Y));
            var wa = screen.WorkingArea;
            var b = screen.Bounds;
            double scale = Native.GetMonitorScale(_anchor);
            int w = (int)Math.Round(ActualWidth * scale);
            int hgt = (int)Math.Round(ActualHeight * scale);
            int gap = (int)Math.Round(Gap * scale);

            var tb = FindTaskbar(b);
            int x = wa.Right - gap - w;
            int y = wa.Bottom - gap - hgt;
            if (tb.HasValue)
            {
                var r = tb.Value.rect;
                switch (tb.Value.edge)
                {
                    case Edge.Bottom: y = r.Top - gap - hgt; break;                       // padrão: logo acima da barra
                    case Edge.Top: y = r.Bottom + gap; break;
                    case Edge.Left: x = r.Right + gap; y = b.Bottom - gap - hgt; break;
                    case Edge.Right: x = r.Left - gap - w; y = b.Bottom - gap - hgt; break;
                }
                if (tb.Value.edge != Edge.Right) x = Math.Min(wa.Right, b.Right) - gap - w;
                if (tb.Value.edge == Edge.Left) x = r.Right + gap;
            }
            if (y < b.Top) y = b.Top;
            if (x < b.Left) x = b.Left;
            _tx = x; _ty = y;
        }

        // ---------------- rolagem suave ----------------

        // A roda do mouse não pula: cada clique da roda aumenta o destino e a lista desliza
        // até lá, rápida no começo e freando no fim (como no Windows 11). O passo é
        // calculado pelo tempo real entre os quadros, assim fica igual mesmo se um quadro atrasar.
        ScrollViewer _wheelSv;
        double _wheelTarget, _wheelPos;
        bool _wheelRunning;
        readonly Stopwatch _wheelClock = new Stopwatch();
        double _wheelLastMs;
        public DateTime LastWheel { get; private set; } = DateTime.MinValue;

        void OnSmoothWheel(object sender, MouseWheelEventArgs e)
        {
            var sv = FindParent<ScrollViewer>(e.OriginalSource as DependencyObject);
            // lista interna que já chegou no fim: a roda passa para a lista de fora
            while (sv != null && sv.ScrollableHeight > 0 &&
                   ((e.Delta > 0 && sv.VerticalOffset <= 0) || (e.Delta < 0 && sv.VerticalOffset >= sv.ScrollableHeight)) &&
                   FindParent<ScrollViewer>(VisualTreeHelper.GetParent(sv)) is ScrollViewer outer)
                sv = outer;
            while (sv != null && sv.ScrollableHeight <= 0)
                sv = FindParent<ScrollViewer>(VisualTreeHelper.GetParent(sv));
            if (sv == null) return;
            e.Handled = true;
            LastWheel = DateTime.Now;
            HideChartTip(true);
            if (sv != _wheelSv || !_wheelRunning) { _wheelSv = sv; _wheelTarget = _wheelPos = sv.VerticalOffset; }
            CacheContent(sv);
            // ~48 px por clique da roda (o mesmo passo do Windows com 3 linhas por clique)
            double step = e.Delta / 120.0 * 16 * Math.Max(1, SystemParameters.WheelScrollLines);
            _wheelTarget = Math.Round(Math.Max(0, Math.Min(sv.ScrollableHeight, _wheelTarget - step)));
            if (!_wheelRunning)
            {
                _wheelRunning = true;
                _wheelClock.Restart();
                _wheelLastMs = 0;
                CompositionTarget.Rendering += OnWheelFrame;
            }
        }

        void OnWheelFrame(object sender, EventArgs e)
        {
            var sv = _wheelSv;
            if (sv == null) { StopWheel(); return; }
            double now = _wheelClock.Elapsed.TotalMilliseconds;
            double dt = Math.Min(50, Math.Max(1, now - _wheelLastMs));
            _wheelLastMs = now;
            _wheelTarget = Math.Min(_wheelTarget, sv.ScrollableHeight);
            double diff = _wheelTarget - _wheelPos;
            if (Math.Abs(diff) < 0.05) { _wheelPos = _wheelTarget; Place(sv, _wheelPos); StopWheel(); return; }
            // aproxima ~ 63% do caminho a cada 90 ms (desaceleração exponencial)
            _wheelPos += diff * (1 - Math.Exp(-dt / 90.0));
            Place(sv, _wheelPos);
        }

        // O conteúdo da lista vira uma imagem pronta na placa de vídeo: rolar só move essa imagem,
        // sem redesenhar texto, cards e gráficos a cada quadro.
        // A lista só anda em pixels inteiros; a fração que sobra vai num deslocamento fino
        // da imagem em cache. Assim o fim da freada desliza contínuo, sem andar em degraus.
        static void Place(ScrollViewer sv, double pos)
        {
            double whole = Math.Floor(pos);
            sv.ScrollToVerticalOffset(whole);
            if (sv.Content is UIElement el)
            {
                if (el.RenderTransform is not TranslateTransform tt) el.RenderTransform = tt = new TranslateTransform();
                tt.Y = -(pos - whole);
            }
        }

        void CacheContent(ScrollViewer sv)
        {
            if (sv.Content is not UIElement el || el.CacheMode != null) return;
            double scale = 1;
            try { scale = VisualTreeHelper.GetDpi(this).DpiScaleX; } catch { }
            el.CacheMode = new BitmapCache(scale) { SnapsToDevicePixels = true };
        }

        void StopWheel()
        {
            _wheelRunning = false;
            CompositionTarget.Rendering -= OnWheelFrame;
        }

        // ---------------- fundo acrílico (igual ao painel do Windows 11) ----------------

        void ApplyBackdrop(IntPtr h)
        {
            bool ok = false;
            try
            {
                int dark = Theme.IsLight ? 0 : 1;
                DwmSetWindowAttribute(h, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
                int round = DWMWCP_ROUND;
                DwmSetWindowAttribute(h, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
                if (Environment.OSVersion.Version.Build >= 22621)
                {
                    var src = HwndSource.FromHwnd(h);
                    if (src?.CompositionTarget != null) src.CompositionTarget.BackgroundColor = Colors.Transparent;
                    var m = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                    DwmExtendFrameIntoClientArea(h, ref m);
                    int type = DWMSBT_TRANSIENTWINDOW;
                    ok = DwmSetWindowAttribute(h, DWMWA_SYSTEMBACKDROP_TYPE, ref type, sizeof(int)) == 0;
                }
            }
            catch (Exception ex) { Log.Write("backdrop: " + ex.Message); }
            // Sem botões de janela (o "X" que o Windows desenharia no canto).
            int style = GetWindowLong(h, GWL_STYLE);
            SetWindowLong(h, GWL_STYLE, style & ~(WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX));
            // Tom escuro forte por cima do acrílico, como no painel do Windows:
            // só um toque leve da cor do papel de parede passa.
            _backdropOk = ok;
            ApplyWindowTheme();
        }

        bool _backdropOk;

        /// <summary>Cor do fundo e modo claro/escuro da moldura, conforme o tema.</summary>
        public void ApplyWindowTheme()
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h != IntPtr.Zero)
            {
                int dark = Theme.IsLight ? 0 : 1;
                try { DwmSetWindowAttribute(h, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int)); } catch { }
            }
            // Por cima do acrílico vai um tom forte (escuro ou claro), como no painel do Windows:
            // só um toque leve da cor do papel de parede passa.
            Surface.Background = Theme.IsLight
                ? new SolidColorBrush(_backdropOk ? System.Windows.Media.Color.FromArgb(0xC8, 0xF3, 0xF3, 0xF3) : System.Windows.Media.Color.FromRgb(0xF3, 0xF3, 0xF3))
                : new SolidColorBrush(_backdropOk ? System.Windows.Media.Color.FromArgb(0xD6, 0x24, 0x24, 0x24) : System.Windows.Media.Color.FromRgb(0x2B, 0x2B, 0x2B));
        }

        const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20, DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWA_SYSTEMBACKDROP_TYPE = 38;
        const int DWMWCP_ROUND = 2, DWMSBT_TRANSIENTWINDOW = 3;
        [StructLayout(LayoutKind.Sequential)] struct MARGINS { public int Left, Right, Top, Bottom; }
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS m);

        // ---------------- mesma altura em todas as telas ----------------
        // As outras telas (configurações, etc.) ficam com a altura da tela de desempenho
        // e o resto rola.

        double _mainHeight;

        void MatchMainHeight()
        {
            if (VM.Page == "main")
            {
                if (SizeToContent != SizeToContent.Height) SizeToContent = SizeToContent.Height;
            }
            else if (_mainHeight > 0)
            {
                SizeToContent = SizeToContent.Manual;
                Height = SnapHeight(Math.Min(_mainHeight, MaxHeight));
            }
        }

        // ---------------- modo de edição (lápis) ----------------

        FlyoutVM VM => (FlyoutVM)DataContext;
        ItemVM _drag;
        Point _dragStart;
        bool _dragMoved;

        void OnToggleEdit(object sender, RoutedEventArgs e)
        {
            if (VM.EditMode) EndEdit();
            else VM.EditMode = true;
        }

        void EndEdit()
        {
            if (!VM.EditMode) return;
            StopDrag();
            VM.EditMode = false;
            VM.SaveOrder();
        }

        void OnMoveUp(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is ItemVM it) { int i = VM.Items.IndexOf(it); VM.Move(i, i - 1); }
        }

        void OnMoveDown(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is ItemVM it) { int i = VM.Items.IndexOf(it); VM.Move(i, i + 1); }
        }

        void Cards_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!VM.EditMode) return;
            if (FindParent<System.Windows.Controls.Button>(e.OriginalSource as DependencyObject) != null) return;
            ItemVM it = null;
            for (var d = e.OriginalSource as DependencyObject; d != null && it == null;
                 d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                if (d is FrameworkElement f && f.DataContext is ItemVM vm) it = vm;
            if (it == null) return;
            _drag = it;
            _dragStart = e.GetPosition(Cards);
            _dragMoved = false;
            it.IsDragging = true;
            Cards.CaptureMouse();
            e.Handled = true;
        }

        void Cards_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (_drag == null || !Cards.IsMouseCaptured) return;
            var pos = e.GetPosition(Cards);
            if (!_dragMoved && Math.Abs(pos.Y - _dragStart.Y) < 4 && Math.Abs(pos.X - _dragStart.X) < 4) return;
            _dragMoved = true;
            int cur = VM.Items.IndexOf(_drag);
            for (int i = 0; i < VM.Items.Count; i++)
            {
                if (i == cur) continue;
                if (Cards.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement c) continue;
                var tl = c.TranslatePoint(new Point(0, 0), Cards);
                var top = tl.Y;
                var mid = top + c.ActualHeight / 2;
                bool cross = IsGrid
                    ? new Rect(tl, new Size(c.ActualWidth, c.ActualHeight)).Contains(pos)   // grade: soltou em cima de outro card
                    : i > cur ? pos.Y > mid && pos.Y < top + c.ActualHeight + 6 : pos.Y < mid && pos.Y > top - 6;
                if (cross) { VM.Move(cur, i); break; }
            }
        }

        void Cards_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_drag == null) return;
            StopDrag();
            e.Handled = true;
        }

        void StopDrag()
        {
            if (_drag != null) _drag.IsDragging = false;
            _drag = null;
            if (Cards.IsMouseCaptured) Cards.ReleaseMouseCapture();
        }

        static T FindParent<T>(DependencyObject d) where T : DependencyObject
        {
            while (d != null)
            {
                if (d is T t) return t;
                d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return null;
        }

        void Reposition()
        {
            ComputeTarget();
            if (!_animating) MoveTo(_ty, true, false);
        }

        // ---------------- configurações (engrenagem) ----------------

        static Brush Accent => new SolidColorBrush(Theme.Rgb(0x4C, 0xC2, 0xFF));
        bool _checking;

        public void OpenSettings() => OnSettings(null, null);
        public void OpenDiagnose() => OnDiagnose(null, null);

        void OnSettings(object sender, RoutedEventArgs e)
        {
            _themeLoading = true;
            var tm = Settings.Current.Theme ?? "auto";
            ThemeAuto.IsChecked = tm == "auto"; ThemeLight.IsChecked = tm == "light"; ThemeDark.IsChecked = tm == "dark";
            LayoutGrid.IsChecked = IsGrid; LayoutList.IsChecked = !IsGrid;
            _themeLoading = false;
            AutoUpdate.IsChecked = Settings.Current.AutoUpdate;
            WatchStartup.IsChecked = Settings.Current.WatchStartup;
            NetSpeedSwitch.IsChecked = Settings.Current.ShowNetSpeed;
            BuildOverlaySettings();
            VersionText.Text = "Vitals " + Updater.CurrentText;
            if (Updater.Ready != null) ShowReady(Updater.Ready);
            else if (!_checking) { UpdateStatus.Text = "Veja se tem uma versão nova do Vitals."; UpdateButton.Content = "Procurar atualizações"; UpdateButton.Style = (Style)FindResource("Pill"); }
            VM.Page = "settings";
        }

        // ---------------- layout dos cards (lista ou grade) ----------------

        static bool IsGrid => Settings.Current.CardLayout == "grid";
        DataTemplate _listTemplate;

        void ApplyCardLayout()
        {
            _listTemplate ??= Cards.ItemTemplate;
            if (IsGrid)
            {
                var f = new FrameworkElementFactory(typeof(System.Windows.Controls.Primitives.UniformGrid));
                f.SetValue(System.Windows.Controls.Primitives.UniformGrid.ColumnsProperty, 2);
                Cards.ItemsPanel = new ItemsPanelTemplate(f);
                Cards.ItemTemplate = (DataTemplate)FindResource("GridCardTemplate");
                Cards.Margin = new Thickness(-3, 0, -3, 0);
            }
            else
            {
                Cards.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(StackPanel)));
                Cards.ItemTemplate = _listTemplate;
                Cards.Margin = new Thickness(0);
            }
        }

        void OnLayoutPick(object sender, RoutedEventArgs e)
        {
            if (_themeLoading) return;
            Settings.Current.CardLayout = sender == LayoutGrid ? "grid" : "list";
            Settings.Current.Save();
            ApplyCardLayout();
            _mainHeight = 0; // a altura da tela principal muda com o layout
        }

        bool _themeLoading;
        void OnThemePick(object sender, RoutedEventArgs e)
        {
            if (_themeLoading || sender is not FrameworkElement fe) return;
            Settings.Current.Theme = (string)fe.Tag;
            Settings.Current.Save();
            Theme.Apply();
        }

        void OnBack(object sender, RoutedEventArgs e) => VM.Page = VM.Page == "notes" || (VM.Page == "startup" && _startupFromSettings) ? "settings" : "main";

        async void OnCheckUpdates(object sender, RoutedEventArgs e)
        {
            if (Updater.Ready != null) { Install(); return; }
            if (_checking) return;
            _checking = true;
            UpdateButton.IsEnabled = false;
            UpdateStatus.Text = "Procurando...";
            try
            {
                var (r, info) = await Updater.CheckAsync();
                switch (r)
                {
                    case Updater.Result.Found:
                        UpdateStatus.Text = $"Versão {info.Version} encontrada. Baixando...";
                        if (await Updater.DownloadAsync(info)) ShowReady(info);
                        else UpdateStatus.Text = "Não consegui baixar a versão nova. Tente de novo mais tarde.";
                        break;
                    case Updater.Result.UpToDate: UpdateStatus.Text = "Você já tem a versão mais nova."; break;
                    case Updater.Result.NoReleases: UpdateStatus.Text = "Ainda não tem nenhuma versão publicada."; break;
                    default: UpdateStatus.Text = "Sem conexão com a internet. Tente de novo mais tarde."; break;
                }
            }
            finally { _checking = false; UpdateButton.IsEnabled = true; }
        }

        public void ShowReady(UpdateInfo info)
        {
            UpdateStatus.Text = $"A versão {info.Version} está pronta. Leva poucos segundos e o Vitals abre de novo sozinho.";
            UpdateButton.Content = "Atualizar agora";
            UpdateButton.Style = (Style)FindResource("AccentPill");
        }

        void Install()
        {
            if (!((App)Application.Current).InstallUpdate()) UpdateStatus.Text = "A atualização foi cancelada. Clique de novo quando quiser.";
        }

        void OnAutoUpdate(object sender, RoutedEventArgs e)
        {
            Settings.Current.AutoUpdate = AutoUpdate.IsChecked == true;
            Settings.Current.Save();
        }

        void OnOpenGitHub(object sender, RoutedEventArgs e)
        {
            HideFlyout();
            try { Process.Start(new ProcessStartInfo(Updater.RepoUrl) { UseShellExecute = true }); } catch { }
        }

        void OnShowNotes(object sender, RoutedEventArgs e)
        {
            NotesList.Children.Clear();
            var cur = Updater.CurrentText;
            foreach (var n in ReleaseNotes.All())
            {
                var card = new Border { CornerRadius = new CornerRadius(6), Background = CardFill, BorderBrush = CardStroke, BorderThickness = new Thickness(1), Padding = new Thickness(14, 10, 14, 12), Margin = new Thickness(0, 0, 0, 6) };
                var sp = new StackPanel();
                var head = new StackPanel { Orientation = Orientation.Horizontal };
                head.Children.Add(new TextBlock { Text = "Versão " + n.Version, FontSize = 13, FontWeight = FontWeights.SemiBold });
                if (n.Version == cur)
                    head.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = Accent, Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock { Text = "ATUAL", FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Theme.OnAccent } });
                sp.Children.Add(head);
                foreach (var it in n.Items)
                {
                    var row = new Grid { Margin = new Thickness(0, 5, 0, 0) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
                    row.ColumnDefinitions.Add(new ColumnDefinition());
                    row.Children.Add(new TextBlock { Text = "•", Foreground = new SolidColorBrush(Theme.Rgb(0xA8, 0xA8, 0xA8)) });
                    var tb = new TextBlock { Text = it, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Theme.Rgb(0xD6, 0xD6, 0xD6)), FontSize = 12 };
                    Grid.SetColumn(tb, 1);
                    row.Children.Add(tb);
                    sp.Children.Add(row);
                }
                card.Child = sp;
                NotesList.Children.Add(card);
            }
            VM.Page = "notes";
        }

        // ---------------- internet e alerta de temperatura ----------------

        void OnNetSpeed(object sender, RoutedEventArgs e)
        {
            Settings.Current.ShowNetSpeed = NetSpeedSwitch.IsChecked == true;
            Settings.Current.Save();
            ((App)Application.Current).ApplyNetSpeed();
        }

        // ---------------- o que está ocupando espaço ----------------

        System.Threading.CancellationTokenSource _spaceCts;
        static readonly System.Collections.Generic.Dictionary<string, (System.Collections.Generic.List<SpaceCategory> Cats, DateTime At)> _spaceCache = new();

        void OnExploreDisk(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not ItemVM it) return;
            if (it.Drives != null && it.Drives.Count > 0) OpenSpacePage(it.Drives, it.Title);
            else if (it.HasDetail) OpenDetail(it.Key, it.Title);
        }

        void OnNetClick(object sender, RoutedEventArgs e) => OpenDetail("net", "Internet");

        /// <summary>Abre o painel direto na página da internet (clique no contador da barra de tarefas).</summary>
        public void OpenNetPage()
        {
            if (!IsOpen) ShowFlyout();
            OpenDetail("net", "Internet");
        }

        /// <summary>Abre o painel direto na página do disco (aviso de saúde).</summary>
        public void OpenDiskPage(DiskMetric d)
        {
            if (d == null || d.Letters.Count == 0) return;
            if (!IsOpen) ShowFlyout();
            OpenSpacePage(d.Letters, d.IsNvme ? "SSD NVMe" : d.IsHdd ? "Disco Rígido" : "SSD");
        }

        async void OpenSpacePage(System.Collections.Generic.List<char> drives, string title)
        {
            if (VM.EditMode) EndEdit();
            _spaceCts?.Cancel();
            var cts = _spaceCts = new System.Threading.CancellationTokenSource();
            VM.SpaceTitle = "Espaço no " + string.Join(" ", drives.Select(d => d + ":"));
            VM.Page = "space";
            SpaceList.Children.Clear();

            // resumo do disco
            long total = 0, free = 0;
            foreach (var d in drives)
                try { var di = new System.IO.DriveInfo(d.ToString()); if (di.IsReady) { total += di.TotalSize; free += di.TotalFreeSpace; } } catch { }
            long used = total - free;
            var head = new StackPanel { Margin = new Thickness(6, 2, 6, 12) };
            head.Children.Add(new TextBlock { Text = $"{title}: {Bytes(used)} usados de {Bytes(total)}", FontSize = 13, FontWeight = FontWeights.SemiBold });
            head.Children.Add(new ProgressBar { Style = (Style)FindResource("Bar"), Value = total > 0 ? used * 100.0 / total : 0, Margin = new Thickness(0, 8, 0, 0) });
            head.Children.Add(new TextBlock { Text = $"{Bytes(free)} livres", Foreground = Gray(0xA8), FontSize = 11.5, Margin = new Thickness(0, 6, 0, 0) });
            SpaceList.Children.Add(head);
            var disk = App.LastSnapshot?.Disks?.FirstOrDefault(x => x.Letters.Intersect(drives).Any());
            if (disk != null) SpaceList.Children.Add(HealthCard(disk));
            var status = new TextBlock { Text = "Procurando as pastas...", Foreground = Gray(0xA8), FontSize = 11.5, Margin = new Thickness(6, 0, 6, 8) };
            SpaceList.Children.Add(status);
            var rows = new StackPanel();
            SpaceList.Children.Add(rows);
            SpaceList.Children.Add(new TextBlock { Text = "Clique num grupo para ver o que tem dentro. A medição pode levar alguns segundos em discos cheios.", TextWrapping = TextWrapping.Wrap, Foreground = Gray(0x8C), FontSize = 11, Margin = new Thickness(6, 6, 6, 0) });
            SpaceScroll.ScrollToTop();

            System.Collections.Generic.List<SpaceCategory> cats = null;
            string key = string.Join("", drives);
            _spaceKey = key;
            // Já mediu há pouco? Mostra na hora e só confere de novo por trás.
            bool cached = _spaceCache.TryGetValue(key, out var prev) && (DateTime.Now - prev.At).TotalMinutes < 30;
            if (cached)
            {
                status.Text = "Do maior para o menor:";
                RenderSpace(rows, prev.Cats, used, true);
            }
            try
            {
                cats = await System.Threading.Tasks.Task.Run(() => DiskSpace.Plan(drives));
                if (cts.IsCancellationRequested) return;
                if (!cached) RenderSpace(rows, cats, used, false);
                await System.Threading.Tasks.Task.Run(() => DiskSpace.Measure(cats, msg => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (cts.IsCancellationRequested || cached) return;
                    status.Text = msg;
                    RenderSpace(rows, cats, used, false);
                })), cts.Token));
                if (cts.IsCancellationRequested) return;
                _spaceCache[key] = (cats, DateTime.Now);
                status.Text = "Pronto. Do maior para o menor:";
                RenderSpace(rows, cats, used, true);
            }
            catch (Exception ex)
            {
                Log.Write("espaço: " + ex.Message);
                status.Text = "Não consegui medir tudo agora.";
            }
        }

        void RenderSpace(StackPanel rows, System.Collections.Generic.List<SpaceCategory> cats, long used, bool final)
        {
            rows.Children.Clear();
            var done = cats.Where(c => c.Done && c.Bytes > 0).ToList();
            long known = done.Sum(c => c.Bytes);
            var shown = done.Where(c => !c.Name.StartsWith("Pasta ") || c.Bytes >= 512L * 1024 * 1024).OrderByDescending(c => c.Bytes).ToList();
            long hiddenSmall = done.Except(shown).Sum(c => c.Bytes);
            foreach (var c in shown) rows.Children.Add(c.Items.Count > 0 ? SpaceCategoryRow(c, used) : SpaceRow(c.Name, c.Hint, c.Bytes, used, c.OpenPath));
            if (final)
            {
                long other = Math.Max(0, used - known) + hiddenSmall;
                if (other > 256L * 1024 * 1024)
                    rows.Children.Add(SpaceRow("Outros", "Pontos de restauração, arquivos do sistema e pastas pequenas", other, used, null));
            }
            foreach (var c in cats.Where(c => !c.Done))
                rows.Children.Add(SpaceRow(c.Name, "medindo...", -1, used, null));
        }

        UIElement SpaceRow(string name, string hint, long bytes, long used, string open)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var sp = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            sp.Children.Add(new TextBlock { Text = name, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(new TextBlock { Text = hint, FontSize = 11, Foreground = Gray(0x9C), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
            g.Children.Add(sp);
            var size = new TextBlock { Text = bytes < 0 ? "" : Bytes(bytes), FontSize = 13, VerticalAlignment = VerticalAlignment.Top };
            Grid.SetColumn(size, 1);
            g.Children.Add(size);
            var outer = new StackPanel();
            outer.Children.Add(g);
            if (bytes >= 0 && used > 0)
                outer.Children.Add(new ProgressBar { Style = (Style)FindResource("Bar"), Height = 3, Value = Math.Min(100, bytes * 100.0 / used), Margin = new Thickness(0, 7, 0, 0) });
            var card = Card(outer, null);
            card.Padding = new Thickness(14, 9, 14, 10);
            card.Opacity = bytes < 0 ? 0.55 : 1;
            if (open != null)
            {
                card.Cursor = Cursors.Hand;
                card.MouseEnter += (s, e) => card.Background = CardHover;
                card.MouseLeave += (s, e) => card.Background = CardFill;
                card.MouseLeftButtonUp += (s, e) =>
                {
                    HideFlyout();
                    try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + open + "\"") { UseShellExecute = true }); } catch { }
                };
            }
            return card;
        }

        static string Bytes(double b)
        {
            var br = new System.Globalization.CultureInfo("pt-BR");
            double gb = b / (1024.0 * 1024 * 1024);
            if (gb >= 1000) return (gb / 1024).ToString("0.00", br) + " TB";
            if (gb >= 10) return gb.ToString("0", br) + " GB";
            if (gb >= 1) return gb.ToString("0.0", br) + " GB";
            return (b / (1024.0 * 1024)).ToString("0", br) + " MB";
        }

        // ---------------- programas que abrem com o Windows ----------------

        bool _startupFromSettings;
        public bool StartupOpen => VM.Page == "startup";

        void OnWatchStartup(object sender, RoutedEventArgs e)
        {
            Settings.Current.WatchStartup = WatchStartup.IsChecked == true;
            Settings.Current.Save();
        }

        void OnShowStartup(object sender, RoutedEventArgs e)
        {
            _startupFromSettings = true;
            OpenStartupPage(App.PendingStartup);
        }

        public async void OpenStartupPage(System.Collections.Generic.List<StartupEntry> pending)
        {
            if (!IsOpen) ShowFlyout();
            if (VM.EditMode) EndEdit();
            if (VM.Page != "settings" && VM.Page != "startup") _startupFromSettings = false;
            VM.Page = "startup";
            StartupList.Children.Clear();
            StartupList.Children.Add(new TextBlock { Text = "Lendo a lista...", Foreground = Gray(0xA8), Margin = new Thickness(6, 4, 6, 12) });
            System.Collections.Generic.List<StartupEntry> all;
            try { all = await System.Threading.Tasks.Task.Run(StartupWatcher.ReadAll); }
            catch { all = new System.Collections.Generic.List<StartupEntry>(); }
            if (VM.Page != "startup") return;
            StartupList.Children.Clear();
            pending.RemoveAll(p => !all.Any(a => a.Id == p.Id && a.Enabled));
            if (pending.Count > 0)
            {
                StartupList.Children.Add(Section("Novos"));
                foreach (var p in pending.ToList())
                    StartupList.Children.Add(NewEntryCard(all.First(a => a.Id == p.Id), pending));
            }
            StartupList.Children.Add(Section(pending.Count > 0 ? "Todos" : "Desligue o que não precisa abrir sozinho"));
            if (all.Count == 0)
                StartupList.Children.Add(new TextBlock { Text = "Nenhum programa abre junto com o Windows.", Foreground = Gray(0xA8), Margin = new Thickness(6, 0, 6, 8) });
            foreach (var entry in all) StartupList.Children.Add(EntryRow(entry, pending));
            StartupList.Children.Add(new TextBlock { Text = "Bloquear não apaga nada: o programa só deixa de abrir sozinho. Dá para ligar de novo aqui ou no Gerenciador de Tarefas.", TextWrapping = TextWrapping.Wrap, Foreground = Gray(0x8C), FontSize = 11, Margin = new Thickness(6, 4, 6, 0) });
            StartupScroll.ScrollToTop();
        }

        UIElement EntryRow(StartupEntry entry, System.Collections.Generic.List<StartupEntry> pending)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var sp = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            sp.Children.Add(new TextBlock { Text = entry.Friendly, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = entry.Command });
            var status = new TextBlock { Foreground = Gray(0xA8), FontSize = 11.5, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            void Refresh() => status.Text = (entry.Enabled ? "Abre com o Windows" : "Bloqueado") + " · " + entry.Where;
            Refresh();
            sp.Children.Add(status);
            g.Children.Add(sp);
            var sw = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = entry.Enabled, VerticalAlignment = VerticalAlignment.Center };
            sw.Click += (s, e) =>
            {
                bool want = sw.IsChecked == true;
                if (!StartupWatcher.SetEnabled(entry, want)) sw.IsChecked = !want;
                Refresh();
                pending.RemoveAll(x => x.Id == entry.Id);
            };
            Grid.SetColumn(sw, 1);
            g.Children.Add(sw);
            return Card(g, null);
        }

        UIElement NewEntryCard(StartupEntry entry, System.Collections.Generic.List<StartupEntry> pending)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = entry.Friendly, FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            sp.Children.Add(new TextBlock { Text = "Se colocou para abrir junto com o Windows. Se você não instalou nada agora ou não conhece, bloqueie.", TextWrapping = TextWrapping.Wrap, Foreground = Gray(0xC8), FontSize = 12, Margin = new Thickness(0, 4, 0, 0) });
            sp.Children.Add(new TextBlock { Text = entry.Command, TextWrapping = TextWrapping.Wrap, Foreground = Gray(0x8C), FontSize = 10.5, Margin = new Thickness(0, 4, 0, 0) });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            var block = new Button { Content = "Bloquear", Style = (Style)FindResource("AccentPill"), Margin = new Thickness(0, 0, 8, 0) };
            var keep = new Button { Content = "Deixar abrir", Style = (Style)FindResource("Pill") };
            block.Click += (s, e) => { StartupWatcher.SetEnabled(entry, false); pending.RemoveAll(x => x.Id == entry.Id); OpenStartupPage(pending); };
            keep.Click += (s, e) => { pending.RemoveAll(x => x.Id == entry.Id); OpenStartupPage(pending); };
            buttons.Children.Add(block);
            buttons.Children.Add(keep);
            sp.Children.Add(buttons);
            return Card(sp, Accent);
        }

        static Brush CardFill => new SolidColorBrush(Theme.Argb(0x0F, 0xFF, 0xFF, 0xFF));
        static Brush CardStroke => new SolidColorBrush(Theme.Argb(0x17, 0xFF, 0xFF, 0xFF));
        static Brush CardHover => new SolidColorBrush(Theme.Argb(0x1A, 0xFF, 0xFF, 0xFF));
        static Brush Gray(byte v) => new SolidColorBrush(Theme.Rgb(v, v, v));

        static UIElement Section(string text) => new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Gray(0xA8), Margin = new Thickness(6, 4, 0, 8) };

        static Border Card(UIElement child, Brush border) => new Border
        {
            CornerRadius = new CornerRadius(6), Background = CardFill,
            BorderBrush = border ?? CardStroke, BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 11, 14, 12), Margin = new Thickness(0, 0, 0, 6), Child = child,
        };

        // ---------------- por que o PC está lento? ----------------

        bool _diagnosing;

        async void OnDiagnose(object sender, RoutedEventArgs e)
        {
            if (_diagnosing) return;
            if (VM.EditMode) EndEdit();
            _diagnosing = true;
            VM.Page = "diag";
            DiagAgain.IsEnabled = false;
            DiagList.Children.Clear();
            DiagList.Children.Add(DiagCard(Severity.Info, "Analisando o PC...", "Estou observando os programas, a memória, os discos e as temperaturas por alguns segundos.", null, null, null, true));
            DiagScroll.ScrollToTop();
            try
            {
                var d = await Diagnoser.RunAsync(App.LastSnapshot);
                if (VM.Page != "diag") return;
                DiagList.Children.Clear();
                DiagList.Children.Add(DiagHeader(d));
                foreach (var f in d.Findings)
                    DiagList.Children.Add(DiagCard(f.Level, f.Title, f.Text, f.Tip, f.ActionLabel, f.Action, false, f.ConfirmLabel));
                DiagList.Children.Add(CleanCard());
            }
            catch (Exception ex)
            {
                Log.Write("diagnóstico: " + ex.Message);
                DiagList.Children.Clear();
                DiagList.Children.Add(DiagCard(Severity.Info, "Não consegui analisar agora", "Tente de novo em alguns segundos.", null, null, null, false));
            }
            finally { _diagnosing = false; DiagAgain.IsEnabled = true; }
        }

        static Brush SevBrush(Severity s) => new SolidColorBrush(s switch
        {
            Severity.High => Theme.Rgb(0xFF, 0x6B, 0x6B),
            Severity.Warn => Theme.Rgb(0xFF, 0xB0, 0x4C),
            Severity.Ok => Theme.Rgb(0x6C, 0xCB, 0x5F),
            _ => Theme.Rgb(0x4C, 0xC2, 0xFF),
        });

        // Limpar arquivos temporários (%TEMP%, Windows\Temp e Prefetch).
        // ---------------- saúde do disco ----------------

        static Brush LevelBrush(HealthLevel l) => new SolidColorBrush(l switch
        {
            HealthLevel.Good => Theme.Rgb(0x6C, 0xCB, 0x5F),
            HealthLevel.Attention => Theme.Rgb(0xFF, 0xB0, 0x4C),
            HealthLevel.Risk => Theme.Rgb(0xFF, 0x6B, 0x6B),
            _ => Theme.Rgb(0x9C, 0x9C, 0x9C),
        });

        /// <summary>Card "Saúde do disco" no topo da página do disco (a leitura é feita fora da tela).</summary>
        UIElement HealthCard(DiskMetric disk)
        {
            const double indent = 20;
            var sp = new StackPanel();
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(indent) });
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var dot = new Ellipse { Width = 9, Height = 9, Fill = LevelBrush(HealthLevel.Unknown), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 0, 0) };
            head.Children.Add(dot);
            var t = new TextBlock { Text = "Saúde do disco", FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(t, 1);
            head.Children.Add(t);
            var state = new TextBlock { Text = "Verificando...", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Gray(0xA8) };
            Grid.SetColumn(state, 2);
            head.Children.Add(state);
            sp.Children.Add(head);
            var body = new StackPanel { Margin = new Thickness(indent, 0, 0, 0) };
            sp.Children.Add(body);
            var card = Card(sp, null);
            card.Margin = new Thickness(0, 0, 0, 12);

            async void Load()
            {
                DiskHealthInfo h = null;
                try { h = await System.Threading.Tasks.Task.Run(() => DiskHealth.Get(disk)); } catch { }
                if (h == null) { state.Text = "Sem informações"; return; }
                var brush = LevelBrush(h.Level);
                dot.Fill = brush;
                state.Text = h.LevelText;
                state.Foreground = h.Level == HealthLevel.Unknown ? Gray(0xA8) : brush;
                if (h.Level >= HealthLevel.Attention) card.BorderBrush = new SolidColorBrush(Theme.Argb(0x60, ((SolidColorBrush)brush).Color.R, ((SolidColorBrush)brush).Color.G, ((SolidColorBrush)brush).Color.B));

                body.Children.Add(new TextBlock { Text = h.Advice, TextWrapping = TextWrapping.Wrap, Foreground = Gray(0xBE), FontSize = 12, LineHeight = 17, Margin = new Thickness(0, 5, 0, 0) });

                // números principais
                var stats = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
                if (h.LifeLeft.HasValue) stats.Children.Add(HealthStat("Vida útil", h.LifeLeft + "% restante"));
                if (disk.IsHdd || h.Reallocated.HasValue)
                    stats.Children.Add(HealthStat("Setores com defeito", ((h.Reallocated ?? 0) + (h.Pending ?? 0) + (h.Uncorrectable ?? 0)).ToString("N0", new System.Globalization.CultureInfo("pt-BR"))));
                if (h.PowerOnHours.HasValue) stats.Children.Add(HealthStat("Tempo ligado", PowerOn(h.PowerOnHours.Value)));
                if (stats.Children.Count > 0) body.Children.Add(stats);

                // o que foi encontrado
                foreach (var f in h.Findings)
                {
                    var row = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
                    var title = new StackPanel { Orientation = Orientation.Horizontal };
                    title.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = LevelBrush(f.Level), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7, 0) });
                    title.Children.Add(new TextBlock { Text = f.Title, FontSize = 12, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                    row.Children.Add(title);
                    row.Children.Add(new TextBlock { Text = f.Detail, TextWrapping = TextWrapping.Wrap, Foreground = Gray(0xA8), FontSize = 11.5, LineHeight = 16, Margin = new Thickness(13, 2, 0, 0) });
                    body.Children.Add(row);
                }
            }
            Load();
            return card;
        }

        static UIElement HealthStat(string label, string value)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 0, 18, 0) };
            sp.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = Gray(0x9C) });
            sp.Children.Add(new TextBlock { Text = value, FontSize = 13, Margin = new Thickness(0, 2, 0, 0) });
            return sp;
        }

        static string PowerOn(long hours)
        {
            if (hours < 48) return hours + (hours == 1 ? " hora" : " horas");
            long days = hours / 24;
            if (days < 60) return days + " dias";
            double years = days / 365.0;
            if (years < 1) return (days / 30) + " meses";
            return years.ToString(years < 10 ? "0.#" : "0", new System.Globalization.CultureInfo("pt-BR")) + (years < 2 ? " ano" : " anos");
        }

        UIElement CleanCard()
        {
            const double indent = 20;
            var sp = new StackPanel();
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(indent) });
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.Children.Add(new Ellipse { Width = 9, Height = 9, Fill = Accent, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 0, 0) });
            var t = new TextBlock { Text = "Limpar arquivos temporários", FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(t, 1);
            head.Children.Add(t);
            sp.Children.Add(head);

            var body = new StackPanel { Margin = new Thickness(indent, 0, 0, 0) };
            body.Children.Add(new TextBlock { Text = "Os programas e o Windows deixam arquivos que não servem mais nas pastas %TEMP%, Temp e Prefetch. O que estiver em uso é pulado sozinho.", TextWrapping = TextWrapping.Wrap, Foreground = Gray(0xBE), FontSize = 12, LineHeight = 17, Margin = new Thickness(0, 5, 0, 0) });
            var status = new TextBlock { Text = "Medindo...", TextWrapping = TextWrapping.Wrap, Foreground = Gray(0xE6), FontSize = 12, Margin = new Thickness(0, 8, 0, 0) };
            body.Children.Add(status);
            var b = new Button { Content = "Limpar", Style = (Style)FindResource("AccentPill"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0), IsEnabled = false };
            body.Children.Add(b);
            sp.Children.Add(body);

            async void Measure()
            {
                long size = 0;
                try { size = await System.Threading.Tasks.Task.Run(TempCleaner.Measure); } catch { }
                status.Text = size >= 1024 * 1024 ? $"Dá para liberar uns {Bytes(size)}." : "Já está limpo.";
                b.IsEnabled = size >= 1024 * 1024;
            }
            Measure();

            b.Click += async (s, e) =>
            {
                b.IsEnabled = false;
                b.Content = "Limpando...";
                status.Text = "Apagando os arquivos que não estão em uso...";
                TempCleaner.Result r = null;
                try { r = await System.Threading.Tasks.Task.Run(TempCleaner.Clean); } catch (Exception ex) { Log.Write("limpeza: " + ex.Message); }
                b.Content = "Pronto";
                if (r == null) { status.Text = "Não consegui limpar agora."; return; }
                status.Text = $"Pronto: liberou {Bytes(r.Freed)}." + (r.Skipped > 0 ? $" {r.Skipped} {(r.Skipped == 1 ? "arquivo estava" : "arquivos estavam")} em uso e {(r.Skipped == 1 ? "ficou" : "ficaram")} para depois." : "");
            };
            return Card(sp, null);
        }

        UIElement DiagHeader(Diagnosis d)
        {
            var sp = new StackPanel { Margin = new Thickness(6, 2, 6, 12) };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Ellipse { Width = 10, Height = 10, Fill = SevBrush(d.Level), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 8, 0) });
            row.Children.Add(new TextBlock { Text = d.Headline, FontSize = 15, FontWeight = FontWeights.SemiBold });
            sp.Children.Add(row);
            sp.Children.Add(new TextBlock { Text = d.Summary, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Theme.Rgb(0xC8, 0xC8, 0xC8)), FontSize = 12, Margin = new Thickness(0, 6, 0, 0) });
            return sp;
        }

        UIElement DiagCard(Severity lvl, string title, string text, string tip, string actionLabel, Action action, bool loading, string confirmLabel = null)
        {
            // layout: [ponto colorido] título
            //                          explicação
            //                          ┌ O que fazer ─────────┐
            //                          │ dica                 │
            //                          └──────────────────────┘
            //                          [botão]
            const double indent = 20;
            var sp = new StackPanel();

            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(indent) });
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.Children.Add(new Ellipse { Width = 9, Height = 9, Fill = SevBrush(lvl), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 0, 0) });
            var t = new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(t, 1);
            head.Children.Add(t);
            sp.Children.Add(head);

            var body = new StackPanel { Margin = new Thickness(indent, 0, 0, 0) };
            if (!string.IsNullOrEmpty(text))
                body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Gray(0xBE), FontSize = 12, LineHeight = 17, Margin = new Thickness(0, 5, 0, 0) });
            if (!string.IsNullOrEmpty(tip))
            {
                var box = new StackPanel();
                box.Children.Add(new TextBlock { Text = "O que fazer", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Accent });
                box.Children.Add(new TextBlock { Text = tip, TextWrapping = TextWrapping.Wrap, FontSize = 12, LineHeight = 17, Foreground = Gray(0xE6), Margin = new Thickness(0, 3, 0, 0) });
                body.Children.Add(new Border { CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(Theme.Argb(0x26, 0, 0, 0)), Padding = new Thickness(10, 8, 10, 9), Margin = new Thickness(0, 10, 0, 0), Child = box });
            }
            if (actionLabel != null && action != null)
            {
                var b = new Button { Content = actionLabel, Style = (Style)FindResource(confirmLabel != null ? "Pill" : "AccentPill"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
                bool armed = false;
                b.Click += (s, e) =>
                {
                    if (confirmLabel != null && !armed)
                    {
                        armed = true;
                        b.Content = confirmLabel;
                        b.Style = (Style)FindResource("AccentPill");
                        return;
                    }
                    action();
                    b.IsEnabled = false;
                    b.Content = "Pronto";
                };
                body.Children.Add(b);
            }
            if (loading)
            {
                var pb = new ProgressBar { Style = (Style)FindResource("Bar"), Margin = new Thickness(0, 10, 0, 0), Value = 0 };
                pb.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty, new DoubleAnimation(0, 100, TimeSpan.FromMilliseconds(2400)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
                body.Children.Add(pb);
            }
            sp.Children.Add(body);
            return Card(sp, null);
        }

        void OnTaskManager(object sender, RoutedEventArgs e)
        {
            HideFlyout();
            try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); } catch { }
        }

        void OnExit(object sender, RoutedEventArgs e)
        {
            HideFlyout();
            ((App)Application.Current).ExitApp();
        }

        const int GWL_EXSTYLE = -20, GWL_STYLE = -16;
        const int WS_SYSMENU = 0x00080000, WS_MINIMIZEBOX = 0x00020000, WS_MAXIMIZEBOX = 0x00010000;
        const int WS_EX_TOOLWINDOW = 0x00000080;
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    }
}
