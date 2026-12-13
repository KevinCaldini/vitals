using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace Vitals
{
    public interface ISpeedOverlay
    {
        void Start();
        void Stop();
        void ApplyTheme();
        void BringToFront();
        /// <summary>Clique no contador (abre a página da internet).</summary>
        Action Clicked { get; set; }
    }

    /// <summary>
    /// Contador de internet colocado DENTRO da barra de tarefas (janela filha dela), como o
    /// TrafficMonitor faz. Assim ele nunca fica escondido atrás da barra quando um painel do
    /// Windows abre, e some sozinho junto com a barra em jogos de tela cheia.
    /// Roda numa linha própria, para não depender da interface do Vitals.
    /// </summary>
    public sealed class TaskbarSpeedChild : ISpeedOverlay
    {
        readonly NetSpeed _net = new NetSpeed();
        Thread _thread;
        volatile IntPtr _hwnd;
        volatile bool _running;
        WndProc _proc;
        string _cls;
        int _trayLeft;
        volatile bool _reading;
        DateTime _trayReadAt = DateTime.MinValue;
        RECT _lastBar;
        bool _hover, _tracking;
        public Action Clicked { get; set; }

        /// <summary>Tenta criar o contador dentro da barra. Falso se o Windows não deixar.</summary>
        public bool TryStart()
        {
            var ok = new ManualResetEventSlim();
            bool created = false;
            _running = true;
            _thread = new Thread(() =>
            {
                bool first = true;
                while (_running)
                {
                    bool made = Create();
                    if (first) { created = made; first = false; ok.Set(); if (!made) return; }
                    if (made) Loop();
                    // a barra sumiu (Explorer reiniciou): espera e cria de novo
                    for (int i = 0; i < 20 && _running; i++) Thread.Sleep(100);
                }
            }) { IsBackground = true, Name = "Vitals.TaskbarSpeed" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            ok.Wait(3000);
            if (!created) _running = false;
            return created;
        }

        public void Start()
        {
            if (_running && _thread != null && _thread.IsAlive) return;
            _thread?.Join(3000);
            TryStart();
        }

        public void Stop()
        {
            _running = false;
            var h = _hwnd;
            if (h != IntPtr.Zero) PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }

        public void ApplyTheme() { var h = _hwnd; if (h != IntPtr.Zero) PostMessage(h, WM_REFRESH, IntPtr.Zero, IntPtr.Zero); }
        public void BringToFront() => ApplyTheme();

        bool Create()
        {
            try
            {
                var bar = FindWindow("Shell_TrayWnd", null);
                if (bar == IntPtr.Zero) return false;
                if (_proc == null)
                {
                    _proc = Proc;
                    _cls = "Vitals.TaskbarSpeed." + Environment.ProcessId;
                    var wc = new WNDCLASSEX
                    {
                        cbSize = Marshal.SizeOf<WNDCLASSEX>(),
                        lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                        hInstance = GetModuleHandle(null),
                        lpszClassName = _cls,
                    };
                    if (RegisterClassEx(ref wc) == 0) return false;
                }
                var h = CreateWindowEx(WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, _cls, "", WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS,
                    0, 0, 1, 1, bar, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
                if (h == IntPtr.Zero) { Log.Write("contador: CreateWindowEx falhou " + Marshal.GetLastWin32Error()); return false; }
                _hwnd = h;
                _net.Sample();
                SetTimer(h, (IntPtr)1, 1000, IntPtr.Zero);
                Tick(h, false);
                return true;
            }
            catch (Exception ex) { Log.Write("contador: " + ex.Message); return false; }
        }

        void Loop()
        {
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
            _hwnd = IntPtr.Zero;
        }

        IntPtr Proc(IntPtr h, uint msg, IntPtr w, IntPtr l)
        {
            switch (msg)
            {
                case WM_TIMER:
                    if (w == (IntPtr)1) { try { Tick(h, true); } catch (Exception ex) { Log.Write("contador: " + ex.Message); } }
                    return IntPtr.Zero;
                case WM_REFRESH:
                    try { Tick(h, false); } catch { }
                    return IntPtr.Zero;
                case WM_NCHITTEST:
                    return (IntPtr)1; // HTCLIENT: o contador é clicável (abre a página da internet)
                case WM_MOUSEACTIVATE:
                    return (IntPtr)3; // MA_NOACTIVATE
                case WM_MOUSEMOVE:
                    if (!_tracking)
                    {
                        var tme = new TRACKMOUSEEVENT { cbSize = Marshal.SizeOf<TRACKMOUSEEVENT>(), dwFlags = TME_LEAVE, hwndTrack = h };
                        _tracking = TrackMouseEvent(ref tme);
                    }
                    if (!_hover) { _hover = true; try { Tick(h, false); } catch { } }
                    return IntPtr.Zero;
                case WM_MOUSELEAVE:
                    _tracking = false;
                    if (_hover) { _hover = false; try { Tick(h, false); } catch { } }
                    return IntPtr.Zero;
                case WM_LBUTTONUP:
                    try { Clicked?.Invoke(); } catch { }
                    return IntPtr.Zero;
                case WM_LBUTTONDOWN:
                    return IntPtr.Zero;
                case WM_CLOSE:
                    DestroyWindow(h);
                    return IntPtr.Zero;
                case WM_DESTROY:
                    KillTimer(h, (IntPtr)1);
                    PostQuitMessage(0);
                    return IntPtr.Zero;
            }
            return DefWindowProc(h, msg, w, l);
        }

        void Tick(IntPtr h, bool sample)
        {
            if (sample) _net.Sample();
            var bar = GetParent(h);
            if (bar == IntPtr.Zero || !GetWindowRect(bar, out var br)) return;
            bool horizontal = br.Right - br.Left > br.Bottom - br.Top;
            if (!horizontal) { ShowWindow(h, SW_HIDE); return; }

            var center = new Native.POINT { X = (br.Left + br.Right) / 2, Y = (br.Top + br.Bottom) / 2 };
            double scale = Native.GetMonitorScale(center);
            int w = (int)Math.Round(96 * scale), hh = (int)Math.Round(34 * scale);

            bool barMoved = br.Left != _lastBar.Left || br.Right != _lastBar.Right || br.Top != _lastBar.Top || br.Bottom != _lastBar.Bottom;
            _lastBar = br;
            double every = _trayLeft == 0 ? 5 : 30;
            if ((barMoved || (DateTime.Now - _trayReadAt).TotalSeconds > every) && !_reading)
            {
                _reading = true;
                _trayReadAt = DateTime.Now;
                var b2 = br;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { _trayLeft = TaskbarSpeedWindow.FindTrayLeftPublic(bar, b2.Left, b2.Top, b2.Right, b2.Bottom); } catch { } finally { _reading = false; }
                });
            }
            int right = br.Right - (int)(240 * scale);
            if (_trayLeft > br.Left + (br.Right - br.Left) / 2) right = _trayLeft - (int)(2 * scale);
            else
            {
                var tray = FindWindowEx(bar, IntPtr.Zero, "TrayNotifyWnd", null);
                if (tray != IntPtr.Zero && GetWindowRect(tray, out var tr) && tr.Left > br.Left) right = tr.Left - (int)(4 * scale);
            }
            // coordenadas relativas à barra
            var pt = new Native.POINT { X = right - w, Y = br.Top + (br.Bottom - br.Top - hh) / 2 };
            ScreenToClient(bar, ref pt);
            SetWindowPos(h, HWND_TOP, pt.X, pt.Y, w, hh, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            Render(h, w, hh, scale);
        }

        // Desenha com o mesmo motor de texto do Windows/WPF (suavização em tons de cinza,
        // como o relógio da barra), e não com o GDI+, que deixava a letra fina e apagada.
        void Render(IntPtr h, int w, int hh, double scale)
        {
            bool light = false;
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                light = Convert.ToInt32(k?.GetValue("SystemUsesLightTheme") ?? 0) == 1;
            }
            catch { }
            var brush = new System.Windows.Media.SolidColorBrush(light ? System.Windows.Media.Color.FromRgb(0x1A, 0x1A, 0x1A) : System.Windows.Media.Colors.White);
            brush.Freeze();
            string up = "↑ " + NetSpeed.Format(_net.UpBps), down = "↓ " + NetSpeed.Format(_net.DownBps);

            _typeface ??= new System.Windows.Media.Typeface(new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
                System.Windows.FontStyles.Normal, System.Windows.FontWeights.Normal, System.Windows.FontStretches.Normal);
            var culture = System.Globalization.CultureInfo.CurrentUICulture;
            var fu = new System.Windows.Media.FormattedText(up, culture, System.Windows.FlowDirection.LeftToRight, _typeface, 12, brush, scale);
            var fd = new System.Windows.Media.FormattedText(down, culture, System.Windows.FlowDirection.LeftToRight, _typeface, 12, brush, scale);

            double wDip = w / scale, hDip = hh / scale;
            double lineH = 16;
            double x = Math.Floor(wDip - Math.Max(fu.WidthIncludingTrailingWhitespace, fd.WidthIncludingTrailingWhitespace) - 1);
            double top = Math.Round((hDip - 2 * lineH) / 2);

            var dv = new System.Windows.Media.DrawingVisual();
            System.Windows.Media.TextOptions.SetTextRenderingMode(dv, System.Windows.Media.TextRenderingMode.Grayscale);
            System.Windows.Media.TextOptions.SetTextFormattingMode(dv, System.Windows.Media.TextFormattingMode.Display);
            System.Windows.Media.TextOptions.SetTextHintingMode(dv, System.Windows.Media.TextHintingMode.Fixed);
            using (var dc = dv.RenderOpen())
            {
                // fundo quase invisível: sem ele, o clique entre as letras passaria para a barra
                var bg = new System.Windows.Media.SolidColorBrush(_hover
                    ? (light ? System.Windows.Media.Color.FromArgb(0x14, 0, 0, 0) : System.Windows.Media.Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF))
                    : System.Windows.Media.Color.FromArgb(1, 0, 0, 0));
                double left = NetMonitor.Offline ? x - 22 : x - 6;
                dc.DrawRoundedRectangle(bg, null, new System.Windows.Rect(Math.Max(0, left), 1, wDip - Math.Max(0, left), hDip - 2), 4, 4);
                if (NetMonitor.Offline) DrawAlert(dc, x - 18, Math.Round(hDip / 2 - 6.5), light);
                dc.DrawText(fu, new System.Windows.Point(x, top));
                dc.DrawText(fd, new System.Windows.Point(x, top + lineH));
            }
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, hh, 96 * scale, 96 * scale, System.Windows.Media.PixelFormats.Pbgra32);
            rtb.Render(dv);
            int stride = w * 4;
            var px = new byte[stride * hh];
            rtb.CopyPixels(px, stride, 0);

            IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen);
            var bi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -hh, biPlanes = 1, biBitCount = 32 };
            IntPtr hbmp = CreateDIBSection(mem, ref bi, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (hbmp == IntPtr.Zero) { DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen); return; }
            Marshal.Copy(px, 0, bits, px.Length);
            IntPtr old = SelectObject(mem, hbmp);
            try
            {
                var size = new SIZE { cx = w, cy = hh };
                var src = new Native.POINT();
                var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
                UpdateLayeredWindow(h, screen, IntPtr.Zero, ref size, mem, ref src, 0, ref blend, ULW_ALPHA);
            }
            finally
            {
                SelectObject(mem, old);
                DeleteObject(hbmp);
                DeleteDC(mem);
                ReleaseDC(IntPtr.Zero, screen);
            }
        }
        System.Windows.Media.Typeface _typeface;

        // triângulo amarelo mostarda com "!" (internet caiu)
        static void DrawAlert(System.Windows.Media.DrawingContext dc, double x, double y, bool light)
        {
            var fill = new System.Windows.Media.SolidColorBrush(light ? System.Windows.Media.Color.FromRgb(0xB8, 0x86, 0x14) : System.Windows.Media.Color.FromRgb(0xD9, 0xAE, 0x4F));
            var tri = System.Windows.Media.Geometry.Parse("M7,0.8 L13.4,12.2 L0.6,12.2 Z");
            var pen = new System.Windows.Media.Pen(fill, 1.2) { LineJoin = System.Windows.Media.PenLineJoin.Round };
            dc.PushTransform(new System.Windows.Media.TranslateTransform(x, y));
            dc.DrawGeometry(fill, pen, tri);
            var mark = new System.Windows.Media.SolidColorBrush(light ? System.Windows.Media.Colors.White : System.Windows.Media.Color.FromRgb(0x2C, 0x2C, 0x2C));
            var mpen = new System.Windows.Media.Pen(mark, 1.5) { StartLineCap = System.Windows.Media.PenLineCap.Round, EndLineCap = System.Windows.Media.PenLineCap.Round };
            dc.DrawLine(mpen, new System.Windows.Point(7, 4.6), new System.Windows.Point(7, 8.2));
            dc.DrawEllipse(mark, null, new System.Windows.Point(7, 10.4), 0.85, 0.85);
            dc.Pop();
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight; public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }
        [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bi, uint usage, out IntPtr bits, IntPtr section, uint offset);

        // ---------------- Win32 ----------------
        delegate IntPtr WndProc(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WNDCLASSEX
        {
            public int cbSize; public uint style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
            public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string lpszMenuName, lpszClassName; public IntPtr hIconSm;
        }
        [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public Native.POINT pt; }
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        const uint WM_REFRESH = 0x8001, WM_DESTROY = 0x0002, WM_CLOSE = 0x0010, WM_TIMER = 0x0113, WM_NCHITTEST = 0x0084;
        const uint WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202, WM_MOUSELEAVE = 0x02A3, WM_MOUSEACTIVATE = 0x0021, TME_LEAVE = 2;
        [StructLayout(LayoutKind.Sequential)] struct TRACKMOUSEEVENT { public int cbSize; public uint dwFlags; public IntPtr hwndTrack; public uint dwHoverTime; }
        [DllImport("user32.dll")] static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT t);
        const int WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80;
        const int WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPSIBLINGS = 0x04000000;
        const uint SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
        const int SW_HIDE = 0, ULW_ALPHA = 2;
        static readonly IntPtr HWND_TOP = IntPtr.Zero;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateWindowEx(int exStyle, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll")] static extern IntPtr DefWindowProc(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
        [DllImport("user32.dll")] static extern void PostQuitMessage(int code);
        [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr h, uint min, uint max);
        [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG msg);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr SetTimer(IntPtr h, IntPtr id, uint ms, IntPtr proc);
        [DllImport("user32.dll")] static extern bool KillTimer(IntPtr h, IntPtr id);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr h, ref Native.POINT p);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, IntPtr pptDst, ref SIZE size, IntPtr src, ref Native.POINT pptSrc, int key, ref BLENDFUNCTION blend, int flags);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
    }
}
