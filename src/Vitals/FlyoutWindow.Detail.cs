using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Vitals
{
    // Tela da setinha dos cards: mais dados em cima e os ajustes daquele card embaixo.
    public partial class FlyoutWindow
    {
        static readonly CultureInfo Br = new CultureInfo("pt-BR");
        string _detailKey;
        public string DetailKey => _detailKey;
        DateTime _detailAt;
        int _energyTab = 2;              // 0 hoje, 1 7 dias, 2 mês
        bool _distOpen;
        int? _sleepAcMin;                // tempo para o PC dormir na tomada (minutos, 0 = nunca)
        bool _sleepJustSet;

        public void OpenDetail(string key, string title)
        {
            if (VM.EditMode) EndEdit();
            _detailKey = key;
            _distOpen = false;
            _sleepJustSet = false;
            VM.DetailTitle = title;
            VM.DetailKind = key;
            SetNetTab(0, false);   // a tela Internet sempre abre na Visão geral
            VM.Page = "detail";
            DetailMid.Children.Clear();
            if (key == "net") DetailMid.Children.Add(NetAppsSection());   // "Consumo por aplicativo": a mesma seção de antes, já com os dados
            RenderDetailData();
            RenderDetailAdjust();
            DetailScroll.ScrollToTop();
            if (key == "energy") ReadSleepTimeout();
            if (key == "ram") StartRamSample();
        }

        /// <summary>Chamado a cada leitura do hardware com o painel aberto.</summary>
        public void RefreshDetail()
        {
            if (VM.Page != "detail" || _detailKey == null) return;
            // RAM: lê a lista de programas fora da linha da tela; quando chega, a tela é redesenhada
            if (_detailKey == "ram") { if ((DateTime.Now - _ramAt).TotalSeconds >= 1.8) StartRamSample(); return; }
            if (_detailKey == "net" && _netTab == 1) return;   // aba Ferramentas: nada para redesenhar a cada leitura
            double every = _detailKey == "energy" ? 5 : _detailKey == "net" ? 3 : 2;
            if ((DateTime.Now - _detailAt).TotalSeconds < every) return;
            if ((DateTime.Now - LastWheel).TotalSeconds < 1.5) return;   // não redesenha no meio da rolagem
            if (_chartHover) return;                                      // nem com a dica do gráfico aberta
            RenderDetailData();
        }

        void RenderDetailData()
        {
            _detailAt = DateTime.Now;
            _chartHover = false;
            HideChartTip(true);
            DetailData.Children.Clear();
            DetailData2.Children.Clear();
            try
            {
                if (_detailKey == "energy") RenderEnergy();
                else if (_detailKey == "cpu") RenderPart(true);
                else if (_detailKey == "gpu") RenderPart(false);
                else if (_detailKey == "net") RenderNet();
                else if (_detailKey == "ram") RenderRam();
            }
            catch (Exception ex) { Log.Write("detalhe: " + ex.Message); }
        }

        void RenderDetailAdjust()
        {
            DetailAdjust.Children.Clear();
            if (_detailKey == "ram") return; // a RAM não tem ajustes
            DetailAdjust.Children.Add(SectionAt("Ajustes", 12));
            if (_detailKey == "energy") EnergyAdjust();
            else if (_detailKey == "cpu" || _detailKey == "gpu") PartAdjust(_detailKey == "cpu");
            else if (_detailKey == "net") NetAdjust();
        }

        // ================= conta de luz =================

        void RenderEnergy()
        {
            var m = EnergyMeter.Instance;
            double price = m.Price;
            var today = DateTime.Today;
            var monthStart = new DateTime(today.Year, today.Month, 1);

            // abas
            var seg = new UniformGrid { Columns = 3 };
            string[] tabs = { "Hoje", "7 dias", "Mês" };
            for (int i = 0; i < 3; i++)
            {
                int idx = i;
                var rb = new RadioButton { Content = tabs[i], Style = (Style)FindResource("SegItem"), IsChecked = i == _energyTab, GroupName = "energyTab" };
                rb.Checked += (s, e) => { if (_energyTab != idx) { _energyTab = idx; RenderDetailData(); } };
                seg.Children.Add(rb);
            }
            DetailData.Children.Add(new Border { CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Theme.Argb(0x0A, 0xFF, 0xFF, 0xFF)), BorderBrush = new SolidColorBrush(Theme.Argb(0x14, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1), Padding = new Thickness(3), Margin = new Thickness(0, 0, 0, 8), Child = seg });

            DateTime from = _energyTab == 0 ? today : _energyTab == 1 ? today.AddDays(-6) : monthStart;
            double wh = m.SumWh(from, today);
            double cost = wh / 1000 * price;

            string lLabel, rLabel, rValue, rSub = null; Brush rSubBrush = null;
            if (_energyTab == 0)
            {
                lLabel = "Hoje até agora";
                rLabel = "Agora";
                rValue = Math.Round(m.NowW).ToString("0", Br) + " W";
                rSub = EnergyMeter.Money(m.NowW / 1000 * price) + " por hora";
            }
            else if (_energyTab == 1)
            {
                lLabel = "Últimos 7 dias";
                int days = Math.Max(1, m.TrackedDays(from, today));
                rLabel = "Média por dia";
                rValue = EnergyMeter.Money(cost / days);
            }
            else
            {
                lLabel = Cap(Br.DateTimeFormat.GetMonthName(today.Month)) + " até agora";
                int tracked = m.TrackedDays(monthStart, today);
                int dim = DateTime.DaysInMonth(today.Year, today.Month);
                rLabel = "Previsão do mês";
                // previsão: o que gastou desde a primeira medição do mês, esticado até o fim do mês
                var first = m.FirstData(monthStart);
                double elapsedH = first.HasValue ? (DateTime.Now - first.Value).TotalHours : 0;
                if (elapsedH >= 1)
                {
                    var monthEnd = monthStart.AddMonths(1);
                    double fullH = (monthEnd - first.Value).TotalHours;
                    double proj = cost / elapsedH * fullH;
                    rValue = "≈ " + EnergyMeter.Money(Math.Round(proj));
                    var lastStart = monthStart.AddMonths(-1);
                    var lastEnd = monthStart.AddDays(-1);
                    if (tracked >= 3 && m.TrackedDays(lastStart, lastEnd) >= 20)
                    {
                        double last = m.SumWh(lastStart, lastEnd) / 1000 * price;
                        double diff = Math.Round(proj - last);
                        string lastName = Br.DateTimeFormat.GetMonthName(lastStart.Month);
                        if (Math.Abs(diff) >= 1)
                        {
                            rSub = EnergyMeter.Money(Math.Abs(diff)) + (diff < 0 ? " a menos que " : " a mais que ") + lastName;
                            rSubBrush = new SolidColorBrush(diff < 0 ? Theme.Rgb(0x6C, 0xCB, 0x5F) : Theme.Rgb(0xFF, 0xB0, 0x4C));
                        }
                    }
                    else if (tracked < 3) rSub = "Fica mais certa com os dias";
                }
                else
                {
                    rValue = "—";
                    rSub = "Sai depois de 1 hora medindo";
                }
            }

            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel();
            left.Children.Add(Small(lLabel));
            left.Children.Add(new TextBlock { Text = EnergyMeter.Money(cost), FontSize = 28, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 0) });
            int nd = (int)Math.Round((today - from).TotalDays) + 1;
            left.Children.Add(new TextBlock { Text = EnergyMeter.Kwh(wh) + (_energyTab == 2 ? $" em {today.Day} {(today.Day == 1 ? "dia" : "dias")}" : ""), FontSize = 11.5, Foreground = Gray(0xA8), Margin = new Thickness(0, 2, 0, 0) });
            head.Children.Add(left);
            var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
            right.Children.Add(Small(rLabel, HorizontalAlignment.Right));
            right.Children.Add(new TextBlock { Text = rValue, FontSize = 16, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 0) });
            if (rSub != null) right.Children.Add(new TextBlock { Text = rSub, FontSize = 11.5, Foreground = rSubBrush ?? Gray(0xA8), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 0) });
            Grid.SetColumn(right, 1);
            head.Children.Add(right);

            // gráfico
            var bars = new List<(double? V, string Label, string Tip, bool Now, bool Future)>();
            if (_energyTab == 0)
            {
                var d = m.Day(today);
                for (int h = 0; h < 24; h++)
                {
                    double v = d?.Hours?[h] ?? 0;
                    bars.Add((h <= DateTime.Now.Hour ? v : (double?)null, h % 6 == 0 ? h + "h" : "", $"{h}h às {h + 1}h: {EnergyMeter.Money(v / 1000 * price)}", h == DateTime.Now.Hour, h > DateTime.Now.Hour));
                }
            }
            else if (_energyTab == 1)
            {
                for (int i = 6; i >= 0; i--)
                {
                    var day = today.AddDays(-i);
                    double v = m.SumWh(day, day);
                    string wd = Br.DateTimeFormat.GetAbbreviatedDayName(day.DayOfWeek).TrimEnd('.');
                    bars.Add((v, wd, $"{Cap(Br.DateTimeFormat.GetDayName(day.DayOfWeek))}, {day:dd/MM}: {EnergyMeter.Money(v / 1000 * price)}", i == 0, false));
                }
            }
            else
            {
                int dim = DateTime.DaysInMonth(today.Year, today.Month);
                int tracked = m.TrackedDays(monthStart, today);
                double avg = tracked > 0 ? wh / tracked : 0;
                for (int day = 1; day <= dim; day++)
                {
                    var dt = new DateTime(today.Year, today.Month, day);
                    double v = day <= today.Day ? m.SumWh(dt, dt) : avg;
                    string lab = day == 1 || day % 5 == 0 ? day.ToString() : "";
                    bars.Add((tracked >= 2 || day <= today.Day ? v : (double?)null, lab, day <= today.Day ? $"Dia {day}: {EnergyMeter.Money(v / 1000 * price)}" : null, day == today.Day, day > today.Day));
                }
            }
            var card = new StackPanel();
            card.Children.Add(head);
            card.Children.Add(Chart(bars, 64, _energyTab == 0 ? 3 : _energyTab == 1 ? 10 : 4));
            var c = Card(card, null);
            c.Padding = new Thickness(14, 13, 14, 10);
            DetailData.Children.Add(c);

            // o que mais pesa
            var apps = m.Apps(from, today, out int nights);
            double total = apps.Values.Sum(a => a.Wh);
            DetailData.Children.Add(SectionAt("O que mais pesa", 12));
            if (total < 1)
            {
                DetailData.Children.Add(new TextBlock { Text = "Ainda medindo. Em alguns minutos aparece aqui.", Foreground = Gray(0xA8), FontSize = 12, Margin = new Thickness(6, 0, 6, 8) });
                return;
            }
            var list = apps.Where(kv => kv.Key != EnergyMeter.Windows).OrderByDescending(kv => kv.Value.Wh).ToList();
            var top = list.Take(5).ToList();
            double rest = total - top.Sum(kv => kv.Value.Wh);
            var rowsData = top.Select(kv => (Key: kv.Key, App: kv.Value)).ToList();
            if (rest > 0.5) rowsData.Add((EnergyMeter.Windows, new EnergyApp { Name = "Resto do Windows", Kind = "windows", Wh = rest }));
            rowsData = rowsData.OrderByDescending(r => r.App.Wh).ToList();
            double maxWh = rowsData.Max(r => r.App.Wh);
            var rows = new StackPanel();
            foreach (var r in rowsData) rows.Children.Add(AppRow(r.Key, r.App, total, maxWh, price, nights));
            var rc = Card(rows, null);
            rc.Padding = new Thickness(4, 4, 4, 4);
            DetailData.Children.Add(rc);

            // dica: deixar o PC dormir
            double idleWh = apps.Where(kv => kv.Key == EnergyMeter.Night || kv.Key == EnergyMeter.Idle).Sum(kv => kv.Value.Wh);
            if (_sleepJustSet)
                DetailData.Children.Add(TipCard("Pronto, o PC vai dormir sozinho", "Depois de 30 minutos parado, ligado na tomada.", null, null));
            else if (idleWh / total >= 0.08 && (_sleepAcMin == 0 || _sleepAcMin > 60))
            {
                int days = Math.Max(1, m.TrackedDays(from, today));
                double perMonth = idleWh / days * 30 / 1000 * price * 0.85;
                DetailData.Children.Add(TipCard("Dormir quando o PC ficar parado", "Economiza uns " + EnergyMeter.Money(Math.Max(1, Math.Round(perMonth))) + " por mês", "Ativar", () =>
                {
                    try
                    {
                        RunHidden("powercfg", "/change standby-timeout-ac 30");
                        _sleepAcMin = 30;
                        _sleepJustSet = true;
                    }
                    catch (Exception ex) { Log.Write("dormir: " + ex.Message); }
                    RenderDetailData();
                }));
            }
        }

        UIElement AppRow(string key, EnergyApp a, double total, double maxWh, double price, int nights)
        {
            var (icon, color) = AppLook(key, a.Kind);
            var g = new Grid { Margin = new Thickness(0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var box = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Theme.Argb(0x22, color.R, color.G, color.B)), VerticalAlignment = VerticalAlignment.Center };
            box.Child = new Path { Data = Geometry.Parse(icon), Stroke = new SolidColorBrush(color), StrokeThickness = 1.5, Width = 17, Height = 17, Stretch = Stretch.Uniform, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(box);
            var mid = new StackPanel { Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            mid.Children.Add(new TextBlock { Text = a.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
            mid.Children.Add(new TextBlock { Text = AppSub(key, a, nights), FontSize = 11, Foreground = Gray(0xA8), Margin = new Thickness(0, 1, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            var track = new Grid { Height = 3, Margin = new Thickness(0, 6, 0, 0) };
            track.Children.Add(new Border { CornerRadius = new CornerRadius(1.5), Background = new SolidColorBrush(Theme.Argb(0x1A, 0xFF, 0xFF, 0xFF)) });
            var fill = new Border { CornerRadius = new CornerRadius(1.5), Background = new SolidColorBrush(color), HorizontalAlignment = HorizontalAlignment.Left };
            track.SizeChanged += (s, e) => fill.Width = Math.Max(2, track.ActualWidth * a.Wh / maxWh);
            track.Children.Add(fill);
            mid.Children.Add(track);
            Grid.SetColumn(mid, 1);
            g.Children.Add(mid);
            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(new TextBlock { Text = EnergyMeter.Money(a.Wh / 1000 * price), FontSize = 13, HorizontalAlignment = HorizontalAlignment.Right });
            right.Children.Add(new TextBlock { Text = Math.Round(a.Wh / total * 100).ToString("0") + "%", FontSize = 11, Foreground = Gray(0xA8), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 1, 0, 0) });
            Grid.SetColumn(right, 2);
            g.Children.Add(right);
            var row = new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(10, 8, 10, 8), Child = g };
            SmoothHover(row, 0x0F);
            return row;
        }

        static string AppSub(string key, EnergyApp a, int nights)
        {
            if (key == EnergyMeter.Night) return "Sem ninguém usando" + (nights > 0 ? $" · {nights} {(nights == 1 ? "noite" : "noites")}" : "");
            if (key == EnergyMeter.Idle) return "Sem ninguém usando · " + Hours(a.Secs);
            if (key == EnergyMeter.Windows) return "Sistema e programas menores";
            string kind = a.Kind == "jogo" ? "Jogo" : a.Kind == "navegador" ? "Navegador" : null;
            string time = a.Secs >= 60 ? Hours(a.Secs) + " na tela" : "Em segundo plano";
            return kind != null ? kind + " · " + time : time;
        }

        static string Hours(double secs)
        {
            if (secs < 3600) return Math.Max(1, Math.Round(secs / 60)) + " min";
            double h = secs / 3600;
            return (h < 10 ? h.ToString("0.#", Br) : h.ToString("0", Br)) + " h";
        }

        static Color[] Palette => new[]
        {
            Theme.Rgb(0xFF, 0x8F, 0xB1), Theme.Rgb(0x5F, 0xD4, 0xC8), Theme.Rgb(0xFF, 0xB0, 0x4C), Theme.Rgb(0x9F, 0xB8, 0xFF),
        };

        static (string Icon, Color Color) AppLook(string key, string kind)
        {
            const string pad = "M6,6 H14 A4.5,4.5 0 0 1 18.3,11.6 L17.4,14.6 A2,2 0 0 1 14,15.4 L12.4,13.5 H7.6 L6,15.4 A2,2 0 0 1 2.6,14.6 L1.7,11.6 A4.5,4.5 0 0 1 6,6 Z M5.5,8.5 V11.5 M4,10 H7 M13.5,9 L13.5,9.1 M15.5,11 L15.5,11.1";
            const string moon = "M15.5,12.6 A6.8,6.8 0 1 1 8.4,3 A5.4,5.4 0 0 0 15.5,12.6 Z";
            const string globe = "M10,2.5 A7.5,7.5 0 1 0 10,17.5 A7.5,7.5 0 1 0 10,2.5 Z M2.5,10 H17.5 M10,2.5 C7.5,5 7.5,15 10,17.5 M10,2.5 C12.5,5 12.5,15 10,17.5";
            const string dots = "M4.5,10 L4.5,10.1 M10,10 L10,10.1 M15.5,10 L15.5,10.1";
            const string window = "M3,4 H17 A1,1 0 0 1 18,5 V15 A1,1 0 0 1 17,16 H3 A1,1 0 0 1 2,15 V5 A1,1 0 0 1 3,4 Z M2,7.5 H18";
            if (key == EnergyMeter.Night || key == EnergyMeter.Idle) return (moon, Theme.Rgb(0xFF, 0xC8, 0x57));
            if (key == EnergyMeter.Windows) return (dots, Theme.Rgb(0xA8, 0xA8, 0xA8));
            if (kind == "jogo") return (pad, Theme.Rgb(0xC9, 0xA0, 0xFF));
            if (kind == "navegador") return (globe, Theme.Rgb(0x6C, 0xCB, 0x5F));
            int h = 0;
            foreach (var ch in key) h = h * 31 + ch;
            return (window, Palette[Math.Abs(h % Palette.Length)]);
        }

        UIElement TipCard(string title, string text, string button, Action click)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new Path { Data = Geometry.Parse("M4,16 C4,8 9,4 17,3.5 C16.5,11 12,16 5.5,15 M4,16 L10,10"), Stroke = new SolidColorBrush(Theme.Rgb(0x6C, 0xCB, 0x5F)), StrokeThickness = 1.4, Width = 18, Height = 18, Stretch = Stretch.Uniform, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, VerticalAlignment = VerticalAlignment.Center });
            var sp = new StackPanel { Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            sp.Children.Add(new TextBlock { Text = text, FontSize = 11.5, Foreground = Gray(0xA8), Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(sp, 1);
            g.Children.Add(sp);
            if (button != null)
            {
                var b = new Button { Content = button, Style = (Style)FindResource("Pill"), MinWidth = 64 };
                b.Click += (s, e) => click();
                Grid.SetColumn(b, 2);
                g.Children.Add(b);
            }
            var c = Card(g, null);
            c.Margin = new Thickness(0, 8, 0, 6);
            return c;
        }

        void ReadSleepTimeout()
        {
            Task.Run(() =>
            {
                try
                {
                    var psi = new ProcessStartInfo("powercfg", "/q SCHEME_CURRENT SUB_SLEEP STANDBYIDLE") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
                    using var p = Process.Start(psi);
                    string outp = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(3000);
                    // as duas últimas linhas trazem o valor na tomada e na bateria (em segundos, hexadecimal)
                    var hex = System.Text.RegularExpressions.Regex.Matches(outp, @"0x[0-9a-fA-F]{8}").Select(x => x.Value).ToList();
                    if (hex.Count >= 2)
                    {
                        int ac = Convert.ToInt32(hex[hex.Count - 2], 16);
                        return ac / 60;
                    }
                }
                catch (Exception ex) { Log.Write("powercfg: " + ex.Message); }
                return (int?)null;
            }).ContinueWith(t => Dispatcher.BeginInvoke(new Action(() =>
            {
                _sleepAcMin = t.Result;
                if (VM.Page == "detail" && _detailKey == "energy") RenderDetailData();
            })));
        }

        static void RunHidden(string file, string args)
        {
            using var p = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true });
            p?.WaitForExit(5000);
        }

        void EnergyAdjust()
        {
            var st = Settings.Current;
            var dist = EnergyMeter.Distributors.FirstOrDefault(d => d.Id == st.EnergyDistributor);

            // distribuidora: a lista abre dentro do próprio card
            var dsp = new StackPanel();
            var pick = new Button { Style = (Style)FindResource("Pill"), Content = DropContent(dist?.Name ?? "Escolher") };
            dsp.Children.Add(SettingRow("Distribuidora", "Preenche a tarifa da sua região sozinho.", pick));
            var listHost = new StackPanel { Visibility = _distOpen ? Visibility.Visible : Visibility.Collapsed, Margin = new Thickness(-8, 10, -8, -4) };
            var sv = new ScrollViewer { Style = (Style)FindResource("OverlayScroll"), MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
            var items = new StackPanel();
            foreach (var d in EnergyMeter.Distributors.OrderBy(x => x.Uf).ThenBy(x => x.Name))
            {
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.Children.Add(new TextBlock { Text = d.Uf, FontSize = 11, Foreground = Gray(0x9C), VerticalAlignment = VerticalAlignment.Center });
                var n = new TextBlock { Text = d.Name, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(n, 1); g.Children.Add(n);
                var v = new TextBlock { Text = EnergyMeter.Money(d.Final), FontSize = 12, Foreground = Gray(0xA8), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(v, 2); g.Children.Add(v);
                bool sel = d.Id == st.EnergyDistributor;
                var row = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 6, 8, 7), Cursor = Cursors.Hand, Child = g };
                if (sel) { n.FontWeight = FontWeights.SemiBold; row.Background = new SolidColorBrush(Theme.Argb(0x1A, 0xFF, 0xFF, 0xFF)); }
                else SmoothHover(row, 0x0F);
                var id = d.Id;
                row.MouseLeftButtonUp += (s, e) =>
                {
                    st.EnergyDistributor = id;
                    st.EnergyTariff = null;
                    st.Save();
                    _distOpen = false;
                    RenderDetailAdjust();
                    RenderDetailData();
                };
                items.Children.Add(row);
            }
            sv.Content = items;
            listHost.Children.Add(sv);
            dsp.Children.Add(listHost);
            pick.Click += (s, e) =>
            {
                _distOpen = !_distOpen;
                listHost.Visibility = _distOpen ? Visibility.Visible : Visibility.Collapsed;
                if (_distOpen && dist != null)
                {
                    int i = EnergyMeter.Distributors.OrderBy(x => x.Uf).ThenBy(x => x.Name).ToList().FindIndex(x => x.Id == dist.Id);
                    sv.ScrollToVerticalOffset(Math.Max(0, i * 31 - 60));
                }
            };
            DetailAdjust.Children.Add(Card(dsp, null));

            // tarifa
            double tariff = st.EnergyTariff ?? dist?.Final ?? 0.95;
            var tf = Field("R$ " + tariff.ToString("0.00", Br), txt =>
            {
                var v = ParseNumber(txt);
                if (v.HasValue && v > 0.05 && v < 10) st.EnergyTariff = Math.Round(v.Value, 4);
                else if (string.IsNullOrWhiteSpace(txt)) st.EnergyTariff = null;
                st.Save();
                RenderDetailAdjust(); RenderDetailData();
            });
            string tdesc = st.EnergyTariff.HasValue || dist == null
                ? "Valor do kWh com impostos, como vem na sua conta."
                : "Valor aproximado com impostos. Se a sua conta mostrar outro, coloque aqui.";
            DetailAdjust.Children.Add(Card(SettingRow("Tarifa", tdesc, tf), null));

            // bandeira
            var bsp = new StackPanel();
            bsp.Children.Add(new TextBlock { Text = "Bandeira tarifária", FontSize = 13, FontWeight = FontWeights.SemiBold });
            bsp.Children.Add(new TextBlock { Text = "Taxa extra da conta neste mês.", FontSize = 11.5, Foreground = Gray(0xA8), Margin = new Thickness(0, 3, 0, 8), TextWrapping = TextWrapping.Wrap });
            var flags = new UniformGrid { Columns = 2 };
            Color[] dots = { Theme.Rgb(0x6C, 0xCB, 0x5F), Theme.Rgb(0xFF, 0xC8, 0x57), Theme.Rgb(0xFF, 0x8A, 0x65), Theme.Rgb(0xFF, 0x5C, 0x5C) };
            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                content.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = new SolidColorBrush(dots[i]), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 5, 0) });
                content.Children.Add(new TextBlock { Text = EnergyMeter.FlagNames[i], TextTrimming = TextTrimming.CharacterEllipsis });
                var rb = new RadioButton { Content = content, Style = (Style)FindResource("SegItem"), IsChecked = st.EnergyFlag == i, GroupName = "flag" };
                rb.Checked += (s, e) => { st.EnergyFlag = idx; st.Save(); RenderDetailData(); };
                flags.Children.Add(rb);
            }
            bsp.Children.Add(new Border { CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Theme.Argb(0x0A, 0xFF, 0xFF, 0xFF)), BorderBrush = new SolidColorBrush(Theme.Argb(0x14, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1), Padding = new Thickness(3), Child = flags });
            DetailAdjust.Children.Add(Card(bsp, null));

            // monitor e caixas de som
            var mf = Field(st.EnergyExtraW + " W", txt =>
            {
                var v = ParseNumber(txt);
                if (v.HasValue && v >= 0 && v <= 1000) { st.EnergyExtraW = (int)Math.Round(v.Value); st.Save(); }
                RenderDetailAdjust(); RenderDetailData();
            });
            var sens = EnergyMeter.Instance;
            string measured = sens.CpuMeasured && sens.GpuMeasured ? "Os sensores medem o processador e a placa de vídeo."
                : sens.CpuMeasured ? "O sensor mede o processador; a placa de vídeo é estimada pelo uso."
                : "Sem sensor de energia aqui: o consumo é estimado pelo uso.";
            DetailAdjust.Children.Add(Card(SettingRow("Monitor e caixas de som", measured + " Coloque aqui o que fica de fora.", mf), null));

            // alerta
            var af = Field(st.EnergyAlert.HasValue ? EnergyMeter.Money(st.EnergyAlert.Value) : "", txt =>
            {
                var v = ParseNumber(txt);
                st.EnergyAlert = v.HasValue && v > 0 ? Math.Round(v.Value) : null;
                st.EnergyAlertedMonth = null;
                st.Save();
                RenderDetailAdjust();
            });
            DetailAdjust.Children.Add(Card(SettingRow("Avisar quando passar de", st.EnergyAlert.HasValue ? "Avisa no canto da tela quando o mês chegar nesse valor." : "Deixe vazio para não avisar.", af), null));
        }

        static object DropContent(string text)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = text, Foreground = Gray(0xF2) });
            sp.Children.Add(new Path { Data = Geometry.Parse("M3,6 L8,11 L13,6"), Stroke = Gray(0xC8), StrokeThickness = 1.4, Width = 9, Height = 9, Stretch = Stretch.Uniform, Margin = new Thickness(10, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round });
            return sp;
        }

        TextBox Field(string text, Action<string> commit)
        {
            var tb = new TextBox { Text = text, Style = (Style)FindResource("Field") };
            string start = text;
            void Done()
            {
                if (tb.Text == start) return;
                start = tb.Text;
                commit(tb.Text);
            }
            tb.LostKeyboardFocus += (s, e) => Done();
            tb.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { Done(); Keyboard.ClearFocus(); e.Handled = true; }
            };
            tb.GotKeyboardFocus += (s, e) => tb.Dispatcher.BeginInvoke(new Action(tb.SelectAll));
            return tb;
        }

        static double? ParseNumber(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            var clean = new string(s.Where(c => char.IsDigit(c) || c == ',' || c == '.').ToArray());
            if (clean.Contains(',')) clean = clean.Replace(".", "").Replace(',', '.');
            return double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
        }

        static UIElement SettingRow(string title, string desc, UIElement right)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var sp = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            sp.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold });
            sp.Children.Add(new TextBlock { Text = desc, FontSize = 11.5, Foreground = Gray(0xA8), Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap });
            g.Children.Add(sp);
            if (right is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(right, 1);
            g.Children.Add(right);
            return g;
        }

        // ================= internet =================

        static readonly CultureInfo NetBr = new CultureInfo("pt-BR");
        (string Isp, string City)? _isp;
        NetMonitor.LinkInfo _link;
        DateTime _linkAt;
        string _speedStatus;
        bool _ispDone;

        static string Mbps(double v) => v >= 100 ? v.ToString("0", NetBr) + " Mbps" : v.ToString("0.0", NetBr) + " Mbps";

        void RenderNet()
        {
            var snap = App.LastSnapshot;
            bool off = NetMonitor.Offline;

            // provedor e Wi-Fi: lidos fora da tela, uma vez a cada tanto
            if (_isp == null)
            {
                _isp = (null, null);
                System.Threading.Tasks.Task.Run(async () =>
                {
                    var r = await NetMonitor.ProviderAsync();
                    Dispatcher.BeginInvoke(new Action(() => { _isp = r; _ispDone = true; if (_detailKey == "net") RenderDetailData(); }));
                });
            }
            if ((DateTime.Now - _linkAt).TotalSeconds > 10)
            {
                _linkAt = DateTime.Now;
                System.Threading.Tasks.Task.Run(() =>
                {
                    var l = NetMonitor.Link();
                    Dispatcher.BeginInvoke(new Action(() => { _link = l; }));
                });
            }

            // ----- estado -----
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel();
            var stRow = new StackPanel { Orientation = Orientation.Horizontal };
            stRow.Children.Add(off ? AlertTriangle(16) : (UIElement)new Ellipse { Width = 9, Height = 9, Fill = new SolidColorBrush(Theme.Rgb(0x6C, 0xCB, 0x5F)), VerticalAlignment = VerticalAlignment.Center });
            stRow.Children.Add(new TextBlock { Text = off ? "Sem internet" : "Conectada", FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center });
            left.Children.Add(stRow);
            string sub = off ? NetMonitor.CauseText(NetMonitor.Cause)
                : (_isp?.Isp != null ? _isp.Value.Isp + (_isp.Value.City != null ? " · " + _isp.Value.City : "") : _ispDone ? "Provedor não identificado" : "Descobrindo o provedor...");
            left.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = Gray(0xA8), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            head.Children.Add(left);
            if (!off && NetMonitor.LatencyMs.HasValue)
            {
                var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
                right.Children.Add(Small("Resposta (ping)", HorizontalAlignment.Right));
                right.Children.Add(new TextBlock { Text = Math.Round(NetMonitor.LatencyMs.Value) + " ms", FontSize = 16, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 0) });
                Grid.SetColumn(right, 1);
                head.Children.Add(right);
            }
            var sp = new StackPanel();
            sp.Children.Add(head);

            // ----- velocidade agora e conexão -----
            var stats = new UniformGrid { Columns = 3, Margin = new Thickness(0, 12, 0, 0) };
            stats.Children.Add(Stat("Baixando agora", snap != null ? NetSpeed.Format(snap.NetDown) : "—"));
            stats.Children.Add(Stat("Enviando agora", snap != null ? NetSpeed.Format(snap.NetUp) : "—"));
            string conn = _link == null ? "—" : _link.Wifi ? (_link.Signal.HasValue ? $"Wi-Fi · {_link.Signal}%" : "Wi-Fi") : "Cabo";
            stats.Children.Add(Stat("Conexão", conn));
            sp.Children.Add(stats);
            if (_link != null)
            {
                string l = _link.Wifi
                    ? $"Wi-Fi \"{_link.Name ?? "?"}\"" + (_link.Band != null ? " · " + _link.Band : "") + (_link.LinkMbps.HasValue ? $" · ligação com o roteador a {Mbps(_link.LinkMbps.Value)}" : "")
                    : "Cabo de rede" + (_link.LinkMbps.HasValue ? $" a {Mbps(_link.LinkMbps.Value)}" : "");
                sp.Children.Add(new TextBlock { Text = l, FontSize = 11.5, Foreground = Gray(0x9C), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
                if (_link.Wifi && _link.Signal < 50)
                    sp.Children.Add(new TextBlock { Text = "Sinal do Wi-Fi fraco: chegar mais perto do roteador, ou usar cabo, deixa a internet mais rápida e estável.", FontSize = 11.5, Foreground = new SolidColorBrush(Theme.Rgb(0xFF, 0xB0, 0x4C)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            }
            var c = Card(sp, off ? new SolidColorBrush(Theme.Argb(0x70, 0xD9, 0xAE, 0x4F)) : null);
            c.Padding = new Thickness(14, 13, 14, 12);
            DetailData.Children.Add(c);

            // ----- teste de velocidade e plano -----
            DetailData.Children.Add(SectionAt("Velocidade do plano", 12));
            var ts = new StackPanel();
            var plan = Settings.Current.InternetPlanMbps;
            var t = NetMonitor.LastTest;
            if (t != null)
            {
                var g = new UniformGrid { Columns = 3 };
                g.Children.Add(Stat("Download", Mbps(t.DownMbps)));
                g.Children.Add(Stat("Upload", Mbps(t.UpMbps)));
                g.Children.Add(Stat("Medido às", t.At.ToString("HH:mm", NetBr)));
                ts.Children.Add(g);
                if (plan > 0)
                {
                    double pct = t.DownMbps / plan.Value * 100;
                    string verdict = pct >= 80 ? $"Chegou {pct:0}% do seu plano de {plan} Mbps. Está entregando o que você paga."
                        : pct >= 50 ? $"Chegou só {pct:0}% do seu plano de {plan} Mbps."
                        : $"Chegou só {pct:0}% do seu plano de {plan} Mbps. Bem abaixo do contratado.";
                    var tb = new TextBlock { Text = verdict, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0),
                        Foreground = pct >= 80 ? Gray(0xBE) : new SolidColorBrush(Theme.Rgb(0xFF, 0xB0, 0x4C)) };
                    ts.Children.Add(tb);
                    if (pct < 80 && _link != null && _link.Wifi && _link.LinkMbps < plan * 1.2)
                        ts.Children.Add(new TextBlock { Text = $"O Wi-Fi deste PC está ligado ao roteador a {Mbps(_link.LinkMbps.Value)}, então ele mesmo limita a velocidade. Pelo cabo, ou mais perto do roteador, a medição fica mais fiel.", FontSize = 11.5, Foreground = Gray(0x9C), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
                }
                else ts.Children.Add(new TextBlock { Text = "Informe o seu plano em Ajustes, logo abaixo, para comparar.", FontSize = 11.5, Foreground = Gray(0x9C), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
            }
            else ts.Children.Add(new TextBlock { Text = plan > 0 ? $"Seu plano: {plan} Mbps. Meça para ver se a operadora está entregando." : "Meça a velocidade de verdade da sua internet, como nos sites de teste.", FontSize = 12, Foreground = Gray(0xBE), TextWrapping = TextWrapping.Wrap });
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            var btn = new Button { Content = NetMonitor.Testing ? "Medindo..." : t == null ? "Medir velocidade" : "Medir de novo", Style = (Style)FindResource("AccentPill"), IsEnabled = !NetMonitor.Testing && !off };
            btnRow.Children.Add(btn);
            if (NetMonitor.Testing && _speedStatus != null) btnRow.Children.Add(new TextBlock { Text = _speedStatus, FontSize = 12, Foreground = Gray(0xA8), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) });
            ts.Children.Add(btnRow);
            btn.Click += async (s2, e2) =>
            {
                _speedStatus = "Começando...";
                var task = NetMonitor.SpeedTestAsync(msg => Dispatcher.BeginInvoke(new Action(() => { _speedStatus = msg; if (_detailKey == "net") RenderDetailData(); })));
                RenderDetailData();
                await task;
                if (_detailKey == "net") RenderDetailData();
            };
            DetailData.Children.Add(Card(ts, null));

            // ----- estabilidade nas últimas 24 h -----
            DetailData2.Children.Add(SectionAt("Estabilidade nas últimas 24 horas", 12));
            var hours = NetMonitor.Last24h();
            var bars = new List<(double? V, string Label, string Tip, bool Now, bool Future)>();
            for (int i = 0; i < hours.Count; i++)
            {
                var (h, avg, fails, total) = hours[i];
                bool now = i == hours.Count - 1;
                string label = now ? "agora" : i % 4 == 0 ? h.Hour + "h" : "";
                if (total == 0) { bars.Add((null, label, null, now, false)); continue; }
                double lossPct = fails * 100.0 / total;
                string tip = $"{h.Hour}h: " + (avg.HasValue ? $"resposta média de {Math.Round(avg.Value)} ms" : "sem resposta") + (fails > 0 ? $", {lossPct:0}% sem resposta" : "");
                bars.Add((avg.HasValue ? Math.Min(avg.Value, 300) : 300, label, tip, now, false));
            }
            var chartCard = new StackPanel();
            chartCard.Children.Add(new TextBlock { Text = "Tempo de resposta por hora (quanto mais baixo, melhor).", FontSize = 11.5, Foreground = Gray(0x9C), TextWrapping = TextWrapping.Wrap });
            chartCard.Children.Add(Chart(bars, 56, 3));
            var cc = Card(chartCard, null);
            cc.Padding = new Thickness(14, 11, 14, 8);
            DetailData2.Children.Add(cc);

            // ----- histórico de quedas e oscilações -----
            DetailData2.Children.Add(SectionAt("Quedas e oscilações (7 dias)", 12));
            var evs = NetMonitor.Events(7);
            if (evs.Count == 0)
            {
                DetailData2.Children.Add(new TextBlock { Text = "Nenhuma queda nem oscilação. A internet está estável.", Foreground = Gray(0xA8), FontSize = 12, Margin = new Thickness(6, 0, 6, 4) });
                return;
            }
            var list = new StackPanel();
            foreach (var e in evs.Take(12))
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = new SolidColorBrush(e.Drop ? Theme.Rgb(0xFF, 0x6B, 0x6B) : Theme.Rgb(0xFF, 0xB0, 0x4C)), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 5, 0, 0) });
                var mid = new StackPanel();
                string what = e.Drop ? (e.Open ? "Sem internet agora" : "Caiu") : "Oscilou (lenta ou falhando)";
                mid.Children.Add(new TextBlock { Text = what + (e.Drop && e.Cause != NetCause.None ? " · " + NetMonitor.CauseShort(e.Cause) : ""), FontSize = 12.5, FontWeight = FontWeights.SemiBold });
                mid.Children.Add(new TextBlock { Text = WhenText(e.Start), FontSize = 11.5, Foreground = Gray(0x9C), Margin = new Thickness(0, 1, 0, 0) });
                Grid.SetColumn(mid, 1);
                row.Children.Add(mid);
                var dur = new TextBlock { Text = DurText(e.Duration), FontSize = 12, Foreground = Gray(0xBE), VerticalAlignment = VerticalAlignment.Top };
                Grid.SetColumn(dur, 2);
                row.Children.Add(dur);
                list.Children.Add(row);
            }
            var lc = Card(list, null);
            lc.Padding = new Thickness(14, 11, 14, 3);
            DetailData2.Children.Add(lc);
        }

        static string WhenText(DateTime d)
        {
            string day = d.Date == DateTime.Today ? "Hoje" : d.Date == DateTime.Today.AddDays(-1) ? "Ontem" : Cap(d.ToString("dddd, dd/MM", NetBr));
            return $"{day} às {d:HH:mm}";
        }

        static string DurText(TimeSpan t)
        {
            if (t.TotalMinutes < 1) return Math.Max(1, (int)t.TotalSeconds) + " s";
            if (t.TotalHours < 1) return (int)t.TotalMinutes + " min";
            return $"{(int)t.TotalHours} h {t.Minutes:00} min";
        }

        static UIElement AlertTriangle(double size)
        {
            var g = new Grid { Width = size, Height = size * 0.93, VerticalAlignment = VerticalAlignment.Center };
            double s = size / 14.0;
            g.Children.Add(new Path { Data = Geometry.Parse("M7,0.8 L13.4,12.2 L0.6,12.2 Z"), Fill = new SolidColorBrush(Theme.Rgb(0xD9, 0xAE, 0x4F)), Stroke = new SolidColorBrush(Theme.Rgb(0xD9, 0xAE, 0x4F)), StrokeThickness = 1.2, StrokeLineJoin = PenLineJoin.Round, LayoutTransform = new ScaleTransform(s, s) });
            var mark = Theme.Rgb(0x2C, 0x2C, 0x2C);
            g.Children.Add(new Path { Data = Geometry.Parse("M7,4.6 V8.2"), Stroke = new SolidColorBrush(mark), StrokeThickness = 1.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, LayoutTransform = new ScaleTransform(s, s) });
            g.Children.Add(new Ellipse { Width = 1.7 * s, Height = 1.7 * s, Fill = new SolidColorBrush(mark), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6.15 * s, 9.6 * s, 0, 0) });
            return g;
        }

        void NetAdjust()
        {
            var st = Settings.Current;
            var tb = new TextBox { Text = st.InternetPlanMbps?.ToString() ?? "", Style = (Style)FindResource("Field"), Width = 70, TextAlignment = TextAlignment.Right };
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            right.Children.Add(tb);
            right.Children.Add(new TextBlock { Text = "Mbps", FontSize = 12.5, Foreground = Gray(0xA8), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
            void Save()
            {
                var v = new string((tb.Text ?? "").Where(char.IsDigit).ToArray());
                st.InternetPlanMbps = int.TryParse(v, out int n) && n > 0 && n < 100000 ? n : (int?)null;
                st.Save();
                RenderDetailData();
            }
            tb.LostFocus += (s, e) => Save();
            tb.KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) Save(); };
            DetailAdjust.Children.Add(Card(SettingRow("Plano de internet", "A velocidade que você contratou da operadora (está na conta ou no app dela). Serve para comparar com a medição.", right), null));
        }

        // ================= processador e placa de vídeo =================

        void RenderPart(bool cpu)
        {
            var snap = App.LastSnapshot;
            var hist = cpu ? TempHistory.Cpu : TempHistory.Gpu;
            double? temp = cpu ? snap?.CpuTemp : snap?.GpuTemp;

            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel();
            left.Children.Add(Small("Temperatura agora"));
            left.Children.Add(new TextBlock { Text = temp.HasValue ? Math.Round(temp.Value) + " °C" : "—", FontSize = 28, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 0) });
            head.Children.Add(left);
            var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4) };
            right.Children.Add(Small("Mais quente hoje", HorizontalAlignment.Right));
            right.Children.Add(new TextBlock { Text = hist.MaxToday.HasValue ? $"{Math.Round(hist.MaxToday.Value)} °C às {hist.MaxTodayAt.Hour}h{(hist.MaxTodayAt.Minute > 0 ? hist.MaxTodayAt.ToString("mm") : "")}" : "—", FontSize = 16, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 0) });
            Grid.SetColumn(right, 1);
            head.Children.Add(right);

            var bars = new List<(double? V, string Label, string Tip, bool Now, bool Future)>();
            var last = hist.Last12();
            for (int i = 0; i < last.Count; i++)
            {
                var (h, v) = last[i];
                bool now = i == last.Count - 1;
                bars.Add((v.HasValue ? Math.Max(1, v.Value - 25) : (double?)null, now ? "agora" : i % 2 == 0 ? h.Hour + "h" : "", v.HasValue ? $"{h.Hour}h: até {Math.Round(v.Value)} °C" : null, now, false));
            }
            var sp = new StackPanel();
            sp.Children.Add(head);
            sp.Children.Add(Chart(bars, 56, 6, 75));

            // números
            double? load = cpu ? snap?.CpuLoad : snap?.GpuLoad;
            double? power = cpu ? snap?.CpuPowerW : snap?.GpuPowerW;
            var item = snap?.Items.FirstOrDefault(x => x.Key == (cpu ? "cpu" : "gpu"));
            var stats = new UniformGrid { Columns = 3, Margin = new Thickness(0, 12, 0, 0) };
            stats.Children.Add(Stat("Uso", load.HasValue ? Math.Round(load.Value) + "%" : "—"));
            stats.Children.Add(Stat("Energia", power.HasValue ? Math.Round(power.Value) + " W" : "—"));
            var third = item?.Stats.FirstOrDefault(s => s.Label == (cpu ? "Clock" : "Fan"));
            stats.Children.Add(Stat(third?.Label ?? "", third?.Value ?? ""));
            sp.Children.Add(stats);
            var c = Card(sp, null);
            c.Padding = new Thickness(14, 13, 14, 8);
            DetailData.Children.Add(c);

            DetailData.Children.Add(SectionAt("Usando mais agora", 12));
            var top = (cpu ? EnergyMeter.Instance.TopCpu : EnergyMeter.Instance.TopGpu).Where(a => a.Pct >= 0.5).OrderByDescending(a => a.Pct).Take(4).ToList();
            if (top.Count == 0)
            {
                DetailData.Children.Add(new TextBlock { Text = load < 3 ? "Quase nada agora." : "Medindo...", Foreground = Gray(0xA8), FontSize = 12, Margin = new Thickness(6, 0, 6, 4) });
                return;
            }
            double max = top.Max(a => a.Pct);
            var rows = new StackPanel();
            foreach (var a in top)
            {
                var (icon, color) = AppLook(a.Key, a.Kind);
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var box = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Theme.Argb(0x22, color.R, color.G, color.B)) };
                box.Child = new Path { Data = Geometry.Parse(icon), Stroke = new SolidColorBrush(color), StrokeThickness = 1.5, Width = 17, Height = 17, Stretch = Stretch.Uniform, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                g.Children.Add(box);
                var mid = new StackPanel { Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
                mid.Children.Add(new TextBlock { Text = a.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
                string kind = a.Kind == "jogo" ? "Jogo" : a.Kind == "navegador" ? "Navegador" : a.Kind == "windows" ? "Sistema e programas menores" : null;
                if (kind != null) mid.Children.Add(new TextBlock { Text = kind, FontSize = 11, Foreground = Gray(0xA8), Margin = new Thickness(0, 1, 0, 0) });
                var track = new Grid { Height = 3, Margin = new Thickness(0, 6, 0, 0) };
                track.Children.Add(new Border { CornerRadius = new CornerRadius(1.5), Background = new SolidColorBrush(Theme.Argb(0x1A, 0xFF, 0xFF, 0xFF)) });
                var fill = new Border { CornerRadius = new CornerRadius(1.5), Background = new SolidColorBrush(color), HorizontalAlignment = HorizontalAlignment.Left };
                double pct = a.Pct;
                track.SizeChanged += (s, e) => fill.Width = Math.Max(2, track.ActualWidth * pct / max);
                track.Children.Add(fill);
                mid.Children.Add(track);
                Grid.SetColumn(mid, 1);
                g.Children.Add(mid);
                var val = new TextBlock { Text = Math.Round(a.Pct) + "%", FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(val, 2);
                g.Children.Add(val);
                var prow = new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(10, 8, 10, 8), Child = g };
                SmoothHover(prow, 0x0F);
                rows.Children.Add(prow);
            }
            var rc = Card(rows, null);
            rc.Padding = new Thickness(4);
            DetailData.Children.Add(rc);
        }

        void PartAdjust(bool cpu)
        {
            var st = Settings.Current;
            var sw = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = cpu ? st.CpuAlertsOn : st.GpuAlertsOn };
            sw.Click += (s, e) =>
            {
                if (cpu) st.CpuAlerts = sw.IsChecked == true; else st.GpuAlerts = sw.IsChecked == true;
                st.Save();
                RenderDetailAdjust();
            };
            DetailAdjust.Children.Add(Card(SettingRow("Avisar quando esquentar", "Avisa no canto da tela antes do PC travar ou desligar sozinho.", sw), null));
            if (!(cpu ? st.CpuAlertsOn : st.GpuAlertsOn)) return;

            var snap = App.LastSnapshot;
            double auto = cpu ? snap?.CpuLimitAuto ?? 95 : snap?.GpuLimitAuto ?? 88;
            int? custom = cpu ? st.CpuTempLimit : st.GpuTempLimit;
            int cur = custom ?? (int)auto;
            string desc = custom.HasValue
                ? $"Avisa a partir de {cur} °C (você ajustou)."
                : $"Avisa a partir de {cur} °C. Automático: {(cpu ? snap?.CpuLimitSource : snap?.GpuLimitSource) ?? "média segura"}.";
            var ctl = new StackPanel { Orientation = Orientation.Horizontal };
            var minus = new Button { Content = "−", Style = (Style)FindResource("Pill"), MinWidth = 34 };
            var val = new TextBlock { Text = cur + " °C", FontSize = 13, VerticalAlignment = VerticalAlignment.Center, MinWidth = 50, TextAlignment = TextAlignment.Center };
            var plus = new Button { Content = "+", Style = (Style)FindResource("Pill"), MinWidth = 34 };
            void Change(int d)
            {
                int v = Math.Clamp(cur + d, 60, 110);
                if (cpu) st.CpuTempLimit = v; else st.GpuTempLimit = v;
                st.Save();
                RenderDetailAdjust();
            }
            minus.Click += (s, e) => Change(-1);
            plus.Click += (s, e) => Change(1);
            ctl.Children.Add(minus); ctl.Children.Add(val); ctl.Children.Add(plus);
            DetailAdjust.Children.Add(Card(SettingRow("Limite", desc, ctl), null));
            if (custom.HasValue)
            {
                var reset = new Button { Content = "Voltar para o automático", Style = (Style)FindResource("Pill"), HorizontalAlignment = HorizontalAlignment.Left };
                reset.Click += (s, e) =>
                {
                    if (cpu) st.CpuTempLimit = null; else st.GpuTempLimit = null;
                    st.Save();
                    RenderDetailAdjust();
                };
                DetailAdjust.Children.Add(reset);
            }
        }

        // ================= dica do gráfico (a mesma caixinha do Lumo) =================

        System.Windows.Controls.Primitives.Popup _tip;
        TextBlock _tipText;
        Border _tipBox;
        TranslateTransform _tipMove;
        System.Windows.Threading.DispatcherTimer _tipTimer;
        bool _chartHover;
        const double TipGap = 6;

        void EnsureTip()
        {
            if (_tip != null) return;
            _tipText = new TextBlock { FontSize = 12, Foreground = Theme.Text, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), TextWrapping = TextWrapping.Wrap, MaxWidth = 300 };
            _tipMove = new TranslateTransform();
            // igual à dica do Windows 11: grafite, sem borda, cantos levemente arredondados
            _tipBox = new Border
            {
                Background = new SolidColorBrush(Theme.Rgb(0x2B, 0x2B, 0x2B)),
                CornerRadius = new CornerRadius(4), Padding = new Thickness(8), Child = _tipText, Opacity = 0,
                RenderTransform = _tipMove,
            };
            _tip = new System.Windows.Controls.Primitives.Popup
            {
                AllowsTransparency = true, Placement = System.Windows.Controls.Primitives.PlacementMode.Relative,
                PlacementTarget = this, StaysOpen = true, IsHitTestVisible = false, Focusable = false, Child = _tipBox,
            };
            _tipTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(70) };
            _tipTimer.Tick += (s, e) => { _tipTimer.Stop(); FadeTipOut(); };
        }

        static System.Windows.Media.Animation.DoubleAnimation TipEase(double to, double ms) =>
            new System.Windows.Media.Animation.DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } };

        Size TipSize(string text)
        {
            var t = new TextBlock { Text = text, FontSize = _tipText.FontSize, FontFamily = _tipText.FontFamily, TextWrapping = TextWrapping.Wrap, MaxWidth = _tipText.MaxWidth };
            var b = new Border { Padding = _tipBox.Padding, Child = t };
            b.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return b.DesiredSize;
        }

        // canto da caixinha, centralizada em cima da barra (relativo à janela)
        (double x, double y) TipSpot(FrameworkElement bar, string text)
        {
            var sz = TipSize(text);
            var p = bar.TranslatePoint(new Point(bar.ActualWidth / 2, 0), this);
            double x = Math.Max(4, Math.Min(ActualWidth - sz.Width - 4, p.X - sz.Width / 2));
            double y = p.Y - TipGap - sz.Height;
            if (y < 4) y = p.Y + bar.ActualHeight + TipGap; // sem espaço em cima (topo do painel): mostra embaixo
            return (x, y);
        }

        void ShowChartTip(FrameworkElement bar, string text)
        {
            EnsureTip();
            _tipText.Foreground = Theme.Text;
            _tipBox.Background = new SolidColorBrush(Theme.Rgb(0x2B, 0x2B, 0x2B));
            _tipTimer.Stop();
            bool visible = _tip.IsOpen && _tipBox.Opacity > 0.05;
            var (x, y) = TipSpot(bar, text);
            if (!visible)
            {
                // aparece: sobe 4 px e acende
                _tipText.Text = text;
                _tip.BeginAnimation(System.Windows.Controls.Primitives.Popup.HorizontalOffsetProperty, null);
                _tip.BeginAnimation(System.Windows.Controls.Primitives.Popup.VerticalOffsetProperty, null);
                _tip.HorizontalOffset = x; _tip.VerticalOffset = y;
                _tipBox.BeginAnimation(OpacityProperty, null); _tipBox.Opacity = 0;
                _tipMove.Y = 4;
                _tip.IsOpen = true;
                _tipBox.BeginAnimation(OpacityProperty, TipEase(1, 170));
                _tipMove.BeginAnimation(TranslateTransform.YProperty, TipEase(0, 200));
                return;
            }
            // troca de barra: a caixinha desliza até a nova e o texto troca junto
            _tipBox.BeginAnimation(OpacityProperty, TipEase(1, 100));
            _tip.BeginAnimation(System.Windows.Controls.Primitives.Popup.HorizontalOffsetProperty, TipEase(x, 140));
            _tip.BeginAnimation(System.Windows.Controls.Primitives.Popup.VerticalOffsetProperty, TipEase(y, 140));
            _tipText.Text = text;
        }

        void FadeTipOut()
        {
            var a = TipEase(0, 140);
            a.Completed += (s, e) => { if (_tipBox.Opacity < 0.05 && !_tipTimer.IsEnabled) _tip.IsOpen = false; };
            _tipBox.BeginAnimation(OpacityProperty, a);
        }

        void HideChartTip(bool now)
        {
            if (_tip == null) return;
            _tipTimer.Stop();
            if (now)
            {
                _tipBox.BeginAnimation(OpacityProperty, null);
                _tipBox.Opacity = 0;
                _tip.IsOpen = false;
            }
            else _tipTimer.Start();
        }

        // ================= peças comuns =================

        // fundo cinza que aparece e some devagar (como o hover do Windows 11)
        static void SmoothHover(Border b, byte alpha)
        {
            var brush = new SolidColorBrush(Theme.Argb(0, 0xFF, 0xFF, 0xFF));
            b.Background = brush;
            var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
            b.MouseEnter += (s, e) => brush.BeginAnimation(SolidColorBrush.ColorProperty,
                new System.Windows.Media.Animation.ColorAnimation(Theme.Argb(alpha, 0xFF, 0xFF, 0xFF), TimeSpan.FromMilliseconds(120)) { EasingFunction = ease });
            b.MouseLeave += (s, e) => brush.BeginAnimation(SolidColorBrush.ColorProperty,
                new System.Windows.Media.Animation.ColorAnimation(Theme.Argb(0, 0xFF, 0xFF, 0xFF), TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
        }

        static UIElement Stat(string label, string value)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 0, 8, 4) };
            sp.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = Gray(0x9C) });
            sp.Children.Add(new TextBlock { Text = value, FontSize = 13, Margin = new Thickness(0, 2, 0, 0) });
            return sp;
        }

        static TextBlock Small(string text, HorizontalAlignment h = HorizontalAlignment.Left) =>
            new TextBlock { Text = text, FontSize = 11, Foreground = Gray(0x9C), HorizontalAlignment = h };

        static UIElement SectionAt(string text, double top) => new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Gray(0xA8), Margin = new Thickness(6, top, 0, 8) };

        static string Cap(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0]) + s.Substring(1);

        // barras verticais; a atual fica azul, as futuras tracejadas
        UIElement Chart(List<(double? V, string Label, string Tip, bool Now, bool Future)> bars, double height, double gap, double? fixedMax = null)
        {
            double max = fixedMax ?? Math.Max(0.0001, bars.Where(b => b.V.HasValue).Select(b => b.V.Value).DefaultIfEmpty(0).Max());
            var grid = new Grid { Height = height, Margin = new Thickness(0, 14, 0, 0) };
            var barEls = new List<FrameworkElement>();
            // todas as barras com a mesma largura (em pixels inteiros), centralizadas na coluna
            grid.SizeChanged += (s, e) =>
            {
                double w = Math.Max(2, Math.Floor(grid.ActualWidth / bars.Count - gap));
                foreach (var el in barEls) el.Width = w;
            };
            var labels = new Grid { Margin = new Thickness(0, 5, 0, 0) };
            for (int i = 0; i < bars.Count; i++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                labels.ColumnDefinitions.Add(new ColumnDefinition());
                var b = bars[i];
                if (b.V.HasValue)
                {
                    double h = Math.Max(b.V.Value > 0 ? 2 : 0, Math.Min(1, b.V.Value / max) * height);
                    FrameworkElement el;
                    SolidColorBrush fill = null;
                    if (b.Future)
                        el = new Rectangle { Height = h, Stroke = new SolidColorBrush(Theme.Argb(0x40, 0xFF, 0xFF, 0xFF)), StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 2 }, RadiusX = 2, RadiusY = 2 };
                    else
                    {
                        fill = new SolidColorBrush(b.Now ? Theme.Rgb(0x4C, 0xC2, 0xFF) : Theme.Argb(0x38, 0xFF, 0xFF, 0xFF));
                        el = new Border { Height = h, CornerRadius = new CornerRadius(2.5, 2.5, 1, 1), Background = fill };
                    }
                    el.VerticalAlignment = VerticalAlignment.Bottom;
                    el.HorizontalAlignment = HorizontalAlignment.Center;
                    Grid.SetColumn(el, i);
                    grid.Children.Add(el);
                    barEls.Add(el);
                    if (b.Tip != null)
                    {
                        // área de passar o mouse: a coluna inteira, não só a barrinha
                        var hit = new Border { Background = Brushes.Transparent };
                        Grid.SetColumn(hit, i);
                        grid.Children.Add(hit);
                        var normal = fill?.Color ?? Colors.Transparent;
                        var hover = Theme.Rgb(0x4C, 0xC2, 0xFF);
                        string tip = b.Tip.Replace(": ", "  ·  ");
                        hit.MouseEnter += (s, e) =>
                        {
                            _chartHover = true;
                            fill?.BeginAnimation(SolidColorBrush.ColorProperty, new System.Windows.Media.Animation.ColorAnimation(hover, TimeSpan.FromMilliseconds(120)));
                            ShowChartTip(el, tip);
                        };
                        hit.MouseLeave += (s, e) =>
                        {
                            _chartHover = false;
                            fill?.BeginAnimation(SolidColorBrush.ColorProperty, new System.Windows.Media.Animation.ColorAnimation(normal, TimeSpan.FromMilliseconds(220)));
                            HideChartTip(false);
                        };
                    }
                }
                if (!string.IsNullOrEmpty(b.Label))
                {
                    var t = new TextBlock { Text = b.Label, FontSize = 10.5, Foreground = b.Now ? Gray(0xF2) : Gray(0x8E), HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.NoWrap };
                    var holder = new Canvas { Height = 14, ClipToBounds = false };
                    // centraliza o texto na coluna sem cortar quando a coluna é estreita
                    t.Loaded += (s, e) => { Canvas.SetLeft(t, (holder.ActualWidth - t.ActualWidth) / 2); };
                    holder.SizeChanged += (s, e) => { Canvas.SetLeft(t, (holder.ActualWidth - t.ActualWidth) / 2); };
                    holder.Children.Add(t);
                    Grid.SetColumn(holder, i);
                    labels.Children.Add(holder);
                }
            }
            var sp = new StackPanel();
            sp.Children.Add(grid);
            sp.Children.Add(labels);
            return sp;
        }
    }
}
