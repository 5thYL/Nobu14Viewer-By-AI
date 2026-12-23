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
using System.Windows.Documents;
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
    public enum CellKind { Text, Name, Stat, Mark, Role, Action, Cond, Num, Muted, Status, Rank, Need, Lineup, Squad, Trainee, Pick, Plan, Gauge }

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
        /// <summary>格子内容再往右缩进多少（第一列给行首色条 Row.Stripe 让位用）。</summary>
        public double Indent;
        /// <summary>表头悬停时在标题下多说一句（单字表头用来解释含义），可为 null。</summary>
        public string Tip;
        /// <summary>窗口太窄、连短词都写不全时可以整列收起的次序（1 最先），0 = 不收。宽起来自己回来。</summary>
        public int Shed;
        /// <summary>就这么宽，不按内容放宽，写不下的末尾省略（宽度要让给别处的次要列）。</summary>
        public bool Fixed;
        /// <summary>长句子列最少留多宽。</summary>
        public double Least = 80;
        /// <summary>整格可点，去哪由这里给（null = 这一行不能点）。点它不改行选中，和格子里的按钮一样。</summary>
        public Func<Row, Action> Link;
        /// <summary>自定义排序键（返回 long 或 string）。</summary>
        public Func<string, object> SortKey;

        public Col(string key, string title, double width, CellKind kind = CellKind.Text, TextAlignment align = TextAlignment.Center)
        {
            Key = key; Title = title; Width = width; Kind = kind; Align = align;
            // 这两种名字按游戏里的顺序排，不按字
            if (title == "成长类型") SortKey = Nobu14Viewer.Data.StaticData.GrowthOrder; else if (title == "专长") SortKey = Nobu14Viewer.Data.StaticData.SkillOrder;
        }
    }

    /// <summary>一行数据。T = 每列显示文字（同时用于筛选与复制）。</summary>
    public sealed class Row : INotifyPropertyChanged
    {
        public string Id;
        public string[] T { get; set; }
        /// <summary>四维格的成长小字；名字格 = 名字后面的灰色小字（与 T 对齐，可为 null）。</summary>
        public string[] G { get; set; }
        /// <summary>每格的配色类别（与 T 对齐，可为 null）：CellKind.Squad 用它区分 当前 / 候补 / 目标；CellKind.Text 填 bad = 这格画成红色胶囊（平时是普通文字，只有待办时才醒目）、main = 金色粗体、dim = 灰字、new = 蓝字；CellKind.Gauge 填 plot = 一块一段（总长 = 最多几块）、cells = 总长是格数，G 写「满刻度:各块格数」；
        /// CellKind.Plan 填要标红的段号（「1队 2散」按空格分段，每段一个胶囊：平常灰、标了的红；"0" / "1" / "01"）。</summary>
        public string[] K { get; set; }
        /// <summary>CellKind.Need 每格的进度 0..1（与 T 对齐，可为 null；有值时优先于从整数文字算出的比例）。</summary>
        public double[] Frac { get; set; }
        /// <summary>培养进度 0..1（名字下面的细条，CellKind.Trainee）；小于 0 = 没有培养目标，不画。ProgTip = 悬停说明。</summary>
        public double Prog { get; set; } = -1;
        /// <summary>培养进度按属性分段（要求的那几项，按统武智政顺序，各 0..1）；null = 只画一条总进度。</summary>
        public double[] ProgParts { get; set; }
        public string ProgTip { get; set; }
        public object Tag;
        public string Section { get; set; }
        public bool IsSection => Section != null;
        /// <summary>行首 3px 状态色条：bad = 红（有待办的），ok = 绿（全部到位），null = 不画（部署页城池表）。</summary>
        public string Stripe { get; set; }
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

        /// <summary>复制一份（内容数组共用；Become 只换引用，不改数组）。</summary>
        public Row Copy() { var r = new Row(); r.Fill(this); return r; }
        void Fill(Row o)
        {
            Id = o.Id; T = o.T; G = o.G; K = o.K; Frac = o.Frac; Prog = o.Prog; ProgParts = o.ProgParts; ProgTip = o.ProgTip; Tag = o.Tag; Section = o.Section; HasMark = o.HasMark; Stripe = o.Stripe;
            _marked = o._marked; _role = o._role; _style = o._style;
        }

        /// <summary>
        /// 就地换成另一行的内容（Table.SetRows 用）：表格把「这次用不上、但正显示在同一位置」的旧行对象借给新内容，
        /// 行容器和格子都不换，只重画——拖动换配队时上面阵容表整批换人也不用重建行。
        /// </summary>
        public void Become(Row o)
        {
            Fill(o);
            On(string.Empty);   // 空名 = 所有属性都变了（绑定、触发器、自绘格子全刷新）
        }

        public static Row Sec(string id, string title) => new Row { Id = id, Section = title, T = new string[0] };

        /// <summary>显示内容完全相同（同 Id、同一个 Tag 对象、各格文字与样式一致）：重填表格时可以沿用旧行，不重建它的格子。</summary>
        public bool SameAs(Row o) =>
            o != null && Id == o.Id && ReferenceEquals(Tag, o.Tag) && Section == o.Section && HasMark == o.HasMark && Marked == o.Marked && Stripe == o.Stripe
            && Role == o.Role && Style == o.Style && Prog.Equals(o.Prog) && SameFrac(ProgParts, o.ProgParts) && ProgTip == o.ProgTip
            && Same(T, o.T) && Same(G, o.G) && Same(K, o.K) && SameFrac(Frac, o.Frac);

        static bool Same(string[] a, string[] b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        static bool SameFrac(double[] a, double[] b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }

    /// <summary>表头内容（标题 + 排序徽标 + 筛选状态）。</summary>
    public sealed class HeaderVm : INotifyPropertyChanged
    {
        public Col Col;
        /// <summary>这一列在 Row.T 里的下标（RowView 画格子用）。</summary>
        public int Index;
        /// <summary>数字列里最长的数有几位：全列照它对齐个位。</summary>
        internal int Digits;
        /// <summary>数字后面跟的「+492」里最长的一个：带不带它，前面的数都写在同一处。</summary>
        internal string Plus = "";
        /// <summary>这张表是什么：写在第一格表头上，表格上面就不用另起一行小标题。</summary>
        public string Caption; public string Title => Caption ?? Col.Title;
        public TextAlignment Align => Col.Align;
        public HorizontalAlignment HAlign => Col.Align == TextAlignment.Left ? HorizontalAlignment.Left : Col.Align == TextAlignment.Right ? HorizontalAlignment.Right : HorizontalAlignment.Center;
        public bool CanFilter => Col.Filterable;
        /// <summary>表头悬停提示：完整标题 + 操作方式。</summary>
        public string Tip => Col.Title + (string.IsNullOrEmpty(Col.Tip) ? "" : "：" + Col.Tip) + (Col.Sortable ? "\n左键：排序（降→升→取消）" : "") + (Col.Filterable ? "\n右键：筛选" + (_filtered ? "（已筛选）" : "") : "");
        string _badge = "", _note = ""; bool _filtered;
        /// <summary>跟在标题后面的小字：这张表现在有几行。</summary>
        public string Note { get => _note; set { if (_note != value) { _note = value; On(nameof(Note)); } } }
        public string Badge { get => _badge; set { if (_badge != value) { _badge = value; On(nameof(Badge)); } } }
        public bool Filtered { get => _filtered; set { if (_filtered != value) { _filtered = value; On(nameof(Filtered)); On(nameof(Tip)); } } }
        public event PropertyChangedEventHandler PropertyChanged;
        void On(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
    }

    /// <summary>
    /// 通用数据表：虚拟化 ListView + 三态多列排序 + 列筛选 + 分段标题行 + 固定分组 + 选择恢复。
    /// </summary>
    public sealed class Table : Border
    {
        public readonly ListView List = new ListView();
        readonly GridView _view = new GridView();
        readonly TextView _empty = new TextView();
        public readonly List<Col> Cols;
        readonly Dictionary<string, HeaderVm> _heads = new Dictionary<string, HeaderVm>();
        List<Row> _rows = new List<Row>();
        List<Row> _shown = new List<Row>();

        public List<(string col, bool desc)> SortStack = new List<(string, bool)>();
        public Dictionary<string, HashSet<string>> Filters = new Dictionary<string, HashSet<string>>();

        /// <summary>跟着这张表排序筛选的下表（配队页）：筛选候选也算它们的行。</summary>
        readonly List<Table> _linked = new List<Table>();
        /// <summary>固定分组（部署城池表：前线 0 / 未标 1 / 后方 2）。</summary>
        public Func<Row, int> GroupKey;
        /// <summary>重填时保持滚动位置（已标记列表）。</summary>
        public bool KeepScroll;
        /// <summary>按住左键拖过行即切换选中（配队列表 / 部署城池表）。</summary>
        public bool DragSelect;
        /// <summary>正在按住左键拖动换选中（页面据此只做轻量更新，重活等停住 / 松手）。</summary>
        public bool Dragging => _dragging;
        /// <summary>拖动换选结束（松手或丢了鼠标捕获）。</summary>
        public event Action DragEnded;
        bool _pressed, _dragging;
        double _dragY;
        System.Windows.Threading.DispatcherTimer _edgeScroll;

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
                List.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(RowsPanel)));   // 只建整页里看得见的行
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
            Background = Kit.B("Bg2");
            BorderBrush = Kit.B("Line");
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
                var vm = new HeaderVm { Col = c, Index = Cols.IndexOf(c) };
                _heads[c.Key] = vm;
                var gc = new GridViewColumn { Header = vm, Width = c.Width };   // 格子由 RowView 按列定义自绘，不用 CellTemplate
                var minW = Math.Min(50, c.Width);   // 窄列的初始宽度本来就可以 <50
                DependencyPropertyDescriptor.FromProperty(GridViewColumn.WidthProperty, typeof(GridViewColumn))
                    .AddValueChanged(gc, (s, e) => { if (gc.Width < minW && !_hidden.Contains(c.Key) && !IsShed(c.Key)) gc.Width = minW; else { if (!_fitting && !c.Fill) { _own[c.Key] = gc.Width; FitFill(); } InvalidateRowViews(); } });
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
                if (!_filling) SelectionChanged?.Invoke(List.SelectedItem as Row);
            };
            List.PreviewKeyDown += OnKey;
            List.PreviewKeyDown += (s, e) => { if (e.Key == Key.Up || e.Key == Key.PageUp) Uncover(null); };
            List.PreviewMouseWheel += (s, e) =>
            {
                if (!_fitAll) return;
                e.Handled = true;
                (VisualTreeHelper.GetParent(this) as UIElement)?.RaiseEvent(
                    new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = this });
            };
            List.PreviewMouseMove += OnMouseMove;
            List.MouseLeave += (s, e) => { _hoverRow = null; Hover?.Invoke(null); };
            List.PreviewMouseLeftButtonDown += OnSectionDown;
            List.PreviewMouseLeftButtonDown += OnDragDown;
            List.PreviewMouseLeftButtonUp += (s, e) => { if (_pressed) EndDrag(); };
            List.LostMouseCapture += (s, e) => { if (_pressed && e.OriginalSource == List && Mouse.LeftButton != MouseButtonState.Pressed) EndDrag(); };

            _empty.Foreground = Kit.B("Muted");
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
            g.Children.Add(TopButton);
            // 有的表一开始藏着，加载时模板还没展开：第一次排好尺寸时才挂得上
            List.Loaded += (s, e) => Hook(); List.SizeChanged += (s, e) => Hook(); List.IsVisibleChanged += (s, e) => { if (List.IsVisible) Hook(); };
            Child = g;
            UpdateHeaders();
        }

        /// <summary>人数写进第 key 列的表头：「武将 364」，筛过是「武将 28 / 364」。</summary>
        public void CountIn(string key) => Applied += () => { int all = _rows.Count(r => !r.IsSection), shown = _shown.Count(r => !r.IsSection); _heads[key].Note = "  " + (shown == all ? all.ToString() : $"{shown} / {all}"); };
        public void Note(string key, string text) => _heads[key].Note = string.IsNullOrEmpty(text) ? "" : "  " + text;
        public void Caption(string key, string title) => _heads[key].Caption = title;
        internal string HeadNote(string key) => _heads[key].Note;
        /// <summary>计数、开关、搜索框放进表头右端：最后一列很宽，表头那头本来空着，不用为它们另占一行。</summary>
        public void HeadTools(params UIElement[] tools)
        {
            var row = Kit.Row(10, tools); row.Height = 34; row.VerticalAlignment = VerticalAlignment.Top; row.HorizontalAlignment = HorizontalAlignment.Right; row.Margin = new Thickness(0, 1, 6, 0); row.Background = Kit.B("Head");
            ((Grid)Child).Children.Add(row);
        }
        /// <summary>挂上跟滚动有关的东西：吸顶标题、「回到顶部」；整表展开的表不自己滚，跟着外面的页面走。可以重复调用。</summary>
        void Hook()
        {
            if (!List.IsLoaded || !(FindScroll() is ScrollViewer sv)) return;
            if (!_fitAll) { TopButton.Attach(sv); UpdateSticky(); return; }
            var page = Up<ScrollViewer>(VisualTreeHelper.GetParent(this)); if (page == null || ReferenceEquals(page, _page)) return;
            _page = page; page.ScrollChanged += (s, e) => { if (ReferenceEquals(page, _page)) Follow(); }; Follow();
        }
        ScrollViewer _page; double _slid;
        /// <summary>整表展开的表：页面往下滚，表头（和当前那一段的标题）停在页面顶上，直到整张表滚完。</summary>
        void Follow()
        {
            if (_page == null || !List.IsVisible || !(FindScroll() is ScrollViewer sv) || !(sv.Template?.FindName("heads", sv) is FrameworkElement heads) || !List.IsDescendantOf(_page)) return;
            double y = List.TranslatePoint(new Point(), _page).Y; _slid = Math.Round(Math.Max(0, Math.Min(-y, List.ActualHeight - heads.ActualHeight - 2 * RowHeight)));
            if (!(heads.RenderTransform is TranslateTransform t) || t.IsFrozen) heads.RenderTransform = t = new TranslateTransform(); t.Y = _slid;
            UpdateSticky();
        }
        /// <summary>表头往下挪了多少（测试用）。</summary>
        internal double Slid => _slid;

        bool _fitting;
        /// <summary>自己拖过的列宽：照用，不自动收。</summary>
        readonly Dictionary<string, double> _own = new Dictionary<string, double>();
        double[] _need; bool _stale; double _needAt;   // 每列内容要多宽：同一个表宽下只增不减，换选、换数据时列不会来回跳
        /// <summary>连内容要的宽度都放不下，字会被省略（测试用）。</summary>
        public bool Squeezed { get; private set; }

        /// <summary>
        /// 分列宽：放得下就按定好的宽度，剩下的给 Fill 列。放不下（多出一列、窗口窄）就自己收，不出横向滚动条、不把右边的操作列挤出去：
        /// 先收每列比内容宽出来的空隙；还不够，收长句子（末尾省略）；实在不行才动短词。勾选、按钮这类列不动。
        /// 短词 = 整列最长的也就六七个字（种类、状态、人名、城名）：省掉一个字就认不出来，定的宽度不够也自动放宽到写得下。
        /// </summary>
        void FitFill()
        {
            if (_master != null) { _master._stale = true; _master.FitFill(); return; }   // 列宽由主表定，这里的内容也算进去
            if (_fitting || List.ActualWidth <= 0) return;
            int n = _view.Columns.Count, fi = Cols.FindIndex(c => c.Fill); var w = new double[n]; double have = List.ActualWidth - 6;
            for (int i = 0; i < n; i++) w[i] = _hidden.Contains(Cols[i].Key) ? 0 : _own.TryGetValue(Cols[i].Key, out var o) ? (double.IsNaN(o) ? _view.Columns[i].ActualWidth : o) : Cols[i].Width;
            if (_needAt != have) { _needAt = have; _need = null; }
            if (_need == null || _stale) { var old = _need; var was = old == null ? null : _cells; _cells = Cols.Select((c, i) => Math.Max(CellsOf(c, i), was == null ? 0 : was[i])).ToArray(); _need = Cols.Select((c, i) => Math.Max(NeedOf(c, i), old == null ? 0 : old[i])).ToArray(); _stale = false; }
            var full = _need; bool Short(int i) => _cells[i] > 0 && _cells[i] <= ShortWidth;
            // 至少要多宽：短词列写得下最长的那格；别的列按定好的宽度。表头（可能带小标题和人数）不算进来，免得把整列撑开
            var need = full.Select((x, i) => Math.Max(Short(i) ? _cells[i] : 0, Math.Min(x, Cols[i].Width))).ToArray();
            for (int i = 0; i < n; i++) if (w[i] > 0 && !_own.ContainsKey(Cols[i].Key)) w[i] = Math.Max(w[i], need[i]);
            _shed.Clear();
            foreach (int i in Enumerable.Range(0, n).Where(i => Cols[i].Shed > 0 && w[i] > 0).OrderBy(i => Cols[i].Shed))
            {
                if (Enumerable.Range(0, n).Sum(j => w[j] <= 0 ? 0 : _own.ContainsKey(Cols[j].Key) ? w[j] : Short(j) ? need[j] : Bends(Cols[j]) ? Math.Min(Cols[j].Least, need[j]) : w[j]) <= have) break;
                _shed.Add(Cols[i].Key); w[i] = 0;
            }
            double over = w.Sum() - have; Squeezed = false;
            if (over > 0)
            {
                void Take(Func<int, double> floor)
                {
                    var room = Enumerable.Range(0, n).Select(i => w[i] <= 0 || _own.ContainsKey(Cols[i].Key) ? 0 : Math.Max(0, w[i] - Math.Max(floor(i), Math.Min(50, Cols[i].Width)))).ToArray();
                    double all = room.Sum(), k = all <= 0 ? 0 : Math.Min(1, over / all);
                    for (int i = 0; i < n; i++) w[i] -= room[i] * k; over -= all * k;
                }
                Take(i => need[i]);
                if (over > 0.5) { Squeezed = true; Take(i => Bends(Cols[i]) && !Short(i) ? Cols[i].Least : w[i]); }
                if (over > 0.5) Take(i => Bends(Cols[i]) ? 50 : w[i]);
            }
            else if (fi >= 0 && w[fi] > 0)
            {
                // 有富余：先让字放不下的列宽一点（最多宽一半，不动 Fill 列自己要的），剩下的归 Fill 列
                double spare = -over - Math.Max(0, full[fi] - w[fi]);
                for (int i = 0; i < n && spare > 0; i++)
                    if (i != fi && w[i] > 0 && !_own.ContainsKey(Cols[i].Key) && full[i] > w[i]) { double more = Math.Min(spare, Math.Min(full[i], Cols[i].Width * 1.5) - w[i]); w[i] += more; spare -= more; }
                w[fi] += have - w.Sum();
            }
            _fitting = true;
            // 每列取整，零头归 Fill 列：总宽正好，不会一列差一点、加起来超出去
            for (int i = 0; i < n; i++) if (i != fi && !_own.ContainsKey(Cols[i].Key)) w[i] = Math.Floor(w[i] + 0.01); if (fi >= 0 && w[fi] > 0 && over <= 0.5) w[fi] = Math.Max(w[fi], Math.Floor(have - w.Where((_, i) => i != fi).Sum()));
            for (int i = 0; i < n; i++) if (!(Math.Abs(_view.Columns[i].Width - w[i]) < 0.01)) _view.Columns[i].Width = w[i];
            _fitting = false;
        }
        /// <summary>名称列里字放不下、会被省略的（测试用）：人名、城名、成长类型、战法、配队名认不全就没法用。</summary>
        internal IEnumerable<string> CutNames()
        {
            for (int i = 0; i < Cols.Count; i++)
            {
                var c = Cols[i]; if (c.Fixed || _hidden.Contains(c.Key) || IsShed(c.Key) || c.Kind != CellKind.Text && c.Kind != CellKind.Name) continue; double have = _view.Columns[i].Width;
                // 数字按千分位算：兵力、人口少一位就看错了
                double Need(string s) => s.Any(char.IsDigit) ? c.Numeric && long.TryParse(s, out long v) ? v.ToString("N0").Sum(ch => ch == ',' ? 4.5 : 9.1) + 13 + c.Indent : 0 : Wide(s, 16) + 12 + c.Indent;
                foreach (var r in _shown) if (!r.IsSection && r.T != null && i < r.T.Length && Need(r.T[i]) > have + 0.5) { yield return $"{c.Title} {have:0} < {Need(r.T[i]):0} {r.T[i]}"; break; }
            }
        }
        const double ShortWidth = 126;   // 七个字
        double[] _cells;
        /// <summary>短词写不全的（测试用），看全部行，不只是露在外面的。</summary>
        internal IEnumerable<string> CutWords()
        {
            for (int i = 0; i < Cols.Count; i++)
            {
                if (Cols[i].Fixed || _hidden.Contains(Cols[i].Key) || IsShed(Cols[i].Key) || _cells != null && _cells[i] > ShortWidth) continue; double have = _view.Columns[i].Width; Row worst = null; double most = have + 0.5;
                foreach (var r in _rows) if (!r.IsSection && CellNeed(Cols[i], r, i) is double y && y <= ShortWidth && y > most) { most = y; worst = r; }
                if (worst != null) yield return $"{Cols[i].Title} {have:0} < {most:0} {worst.T[i]}";
            }
        }
        /// <summary>内容是文字、可以收的列。</summary>
        static bool Bends(Col c) => c.Kind == CellKind.Text || c.Kind == CellKind.Trainee || c.Kind == CellKind.Name || c.Kind == CellKind.Muted || c.Kind == CellKind.Cond || c.Kind == CellKind.Stat || c.Kind == CellKind.Action || c.Kind == CellKind.Status;
        /// <summary>按字数估：汉字一个字宽，其余大约半个。</summary>
        internal static double Wide(string s, double em) { double x = 0; if (s != null) foreach (var ch in s) x += ch >= 0x2E80 ? em : em * 0.58; return x; }
        /// <summary>这一格写全要多宽（字号和内边距同 RowView 的画法）；不是文字的格 = 0。</summary>
        static double CellNeed(Col c, Row r, int i)
        {
            if (r.T == null || i >= r.T.Length || string.IsNullOrEmpty(r.T[i])) return 0; string s = r.T[i], g = r.G != null && i < r.G.Length ? r.G[i] : null, k = r.K != null && i < r.K.Length ? r.K[i] : null;
            switch (c.Kind)
            {
                case CellKind.Plan: return s.Split(' ').Sum(p => Wide(p, 13) + 11) + 9 + c.Indent;
                case CellKind.Status: return Wide(s, 13) + 28.5;
                case CellKind.Action: return s == "—" ? 0 : Wide(s, 13) + 26.5;
                case CellKind.Muted: case CellKind.Cond: case CellKind.Squad: return Wide(s, 14) + 12.5 + (s.Contains(Ui.Rows.Arrow) ? 7 : 0) + c.Indent;
                case CellKind.Text when k == "good" || k == "bad": return Wide(s, 13) + 28.5 + c.Indent;
                case CellKind.Text when c.Numeric && s.All(char.IsDigit): return s.Length * 9.3 + (s.Length - 1) / 3 * 4.5 + 12.5 + c.Indent + (string.IsNullOrEmpty(g) ? 0 : Wide(g, 11.5) + 4);
                case CellKind.Trainee: return Wide(s, 16) + 12.5 + c.Indent;
                case CellKind.Name: return Wide(s, 16) + 12.5 + c.Indent + (string.IsNullOrEmpty(g) ? 0 : Wide(g, 13) + 8);
                case CellKind.Stat: return string.IsNullOrEmpty(g) ? 44 : 50;   // 画法固定：值 28、间隔 1、成长 17
                default: return Bends(c) ? Wide(s, 16) + 12.5 + c.Indent + (string.IsNullOrEmpty(g) ? 0 : Wide(g, 11.5) + 4) : 0;
            }
        }
        double CellsOf(Col c, int i) { if (c.Fixed) return c.Width; double x = 0; foreach (var t in _linked.Prepend(this)) foreach (var r in t._rows) if (!r.IsSection) { double y = CellNeed(c, r, i); if (y > x) x = y; } return x; }
        double NeedOf(Col c, int i)
        {
            if (c.Fixed || !Bends(c) && c.Kind != CellKind.Plan) return c.Width;
            double x = Wide(_heads[c.Key].Title, 13.5) + Wide(_heads[c.Key].Note, 13.5) + 22 + (_heads[c.Key].Badge?.Length > 0 ? 20 : 0) + (_heads[c.Key].Filtered ? 14 : 0);
            return Math.Ceiling(Math.Max(x, _cells[i]));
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
      <TextBlock DockPanel.Dock='Right' Text='{Binding Note}' Foreground='{StaticResource Dim}' VerticalAlignment='Center'/>
      <TextBlock Text='{Binding Title}' TextTrimming='CharacterEllipsis'/>
    </DockPanel>
  </Grid>
  <DataTemplate.Triggers>
    <DataTrigger Binding='{Binding Filtered}' Value='True'>
      <Setter TargetName='f' Property='Visibility' Value='Visible'/>
    </DataTrigger>
  </DataTemplate.Triggers>
</DataTemplate>"));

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

        /// <summary>
        /// 重填表格。显示中的行对象当作「槽位」复用：新内容按显示顺序逐个放进原来同位置的行对象
        /// （内容一样就不动，不一样就 Row.Become 就地换内容），只有多出来 / 少掉的行才增删。
        /// 这样行容器和格子从不重建，只有屏幕上内容真变了的几行重画——拖动换配队时右侧两张表每帧刷新也只要零点几毫秒。
        /// 代价：行对象不再跟某个武将绑定（选中按 Id 恢复，见 Apply），页面不要长期持有 Row 引用。
        /// </summary>
        public void SetRows(IEnumerable<Row> rows)
        {
            var fresh = rows.ToList();
            var selId = Selected?.Id;   // 先记下：下面槽位换内容后，选中的那个对象可能已经是别人了
            var hoverId = _hoverRow?.Id;
            if (_shown.Count > 0 && fresh.Count > 0)
            {
                var at = new Dictionary<Row, int>(fresh.Count);
                for (int i = 0; i < fresh.Count; i++) at[fresh[i]] = i;
                var order = Order(fresh);
                for (int i = 0; i < order.Count && i < _shown.Count; i++)
                {
                    var f = order[i]; var slot = _shown[i];
                    if (!(slot.Id == f.Id && slot.SameAs(f))) slot.Become(f);
                    fresh[at[f]] = slot;
                }
            }
            _rows = fresh;
            // 重列时把选中放回那一行的新位置，不是又选了一次；选中的真没了才说一声
            _filling = true; try { Apply(selId); } finally { _filling = false; }
            if (Selected?.Id != selId) SelectionChanged?.Invoke(Selected);
            if (_hoverRow != null && _hoverRow.Id != hoverId) Hover?.Invoke(_hoverRow);   // 鼠标下那一行换了人
        }

        bool _filling;
        System.Collections.ObjectModel.ObservableCollection<Row> _items;

        /// <summary>把显示集合就地改成 list：先删掉不要的，再按顺序插入 / 挪动；改动太多就整张换（排序变了之类）。</summary>
        void ShowList(List<Row> list)
        {
            if (_items == null || !ReferenceEquals(List.ItemsSource, _items))
            {
                _items = new System.Collections.ObjectModel.ObservableCollection<Row>(list);
                List.ItemsSource = _items;
                return;
            }
            var want = new HashSet<Row>(list);
            int kept = 0;
            foreach (var x in _items) if (want.Contains(x)) kept++;
            int removes = _items.Count - kept, budget = 48;
            if (removes + (list.Count - kept) > budget && kept < list.Count / 2)
            {
                _items = new System.Collections.ObjectModel.ObservableCollection<Row>(list);
                List.ItemsSource = _items;
                return;
            }
            for (int i = _items.Count - 1; i >= 0; i--) if (!want.Contains(_items[i])) _items.RemoveAt(i);
            int ops = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (i < _items.Count && ReferenceEquals(_items[i], list[i])) continue;
                int j = -1;
                for (int k = i + 1; k < _items.Count; k++) if (ReferenceEquals(_items[k], list[i])) { j = k; break; }
                if (j >= 0) _items.Move(j, i); else _items.Insert(i, list[i]);
                if (++ops > budget)
                {
                    _items = new System.Collections.ObjectModel.ObservableCollection<Row>(list);
                    List.ItemsSource = _items;
                    return;
                }
            }
            while (_items.Count > list.Count) _items.RemoveAt(_items.Count - 1);
        }

        /// <summary>显示 / 收起一列（内容还在，排序筛选照常）。</summary>
        public void ShowCol(string key, bool on)
        {
            int i = ColIndex(key);
            if (i < 0 || on != _hidden.Contains(key)) return;
            if (on) _hidden.Remove(key); else _hidden.Add(key);
            FitFill(); if (_master != null || List.ActualWidth <= 0) { _fitting = true; _view.Columns[i].Width = on ? Cols[i].Width : 0; _fitting = false; }
        }
        readonly HashSet<string> _hidden = new HashSet<string>(), _shed = new HashSet<string>();
        /// <summary>现在看得见的列（测试用）。</summary>
        public IEnumerable<string> VisibleCols => Cols.Where(c => !_hidden.Contains(c.Key)).Select(c => c.Key);

        public int ColIndex(string key) => Cols.FindIndex(c => c.Key == key);

        /// <summary>先筛选、再排序（含分段时只在段内排）、最后做固定分组；渲染后按 Id 恢复选中。</summary>
        /// <remarks>排序、筛选变了也走 SetRows：行容器留在原位，只换里面的内容，不拆了重建。</remarks>
        public void Apply() => SetRows(_rows.ConvertAll(r => r.Copy()));

        void Apply(string selId)
        {
            ScrollViewer sv = KeepScroll ? FindScroll() : null;
            double top = sv?.VerticalOffset ?? 0;

            var list = Order(_rows);
            _shown = list;
            bool wider = false;
            for (int i = 0; i < Cols.Count; i++)
                if (Cols[i].Numeric && Cols[i].Kind == CellKind.Text)
                {
                    int most = 0; string plus = ""; foreach (var r in _rows) { if (r.T != null && i < r.T.Length && r.T[i] is string t && t.Length > most && t.All(char.IsDigit)) most = t.Length; if (r.G != null && i < r.G.Length && r.G[i]?.Length > plus.Length) plus = r.G[i]; }
                    var h = _heads[Cols[i].Key]; if (h.Digits != most || h.Plus.Length != plus.Length) { h.Digits = most; h.Plus = plus; wider = true; }
                }
            if (wider) InvalidateRowViews();
            ShowList(list);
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
                    if (!KeepScroll && !_fitAll) Show(keep);
                }
                else if (Selected != null && Selected.Id != selId) List.SelectedItem = null;   // 选中的那个行对象被借去显示别的内容了
            }
            if (KeepScroll && sv != null)
            {
                Dispatcher.BeginInvoke(new Action(() => sv.ScrollToVerticalOffset(top)), System.Windows.Threading.DispatcherPriority.Loaded);
            }
            Applied?.Invoke();
            UpdateSticky();
        }

        // ========================= 吸顶段标题 =========================
        /// <summary>
        /// 实际行高（分段标题行同高）：按像素滚动时 内容总高 / 行数。不写死样式里的 32——排版后每行实际占 33（含底线），
        /// 写死的话越往下差得越多。还没排版时按 33 估。
        /// </summary>
        public double RowHeight => _stickySv != null && _shown.Count > 0 && _stickySv.ExtentHeight > 0 ? _stickySv.ExtentHeight / _shown.Count
                                 : FindScroll() is ScrollViewer s0 && _shown.Count > 0 && s0.ExtentHeight > 0 ? s0.ExtentHeight / _shown.Count : 33;
        Border _sticky;
        RowView _stickyView;
        Row _stickyRow;
        ScrollViewer _stickySv;

        /// <summary>吸顶标题的容器（第一次用时建，挂进表格模板里的 sticky 位）；模板还没加载时返回 null。</summary>
        Border Sticky()
        {
            if (_sticky != null) return _sticky;
            var sv = FindScroll();
            if (!(sv?.Template?.FindName("sticky", sv) is ContentControl slot)) return null;
            _stickyView = new RowView { VerticalAlignment = VerticalAlignment.Center, Columns = _view.Columns };
            _sticky = new Border
            {
                Height = 33, Child = _stickyView, Cursor = Cursors.Hand, SnapsToDevicePixels = true,   // 同行：32 + 底线 1
                Background = Kit.B("Head"),
                BorderBrush = Kit.B("HeadLine"), BorderThickness = new Thickness(0, 0, 0, 1),
                RenderTransform = new TranslateTransform(),
            };
            TextElement.SetForeground(_sticky, Kit.B("Fg"));
            slot.Content = _sticky;
            _stickySv = sv;
            sv.ScrollChanged += (s, e) => UpdateSticky();
            return _sticky;
        }

        internal void PressSticky(bool twice = false)
        {
            if (!(_stickyRow is Row r)) return; int rows = _shown.Count; var id = r.Id;   // 点完行对象可能已经装了别的内容
            Press(r, twice);
            // 收起了：剩下的行上移，画面停在这个标题上，不跳到别的段去
            if (_shown.Count < rows && !_fitAll) Dispatcher.BeginInvoke(new Action(() => { int i = _shown.FindIndex(x => x.Id == id); if (i >= 0) _stickySv.ScrollToVerticalOffset(i * RowHeight); }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        /// <summary>
        /// 顶上那行属于哪一段，就把那段的标题贴在表头下面；下一段标题滚上来时把它顶走（往上推出去，不重叠）。
        /// 滚到最顶上时不显示（真的标题行本来就在那）；整表展开（FitAll）的表按页面滚过了多少算（Follow）。
        /// </summary>
        void UpdateSticky()
        {
            bool secs = _shown.Any(r => r.IsSection);
            // 标题一直占着表头下面那一行：竖滚动条从它下面开始，不和它叠在一起
            if (!_fitAll && (_stickySv ?? FindScroll()) is ScrollViewer bar0 && bar0.Template?.FindName("PART_VerticalScrollBar", bar0) is FrameworkElement bar)
            { var m = new Thickness(0, secs ? 35 : 2, 2, 2); if (bar.Margin != m) bar.Margin = m; }
            if (!secs) { if (_sticky != null) ((FrameworkElement)_sticky.Parent).Visibility = Visibility.Collapsed; return; }
            var box = Sticky();
            if (box == null) return;   // 还没排版：看得见时 Hook 会再来
            var slot = (FrameworkElement)box.Parent;
            double off = _fitAll ? _slid : _stickySv.VerticalOffset, rowH = RowHeight; if (_fitAll) slot.RenderTransform = new TranslateTransform(0, off);
            int top = (int)Math.Floor(off / rowH);
            Row sec = null; int at = Math.Min(top, _shown.Count - 1);
            for (int i = at; i >= 0; i--) if (_shown[i].IsSection) { sec = _shown[i]; break; }
            if (off < 0.5 || sec == null) { slot.Visibility = Visibility.Collapsed; return; }
            int next = -1;
            for (int i = top + 1; i < _shown.Count; i++) if (_shown[i].IsSection) { next = i; break; }
            double push = next < 0 ? 0 : Math.Min(0, next * rowH - off - rowH);
            var tt = (TranslateTransform)box.RenderTransform;
            tt.Y = push; tt.X = -_stickySv.HorizontalOffset;
            // 行对象会借给别的内容用（SetRows），所以不看是不是同一个对象，样子每次都核对
            if (!ReferenceEquals(_stickyRow, sec)) _stickyView.DataContext = _stickyRow = sec;
            {
                // 同行模板：后方段蓝底，中性段（plain）灰底，其余金底
                var bg = Kit.B(sec.Style == "rear" ? "RearBg" : sec.Style == "plain" ? "Bg3" : "Head"); if (!ReferenceEquals(box.Background, bg)) box.Background = bg;
                box.BorderBrush = Kit.B(sec.Style == "plain" ? "BorderB" : "HeadLine");
            }
            _stickyView.InvalidateVisual();
            slot.Visibility = Visibility.Visible;
        }
        /// <summary>吸顶标题现在显示的是哪一段（没显示 = null，自测用）。</summary>
        public Row StickyRow => _sticky != null && ((FrameworkElement)_sticky.Parent).Visibility == Visibility.Visible ? _stickyRow : null;

        /// <summary>显示顺序：先筛选、再排序（含分段时只在段内排）、最后做固定分组。</summary>
        List<Row> Order(IEnumerable<Row> rows)
        {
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
            return list;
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

        Table _master; bool _own2;   // _own2 = 只跟列宽
        /// <summary>这一列因为窗口太窄暂时收起了（跟随的表看主表）。</summary>
        bool IsShed(string key) => (_master ?? this)._shed.Contains(key);
        /// <summary>
        /// 跟随另一张同列的表：列宽一起变，排序 / 筛选共用同一份状态（点 master 的表头，两张表一起排）。
        /// master 的筛选候选值取两张表的并集。
        /// </summary>
        /// <param name="widths">只跟列宽，排序和筛选各管各的（两张表都有表头时）。</param>
        public void Follow(Table master, bool widths = false)
        {
            _master = master;
            if (!widths) { SortStack = master.SortStack; Filters = master.Filters; }
            for (int i = 0; i < _view.Columns.Count && i < master._view.Columns.Count; i++)
            {
                var mc = master._view.Columns[i]; var me = _view.Columns[i];
                me.Width = mc.Width;
                DependencyPropertyDescriptor.FromProperty(GridViewColumn.WidthProperty, typeof(GridViewColumn))
                    .AddValueChanged(mc, (s, e) => me.Width = mc.Width);
            }
            if (!widths) master.Applied += Apply; _own2 = widths;
            master._linked.Add(this);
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

        /// <summary>数字在前按数值，其它按码位。</summary>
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

        /// <summary>回到刚打开时的样子：排序、筛选、拖过的列宽都清掉，滚回顶上。</summary>
        public void Reset()
        {
            SortStack.Clear(); Filters.Clear(); _own.Clear(); _needAt = 0;
            Apply(); if (!_fitAll) FindScroll()?.ScrollToTop();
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
            _stale = true; FitFill();   // 行、排序、筛选变了，列要多宽也跟着变
        }

        /// <summary>
        /// 某列筛选弹窗的候选值：这张表（和跟着它的下表）里、通过了**其它列**筛选的行在这一列出现过的值（像 Excel）。
        /// 所以候选永远是当前列表里真有的，几列一起筛时互相收窄；这一列自己的筛选不收窄自己，已勾掉的值还能勾回来。
        /// </summary>
        public List<string> FilterChoices(string key)
        {
            var set = new HashSet<string>();
            foreach (var t in new[] { this }.Concat(_linked.Where(x => !x._own2)))
            {
                int idx = t.ColIndex(key);
                if (idx < 0) continue;
                var others = Filters.Where(kv => kv.Key != key).Select(kv => (i: t.ColIndex(kv.Key), allowed: kv.Value)).Where(x => x.i >= 0).ToList();
                foreach (var r in t._rows)
                    if (!r.IsSection && others.All(o => o.allowed.Contains(Cell(r, o.i)))) set.Add(Cell(r, idx));
            }
            return set.ToList();
        }

        public void OpenFilter(Col c, FrameworkElement anchor)
        {
            var universe = FilterChoices(c.Key);
            Filters.TryGetValue(c.Key, out var cur);
            FilterPopup.Show(anchor, c.Title, universe, cur, c.SortKey, allowed =>
            {
                if (allowed == null) Filters.Remove(c.Key);
                else Filters[c.Key] = allowed;
                Apply();
            });
        }

        // ========================= 事件 =========================
        /// <summary>鼠标是不是按在自绘格子里的按钮上（按钮不起拖动、双击不算打开行）。</summary>
        static bool OnCellButton(MouseEventArgs e) => e.OriginalSource is RowView rv && rv.ButtonAt(e.GetPosition(rv)) >= 0;

        /// <summary>列宽变了：已经生成的行重新量、重画（RowView 按列宽画格子）。</summary>
        void InvalidateRowViews()
        {
            var panel = FindPanel(List);
            if (panel == null) return;
            foreach (UIElement it in panel.Children)
            {
                var rv = FindDown<RowView>(it);
                if (rv != null) { rv.InvalidateMeasure(); rv.InvalidateVisual(); }
            }
        }
        /// <summary>行面板（测试用）。</summary>
        internal Panel RowHost => FindPanel(List);
        static Panel FindPanel(DependencyObject d)
        {
            if (d is VirtualizingPanel vp) return vp;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) { var p = FindPanel(VisualTreeHelper.GetChild(d, i)); if (p != null) return p; }
            return null;
        }
        static T FindDown<T>(DependencyObject d) where T : DependencyObject
        {
            if (d is T t) return t;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) { var x = FindDown<T>(VisualTreeHelper.GetChild(d, i)); if (x != null) return x; }
            return null;
        }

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
            var btnTag = e.OriginalSource is RowView rv ? rv.ClickTag : (e.OriginalSource as Button)?.Tag as string;
            if (btnTag != null && (e.OriginalSource as FrameworkElement)?.DataContext is Row r)
            {
                var tag = btnTag;
                if (tag == "mark") MarkClicked?.Invoke(r);
                else if (tag != null && tag.StartsWith("link:")) Cols[ColIndex(tag.Substring(5))].Link?.Invoke(r)?.Invoke();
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

        /// <summary>等同于双击一行 / 双击分段标题 / 选中后按回车（测试用）。</summary>
        internal void DoubleClick(Row r) => Activated?.Invoke(r); internal void DoubleClickSection(Row r) => SectionActivated?.Invoke(r); internal void PressEnter(Row r) { if (EnterPressed != null) EnterPressed(r); else Activated?.Invoke(r); }
        void OnRowDouble(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            // 双击的是行内按钮（标记 / 定位）时不算「打开」
            if (Up<ButtonBase>(e.OriginalSource as DependencyObject) != null || OnCellButton(e)) return;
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
            if (PressAt(e.GetPosition(List), e.ClickCount == 2)) e.Handled = true;
        }

        /// <summary>
        /// 这一点上看得见的最上层元素。标题行不接鼠标事件，所以用 VisualTreeHelper；它连收起来的元素也算，要自己跳过：
        /// 吸顶标题滚回顶上收起后还留在原处，会挡住底下那条真标题，点了没反应。
        /// </summary>
        DependencyObject Under(Point p)
        {
            DependencyObject found = null;
            VisualTreeHelper.HitTest(List, d => d is UIElement u && !u.IsVisible ? HitTestFilterBehavior.ContinueSkipSelfAndChildren : HitTestFilterBehavior.Continue,
                r => { found = r.VisualHit; return HitTestResultBehavior.Stop; }, new PointHitTestParameters(p));
            return found;
        }

        /// <summary>按在标题上（真的那行，或吸在顶上的那条）就开合这一段；按在滚动条、别的行上不管。返回是不是标题。</summary>
        internal bool PressAt(Point p, bool twice = false)
        {
            if (!(Under(p) is Visual hit) || Up<ScrollBar>(hit) != null) return false;
            if (_sticky != null && (ReferenceEquals(hit, _sticky) || _sticky.IsAncestorOf(hit))) { PressSticky(twice); return true; }
            if (!(Up<ListViewItem>(hit)?.DataContext is Row r) || !r.IsSection) return false;
            Press(r, twice); return true;
        }

        /// <summary>点标题：没有双击动作的表，连着点几下就开合几下，不把第二下吞掉。</summary>
        void Press(Row r, bool twice)
        {
            if (twice && SectionActivated != null) SectionActivated(r); else SectionClicked?.Invoke(r);
        }

        Row _hoverRow;
        void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (_pressed && DragSelect)
            {
                if (e.LeftButton != MouseButtonState.Pressed) { EndDrag(); return; }
                // 按纵坐标找行（鼠标横向拖出表、快速甩出上下边界都照样跟；出界就停在首 / 末可见行并自动滚）
                _dragY = e.GetPosition(List).Y;
                DragAt(_dragY);
                return;
            }
            var item = Up<ListViewItem>(e.OriginalSource as DependencyObject);
            var r = item?.DataContext as Row;
            if (!ReferenceEquals(r, _hoverRow)) { _hoverRow = r; Hover?.Invoke(r); }
        }

        void OnDragDown(object sender, MouseButtonEventArgs e)
        {
            if (!DragSelect || e.ClickCount > 1) return;
            var src = e.OriginalSource as DependencyObject;
            if (Up<ScrollBar>(src) != null || !(Up<ListViewItem>(src)?.DataContext is Row r) || r.IsSection || OnCellButton(e)) return;
            _pressed = true;
            // 原生 ListBox 点行时会抓 SubTree 捕获；没抓到就自己抓，保证鼠标出了表也收得到移动
            Dispatcher.BeginInvoke(new Action(() => { if (_pressed && Mouse.Captured == null) List.CaptureMouse(); }), System.Windows.Threading.DispatcherPriority.Input);
        }

        /// <summary>拖到纵坐标 y（相对表格）处的行。</summary>
        void DragAt(double y)
        {
            var sv = FindScroll();
            RowsBand(out double top, out double bottom);
            double edge = y < top ? y - top : y > bottom ? y - bottom : 0;
            double probe = Math.Max(top + 2, Math.Min(bottom - 2, y));
            var hit = Under(new Point(Math.Min(24, Math.Max(2, List.ActualWidth / 2)), probe));
            var row = Up<ListViewItem>(hit)?.DataContext as Row;
            if (row != null && !row.IsSection) DragTo(row);
            // 出界：开自动滚（每帧按出界距离滚，越远越快），回到表内就停
            if (edge != 0 && sv != null)
            {
                if (_edgeScroll == null)
                {
                    _edgeScroll = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(8) };
                    _edgeScroll.Tick += (s2, e2) =>
                    {
                        var v = FindScroll();
                        if (!_pressed || v == null) { _edgeScroll.Stop(); return; }
                        RowsBand(out double t2, out double b2);
                        double d = _dragY < t2 ? _dragY - t2 : _dragY > b2 ? _dragY - b2 : 0;
                        if (d == 0) { _edgeScroll.Stop(); return; }
                        v.ScrollToVerticalOffset(v.VerticalOffset + Math.Sign(d) * Math.Min(60, 4 + Math.Abs(d) * 0.6));
                        v.UpdateLayout();
                        DragAt(_dragY);
                    };
                }
                if (!_edgeScroll.IsEnabled) _edgeScroll.Start();
            }
        }

        /// <summary>行区域（表头下面那块可滚的内容区）在表格坐标里的上下边界。</summary>
        void RowsBand(out double top, out double bottom)
        {
            top = 0; bottom = List.ActualHeight;
            var sv = FindScroll();
            if (sv?.Template?.FindName("PART_ScrollContentPresenter", sv) is FrameworkElement p && p.IsVisible)
            {
                top = p.TranslatePoint(new Point(0, 0), List).Y;
                bottom = top + p.ActualHeight;
            }
        }

        /// <summary>拖动时切到这一行（也给性能测试直接调用，走和真拖动同一条路）。</summary>
        public void DragTo(Row r)
        {
            if (r == null || r.IsSection || ReferenceEquals(List.SelectedItem, r)) return;
            _dragging = true;
            List.SelectedItem = r;
        }

        void EndDrag()
        {
            _pressed = false;
            _edgeScroll?.Stop();
            if (List.IsMouseCaptured) List.ReleaseMouseCapture();
            if (!_dragging) return;
            _dragging = false;
            if (List.SelectedItem is Row r && List.ItemContainerGenerator.ContainerFromItem(r) is ListViewItem it) it.Focus();
            DragEnded?.Invoke();
        }

        /// <summary>性能测试用：结束一次模拟拖动（和松手一样触发 DragEnded）。</summary>
        public void EndDragForTest() { _pressed = true; EndDrag(); }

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

        /// <summary>右下角「回到顶部」（长列表滚离顶部才出现）。</summary>
        public readonly BackToTop TopButton = new BackToTop();

        /// <summary>表格自己的滚动区（性能测试用）。</summary>
        public ScrollViewer Scroller => FindScroll();

        ScrollViewer FindScroll()
        {
            if (List.Template?.FindName("sv", List) is ScrollViewer s) return s;
            return null;
        }

        void Show(Row r) { List.ScrollIntoView(r); Uncover(r); }
        /// <summary>往上滚到某一行时，系统只让它贴着顶边，正好被吸顶的段标题盖住：再让出一行。null = 这时选中的行（方向键往上走）。</summary>
        void Uncover(Row r) => Dispatcher.BeginInvoke(new Action(() =>
        {
            int i = _shown.IndexOf(r ?? Selected);
            if (i < 1 || _stickySv == null || _shown[i].IsSection || !_shown.Any(x => x.IsSection)) return;
            double top = (i - 1) * RowHeight;
            if (_stickySv.VerticalOffset > top) _stickySv.ScrollToVerticalOffset(top);
        }), System.Windows.Threading.DispatcherPriority.Loaded);

        /// <summary>选中并滚到指定行（新增成员后定位用）。</summary>
        public bool Reveal(string id, bool focus = false)
        {
            var r = _shown.FirstOrDefault(x => x.Id == id);
            if (r == null) return false;
            List.SelectedItem = r;
            Show(r);
            if (focus) FocusRow(r);
            return true;
        }

        public void Select(string id, bool scroll = true)
        {
            var r = _shown.FirstOrDefault(x => x.Id == id);
            List.SelectedItem = r;
            if (r != null && scroll) Show(r);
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
        static Brush R(string k) => Kit.B(k);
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
    /// <summary>成长值的颜色，表格、武将面板、详情页都用这一套：低的灰，越高金色越浓，练满（+20）变绿。</summary>
    sealed class GrowFgConv : IValueConverter
    {
        static readonly Brush[] Steps = Enumerable.Range(0, Data.Officer.MaxGrow + 1).Select(Make).ToArray();
        static Brush Make(int g)
        {
            Color low = Color.FromRgb(0x8C, 0x88, 0x7E), mid = Color.FromRgb(0xCD, 0xB3, 0x6A), high = Color.FromRgb(0xF4, 0xB0, 0x3C); double x = (g - 1) / (double)(Data.Officer.MaxGrow - 2);
            Color Mix(Color a, Color b, double k) => Color.FromRgb((byte)(a.R + (b.R - a.R) * k), (byte)(a.G + (b.G - a.G) * k), (byte)(a.B + (b.B - a.B) * k));
            var brush = new SolidColorBrush(g >= Data.Officer.MaxGrow ? Color.FromRgb(0x6F, 0xD4, 0x88) : g < 1 ? low : x < 0.5 ? Mix(low, mid, x * 2) : Mix(mid, high, x * 2 - 1)); brush.Freeze(); return brush;
        }
        public static Brush Of(int grow) => Steps[Math.Max(0, Math.Min(Data.Officer.MaxGrow, grow))];
        public object Convert(object v, Type t, object p, CultureInfo c) => Of(int.TryParse((v as string)?.TrimStart('+'), out int g) ? g : 0);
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
        static readonly Brush Go = Freeze(new SolidColorBrush(Color.FromRgb(0x15, 0x1A, 0x20))), Bad = StatusConv.BadBg;
        static readonly Brush Act = Freeze(new SolidColorBrush(Color.FromRgb(0x1D, 0x1F, 0x25)));
        public static Brush Freeze(Brush b) { b.Freeze(); return b; }
        public object Convert(object v, Type t, object p, CultureInfo c) => (v as string ?? "").StartsWith("去") ? Go : (v as string ?? "").StartsWith("被俘") ? Bad : Act;
        public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }
    sealed class ActionFgConv : IValueConverter
    {
        static readonly Brush Go = ActionBgConv.Freeze(new SolidColorBrush(Color.FromRgb(0x85, 0xAB, 0xC8))), Bad = StatusConv.BadFg;
        static readonly Brush Act = ActionBgConv.Freeze(new SolidColorBrush(Color.FromRgb(0xC1, 0xAF, 0x7E)));
        public object Convert(object v, Type t, object p, CultureInfo c) => (v as string ?? "").StartsWith("去") ? Go : (v as string ?? "").StartsWith("被俘") ? Bad : Act;
        public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>对账状态胶囊的配色：绿=到位，蓝=调动中、在途，红=待办，橙=计划外，金=待替换 / 练成可换（配队页），灰=其它。</summary>
    sealed class StatusConv : IValueConverter
    {
        static Brush F(byte r, byte g, byte b) => ActionBgConv.Freeze(new SolidColorBrush(Color.FromRgb(r, g, b)));
        static readonly Brush[] Bg = { F(0x12, 0x1C, 0x16), F(0x15, 0x1A, 0x20), F(0x23, 0x15, 0x17), F(0x1F, 0x19, 0x12), F(0x1D, 0x1F, 0x25), F(0x19, 0x1B, 0x1F) };
        static readonly Brush[] Fg = { F(0x97, 0xCF, 0x9F), F(0xA3, 0xC3, 0xDA), F(0xF0, 0x93, 0x88), F(0xE6, 0xB5, 0x7A), F(0xD8, 0xC6, 0x93), F(0xA8, 0xA6, 0x9E) };
        readonly bool _bg;
        public StatusConv(bool bg) { _bg = bg; }
        /// <summary>「待办」那档（红）的胶囊配色，给不是状态文字、但要标红的格子用（Row.K = bad）。</summary>
        public static Brush BadBg => Bg[2];
        public static Brush BadFg => Fg[2];
        /// <summary>灰档（平常、不用处理）的胶囊配色。</summary>
        public static Brush PlainBg => Bg[5];
        public static Brush PlainFg => Fg[5];
        /// <summary>行首状态色条（Row.Stripe）：bad = 红，ok = 绿，比胶囊字色深一档，细条上才看得清。</summary>
        public static readonly Brush StripeBad = F(0xC8, 0x68, 0x5E), StripeOk = F(0x67, 0x9D, 0x76);
        public static int Tone(string s)
        {
            s = s ?? "";
            if (s.StartsWith("已到位") || s == "到位" || s.StartsWith("已练成") || s.StartsWith("练成") || s.StartsWith("已解锁")) return 0;
            if (s.StartsWith("无此专长")) return 2;
            if (s == "默认目标") return 4;
            if (s.StartsWith("调动中") || s.StartsWith("在途")) return 1;
            if (s.StartsWith("需调动") || s.StartsWith("不可用") || s.StartsWith("失去") || s.StartsWith("冲突") || s.StartsWith("缺 ")) return 2;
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
        static readonly Brush OkFg = F(0x80, 0xBA, 0x90), OkBar = F(0x67, 0x9D, 0x76), Fg = F(0xCF, 0xB1, 0x6D), Bar = F(0xBD, 0x9A, 0x55), ZeroFg = F(0x84, 0x8A, 0x98);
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
        static readonly Brush Ok = ActionBgConv.Freeze(new SolidColorBrush(Color.FromRgb(0x67, 0x9D, 0x76))), Go = ActionBgConv.Freeze(new SolidColorBrush(Color.FromRgb(0xBD, 0x9A, 0x55)));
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
        static readonly Brush Cur = F(0xD0, 0xAC, 0x5F), Bench = F(0x85, 0xAB, 0xC8), Tgt = F(0x84, 0x8A, 0x98);
        public object Convert(object v, Type t, object p, CultureInfo c) => (v as string) == "current" ? Cur : (v as string) == "bench" ? Bench : Tgt;
        public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>专长等级：S/A 亮金底，B 淡金，C 常规，D 灰。</summary>
    sealed class RankConv : IValueConverter
    {
        static Brush F(byte r, byte g, byte b) => ActionBgConv.Freeze(new SolidColorBrush(Color.FromRgb(r, g, b)));
        static readonly Brush[] Bg = { F(0x2B, 0x23, 0x10), F(0x21, 0x23, 0x29), F(0x1A, 0x1C, 0x21), F(0x16, 0x17, 0x1B) };
        static readonly Brush[] Fg = { F(0xDA, 0xB8, 0x66), F(0xC1, 0xAF, 0x7E), F(0xA5, 0xAC, 0xBA), F(0x84, 0x8A, 0x98) };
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
