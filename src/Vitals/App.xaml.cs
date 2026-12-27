using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Vitals
{
    public partial class App : Application
    {
        const string MsgWindowTitle = "Vitals.MessageWindow.7F3A";
        const string TaskName = "Vitals";
        static readonly uint WM_VITALS_SHOW = Native.RegisterWindowMessage("Vitals.ShowFlyout");

        Forms.NotifyIcon _tray;
        Icon _trayIcon;
        HwndSource _msgWindow;
        HardwareService _hw;
        FlyoutWindow _flyout;
        FlyoutVM _vm;
        bool _exiting;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            var args = e.Args.Select(a => a.ToLowerInvariant()).ToArray();
            bool fromStartup = args.Contains("--startup");
            bool show = !fromStartup;

            // Já tem um Vitals rodando? Só pede para ele abrir o painel.
            var existing = Native.FindWindow(null, MsgWindowTitle);
            if (existing != IntPtr.Zero)
            {
                if (show) Native.PostMessage(existing, WM_VITALS_SHOW, IntPtr.Zero, IntPtr.Zero);
                Shutdown();
                return;
            }

            bool elevated = IsElevated();
            IsElevatedProcess = elevated;
            if (!elevated && !args.Contains("--no-admin"))
            {
                // 1) tarefa agendada criada pelo instalador: abre como administrador sem perguntar
                if (RunScheduledTask())
                {
                    if (show) SignalWhenReady();
                    Shutdown();
                    return;
                }
                // 2) sem a tarefa: pede permissão ao Windows
                try
                {
                    Process.Start(new ProcessStartInfo(Environment.ProcessPath, show ? "--show" : "--startup") { UseShellExecute = true, Verb = "runas" });
                    Shutdown();
                    return;
                }
                catch { /* o usuário recusou: segue sem administrador */ }
            }

            CreateMessageWindow();
            SessionEnding += (s, ev) => { try { EnergyMeter.Instance.Save(); } catch { } TempHistory.SaveAll(); };
            System.Threading.Tasks.Task.Run(TempHistory.EnsureLoaded); // o gráfico de temperatura volta de onde parou

            _vm = new FlyoutVM();
            Theme.Apply();
            _flyout = new FlyoutWindow(_vm);
            _flyout.RefreshPeripherals(true);
            Theme.Changed += () => { _flyout.ApplyWindowTheme(); _vm.RefreshTheme(); };
            _flyout.VisibilityToggled += () => { _speed?.BringToFront(); if (_hw != null) { _hw.Fast = _flyout.IsVisible || _overlayFast; if (_flyout.IsVisible) _hw.Poke(); } };

            CreateTray();

            _hw = new HardwareService(elevated);
            _hw.Updated += snap => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_exiting) return;
                LastSnapshot = snap;
                CheckTemperatures(snap);
                CheckEnergy();
                if (_flyout.IsVisible && (DateTime.Now - _flyout.LastWheel).TotalSeconds > 0.8) { _vm.Apply(snap); _flyout.RefreshDetail(); } // painel fechado: não redesenha nada à toa
                try
                {
                    var tip = snap.Tooltip ?? "Vitals";
                    _tray.Text = tip.Length > 127 ? tip.Substring(0, 127) : tip;
                }
                catch { }
            }));
            _hw.Start();
            Overlay.Apply();   // overlay ligado da última vez: volta sozinho

            SystemEvents.UserPreferenceChanged += (s, ev) => Dispatcher.BeginInvoke(new Action(() => { RefreshTrayIcon(); _speed?.ApplyTheme(); Theme.Apply(); }));
            SystemEvents.DisplaySettingsChanged += (s, ev) => Dispatcher.BeginInvoke(new Action(RefreshTrayIcon));

            // No Windows 11 ícones novos ficam escondidos no "^". Na primeira vez, mostra direto na barra.
            var promoteTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            int tries = 0;
            promoteTimer.Tick += (s, ev) => { tries++; if (TrayPromoter.TryPromoteOnce() || tries >= 5) promoteTimer.Stop(); };
            promoteTimer.Start();

            SetupUpdates();
            SetupStartupWatch();
            ApplyNetSpeed();

            // internet: quedas e oscilações
            NetMonitor.StateChanged += () => Dispatcher.BeginInvoke(new Action(() =>
            {
                _vm.NetOffline = NetMonitor.Offline;
                RefreshTrayIcon();
                _speed?.ApplyTheme();
            }));
            NetMonitor.Start();

            if (show) Dispatcher.BeginInvoke(new Action(() => _flyout.ShowFlyout()), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        // ---------------- atualizações ----------------

        public static bool IsElevatedProcess { get; private set; }

        bool _overlayFast;
        /// <summary>Overlay na tela: sensores a cada 1 s (como com o painel aberto).</summary>
        public void SetOverlayFast(bool on)
        {
            _overlayFast = on;
            if (_hw != null) { _hw.Fast = on || (_flyout?.IsVisible ?? false); if (on) _hw.Poke(); }
        }
        public static Snapshot LastSnapshot { get; private set; }
        bool _updateBalloon;
        System.Windows.Threading.DispatcherTimer _updateTimer;

        void SetupUpdates()
        {
            var cur = Updater.CurrentText;
            var st = Settings.Current;
            if (st.LastRunVersion != cur)
            {
                // quem já usava uma versão anterior (tem configurações salvas) recebe o aviso
                if (st.LastRunVersion != null || Settings.Existed)
                    ShowBalloon($"Vitals atualizado para a versão {cur}", "Veja o que mudou na engrenagem > Notas de atualização.", false);
                st.LastRunVersion = cur;
                st.Save();
            }
            Updater.UpdateReady += info => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_flyout.IsOpen && _flyout.SettingsOpen) _flyout.ShowReady(info);
                ShowBalloon($"Vitals {info.Version} está pronto", "Clique aqui para atualizar. Leva poucos segundos e o Vitals abre de novo sozinho.", true);
            }));
            _tray.BalloonTipClicked += (s, e) =>
            {
                if (_updateBalloon) InstallUpdate();
                else if (_startupBalloon) { _flyout.OpenStartupPage(PendingStartup); }
                else if (_tempBalloon && !_flyout.IsOpen) { _flyout.ShowFlyout(); }
                else if (_diskBalloon != null) { var d = _diskBalloon; _diskBalloon = null; _flyout.OpenDiskPage(d); }
            };
            _tray.BalloonTipClosed += (s, e) => { _updateBalloon = false; _startupBalloon = false; _tempBalloon = false; _diskBalloon = null; };
            // saúde dos discos: confere 3 minutos depois de abrir e depois a cada 6 horas; avisa só quando piora
            _diskTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(3) };
            _diskTimer.Tick += async (s, e) =>
            {
                _diskTimer.Interval = TimeSpan.FromHours(6);
                var disks = LastSnapshot?.Disks?.ToList();
                if (disks == null || disks.Count == 0) return;
                System.Collections.Generic.List<DiskHealthInfo> worse = null;
                try { worse = await System.Threading.Tasks.Task.Run(() => DiskHealth.CheckForAlerts(disks)); } catch (Exception ex) { Log.Write("saúde do disco: " + ex.Message); }
                var h = worse?.OrderByDescending(x => x.Level).FirstOrDefault();
                if (h == null) return;
                var disk = disks.FirstOrDefault(x => x.Number == h.Number);
                string name = disk?.Letters.Count > 0 ? "O disco " + string.Join(" ", disk.Letters.Select(c => c + ":")) : "Um dos discos";
                if (h.Level == HealthLevel.Risk)
                    ShowBalloon($"{name} pode falhar em breve", "Faça backup dos seus arquivos importantes agora. Clique aqui para ver o que o disco informou.", false);
                else
                    ShowBalloon($"{name} mostrou sinais de desgaste", "Ainda funciona, mas vale manter uma cópia dos arquivos importantes. Clique aqui para ver os detalhes.", false);
                _diskBalloon = disk;
            };
            _diskTimer.Start();
            // primeira verificação alguns segundos depois de abrir, depois a cada 6 horas
            _updateTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            _updateTimer.Tick += async (s, e) =>
            {
                _updateTimer.Interval = TimeSpan.FromHours(6);
                if (Settings.Current.AutoUpdate && Updater.Ready == null) await Updater.BackgroundCheckAsync();
            };
            _updateTimer.Start();
        }

        // ---------------- velocidade da internet na barra de tarefas ----------------

        ISpeedOverlay _speed;

        public void ApplyNetSpeed()
        {
            if (Settings.Current.ShowNetSpeed)
            {
                if (_speed == null)
                {
                    // Primeiro tenta colocar o contador dentro da própria barra de tarefas.
                    // Se o Windows não deixar, usa a janelinha por cima da barra.
                    var child = new TaskbarSpeedChild();
                    if (child.TryStart()) _speed = child;
                    else { _speed = new TaskbarSpeedWindow(); _speed.Start(); }
                    // clique no contador: abre direto a página da internet (ou fecha, se já estava nela)
                    _speed.Clicked = () => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        bool justClosedOnNet = (DateTime.Now - _flyout.LastHidden).TotalMilliseconds < 400 && _vm.Page == "detail" && _flyout.DetailKey == "net";
                        if (_flyout.IsOpen && _vm.Page == "detail" && _flyout.DetailKey == "net") _flyout.HideFlyout();
                        else if (!justClosedOnNet) _flyout.OpenNetPage();
                    }));
                }
                else _speed.Start();
            }
            else _speed?.Stop();
            RefreshTrayIcon();
        }

        // ---------------- alerta de temperatura ----------------

        bool _tempBalloon;
        DiskMetric _diskBalloon;
        System.Windows.Threading.DispatcherTimer _diskTimer;
        int _cpuHot, _gpuHot;
        DateTime _cpuAlertAt = DateTime.MinValue, _gpuAlertAt = DateTime.MinValue;

        void CheckTemperatures(Snapshot s)
        {
            var st = Settings.Current;
            double cpuLimit = st.CpuTempLimit ?? s.CpuLimitAuto;
            double gpuLimit = st.GpuTempLimit ?? s.GpuLimitAuto;
            // precisa ficar acima do limite em 2 leituras seguidas (evita alarme por um pico de 1 segundo)
            _cpuHot = st.CpuAlertsOn && s.CpuTemp >= cpuLimit ? _cpuHot + 1 : 0;
            _gpuHot = st.GpuAlertsOn && s.GpuTemp >= gpuLimit ? _gpuHot + 1 : 0;
            if (_cpuHot >= 2 && (DateTime.Now - _cpuAlertAt).TotalMinutes >= 10)
            {
                _cpuAlertAt = DateTime.Now;
                ShowBalloon($"Processador muito quente: {s.CpuTemp:0} °C",
                    $"O limite é {cpuLimit:0} °C. Feche programas pesados e veja se os fans estão girando. Se passar muito disso, o PC pode travar ou desligar sozinho.", false);
                _tempBalloon = true;
            }
            else if (_gpuHot >= 2 && (DateTime.Now - _gpuAlertAt).TotalMinutes >= 10)
            {
                _gpuAlertAt = DateTime.Now;
                ShowBalloon($"Placa de vídeo muito quente: {s.GpuTemp:0} °C",
                    $"O limite é {gpuLimit:0} °C. Feche o jogo ou programa pesado por um tempo e veja se os fans da placa estão girando.", false);
                _tempBalloon = true;
            }
        }

        // ---------------- conta de luz: aviso de valor ----------------

        DateTime _energyCheckAt = DateTime.MinValue;

        void CheckEnergy()
        {
            var st = Settings.Current;
            if (!st.EnergyAlert.HasValue || (DateTime.Now - _energyCheckAt).TotalMinutes < 5) return;
            _energyCheckAt = DateTime.Now;
            var today = DateTime.Today;
            string month = today.ToString("yyyy-MM");
            if (st.EnergyAlertedMonth == month) return;
            var m = EnergyMeter.Instance;
            double cost = m.SumWh(new DateTime(today.Year, today.Month, 1), today) / 1000 * m.Price;
            if (cost < st.EnergyAlert.Value) return;
            st.EnergyAlertedMonth = month;
            st.Save();
            ShowBalloon("Conta de luz do PC passou de " + EnergyMeter.Money(st.EnergyAlert.Value),
                "Neste mês o PC já gastou " + EnergyMeter.Money(cost) + ". Clique no Vitals e na setinha da Conta de luz para ver o que mais pesa.", false);
        }

        // ---------------- vigia da inicialização ----------------

        bool _startupBalloon;
        public static List<StartupEntry> PendingStartup { get; } = new List<StartupEntry>();
        System.Windows.Threading.DispatcherTimer _startupTimer;

        void SetupStartupWatch()
        {
            _startupTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            _startupTimer.Tick += async (s, e) =>
            {
                _startupTimer.Interval = TimeSpan.FromSeconds(15);
                if (!Settings.Current.WatchStartup) { if (Settings.Current.KnownStartup != null) { Settings.Current.KnownStartup = null; Settings.Current.Save(); } return; }
                List<StartupEntry> fresh;
                try { fresh = await System.Threading.Tasks.Task.Run(StartupWatcher.CheckForNew); } catch { return; }
                if (fresh.Count == 0) return;
                foreach (var f in fresh) if (!PendingStartup.Any(p => p.Id == f.Id)) PendingStartup.Add(f);
                string names = fresh.Count == 1 ? fresh[0].Friendly : $"{fresh[0].Friendly} e mais {fresh.Count - 1}";
                ShowBalloon("Programa novo abrindo com o Windows",
                    $"{names} se colocou para abrir junto com o Windows. Clique aqui para bloquear ou deixar.", false);
                _startupBalloon = true;
                if (_flyout.IsOpen && _flyout.StartupOpen) _flyout.OpenStartupPage(PendingStartup);
            };
            _startupTimer.Start();
        }

        void ShowBalloon(string title, string text, bool update)
        {
            _updateBalloon = update;
            _startupBalloon = false;
            _tempBalloon = false;
            _diskBalloon = null;
            try { _tray.ShowBalloonTip(8000, title, text, Forms.ToolTipIcon.None); } catch { }
        }

        /// <summary>Roda o instalador baixado e fecha o Vitals; o instalador abre ele de novo no fim.</summary>
        public bool InstallUpdate()
        {
            if (!Updater.Install()) return false;
            ExitApp();
            return true;
        }

        // ---------------- bandeja ----------------

        void CreateTray()
        {
            _tray = new Forms.NotifyIcon { Text = "Vitals", Visible = false };
            RefreshTrayIcon();
            _tray.MouseClick += (s, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left) ToggleFlyout();
                else if (e.Button == Forms.MouseButtons.Right) ShowTrayMenu();
            };
            _tray.Visible = true;
        }

        // Menu do botão direito: mesmo padrão dos outros apps (estilo Windows 11, com ícones,
        // claro ou escuro junto com o tema).
        Window _menuHost;
        void ShowTrayMenu()
        {
            if (_flyout.IsOpen) _flyout.HideFlyout();
            var cm = new System.Windows.Controls.ContextMenu
            {
                Style = (Style)FindResource("TrayMenu"),
                Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint,
            };
            System.Windows.Controls.MenuItem Mi(string text, string glyph, Action a)
            {
                var mi = new System.Windows.Controls.MenuItem { Header = text, Tag = glyph, Style = (Style)FindResource("TrayMenuItem") };
                mi.Click += (o, e) => Dispatcher.BeginInvoke(a);
                return mi;
            }
            cm.Items.Add(Mi("Abrir o Vitals", "\uEC4A", () => _flyout.ShowFlyout()));
            cm.Items.Add(Mi("Por que o PC está lento?", "\uE897", () => { _flyout.ShowFlyout(); _flyout.OpenDiagnose(); }));
            cm.Items.Add(Mi("Configurações", "\uE713", () => { _flyout.ShowFlyout(); _flyout.OpenSettings(); }));
            cm.Items.Add(new System.Windows.Controls.Separator { Style = (Style)FindResource("TrayMenuSeparator") });
            cm.Items.Add(Mi("Sair do Vitals", "\uE711", ExitApp));

            // Uma janelinha invisível recebe o foco, para o menu fechar ao clicar fora dele.
            if (_menuHost == null)
            {
                _menuHost = new Window
                {
                    WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = System.Windows.Media.Brushes.Transparent,
                    ShowInTaskbar = false, Topmost = true, Width = 1, Height = 1, Left = -32000, Top = -32000, ResizeMode = ResizeMode.NoResize,
                };
            }
            _menuHost.Show();
            _menuHost.Activate();
            try { Native.SetForegroundWindow(new System.Windows.Interop.WindowInteropHelper(_menuHost).Handle); } catch { }
            cm.Closed += (o, e) => _menuHost?.Hide();
            cm.PlacementTarget = _menuHost;
            cm.IsOpen = true;
        }

        void ToggleFlyout()
        {
            if (_flyout.IsOpen) { _flyout.HideFlyout(); return; }
            // o clique no ícone tira o foco do painel e ele fecha sozinho; não reabre logo em seguida
            if ((DateTime.Now - _flyout.LastHidden).TotalMilliseconds < 400) return;
            _flyout.ShowFlyout();
        }

        /// <summary>Triângulo de alerta (amarelo mostarda com "!") para quando a internet cai.</summary>
        public static void DrawAlert(Graphics g, float x, float y, float w)
        {
            float h = w * 0.9f;
            var mustard = Color.FromArgb(0xD9, 0xAE, 0x4F);
            using (var path = new GraphicsPath())
            {
                path.AddPolygon(new[] { new PointF(x + w / 2, y), new PointF(x + w, y + h), new PointF(x, y + h) });
                using var outline = new Pen(Color.FromArgb(160, 0, 0, 0), Math.Max(1f, w * 0.08f)) { LineJoin = LineJoin.Round };
                g.DrawPath(outline, path);
                using var fill = new SolidBrush(mustard);
                g.FillPath(fill, path);
            }
            using var mark = new Pen(Color.FromArgb(0x2C, 0x2C, 0x2C), Math.Max(1.2f, w * 0.12f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(mark, x + w / 2, y + h * 0.36f, x + w / 2, y + h * 0.62f);
            float d = Math.Max(1.2f, w * 0.12f);
            using var dot = new SolidBrush(Color.FromArgb(0x2C, 0x2C, 0x2C));
            g.FillEllipse(dot, x + w / 2 - d / 2, y + h * 0.74f, d, d);
        }

        void RefreshTrayIcon()
        {
            if (_tray == null) return;
            bool lightTaskbar = false;
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                lightTaskbar = Convert.ToInt32(k?.GetValue("SystemUsesLightTheme") ?? 0) == 1;
            }
            catch { }
            var old = _trayIcon;
            bool badge = NetMonitor.Offline && !(Settings.Current.ShowNetSpeed && _speed != null);
            _trayIcon = DrawGauge(Forms.SystemInformation.SmallIconSize.Width, lightTaskbar ? Color.FromArgb(28, 28, 28) : Color.White, badge);
            _tray.Icon = _trayIcon;
            if (old != null) { Native.DestroyIcon(old.Handle); old.Dispose(); }
        }

        static Icon DrawGauge(int size, Color color, bool alert = false)
        {
            if (size < 16) size = 16;
            using var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                float s = size;
                float pen = Math.Max(1.4f, s * 0.105f);
                float m = s * 0.07f + pen / 2;
                var rect = new RectangleF(m, m, s - 2 * m, s - 2 * m);
                using (var p = new Pen(color, pen) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(p, rect, 135, 270);
                float cx = s / 2, cy = s / 2;
                double ang = -50 * Math.PI / 180;
                float len = (s / 2 - m) * 0.72f;
                using (var p = new Pen(color, pen * 0.95f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawLine(p, cx, cy, cx + (float)(len * Math.Cos(ang)), cy + (float)(len * Math.Sin(ang)));
                float r = pen * 0.95f;
                using (var br = new SolidBrush(color))
                    g.FillEllipse(br, cx - r, cy - r, 2 * r, 2 * r);
                if (alert) DrawAlert(g, s * 0.40f, s * 0.42f, s * 0.60f);
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        // ---------------- instância única / mensagens ----------------

        void CreateMessageWindow()
        {
            var p = new HwndSourceParameters(MsgWindowTitle) { Width = 0, Height = 0, WindowStyle = 0 };
            _msgWindow = new HwndSource(p);
            _msgWindow.AddHook(WndProc);
            // deixa o Vitals "normal" (sem administrador) avisar o Vitals administrador
            Native.ChangeWindowMessageFilterEx(_msgWindow.Handle, WM_VITALS_SHOW, Native.MSGFLT_ALLOW, IntPtr.Zero);
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if ((uint)msg == WM_VITALS_SHOW)
            {
                handled = true;
                if (!_flyout.IsOpen) _flyout.ShowFlyout();
                else _flyout.Activate();
            }
            return IntPtr.Zero;
        }

        static void SignalWhenReady()
        {
            for (int i = 0; i < 60; i++)
            {
                var h = Native.FindWindow(null, MsgWindowTitle);
                if (h != IntPtr.Zero)
                {
                    Thread.Sleep(300);
                    Native.PostMessage(h, WM_VITALS_SHOW, IntPtr.Zero, IntPtr.Zero);
                    return;
                }
                Thread.Sleep(250);
            }
        }

        static bool RunScheduledTask()
        {
            try
            {
                var psi = new ProcessStartInfo("schtasks.exe", "/run /tn \"" + TaskName + "\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using var p = Process.Start(psi);
                if (!p.WaitForExit(8000)) return false;
                return p.ExitCode == 0;
            }
            catch { return false; }
        }

        static bool IsElevated()
        {
            try
            {
                using var id = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        public void ExitApp()
        {
            try { EnergyMeter.Instance.Save(); } catch { }
            TempHistory.SaveAll();
            try { NetAppMonitor.Stop(); } catch { }
            Overlay.Shutdown();
            _exiting = true;
            try { _tray.Visible = false; _tray.Dispose(); } catch { }
            try { _hw?.Dispose(); } catch { }
            try { _msgWindow?.Dispose(); } catch { }
            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { EnergyMeter.Instance.Save(); } catch { }
            TempHistory.SaveAll();
            try { NetAppMonitor.Stop(); } catch { }
            Overlay.Shutdown();
            try { if (_tray != null) { _tray.Visible = false; _tray.Dispose(); } } catch { }
            base.OnExit(e);
        }
    }

    // Marca o ícone do Vitals como "sempre visível" na barra do Windows 11 (só na primeira vez).
    internal static class TrayPromoter
    {
        public static bool TryPromoteOnce()
        {
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Vitals");
                var flag = Path.Combine(dir, "tray-promoted");
                if (File.Exists(flag)) return true;
                var exe = Environment.ProcessPath ?? "";
                using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
                if (root == null) return false;
                foreach (var name in root.GetSubKeyNames())
                {
                    using var k = root.OpenSubKey(name, true);
                    var path = k?.GetValue("ExecutablePath") as string;
                    if (path == null) continue;
                    if (!string.Equals(ExpandKnownFolder(path), exe, StringComparison.OrdinalIgnoreCase)) continue;
                    k.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(flag, DateTime.Now.ToString("o"));
                    return true;
                }
            }
            catch { }
            return false;
        }

        // O Windows guarda o caminho como "{6D809377-6AF0-444B-8957-A3773F02200E}\Vitals\Vitals.exe"
        static string ExpandKnownFolder(string p)
        {
            var map = new (string guid, Environment.SpecialFolder folder)[]
            {
                ("{6D809377-6AF0-444B-8957-A3773F02200E}", Environment.SpecialFolder.ProgramFiles),
                ("{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", Environment.SpecialFolder.ProgramFilesX86),
                ("{F38BF404-1D43-42F2-9305-67DE0B28FC23}", Environment.SpecialFolder.Windows),
            };
            foreach (var (guid, folder) in map)
                if (p.StartsWith(guid, StringComparison.OrdinalIgnoreCase))
                    return Environment.GetFolderPath(folder) + p.Substring(guid.Length);
            return p;
        }
    }
}
