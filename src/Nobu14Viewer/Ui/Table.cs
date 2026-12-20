using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace Nobu14Viewer.Ui
{
    /// <summary>Need = 专长条件的一维「已有/需要」+ 进度条（T 形如 "9/15"，空 = 不要求）。</summary>
    /// <summary>Lineup = 配队页行内「当前 / 目标 / 候补」三段按钮（高亮看 Row.Role：lu-c / lu-t / lu-ct / lu-b）。</summary>
    /// <summary>Squad = 配队名，颜色看 Row.K（current 金 / bench 蓝 / target 灰）。</summary>
    /// <summary>Trainee = 武将名 + 下面一条培养进度细条（看 Row.Prog / ProgTip）。</summary>
    /// <summary>Pick = 一个文字按钮（文字 = 单元格，亮 = Row.Role "pick-on"，悬停 = Row.ProgTip），点 → PickClicked。</summary>
    public enum CellKind { Text, Name, Stat, Mark, Role, Action, Cond, Num, Muted, Status, Rank, Need, Lineup, Squad, Trainee, Pick }

    /// <summary>列定义。</summary>
    public sealed class Col
    {
        public string Key, Title;
        public double Width = 100;
        public TextAlignment Align = TextAlignment.Center;
        public CellKind Kind = CellKind.Text;
        public bool Sortable = true, Filterable = true;
        /// <summary>数字列：排序按数值（单元格文字仍用于筛选/复制）。</summary>
        public bool Numeric;
        /// <summary>占满剩余宽度（说明类长文字列）。Width 作为最小宽度。</summary>
        public bool Fill;
        /// <summary>自定义排序键（返回 long 或 string）。</summary>
        public Func<string, object> SortKey;

        public Col(string key, string title, double width, CellKind kind = CellKind.Text, TextAlignment align = TextAlignment.Center)
        { Key = key; Title = title; Width = width; Kind = kind; Align = align; }
    }

    /// <summary>一行数据。T = 每列显示文字（同时用于筛选与复制）。</summary>
    public sealed class Row : INotifyPropertyChanged
    {
        public string Id;
        public string[] T { get; set; }
        /// <summary>四维格的成长小字（与 T 对齐，可为 null）。</summary>
        public string[] G { get; set; }
        /// <summary>每格的配色类别（与 T 对齐，可为 null）：CellKind.Squad 用它区分 当前 / 候补 / 目标。</summary>
        public string[] K { get; set; }
        /// <summary>培养进度 0..1（名字下面的细条，CellKind.Trainee）；小于 0 = 没有培养目标，不画。ProgTip = 悬停说明。</summary>
        public double Prog { get; set; } = -1;
        public string ProgTip { get; set; }
        public object Tag;
        public string Section { get; set; }
        public bool IsSection => Section != null;
        public bool HasMark { get; set; }
        public string AutomationName => IsSection ? Section : (T != null && T.Length > 0 ? T[0] : "");

        bool _marked;
        public bool Marked { get => _marked; set { if (_marked != value) { _marked = value; On(nameof(Marked)); } } }
        string _role;
        public string Role { get => _role; set { if (_role != value) { _role = value; On(nameof(Role)); } } }
        string _style;
        public string Style { get => _style; set { if (_style != value) { _style = value; On(nameof(Style)); On(nameof(HasRoleStyle)); } } }
        public bool HasRoleStyle => _style == "front" || _style == "rear";

        public event PropertyChangedEventHandler PropertyChanged;
        void On(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
        public void NotifyCells() => On("T");

        public static Row Sec(string id, string title) => new Row { Id = id, Section = title, T = new string[0] };
    }

    /// <summary>表头内容（标题 + 排序徽标 + 筛选状态）。</summary>
    public sealed class HeaderVm : INotifyPropertyChanged
    {
        public Col Col;
        public string Title => Col.Title;
        public TextAlignment Align => Col.Align;
        public HorizontalAlignment HAlign => Col.Align == TextAlignment.Left ? HorizontalAlignment.Left : Col.Align == TextAlignment.Right ? HorizontalAlignment.Right : HorizontalAlignment.Center;
        public bool CanFilter => Col.Filterable;
        /// <summary>表头悬停提示：完整标题 + 操作方式。</summary>
        public string Tip => Col.Title + (Col.Sortable ? "\n左键：排序（降→升→取消）" : "") + (Col.Filterable ? "\n右键：筛选" + (_filtered ? "（已筛选）" : "") : "");
        string _badge = ""; bool _filtered;
        public string Badge { get => _badge; set { if (_badge != value) { _badge = value; On(nameof(Badge)); } } }
        public bool Filtered { get => _filtered; set { if (_filtered != value) { _filtered = value; On(nameof(Filtered)); On(nameof(Tip)); } } }
        public event PropertyChangedEventHandler PropertyChanged;
        void On(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
    }

    /// <summary>
    /// 通用数据表：虚拟化 ListView + 三态多列排序 + 列筛选 + 分段标题行 + 固定分组 + 选择恢复。
    /// 交互语义逐条对应旧版 SortableTree（见 docs/11-前端重构交接.md §4）。
    /// </summary>
    public sealed class Table : Border
    {
        public readonly ListView List = new ListView();
        readonly GridView _view = new GridView();
        readonly TextBlock _empty = new TextBlock();
        public readonly List<Col> Cols;
        readonly Dictionary<string, HeaderVm> _heads = new Dictionary<string, HeaderVm>();
        List<Row> _rows = new List<Row>();
        List<Row> _shown = new List<Row>();

        public List<(string col, bool desc)> SortStack = new List<(string, bool)>();
        public Dictionary<string, HashSet<string>> Filters = new Dictionary<string, HashSet<string>>();

        /// <summary>列筛选弹窗的「全部」值域（全量）；null 时用当前行的值。</summary>
        public Func<string, List<string>> Universe;
        /// <summary>固定分组（部署城池表：前线 0 / 未标 1 / 后方 2）。</summary>
        public Func<Row, int> GroupKey;
        /// <summary>重填时保持滚动位置（已标记列表）。</summary>
        public bool KeepScroll;
        /// <summary>按住左键拖过行即切换选中（配队列表 / 部署城池表）。</summary>
        public bool DragSelect;

        public event Action<Row> Activated;

        /// <summary>双击分段标题行（如部署页的配队标题）。</summary>

        public event Action<Row> SectionActivated;
        /// <summary>单击分段标题行（如配队页的折叠 / 展开）。</summary>
        public event Action<Row> SectionClicked;
        /// <summary>每次 Apply（排序 / 筛选 / 换行）之后。</summary>
        public event Action Applied;
        /// <summary>订阅后 Enter 走这里（配队 / 部署成员：双击 = 移除，Enter = 看详情）。</summary>
        public event Action<Row> EnterPressed;
        public event Action<Row> SelectionChanged;
        public event Action<Row> MarkClicked;
        public event Action<Row, string> RoleClicked;
        /// <summary>行内「当前 / 目标 / 候补」按钮：(行, current|target|bench)。</summary>
        public event Action<Row, string> LineupClicked;
        /// <summary>CellKind.Pick 按钮。</summary>
        public event Action<Row> PickClicked;
        public event Action<Row> Hover;
        public event Action<Row, Col> CellClicked;
        public event Action<string> Status;


        string _emptyText = "";
        public string EmptyText { get => _emptyText; set { _emptyText = value ?? ""; _empty.Text = _emptyText; } }

        /// <summary>
        /// 固定显示 N 行的高度（多了滚动，少了留白）。固定而不是「最多 N 行」：
        /// 加减成员、切换选中时表格高度不变，下面的内容不会跟着上下跳。
        /// </summary>
        /// <summary>
        /// 整表展开（详情页用）：表格高度随行数变化、表内不滚动，所有行一次列全，由外层页面整体滚动。
        /// 滚轮转交给外层；排序 / 筛选后不再把选中行滚进视野（否则整页会跟着跳）。
        /// </summary>
        public bool FitAll
        {
            get => _fitAll;
            set
            {
                _fitAll = value;
                if (!value) return;
                // 不按「行高 × 行数」去算高度（算差一点表内就又能滚，出现两条滚动条）：
                // 关掉表内竖向滚动，让外层页面给的无限高度把表格按内容自然撑开。
                ScrollViewer.SetVerticalScrollBarVisibility(List, ScrollBarVisibility.Disabled);
                void NoInnerScroll() { if (FindScroll() is ScrollViewer sv) sv.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled; }
                if (List.IsLoaded) NoInnerScroll(); else List.Loaded += (s, e) => NoInnerScroll();
                List.Height = double.NaN;
                List.MinHeight = 36 + 32 * 3 + 13;   // 空表时也放得下提示文字
                List.VerticalAlignment = VerticalAlignment.Top;
                VerticalAlignment = VerticalAlignment.Top;
            }
        }
        bool _fitAll;

        public int MaxRows
        {
            set
            {
                List.Height = 36 + 32 * value + 1 + 12;   // 12 = 横向滚动条一行
                List.VerticalAlignment = VerticalAlignment.Top;
                VerticalAlignment = VerticalAlignment.Top;
            }
        }

        public Table(IEnumerable<Col> cols)
        {
            Cols = cols.ToList();
            Background = (Brush)Application.Current.FindResource("Bg2");
            BorderBrush = (Brush)Application.Current.FindResource("Line");
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(10);
            SnapsToDevicePixels = true;
            ClipToBounds = true;

            List.Style = (Style)Application.Current.FindResource("Table");
            _view.ColumnHeaderContainerStyle = (Style)Application.Current.FindResource("TableHeader");
            _view.ColumnHeaderTemplate = HeaderTemplate;
            _view.AllowsColumnReorder = false;
            foreach (var c in Cols)
            {
                var vm = new HeaderVm { Col = c };
                _heads[c.Key] = vm;
                var gc = new GridViewColumn { Header = vm, Width = c.Width, CellTemplate = CellTemplate(c, Cols.IndexOf(c)) };
                DependencyPropertyDescriptor.FromProperty(GridViewColumn.WidthProperty, typeof(GridViewColumn))
                    .AddValueChanged(gc, (s, e) => { if (gc.Width < 50) gc.Width = 50; else if (!c.Fill) FitFill(); });
                _view.Columns.Add(gc);
            }
            List.View = _view;
            List.SizeChanged += (s, e) => FitFill();

            // 行容器样式：加上双击事件（只在数据行上触发，表头双击永远不会进详情）
            var rowStyle = new Style(typeof(ListViewItem), (Style)Application.Current.FindResource("TableRow"));
            rowStyle.Setters.Add(new EventSetter(Control.MouseDoubleClickEvent, new MouseButtonEventHandler(OnRowDouble)));
            List.ItemContainerStyle = rowStyle;

            List.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnClick));
            List.AddHandler(UIElement.PreviewMouseRightButtonUpEvent, new MouseButtonEventHandler(OnRightUp), true);
            List.SelectionChanged += (s, e) =>
            {
                if (List.SelectedItem is Row r && r.IsSection) { List.SelectedItem = null; return; }
                SelectionChanged?.Invoke(List.SelectedItem as Row);
            };
            List.PreviewKeyDown += OnKey;
            List.PreviewMouseWheel += (s, e) =>
            {
                if (!_fitAll) return;
                e.Handled = true;
                (VisualTreeHelper.GetParent(this) as UIElement)?.RaiseEvent(
                    new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = this });
            };
            List.PreviewMouseMove += OnMouseMove;
            List.MouseLeave += (s, e) => { _hoverRow = null; Hover?.Invoke(null); };
            List.PreviewMouseLeftButtonUp += OnLeftUp;
            List.PreviewMouseLeftButtonDown += OnSectionDown;

            _empty.Foreground = (Brush)Application.Current.FindResource("Muted");
            _empty.FontSize = 13;
            _empty.FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
            _empty.HorizontalAlignment = HorizontalAlignment.Center;
            _empty.VerticalAlignment = VerticalAlignment.Center;
            _empty.Margin = new Thickness(0, 36, 0, 0);
            _empty.IsHitTestVisible = false;
            _empty.Visibility = Visibility.Collapsed;

            var g = new Grid();
            g.Children.Add(List);
            g.Children.Add(_empty);
            Child = g;
            UpdateHeaders();
        }

        bool _fitting;
        void FitFill()
        {
            if (_fitting || _follower || List.ActualWidth <= 0) return;
            int fi = Cols.FindIndex(c => c.Fill);
            if (fi < 0) return;
            _fitting = true;
            double others = 0;
            for (int i = 0; i < _view.Columns.Count; i++) if (i != fi) others += _view.Columns[i].ActualWidth > 0 ? _view.Columns[i].ActualWidth : _view.Columns[i].Width;
            double w = Math.Max(Cols[fi].Width, List.ActualWidth - others - 6);
            if (Math.Abs(_view.Columns[fi].Width - w) > 0.5) _view.Columns[fi].Width = w;
            _fitting = false;
        }

        // ========================= 模板 =========================
        static DataTemplate _headerTemplate;
        static DataTemplate HeaderTemplate => _headerTemplate ?? (_headerTemplate = Xaml<DataTemplate>(@"
<DataTemplate>
  <Grid Background='Transparent' Height='35' ToolTip='{Binding Tip}'>
    <!-- DockPanel 而不是横向 StackPanel：标题放不下时在末尾省略，而不是居中溢出、两头被裁（「标记」→「际记」）。
         表头上没有可点的筛选按钮（太容易误触）：左键只排序，右键才筛选；已筛选的列在标题后挂一个不可点的小漏斗。 -->
    <DockPanel HorizontalAlignment='{Binding HAlign}' VerticalAlignment='Center' Margin='8,0,8,0' LastChildFill='True'>
      <Path x:Name='f' DockPanel.Dock='Right' Data='M1,2 L13,2 8.2,7.6 8.2,12 5.8,10.6 5.8,7.6 Z' Fill='{StaticResource Gold}'
            Width='10' Height='10' Stretch='Uniform' Margin='4,1,0,0' VerticalAlignment='Center' IsHitTestVisible='False' Visibility='Collapsed'/>
      <TextBlock DockPanel.Dock='Right' Text='{Binding Badge}' FontSize='11' Margin='3,1,0,0' VerticalAlignment='Center'/>
      <TextBlock Text='{Binding Title}' TextTrimming='CharacterEllipsis'/>
    </DockPanel>
  </Grid>
  <DataTemplate.Triggers>
    <DataTrigger Binding='{Binding Filtered}' Value='True'>
      <Setter TargetName='f' Property='Visibility' Value='Visible'/>
    </DataTrigger>
  </DataTemplate.Triggers>
</DataTemplate>"));

        static readonly Dictionary<string, DataTemplate> _cellCache = new Dictionary<string, DataTemplate>();

        static DataTemplate CellTemplate(Col c, int i)
        {
            string align = c.Align == TextAlignment.Left ? "Left" : c.Align == TextAlignment.Right ? "Right" : "Center";
            string key = c.Kind + "|" + i + "|" + align;
            if (_cellCache.TryGetValue(key, out var t)) return t;
            string p = "T[" + i + "]";
            string body;
            switch (c.Kind)
            {
                case CellKind.Stat:
                    body = $@"<StackPanel Orientation='Horizontal' HorizontalAlignment='Center' Visibility='{{Binding {p}, Converter={{StaticResource NonEmptyVis}}}}'>
  <TextBlock Text='{{Binding {p}}}' Width='28' TextAlignment='Right' VerticalAlignment='Center' Foreground='{{Binding {p}, Converter={{StaticResource StatBrush}}}}'
             FontWeight='{{Binding {p}, Converter={{StaticResource StatWeight}}}}'/>
  <TextBlock Text='{{Binding G[{i}]}}' Width='24' Margin='3,2,0,0' FontSize='11' FontFamily='{{StaticResource UiFont}}' VerticalAlignment='Center'
             Foreground='{{Binding G[{i}], Converter={{StaticResource GrowFg}}}}'/>
</StackPanel>";
                    break;
                case CellKind.Rank:
                    body = $@"<Border Width='24' Height='20' CornerRadius='4' HorizontalAlignment='Center' VerticalAlignment='Center'
          Visibility='{{Binding {p}, Converter={{StaticResource NonEmptyVis}}}}' Background='{{Binding {p}, Converter={{StaticResource RankBg}}}}'>
    <TextBlock Text='{{Binding {p}}}' FontFamily='{{StaticResource UiFont}}' FontSize='12.5' FontWeight='SemiBold' HorizontalAlignment='Center' VerticalAlignment='Center'
               Foreground='{{Binding {p}, Converter={{StaticResource RankFg}}}}'/>
</Border>";
                    break;
                case CellKind.Need:
                    body = $@"<StackPanel Width='56' HorizontalAlignment='Center' VerticalAlignment='Center' Visibility='{{Binding {p}, Converter={{StaticResource NonEmptyVis}}}}'>
  <TextBlock Text='{{Binding {p}}}' FontFamily='{{StaticResource UiFont}}' FontSize='13' TextAlignment='Center'
             Foreground='{{Binding {p}, Converter={{StaticResource NeedFg}}}}'/>
  <Border Height='3' CornerRadius='1.5' Margin='4,2,4,0' Background='{{StaticResource BarTrack}}'>
    <Border CornerRadius='1.5' HorizontalAlignment='Left' Width='{{Binding {p}, Converter={{StaticResource NeedW}}, ConverterParameter=48}}'
            Background='{{Binding {p}, Converter={{StaticResource NeedBar}}}}'/>
  </Border>
</StackPanel>";
                    break;
                case CellKind.Mark:
                    body = @"<Button Style='{StaticResource MarkBtn}' HorizontalAlignment='Center' Visibility='{Binding HasMark, Converter={StaticResource BoolVis}}'/>";
                    break;
                case CellKind.Role:
                    body = @"<Border Background='#18181D' BorderBrush='{StaticResource BorderB}' BorderThickness='1' CornerRadius='7' Padding='2' HorizontalAlignment='Center'>
  <StackPanel Orientation='Horizontal'>
    <Button Style='{StaticResource Seg.Front}'/>
    <Button Style='{StaticResource Seg.None}' Margin='2,0'/>
    <Button Style='{StaticResource Seg.Rear}'/>
  </StackPanel>
</Border>";
                    break;
                case CellKind.Pick:
                    body = $@"<Button Style='{{StaticResource PickBtn}}' Content='{{Binding {p}}}' ToolTip='{{Binding ProgTip}}' HorizontalAlignment='Center'/>";
                    break;
                case CellKind.Trainee:
                    body = $@"<Grid ToolTip='{{Binding ProgTip}}' Background='Transparent'>
  <TextBlock Style='{{StaticResource CellText}}' Text='{{Binding {p}}}' TextAlignment='{align}' FontWeight='SemiBold'/>
  <Border HorizontalAlignment='Left' VerticalAlignment='Bottom' Margin='0,0,0,-5' Width='44' Height='3' CornerRadius='1.5' Background='#33FFFFFF'
          Visibility='{{Binding Prog, Converter={{StaticResource ProgVis}}}}'>
    <Border HorizontalAlignment='Left' CornerRadius='1.5' Width='{{Binding Prog, Converter={{StaticResource ProgW}}}}' Background='{{Binding Prog, Converter={{StaticResource ProgBar}}}}'/>
  </Border>
</Grid>";
                    break;
                case CellKind.Squad:
                    body = $@"<TextBlock Style='{{StaticResource CellText}}' Text='{{Binding {p}}}' TextAlignment='{align}' FontFamily='{{StaticResource UiFont}}' FontSize='13.5'
  Foreground='{{Binding K[{i}], Converter={{StaticResource SquadFg}}}}'/>";
                    break;
                case CellKind.Lineup:
                    body = @"<Border Background='#18181D' BorderBrush='{StaticResource BorderB}' BorderThickness='1' CornerRadius='7' Padding='2' HorizontalAlignment='Center'>
  <StackPanel Orientation='Horizontal'>
    <Button Style='{StaticResource Lu.Cur}'/>
    <Button Style='{StaticResource Lu.Tgt}' Margin='2,0'/>
    <Button Style='{StaticResource Lu.Bench}'/>
  </StackPanel>
</Border>";
                    break;
                case CellKind.Action:
                    body = $@"<Grid>
  <Border Style='{{StaticResource ActionPill}}' Visibility='{{Binding {p}, Converter={{StaticResource ActionVis}}}}'
          Background='{{Binding {p}, Converter={{StaticResource ActionBg}}}}' TextElement.Foreground='{{Binding {p}, Converter={{StaticResource ActionFg}}}}'>
    <TextBlock Text='{{Binding {p}}}' FontFamily='{{StaticResource UiFont}}' FontSize='13' TextTrimming='CharacterEllipsis'/>
  </Border>
  <TextBlock Text='—' Foreground='{{StaticResource Dim}}' HorizontalAlignment='Left' Margin='8,0,0,0'
             Visibility='{{Binding {p}, Converter={{StaticResource ActionVis}}, ConverterParameter=invert}}'/>
</Grid>";
                    break;
                case CellKind.Status:
                    body = $@"<Border CornerRadius='5' Padding='8,1,8,2' HorizontalAlignment='Center' VerticalAlignment='Center'
          Visibility='{{Binding {p}, Converter={{StaticResource NonEmptyVis}}}}'
          Background='{{Binding {p}, Converter={{StaticResource StatusBg}}}}'>
    <TextBlock Text='{{Binding {p}}}' FontFamily='{{StaticResource UiFont}}' FontSize='13' Foreground='{{Binding {p}, Converter={{StaticResource StatusFg}}}}' TextTrimming='CharacterEllipsis'/>
</Border>";
                    break;
                case CellKind.Cond:
                    body = $@"<TextBlock Style='{{StaticResource CellText}}' Text='{{Binding {p}}}' TextAlignment='{align}' Foreground='{{StaticResource CondFg}}'
  FontFamily='{{StaticResource UiFont}}' FontSize='13.5'/>";
                    break;
                case CellKind.Muted:
                    body = $@"<TextBlock Style='{{StaticResource CellText}}' Text='{{Binding {p}}}' TextAlignment='{align}' Foreground='{{StaticResource Muted}}'
  FontFamily='{{StaticResource UiFont}}' FontSize='13.5'/>";
                    break;
                case CellKind.Name:
                    body = $@"<TextBlock Style='{{StaticResource CellText}}' Text='{{Binding {p}}}' TextAlignment='{align}' FontWeight='SemiBold'/>";
                    break;
                default:
                    body = $@"<TextBlock Style='{{StaticResource CellText}}' Text='{{Binding {p}}}' TextAlignment='{align}'/>";
                    break;
            }
            t = Xaml<DataTemplate>("<DataTemplate>" + body + "</DataTemplate>");
            _cellCache[key] = t;
            return t;
        }

        static T Xaml<T>(string s)
        {
            // 直接从字符串读（XamlReader.Parse 带 ParserContext 时会按本地代码页转码，中文会坏）
            s = System.Text.RegularExpressions.Regex.Replace(s.TrimStart(), @"^<([\w.]+)", "<$1 xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"");
            using (var r = System.Xml.XmlReader.Create(new System.IO.StringReader(s)))
                return (T)XamlReader.Load(r);
        }

        // ========================= 数据 =========================
        public IReadOnlyList<Row> Rows => _rows;
        public IReadOnlyList<Row> Shown => _shown;
        public Row Selected => List.SelectedItem as Row;

        public void SetRows(IEnumerable<Row> rows)
        {
            _rows = rows.ToList();
            Apply();
        }

        int ColIndex(string key) => Cols.FindIndex(c => c.Key == key);

        /// <summary>先筛选、再排序（含分段时只在段内排）、最后做固定分组；渲染后按 Id 恢复选中。</summary>
        public void Apply()
        {
            var selId = Selected?.Id;
            ScrollViewer sv = KeepScroll ? FindScroll() : null;
            double top = sv?.VerticalOffset ?? 0;

            IEnumerable<Row> rows = _rows;
            if (Filters.Count > 0)
            {
                var conds = Filters.Select(kv => (ColIndex(kv.Key), kv.Value)).Where(x => x.Item1 >= 0).ToList();
                rows = rows.Where(r => r.IsSection || conds.All(cd => cd.Value.Contains(Cell(r, cd.Item1))));
            }
            var list = rows.ToList();
            if (SortStack.Count > 0)
            {
                if (list.Any(r => r.IsSection))
                {
                    var outp = new List<Row>(list.Count);
                    var buf = new List<Row>();
                    foreach (var r in list)
                    {
                        if (r.IsSection) { outp.AddRange(Sorted(buf)); buf.Clear(); outp.Add(r); }
                        else buf.Add(r);
                    }
                    outp.AddRange(Sorted(buf));
                    list = outp;
                }
                else list = Sorted(list);
            }
            if (GroupKey != null && !list.Any(r => r.IsSection))
                list = list.Select((r, i) => (r, i)).OrderBy(x => GroupKey(x.r)).ThenBy(x => x.i).Select(x => x.r).ToList();

            _shown = list;
            List.ItemsSource = list;
            bool filteredOut = list.Count == 0 && _rows.Count > 0 && Filters.Count > 0;
            _empty.Text = filteredOut ? "没有符合筛选条件的行\n右键表头修改筛选" : _emptyText;
            _empty.TextAlignment = TextAlignment.Center;
            _empty.Visibility = list.Count == 0 && !string.IsNullOrEmpty(_empty.Text) ? Visibility.Visible : Visibility.Collapsed;
            UpdateHeaders();

            if (selId != null)
            {
                var keep = list.FirstOrDefault(r => r.Id == selId && !r.IsSection);
                if (keep != null)
                {
                    List.SelectedItem = keep;
                    if (!KeepScroll && !_fitAll) List.ScrollIntoView(keep);
                }
            }
            if (KeepScroll && sv != null)
            {
                Dispatcher.BeginInvoke(new Action(() => sv.ScrollToVerticalOffset(top)), System.Windows.Threading.DispatcherPriority.Loaded);
            }
            Applied?.Invoke();
        }

        // ========================= 两张表拼成一张（配队页） =========================
        /// <summary>隐藏表头（跟随另一张表时，表头只在上面那张显示一次）。</summary>
        public bool HeaderHidden
        {
            set
            {
                if (!value) { _view.ColumnHeaderContainerStyle = (Style)Application.Current.FindResource("TableHeader"); return; }
                var st = new Style(typeof(GridViewColumnHeader), (Style)Application.Current.FindResource("TableHeader"));
                st.Setters.Add(new Setter(VisibilityProperty, Visibility.Collapsed));
                _view.ColumnHeaderContainerStyle = st;
            }
        }

        bool _follower;
        /// <summary>
        /// 跟随另一张同列的表：列宽一起变，排序 / 筛选共用同一份状态（点 master 的表头，两张表一起排）。
        /// master 的筛选候选值取两张表的并集。
        /// </summary>
        public void Follow(Table master)
        {
            _follower = true;
            SortStack = master.SortStack;
            Filters = master.Filters;
            for (int i = 0; i < _view.Columns.Count && i < master._view.Columns.Count; i++)
            {
                var mc = master._view.Columns[i]; var me = _view.Columns[i];
                me.Width = mc.Width;
                DependencyPropertyDescriptor.FromProperty(GridViewColumn.WidthProperty, typeof(GridViewColumn))
                    .AddValueChanged(mc, (s, e) => me.Width = mc.Width);
            }
            master.Applied += Apply;
            master.Universe = key =>
            {
                int i = master.ColIndex(key);
                return master._rows.Concat(_rows).Where(r => !r.IsSection).Select(r => Cell(r, i)).Distinct().ToList();
            };
        }

        static string Cell(Row r, int i) => r.T != null && i < r.T.Length ? r.T[i] ?? "" : "";

        List<Row> Sorted(List<Row> rows)
        {
            if (rows.Count < 2) return rows.ToList();
            var keys = SortStack.Select(s => (idx: ColIndex(s.col), s.desc, col: Cols.FirstOrDefault(c => c.Key == s.col)))
                .Where(k => k.idx >= 0).ToList();
            var arr = rows.Select((r, i) => (r, i, k: keys.Select(k => KeyOf(k.col, Cell(r, k.idx))).ToArray())).ToArray();
            Array.Sort(arr, (a, b) =>
            {
                for (int n = 0; n < keys.Count; n++)
                {
                    int c = Compare(a.k[n], b.k[n]);
                    if (c != 0) return keys[n].desc ? -c : c;
                }
                return a.i.CompareTo(b.i);
            });
            return arr.Select(x => x.r).ToList();
        }

        static object KeyOf(Col c, string text)
        {
            if (c.SortKey != null) return c.SortKey(text);
            if (c.Numeric) return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? (object)v : text;
            return text;
        }

        /// <summary>数字在前按数值，其它按码位（与 Python 默认字符串比较一致）。</summary>
        public static int Compare(object a, object b)
        {
            if (a is long x && b is long y) return x.CompareTo(y);
            if (a is long) return -1;
            if (b is long) return 1;
            return string.CompareOrdinal((string)a ?? "", (string)b ?? "");
        }

        // ========================= 排序 / 筛选 =========================
        /// <summary>三态：降序 → 升序 → 取消；最后点的列优先级最高。</summary>
        public void ToggleSort(string col)
        {
            int i = SortStack.FindIndex(s => s.col == col);
            if (i >= 0)
            {
                var (c, desc) = SortStack[i];
                SortStack.RemoveAt(i);
                if (desc) SortStack.Insert(0, (c, false));
            }
            else SortStack.Insert(0, (col, true));
            Apply();
        }

        /// <summary>去掉指定列的筛选（属性显示模式切换时，旧值已对不上）。</summary>
        public void DropFilters(IEnumerable<string> cols)
        {
            bool any = false;
            foreach (var c in cols) any |= Filters.Remove(c);
            if (any) Apply();
        }

        public void ClearSortAndFilters()
        {
            SortStack.Clear();
            Filters.Clear();
            Apply();
        }

        void UpdateHeaders()
        {
            for (int i = 0; i < Cols.Count; i++)
            {
                var vm = _heads[Cols[i].Key];
                int p = SortStack.FindIndex(s => s.col == Cols[i].Key);
                vm.Badge = p < 0 ? "" : (SortStack[p].desc ? "▼" : "▲") + (p + 1);
                vm.Filtered = Filters.ContainsKey(Cols[i].Key);
            }
        }

        List<string> ColumnValues(int idx)
        {
            var set = new HashSet<string>();
            foreach (var r in _rows) if (!r.IsSection) set.Add(Cell(r, idx));
            return set.ToList();
        }

        public void OpenFilter(Col c, FrameworkElement anchor)
        {
            int idx = Cols.IndexOf(c);
            var universe = Universe?.Invoke(c.Key) ?? ColumnValues(idx);
            Filters.TryGetValue(c.Key, out var cur);
            FilterPopup.Show(anchor, c.Title, universe, cur, allowed =>
            {
                if (allowed == null) Filters.Remove(c.Key);
                else Filters[c.Key] = allowed;
                Apply();
            });
        }

        // ========================= 事件 =========================
        static T Up<T>(DependencyObject d) where T : DependencyObject
        {
            while (d != null && !(d is T)) d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            return d as T;
        }

        void OnClick(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource is GridViewColumnHeader h)
            {
                if (h.Role == GridViewColumnHeaderRole.Padding || !(h.Content is HeaderVm vm)) return;
                if (vm.Col.Sortable) ToggleSort(vm.Col.Key);   // 左键只排序；筛选走右键（OnRightUp）
                e.Handled = true;
                return;
            }
            if (e.OriginalSource is Button b && b.DataContext is Row r)
            {
                var tag = b.Tag as string;
                if (tag == "mark") MarkClicked?.Invoke(r);
                else if (tag != null && tag.StartsWith("role:"))
                {
                    var role = tag.Substring(5);
                    RoleClicked?.Invoke(r, role == "none" ? null : role);
                }
                else if (tag != null && tag.StartsWith("lu:")) LineupClicked?.Invoke(r, tag.Substring(3));
                else if (tag == "pick") PickClicked?.Invoke(r);
                e.Handled = true;
            }
        }

        void OnRightUp(object sender, MouseButtonEventArgs e)
        {
            var h = Up<GridViewColumnHeader>(e.OriginalSource as DependencyObject);
            if (h?.Content is HeaderVm vm && vm.Col.Filterable)
            {
                OpenFilter(vm.Col, h);
                e.Handled = true;
            }
        }

        void OnRowDouble(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            // 双击的是行内按钮（标记 / 定位）时不算「打开」
            if (Up<ButtonBase>(e.OriginalSource as DependencyObject) != null) return;
            if (sender is ListViewItem it && it.DataContext is Row r && !r.IsSection)
            {
                e.Handled = true;
                Activated?.Invoke(r);
            }
        }

        /// <summary>
        /// 分段标题行在行样式里是 IsEnabled=False（不可选、不可聚焦），行容器自己收不到鼠标事件；
        /// 所以在 ListView 上按坐标命中测试找到它，单击 / 双击分别报给 SectionClicked / SectionActivated。
        /// </summary>
        void OnSectionDown(object sender, MouseButtonEventArgs e)
        {
            if (SectionClicked == null && SectionActivated == null) return;
            var hit = VisualTreeHelper.HitTest(List, e.GetPosition(List))?.VisualHit;
            if (!(Up<ListViewItem>(hit)?.DataContext is Row r) || !r.IsSection) return;
            e.Handled = true;
            if (e.ClickCount == 2) SectionActivated?.Invoke(r);
            else SectionClicked?.Invoke(r);
        }

        void OnLeftUp(object sender, MouseButtonEventArgs e)
        {
            if (CellClicked == null) return;
            var item = Up<ListViewItem>(e.OriginalSource as DependencyObject);
            if (item?.DataContext is Row r && !r.IsSection)
            {
                var c = ColumnAt(item, e.GetPosition(item).X);
                if (c != null) CellClicked(r, c);
            }
        }

        Col ColumnAt(FrameworkElement item, double x)
        {
            double acc = 0;
            for (int i = 0; i < _view.Columns.Count; i++)
            {
                acc += _view.Columns[i].ActualWidth;
                if (x < acc) return Cols[i];
            }
            return null;
        }

        Row _hoverRow;
        void OnMouseMove(object sender, MouseEventArgs e)
        {
            var item = Up<ListViewItem>(e.OriginalSource as DependencyObject);
            var r = item?.DataContext as Row;
            if (!ReferenceEquals(r, _hoverRow)) { _hoverRow = r; Hover?.Invoke(r); }
            if (DragSelect && e.LeftButton == MouseButtonState.Pressed && r != null && !r.IsSection
                && !(Mouse.Captured is Thumb) && !ReferenceEquals(List.SelectedItem, r))
            {
                List.SelectedItem = r;
                item.Focus();
            }
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && Selected != null && !Selected.IsSection)
            {
                if (EnterPressed != null) EnterPressed(Selected); else Activated?.Invoke(Selected);
                e.Handled = true;
            }
            else if (e.Key == Key.C && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                CopySelection();
                e.Handled = true;
            }
        }

        public void CopySelection()
        {
            var r = Selected;
            if (r == null || r.IsSection) return;
            var line = string.Join("\t", Cols.Select((c, i) => Cell(r, i)));
            try { Clipboard.SetText(line); Status?.Invoke("已复制 1 行"); }
            catch { Status?.Invoke("复制失败：剪贴板被占用"); }
        }

        ScrollViewer FindScroll()
        {
            if (List.Template?.FindName("sv", List) is ScrollViewer s) return s;
            return null;
        }

        /// <summary>选中并滚到指定行（新增成员后定位用）。</summary>
        public bool Reveal(string id, bool focus = false)
        {
            var r = _shown.FirstOrDefault(x => x.Id == id);
            if (r == null) return false;
            List.SelectedItem = r;
            List.ScrollIntoView(r);
            if (focus) FocusRow(r);
            return true;
        }

        public void Select(string id, bool scroll = true)
        {
            var r = _shown.FirstOrDefault(x => x.Id == id);
            List.SelectedItem = r;
            if (r != null && scroll) List.ScrollIntoView(r);
        }

        public void FocusRow(Row r)
        {
            List.UpdateLayout();
            if (List.ItemContainerGenerator.ContainerFromItem(r) is ListViewItem it) it.Focus();
            else List.Focus();
        }

        public void FocusSelectedOrList()
        {
            if (Selected != null) FocusRow(Selected);
            else List.Focus();
        }
    }

    // ========================= 转换器 =========================
    sealed class StatBrushConv : IValueConverter
    {
        static Brush R(string k) => (Brush)Application.Current.FindResource(k);
        public object Convert(object v, Type t, object p, CultureInfo c)
        {
            if (!int.TryParse(v as string, out int n)) return Binding.DoNothing;
            return n >= 90 ? R("Tier3") : n >= 80 ? R("Tier2") : n < 60 ? R("Muted") : R("Fg");
        }
        public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }
    sealed class StatWeightConv : IValueConverter
    {
        public object Convert(object v, Type t, object p, CultureInfo c) =>
            int.TryParse(v as string, out int n) && n >= 90 ? FontWeights.Bold : FontWeights.Normal;
        public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }
    /// <summary>成长小字：+20（练满）绿色，其余淡金。</summary>
    sealed class GrowFgConv : IValueConverter
    {
        static readonly Brush Full = Frozen(0x7F, 0xC0, 0x7A), Part = Frozen(0xC8, 0xA8, 0x60);
        static Brush Frozen(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }
        public object Convert(object v, Type t, object p, CultureInfo c) => (v as string) == "+20" ? Full : Part;
        public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }
    sealed class NonEmptyVisConv : IValueConverter
    {
        public object Convert(object v, Type t, object p, CultureInfo c) => string.IsNullOrEmpty(v as string) ? Visibility.Collapsed : Visibility.Visible;
        public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }
    sealed class BoolVisConv : IValueConverter
    {
        public object Convert(object v, Type t, object p, CultureInfo c) => v is bool b && b ? Visibility.Visible : Visibility.Collapsed;
        public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }
    sealed class ActionVisConv : IValueConverter
    {
        public object Convert(object v, Type t, object p, CultureInfo c)
        {
            var s = v as string;
            bool has = !string.IsNullOrEmpty(s) && s != "—";
            if (p as string == "invert") has = !has && s == "—";
            return has ? Visibility.Visible : Visibility.Collapsed;
        }
        public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }
    sealed class ActionBgConv : IValueConverter
    {
        static readonly Brush Go = Freeze(new SolidColorBrush(Color.FromRgb(0x1F, 0x2A, 0x33)));
        static readonly Brush Act = Freeze(new SolidColorBrush(Color.FromRgb(0x2F, 0x2A, 0x1E)));
        public static Brush Freeze(Brush b) { b.Freeze(); return b; }
        public object Convert(object v, Type t, object p, CultureInfo c) => (v as string ?? "").StartsWith("去") ? Go : Act;
        public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }
    sealed class ActionFgConv : IValueConverter
    {
        static readonly Brush Go = ActionBgConv.Freeze(new SolidColorBrush(Color.FromRgb(0xA8, 0xBF, 0xD0)));
        static readonly Brush Act = ActionBgConv.Freeze(new SolidColorBrush(Color.FromRgb(0xE3, 0xD4, 0xA2)));
        public object Convert(object v, Type t, object p, CultureInfo c) => (v as string ?? "").StartsWith("去") ? Go : Act;
        public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>对账状态胶囊的配色：绿=就位，蓝=在路上，红=要处理，橙=计划外，金=待替换 / 练成可换（配队页），灰=其它。</summary>
    sealed class StatusConv : IValueConverter
    {
        static Brush F(byte r, byte g, byte b) => ActionBgConv.Freeze(new SolidColorBrush(Color.FromRgb(r, g, b)));
        static readonly Brush[] Bg = { F(0x1D, 0x2A, 0x1A), F(0x1F, 0x2A, 0x33), F(0x3A, 0x20, 0x1F), F(0x33, 0x28, 0x1A), F(0x2F, 0x2A, 0x1E), F(0x26, 0x26, 0x2D) };
        static readonly Brush[] Fg = { F(0xA7, 0xCF, 0x93), F(0xA8, 0xBF, 0xD0), F(0xE8, 0x9C, 0x90), F(0xE6, 0xB4, 0x6E), F(0xE3, 0xD4, 0xA2), F(0x8E, 0x8B, 0x84) };
        readonly bool _bg;
        public StatusConv(bool bg) { _bg = bg; }
        public static int Tone(string s)
        {
            s = s ?? "";
            if (s.StartsWith("已就位") || s == "就位" || s.StartsWith("已练成") || s.StartsWith("练成") || s.StartsWith("已解锁")) return 0;
            if (s.StartsWith("无此专长")) return 2;
            if (s == "默认目标") return 4;
            if (s.StartsWith("调动中")) return 1;
            if (s.StartsWith("需调动") || s.StartsWith("失踪") || s.StartsWith("失去") || s.StartsWith("冲突") || s.Contains("偏差")) return 2;
            if (s.StartsWith("计划外")) return 3;
            if (s.StartsWith("待")) return 4;
            return 5;
        }
        public object Convert(object v, Type t, object p, CultureInfo c) => (_bg ? Bg : Fg)[Tone(v as string)];
        public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>「已有/需要」格（专长条件一维、配队练成人数）：满足 = 绿，部分 = 金，一点没有 = 灰；NeedW 按比例给进度条宽度。</summary>
    public sealed class NeedConv : IValueConverter
    {
        static Brush F(byte r, byte g, byte b) => ActionBgConv.Freeze(new SolidColorBrush(Color.FromRgb(r, g, b)));
        static readonly Brush OkFg = F(0xA7, 0xCF, 0x93), OkBar = F(0x6F, 0xA8, 0x62), Fg = F(0xE3, 0xC5, 0x7A), Bar = F(0xC9, 0xA4, 0x4C), ZeroFg = F(0x8E, 0x8B, 0x84);
        readonly int _mode;   // 0 前景，1 进度条颜色，2 进度条宽度
        public NeedConv(int mode) { _mode = mode; }
        public static double Frac(string s)
        {
            var p = (s ?? "").Split('/');
            if (p.Length != 2 || !int.TryParse(p[0], out var a) || !int.TryParse(p[1], out var b) || b <= 0) return 0;
            return Math.Max(0, Math.Min(1, (double)a / b));
        }
        public object Convert(object v, Type t, object p, CultureInfo c)
        {
            double f = Frac(v as string);
            if (_mode == 2) return f * double.Parse((p as string) ?? "48", CultureInfo.InvariantCulture);
            if (f >= 1) return _mode == 0 ? OkFg : OkBar;
            return _mode == 0 ? (f <= 0 ? ZeroFg : Fg) : Bar;
        }
        public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>培养进度细条：mode 0 = 可见性（&lt;0 不画），1 = 宽度（44 像素满），2 = 颜色（练成绿 / 未成金）。</summary>
    sealed class ProgConv : IValueConverter
    {
        static readonly Brush Ok = ActionBgConv.Freeze(new SolidColorBrush(Color.FromRgb(0x6F, 0xA8, 0x62))), Go = ActionBgConv.Freeze(new SolidColorBrush(Color.FromRgb(0xC9, 0xA4, 0x4C)));
        readonly int _mode;
        public ProgConv(int mode) { _mode = mode; }
        public object Convert(object v, Type t, object p, CultureInfo c)
        {
            double f = v is double d ? d : -1;
            switch (_mode)
            {
                case 0: return f < 0 ? Visibility.Collapsed : Visibility.Visible;
                case 1: return Math.Max(0, Math.Min(1, f)) * 44;
                default: return f >= 1 ? Ok : Go;
            }
        }
        public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>配队名配色：当前 = 金，候补 = 蓝，目标 = 灰。</summary>
    sealed class SquadFgConv : IValueConverter
    {
        static Brush F(byte r, byte g, byte b) => ActionBgConv.Freeze(new SolidColorBrush(Color.FromRgb(r, g, b)));
        static readonly Brush Cur = F(0xE6, 0xC0, 0x5C), Bench = F(0xA8, 0xBF, 0xD0), Tgt = F(0x8E, 0x8B, 0x84);
        public object Convert(object v, Type t, object p, CultureInfo c) => (v as string) == "current" ? Cur : (v as string) == "bench" ? Bench : Tgt;
        public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>专长等级：S/A 亮金底，B 淡金，C 常规，D 灰。</summary>
    sealed class RankConv : IValueConverter
    {
        static Brush F(byte r, byte g, byte b) => ActionBgConv.Freeze(new SolidColorBrush(Color.FromRgb(r, g, b)));
        static readonly Brush[] Bg = { F(0x4A, 0x3C, 0x1A), F(0x33, 0x2C, 0x1C), F(0x2A, 0x2A, 0x31), F(0x22, 0x22, 0x28) };
        static readonly Brush[] Fg = { F(0xF2, 0xD3, 0x6B), F(0xE3, 0xD4, 0xA2), F(0xC8, 0xC4, 0xBA), F(0x8E, 0x8B, 0x84) };
        readonly bool _bg;
        public RankConv(bool bg) { _bg = bg; }
        public static int Tone(string s) => s == "S" || s == "A" ? 0 : s == "B" ? 1 : s == "C" ? 2 : 3;
        public object Convert(object v, Type t, object p, CultureInfo c) => (_bg ? Bg : Fg)[Tone(v as string)];
        public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    public static class Converters
    {
        public static void Register(ResourceDictionary r)
        {
            r["StatBrush"] = new StatBrushConv();
            r["StatWeight"] = new StatWeightConv();
            r["NonEmptyVis"] = new NonEmptyVisConv();
            r["GrowFg"] = new GrowFgConv();
            r["BoolVis"] = new BoolVisConv();
            r["ActionVis"] = new ActionVisConv();
            r["ActionBg"] = new ActionBgConv();
            r["ActionFg"] = new ActionFgConv();
            r["StatusBg"] = new StatusConv(true);
            r["StatusFg"] = new StatusConv(false);
            r["RankBg"] = new RankConv(true);
            r["RankFg"] = new RankConv(false);
            r["NeedFg"] = new NeedConv(0);
            r["NeedBar"] = new NeedConv(1);
            r["NeedW"] = new NeedConv(2);
            r["SquadFg"] = new SquadFgConv();
            r["ProgVis"] = new ProgConv(0);
            r["ProgW"] = new ProgConv(1);
            r["ProgBar"] = new ProgConv(2);
        }
    }
}
