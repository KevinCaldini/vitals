using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace Vitals
{
    public abstract class Bindable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        protected void Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
        protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public sealed class StatVM : Bindable
    {
        static Brush Normal => Freeze(new SolidColorBrush(Theme.Rgb(0xF2, 0xF2, 0xF2)));
        static Brush Warm => Freeze(new SolidColorBrush(Theme.Rgb(0xFF, 0xB0, 0x4C)));
        static Brush Hot => Freeze(new SolidColorBrush(Theme.Rgb(0xFF, 0x6B, 0x6B)));

        string _label, _value; int _level;
        public string Label { get => _label; set => Set(ref _label, value); }
        public string Value { get => _value; set => Set(ref _value, value); }
        public int Level { get => _level; set { Set(ref _level, value); Raise(nameof(ValueBrush)); } }
        public Brush ValueBrush => _level >= 2 ? Hot : _level == 1 ? Warm : Normal;

        public void RefreshBrush() => Raise(nameof(ValueBrush));
        static Brush Freeze(Brush b) { b.Freeze(); return b; }
    }

    public sealed class ItemVM : Bindable
    {
        string _title, _model, _barLabel, _barValue, _icon; double _barPercent; bool _hasBar, _dragging, _canUp, _canDown;
        public bool IsDragging { get => _dragging; set => Set(ref _dragging, value); }
        public bool CanMoveUp { get => _canUp; set => Set(ref _canUp, value); }
        public bool CanMoveDown { get => _canDown; set => Set(ref _canDown, value); }
        public string Key { get; set; }
        public string Icon { get => _icon; set { Set(ref _icon, value); Raise(nameof(IconGeometry)); } }
        public Geometry IconGeometry => Icons.Get(_icon);
        public string Title { get => _title; set => Set(ref _title, value); }
        public string Model { get => _model; set => Set(ref _model, value); }
        public string BarLabel { get => _barLabel; set => Set(ref _barLabel, value); }
        public string BarValue { get => _barValue; set => Set(ref _barValue, value); }
        public double BarPercent { get => _barPercent; set => Set(ref _barPercent, value); }
        public bool HasBar { get => _hasBar; set { Set(ref _hasBar, value); Raise(nameof(BarVisibility)); } }
        public Visibility BarVisibility => _hasBar ? Visibility.Visible : Visibility.Collapsed;
        public ObservableCollection<StatVM> Stats { get; } = new ObservableCollection<StatVM>();
        /// <summary>Até 3 números, para o card quadrado da grade.</summary>
        public List<StatVM> TopStats => Stats.Take(3).ToList();
        List<char> _drives;
        public List<char> Drives { get => _drives; set { _drives = value; Raise(nameof(ExploreVisibility)); } }
        bool _hasDetail;
        public bool HasDetail { get => _hasDetail; set { Set(ref _hasDetail, value); Raise(nameof(ExploreVisibility)); } }
        public Visibility ExploreVisibility => (_drives != null && _drives.Count > 0) || _hasDetail ? Visibility.Visible : Visibility.Collapsed;
        // ícone do overlay (só Processador, Placa de vídeo e Memória RAM)
        public Visibility OverlayVisibility => Key == "cpu" || Key == "gpu" || Key == "ram" ? Visibility.Visible : Visibility.Collapsed;
        public bool OverlayOn => Overlay.IsOn(Key);
        public string OverlayTip => OverlayOn ? "Ocultar do overlay" : "Mostrar no overlay";
        public void RaiseOverlay() { Raise(nameof(OverlayOn)); Raise(nameof(OverlayTip)); Raise(nameof(OverlayVisibility)); }
        public string ExploreTip => _drives != null && _drives.Count > 0 ? "Ver o que está ocupando espaço" : Key == "ram" ? "Ver quem está usando a memória" : "Ver mais e ajustar";

        public void Apply(ItemData d)
        {
            Icon = d.Icon; Title = d.Title; Model = d.Model;
            if (d.Drives != null && (Drives == null || !d.Drives.SequenceEqual(Drives))) Drives = d.Drives;
            HasDetail = d.HasDetail;
            BarLabel = d.BarLabel; BarValue = d.BarValue;
            HasBar = d.BarPercent.HasValue;
            BarPercent = d.BarPercent ?? 0;
            if (Stats.Count != d.Stats.Count)
            {
                Stats.Clear();
                foreach (var s in d.Stats) Stats.Add(new StatVM());
                Raise(nameof(TopStats));
            }
            for (int i = 0; i < d.Stats.Count; i++)
            {
                Stats[i].Label = d.Stats[i].Label;
                Stats[i].Value = d.Stats[i].Value;
                Stats[i].Level = d.Stats[i].Level;
            }
        }
    }

    /// <summary>Mini card do rodapé: bolinha de estado, ícone do aparelho e bateria.</summary>
    public sealed class PeripheralVM : Bindable
    {
        string _name; int _percent; PeripheralKind _kind; bool _charging;
        public bool Charging { get => _charging; set { Set(ref _charging, value); Raise(nameof(Tooltip)); } }
        public string Address { get; set; }
        public DateTime LastSeen { get; set; } = DateTime.Now;
        public int Misses { get; set; }
        public string Name { get => _name; set { Set(ref _name, value); Raise(nameof(Tooltip)); } }
        public PeripheralKind Kind { get => _kind; set { Set(ref _kind, value); Raise(nameof(Glyph)); Raise(nameof(Tooltip)); } }
        public int Percent
        {
            get => _percent;
            set { Set(ref _percent, value); Raise(nameof(PercentText)); Raise(nameof(DotBrush)); Raise(nameof(Tooltip)); }
        }
        public string PercentText => _offline ? "—" : _percent + "%";

        // Estado da procura: "procurando" mostra a rodinha no lugar da porcentagem;
        // "desligado" aparece só depois que a procura terminou sem achar o aparelho.
        bool _searching, _offline;
        public bool Searching
        {
            get => _searching;
            set { Set(ref _searching, value); Raise(nameof(SpinnerVisibility)); Raise(nameof(ValueVisibility)); Raise(nameof(DotBrush)); Raise(nameof(Tooltip)); }
        }
        public bool Offline
        {
            get => _offline;
            set { Set(ref _offline, value); Raise(nameof(PercentText)); Raise(nameof(DotBrush)); Raise(nameof(Tooltip)); Raise(nameof(CardOpacity)); }
        }
        public bool IsPlaceholder { get; set; }   // "procurando aparelhos" quando ainda não se conhece nenhum
        public Visibility SpinnerVisibility => _searching ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ValueVisibility => _searching ? Visibility.Collapsed : Visibility.Visible;
        public double CardOpacity => _offline && !_searching ? 0.6 : 1;
        public string KindText => _kind switch
        {
            PeripheralKind.Mouse => "Mouse",
            PeripheralKind.Keyboard => "Teclado",
            PeripheralKind.Gamepad => "Controle",
            PeripheralKind.Headphone => "Fone",
            _ => "Aparelho sem fio",
        };
        public string Tooltip => IsPlaceholder ? "Procurando fones, mouses e teclados sem fio..."
            : _searching ? $"{_name}  ·  {KindText}  ·  procurando..."
            : _offline ? $"{_name}  ·  {KindText}  ·  desligado ou fora de alcance"
            : $"{_name}  ·  {KindText}  ·  {_percent}%" + (_charging ? " (carregando)" : "");
        public string Glyph => _kind switch
        {
            PeripheralKind.Mouse => "\uE962",
            PeripheralKind.Keyboard => "\uE765",
            PeripheralKind.Gamepad => "\uE7FC",
            PeripheralKind.Headphone => "\uE7F6",
            _ => "\uE772",   // aparelho genérico
        };
        // verde: 50% ou mais; amarelo: 20 a 49%; vermelho: abaixo de 20%
        public Brush DotBrush
        {
            get
            {
                var c = _searching || _offline ? Theme.Rgb(0x8C, 0x8C, 0x8C) : _percent >= 50 ? Theme.Rgb(0x6C, 0xCB, 0x5F) : _percent >= 20 ? Theme.Rgb(0xFF, 0xC8, 0x57) : Theme.Rgb(0xFF, 0x6B, 0x6B);
                var b = new SolidColorBrush(c); b.Freeze(); return b;
            }
        }
        public void RefreshBrush() => Raise(nameof(DotBrush));
    }

    public sealed class FlyoutVM : Bindable
    {
        public void RefreshTheme()
        {
            foreach (var it in Items) foreach (var st in it.Stats) st.RefreshBrush();
            foreach (var p in Peripherals) p.RefreshBrush();
        }

        public ObservableCollection<PeripheralVM> Peripherals { get; } = new ObservableCollection<PeripheralVM>();

        /// <summary>
        /// Atualiza os mini cards mantendo a ordem e sem recriar os que já existem.
        /// Um aparelho que some numa leitura não some do rodapé na hora: ele pode estar trocando
        /// do cabo para o sem fio, acordando ou o receptor reiniciando. Só sai depois de faltar
        /// em duas leituras seguidas e por mais de 1 minuto. O mesmo aparelho visto por outro
        /// caminho (cabo carregando x receptor) continua sendo o mesmo mini card.
        /// </summary>
        public void ApplyPeripherals(List<PeripheralInfo> list)
        {
            var now = DateTime.Now;
            // um por aparelho: se o mesmo nome/tipo veio duas vezes (cabo e receptor), fica o que está carregando
            var unique = new List<PeripheralInfo>();
            foreach (var p in list)
            {
                int dup = unique.FindIndex(u => u.Kind == p.Kind && string.Equals(u.Name, p.Name, StringComparison.OrdinalIgnoreCase));
                if (dup < 0) unique.Add(p);
                else if (p.Charging && !unique[dup].Charging) unique[dup] = p;
            }

            var matched = new HashSet<PeripheralVM>();
            var order = new List<PeripheralVM>();
            foreach (var info in unique)
            {
                var vm = Peripherals.FirstOrDefault(x => !matched.Contains(x) && x.Address == info.Address)
                      ?? Peripherals.FirstOrDefault(x => !matched.Contains(x) && x.Kind == info.Kind && string.Equals(x.Name, info.Name, StringComparison.OrdinalIgnoreCase));
                if (vm == null) vm = new PeripheralVM();
                matched.Add(vm);
                vm.Address = info.Address;
                vm.Name = info.Name; vm.Kind = info.Kind; vm.Percent = info.Percent; vm.Charging = info.Charging;
                vm.LastSeen = now; vm.Misses = 0;
                vm.Searching = false; vm.Offline = false;
                order.Add(vm);
            }
            // os que não vieram desta vez: ficam no mesmo lugar por um tempo
            foreach (var vm in Peripherals.ToList())
            {
                if (matched.Contains(vm)) continue;
                if (vm.IsPlaceholder) { Peripherals.Remove(vm); continue; }
                vm.Misses++;
                vm.Searching = false;
                vm.Offline = true;   // a procura terminou e ele não respondeu
                if (vm.Misses >= 2 && (now - vm.LastSeen).TotalSeconds > 60) { Peripherals.Remove(vm); continue; }
                int at = Peripherals.IndexOf(vm);
                order.Insert(Math.Min(at, order.Count), vm);
            }
            // aplica a ordem sem recriar os cards (sem piscar)
            for (int i = 0; i < order.Count; i++)
            {
                int at = Peripherals.IndexOf(order[i]);
                if (at < 0) Peripherals.Insert(i, order[i]);
                else if (at != i) Peripherals.Move(at, i);
            }
            while (Peripherals.Count > order.Count) Peripherals.RemoveAt(Peripherals.Count - 1);
        }

        /// <summary>
        /// Uma procura começou: os aparelhos sem notícia recente ganham a rodinha, e se o rodapé
        /// ainda está vazio aparece um mini card "procurando".
        /// </summary>
        public void BeginPeripheralSearch()
        {
            var now = DateTime.Now;
            foreach (var p in Peripherals)
                if (!p.IsPlaceholder && (p.Misses > 0 || p.Offline || (now - p.LastSeen).TotalSeconds > 45)) p.Searching = true;
            if (Peripherals.Count == 0)
                Peripherals.Add(new PeripheralVM { Address = "__procurando", IsPlaceholder = true, Name = "Procurando", Kind = PeripheralKind.Unknown, Searching = true });
        }

        /// <summary>A procura demorou demais ou falhou: nada fica girando para sempre.</summary>
        public void EndPeripheralSearch()
        {
            foreach (var p in Peripherals.ToList())
            {
                if (p.IsPlaceholder) { Peripherals.Remove(p); continue; }
                if (p.Searching) { p.Searching = false; p.Offline = true; }
            }
        }

        /// <summary>Quantos aparelhos o rodapé mostra (para saber se algum sumiu na última leitura).</summary>
        public int MissingPeripherals => Peripherals.Count(p => p.Misses > 0 && !p.IsPlaceholder);

        bool _loading = true, _edit; string _notice;
        List<string> _order = Settings.LoadOrder();
        public ObservableCollection<ItemVM> Items { get; } = new ObservableCollection<ItemVM>();
        public bool Loading { get => _loading; set { Set(ref _loading, value); Raise(nameof(LoadingVisibility)); } }
        public Visibility LoadingVisibility => _loading ? Visibility.Visible : Visibility.Collapsed;
        public string Notice { get => _notice; set { Set(ref _notice, value); Raise(nameof(NoticeVisibility)); } }
        public Visibility NoticeVisibility => string.IsNullOrEmpty(_notice) || _edit ? Visibility.Collapsed : Visibility.Visible;

        public bool EditMode
        {
            get => _edit;
            set
            {
                Set(ref _edit, value);
                Raise(nameof(EditVisibility)); Raise(nameof(HeaderText)); Raise(nameof(GearVisibility)); Raise(nameof(EditIcon)); Raise(nameof(EditTooltip)); Raise(nameof(NoticeVisibility));
                if (!value) foreach (var i in Items) i.IsDragging = false;
            }
        }
        public Visibility EditVisibility => _edit ? Visibility.Visible : Visibility.Collapsed;

        // páginas do painel: "main" (cards), "settings" (engrenagem), "notes" (notas de atualização)
        string _page = "main";
        /// <summary>Antes de trocar de tela (de, para): a janela tira uma foto da tela atual para a transição.</summary>
        public event Action<string, string> PageChanging;
        public string Page
        {
            get => _page;
            set
            {
                if (value != _page) PageChanging?.Invoke(_page, value);
                Set(ref _page, value);
                foreach (var n in new[] { nameof(MainVisibility), nameof(SettingsVisibility), nameof(NotesVisibility), nameof(DiagVisibility), nameof(StartupVisibility), nameof(SpaceVisibility), nameof(DetailVisibility), nameof(NetTabsVisibility), nameof(BackVisibility), nameof(GearVisibility), nameof(HeaderText) }) Raise(n);
            }
        }
        static Visibility V(bool b) => b ? Visibility.Visible : Visibility.Collapsed;
        public Visibility MainVisibility => V(_page == "main");
        public Visibility SettingsVisibility => V(_page == "settings");
        public Visibility NotesVisibility => V(_page == "notes");
        public Visibility DiagVisibility => V(_page == "diag");
        public Visibility StartupVisibility => V(_page == "startup");
        public Visibility SpaceVisibility => V(_page == "space");
        public string SpaceTitle { get; set; } = "Espaço no disco";
        public Visibility DetailVisibility => V(_page == "detail");
        public string DetailTitle { get; set; } = "";
        public string DetailKind { get; set; } = "";
        public Visibility NetTabsVisibility => V(_page == "detail" && DetailKind == "net");
        public Visibility BackVisibility => V(_page != "main");
        public Visibility GearVisibility => V(_page == "main" && !_edit);

        public string HeaderText => _page == "settings" ? "Configurações" : _page == "notes" ? "Notas de atualização" : _page == "diag" ? "Por que o PC está lento?" : _page == "startup" ? "Abrem com o Windows" : _page == "space" ? SpaceTitle : _page == "detail" ? DetailTitle : _edit ? "Organizar cards" : "Desempenho";
        public Geometry EditIcon => Icons.Get(_edit ? "check" : "pencil");
        public string EditTooltip => _edit ? "Concluir" : "Editar a posição dos cards";

        string _netDown = "0 KB/s", _netUp = "0 KB/s";
        public string NetDown { get => _netDown; set => Set(ref _netDown, value); }
        bool _netOffline;
        public bool NetOffline { get => _netOffline; set { Set(ref _netOffline, value); Raise(nameof(NetAlertVisibility)); Raise(nameof(NetTip)); } }
        public Visibility NetAlertVisibility => _netOffline ? Visibility.Visible : Visibility.Collapsed;
        public string NetTip => _netOffline ? "Sem internet. Clique para ver o que aconteceu" : "Internet agora. Clique para ver os detalhes";
        public string NetUp { get => _netUp; set => Set(ref _netUp, value); }

        public void Apply(Snapshot s)
        {
            Loading = false;
            NetDown = NetSpeed.Format(s.NetDown);
            NetUp = NetSpeed.Format(s.NetUp);
            Notice = s.Notice;
            var data = Sort(s.Items);
            var keys = data.Select(i => i.Key).ToList();
            if (!keys.SequenceEqual(Items.Select(i => i.Key)))
            {
                Items.Clear();
                foreach (var d in data) { var vm = new ItemVM { Key = d.Key }; vm.Apply(d); Items.Add(vm); }
                RefreshMoveFlags();
                return;
            }
            for (int i = 0; i < data.Count; i++) Items[i].Apply(data[i]);
        }

        List<ItemData> Sort(List<ItemData> items)
        {
            int Rank(ItemData d)
            {
                int i = _order.IndexOf(d.Key);
                if (i < 0 && d.Key == "energy") return -1;   // card novo: aparece no topo
                return i >= 0 ? i : 1000 + items.IndexOf(d);
            }
            return items.OrderBy(Rank).ToList();
        }

        public void Move(int from, int to)
        {
            if (from == to || from < 0 || to < 0 || from >= Items.Count || to >= Items.Count) return;
            Items.Move(from, to);
            // guarda a ordem inteira (inclui itens que não estão na tela agora, no fim)
            var now = Items.Select(i => i.Key).ToList();
            foreach (var k in _order) if (!now.Contains(k)) now.Add(k);
            _order = now;
            RefreshMoveFlags();
        }

        public void SaveOrder() => Settings.SaveOrder(_order.Count > 0 ? _order : Items.Select(i => i.Key).ToList());

        void RefreshMoveFlags()
        {
            for (int i = 0; i < Items.Count; i++)
            {
                Items[i].CanMoveUp = i > 0;
                Items[i].CanMoveDown = i < Items.Count - 1;
            }
        }
    }

    public static class Icons
    {
        static readonly Dictionary<string, Geometry> Cache = new Dictionary<string, Geometry>();
        static readonly Dictionary<string, string> Data = new Dictionary<string, string>
        {
            ["cpu"] = "M6,4 H14 A2,2 0 0 1 16,6 V14 A2,2 0 0 1 14,16 H6 A2,2 0 0 1 4,14 V6 A2,2 0 0 1 6,4 Z M8,8 H12 V12 H8 Z M7.5,1.5 V4 M10,1.5 V4 M12.5,1.5 V4 M7.5,16 V18.5 M10,16 V18.5 M12.5,16 V18.5 M1.5,7.5 H4 M1.5,10 H4 M1.5,12.5 H4 M16,7.5 H18.5 M16,10 H18.5 M16,12.5 H18.5",
            ["ram"] = "M2,5.5 H18 V13 H2 Z M4.5,8 H7 V10.5 H4.5 Z M8.75,8 H11.25 V10.5 H8.75 Z M13,8 H15.5 V10.5 H13 Z M4,13 V15.5 M7,13 V15.5 M10,13 V15.5 M13,13 V15.5 M16,13 V15.5",
            ["gpu"] = "M1.5,4 H3 V16.5 M3,5.5 H18.5 V14.5 H3 M10.5,10 m-3,0 a3,3 0 1 0 6,0 a3,3 0 1 0 -6,0 M5.5,14.5 V17 H10 V14.5 M15.5,8 V12",
            ["nvme"] = "M1.5,7 H18.5 V13 H1.5 Z M4,9 H8.5 V11 H4 Z M10.5,9 H13 V11 H10.5 Z M16,8.5 V11.5",
            ["ssd"] = "M5,2.5 H15 A1.5,1.5 0 0 1 16.5,4 V16 A1.5,1.5 0 0 1 15,17.5 H5 A1.5,1.5 0 0 1 3.5,16 V4 A1.5,1.5 0 0 1 5,2.5 Z M7,6 H13 M7,14.5 H9.5",
            ["hdd"] = "M5,2.5 H15 A1.5,1.5 0 0 1 16.5,4 V16 A1.5,1.5 0 0 1 15,17.5 H5 A1.5,1.5 0 0 1 3.5,16 V4 A1.5,1.5 0 0 1 5,2.5 Z M10,8.5 m-4,0 a4,4 0 1 0 8,0 a4,4 0 1 0 -8,0 M10,8.5 L12.8,13.8 M6.5,15 H7.5",
            ["board"] = "M3,3 H17 V17 H3 Z M5.5,5.5 H10 V10 H5.5 Z M12.5,5.5 H14.5 V12 H12.5 Z M5.5,12.5 H10 M5.5,14.5 H10 M12.5,14.5 H14.5",
            ["battery"] = "M2.5,6 H15.5 A1,1 0 0 1 16.5,7 V13 A1,1 0 0 1 15.5,14 H2.5 A1,1 0 0 1 1.5,13 V7 A1,1 0 0 1 2.5,6 Z M16.5,8.5 H18 V11.5 H16.5 M4,8.5 H10 V11.5 H4 Z",
            ["net"] = "M10,2.5 A7.5,7.5 0 1 0 10,17.5 A7.5,7.5 0 1 0 10,2.5 Z M2.5,10 H17.5 M10,2.5 C7.5,5 7.5,15 10,17.5 M10,2.5 C12.5,5 12.5,15 10,17.5",
            ["pencil"] = "M13.2,3.3 A1.8,1.8 0 0 1 15.8,3.3 L16.7,4.2 A1.8,1.8 0 0 1 16.7,6.8 L7,16.5 L3,17 L3.5,13 Z M11.5,5 L15,8.5",
            ["check"] = "M3.5,10.5 L8,15 L16.5,5.5",
            ["bolt"] = "M11.2,1.8 L4.2,11.2 H9.6 L8.6,18.2 L15.8,8.6 H10.4 Z",
            ["gauge"] = "M4.2,15.3 A7.5,7.5 0 1 1 15.8,15.3 M10,11.5 L13.2,7.2",
        };

        public static Geometry Get(string key)
        {
            if (key == null || !Data.ContainsKey(key)) key = "ssd";
            if (!Cache.TryGetValue(key, out var g))
            {
                g = Geometry.Parse(Data[key]);
                g.Freeze();
                Cache[key] = g;
            }
            return g;
        }
    }
}
