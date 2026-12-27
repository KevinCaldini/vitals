using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Vitals
{
    // Grupos da tela "Espaço no disco" que abrem para baixo (sanfona) mostrando o que tem dentro:
    // cada jogo, programa, pasta ou arquivo, com o tamanho, "Abrir pasta" e, em Jogos e Aplicativos, "Desinstalar".
    // A lista vem da própria medição do disco: abrir e fechar um grupo não mede nada de novo.
    public partial class FlyoutWindow
    {
        string _spaceKey = "";
        readonly HashSet<string> _spaceOpen = new HashSet<string>();
        readonly HashSet<string> _spaceMore = new HashSet<string>();
        const int SpaceItemsShown = 15;

        UIElement SpaceCategoryRow(SpaceCategory c, long used)
        {
            string id = _spaceKey + "|" + c.Name;
            bool open = _spaceOpen.Contains(id);

            // ----- cabeçalho (o card de sempre, agora com a setinha) -----
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var sp = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            sp.Children.Add(new TextBlock { Text = c.Name, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(new TextBlock { Text = c.Hint, FontSize = 11, Foreground = Gray(0x9C), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
            g.Children.Add(sp);
            var size = new TextBlock { Text = Bytes(c.Bytes), FontSize = 13, VerticalAlignment = VerticalAlignment.Top };
            Grid.SetColumn(size, 1);
            g.Children.Add(size);
            var rot = new RotateTransform(open ? 90 : 0);
            var chev = new Path
            {
                Data = Geometry.Parse("M2,2 L8,8 L2,14"), Width = 6, Height = 10, Stretch = Stretch.Uniform, Stroke = Gray(0xA8), StrokeThickness = 1.4,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 4, 0, 0), RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = rot,
            };
            Grid.SetColumn(chev, 2);
            g.Children.Add(chev);

            var headPanel = new StackPanel();
            headPanel.Children.Add(g);
            if (used > 0)
                headPanel.Children.Add(new ProgressBar { Style = (Style)FindResource("Bar"), Height = 3, Value = Math.Min(100, c.Bytes * 100.0 / used), Margin = new Thickness(0, 7, 0, 0) });
            var head = new Border { Child = headPanel, Padding = new Thickness(14, 9, 14, 10), CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand };
            SmoothHover(head, 0x0B);

            // ----- itens (linhas finas) -----
            var list = new StackPanel { Margin = new Thickness(6, 0, 6, 6) };
            FillSpaceItems(list, c, id);
            var body = new Border { Child = list, ClipToBounds = true };
            if (!open) body.Visibility = Visibility.Collapsed;

            head.MouseLeftButtonUp += (s, e) =>
            {
                bool nowOpen = !_spaceOpen.Contains(id);
                if (nowOpen) _spaceOpen.Add(id); else _spaceOpen.Remove(id);
                rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(nowOpen ? 90 : 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                AnimateOpen(body, nowOpen);
            };

            var outer = new StackPanel();
            outer.Children.Add(head);
            outer.Children.Add(body);
            var card = Card(outer, null);
            card.Padding = new Thickness(0);
            return card;
        }

        void FillSpaceItems(StackPanel list, SpaceCategory c, string id)
        {
            list.Children.Clear();
            bool more = _spaceMore.Contains(id);
            var show = more ? c.Items.Take(200) : c.Items.Take(SpaceItemsShown);
            foreach (var it in show) list.Children.Add(SpaceItemRow(it, c));
            if (c.Items.Count > SpaceItemsShown)
            {
                int rest = Math.Min(c.Items.Count, 200) - SpaceItemsShown;
                var link = new TextBlock
                {
                    Text = more ? "Mostrar menos" : $"Mostrar mais ({rest})",
                    FontSize = 11.5, Foreground = Accent, Cursor = Cursors.Hand, Margin = new Thickness(8, 4, 0, 2), HorizontalAlignment = HorizontalAlignment.Left,
                };
                link.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    if (!_spaceMore.Remove(id)) _spaceMore.Add(id);
                    FillSpaceItems(list, c, id);
                };
                list.Children.Add(link);
            }
        }

        UIElement SpaceItemRow(SpaceItem it, SpaceCategory c)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            string glyph = c.Name == "Jogos" && it.IsDir ? "\uE7FC" : c.Name == "Aplicativos" && it.IsDir ? "\uE71D" : it.IsDir ? "\uE8B7" : "\uE8A5";
            var icon = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13, Foreground = Gray(0xA8), VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(icon);

            var name = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 8, 0), ToolTip = it.Path };
            name.Inlines.Add(new System.Windows.Documents.Run(it.Name));
            if (it.Source != null) name.Inlines.Add(new System.Windows.Documents.Run("  " + it.Source) { FontSize = 10.5, Foreground = Gray(0x8C) });
            Grid.SetColumn(name, 1);
            g.Children.Add(name);

            var size = new TextBlock { Text = Bytes(it.Bytes), FontSize = 12, Foreground = Gray(0xD0), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
            Grid.SetColumn(size, 2);
            g.Children.Add(size);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            actions.Children.Add(SmallAction("\uE838", "Abrir pasta", () => OpenInExplorer(it)));
            if (c.CanUninstall && it.IsDir)
                actions.Children.Add(SmallAction("\uE74D", "Desinstalar", () => AskUninstall(it, actions)));
            Grid.SetColumn(actions, 3);
            g.Children.Add(actions);

            var row = new Border { Child = g, Padding = new Thickness(8, 2, 2, 2), CornerRadius = new CornerRadius(4) };
            SmoothHover(row, 0x0B);
            return row;
        }

        Button SmallAction(string glyph, string tip, Action click)
        {
            var b = new Button
            {
                Style = (Style)FindResource("IconButton"), Width = 26, Height = 26, ToolTip = tip,
                Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 12 },
            };
            b.Click += (s, e) => { e.Handled = true; click(); };
            return b;
        }

        void OpenInExplorer(SpaceItem it)
        {
            HideFlyout();
            try
            {
                // pasta: abre ela; arquivo: abre a pasta com o arquivo selecionado
                var args = it.IsDir ? "\"" + it.Path + "\"" : "/select,\"" + it.Path + "\"";
                Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
            }
            catch (Exception ex) { Log.Write("abrir pasta: " + ex.Message); }
        }

        // pergunta antes, ali mesmo na linha; nada é apagado pelo Vitals
        async void AskUninstall(SpaceItem it, StackPanel actions)
        {
            var saved = actions.Children.Cast<UIElement>().ToList();
            actions.Children.Clear();
            var wait = new TextBlock { Text = "Procurando o desinstalador...", FontSize = 11, Foreground = Gray(0xA8), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            actions.Children.Add(wait);
            Uninstaller.Entry entry = null;
            try { entry = await Task.Run(() => Uninstaller.Find(it)); } catch { }
            actions.Children.Clear();

            var yes = new Button { Content = entry != null ? "Desinstalar" : "Abrir no Windows", Style = (Style)FindResource("AccentPill"), Margin = new Thickness(0, 0, 4, 0), Padding = new Thickness(0) };
            var no = new Button { Content = "Cancelar", Style = (Style)FindResource("Pill") };
            yes.ToolTip = entry != null
                ? "Abre o desinstalador oficial de " + (entry.Name ?? it.Name) + ". Ele mesmo pede confirmação."
                : "Não achei um desinstalador certo para esta pasta. Abre Aplicativos instalados do Windows.";
            yes.Click += (s, e) =>
            {
                e.Handled = true;
                HideFlyout();
                if (entry != null) Uninstaller.Run(entry); else Uninstaller.OpenSettings();
            };
            no.Click += (s, e) => { e.Handled = true; actions.Children.Clear(); foreach (var x in saved) actions.Children.Add(x); };
            actions.Children.Add(yes);
            actions.Children.Add(no);
        }
    }
}
