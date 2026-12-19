using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Vitals
{
    // Tela da setinha do card "Memória RAM": quanto está em uso e quem está usando, por grupo.
    // A lista de programas só é lida enquanto esta tela está aberta (a cada ~2 s, fora da linha da tela).
    public partial class FlyoutWindow
    {
        RamSample _ramSample;
        int _ramBusy;
        DateTime _ramAt, _ramToggleAt;
        readonly HashSet<RamCategory> _ramOpen = new HashSet<RamCategory>();
        readonly HashSet<RamCategory> _ramMore = new HashSet<RamCategory>();
        const int RamAppsShown = 6;

        void StartRamSample()
        {
            if (System.Threading.Interlocked.Exchange(ref _ramBusy, 1) == 1) return;
            _ramAt = DateTime.Now;
            Task.Run(() =>
            {
                RamSample r = null;
                try { r = RamUsage.Read(); }
                catch (Exception ex) { Log.Write("ram: " + ex.Message); }
                finally { System.Threading.Interlocked.Exchange(ref _ramBusy, 0); }
                if (r == null) return;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _ramSample = r;
                    if (!IsOpen || VM.Page != "detail" || _detailKey != "ram") return;
                    if ((DateTime.Now - LastWheel).TotalSeconds < 1.5 || _chartHover) return;
                    if ((DateTime.Now - _ramToggleAt).TotalMilliseconds < 400) return; // deixa o abrir/fechar terminar
                    RenderDetailData();
                }));
            });
        }

        static string RamSize(long bytes)
        {
            double gb = bytes / (1024.0 * 1024 * 1024);
            if (gb >= 1) return gb.ToString(gb >= 10 ? "0" : "0.0", Br) + " GB";
            double mb = bytes / (1024.0 * 1024);
            return Math.Max(0, mb).ToString("0", Br) + " MB";
        }

        static string RamCatName(RamCategory c) => c switch
        {
            RamCategory.Browsers => "Navegadores",
            RamCategory.Games => "Jogos e launchers",
            RamCategory.Social => "Comunicação e social",
            RamCategory.Dev => "Desenvolvimento e ferramentas",
            RamCategory.Media => "Mídia e criação",
            RamCategory.System => "Sistema e Windows",
            _ => "Outros aplicativos",
        };

        static Color RamCatColor(RamCategory c) => c switch
        {
            RamCategory.Browsers => Theme.Rgb(0x6C, 0xCB, 0x5F),
            RamCategory.Games => Theme.Rgb(0xC9, 0xA0, 0xFF),
            RamCategory.Social => Theme.Rgb(0x9F, 0xB8, 0xFF),
            RamCategory.Dev => Theme.Rgb(0x5F, 0xD4, 0xC8),
            RamCategory.Media => Theme.Rgb(0xFF, 0x8F, 0xB1),
            RamCategory.System => Theme.Rgb(0x4C, 0xC2, 0xFF),
            _ => Theme.Rgb(0xFF, 0xB0, 0x4C),
        };

        static string RamCatIcon(RamCategory c) => c switch
        {
            RamCategory.Browsers => "M10,2.5 A7.5,7.5 0 1 0 10,17.5 A7.5,7.5 0 1 0 10,2.5 Z M2.5,10 H17.5 M10,2.5 C7.5,5 7.5,15 10,17.5 M10,2.5 C12.5,5 12.5,15 10,17.5",
            RamCategory.Games => "M6,6 H14 A4.5,4.5 0 0 1 18.3,11.6 L17.4,14.6 A2,2 0 0 1 14,15.4 L12.4,13.5 H7.6 L6,15.4 A2,2 0 0 1 2.6,14.6 L1.7,11.6 A4.5,4.5 0 0 1 6,6 Z M5.5,8.5 V11.5 M4,10 H7 M13.5,9 L13.5,9.1 M15.5,11 L15.5,11.1",
            RamCategory.Social => "M4,3.5 H16 A2,2 0 0 1 18,5.5 V12 A2,2 0 0 1 16,14 H9.5 L5.5,17 V14 H4 A2,2 0 0 1 2,12 V5.5 A2,2 0 0 1 4,3.5 Z M6.5,8.8 L6.5,8.9 M10,8.8 L10,8.9 M13.5,8.8 L13.5,8.9",
            RamCategory.Dev => "M6.5,5 L2,10 L6.5,15 M13.5,5 L18,10 L13.5,15 M11.5,3 L8.5,17",
            RamCategory.Media => "M8.5,15 A2.5,2.5 0 1 1 3.5,15 A2.5,2.5 0 1 1 8.5,15 Z M8.5,15 V4.5 L17,2.5 V12.5 M17,12.5 A2.5,2.5 0 1 1 12,12.5 A2.5,2.5 0 1 1 17,12.5 Z M8.5,8 L17,6",
            RamCategory.System => "M2.5,2.5 H9 V9 H2.5 Z M11,2.5 H17.5 V9 H11 Z M2.5,11 H9 V17.5 H2.5 Z M11,11 H17.5 V17.5 H11 Z",
            _ => "M3,4 H17 A1,1 0 0 1 18,5 V15 A1,1 0 0 1 17,16 H3 A1,1 0 0 1 2,15 V5 A1,1 0 0 1 3,4 Z M2,7.5 H18",
        };

        static Border IconBox(string icon, Color color)
        {
            var box = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Theme.Argb(0x22, color.R, color.G, color.B)), VerticalAlignment = VerticalAlignment.Center };
            box.Child = new Path { Data = Geometry.Parse(icon), Stroke = new SolidColorBrush(color), StrokeThickness = 1.5, Width = 16, Height = 16, Stretch = Stretch.Uniform, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            return box;
        }

        void RenderRam()
        {
            var s = _ramSample;
            var snap = App.LastSnapshot;
            var item = snap?.Items.FirstOrDefault(x => x.Key == "ram");

            // modelo · velocidade · módulos (o mesmo do card)
            var meta = new List<string>();
            if (!string.IsNullOrWhiteSpace(item?.Model)) meta.Add(item.Model);
            foreach (var lbl in new[] { "Velocidade", "Módulos" })
            {
                var v = item?.Stats.FirstOrDefault(x => x.Label == lbl)?.Value;
                if (!string.IsNullOrWhiteSpace(v) && v != "—") meta.Add(v);
            }
            if (meta.Count > 0)
                DetailData.Children.Add(new TextBlock { Text = string.Join("  ·  ", meta), FontSize = 11.5, Foreground = Gray(0xA8), Margin = new Thickness(6, 0, 6, 10), TextTrimming = TextTrimming.CharacterEllipsis });

            if (s == null)
            {
                DetailData.Children.Add(new TextBlock { Text = "Medindo quem está usando a memória...", Foreground = Gray(0xA8), FontSize = 12, Margin = new Thickness(6, 4, 6, 4) });
                return;
            }

            // ---------- resumo ----------
            double pct = s.Total > 0 ? s.Used * 100.0 / s.Total : 0;
            var sp = new StackPanel();
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel();
            left.Children.Add(Small("Em uso"));
            var big = new TextBlock { FontSize = 28, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 0) };
            big.Inlines.Add(new System.Windows.Documents.Run(RamSize(s.Used)));
            big.Inlines.Add(new System.Windows.Documents.Run("  de " + RamSize(s.Total)) { FontSize = 13, FontWeight = FontWeights.Normal, Foreground = Gray(0xA8) });
            left.Children.Add(big);
            head.Children.Add(left);
            var right = new TextBlock { Text = Math.Round(pct) + "%", FontSize = 16, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 6) };
            Grid.SetColumn(right, 1);
            head.Children.Add(right);
            sp.Children.Add(head);

            // barra dividida pelas cores dos grupos; o que sobra em uso é do Windows (kernel, drivers)
            long kernel = Math.Max(0, s.Used - s.ProcessesSum);
            var parts = s.Groups.Select(g => (g.Bytes, RamCatColor(g.Category))).ToList();
            if (kernel > 0) parts.Add((kernel, Theme.Rgb(0x8C, 0x8C, 0x8C)));
            sp.Children.Add(SegmentBar(parts, s.Total));

            var stats = new UniformGrid { Columns = 3, Margin = new Thickness(0, 12, 0, 0) };
            stats.Children.Add(Stat("Disponível", RamSize(s.Available)));
            stats.Children.Add(Stat("Em cache", s.Cached > 0 ? RamSize(s.Cached) : "—"));
            stats.Children.Add(Stat("Comprometida", s.CommitLimit > 0 ? RamSize(s.CommitUsed) + " / " + RamSize(s.CommitLimit) : "—"));
            sp.Children.Add(stats);
            if (s.Reserved > 64L * 1024 * 1024)
                sp.Children.Add(new TextBlock { Text = RamSize(s.Reserved) + " reservados pelo hardware (vídeo integrado e placa-mãe)", FontSize = 11, Foreground = Gray(0x8C), Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
            var c = Card(sp, null);
            c.Padding = new Thickness(14, 13, 14, 10);
            DetailData.Children.Add(c);

            // ---------- quem está usando ----------
            DetailData.Children.Add(SectionAt("Quem está usando", 12));
            var rows = new StackPanel();
            long maxB = Math.Max(1, Math.Max(kernel, s.Groups.Count > 0 ? s.Groups.Max(g => g.Bytes) : 1));
            foreach (var g in s.Groups) rows.Children.Add(RamGroupRow(g, s.Used, maxB));
            if (kernel > 0)
            {
                rows.Children.Add(RamPlainRow("M10,2.5 A7.5,7.5 0 1 0 10,17.5 A7.5,7.5 0 1 0 10,2.5 Z M6,10 L6,10.1 M10,10 L10,10.1 M14,10 L14,10.1",
                    Theme.Rgb(0x8C, 0x8C, 0x8C), "Kernel, drivers e outros", "Memória do próprio Windows, fora dos programas", kernel, s.Used, maxB));
            }
            var rc = Card(rows, null);
            rc.Padding = new Thickness(4);
            DetailData.Children.Add(rc);
            DetailData.Children.Add(new TextBlock
            {
                Text = "Os números são a memória de cada programa, igual à coluna Memória do Gerenciador de Tarefas. Clique num grupo para ver os programas.",
                TextWrapping = TextWrapping.Wrap, Foreground = Gray(0x8C), FontSize = 11, Margin = new Thickness(6, 4, 6, 0),
            });
        }

        UIElement SegmentBar(List<(long Bytes, Color Color)> parts, long total)
        {
            var track = new Grid { Height = 6, Margin = new Thickness(0, 8, 0, 0) };
            track.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Theme.Argb(0x30, 0xFF, 0xFF, 0xFF)) });
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
            var fills = new List<(Border B, double Share)>();
            foreach (var (b, col) in parts)
            {
                if (b <= 0 || total <= 0) continue;
                var seg = new Border { Background = new SolidColorBrush(col), Margin = new Thickness(0, 0, 1, 0) };
                fills.Add((seg, (double)b / total));
                row.Children.Add(seg);
            }
            // cantos redondos só nas pontas: recorta a fileira com um retângulo arredondado
            var holder = new Border { CornerRadius = new CornerRadius(3), ClipToBounds = true, Child = row };
            track.SizeChanged += (s, e) =>
            {
                double w = track.ActualWidth;
                foreach (var (bd, share) in fills) bd.Width = Math.Max(1, w * share - 1);
                holder.Clip = new RectangleGeometry(new Rect(0, 0, w, track.ActualHeight), 3, 3);
            };
            track.Children.Add(holder);
            return track;
        }

        Border RamRowShell(UIElement content)
        {
            var b = new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(10, 8, 10, 8), Child = content };
            SmoothHover(b, 0x0F);
            return b;
        }

        Grid RamRowGrid(string icon, Color color, string name, string sub, long bytes, long used, long maxB, out StackPanel mid)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(IconBox(icon, color));
            mid = new StackPanel { Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            mid.Children.Add(new TextBlock { Text = name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
            if (sub != null) mid.Children.Add(new TextBlock { Text = sub, FontSize = 11, Foreground = Gray(0xA8), Margin = new Thickness(0, 1, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            var track = new Grid { Height = 3, Margin = new Thickness(0, 6, 0, 0) };
            track.Children.Add(new Border { CornerRadius = new CornerRadius(1.5), Background = new SolidColorBrush(Theme.Argb(0x1A, 0xFF, 0xFF, 0xFF)) });
            var fill = new Border { CornerRadius = new CornerRadius(1.5), Background = new SolidColorBrush(color), HorizontalAlignment = HorizontalAlignment.Left };
            double share = (double)bytes / maxB;
            track.SizeChanged += (s, e) => fill.Width = Math.Max(2, track.ActualWidth * share);
            track.Children.Add(fill);
            mid.Children.Add(track);
            Grid.SetColumn(mid, 1);
            g.Children.Add(mid);
            var val = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MinWidth = 52 };
            val.Children.Add(new TextBlock { Text = RamSize(bytes), FontSize = 13, HorizontalAlignment = HorizontalAlignment.Right });
            double ofUsed = used > 0 ? bytes * 100.0 / used : 0;
            val.Children.Add(new TextBlock { Text = (ofUsed < 1 ? "<1" : Math.Round(ofUsed).ToString("0")) + "%", FontSize = 11, Foreground = Gray(0xA8), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 1, 0, 0) });
            Grid.SetColumn(val, 2);
            g.Children.Add(val);
            return g;
        }

        UIElement RamPlainRow(string icon, Color color, string name, string sub, long bytes, long used, long maxB)
        {
            var g = RamRowGrid(icon, color, name, sub, bytes, used, maxB, out _);
            var b = RamRowShell(g);
            b.Opacity = 0.85;
            return b;
        }

        UIElement RamGroupRow(RamGroup grp, long used, long maxB)
        {
            var cat = grp.Category;
            int apps = grp.Apps.Count;
            string sub = apps == 1 ? grp.Apps[0].Name : apps + " programas";
            var g = RamRowGrid(RamCatIcon(cat), RamCatColor(cat), RamCatName(cat), sub, grp.Bytes, used, maxB, out _);

            // setinha que gira ao abrir
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var rot = new RotateTransform(_ramOpen.Contains(cat) ? 90 : 0);
            var chev = new Path { Data = Geometry.Parse("M2,2 L8,8 L2,14"), Width = 6, Height = 10, Stretch = Stretch.Uniform, Stroke = Gray(0xA8), StrokeThickness = 1.4, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = rot };
            Grid.SetColumn(chev, 3);
            g.Children.Add(chev);

            var head = RamRowShell(g);
            head.Cursor = Cursors.Hand;

            var list = new StackPanel { Margin = new Thickness(52, 0, 10, 6) };
            FillRamApps(list, grp);
            var body = new Border { Child = list, ClipToBounds = true };
            if (!_ramOpen.Contains(cat)) { body.Visibility = Visibility.Collapsed; }

            head.MouseLeftButtonUp += (s, e) =>
            {
                _ramToggleAt = DateTime.Now;
                bool open = !_ramOpen.Contains(cat);
                if (open) _ramOpen.Add(cat); else _ramOpen.Remove(cat);
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(open ? 90 : 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
                AnimateOpen(body, open);
            };

            var sp = new StackPanel();
            sp.Children.Add(head);
            sp.Children.Add(body);
            return sp;
        }

        void FillRamApps(StackPanel list, RamGroup grp)
        {
            list.Children.Clear();
            bool more = _ramMore.Contains(grp.Category);
            var show = more ? grp.Apps : grp.Apps.Take(RamAppsShown).ToList();
            foreach (var a in show)
            {
                var r = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                r.ColumnDefinitions.Add(new ColumnDefinition());
                r.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var name = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0) };
                name.Inlines.Add(new System.Windows.Documents.Run(a.Name));
                if (a.Count > 1) name.Inlines.Add(new System.Windows.Documents.Run($"  ({a.Count} processos)") { Foreground = Gray(0x8C), FontSize = 11 });
                r.Children.Add(name);
                var v = new TextBlock { Text = RamSize(a.Bytes), FontSize = 12, Foreground = Gray(0xD0) };
                Grid.SetColumn(v, 1);
                r.Children.Add(v);
                list.Children.Add(r);
            }
            if (grp.Apps.Count > RamAppsShown)
            {
                var link = new TextBlock
                {
                    Text = more ? "Mostrar menos" : $"Mostrar mais ({grp.Apps.Count - RamAppsShown})",
                    FontSize = 11.5, Foreground = Accent, Cursor = Cursors.Hand, Margin = new Thickness(0, 4, 0, 2), HorizontalAlignment = HorizontalAlignment.Left,
                };
                link.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    _ramToggleAt = DateTime.Now;
                    if (!_ramMore.Remove(grp.Category)) _ramMore.Add(grp.Category);
                    FillRamApps(list, grp);
                };
                list.Children.Add(link);
            }
        }

        // abre/fecha a lista de um grupo deslizando a altura (sanfona)
        static void AnimateOpen(FrameworkElement body, bool open)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(200);
            if (open)
            {
                body.Visibility = Visibility.Visible;
                body.BeginAnimation(HeightProperty, null);
                body.Height = double.NaN;
                body.Measure(new Size(body.ActualWidth > 0 ? body.ActualWidth : double.PositiveInfinity, double.PositiveInfinity));
                double to = body.DesiredSize.Height;
                var a = new DoubleAnimation(0, to, dur) { EasingFunction = ease };
                a.Completed += (s, e) => { body.BeginAnimation(HeightProperty, null); body.Height = double.NaN; };
                body.BeginAnimation(HeightProperty, a);
                body.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur));
            }
            else
            {
                double from = body.ActualHeight;
                var a = new DoubleAnimation(from, 0, dur) { EasingFunction = ease };
                a.Completed += (s, e) => { if (body.Height == 0 || body.ActualHeight < 1) { body.Visibility = Visibility.Collapsed; body.BeginAnimation(HeightProperty, null); body.Height = double.NaN; } };
                body.BeginAnimation(HeightProperty, a);
                body.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, dur));
            }
        }
    }
}
