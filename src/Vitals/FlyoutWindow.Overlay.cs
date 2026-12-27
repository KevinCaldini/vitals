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

            // posição
            var pos = new UniformGrid { Columns = 2 };
            string[] corners = { "Superior esquerdo", "Superior direito", "Inferior esquerdo", "Inferior direito" };
            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                var rb = new RadioButton { Content = corners[i], Style = (Style)FindResource("SegItem"), GroupName = "ovCorner", IsChecked = s.Corner == i, Margin = new Thickness(0, 0, 0, 2) };
                rb.Checked += (a, b) => { if (s.Corner == idx) return; s.Corner = idx; s.Save(); Overlay.Apply(); };
                pos.Children.Add(rb);
            }
            var posBox = new Border { CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Theme.Argb(0x0A, 0xFF, 0xFF, 0xFF)), BorderBrush = new SolidColorBrush(Theme.Argb(0x14, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1), Padding = new Thickness(3), Margin = new Thickness(0, 8, 0, 0), Child = pos };
            var posPanel = new StackPanel();
            posPanel.Children.Add(new TextBlock { Text = "Posição na tela", FontSize = 13, FontWeight = FontWeights.SemiBold });
            posPanel.Children.Add(posBox);
            host.Children.Add(Card(posPanel, null));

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

            // cores
            var colors = new StackPanel();
            colors.Children.Add(new TextBlock { Text = "Cor de cada texto", FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
            colors.Children.Add(ColorRow("FPS", () => s.FpsColor, v => s.FpsColor = v));
            colors.Children.Add(ColorRow("Processador", () => s.CpuColor, v => s.CpuColor = v));
            colors.Children.Add(ColorRow("Placa de vídeo", () => s.GpuColor, v => s.GpuColor = v));
            colors.Children.Add(ColorRow("Memória RAM", () => s.RamColor, v => s.RamColor = v));
            host.Children.Add(Card(colors, null));
        }

        UIElement ColorRow(string name, Func<string> get, Action<string> set)
        {
            var g = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new TextBlock { Text = name, FontSize = 12, Foreground = Gray(0xC8), VerticalAlignment = VerticalAlignment.Center });
            var sw = new StackPanel { Orientation = Orientation.Horizontal };
            var rings = new System.Collections.Generic.List<(Ellipse Ring, string Hex)>();
            foreach (var (cname, hex) in OverlayColors)
            {
                var color = (Color)ColorConverter.ConvertFromString(hex);
                var ring = new Ellipse { Width = 20, Height = 20, StrokeThickness = 1.5, Stroke = Brushes.Transparent };
                var dot = new Ellipse { Width = 13, Height = 13, Fill = new SolidColorBrush(color) };
                var cell = new Grid { Width = 22, Height = 22, Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand, ToolTip = cname, Margin = new Thickness(1, 0, 0, 0) };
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
