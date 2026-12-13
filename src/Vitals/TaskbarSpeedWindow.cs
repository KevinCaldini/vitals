using System;
using System.Runtime.InteropServices;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Vitals
{
    /// <summary>
    /// Contador de download/upload desenhado em cima da barra de tarefas, logo à esquerda dos ícones perto do relógio.
    /// Os cliques passam direto para a barra (a janela é "transparente" para o mouse).
    /// </summary>
    public sealed class TaskbarSpeedWindow : Window, ISpeedOverlay
    {
        readonly NetSpeed _net = new NetSpeed();
        public Action Clicked { get; set; } // esta versão (reserva) deixa o clique passar para a barra
        readonly TextBlock _down = new TextBlock(), _up = new TextBlock();
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };

        public TaskbarSpeedWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            Width = 96;
            Height = 34;
            Left = -32000; Top = -32000;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            // colado à direita: o texto termina logo antes da setinha dos ícones ocultos
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            foreach (var t in new[] { _up, _down })
            {
                t.FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
                t.FontSize = 11.5;
                t.LineHeight = 15;
                sp.Children.Add(t);
            }
            Content = sp;
            _up.Text = "↑ 0 KB/s";
            _down.Text = "↓ 0 KB/s";
            SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                int ex = GetWindowLong(h, GWL_EXSTYLE);
                SetWindowLong(h, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_LAYERED);
            };
            _timer.Tick += (s, e) => Tick();
        }

        // Quando a barra de tarefas é clicada (ou o painel do Vitals abre/fecha), o Windows
        // traz a barra para frente e cobre o contador. Fica de olho nisso e volta para
        // frente na hora, em vez de esperar o próximo segundo.
        WinEventDelegate _hookProc;
        IntPtr _hook;

        public void BringToFront()
        {
            if (!_timer.IsEnabled) return;
            Place();
            foreach (var ms in new[] { 60, 200, 500 })
            {
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
                t.Tick += (s, e) => { t.Stop(); if (_timer.IsEnabled) Place(); };
                t.Start();
            }
        }

        public void Start()
        {
            if (_hook == IntPtr.Zero)
            {
                _hookProc = (hk, ev, hwnd, idObj, idChild, thread, time) => BringToFront();
                _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _hookProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            }
            _net.Sample();
            ApplyTheme();
            Show();
            Tick();
            _timer.Start();
        }

        public void Stop()
        {
            if (_hook != IntPtr.Zero) { UnhookWinEvent(_hook); _hook = IntPtr.Zero; }
            _timer.Stop();
            Hide();
        }

        public void ApplyTheme()
        {
            bool light = false;
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                light = Convert.ToInt32(k?.GetValue("SystemUsesLightTheme") ?? 0) == 1;
            }
            catch { }
            var b = new SolidColorBrush(light ? Color.FromRgb(0x1A, 0x1A, 0x1A) : Color.FromRgb(0xF2, 0xF2, 0xF2));
            _up.Foreground = b;
            _down.Foreground = b;
        }

        void Tick()
        {
            _net.Sample();
            _up.Text = "↑ " + NetSpeed.Format(_net.UpBps);
            _down.Text = "↓ " + NetSpeed.Format(_net.DownBps);
            Place();
        }

        void Place()
        {
            var me = new WindowInteropHelper(this).Handle;
            if (me == IntPtr.Zero) return;
            var bar = FindWindow("Shell_TrayWnd", null);
            if (bar == IntPtr.Zero || !GetWindowRect(bar, out var br) || !IsWindowVisible(bar)) { HideNow(me); return; }

            var center = new Native.POINT { X = (br.Left + br.Right) / 2, Y = (br.Top + br.Bottom) / 2 };
            var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(center.X, center.Y)).Bounds;
            bool horizontal = br.Right - br.Left > br.Bottom - br.Top;
            // barra escondida automaticamente (quase toda fora da tela) ou programa em tela cheia: some
            int visibleH = Math.Min(br.Bottom, screen.Bottom) - Math.Max(br.Top, screen.Top);
            if (!horizontal || visibleH < 10 || FullscreenAppOn(screen)) { HideNow(me); return; }

            double scale = Native.GetMonitorScale(center);
            int w = (int)Math.Round(Width * scale), h = (int)Math.Round(Height * scale);
            // Ler os ícones da barra é caro para o Explorer: só relê quando a barra muda
            // de tamanho/lugar, quando ainda não achou, ou a cada 30 s (ícones novos na bandeja).
            bool barMoved = br.Left != _lastBar.Left || br.Right != _lastBar.Right || br.Top != _lastBar.Top || br.Bottom != _lastBar.Bottom;
            _lastBar = br;
            double every = _trayLeft == 0 ? 5 : 30;
            if ((barMoved || (DateTime.Now - _trayReadAt).TotalSeconds > every) && !_reading)
            {
                _reading = true;
                _trayReadAt = DateTime.Now;
                System.Threading.Tasks.Task.Run(() => { try { _trayLeft = FindTrayLeft(bar, br); } catch { } finally { _reading = false; } });
            }
            int right = br.Right - (int)(240 * scale);
            if (_trayLeft > br.Left + (br.Right - br.Left) / 2) right = _trayLeft - (int)(2 * scale);
            else
            {
                var tray = FindWindowEx(bar, IntPtr.Zero, "TrayNotifyWnd", null);
                if (tray != IntPtr.Zero && GetWindowRect(tray, out var tr) && tr.Left > br.Left) right = tr.Left - (int)(4 * scale);
            }
            int x = right - w;
            int y = br.Top + (br.Bottom - br.Top - h) / 2;
            SetWindowPos(me, HWND_TOPMOST, x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }

        DateTime _trayReadAt = DateTime.MinValue;
        RECT _lastBar;
        volatile bool _reading;
        volatile int _trayLeft;

        /// <summary>
        /// Acha onde começam os ícones perto do relógio (a setinha "Mostrar ícones ocultos").
        /// Pega os botões da barra de tarefas no lado direito e anda da direita para a esquerda
        /// enquanto estiverem colados uns nos outros; o último desse grupo é a setinha.
        /// </summary>
        public static int FindTrayLeftPublic(IntPtr bar, int l, int t, int r, int b) => FindTrayLeft(bar, new RECT { Left = l, Top = t, Right = r, Bottom = b });

        static int FindTrayLeft(IntPtr bar, RECT br)
        {
            var root = System.Windows.Automation.AutomationElement.FromHandle(bar);
            var cond = new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ControlTypeProperty, System.Windows.Automation.ControlType.Button);
            var rects = new System.Collections.Generic.List<System.Windows.Rect>();
            foreach (System.Windows.Automation.AutomationElement el in root.FindAll(System.Windows.Automation.TreeScope.Descendants, cond))
            {
                try
                {
                    var r = el.Current.BoundingRectangle;
                    if (r.IsEmpty || r.Width <= 0 || r.Width > (br.Right - br.Left) / 3.0) continue;
                    if (r.Left < br.Left + (br.Right - br.Left) / 2) continue; // só a metade direita
                    rects.Add(r);
                }
                catch { }
            }
            if (rects.Count == 0) return 0;
            rects.Sort((a, b) => b.Left.CompareTo(a.Left));
            double left = rects[0].Left;
            double gap = (br.Bottom - br.Top) * 0.9; // um "buraco" maior que isso separa o grupo do relógio dos apps
            foreach (var r in rects.Skip(1))
            {
                if (left - r.Right > gap) break;
                left = Math.Min(left, r.Left);
            }
            return (int)left;
        }

        static void HideNow(IntPtr me) => SetWindowPos(me, IntPtr.Zero, 0, 0, 0, 0, SWP_NOACTIVATE | SWP_HIDEWINDOW | SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER);

        // Programa em tela cheia (jogo, vídeo, apresentação)? Pergunta ao próprio Windows.
        // Os painéis do Windows (volume, internet, Iniciar, pesquisa) também cobrem a tela
        // inteira por baixo dos panos, então janelas do próprio Windows não contam.
        static readonly string[] ShellProcs = { "explorer", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "SearchApp", "TextInputHost", "ShellHost", "LockApp", "Widgets", "WidgetBoard" };

        static bool FullscreenAppOn(System.Drawing.Rectangle screen)
        {
            try
            {
                if (SHQueryUserNotificationState(out int st) == 0 && (st == 3 || st == 4)) return true; // D3D em tela cheia / apresentação
            }
            catch { }
            var fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            var cls = new StringBuilder(64);
            GetClassName(fg, cls, cls.Capacity);
            var c = cls.ToString();
            if (c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd" || c == "Shell_SecondaryTrayWnd"
                || c == "Windows.UI.Core.CoreWindow" || c.StartsWith("ControlCenter") || c.Contains("XamlExplorerHost")) return false;
            if (!GetWindowRect(fg, out var r)) return false;
            if (!(r.Left <= screen.Left && r.Top <= screen.Top && r.Right >= screen.Right && r.Bottom >= screen.Bottom)) return false;
            try
            {
                GetWindowThreadProcessId(fg, out uint pid);
                using var p = System.Diagnostics.Process.GetProcessById((int)pid);
                if (ShellProcs.Any(n => string.Equals(n, p.ProcessName, StringComparison.OrdinalIgnoreCase))) return false;
            }
            catch { }
            return true;
        }

        [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

        // ---------------- Win32 ----------------
        delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hWinEventHook);
        const uint EVENT_SYSTEM_FOREGROUND = 3, WINEVENT_OUTOFCONTEXT = 0, WINEVENT_SKIPOWNPROCESS = 2;
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
        static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40, SWP_HIDEWINDOW = 0x80;
        const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000;
    }
}
