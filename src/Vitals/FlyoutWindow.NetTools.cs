using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;

namespace Vitals
{
    // Internet → aba "Ferramentas": detalhes da rede (com copiar) e troca de DNS com um clique.
    public partial class FlyoutWindow
    {
        int _netTab;   // 0 Visão geral, 1 Ferramentas

        void OnNetTab(object sender, RoutedEventArgs e) => SetNetTab(sender == NetTabTools ? 1 : 0, true);

        void SetNetTab(int tab, bool animate)
        {
            bool changed = tab != _netTab;
            _netTab = tab;
            NetTabOverviewDot.Visibility = tab == 0 ? Visibility.Visible : Visibility.Collapsed;
            NetTabToolsDot.Visibility = tab == 1 ? Visibility.Visible : Visibility.Collapsed;
            if (tab == 0) NetTabOverviewIcon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "C_4CC2FF");
            else NetTabOverviewIcon.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1) });
            if (tab == 1) NetTabToolsIcon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "C_4CC2FF");
            else NetTabToolsIcon.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1) });

            DetailOverview.Visibility = tab == 0 ? Visibility.Visible : Visibility.Collapsed;
            DetailTools.Visibility = tab == 1 ? Visibility.Visible : Visibility.Collapsed;
            if (tab == 1 && (changed || DetailTools.Children.Count == 0)) _ = BuildNetTools();
            if (!changed || !animate) return;
            if (tab == 0) RenderDetailData();
            DetailScroll.ScrollToTop();
            // entra deslizando um pouco do lado da aba, com fade (o mesmo jeito das outras telas)
            var el = tab == 0 ? (FrameworkElement)DetailOverview : DetailTools;
            var tt = new TranslateTransform(tab == 1 ? 18 : -18, 0);
            el.RenderTransform = tt;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
            el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        }

        // ---------------- dados da rede ----------------

        sealed class NetDetails
        {
            public string IfName, IfId, IfDesc, Kind, V4, Mask, V6, Gateway, Class;
            public double? LinkMbps;
            public List<string> Dns = new List<string>();
            public bool StaticDns;
        }

        static NetworkInterface ActiveInterface()
        {
            try
            {
                return NetworkInterface.GetAllNetworkInterfaces()
                    .Where(ni => ni.OperationalStatus == OperationalStatus.Up && ni.NetworkInterfaceType != NetworkInterfaceType.Loopback
                        && ni.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
                    .OrderByDescending(ni => ni.GetIPStatistics().BytesReceived).FirstOrDefault();
            }
            catch { return null; }
        }

        static NetDetails ReadNetDetails()
        {
            var ni = ActiveInterface();
            if (ni == null) return null;
            var d = new NetDetails { IfName = ni.Name, IfId = ni.Id, IfDesc = ni.Description, Kind = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "Cabo" };
            if (ni.Speed > 0) d.LinkMbps = ni.Speed / 1e6;
            var ip = ni.GetIPProperties();
            var v4 = ip.UnicastAddresses.FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork);
            if (v4 != null) { d.V4 = v4.Address.ToString(); d.Mask = v4.IPv4Mask?.ToString(); d.Class = ClassOf(v4.Address); }
            // IPv6: o global (o que sai para a internet); o link-local (fe80::) não serve para nada aqui
            var v6 = ip.UnicastAddresses.Select(u => u.Address).Where(a => a.AddressFamily == AddressFamily.InterNetworkV6 && !a.IsIPv6LinkLocal && !a.IsIPv6SiteLocal)
                       .OrderBy(a => a.IsIPv6Teredo).FirstOrDefault();
            d.V6 = v6?.ToString();
            d.Gateway = ip.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any))?.ToString();
            d.Dns = ip.DnsAddresses.Where(a => !a.IsIPv6SiteLocal || a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).ToList();
            // DNS escolhido à mão fica no registro da placa (NameServer); vazio = vem do roteador (DHCP)
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\" + ni.Id);
                d.StaticDns = !string.IsNullOrWhiteSpace(k?.GetValue("NameServer") as string);
            }
            catch { }
            return d;
        }

        /// <summary>Classe A/B/C/D/E pelo primeiro número do IPv4, e se é da rede de casa (privada) ou da internet (pública).</summary>
        internal static string ClassOf(IPAddress a)
        {
            var b = a.GetAddressBytes();
            string cls = b[0] <= 127 ? "Classe A" : b[0] <= 191 ? "Classe B" : b[0] <= 223 ? "Classe C" : b[0] <= 239 ? "Classe D (multicast)" : "Classe E (reservada)";
            string kind =
                b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) ? "Privada" :
                b[0] == 100 && b[1] >= 64 && b[1] <= 127 ? "Compartilhada (CGNAT)" :
                b[0] == 169 && b[1] == 254 ? "Automática (sem roteador)" :
                b[0] == 127 ? "Local (este PC)" : "Pública";
            return cls + " · " + kind;
        }

        // ---------------- presets de DNS ----------------

        sealed class DnsPreset
        {
            public string Name; public string[] V4, V6;
        }

        static readonly DnsPreset[] DnsPresets =
        {
            new DnsPreset { Name = "Automático (DHCP)" },
            new DnsPreset { Name = "Cloudflare", V4 = new[] { "1.1.1.1", "1.0.0.1" }, V6 = new[] { "2606:4700:4700::1111", "2606:4700:4700::1001" } },
            new DnsPreset { Name = "Google", V4 = new[] { "8.8.8.8", "8.8.4.4" }, V6 = new[] { "2001:4860:4860::8888", "2001:4860:4860::8844" } },
            new DnsPreset { Name = "AdGuard", V4 = new[] { "94.140.14.14", "94.140.15.15" }, V6 = new[] { "2a10:50c0::ad1:ff", "2a10:50c0::ad2:ff" } },
            new DnsPreset { Name = "Personalizado" },
        };

        int _dnsPick = -1;
        NetDetails _netDetails;
        readonly Dictionary<int, TextBlock> _dnsPingText = new Dictionary<int, TextBlock>();
        TextBox _dnsV4a, _dnsV4b, _dnsV6a, _dnsV6b;
        TextBlock _dnsStatus, _currentPing;
        bool _dnsBusy;

        async Task BuildNetTools()
        {
            DetailTools.Children.Clear();
            var loading = new TextBlock { Text = "Lendo a rede...", Foreground = Gray(0xA8), FontSize = 12, Margin = new Thickness(6, 4, 6, 4) };
            DetailTools.Children.Add(loading);
            NetDetails d = null;
            try { d = await Task.Run(ReadNetDetails); } catch (Exception ex) { Log.Write("rede: " + ex.Message); }
            if (NetMonitor.PublicIp == null) { try { await NetMonitor.ProviderAsync(); } catch { } }
            if (_netTab != 1) return;
            _netDetails = d;
            DetailTools.Children.Clear();
            RenderNetInfo(d);
            RenderDnsSwitcher(d);
        }

        void RenderNetInfo(NetDetails d)
        {
            DetailTools.Children.Add(SectionAt("Detalhes da rede", 4));
            if (d == null)
            {
                DetailTools.Children.Add(Card(new TextBlock { Text = "Nenhuma conexão de rede ativa agora.", FontSize = 12, Foreground = Gray(0xA8) }, null));
                return;
            }
            var sp = new StackPanel();
            void Row(string label, string value, bool copy = true)
            {
                var g = new Grid { Margin = new Thickness(0, 0, 0, 4), MinHeight = 24 };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(128) });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
                g.Children.Add(new TextBlock { Text = label, FontSize = 11.5, Foreground = Gray(0x9C), VerticalAlignment = VerticalAlignment.Center });
                var v = new TextBlock { Text = value ?? "Não disponível", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = value,
                                        Foreground = value == null ? Gray(0x8C) : Gray(0xF2) };
                Grid.SetColumn(v, 1);
                g.Children.Add(v);
                if (copy && value != null)
                {
                    var b = CopyButton(value);
                    Grid.SetColumn(b, 2);
                    g.Children.Add(b);
                }
                sp.Children.Add(g);
            }
            Row("IPv4 local", d.V4);
            Row("IPv4 público", NetMonitor.PublicIp);
            Row("IPv6", d.V6);
            Row("Gateway padrão", d.Gateway);
            Row("Máscara de sub-rede", d.Mask);
            Row("Classe da rede", d.Class, false);
            Row("DNS primário", d.Dns.ElementAtOrDefault(0));
            Row("DNS secundário", d.Dns.ElementAtOrDefault(1));
            Row("Interface ativa", d.Kind + " · " + d.IfName + (d.LinkMbps.HasValue ? " · " + Mbps(d.LinkMbps.Value) : ""), false);
            var c = Card(sp, null);
            c.Padding = new Thickness(14, 11, 8, 8);
            DetailTools.Children.Add(c);
        }

        Button CopyButton(string value)
        {
            const string copyIcon = "M6,6 H15 V15 H6 Z M3,12 V3 H12";
            const string okIcon = "M3,9.5 L7,13.5 L15,4.5";
            var path = new System.Windows.Shapes.Path
            {
                Width = 12, Height = 12, Stretch = Stretch.Uniform, StrokeThickness = 1.3, Data = Geometry.Parse(copyIcon),
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            };
            path.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1) });
            var b = new Button { Style = (Style)FindResource("IconButton"), Width = 24, Height = 24, Content = path, ToolTip = "Copiar", VerticalAlignment = VerticalAlignment.Center };
            b.Click += async (s, e) =>
            {
                try { Clipboard.SetText(value); } catch { return; }
                path.Data = Geometry.Parse(okIcon);
                path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "C_4CC2FF");
                b.ToolTip = "Copiado";
                await Task.Delay(1500);
                path.Data = Geometry.Parse(copyIcon);
                path.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1) });
                b.ToolTip = "Copiar";
            };
            return b;
        }

        int CurrentPreset(NetDetails d)
        {
            if (d == null || !d.StaticDns) return 0;
            for (int i = 1; i <= 3; i++)
                if (DnsPresets[i].V4.Contains(d.Dns.FirstOrDefault())) return i;
            return 4;
        }

        void RenderDnsSwitcher(NetDetails d)
        {
            DetailTools.Children.Add(SectionAt("Trocar o DNS", 12));
            if (d == null) return;
            _dnsPick = CurrentPreset(d);
            _dnsPingText.Clear();

            var list = new StackPanel();
            var rows = new List<(Border Row, System.Windows.Shapes.Ellipse Dot)>();
            var custom = new StackPanel { Margin = new Thickness(26, 4, 0, 6) };
            void Paint()
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    rows[i].Dot.Fill = i == _dnsPick ? (Brush)FindResource("C_4CC2FF") : Brushes.Transparent;
                    rows[i].Dot.Stroke = i == _dnsPick ? (Brush)FindResource("C_4CC2FF") : Gray(0x8C);
                }
                custom.Visibility = _dnsPick == 4 ? Visibility.Visible : Visibility.Collapsed;
            }
            for (int i = 0; i < DnsPresets.Length; i++)
            {
                int idx = i;
                var p = DnsPresets[i];
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var dot = new System.Windows.Shapes.Ellipse { Width = 12, Height = 12, StrokeThickness = 1.5, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
                g.Children.Add(dot);
                var txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                txt.Children.Add(new TextBlock { Text = p.Name, FontSize = 12.5, FontWeight = FontWeights.SemiBold });
                string sub = p.V4 != null ? string.Join(" / ", p.V4) : i == 0 ? "O que o roteador ou a operadora mandar" : "Os seus próprios servidores";
                txt.Children.Add(new TextBlock { Text = sub, FontSize = 11, Foreground = Gray(0x9C), Margin = new Thickness(0, 1, 0, 0) });
                Grid.SetColumn(txt, 1);
                g.Children.Add(txt);
                if (p.V4 != null)
                {
                    var ping = new TextBlock { FontSize = 11.5, Foreground = Gray(0xBE), VerticalAlignment = VerticalAlignment.Center };
                    ping.SetValue(System.Windows.Documents.Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
                    Grid.SetColumn(ping, 2);
                    g.Children.Add(ping);
                    _dnsPingText[i] = ping;
                }
                var row = new Border { Child = g, Padding = new Thickness(6, 6, 6, 6), CornerRadius = new CornerRadius(4), Cursor = System.Windows.Input.Cursors.Hand };
                SmoothHover(row, 0x0B);
                row.MouseLeftButtonUp += (s, e) => { if (_dnsBusy) return; _dnsPick = idx; Paint(); };
                rows.Add((row, dot));
                list.Children.Add(row);
                if (i == 4) list.Children.Add(custom);
            }

            // campos do Personalizado (já vêm com o DNS atual, se for um à mão)
            TextBox Field(string value, string tip)
            {
                var tb = new TextBox { Text = value ?? "", Style = (Style)FindResource("Field"), ToolTip = tip, Margin = new Thickness(0, 0, 0, 4) };
                return tb;
            }
            var cur4 = d.Dns.Where(x => IPAddress.TryParse(x, out var a) && a.AddressFamily == AddressFamily.InterNetwork).ToList();
            var cur6 = d.Dns.Where(x => IPAddress.TryParse(x, out var a) && a.AddressFamily == AddressFamily.InterNetworkV6).ToList();
            bool isCustom = _dnsPick == 4;
            _dnsV4a = Field(isCustom ? cur4.ElementAtOrDefault(0) : "", "IPv4 primário, ex.: 9.9.9.9");
            _dnsV4b = Field(isCustom ? cur4.ElementAtOrDefault(1) : "", "IPv4 secundário (opcional)");
            _dnsV6a = Field(isCustom ? cur6.ElementAtOrDefault(0) : "", "IPv6 primário (opcional)");
            _dnsV6b = Field(isCustom ? cur6.ElementAtOrDefault(1) : "", "IPv6 secundário (opcional)");
            void Labeled(string label, TextBox tb)
            {
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.Children.Add(new TextBlock { Text = label, FontSize = 11.5, Foreground = Gray(0x9C), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) });
                Grid.SetColumn(tb, 1);
                g.Children.Add(tb);
                custom.Children.Add(g);
            }
            Labeled("IPv4 primário", _dnsV4a);
            Labeled("IPv4 secundário", _dnsV4b);
            Labeled("IPv6 primário", _dnsV6a);
            Labeled("IPv6 secundário", _dnsV6b);
            Paint();

            var card = new StackPanel();
            card.Children.Add(list);
            _currentPing = new TextBlock { FontSize = 11.5, Foreground = Gray(0x9C), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 6, 6, 0), Visibility = Visibility.Collapsed };
            card.Children.Add(_currentPing);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 10, 0, 2) };
            var apply = new Button { Content = "Aplicar DNS", Style = (Style)FindResource("AccentPill"), Margin = new Thickness(0, 0, 8, 0) };
            var test = new Button { Content = "Testar ping (DNS)", Style = (Style)FindResource("Pill"), ToolTip = "Mede a resposta de cada servidor de DNS, para comparar" };
            apply.Click += async (s, e) => { apply.IsEnabled = test.IsEnabled = false; await ApplyDns(); apply.IsEnabled = test.IsEnabled = true; };
            test.Click += async (s, e) => { test.IsEnabled = false; await TestDnsPing(); test.IsEnabled = true; };
            btns.Children.Add(apply);
            btns.Children.Add(test);
            card.Children.Add(btns);
            _dnsStatus = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 8, 6, 0), Visibility = Visibility.Collapsed };
            card.Children.Add(_dnsStatus);
            var c = Card(card, null);
            c.Padding = new Thickness(8, 8, 8, 10);
            DetailTools.Children.Add(c);
        }

        void DnsStatus(string text, bool error)
        {
            _dnsStatus.Text = text;
            _dnsStatus.Foreground = error ? new SolidColorBrush(Theme.Rgb(0xFF, 0xB0, 0x4C)) : Gray(0xBE);
            _dnsStatus.Visibility = Visibility.Visible;
        }

        static async Task<double?> PingMs(string host)
        {
            var times = new List<long>();
            using var p = new Ping();
            for (int i = 0; i < 3; i++)
            {
                try { var r = await p.SendPingAsync(host, 1500); if (r.Status == IPStatus.Success) times.Add(r.RoundtripTime); } catch { }
            }
            return times.Count > 0 ? times.Average() : (double?)null;
        }

        async Task TestDnsPing()
        {
            foreach (var t in _dnsPingText.Values) t.Text = "...";
            var jobs = _dnsPingText.Keys.ToDictionary(i => i, i => PingMs(DnsPresets[i].V4[0]));
            var curDns = _netDetails?.Dns.FirstOrDefault(x => IPAddress.TryParse(x, out var a) && a.AddressFamily == AddressFamily.InterNetwork);
            var curJob = curDns != null ? PingMs(curDns) : Task.FromResult<double?>(null);
            foreach (var kv in jobs)
            {
                var ms = await kv.Value;
                _dnsPingText[kv.Key].Text = ms.HasValue ? Math.Round(ms.Value) + " ms" : "sem resposta";
            }
            var cur = await curJob;
            if (curDns != null)
            {
                _currentPing.Text = $"DNS atual ({curDns}): " + (cur.HasValue ? Math.Round(cur.Value) + " ms" : "sem resposta ao ping");
                _currentPing.Visibility = Visibility.Visible;
            }
        }

        async Task ApplyDns()
        {
            var d = _netDetails;
            if (d == null || _dnsBusy) return;
            if (d.IfName.Contains('"')) { DnsStatus("O nome desta placa de rede tem um caractere que o Windows não aceita aqui.", true); return; }
            string[] v4, v6;
            var p = DnsPresets[_dnsPick];
            if (_dnsPick == 4)
            {
                bool Ok(string s, AddressFamily f) => string.IsNullOrWhiteSpace(s) || (IPAddress.TryParse(s.Trim(), out var a) && a.AddressFamily == f);
                if (string.IsNullOrWhiteSpace(_dnsV4a.Text) || !Ok(_dnsV4a.Text, AddressFamily.InterNetwork) || !Ok(_dnsV4b.Text, AddressFamily.InterNetwork))
                { DnsStatus("Confira o IPv4: escreva no formato 1.2.3.4 (o primário é obrigatório).", true); return; }
                if (!Ok(_dnsV6a.Text, AddressFamily.InterNetworkV6) || !Ok(_dnsV6b.Text, AddressFamily.InterNetworkV6))
                { DnsStatus("Confira o IPv6: escreva no formato 2001:db8::1, ou deixe em branco.", true); return; }
                v4 = new[] { _dnsV4a.Text, _dnsV4b.Text }.Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
                v6 = new[] { _dnsV6a.Text, _dnsV6b.Text }.Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
            }
            else { v4 = p.V4; v6 = p.V6; }

            // comandos do próprio Windows (netsh); os endereços já foram validados acima
            string n = d.IfName;
            var cmds = new List<string>();
            if (v4 == null)
            {
                cmds.Add($"interface ipv4 set dnsservers name=\"{n}\" source=dhcp");
                cmds.Add($"interface ipv6 set dnsservers name=\"{n}\" source=dhcp");
            }
            else
            {
                cmds.Add($"interface ipv4 set dnsservers name=\"{n}\" source=static address={v4[0]} register=primary validate=no");
                for (int i = 1; i < v4.Length; i++) cmds.Add($"interface ipv4 add dnsservers name=\"{n}\" address={v4[i]} index={i + 1} validate=no");
                if (v6 != null && v6.Length > 0)
                {
                    cmds.Add($"interface ipv6 set dnsservers name=\"{n}\" source=static address={v6[0]} register=primary validate=no");
                    for (int i = 1; i < v6.Length; i++) cmds.Add($"interface ipv6 add dnsservers name=\"{n}\" address={v6[i]} index={i + 1} validate=no");
                }
                else cmds.Add($"interface ipv6 set dnsservers name=\"{n}\" source=dhcp");
            }

            _dnsBusy = true;
            DnsStatus("Aplicando...", false);
            string err = await Task.Run(() => RunNetsh(cmds));
            _dnsBusy = false;
            if (err != null) { DnsStatus(err, true); return; }
            Log.Write($"rede: DNS trocado para {p.Name}");
            await Task.Delay(800);   // o Windows leva um instante para mostrar o DNS novo
            await BuildNetTools();
            if (_netTab == 1 && _dnsStatus != null) DnsStatus($"DNS aplicado: {p.Name}.", false);
        }

        /// <summary>
        /// Roda os comandos do netsh. O Vitals normalmente já está como administrador; se não estiver,
        /// o Windows pede a permissão só agora (ao clicar em "Aplicar DNS"), nunca ao abrir o app.
        /// </summary>
        static string RunNetsh(List<string> cmds)
        {
            string netsh = System.IO.Path.Combine(Environment.SystemDirectory, "netsh.exe");
            try
            {
                if (App.IsElevatedProcess)
                {
                    foreach (var c in cmds)
                    {
                        var psi = new ProcessStartInfo(netsh, c) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                        using var pr = Process.Start(psi);
                        string outp = pr.StandardOutput.ReadToEnd() + pr.StandardError.ReadToEnd();
                        pr.WaitForExit(15000);
                        if (pr.ExitCode != 0) { Log.Write("netsh dns: " + outp.Trim()); return "O Windows não aceitou a troca de DNS. " + FirstLine(outp); }
                    }
                }
                else
                {
                    // um pedido de permissão só, para todos os comandos
                    string cmd = string.Join(" && ", cmds.Select(c => "\"" + netsh + "\" " + c));
                    var psi = new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c " + cmd + " && ipconfig /flushdns")
                    { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
                    using var pr = Process.Start(psi);
                    pr.WaitForExit(30000);
                    if (pr.ExitCode != 0) return "O Windows não aceitou a troca de DNS.";
                    return null;
                }
                var flush = new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "ipconfig.exe"), "/flushdns") { UseShellExecute = false, CreateNoWindow = true };
                using (var f = Process.Start(flush)) f.WaitForExit(10000);
                return null;
            }
            catch (System.ComponentModel.Win32Exception) { return "Para trocar o DNS é preciso permitir no aviso do Windows."; }
            catch (Exception ex) { Log.Write("netsh dns: " + ex.Message); return "Não consegui trocar o DNS."; }
        }

        static string FirstLine(string s) => (s ?? "").Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.Length > 0) ?? "";
    }
}
