using System;
using System.Runtime.InteropServices;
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
    public sealed class TaskbarSpeedWindow : Window
    {
        readonly NetSpeed _net = new NetSpeed();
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
            Width = 78;
            Height = 34;
            Left = -32000; Top = -32000;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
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

        public void Start()
        {
            _net.Sample();
            ApplyTheme();
            Show();
            Tick();
            _timer.Start();
        }

        public void Stop()
        {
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
            int right = br.Right - (int)(240 * scale);
            var tray = FindWindowEx(bar, IntPtr.Zero, "TrayNotifyWnd", null);
            if (tray != IntPtr.Zero && GetWindowRect(tray, out var tr) && tr.Left > br.Left) right = tr.Left - (int)(6 * scale);
            int x = right - w;
            int y = br.Top + (br.Bottom - br.Top - h) / 2;
            SetWindowPos(me, HWND_TOPMOST, x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }

        static void HideNow(IntPtr me) => SetWindowPos(me, IntPtr.Zero, 0, 0, 0, 0, SWP_NOACTIVATE | SWP_HIDEWINDOW | SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER);

        static bool FullscreenAppOn(System.Drawing.Rectangle screen)
        {
            var fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            var cls = new StringBuilder(64);
            GetClassName(fg, cls, cls.Capacity);
            var c = cls.ToString();
            if (c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd") return false;
            if (!GetWindowRect(fg, out var r)) return false;
            return r.Left <= screen.Left && r.Top <= screen.Top && r.Right >= screen.Right && r.Bottom >= screen.Bottom;
        }

        // ---------------- Win32 ----------------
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
