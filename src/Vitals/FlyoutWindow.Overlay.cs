using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Vitals
{
    // Ícone do overlay nos cards e a seção "Overlay" nas configurações.
    public partial class FlyoutWindow
    {
        bool _overlayHooked;

        // clique no ícone do overlay: liga/desliga só aquela peça, sem abrir a tela do card
        void OnOverlayToggle(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if ((sender as FrameworkElement)?.DataContext is not ItemVM it) return;
            HookOverlay();
            Overlay.Toggle(it.Key);
        }

        void HookOverlay()
        {
            if (_overlayHooked) return;
            _overlayHooked = true;
            Overlay.Changed += () =>
            {
                foreach (var it in VM.Items) it.RaiseOverlay();
                if (VM.Page == "settings") BuildOverlaySettings();
            };
        }

        static readonly (string Name, string Hex)[] OverlayColors =
        {
            ("Branco", "#FFFFFF"), ("Azul", "#4CC2FF"), ("Roxo", "#C9A0FF"), ("Verde", "#6CCB5F"),
            ("Amarelo", "#FFD54F"), ("Laranja", "#FFB04C"), ("Vermelho", "#FF6B6B"), ("Rosa", "#FF8AD8"),
        };

        void BuildOverlaySettings()
        {
            HookOverlay();
            var host = OverlaySettingsHost;
            host.Children.Clear();
            var s = OverlaySettings.Current;
            host.Children.Add(new TextBlock { Text = "Overlay", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Gray(0xA8), Margin = new Thickness(6, 12, 0, 8) });

            // o que aparece
            string on = string.Join(", ", new[] { s.Cpu ? "Processador" : null, s.Gpu ? "Placa de vídeo" : null, s.Ram ? "Memória RAM" : null }.Where(x => x != null));
            var resetBtn = new Button { Content = "Zerar FPS", Style = (Style)FindResource("Pill"), ToolTip = "Zera o mínimo, a média e o máximo do FPS", IsEnabled = s.AnyOn };
            resetBtn.Click += (a, b) => Overlay.ResetStats();
            host.Children.Add(Card(SettingRow("Desempenho na tela",
                s.AnyOn ? "Mostrando FPS e " + on + ". Ligue e desligue pelo ícone de tela nos cards."
                        : "Ligue pelo ícone de tela nos cards Processador, Placa de vídeo e Memória RAM. O FPS aparece junto.", resetBtn), null));

            // posição: grade 3×3 ("jogo da velha"), cada quadradinho é um lugar da tela
            string[] places = { "Superior esquerdo", "Topo central", "Superior direito", "Meio esquerdo", "Centro", "Meio direito", "Inferior esquerdo", "Base central", "Inferior direito" };
            var grid = new UniformGrid { Rows = 3, Columns = 3, Width = 3 * 30, Height = 3 * 20, UseLayoutRounding = true, SnapsToDevicePixels = true };
            var cells = new Border[9];
            void Paint()
            {
                for (int i = 0; i < 9; i++)
                {
                    bool sel = s.Pos == i;
                    cells[i].Background = sel ? (Brush)FindResource("C_4CC2FF") : new SolidColorBrush(Theme.Argb(cells[i].IsMouseOver ? (byte)0x30 : (byte)0x1A, 0xFF, 0xFF, 0xFF));
                }
            }
            for (int i = 0; i < 9; i++)
            {
                int idx = i;
                var cell = new Border { CornerRadius = new CornerRadius(3), Margin = new Thickness(2), Cursor = System.Windows.Input.Cursors.Hand, ToolTip = places[i] };
                cell.MouseEnter += (a2, b2) => Paint();
                cell.MouseLeave += (a2, b2) => Paint();
                cell.MouseLeftButtonUp += (a2, b2) => { if (s.Pos == idx) return; s.Position = idx; s.Save(); Paint(); Overlay.Apply(); };
                cells[i] = cell;
                grid.Children.Add(cell);
            }
            Paint();
            host.Children.Add(Card(SettingRow("Posição na tela", "Clique no quadradinho do lugar onde o overlay deve ficar.", grid), null));

            // tamanho do texto
            var sizeRow = new StackPanel { Orientation = Orientation.Horizontal };
            var minus = new Button { Content = "−", Style = (Style)FindResource("Pill"), ToolTip = "Diminuir" };
            var label = new TextBlock { Text = Math.Round(s.Scale * 100) + "%", FontSize = 12.5, Width = 48, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var plus = new Button { Content = "+", Style = (Style)FindResource("Pill"), ToolTip = "Aumentar" };
            void Step(double d)
            {
                s.Scale = Math.Round(Math.Max(0.7, Math.Min(2.0, s.Scale + d)), 1);
                label.Text = Math.Round(s.Scale * 100) + "%";
                s.Save();
                Overlay.Apply();
            }
            minus.Click += (a, b) => Step(-0.1);
            plus.Click += (a, b) => Step(0.1);
            sizeRow.Children.Add(minus); sizeRow.Children.Add(label); sizeRow.Children.Add(plus);
            host.Children.Add(Card(SettingRow("Tamanho do texto", "O FPS fica sempre maior que o mínimo, a média e o máximo.", sizeRow), null));

            // fundo: cor e transparência do card arredondado
            var bg = new StackPanel();
            bg.Children.Add(new TextBlock { Text = "Fundo", FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
            bg.Children.Add(ColorRow("Cor do fundo", () => s.BgColor, v => s.BgColor = v, BgColors));
            var hex = new TextBox { Text = s.BgColor, Style = (Style)FindResource("Field"), Width = 84, ToolTip = "Outra cor, no formato #RRGGBB" };
            void SaveHex()
            {
                var v = (hex.Text ?? "").Trim();
                if (!v.StartsWith("#")) v = "#" + v;
                if (System.Text.RegularExpressions.Regex.IsMatch(v, "^#[0-9A-Fa-f]{6}$")) { s.BgColor = v.ToUpperInvariant(); s.Save(); Overlay.Apply(); BuildOverlaySettings(); }
                else hex.Text = s.BgColor;
            }
            hex.LostFocus += (a2, b2) => SaveHex();
            hex.KeyDown += (a2, b2) => { if (b2.Key == System.Windows.Input.Key.Enter) SaveHex(); };
            var hexRow = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            hexRow.ColumnDefinitions.Add(new ColumnDefinition());
            hexRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hexRow.Children.Add(new TextBlock { Text = "Outra cor", FontSize = 12, Foreground = Gray(0xC8), VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(hex, 1);
            hexRow.Children.Add(hex);
            bg.Children.Add(hexRow);
            var opRow = new StackPanel { Orientation = Orientation.Horizontal };
            var opMinus = new Button { Content = "−", Style = (Style)FindResource("Pill"), ToolTip = "Mais transparente" };
            var opLabel = new TextBlock { Text = Math.Round(s.BgOpacity * 100) + "%", FontSize = 12.5, Width = 48, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var opPlus = new Button { Content = "+", Style = (Style)FindResource("Pill"), ToolTip = "Menos transparente" };
            void OpStep(double d)
            {
                s.BgOpacity = Math.Round(Math.Max(0, Math.Min(1, s.BgOpacity + d)), 2);
                opLabel.Text = Math.Round(s.BgOpacity * 100) + "%";
                s.Save();
                Overlay.Apply();
            }
            opMinus.Click += (a2, b2) => OpStep(-0.05);
            opPlus.Click += (a2, b2) => OpStep(0.05);
            opRow.Children.Add(opMinus); opRow.Children.Add(opLabel); opRow.Children.Add(opPlus);
            var opGrid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            opGrid.ColumnDefinitions.Add(new ColumnDefinition());
            opGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            opGrid.Children.Add(new TextBlock { Text = "Opacidade", FontSize = 12, Foreground = Gray(0xC8), VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(opRow, 1);
            opGrid.Children.Add(opRow);
            bg.Children.Add(opGrid);
            host.Children.Add(Card(bg, null));

            // cores
            var colors = new StackPanel();
            colors.Children.Add(new TextBlock { Text = "Cor de cada texto", FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
            colors.Children.Add(ColorRow("FPS", () => s.FpsColor, v => s.FpsColor = v));
            colors.Children.Add(ColorRow("Processador", () => s.CpuColor, v => s.CpuColor = v));
            colors.Children.Add(ColorRow("Placa de vídeo", () => s.GpuColor, v => s.GpuColor = v));
            colors.Children.Add(ColorRow("Memória RAM", () => s.RamColor, v => s.RamColor = v));
            host.Children.Add(Card(colors, null));
        }

        static readonly (string Name, string Hex)[] BgColors =
        {
            ("Preto", "#000000"), ("Grafite", "#1F1F1F"), ("Cinza", "#3A3A3A"), ("Branco", "#FFFFFF"),
            ("Azul-escuro", "#0B2540"), ("Roxo-escuro", "#24163A"), ("Verde-escuro", "#0F2A1A"), ("Vinho", "#3A1016"),
        };

        UIElement ColorRow(string name, Func<string> get, Action<string> set, (string Name, string Hex)[] palette = null)
        {
            var g = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new TextBlock { Text = name, FontSize = 12, Foreground = Gray(0xC8), VerticalAlignment = VerticalAlignment.Center });
            var sw = new StackPanel { Orientation = Orientation.Horizontal };
            var rings = new System.Collections.Generic.List<(Ellipse Ring, string Hex)>();
            foreach (var (cname, hex) in palette ?? OverlayColors)
            {
                var color = (Color)ColorConverter.ConvertFromString(hex);
                // anel e bolinha com tamanhos pares dentro de um quadrado par: o centro cai num pixel inteiro, sem deslocar
                var ring = new Ellipse { Width = 20, Height = 20, StrokeThickness = 1.5, Stroke = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                var dot = new Ellipse { Width = 12, Height = 12, Fill = new SolidColorBrush(color), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                                        Stroke = hex == "#FFFFFF" || hex == "#000000" ? new SolidColorBrush(Theme.Argb(0x40, 0x80, 0x80, 0x80)) : null, StrokeThickness = 1 };
                var cell = new Grid { Width = 24, Height = 24, Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand, ToolTip = cname,
                                      UseLayoutRounding = true, SnapsToDevicePixels = true };
                cell.Children.Add(ring); cell.Children.Add(dot);
                rings.Add((ring, hex));
                cell.MouseLeftButtonUp += (a, b) =>
                {
                    set(hex);
                    OverlaySettings.Current.Save();
                    foreach (var (r, h) in rings) r.Stroke = string.Equals(h, hex, StringComparison.OrdinalIgnoreCase) ? Gray(0xF2) : Brushes.Transparent;
                    Overlay.Apply();
                };
                sw.Children.Add(cell);
            }
            foreach (var (r, h) in rings) r.Stroke = string.Equals(h, get(), StringComparison.OrdinalIgnoreCase) ? Gray(0xF2) : Brushes.Transparent;
            Grid.SetColumn(sw, 1);
            g.Children.Add(sw);
            return g;
        }
    }
}
