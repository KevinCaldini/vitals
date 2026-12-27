using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Vitals
{
    // "Consumo por aplicativo" na tela Internet: quanto cada programa baixa e envia agora, com "Cortar" e "Liberar".
    // A seção fica em DetailAdjust (que não é redesenhada a cada leitura): cada linha é criada uma vez e só os
    // números mudam, então não pisca nem pula a rolagem.
    public partial class FlyoutWindow
    {
        sealed class NetRow
        {
            public string Key, Path, Name;
            public bool Core;
            public double Down, Up;              // bytes por segundo (suavizado)
            public DateTime LastActive;
            public Border Root;
            public TextBlock NameText, Tag, DownText, UpText;
            public Button Action;
            public Border Confirm;
            public bool Busy;
        }

        StackPanel _netRows;
        TextBlock _netEmpty, _netMsg;
        readonly Dictionary<string, NetRow> _netByKey = new Dictionary<string, NetRow>(StringComparer.OrdinalIgnoreCase);
        DispatcherTimer _netTimer;
        DateTime _netLastTake;
        int _netTick;
        bool _netSampling;

        static readonly ConcurrentDictionary<string, ImageSource> _iconCache = new ConcurrentDictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        StackPanel _netSection;
        DateTime _netLastSeen;

        /// <summary>Painel abriu: liga a medição já, para a tela Internet abrir com a lista pronta.</summary>
        void WarmNetApps()
        {
            if (_netSection != null) { _netLastSeen = DateTime.Now; StartNetTimer(); return; }
            try { NetAppsSection(); } catch (Exception ex) { Log.Write("rede por app: " + ex.Message); }
        }

        /// <summary>A seção é criada uma vez só e reaproveitada: sair e voltar para a tela Internet não zera nada.</summary>
        UIElement NetAppsSection()
        {
            _netLastSeen = DateTime.Now;
            if (_netSection != null)
            {
                if (_netSection.Parent is Panel old) old.Children.Remove(_netSection);
                StartNetTimer();
                return _netSection;
            }
            _netSection = new StackPanel();
            _netSection.Children.Add(SectionAt("Consumo por aplicativo", 12));
            _netByKey.Clear();

            var sp = new StackPanel();
            // cabeçalho fixo (fica fora da rolagem)
            var head = NetGrid();
            head.Margin = new Thickness(0, 0, 0, 6);
            head.Children.Add(HeadCell("Aplicativo", 0, 2, HorizontalAlignment.Left));
            // as mesmas setas do botão da internet no topo: azul baixando, roxa enviando
            head.Children.Add(HeadArrow(true, 2));
            head.Children.Add(HeadArrow(false, 3));
            sp.Children.Add(head);
            sp.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Theme.Argb(0x14, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(0, 0, 0, 4) });

            _netRows = new StackPanel();
            var scroll = new ScrollViewer
            {
                Style = (Style)FindResource("OverlayScroll"), MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Content = _netRows,
            };
            sp.Children.Add(scroll);

            _netEmpty = new TextBlock { FontSize = 12, Foreground = Gray(0xA8), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 4), Text = "Procurando quem está usando a internet..." };
            sp.Children.Add(_netEmpty);
            _netMsg = new TextBlock { FontSize = 11.5, Foreground = new SolidColorBrush(Theme.Rgb(0xFF, 0xB0, 0x4C)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
            sp.Children.Add(_netMsg);

            var card = Card(sp, null);
            card.Padding = new Thickness(14, 10, 10, 10);
            _netSection.Children.Add(card);

            // quem já estava cortado aparece logo, mesmo sem usar a internet
            foreach (var b in NetBlocker.List.ToList()) EnsureRow(b.Path, b.Path, b.Name);
            UpdateNetEmpty();

            _netLastTake = DateTime.Now;
            _netTick = 0;
            Task.Run(NetAppMonitor.Start);
            Task.Run(NetBlocker.Reconcile).ContinueWith(_ => Dispatcher.BeginInvoke(new Action(() =>
            {
                // tirou alguma regra por fora? some o "Cortado"
                foreach (var r in _netByKey.Values.ToList()) RefreshRowState(r);
                UpdateNetEmpty();
            })));

            StartNetTimer();
            return _netSection;
        }

        void StartNetTimer()
        {
            if (_netTimer == null)
            {
                _netTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
                _netTimer.Tick += (s, e) => NetTick();
            }
            if (!_netTimer.IsEnabled) { _netLastTake = DateTime.Now; _netTimer.Start(); }
        }

        bool NetVisible => IsVisible && VM.Page == "detail" && _detailKey == "net" && _netRows != null;

        void NetTick()
        {
            if (IsVisible) _netLastSeen = DateTime.Now;
            else if ((DateTime.Now - _netLastSeen).TotalMinutes >= 3)
            {
                // painel fechado há 3 minutos: para de medir, a CPU volta a quase zero (a lista fica guardada)
                _netTimer.Stop();
                Task.Run(NetAppMonitor.Stop);
                return;
            }
            if (!NetAppMonitor.Running) { if (NetAppMonitor.Error == null) Task.Run(NetAppMonitor.Start); UpdateNetEmpty(); return; }
            if (_netSampling) return;
            _netSampling = true;
            var now = DateTime.Now;
            double secs = Math.Max(0.25, (now - _netLastTake).TotalSeconds);
            _netLastTake = now;
            Task.Run(() =>
            {
                // junta os processos do mesmo programa (as abas do Chrome viram uma linha só)
                var per = new Dictionary<string, (NetAppMonitor.ProcInfo Info, long Down, long Up)>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in NetAppMonitor.Take())
                {
                    var info = NetAppMonitor.Identify(kv.Key);
                    if (info == null) continue;
                    per.TryGetValue(info.Key, out var cur);
                    per[info.Key] = (info, cur.Down + kv.Value.Down, cur.Up + kv.Value.Up);
                }
                foreach (var p in per.Values) if (p.Info.Path != null && p.Info.Path != "System") LoadIcon(p.Info.Path);
                return per;
            }).ContinueWith(t => Dispatcher.BeginInvoke(new Action(() =>
            {
                _netSampling = false;
                if (t.IsFaulted || _netRows == null) return;
                ApplyNetSample(t.Result, secs);
            })));
        }

        void ApplyNetSample(Dictionary<string, (NetAppMonitor.ProcInfo Info, long Down, long Up)> per, double secs)
        {
            var now = DateTime.Now;
            foreach (var p in per.Values)
            {
                var r = EnsureRow(p.Info.Key, p.Info.Path, p.Info.Name);
                double d = p.Down / secs, u = p.Up / secs;
                // suaviza um pouco para os números não pularem a cada segundo
                r.Down = r.Down * 0.35 + d * 0.65;
                r.Up = r.Up * 0.35 + u * 0.65;
                if (p.Down + p.Up >= 512) r.LastActive = now;
            }
            foreach (var r in _netByKey.Values.ToList())
            {
                if (!per.ContainsKey(r.Key)) { r.Down *= 0.35; r.Up *= 0.35; if (r.Down < 50) r.Down = 0; if (r.Up < 50) r.Up = 0; }
                bool blocked = NetBlocker.Find(r.Path) != null;
                // sem usar a internet há 15 s: sai da lista (a não ser que esteja cortado ou com algo aberto)
                if (!blocked && !r.Busy && r.Confirm.Visibility != Visibility.Visible && (now - r.LastActive).TotalSeconds > 15)
                {
                    _netRows.Children.Remove(r.Root);
                    _netByKey.Remove(r.Key);
                    continue;
                }
                SetText(r.DownText, NetSpeed.Format(r.Down));
                SetText(r.UpText, NetSpeed.Format(r.Up));
            }
            // reordena a cada 3 s, e não com o mouse em cima (o botão não foge do clique)
            // fora da tela ordena sempre (volta já arrumada); na tela, a cada 3 s
            if (!NetVisible || (++_netTick % 3 == 0 && !_netRows.IsMouseOver)) SortNetRows();
            UpdateNetEmpty();
        }

        static void SetText(TextBlock tb, string s) { if (tb.Text != s) tb.Text = s; }

        void SortNetRows()
        {
            var order = _netByKey.Values
                .OrderByDescending(r => NetBlocker.Find(r.Path) != null)     // cortados ficam em cima, fáceis de liberar
                .ThenByDescending(r => r.Down + r.Up)
                .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(r => r.Root).ToList();
            for (int i = 0; i < order.Count; i++)
            {
                if (_netRows.Children.Count > i && _netRows.Children[i] == order[i]) continue;
                _netRows.Children.Remove(order[i]);   // move a mesma linha, sem recriar
                _netRows.Children.Insert(i, order[i]);
            }
        }

        void UpdateNetEmpty()
        {
            if (_netEmpty == null) return;
            string text = null;
            if (NetAppMonitor.Error == "admin")
                text = "Para ver o consumo de cada programa, o Vitals precisa estar aberto como administrador. Feche e abra o Vitals pelo atalho dele (ele pede a permissão do Windows).";
            else if (NetAppMonitor.Error != null)
                text = "Não consegui medir o consumo de cada programa neste PC.";
            else if (_netByKey.Count == 0)
                text = NetAppMonitor.Running ? "Nenhum programa está usando a internet agora." : "Procurando quem está usando a internet...";
            _netEmpty.Text = text ?? "";
            _netEmpty.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        }

        static Grid NetGrid()
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(74) });
            return g;
        }

        static UIElement HeadArrow(bool down, int col)
        {
            var path = new System.Windows.Shapes.Path
            {
                Width = 10, Height = 12, Stretch = Stretch.Uniform, StrokeThickness = 1.4,
                Data = Geometry.Parse(down ? "M5,1 V11 M1,7 L5,11 L9,7" : "M5,11 V1 M1,5 L5,1 L9,5"),
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0),
                ToolTip = down ? "Baixando agora" : "Enviando agora", Fill = Brushes.Transparent,
            };
            path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, down ? "C_4CC2FF" : "C_C9A0FF");
            Grid.SetColumn(path, col);
            return path;
        }

        static TextBlock HeadCell(string text, int col, int span, HorizontalAlignment h, string tip = null)
        {
            var t = new TextBlock { Text = text, FontSize = 11, Foreground = Gray(0x9C), HorizontalAlignment = h, ToolTip = tip, Margin = new Thickness(0, 0, h == HorizontalAlignment.Right ? 2 : 0, 0) };
            Grid.SetColumn(t, col);
            Grid.SetColumnSpan(t, span);
            return t;
        }

        NetRow EnsureRow(string key, string path, string name)
        {
            if (_netByKey.TryGetValue(key, out var r)) return r;
            r = new NetRow { Key = key, Path = path, Name = name, Core = SystemProcess.IsCore(path, key), LastActive = DateTime.Now };

            var g = NetGrid();
            // ícone do programa (ou um genérico)
            FrameworkElement icon;
            if (path != null && _iconCache.TryGetValue(path, out var img) && img != null)
                icon = new Image { Source = img, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
            else
                icon = new TextBlock { Text = r.Core ? "\uE770" : "\uECAA", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13, Foreground = Gray(0xA8), VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(icon);

            r.NameText = new TextBlock { Text = name, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            r.Tag = new TextBlock { Text = "Bloqueado", FontSize = 10.5, Foreground = new SolidColorBrush(Theme.Rgb(0xFF, 0x6B, 0x6B)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), Visibility = Visibility.Collapsed };
            // o nome encolhe com "..." e a etiqueta continua visível logo depois dele
            var nameGrid = new Grid { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 6, 0), Background = Brushes.Transparent };
            nameGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            nameGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            nameGrid.Children.Add(r.NameText);
            Grid.SetColumn(r.Tag, 1);
            nameGrid.Children.Add(r.Tag);
            nameGrid.ToolTip = (path == "System" ? "Sistema do Windows" : path ?? name) + (r.Core ? " · Componente interno do Windows" : "");
            Grid.SetColumn(nameGrid, 1);
            g.Children.Add(nameGrid);

            r.DownText = NumCell(2);
            r.UpText = NumCell(3);
            g.Children.Add(r.DownText);
            g.Children.Add(r.UpText);

            r.Action = new Button { Style = (Style)FindResource("Pill"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(6, 0, 0, 0) };
            r.Action.Click += (s, e) => { e.Handled = true; OnNetAction(r); };
            Grid.SetColumn(r.Action, 4);
            g.Children.Add(r.Action);

            // aviso calmo para peças do Windows, aberto ali mesmo, embaixo da linha
            var confirm = new StackPanel { Margin = new Thickness(22, 4, 0, 4) };
            confirm.Children.Add(new TextBlock
            {
                Text = "Este é um componente interno do Windows. Cortar a internet dele pode atrapalhar recursos do sistema, como atualizações, a conexão ou a sincronização.",
                FontSize = 11.5, Foreground = Gray(0xBE), TextWrapping = TextWrapping.Wrap,
            });
            var btns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            var cancel = new Button { Content = "Cancelar", Style = (Style)FindResource("Pill"), Margin = new Thickness(0, 0, 6, 0) };
            var go = new Button { Content = "Cortar mesmo assim", Style = (Style)FindResource("Pill") };
            cancel.Click += (s, e) => { e.Handled = true; r.Confirm.Visibility = Visibility.Collapsed; };
            go.Click += (s, e) => { e.Handled = true; r.Confirm.Visibility = Visibility.Collapsed; DoBlock(r); };
            btns.Children.Add(cancel);
            btns.Children.Add(go);
            confirm.Children.Add(btns);
            r.Confirm = new Border { Child = confirm, Visibility = Visibility.Collapsed };

            var outer = new StackPanel();
            outer.Children.Add(g);
            outer.Children.Add(r.Confirm);
            r.Root = new Border { Child = outer, Padding = new Thickness(4, 3, 4, 3), CornerRadius = new CornerRadius(4) };
            SmoothHover(r.Root, 0x0B);

            _netByKey[key] = r;
            RefreshRowState(r);
            SetText(r.DownText, NetSpeed.Format(0));
            SetText(r.UpText, NetSpeed.Format(0));
            // entra na posição certa (cortados em cima), sem reordenar o resto
            bool blocked = NetBlocker.Find(path) != null;
            int idx = blocked ? 0 : _netRows.Children.Count;
            _netRows.Children.Insert(idx, r.Root);
            return r;
        }

        static TextBlock NumCell(int col)
        {
            var t = new TextBlock { FontSize = 12, Foreground = Gray(0xD0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 2, 0) };
            t.SetValue(System.Windows.Documents.Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);   // números de largura fixa: não tremem
            Grid.SetColumn(t, col);
            return t;
        }

        void RefreshRowState(NetRow r)
        {
            bool blocked = NetBlocker.Find(r.Path) != null;
            r.Tag.Visibility = blocked ? Visibility.Visible : Visibility.Collapsed;
            r.NameText.Foreground = blocked ? Gray(0x9C) : Gray(0xF2);
            r.Action.Style = (Style)FindResource(blocked ? "AccentPill" : "Pill");
            r.Action.Content = r.Busy ? "..." : blocked ? "Liberar" : "Cortar";
            r.Action.IsEnabled = !r.Busy && (blocked || r.Path != null);
            r.Action.ToolTip = blocked ? "Devolve a internet deste programa" : r.Path == null ? "O Windows não deixa ver onde este programa está, então não dá para cortar" : "Corta a internet só deste programa, pelo Firewall do Windows";
        }

        void OnNetAction(NetRow r)
        {
            if (r.Busy) return;
            var b = NetBlocker.Find(r.Path);
            if (b != null) { DoUnblock(r, b); return; }
            if (r.Core) { r.Confirm.Visibility = r.Confirm.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; return; }
            DoBlock(r);
        }

        async void DoBlock(NetRow r)
        {
            r.Busy = true; RefreshRowState(r); ShowNetMsg(null);
            string err = await NetBlocker.BlockAsync(r.Path, r.Name);
            r.Busy = false; RefreshRowState(r);
            if (err != null) ShowNetMsg(err);
            else SortNetRows();
        }

        async void DoUnblock(NetRow r, NetBlocker.Blocked b)
        {
            r.Busy = true; RefreshRowState(r); ShowNetMsg(null);
            string err = await NetBlocker.UnblockAsync(b);
            r.Busy = false; r.LastActive = DateTime.Now; RefreshRowState(r);
            if (err != null) ShowNetMsg(err);
            else SortNetRows();
        }

        void ShowNetMsg(string text)
        {
            if (_netMsg == null) return;
            _netMsg.Text = text ?? "";
            _netMsg.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        }

        // ícone do executável, lido fora da linha da tela e guardado
        static void LoadIcon(string path)
        {
            if (_iconCache.ContainsKey(path)) return;
            ImageSource src = null;
            try
            {
                using var ico = System.Drawing.Icon.ExtractAssociatedIcon(path);
                if (ico != null)
                {
                    var bs = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(16, 16));
                    bs.Freeze();
                    src = bs;
                }
            }
            catch { }
            _iconCache[path] = src;
        }
    }
}
