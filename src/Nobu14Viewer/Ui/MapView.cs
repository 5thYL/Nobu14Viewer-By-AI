using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 全国地图。陆地不是画死的：由游戏里的街道网铺出来，每段路按它所在领地归谁、最近的城是前线还是后方上色，
    /// 刷新时路口、城、国人众都重读，筑了新城、收拢了国人众就跟着变。
    /// 主要看三件事：哪些是前线（亮、大）、哪些是后方（暗、小）、每座城部署了谁（写在城名旁边，最大兵力在下面）。
    /// 滚轮缩放、拖动平移；悬停 / 点城；Moves 画调动箭头。
    ///
    /// 画面切成小块（MapTiles）：每块直接按当前缩放画，画过的留着，屏幕外一圈由后台先画好，拖动时只搬不画。缩放换了就画新的，不拿旧图拉伸顶着。
    /// 名字的排法只跟缩放有关、整张地图一起排，拖动时绝不会换地方。悬停、选中只在最上面盖那一座城的圈和名字。
    /// </summary>
    public sealed class MapView : FrameworkElement
    {
        /// <summary>一条调动：从哪座城到哪座城、几个人。Going = 调动中（蓝），否则还需调动（朱红）。</summary>
        public sealed class Move { public Castle From, To; public int N; public bool Going; }
        /// <summary>图上能点的一样东西：城，或（「筑城」图层）能筑城的地点，这时 C = null。</summary>
        sealed class Node
        {
            public Castle C; public MapNode M; public Point P; public string Role; public int Ready; public PlanFit Fit; public HashSet<District> Ups, Stuck; public (string text, bool bad) Tag = ("", false);
            /// <summary>没过筛选。</summary>
            public bool Off;
            /// <summary>收拢国人众以后才能筑。</summary>
            public bool Later;
            /// <summary>在其他势力的领地里，攻下以后才能筑。</summary>
            public bool Foe;
            /// <summary>用地被分城占着，撤了那座城才能筑。</summary>
            public bool Held;
            public int Key => C != null ? C.Idx : -1 - M.Id; public string Name => C != null ? C.Name : M.Name;
        }

        List<Node> _nodes = new List<Node>();
        Dictionary<int, Node> _byIdx = new Dictionary<int, Node>();
        /// <summary>「筑城」图层上能筑城的地点，块数少的在前（先画，大的压在上面）。</summary>
        List<Node> _spots = new List<Node>();
        Geo _geo = new Geo(null);
        Dictionary<int, int> _area = new Dictionary<int, int>();
        public List<Move> Moves = new List<Move>();
        public Func<Castle, string> RoleOf = c => null;
        public Func<Castle, bool> Issue = c => false;
        /// <summary>势力叫什么（「势力」图层写在各家的地盘上）。</summary>
        public Func<int, string> ForceName = f => "";
        /// <summary>过不过得了筛选；过不了的只剩一个暗点，不写字，鼠标停上去照样看得到。</summary>
        public Func<Castle, bool> Pass = c => true;
        /// <summary>城 → 能升级的区块数。</summary>
        public Func<Castle, int> ReadyOf = c => 0;
        /// <summary>已开发的区块和规划合不合（「规划」图层）。</summary>
        public Func<Castle, PlanFit> FitOf = c => null;
        /// <summary>城 → 能升级的区块。</summary>
        public Func<Castle, IEnumerable<District>> UpsOf = c => new District[0];
        public HashSet<int> Sites = new HashSet<int>(), LaterSites = new HashSet<int>(), FoeSites = new HashSet<int>();
        /// <summary>撤除分城后才能筑的地点 → 要撤的城在哪个路口。</summary>
        public Dictionary<int, List<int>> HeldSites = new Dictionary<int, List<int>>();
        /// <summary>全部可能筑城的地点，判断互斥用（不管现在显示哪几种）。</summary>
        public HashSet<int> AllSites = new HashSet<int>();
        /// <summary>巡察能找到的东西（捷径、矿山）。</summary>
        public List<Clue> Finds = new List<Clue>();
        public int? Player;
        /// <summary>role 前线 / 后方；troops 最大兵力；build 可升级；force 势力；site 筑城（能筑的地点最多几块，已有的城退到后面）。</summary>
        public string Layer = "role";
        /// <summary>选中的可筑城地点：圈出来，用地和它重叠、只能二选一的地点打叉。null = 没有。</summary>
        public MapNode Site
        {
            get => _site;
            set { if (_site == value) return; _site = value; if (value != null) _sel = null; if (_data != null) { _data.Site = value; _data.Rivals = RivalsNow(); } Forget(); Top(); Frame(); }
        }
        MapNode _site;
        HashSet<int> RivalsNow() => _site == null ? new HashSet<int>() : HeldSites.TryGetValue(_site.Id, out var by) ? new HashSet<int>(_geo.Rivals(_site, new HashSet<int>(AllSites.Concat(HeldSites.Keys))).Select(n => n.Id).Concat(by)) : new HashSet<int>(_geo.Rivals(_site, AllSites).Select(n => n.Id));

        double _zoom = 1; Point _center; bool _fitted;
        /// <summary>自己拖过、缩放过或跳到了某座城：不再自动对准。_all = 现在停在「全国」。</summary>
        bool _touched, _all;
        Node _hot; int? _sel;
        Point? _drag; Point _dragCenter; bool _moved;
        public event Action<Castle> Picked, Opened; public event Action<MapNode> SitePicked, SiteOpened;
        /// <summary>鼠标停在哪座城或哪个可筑城的地点上（另一个是 null）；都是 null = 移开了。</summary>
        public event Action<Castle, MapNode> Hover;
        /// <summary>鼠标停在哪个没探明的标记上，null = 移开了。</summary>
        public event Action<Clue> HoverClue; Clue _clue;
        /// <summary>鼠标停在城上时每动一下；画面挪了或缩放了；点了空地。</summary>
        public event Action<Point> Pointer; public event Action ViewMoved, Cleared;
        /// <summary>城名下面的小牌：部署到这里的配队。</summary>
        public Func<Castle, (string text, bool bad)> TagOf = _ => ("", false);
        public int? Selected { get => _sel; set { if (value != null) Site = null; if (_sel != value) { _sel = value; Top(); Frame(); } } }
        public int Count => _nodes.Count;

        public MapView()
        {
            ClipToBounds = true; Focusable = false;
            foreach (var v in new[] { _near, _mark, _over, _corner }) AddVisualChild(v);
            RenderOptions.SetBitmapScalingMode(_near, BitmapScalingMode.NearestNeighbor);
            _settle.Tick += (s, e) => { _settle.Stop(); Land(); };
            IsVisibleChanged += (s, e) => { if (IsVisible) Frame(); else Close(); };
            SizeChanged += (s, e) => { Close(); bool hold = _hold; _hold = false; if (hold) { _center.X += (ActualWidth - e.PreviousSize.Width) / 2 / S; Moved(); } else if (_all) FitAll(); else if (!_touched) FitOwn(); else Moved(); Corners(); };   // 没自己拖过 / 缩放过，窗口变大小就重新对准
        }

        long _stamp; object _list;
        /// <summary>换数据。stamp = 影响上色的东西（定位、能升级）的指纹，和上次一样、数据也没重读就不重画。</summary>
        public void SetWorld(Geo geo, List<Castle> castles, Dictionary<int, int> areaForce, long stamp)
        {
            if (ReferenceEquals(geo, _geo) && ReferenceEquals(castles, _list) && stamp == _stamp && _nodes.Count > 0) return;
            if (!ReferenceEquals(geo, _geo) || !ReferenceEquals(castles, _list)) { _realms = null; _base = new Owned(); }
            _stamp = stamp; _list = castles;
            _geo = geo; _area = areaForce;
            var at = geo.Map.Nodes.Where(n => n.Castle >= 0).GroupBy(n => n.Castle).ToDictionary(g => g.Key, g => g.First());
            _nodes = new List<Node>(); _byIdx = new Dictionary<int, Node>();   // 后台可能还在排旧的字，不能就地清空
            foreach (var c in castles)
                if (at.TryGetValue(c.Idx, out var m)) { var n = new Node { C = c, M = m, P = new Point(m.X, m.Y) }; _nodes.Add(n); _byIdx[c.Idx] = n; }
            _hot = null; _placed = new Dictionary<int, Rect>(); if (_site != null) _site = geo.Node.TryGetValue(_site.Id, out var again) ? again : null; Redraw();
            if (!_fitted) FitOwn();
        }
        // ---------------- 分层 ----------------
        sealed class Layer2 : DrawingVisual { protected override HitTestResult HitTestCore(PointHitTestParameters p) => null; }   // 鼠标都归 MapView 自己算
        /// <summary>_near 整幅地图；_mark 选中、_over 悬停的城；_corner 四个圆角。</summary>
        readonly Layer2 _near = new Layer2(), _mark = new Layer2(), _over = new Layer2(), _corner = new Layer2();
        protected override int VisualChildrenCount => 4;
        protected override Visual GetVisualChild(int i) => i == 0 ? _near : i == 1 ? _mark : i == 2 ? _over : _corner;
        readonly DispatcherTimer _settle = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(90) };
        /// <summary>true = 不直接送屏，全走 WPF（截图用）。</summary>
        internal static bool Sync;

        /// <summary>数据或图层变了。</summary>
        public void Redraw() { _data = null; _plates.Clear(); _hot = null; Spots(); Top(); Frame(); }
        bool _hold; double _spare;
        /// <summary>
        /// 右侧抽屉收起时，地图多铺出来多宽。多出来的不算进比例：收起、展开时看着的地方不动，城的大小、写哪些名字都一样，只是右边多露一截。
        /// 在宽度真的变之前调用。
        /// </summary>
        public void Spare(double extra) { if (_spare == extra) return; _spare = extra; _hold = ActualWidth > 50; }
        void Moved() { if (!IsVisible) return; Frame(); ViewMoved?.Invoke(); }

        // ---------------- 画整幅地图 ----------------
        /// <summary>最近几个缩放画过的块：缩出去再放回来不用重画。数据或图层一变全部作废。</summary>
        readonly List<(double zoom, double k, double s, MapTiles t)> _sheets = new List<(double, double, double, MapTiles)>(); Scene _sheetsFor; const int Sheets = 6;
        (MapTiles t, double zoom, int x, int y, int w, int h) _mapKey; int _mapNo;
        internal void Forget() { foreach (var x in _sheets) x.t.Dispose(); _sheets.Clear(); _mapKey = default; }
        MapTiles SheetOf(double k)
        {
            if (!ReferenceEquals(Data(), _sheetsFor)) { Forget(); _sheetsFor = _data; }
            double s = S, z = _zoom; int i = _sheets.FindIndex(x => x.zoom == z && x.k == k && x.s == s); if (i == 0) return _sheets[0].t;
            var one = i > 0 ? _sheets[i] : (z, k, s, new MapTiles(Rgb(Ground), ink => List(ink, z, s, k))); if (i > 0) _sheets.RemoveAt(i);
            _sheets.Insert(0, one); if (_sheets.Count > Sheets) { _sheets[Sheets].t.Dispose(); _sheets.RemoveAt(Sheets); } return one.Item4;
        }
        void List(Ink ink, double zoom, double s, double k)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew(); var laid = Lay(_data, zoom, s, k); MsLay += sw.Elapsed.TotalMilliseconds; new Painter(_data, _words, zoom, s).Compose(ink, k, laid); MsList += sw.Elapsed.TotalMilliseconds;
        }
        DirectBlit.Area View() => new DirectBlit.Area(-_mapKey.x, -_mapKey.y, _mapKey.w - _mapKey.x, _mapKey.h - _mapKey.y);
        /// <summary>屏幕外一圈让后台先画好。按下鼠标、拖动、停手时做；滚轮一格格滚的时候不做，那些缩放多半只是路过。</summary>
        void Ahead() { if (!Sync && _mapKey.t != null && IsVisible) _mapKey.t.Ahead(View()); }
        Dictionary<int, Rect> _placed = new Dictionary<int, Rect>();
        /// <summary>窗口左上角到世界原点多少像素。取整：平移永远是整像素，线和字的样子不变，也不发虚。</summary>
        (int x, int y) Origin() { double k = Dpi, s = S; return ((int)Math.Round((ActualWidth / 2 - _center.X * s) * k), (int)Math.Round((ActualHeight / 2 - _center.Y * s) * k)); }
        /// <summary>要看的地方缺的块画齐；画面和上次一样就什么也不做，返回变了没有。</summary>
        bool Paint()
        {
            double k = Dpi; int W = (int)Math.Round(ActualWidth * k), H = (int)Math.Round(ActualHeight * k); if (_nodes.Count == 0 || W < 50 || H < 50) return false;
            var t = SheetOf(k); var (ox, oy) = Origin(); var key = (t, _zoom, ox, oy, W, H); if (key.Equals(_mapKey)) return false;
            MsLay = MsList = 0; var sw = System.Diagnostics.Stopwatch.StartNew(); bool turn = _mapKey.t != t; _mapKey = key; Drew = t.Need(View()); MsInk = sw.Elapsed.TotalMilliseconds - MsList; MsList -= MsLay;
            if (turn) { var laid = Lay(_data, _zoom, S, k); if (_placed != laid.Names) { _placed = laid.Names; _plates.Clear(); } }
            _mapNo++; return true;
        }
        /// <summary>上一次现画了几块（测试用）。</summary>
        internal int Drew; internal MapTiles TilesNow => _mapKey.t;
        /// <summary>上一幅各段用时：排字、列出要画什么、上色，毫秒（压测用）。</summary>
        internal double MsLay, MsList, MsInk;
        /// <summary>整幅地图的像素、左上角离世界原点多少像素；one = 不分给别的线程，重画一遍（测试用）。</summary>
        internal (uint[] px, int w, int h, int x, int y) Shot(bool one = false)
        {
            Paint(); var v = View(); int w = _mapKey.w, h = _mapKey.h; if (one) return (_mapKey.t.Whole(v), w, h, v.X0, v.Y0);
            using (var p = new DirectBlit.Pixels(w, h)) { unsafe { _mapKey.t.Copy(v, new DirectBlit.Area(0, 0, w, h), p.P, w); } return (p.ToArray(), w, h, v.X0, v.Y0); }
        }
        internal double ZoomNow => _zoom;
        /// <summary>只用一个线程画要多久，毫秒（压测用：总共多少活）。</summary>
        internal double Solo() { Paint(); _mapKey.t.Whole(View()); var sw = System.Diagnostics.Stopwatch.StartNew(); _mapKey.t.Whole(View()); return sw.Elapsed.TotalMilliseconds; }

        /// <summary>界面用的排好的字和小图。只有界面线程碰。</summary>
        static Texts _words;
        /// <summary>一个缩放下全部的字放在哪：坐标以世界原点为 (0, 0)，单位和窗口一样（没乘 DPI）。</summary>
        sealed class Laid { public List<(Texts.Word w, Point at)> Say; public List<(Point a, Point b)> Leads = new List<(Point, Point)>(); public Dictionary<int, Rect> Names = new Dictionary<int, Rect>(); }
        /// <summary>排字：永远按整张地图排，只跟缩放有关，和窗口停在哪没关系，拖动时名字不会换地方，也不会忽隐忽现。排过的留着。</summary>
        static Laid Lay(Scene world, double zoom, double s, double k)
        {
            if (_words?.Dpi != k) _words = new Texts(k, true);
            var key = (zoom, s, _words); if (world.Lay.TryGetValue(key, out var hit)) return hit; if (world.Lay.Count > 60) world.Lay.Clear();
            return world.Lay[key] = world.Done.TryGetValue((zoom, s, k), out var made) ? made : LayOut(world, _words, zoom, s);
        }
        static Laid LayOut(Scene world, Texts words, double zoom, double s) { var o = new Laid(); var by = new Painter(world, words, zoom, s) { Leads = o.Leads }; o.Say = by.Words(o.Names); return o; }
        /// <summary>后台备字的几批之间排队用。界面线程绝不能碰：电脑忙的时候后台可能很久轮不到，界面一等就是几秒。</summary>
        internal static readonly object Turn = new object(); static Texts _backWords;
        /// <summary>
        /// 放大以后才会露面的字，趁空闲先画成小图，第一次放大也不用等。
        /// 后台用自己的一份字，做完一样交出去一样（Texts.Ready、Scene.Done），交出去就不再改；界面有现成的就拿，没有就自己做，从不等后台。
        /// </summary>
        void Early(Scene world)
        {
            double k = Dpi, b = Base; if (Sync || b <= 0) return;
            var th = new Thread(() =>
            {
                lock (Turn)
                {
                    if (_backWords?.Dpi != k) _backWords = new Texts(k); int n = 0;
                    foreach (double z in new[] { 1.0, 2.9, 3.5, 4.2, 6.0 })
                    {
                        if (_data != world) return; var all = LayOut(world, _backWords, z, b * z);
                        foreach (var x in all.Say) { if (_data != world) return; x.w.Raster(k); _backWords.Give(x.w); if (++n % 8 == 0) Thread.Sleep(1); }   // 时不时让一让
                        world.Done[(z, b * z, k)] = all;
                    }
                }
            }) { IsBackground = true, Name = "备字" };   // 不降优先级：系统画图内部也有锁，拿着锁轮不到就会连累界面
            th.SetApartmentState(ApartmentState.STA); th.Start();
        }
        // ---------------- 出一帧 ----------------
        /// <summary>跟着鼠标的信息、固定在城边的卡片、浮在地图上的按钮和图例（直接送屏时让开）。</summary>
        public TipLayer Tip { get => _tip; set { _tip = value; value.Changed = Frame; } }
        TipLayer _tip;
        public FrameworkElement Pin; bool _pinOn; Point _pinAt; DirectBlit.Art _pinArt;
        public readonly List<FrameworkElement> Above = new List<FrameworkElement>();
        /// <summary>卡片放到哪（on = 城在画面里）。</summary>
        public Point PinAt => _pinAt;
        public void PinTo(bool on, Point p) { _pinOn = on; _pinAt = p; Frame(); }
        /// <summary>卡片内容换了：下次要用时重新拍。空闲时先拍好，拖的第一下不用等。</summary>
        public void PinChanged() { _pinArt = null; Land();   // 新卡片只有 WPF 排得出来：马上交回去，不等停手
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => { if (DirectBlit.On && !Sync) PinArt(); })); }
        DirectBlit.Art PinArt()
        {
            if (_pinArt != null) return _pinArt;
            if (Pin == null || !Pin.IsVisible || Pin.ActualWidth < 1 || VisualTreeHelper.GetChildrenCount(Pin) == 0) return null;
            return _pinArt = new DirectBlit.Art(null, new Rect(0, 0, Pin.ActualWidth, Pin.ActualHeight)).Take((Visual)VisualTreeHelper.GetChild(Pin, 0), Dpi);
        }
        /// <summary>直接送屏的上一帧 / WPF 现在画出来的（测试用，拿来逐点比）。</summary>
        internal uint[] LiveFrame() => _back?.ToArray();
        internal uint[] WpfFrame()
        {
            // 直接画控件本身，按它在上级里的位置裁出来
            double k = Dpi; int W = (int)Math.Round(ActualWidth * k), H = (int)Math.Round(ActualHeight * k); var at = VisualTreeHelper.GetOffset(this); int x = (int)Math.Round(at.X * k), y = (int)Math.Round(at.Y * k);
            var rt = new RenderTargetBitmap(x + W, y + H, 96 * k, 96 * k, PixelFormats.Pbgra32); rt.Render(this); var o = new uint[W * H]; rt.CopyPixels(new Int32Rect(x, y, W, H), o, W * 4, 0); return o;
        }
        double Dpi => VisualTreeHelper.GetDpi(this).PixelsPerDip;

        int _act; bool _want, _live; DirectBlit.Canvas _back; DirectBlit.Target _screen;
        DirectBlit.Area _liveBox;
        /// <summary>一次鼠标动作里会改好几样（位置、名牌、信息），都改完只出一帧。</summary>
        void Act(Action a)
        {
            _act++; try { a(); } finally { _act--; }
            if (_act > 0 || !_want) return;
            _want = false;
            if (Direct()) { _settle.Stop(); _settle.Start(); } else Commit();
        }
        void Frame() { if (_act > 0) _want = true; else if (!_live || !Direct()) Commit(); }
        /// <summary>停手了：WPF 画出同一幅画面接回去。</summary>
        internal void Land() { if (!_live) return; Close(); Commit(); Ahead(); }
        void Close() { _live = false; _screen?.Dispose(); _screen = null; }

        /// <summary>直接送屏。用不了（有显卡加速、窗口还没好）返回 false。</summary>
        bool Direct()
        {
            if (!DirectBlit.On || Sync || !IsVisible || _nodes.Count == 0) return false;
            double k = Dpi; int W = (int)Math.Round(ActualWidth * k), H = (int)Math.Round(ActualHeight * k); if (W < 50 || H < 50) return false;
            if (_back == null || _back.W != W || _back.H != H) { _back?.Dispose(); _back = new DirectBlit.Canvas(W, H); Close(); }
            bool first = !_live; if (first && (_screen = DirectBlit.Target.Of(this, k, 12, Above.Concat(DirectBlit.Above))) == null) return false;
            _live = true;

            long t0 = System.Diagnostics.Stopwatch.GetTimestamp(); double Since() { long t = System.Diagnostics.Stopwatch.GetTimestamp(); double ms = (t - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; t0 = t; return ms; }
            bool fresh = Paint(); DirectBlit.MsMap = Since();
            // 浮在上面的几小块：放哪、占多大
            var top = new List<(DirectBlit.Art a, int x, int y)>(4); var box = default(DirectBlit.Area);
            void Put(DirectBlit.Art a, double x, double y) { if (a == null) return; var z = (a, x: (int)Math.Round(x * k), y: (int)Math.Round(y * k)); top.Add(z); box = box.Join(new DirectBlit.Area(z.x, z.y, z.x + a.W, z.y + a.H)); }
            foreach (var n in new[] { _markOn, _overOn }) if (n != null) { var a = PlateOf(n).Raster(k); var p = At(n.P); Put(a, p.X + a.Box.X, p.Y + a.Box.Y); }
            if (_pinOn) Put(PinArt(), _pinAt.X, _pinAt.Y);
            if (_tip?.Now != null) Put(_tip.Now.Art.Raster(k), _tip.Box.X, _tip.Box.Y);

            // 地图没动就只重画浮层碰过的地方
            var all = new DirectBlit.Area(0, 0, W, H); var cut = first || fresh ? all : box.Join(_liveBox).Cut(all); _liveBox = box;
            DirectBlit.MsTop = Since(); if (cut.Empty) return true;
            unsafe { _mapKey.t.Copy(View(), cut, _back.P, W); }
            foreach (var (a, x, y) in top) DirectBlit.Blend(a, _back, x, y, cut);
            DirectBlit.MsMix = Since(); bool ok = _screen.Show(_back, cut); DirectBlit.MsShow = Since(); if (ok) return true;
            Close(); return false;
        }

        WriteableBitmap _shot; int _shotNo = -1; DirectBlit.Art _markArt, _overArt;
        /// <summary>让 WPF 画成现在的样子：地图重画过才换，其余只挪。</summary>
        void Commit()
        {
            Paint();
            if (_mapKey.t != null && _shotNo != _mapNo)
            {
                if (_shot == null || _shot.PixelWidth != _mapKey.w || _shot.PixelHeight != _mapKey.h || Math.Abs(_shot.DpiX - 96 * Dpi) > 0.01)
                {
                    _shot = new WriteableBitmap(_mapKey.w, _mapKey.h, 96 * Dpi, 96 * Dpi, PixelFormats.Bgr32, null);
                    using (var d = _near.RenderOpen()) d.DrawImage(_shot, new Rect(0, 0, _shot.Width, _shot.Height));
                }
                var whole = new DirectBlit.Area(0, 0, _mapKey.w, _mapKey.h); _shot.Lock(); try { unsafe { _mapKey.t.Copy(View(), whole, (uint*)_shot.BackBuffer, _shot.BackBufferStride / 4); } _shot.AddDirtyRect(new Int32Rect(0, 0, _mapKey.w, _mapKey.h)); } finally { _shot.Unlock(); }
                _shotNo = _mapNo;
            }
            Stick(_mark, _markOn, ref _markArt); Stick(_over, _overOn, ref _overArt);
            _tip?.Apply();
            if (Pin != null)
            {
                Pin.Visibility = (Pin as ContentControl)?.Content == null ? Visibility.Collapsed : _pinOn ? Visibility.Visible : Visibility.Hidden;
                var at = (TranslateTransform)Pin.RenderTransform; if (at.X != _pinAt.X) at.X = _pinAt.X; if (at.Y != _pinAt.Y) at.Y = _pinAt.Y;
            }
        }
        void Stick(DrawingVisual v, Node n, ref DirectBlit.Art shown)
        {
            var a = n == null || ActualWidth < 50 ? null : PlateOf(n);
            if (a != shown) { shown = a; using (var d = v.RenderOpen()) if (a != null) d.DrawDrawing(a.Draw); }
            if (a == null) return;
            double k = Dpi; var p = At(n.P); p = new Point(Math.Round((p.X + a.Box.X) * k) / k - a.Box.X, Math.Round((p.Y + a.Box.Y) * k) / k - a.Box.Y);
            if (v.Transform is TranslateTransform m && !m.IsFrozen) { m.X = p.X; m.Y = p.Y; } else v.Transform = new TranslateTransform(p.X, p.Y);
        }

        /// <summary>一家势力：叫什么、几座城、最大兵力合计、名字写在哪座城一带（到自家各城最近的那座）、什么颜色。</summary>
        internal sealed class Realm { public int F, N; public string Name; public long Troops; public Point At; public Color Tone; }
        /// <summary>按城数从多到少。相邻的两家不同色：每座城看最近的几座，是别家的就算相邻。</summary>
        List<Realm> Realms()
        {
            if (_realms != null && _realmsFor == Player) return _realms; _realmsFor = Player;
            var by = _nodes.Where(n => n.C.Force >= 0).GroupBy(n => n.C.Force).ToDictionary(g => g.Key, g => g.ToList()); var near = by.Keys.ToDictionary(f => f, f => new HashSet<int>());
            foreach (var n in _nodes.Where(n => n.C.Force >= 0))
                foreach (var o in _nodes.Where(o => o != n && o.C.Force >= 0).Nearest(7, o => (o.P - n.P).LengthSquared)) if (o.C.Force != n.C.Force) { near[n.C.Force].Add(o.C.Force); near[o.C.Force].Add(n.C.Force); }
            var l = by.Select(g => new Realm { F = g.Key, N = g.Value.Count, Name = ForceName(g.Key), Troops = g.Value.Sum(n => n.C.Troops), At = g.Value.OrderBy(a => g.Value.Sum(b => (a.P - b.P).Length)).First().P }).OrderByDescending(r => r.N).ThenByDescending(r => r.Troops).ThenBy(r => r.F).ToList();
            var got = new Dictionary<int, int>();
            foreach (var r in l)
            {
                if (r.F == Player) { r.Tone = Res("Gold"); continue; }
                int k = Enumerable.Range(0, Others.Length).OrderBy(i => near[r.F].Count(f => got.TryGetValue(f, out int c) && c == i)).ThenBy(i => got.Values.Count(c => c == i)).ThenBy(i => (i + Others.Length - r.F % Others.Length) % Others.Length).First();
                got[r.F] = k; r.Tone = Others[k];
            }
            return _realms = l;
        }
        List<Realm> _realms; int? _realmsFor;
        /// <summary>每段路、每块地归哪座城：读一次数据算一次，换图层、筛选、改定位都接着用。第一次画的时候填。</summary>
        sealed class Owned { public Holding Land; public Castle[] Who; public Painter.Way[] Ways; public int? Player; }
        Owned _base = new Owned();
        internal List<Realm> RealmsNow => Data().Realms;

        volatile Scene _data; Texts _uiText;
        /// <summary>备好要画的数据：定位、部署、能升级这些先问好，画的时候不再碰 Store。</summary>
        Scene Data()
        {
            if (_data != null) return _data;
            foreach (var n in _nodes)
            {
                n.Role = RoleOf(n.C); n.Ready = ReadyOf(n.C); n.Tag = TagOf(n.C); n.Off = Layer != "site" && !Pass(n.C);
                n.Ups = Player != null && n.C.Force == Player ? new HashSet<District>(UpsOf(n.C)) : null; n.Fit = null; n.Stuck = null;
                // 「规划」图层：和「可升级」同一种画法，数的是要改的块；现在改不了的另外描灰边，不报警
                if (Layer == "fit" && Player != null && n.C.Force == Player && FitOf(n.C) is PlanFit f) { n.Fit = f; n.Ready = f.Bad; n.Ups = new HashSet<District>(f.Off.Where(x => x.Why != PlanFit.Kind.Held).Select(x => x.D)); n.Stuck = new HashSet<District>(f.Off.Where(x => x.Why == PlanFit.Kind.Held).Select(x => x.D)); }
                else if (Layer == "fit") { n.Ready = 0; n.Ups = null; }
            }
            bool plan = Layer == "site";
            _data = new Scene { Owned = _base, Geo = _geo, Nodes = _nodes, ByIdx = _byIdx, Area = _area, Player = Player, Layer = Layer, Spots = _spots, Site = _site, Rivals = RivalsNow(), Finds = Layer == "role" ? Finds : new List<Clue>(), Realms = Layer == "force" ? Realms() : new List<Realm>(), Moves = plan ? new List<Move>() : Moves, Max = _nodes.Count > 0 ? _nodes.Max(n => (double)n.C.Troops) : 1 }; Early(_data); return _data;
        }
        /// <summary>路口画在哪里：城、筑好会有区块的地点在自己的位置，别的就在路上。</summary>
        static Point Seat(MapNode n) => n.Castle >= 0 || n.Size > 0 ? new Point(n.X, n.Y) : new Point(n.RoadX, n.RoadY);
        void Spots()
        {
            _spots = Layer != "site" ? new List<Node>() : Sites.Concat(LaterSites).Concat(FoeSites).Concat(HeldSites.Keys).Select(i => _geo.Node.TryGetValue(i, out var m) ? new Node { M = m, P = Seat(m), Later = LaterSites.Contains(i), Foe = FoeSites.Contains(i), Held = HeldSites.ContainsKey(i) } : null).Where(n => n != null)
                .OrderBy(n => n.Later || n.Foe || n.Held ? 0 : 1).ThenBy(n => n.M.Size).ThenBy(n => n.M.Cells).ToList();
        }
        Painter Brushy() => new Painter(Data(), _uiText ?? (_uiText = new Texts(Dpi)), _zoom, S);
        Node _markOn, _overOn; readonly Dictionary<int, DirectBlit.Art> _plates = new Dictionary<int, DirectBlit.Art>();
        void Top()
        {
            _markOn = _site != null ? _spots.FirstOrDefault(n => n.M == _site) : _sel is int i && _byIdx.TryGetValue(i, out var z) ? z : null; _overOn = _hot == _markOn ? null : _hot;
        }
        /// <summary>悬停和选中的城：圈，加一块垫底的名牌（盖住图上原来的名字）。原点在城上；缩放了（名字的位置会变）才重画。</summary>
        DirectBlit.Art PlateOf(Node n)
        {
            if (_plates.TryGetValue(n.Key, out var hit)) return hit;
            var g = new DrawingGroup(); Rect box;
            using (var dc = g.Open())
            {
                var pt = Brushy(); double r = pt.Radius(n) + 7;
                dc.DrawEllipse(null, Ring, new Point(0, 0), r, r); box = new Rect(-r - 1, -r - 1, 2 * r + 2, 2 * r + 2);
                // 和图上同样的排法，三样都写全
                var (name, num) = Words(n, pt); var tag = pt.TagWord(n); Size? sNum = num == null ? (Size?)null : new Size(num.Width, num.Height), sTag = tag == null ? (Size?)null : new Size(tag.W, tag.H);
                bool had = _placed.TryGetValue(n.Key, out var old); double side = !had || old.Left > 0 ? 0 : old.Right <= 0 ? 1 : 0.5; bool first = pt.TagFirst && n.C != null;
                var set = Painter.Set(new Size(name.Width, name.Height), first ? sTag : sNum, first ? sNum : sTag, side); double tw = set.Size.Width, th = set.Size.Height;
                var at = had ? new Point(side == 1 ? old.Right - tw : side == 0 ? old.Left : old.X + (old.Width - tw) / 2, old.Y + (old.Height - th) / 2) : new Point(11, -set.Line / 2);
                var plate = new Rect(at, set.Size); if (had) plate.Union(old);
                plate.Inflate(5, 2); box.Union(Rect.Inflate(plate, 1, 1));
                dc.DrawRoundedRectangle(Back, Edge, plate, 5, 5);
                dc.DrawText(name, at + (Vector)set.Name);
                if (num != null) dc.DrawText(num, at + (Vector)(first ? set.Below : set.Beside));
                if (tag != null) { dc.PushTransform(new TranslateTransform(at.X + (first ? set.Beside : set.Below).X, at.Y + (first ? set.Beside : set.Below).Y)); tag.Paint(dc); dc.Pop(); }
            }
            g.Freeze(); double x0 = Math.Floor(box.X), y0 = Math.Floor(box.Y);
            return _plates[n.Key] = new DirectBlit.Art(g, new Rect(x0, y0, Math.Ceiling(box.Right) - x0, Math.Ceiling(box.Bottom) - y0));
        }
        (FormattedText name, FormattedText num) Words(Node n, Painter pt)
        {
            string s = pt.Number(n, true);
            return (_uiText.Plain(n.Name, 14, Kit.B("Fg"), true), s.Length > 0 ? _uiText.Plain(s, 13.5, pt.NumFg(n), true, true) : null);
        }
        /// <summary>空闲时先把名牌的字排好。</summary>
        internal void Warm(Castle c) { if (_byIdx.TryGetValue(c.Idx, out var n) && ActualWidth > 50) Words(n, Brushy()); }
        /// <summary>圆角不用裁剪（非矩形裁剪在软件渲染里要整屏多合成一遍），四个角盖上页面底色。</summary>
        void Corners()
        {
            double W = ActualWidth, H = ActualHeight; const double r = 12;
            using (var dc = _corner.RenderOpen())
                foreach (var (x, y, sx, sy) in new[] { (0.0, 0.0, 1, 1), (W, 0.0, -1, 1), (0.0, H, 1, -1), (W, H, -1, -1) })
                {
                    var g = new StreamGeometry();
                    using (var c = g.Open()) { c.BeginFigure(new Point(x, y), true, true); c.LineTo(new Point(x + sx * r, y), false, false); c.ArcTo(new Point(x, y + sy * r), new Size(r, r), 0, false, sx * sy > 0 ? SweepDirection.Counterclockwise : SweepDirection.Clockwise, false, false); }
                    g.Freeze(); dc.DrawGeometry(Kit.B("Bg"), null, g);
                }
        }

        // ---------------- 视图 ----------------
        double Base => Math.Min((ActualWidth - _spare) / 760000, ActualHeight / 420000);
        double S => Base * _zoom;
        Point At(Point w) { var (x, y) = Origin(); return new Point(x / Dpi + w.X * S, y / Dpi + w.Y * S); }
        Point World(Point s) { var (x, y) = Origin(); return new Point((s.X - x / Dpi) / S, (s.Y - y / Dpi) / S); }

        void Fit(List<Node> ns, double pad)
        {
            if (ns.Count == 0 || ActualWidth < 50 || ActualHeight < 50) return;
            Fit(ns.Min(n => n.P.X), ns.Max(n => n.P.X), ns.Min(n => n.P.Y), ns.Max(n => n.P.Y), pad);
        }
        void Fit(double x0, double x1, double y0, double y1, double pad)
        {
            if (ActualWidth < 50 || ActualHeight < 50) return; x0 -= pad; x1 += pad; y0 -= pad; y1 += pad;
            Unhover(); _center = new Point((x0 + x1) / 2, (y0 + y1) / 2);
            _zoom = Math.Max(0.6, Math.Min(14, Math.Min(ActualWidth / (x1 - x0), ActualHeight / (y1 - y0)) / Base));
            _fitted = true; Moved();
        }
        public void FitOwn()
        {
            _touched = _all = false; var own = _nodes.Where(n => Player != null && n.C.Force == Player).ToList(); Fit(own.Count > 0 ? own : _nodes, 18000);
        }
        public void FitAll()
        {
            // 照海岸线算，不照城：最东边的城离海还有一段，照城算会切掉一条
            _touched = _all = true; var p = _geo?.Map.Borders.Where(b => b.P != null).SelectMany(b => b.P.Select((v, i) => (v, x: i % 2 == 0))).ToList(); if (p == null || p.Count == 0) { Fit(_nodes, 20000); return; }
            Fit(p.Where(q => q.x).Min(q => q.v), p.Where(q => q.x).Max(q => q.v), p.Where(q => !q.x).Min(q => q.v), p.Where(q => !q.x).Max(q => q.v), 8000);
        }
        public void Focus(Castle c, double zoom = 5)
        {
            if (c == null || !_byIdx.TryGetValue(c.Idx, out var n)) return;
            _touched = true; _all = false;
            Unhover(); _center = n.P; _zoom = Math.Max(_zoom, zoom); _fitted = true; Act(() => { Site = null; _sel = c.Idx; Top(); Moved(); });
        }
        public void FocusSite(MapNode n)
        {
            _touched = true; _all = false;
            Unhover(); _center = Seat(n); _zoom = Math.Max(_zoom, 7); _fitted = true; Act(() => { Site = n; Moved(); });
        }
        /// <summary>选中一个可筑城的地点；在画面外才挪过去，不改缩放。</summary>
        public void Reveal(MapNode n)
        {
            var p = PointOf(n); if (p.X < 40 || p.Y < 60 || p.X > ActualWidth - 40 || p.Y > ActualHeight - 40) { Unhover(); _touched = true; _all = false; _center = Seat(n); }
            Act(() => { Site = n; Moved(); });
        }
        /// <summary>这个地点在画面上占的地方：圆和旁边的名牌；放大到看得见用地时连整片用地。卡片要让开它。</summary>
        public Rect FootprintOf(MapNode n)
        {
            var p = PointOf(n); var r = new Rect(p.X - 14, p.Y - 14, 184, 28);   // 右边连着名牌
            if (n.Shapes != null && 6000 * S >= 44) foreach (var q in n.Shapes) for (int i = 0; i + 1 < q.Length; i += 2) r.Union(At(new Point(q[i], q[i + 1])));
            return r;
        }
        public Point PointOf(MapNode n) => At(Seat(n));
        /// <summary>陆地在窗口里占的框（测试用）。</summary>
        internal Rect Land0() { var r = Rect.Empty; foreach (var b in _geo.Map.Borders) if (b.P != null) for (int i = 0; i + 1 < b.P.Length; i += 2) r.Union(At(new Point(b.P[i], b.P[i + 1]))); return r; }
        /// <summary>选中一座城；在画面外才挪过去，不改缩放。</summary>
        public void Reveal(Castle c)
        {
            if (c == null || !_byIdx.TryGetValue(c.Idx, out var n)) return;
            var p = At(n.P);
            if (p.X < 40 || p.Y < 60 || p.X > ActualWidth - 40 || p.Y > ActualHeight - 40) { Unhover(); _touched = true; _all = false; _center = n.P; }
            Act(() => { Site = null; _sel = c.Idx; Top(); Moved(); });
        }
        /// <summary>屏幕上某座城的位置（测试用）。</summary>
        public Point PointOf(Castle c) => _byIdx.TryGetValue(c.Idx, out var n) ? At(n.P) : new Point(-1, -1);

        /// <summary>指着的没探明的标记：要指在标记上，而且离它比离城近。</summary>
        Clue HitClue(Point s)
        {
            if (_data == null) return null; Clue best = null; double bd = 11;
            foreach (var f in _data.Finds) if (f.Castle != null) { double d = (At(SpotOf(f)) - s).Length; if (d < bd) { bd = d; best = f; } }
            return best == null || _nodes.Any(n => (At(n.P) - s).Length < bd) ? null : best;
        }
        static Point SpotOf(Clue f) => f.Road != null ? new Point(f.Road.X, f.Road.Y) : new Point(f.Mine.X, f.Mine.Y);
        internal Point PointOf(Clue f) => At(SpotOf(f));

        Node Hit(Point s)
        {
            Node best = null; double bd = double.MaxValue; var w = World(s);
            double reach = Math.Max(18, Math.Min(60, 5000 * S));
            foreach (var n in _nodes.Concat(_spots)) { double d = (n.P - w).Length; if (d < bd && d * S <= (n.C != null || n.M.Size > 0 ? reach : 9)) { bd = d; best = n; } }   // 没有区块的小点要指准了才算，不抢旁边的
            return best;
        }
        /// <summary>图上实际把这座城画在屏幕的哪里：应该和 PointOf 一样（测试用）。</summary>
        internal Point Drawn(Castle c) { var p = _byIdx[c.Idx].P; double s = Base * _mapKey.zoom; return new Point(_mapKey.x / Dpi + p.X * s, _mapKey.y / Dpi + p.Y * s); }
        public Castle HitCastle(Point s) => Hit(s)?.C;

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            ZoomAt(e.GetPosition(this), e.Delta); e.Handled = true;
        }
        // 鼠标操作的实际动作（压测直接调，走的是同一条路）
        internal void ZoomAt(Point s, int delta)
        {
            var w = World(s);
            _touched = true; _all = false; Unhover();
            double z = Math.Max(0.8, Math.Min(16, _zoom * Math.Pow(1.0015, delta))); foreach (var x in _sheets) if (Math.Abs(x.zoom / z - 1) < 1e-9) { z = x.zoom; break; } _zoom = z;   // 滚回刚才那一格：差在小数末尾的算同一个
            _center = new Point(w.X - (s.X - ActualWidth / 2) / S, w.Y - (s.Y - ActualHeight / 2) / S);
            Act(Moved);
        }
        /// <summary>画面自己挪了（拖、缩放、跳到某座城）：鼠标底下已经不是那座城，悬停的信息收起来。</summary>
        void Unhover() { if (_clue != null) { _clue = null; Act(() => HoverClue?.Invoke(null)); } if (_hot != null) { _hot = null; Act(() => { Top(); Frame(); Hover?.Invoke(null, null); }); } }
        internal void DragFrom(Point s) { _drag = s; _dragCenter = _center; _moved = false; Ahead(); }
        internal void DragTo(Point s)
        {
            var v = s - _drag.Value;
            if (v.Length > 4 && !_moved) { _moved = true; Unhover(); }
            if (_moved) { _touched = true; _all = false; _center = new Point(_dragCenter.X - v.X / S, _dragCenter.Y - v.Y / S); Cursor = Cursors.SizeAll; Act(Moved); Ahead(); }
        }
        internal void DragEnd() { _drag = null; Cursor = null; if (_live) { _settle.Stop(); _settle.Start(); } }
        internal void HoverAt(Point s)
        {
            var f = HitClue(s); var h = f != null ? null : Hit(s); if (h == null && _hot == null && f == null && _clue == null) return;
            Act(() =>
            {
                if (f != _clue) { _clue = f; HoverClue?.Invoke(f); if (h == _hot) Cursor = f != null ? Cursors.Hand : null; }
                if (h != _hot) { _hot = h; Cursor = h != null || f != null ? Cursors.Hand : null; Top(); Frame(); if (f == null) Hover?.Invoke(h?.C, h != null && h.C == null ? h.M : null); }
                if (h != null || f != null) Pointer?.Invoke(s);
            });
        }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2) { if (Hit(e.GetPosition(this)) is Node n) { if (n.C != null) Opened?.Invoke(n.C); else SiteOpened?.Invoke(n.M); } return; }
            DragFrom(e.GetPosition(this)); CaptureMouse();
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            var s = e.GetPosition(this);
            if (_drag != null) DragTo(s); else HoverAt(s);
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (_drag == null) return;
            DragEnd(); ReleaseMouseCapture();
            if (!_moved) { if (HitClue(e.GetPosition(this)) is Clue f) Pick(f.Castle); else if (Hit(e.GetPosition(this)) is Node n) { if (n.C != null) Pick(n.C); else Pick(n.M); } else Cleared?.Invoke(); }
        }
        public void Pick(Castle c) { Selected = c.Idx; Picked?.Invoke(c); }
        public void Pick(MapNode n) { Site = n; SitePicked?.Invoke(n); }
        protected override void OnMouseLeave(MouseEventArgs e) { if (_drag == null) Unhover(); }

        // ---------------- 颜色 ----------------
        // 「势力」图层里其他各家的颜色：色相拉开，铺在地上压暗；自己是金色，这里不放相近的黄和橙
        static readonly Color[] Others = { C(0x4C, 0x86, 0xC6), C(0xC0, 0x58, 0x62), C(0x45, 0xA0, 0x7E), C(0x98, 0x62, 0xC8), C(0x86, 0xA4, 0x4A), C(0x3C, 0xA2, 0xB4), C(0xC0, 0x62, 0xA6), C(0x68, 0x72, 0xD2), C(0xA9, 0x76, 0x62), C(0x7C, 0x8C, 0x9E) };
        static readonly Color Ground = C(0x0B, 0x0C, 0x0E), Soil = C(0x17, 0x19, 0x1D);
        static Color C(int r, int g, int b) => Color.FromRgb((byte)r, (byte)g, (byte)b);
        static Color Res(string k) => ((SolidColorBrush)Kit.B(k)).Color;
        static Color Mix(Color a, Color b, double t) => C((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        static readonly System.Collections.Concurrent.ConcurrentDictionary<Color, Brush> _brushes = new System.Collections.Concurrent.ConcurrentDictionary<Color, Brush>();
        /// <summary>同一个颜色永远是同一把刷子：排好的字按刷子找，换一把就得重排。</summary>
        static Brush A(Color c, double a = 1) => _brushes.GetOrAdd(Color.FromArgb((byte)(a * 255), c.R, c.G, c.B), z => { var b = new SolidColorBrush(z); b.Freeze(); return b; });
        static uint Rgb(Color c) => 0xFF000000u | (uint)(c.R << 16 | c.G << 8 | c.B);
        static Pen Pen(Color c, double a, double w)
        {
            var p = new Pen(A(c, a), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            p.Freeze(); return p;
        }
        /// <summary>捷径、未探明的东西、金山、银山。</summary>
        public static readonly Color ShortC = C(0xD9, 0xD3, 0xC4), SeaC = C(0x52, 0x7A, 0x9A), HideC = C(0xE0, 0x8F, 0xD6), GoldC = C(0xF2, 0xC1, 0x3D), SilverC = C(0xC9, 0xD3, 0xE0), LaterC = C(0xB9, 0x9B, 0xD6), HeldC = C(0x62, 0xB4, 0xA6), FoeRim = C(0xD0, 0x62, 0x5C);
        /// <summary>字和标记用的颜色铺成大片会刺眼：地面、区块用暗一档的。</summary>
        static Color Deep(Color c) => C((byte)(c.R * 0.86), (byte)(c.G * 0.86), (byte)(c.B * 0.86));
        static Color FrontC => Res("Gold"); static Color RearC => Res("RearFg");
        /// <summary>其他势力：暗红。和前线的金、后方的蓝是三个不同色系；要分是哪一家看「势力」图层。</summary>
        public static readonly Color FoeC = C(0xA8, 0x4C, 0x48);
        /// <summary>自己的、但未标前线也没标后方的城：中性灰。</summary>
        public static readonly Color NoneC = C(0xA6, 0xAB, 0xB5);
        static readonly Brush Back = A(Ground); static readonly Pen Edge = Pen(C(0x3A, 0x3F, 0x48), 1, 1); static readonly Pen Ring = Pen(C(0xE6, 0xE4, 0xDE), 1, 1.8);
        static readonly Brush FoeFg = A(C(0xC2, 0x94, 0x8E));
        /// <summary>城的底色（测试用）。</summary>
        /// <summary>图上现在写着的字和位置（测试用）。</summary>
        internal List<(string text, Rect at)> Said() => Lay(Data(), _zoom, S, Dpi).Say.Select(x => (x.w.t.Text, new Rect(x.at, new Size(x.w.W, x.w.H)))).ToList();
        public Color LandOf(Castle c) => Brushy().Land(c);
        protected override void OnRender(DrawingContext dc) => dc.DrawRectangle(A(Ground), null, new Rect(0, 0, ActualWidth, ActualHeight));   // 底色，也让鼠标点得到


        /// <summary>一次要画的全部数据，备好以后不再变：后台备字的时候，界面线程照常换数据。</summary>
        sealed class Scene
        {
            public Geo Geo; public List<Node> Nodes; public Dictionary<int, Node> ByIdx; public Dictionary<int, int> Area; public int? Player; public string Layer; public MapNode Site; public HashSet<int> Rivals; public List<Node> Spots;
            public List<Realm> Realms; public List<Clue> Finds; public List<Move> Moves; public double Max; public readonly Dictionary<(double, double, Texts), Laid> Lay = new Dictionary<(double, double, Texts), Laid>();
            /// <summary>后台排好交过来的：缩放、比例、DPI。</summary>
            public readonly System.Collections.Concurrent.ConcurrentDictionary<(double, double, double), Laid> Done = new System.Collections.Concurrent.ConcurrentDictionary<(double, double, double), Laid>();
            public Owned Owned; public Painter.Way[] Ways; public Soil Ground; public List<Node> Order;
        }
        /// <summary>排好的字和画好的小图，留着反复用。界面线程和后台线程各有一份。</summary>
        sealed class Texts
        {
            readonly double _dpi; public double Dpi => _dpi;
            readonly bool _take;
            /// <summary>take = 自己没有的，先看后台有没有做好的。</summary>
            public Texts(double dpi, bool take = false) { _dpi = dpi; _take = take; }
            /// <summary>后台做好、小图也画完了的字。</summary>
            static readonly System.Collections.Concurrent.ConcurrentDictionary<(double, (string, double, Brush, bool, bool)), Word> Ready = new System.Collections.Concurrent.ConcurrentDictionary<(double, (string, double, Brush, bool, bool)), Word>();
            public void Give(Word w) { if (Ready.Count > 6000) Ready.Clear(); Ready[(_dpi, w.Key)] = w; }
            bool Have((string, double, Brush, bool, bool) k, out Word x) { if (_text.TryGetValue(k, out x)) return true; if (!_take || !Ready.TryGetValue((_dpi, k), out x)) return false; _text[k] = x; return true; }
            Word Keep((string, double, Brush, bool, bool) k, Word w) { if (_text.Count > 3000) _text.Clear(); w.Key = k; return _text[k] = w; }
            public FormattedText Txt(string s, double size, Brush b, bool bold, bool num = false) => new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(num ? Parts.NumFont : Kit.GameFont, FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, b, _dpi);

            readonly Dictionary<(string, double, Brush, bool, bool), Word> _text = new Dictionary<(string, double, Brush, bool, bool), Word>();
            /// <summary>排好的字。</summary>
            public sealed class Word
            {
                public FormattedText t; public bool Plate, Bare; DirectBlit.Art _art; public (string, double, Brush, bool, bool) Key;
                public double W => Math.Ceiling(t.Width) + (Plate ? 10 : 0); public double H => Math.Ceiling(t.Height) + (Plate ? 2 : 0);
                /// <summary>小牌：底和字。</summary>
                public void Paint(DrawingContext dc) { dc.DrawRoundedRectangle(A(C(0x22, 0x27, 0x30)), Pen(C(0x4A, 0x52, 0x5E), 1, 1), new Rect(0.5, 0.5, W - 1, H - 1), 4, 4); dc.DrawText(t, new Point(5, 1)); }
                /// <summary>带深色描边的小图，第一次要时才画。原点在字的左上角。</summary>
                public DirectBlit.Art Raster(double k)
                {
                    if (_art != null) return _art;
                    if (Plate)
                    {
                        var pv = new DrawingVisual(); using (var dc = pv.RenderOpen()) Paint(dc);
                        return _art = new DirectBlit.Art(null, new Rect(0, 0, W, H)).Take(pv, k);
                    }
                    var v = new DrawingVisual(); var box = new Rect(-3, -3, Math.Ceiling(t.Width) + 6, Math.Ceiling(t.Height) + 6);
                    using (var dc = v.RenderOpen()) { dc.PushTransform(new TranslateTransform(3, 3)); if (!Bare) dc.DrawGeometry(null, Halo, t.BuildGeometry(new Point(0, 0))); dc.DrawText(t, new Point(0, 0)); }
                    return _art = new DirectBlit.Art(null, box).Take(v, k);
                }
            }
            static readonly Pen Halo = Pen(Ground, 0.85, 3);
            /// <summary>小牌：字垫一块圆角底，和城名分得开。原点在牌子左上角。</summary>
            public Word Tag(string s, Brush b, double size = 11.5)
            {
                var k = ("牌" + s, size, b, false, false); if (Have(k, out var x)) return x;
                var t = Txt(s, size, b, true);
                // 「配队 | 散将」：竖线用暗色，两边只留一点点，不占地方，也不会和旁边的数字「1」看混
                int at = s.IndexOf(" | ", StringComparison.Ordinal); if (at > 0) { t.SetForegroundBrush(A(C(0x86, 0x8E, 0x9C)), at + 1, 1); t.SetFontSize(size * 0.6, at, 1); t.SetFontSize(size * 0.6, at + 2, 1); }
                return Keep(k, new Word { t = t, Plate = true });
            }
            /// <summary>标记里面的一个字：不要描边。</summary>
            public Word Bare(string s, double size, Brush b)
            {
                var k = ("裸" + s, size, b, true, false); if (Have(k, out var x)) return x;
                return Keep(k, new Word { t = Txt(s, size, b, true), Bare = true });
            }
            public Word Cached(string s, double size, Brush b, bool bold, bool num = false)
            {
                var k = (s, size, b, bold, num);
                return Have(k, out var x) ? x : Keep(k, new Word { t = Txt(s, size, b, bold, num) });
            }
            readonly Dictionary<(string, double, Brush, bool, bool), FormattedText> _plain = new Dictionary<(string, double, Brush, bool, bool), FormattedText>();
            /// <summary>不要描边的：省掉算轮廓。</summary>
            public FormattedText Plain(string s, double size, Brush b, bool bold, bool num = false)
            {
                var k = (s, size, b, bold, num); if (_plain.TryGetValue(k, out var x)) return x;
                if (_plain.Count > 3000) _plain.Clear();
                return _plain[k] = Txt(s, size, b, bold, num);
            }
        }

        /// <summary>按一个缩放排字、列出要画的东西。坐标的原点在世界原点。不碰控件。</summary>
        sealed class Painter
        {
            readonly Scene d; readonly Texts _text; readonly double S; public readonly double Zoom;
            readonly Dictionary<int, Color> _tone;
            public Painter(Scene data, Texts text, double zoom, double s) { d = data; _text = text; Zoom = zoom; S = s; _tone = data.Realms.ToDictionary(r => r.F, r => r.Tone); }
            Point At(Point w) => new Point(w.X * S, w.Y * S);
            /// <summary>看开发、筑城、势力时，配队不是要看的，不画。</summary>
            /// <summary>数区块的两个图层：可升级几块、要改几块。</summary>
            bool Plots => d.Layer == "build" || d.Layer == "fit";
            Color Hot => Res(d.Layer == "fit" ? "Alert" : "Live");
            bool Calm => Plots || d.Layer == "site" || d.Layer == "force";
            bool Own(Castle c) => d.Player != null && c != null && c.Force == d.Player;
            string Role(Castle c) => d.ByIdx.TryGetValue(c.Idx, out var n) ? n.Role : null;
            int Ready(Castle c) => d.ByIdx.TryGetValue(c.Idx, out var n) ? n.Ready : 0;
            Color ForceColor(int force) => _tone.TryGetValue(force, out var c) ? c : MapView.C(0x3A, 0x3E, 0x46);

            /// <summary>一座城周围地面的颜色。</summary>
            public Color Land(Castle c)
            {
                if (c == null) return Soil;
                bool own = Own(c);
                if (d.ByIdx.TryGetValue(c.Idx, out var me) && me.Off) return Mix(Soil, own ? NoneC : FoeC, own ? 0.13 : 0.10);
                if (d.Layer == "force") return Mix(Soil, own ? Deep(ForceColor(c.Force)) : ForceColor(c.Force), own ? 0.27 : 0.40);
                if (d.Layer == "troops") return Mix(Soil, own ? Deep(FrontC) : FoeC, 0.04 + 0.60 * Math.Pow(Math.Min(1, c.Troops / d.Max), 0.9));
                if (d.Layer == "fit" && own && Ready(c) == 0 && me?.Fit != null) return Mix(Soil, me.Fit.Held > 0 ? NoneC : Deep(Res("Live")), me.Fit.Held > 0 ? 0.27 : 0.24);
                if (d.Layer == "fit" && own && Ready(c) > 0) return Mix(Soil, Deep(Hot), Math.Min(0.36, 0.16 + 0.03 * Ready(c)));   // 红的淡一些，看久了不刺眼
                if (Plots) return own && Ready(c) > 0 ? Mix(Soil, Deep(Hot), Math.Min(0.6, 0.22 + 0.1 * Ready(c))) : Mix(Soil, C(0x60, 0x66, 0x70), own ? 0.18 : 0.04);
                if (d.Layer == "site") return own ? Mix(Soil, C(0x80, 0x84, 0x8C), 0.16) : Mix(Soil, FoeC, 0.15);
                if (!own) return Mix(Soil, FoeC, 0.20 + 0.06 * (c.Force % 3));   // 深浅略有别，看得出换了一家
                var r = Role(c);
                return r == "front" ? Mix(Soil, Deep(FrontC), 0.27) : r == "rear" ? Mix(Soil, Deep(RearC), 0.27) : Mix(Soil, NoneC, 0.27);   // 没标的和前后方一样亮，只是没有颜色；再暗就像背景了
            }

            /// <summary>图上的字和各自的左上角。整张地图一起排，互相让开；names 记下每座城的名字放在哪（相对城）。</summary>
            public List<(Point a, Point b)> Leads;
            /// <summary>牌子离城标超过几个像素就拉线，免得看成旁边那座城的。</summary>
            void Lead(Node n, Rect z)
            {
                var p = At(n.P); var b = new Point(Math.Max(z.Left, Math.Min(z.Right, p.X)), Math.Max(z.Top, Math.Min(z.Bottom, p.Y))); var v = b - p; double r = Radius(n);
                if (v.Length > r + 7) Leads?.Add((p + v * (r / v.Length), b));
            }
            public List<(Texts.Word w, Point at)> Words(Dictionary<int, Rect> names) { var o = new List<(Texts.Word, Point)>(); Treasure(o); Labels(names, o); return o; }

            public double Radius(Node n) => d.Layer == "plan" && n.C != null ? (n.Tag.text.Length > 0 ? 4.2 : 3) * Math.Min(1.7, 0.7 + Zoom * 0.10) : n.C == null ? (n.M.Size >= 8 ? 9 : n.M.Size >= 5 ? 7.6 : n.M.Size > 0 ? 6.4 : 2) * Math.Min(1.5, 0.8 + Zoom * 0.07) : (2.0 + 4.2 * Math.Sqrt(n.C.Troops / d.Max)) * Math.Min(1.7, 0.7 + Zoom * 0.10);

            /// <summary>一段路：真实走向，路面画成哪一种。</summary>
            public struct Way { public Trace T; public bool Sea, Hidden, Shortcut, Own; }
            /// <summary>只跟数据有关、和位置缩放无关的部分：每段路归谁、什么颜色，城按要紧程度排好。换了数据算一次。</summary>
            void Survey()
            {
                var z = d.Owned; if (z.Land == null || z.Player != d.Player) Settle(z);
                d.Ways = z.Ways; d.Ground = new Soil(z.Land, z.Who.Select(c => Rgb(Land(c))).ToArray());
                d.Order = d.Nodes.OrderBy(n => n.Off ? -1 : Own(n.C) ? Role(n.C) == "front" ? 2 : 1 : 0).ToList();   // 越要紧的越后画（压在上面）
            }
            /// <summary>每个路口归自己领地里最近的城；领地是谁的，用游戏里的归属。</summary>
            void Settle(Owned z)
            {
                var hold = d.Geo.Holder(n => d.ByIdx.TryGetValue(n.Castle, out var x) && (!d.Area.TryGetValue(n.Area, out int f) || f == x.C.Force)); var map = d.Geo.Map;
                var who = new List<Castle> { null }; var no = new Dictionary<int, int>();   // 第 0 个 = 没有主
                int Of(int node) { if (!hold.TryGetValue(node, out int ci)) return 0; if (!no.TryGetValue(ci, out int i)) { no[ci] = i = who.Count; who.Add(d.ByIdx[ci].C); } return i; }
                int roads = map.Roads.Count, at = -1; var half = new int[roads * 2 + map.Nodes.Count]; for (int i = 0; i < map.Nodes.Count; i++) half[2 * roads + i] = Of(map.Nodes[i].Id);
                var ways = new List<Way>();
                foreach (var r in map.Roads)
                {
                    at++; if (r.Absent || !d.Geo.Node.ContainsKey(r.A) || !d.Geo.Node.ContainsKey(r.B)) continue;   // 本局没有的路
                    half[2 * at] = Of(r.A); half[2 * at + 1] = Of(r.B); ways.Add(new Way { T = r.Way, Sea = r.Sea, Hidden = r.Hidden, Shortcut = r.Shortcut, Own = Own(who[half[2 * at]]) });
                }
                z.Land = new Holding(Terrain.Of(map), half); z.Who = who.ToArray(); z.Ways = ways.ToArray(); z.Player = d.Player;
            }

            /// <summary>从下到上列出窗口里要画的东西。k = 每单位多少像素。</summary>
            public void Compose(Ink g, double k, Laid laid)
            {
                if (d.Ways == null) Survey();
                double s = S * k;
                double lw = Math.Min(2.4, 0.7 + Zoom * 0.13), shortW = Math.Max(1.1, lw * 0.75), hideW = Math.Max(1.3, lw * 0.8), seaW = Math.Min(1.8, 1.1 + Zoom * 0.05);
                // ---- 地面，再列出看得见的路，走向是游戏里的；海路画成蓝色短划
                g.Land(d.Ground, s, Rgb(C(0x26, 0x2B, 0x33)), 1.5 * k, Rgb(Ground), 0.6, Math.Min(2, 0.9 + Zoom * 0.1) * k); var sea = g.Layer(Rgb(SeaC), 0.8, seaW * k);
                var seen = new List<Way>(256); double pad = 6 * k;
                foreach (var w in d.Ways)
                {
                    if (w.T.X1 * s + pad < g.Left || w.T.X0 * s - pad > g.Right || w.T.Y1 * s + pad < g.Top || w.T.Y0 * s - pad > g.Bottom) continue;
                    if (w.Sea) sea.Dash(w.T, s, 4 * k, 4 * k); else seen.Add(w);
                }

                // ---- 城下的区块：放得够大才画，按 石高 / 商业 / 兵舍 上色；能升级的描亮边
                if (6000 * S >= 44 && d.Layer != "plan")
                {
                    var town = new List<(District q, int up)>();
                    foreach (var n in d.Nodes)
                        if (g.Sees(n.P.X * s, n.P.Y * s, 9000 * s))
                            foreach (var q in n.C.Districts)
                            {
                                if (q.Poly.Count < 3) continue; bool any = false; foreach (var z in q.Poly) any |= g.Sees(z.x * s, z.y * s, 4000 * s); if (!any) continue;
                                town.Add((q, d.Layer == "site" ? 0 : n.Ups != null && n.Ups.Contains(q) ? 2 : n.Stuck != null && n.Stuck.Contains(q) ? 1 : 0)); foreach (var z in q.Poly) g.Point(z.x * s, z.y * s);
                                var dk = Deep(Res(q.Kind == District.Koku ? "KokuFg" : q.Kind == District.Commerce ? "Gold" : q.Kind == District.Barrack ? "RearFg" : "Dim")); g.Close(q.Poly.Count, Rgb(d.Layer == "site" ? Mix(Soil, Ground, 0.4) : Mix(Soil, dk, q.Kind < 0 ? 0.12 : 0.36)));   // 看筑城时已有的城只表示「这里占了」
                            }
                    foreach (int up in new[] { 0, 1, 2 })
                    {
                        var edge = g.Layer(Rgb(up == 2 ? Hot : up == 1 ? NoneC : Ground), up > 0 ? 1 : 0.9, (up > 0 ? 1.8 : 1.2) * k);
                        foreach (var (q, u) in town) if (u == up) for (int i = 0, j = q.Poly.Count - 1; i < q.Poly.Count; j = i++) edge.Add(q.Poly[j].x * s, q.Poly[j].y * s, q.Poly[i].x * s, q.Poly[i].y * s);
                    }
                }

                // ---- 能筑城的地点筑好后有哪些地：放得够大才画，只描边、淡淡垫一层，和真的区块分得开；选中的那处描亮
                if (d.Spots.Count > 0 && 6000 * S >= 44)
                    foreach (bool lit in new[] { false, true })
                    {
                        var edge = g.Layer(Rgb(lit ? Res("Gold") : C(0x7A, 0x7F, 0x88)), lit ? 1 : 0.7, (lit ? 1.8 : 1.1) * k); var some = new List<int[]>();
                        foreach (var n in d.Spots)
                        {
                            if (n.M.Shapes == null || (n.M == d.Site) != lit || !lit && (n.Held || d.Rivals.Contains(n.M.Id)) || !g.Sees(n.P.X * s, n.P.Y * s, 9000 * s)) continue;
                            foreach (var q in n.M.Shapes)
                            {
                                if (q.Length < 6) continue; bool any = false; for (int i = 0; i < q.Length; i += 2) any |= g.Sees(q[i] * s, q[i + 1] * s, 4000 * s); if (!any) continue;
                                for (int i = 0; i < q.Length; i += 2) g.Point(q[i] * s, q[i + 1] * s); g.Close(q.Length / 2, Rgb(Mix(Soil, lit ? Res("Gold") : C(0xC8, 0xCC, 0xD4), lit ? 0.26 : 0.13))); some.Add(q);
                            }
                        }
                        foreach (var q in some) for (int i = 0, j = q.Length - 2; i < q.Length; j = i, i += 2) edge.Add(q[j] * s, q[j + 1] * s, q[i] * s, q[i + 1] * s);
                    }

                // ---- 路
                Ink.Line other = g.Layer(Rgb(C(0x3A, 0x3F, 0x48)), 0.9, lw * k), own = g.Layer(Rgb(C(0x8A, 0x86, 0x7A)), 0.55, lw * k),
                    minor = g.Layer(Rgb(ShortC), 0.95, shortW * k), hide = g.Layer(Rgb(HideC), 0.95, hideW * k);   // 捷径：亮的短划线；未探明的：点线，中间一个「?」
                // 城在路边：放大到看得出离开一截时，画一小段接到路上
                void Spur(Node n, Ink.Line on) { double x = n.P.X * s, y = n.P.Y * s, rx = n.M.RoadX * s, ry = n.M.RoadY * s; if (Math.Abs(x - rx) + Math.Abs(y - ry) > 4 * k && (g.Sees(x, y, pad) || g.Sees(rx, ry, pad))) on.Add(x, y, rx, ry); }
                foreach (var n in d.Nodes) Spur(n, Own(n.C) ? own : other); foreach (var n in d.Spots) Spur(n, other);
                foreach (var w in seen)
                {
                    if (w.Hidden) { if (d.Layer == "role") hide.Dash(w.T, s, 0.6 * hideW * k, 3 * hideW * k); continue; }
                    if (w.Shortcut && d.Layer != "force") minor.Dash(w.T, s, 3.5 * shortW * k, 2.5 * shortW * k);
                    else (w.Own ? own : other).Way(w.T, s);
                }

                // ---- 路口：放大后画小点
                double nr = Math.Min(5.5, 1.6 + Zoom * 0.42) * k; uint dark = Rgb(Ground);
                if (Zoom >= 4)
                    foreach (var n in d.Geo.Map.Nodes)
                    {
                        double x = n.RoadX * s, y = n.RoadY * s; if (n.Castle >= 0 || n.Sea || d.Layer == "plan" && n.Kind == MapNode.Village || !g.Sees(x, y, 12 * k)) continue;
                        g.Put(Ink.Form.Disc, x, y, nr * 0.55, n.Kind == MapNode.Village ? Rgb(C(0x7E, 0x6A, 0x96)) : Rgb(C(0x55, 0x5A, 0x63)), 1);
                    }

                foreach (bool going in new[] { true, false })
                    foreach (var m in d.Moves) if (m.Going == going && m.From != null && m.To != null && d.ByIdx.TryGetValue(m.From.Idx, out var a) && d.ByIdx.TryGetValue(m.To.Idx, out var b) && a != b) Arrow(g, k, At(a.P), At(b.P), m);
                foreach (var n in d.Order) if (g.Sees(n.P.X * s, n.P.Y * s, 24 * k)) CastleMark(g, k, n);
                foreach (var n in d.Spots) if (g.Sees(n.P.X * s, n.P.Y * s, 24 * k)) SpotMark(g, k, n);

                // ---- 牌子放得远的，拉一根细线连回它的城
                if (laid.Leads.Count > 0) { var lead = g.Layer(Rgb(C(0xD8, 0xD2, 0xC0)), 0.75, 1.1 * k); foreach (var (a, b) in laid.Leads) lead.Add(a.X * k, a.Y * k, b.X * k, b.Y * k); }

                // ---- 矿山和未探明的东西
                if (d.Layer == "role") foreach (var m in d.Geo.Map.Mines) if (m.Found) g.Put(Ink.Form.Diamond, m.X * s, m.Y * s, Math.Min(4.5, 2.6 + Zoom * 0.2) * k, Rgb(m.Silver ? SilverC : GoldC), 0.6);
                foreach (bool mine in new[] { false, true })
                    foreach (var f in d.Finds)
                    {
                        if (f.Castle == null || Own(f.Castle) != mine) continue; double x = (f.Road != null ? f.Road.X : f.Mine.X) * s, y = (f.Road != null ? f.Road.Y : f.Mine.Y) * s, q = FindSize(mine); if (!g.Sees(x, y, 20 * k)) continue;
                        uint ring = Rgb(FindC(f));
                        if (f.Mine != null) g.Put(Ink.Form.Diamond, x, y, (q + 3.5) * k, mine ? ring : dark, 1, mine ? dark : ring, 0.9, 1.4 * k); else g.Put(Ink.Form.Disc, x, y, q * k, mine ? ring : dark, 1, mine ? dark : ring, mine ? 0.95 : 0.7, (mine ? 1.6 : 1.1) * k);
                        Center(g, k, _text.Bare(f.Mine != null && mine ? f.Mine.Name.Substring(0, 1) : "?", mine ? f.Mine != null ? 11.5 : 13 : 9.5, A(mine ? Ground : FindC(f))), x, y);
                    }

                // ---- 字：现成的小图，对齐整像素
                foreach (var (w, at) in laid.Say)
                {
                    double x = Math.Round(at.X * k), y = Math.Round(at.Y * k); if (x > g.Right || y > g.Bottom || x + (w.W + 8) * k < g.Left || y + (w.H + 8) * k < g.Top) continue;
                    var a = w.Raster(k); g.Put(a, (int)(x + Math.Round(a.Box.X * k)), (int)(y + Math.Round(a.Box.Y * k)));
                }
            }
            static void Center(Ink g, double k, Texts.Word w, double x, double y) { var a = w.Raster(k); g.Put(a, (int)Math.Round(x + (a.Box.X - w.t.Width / 2) * k), (int)Math.Round(y + (a.Box.Y - w.t.Height / 2) * k)); }

            /// <summary>能筑城的地点：圆里的数字 = 最多几块。8 块以上实心金，5–7 块金圈，3–4 块灰圈，没有区块的一个小点；要先收拢国人众的描紫边，在其他势力领地里的描红边，要先撤一座分城的描青边。和选中的只能二选一的打叉。</summary>
            void SpotMark(Ink g, double k, Node n)
            {
                double x = n.P.X * S * k, y = n.P.Y * S * k, r = Radius(n); int size = n.M.Size; uint dark = Rgb(Ground); bool lost = d.Rivals.Contains(n.M.Id);
                if (size == 0) { g.Put(Ink.Form.Disc, x, y, r * k, Rgb(n.Later ? C(0x7E, 0x6A, 0x96) : C(0x70, 0x75, 0x7F)), 1, dark, 0.8, 1 * k); return; }
                var gold = Res("Gold"); var rim = lost ? Res("Alert") : n.Foe ? FoeRim : n.Held ? HeldC : n.Later ? LaterC : size >= 5 ? gold : C(0x86, 0x8B, 0x95); bool full = size >= 8 && !n.Later && !n.Foe && !n.Held && !lost;
                g.Put(Ink.Form.Disc, x, y, r * k, full ? Rgb(gold) : Rgb(C(0x14, 0x16, 0x1A)), 1, full ? dark : Rgb(rim), 1, (full ? 1.4 : 1.6) * k);
                Center(g, k, _text.Bare(size.ToString(), size >= 8 ? 12 : 10.5, full ? A(Ground) : A(size >= 5 && !lost ? gold : C(0xB4, 0xB8, 0xC0))), x, y);
                if (lost) Cross(g, k, x, y, r * 1.05);
            }
            static void Cross(Ink g, double k, double x, double y, double r) { var cross = g.Layer(Rgb(Res("Alert")), 0.95, 1.8 * k); double q = r * k; cross.Add(x - q, y - q, x + q, y + q); cross.Add(x - q, y + q, x + q, y - q); }
            void CastleMark(Ink g, double k, Node n)
            {
                bool own = Own(n.C), front = own && Role(n.C) == "front", rear = own && Role(n.C) == "rear"; double x = n.P.X * S * k, y = n.P.Y * S * k, m = Math.Min(1.7, 0.7 + Zoom * 0.10), r = Radius(n); uint dark = Rgb(Ground);
                void Shape(Color f, double rr) => g.Put(n.C.IsMain ? Ink.Form.Box : Ink.Form.Disc, x, y, rr * k, Rgb(f), 1, dark, 0.95, 1.6 * k);
                if (n.Off) Shape(own ? C(0x6A, 0x6F, 0x79) : Mix(FoeC, Ground, 0.5), Math.Max(1.8, 2.1 * m));
                else if (Plots && own)
                {
                    if (n.Fit != null && n.Ready == 0) { if (n.Fit.Held == 0) Shape(Res("Live"), r * 0.8); else g.Put(n.C.IsMain ? Ink.Form.Box : Ink.Form.Disc, x, y, Math.Max(2.4, r * 0.8) * k, dark, 1, Rgb(NoneC), 0.9, 1.4 * k); }   // 都合 = 绿；只差改不了的 = 空心
                    else if (n.Ready == 0) Shape(C(0x55, 0x5A, 0x63), 2.2 * m); else { Shape(Hot, r + 1.5); if (Zoom > 2.2) Center(g, k, _text.Bare(n.Ready.ToString(), 10.5, A(Ground)), x, y); }
                }
                else if (d.Layer == "site") { Shape(own ? C(0x62, 0x67, 0x71) : Mix(FoeC, Ground, 0.4), r * 0.72); if (d.Rivals.Contains(n.M.Id)) Cross(g, k, x, y, Math.Max(6, r)); }   // 打叉 = 要撤掉它，选中的地点才能筑
                else if (d.Layer == "plan" && own)   // 实心 = 有部署，空心 = 还没有；大小一样，不拿兵力说事
                {
                    var tone = front ? FrontC : rear ? RearC : NoneC;
                    if (n.Tag.text.Length > 0) Shape(tone, r); else g.Put(n.C.IsMain ? Ink.Form.Box : Ink.Form.Disc, x, y, r * k, dark, 1, Rgb(tone), front ? 0.95 : 0.6, 1.4 * k);
                }
                else if (d.Layer == "force") Shape(Mix(ForceColor(n.C.Force), C(0xF0, 0xF0, 0xF0), own ? 0 : 0.3), r * 0.8);
                else if (front) Shape(FrontC, r + 0.8);
                else if (rear) g.Put(n.C.IsMain ? Ink.Form.Box : Ink.Form.Disc, x, y, Math.Max(2.2, r * 0.72) * k, dark, 1, Rgb(RearC), 0.85, 1.4 * k);
                else if (own) Shape(NoneC, r * 0.85);
                else Shape(Plots ? C(0x4A, 0x4E, 0x56) : FoeC, r * 0.8);
            }
            void Arrow(Ink g, double k, Point a, Point b, Move m)
            {
                var v = b - a; double L = v.Length; if (L < 6) return;
                v.Normalize(); var nrm = new Vector(-v.Y, v.X); a += v * 7; b -= v * 9;
                var ctl = new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2) + nrm * Math.Min(60, L * 0.18); double w = 1.2 + Math.Min(2.6, m.N * 0.5); uint col = Rgb(Res(m.Going ? "RearFg" : "Alert"));
                g.Layer(Rgb(Ground), 0.6, (w + 2.5) * k).Curve(a.X * k, a.Y * k, ctl.X * k, ctl.Y * k, b.X * k, b.Y * k); g.Layer(col, 0.95, w * k).Curve(a.X * k, a.Y * k, ctl.X * k, ctl.Y * k, b.X * k, b.Y * k);
                var t = b - ctl; t.Normalize(); var q = new Vector(-t.Y, t.X); double hd = 5 + w; Point p0 = b + t * 4, p1 = b - t * hd + q * hd * 0.62, p2 = b - t * hd - q * hd * 0.62;
                foreach (var p in new[] { p0, p1, p2 }) g.Point(p.X * k, p.Y * k); g.Close(3, col);
                var rim = g.Layer(col, 1, k); rim.Add(p0.X * k, p0.Y * k, p1.X * k, p1.Y * k); rim.Add(p1.X * k, p1.Y * k, p2.X * k, p2.Y * k); rim.Add(p2.X * k, p2.Y * k, p0.X * k, p0.Y * k);   // 描一圈同色的细边，边缘就平滑了
            }

            readonly List<Rect> _marks = new List<Rect>();   // 矿山和「?」占的地方，城名让开
            /// <summary>
            /// 已经发现的矿山只留个小点，不用管它。要紧的是没发现的：自己的城能找到的画实心大标记（捷径「?」、矿山「金」「银」），任何缩放都写明是什么、巡察哪座城；
            /// 其他势力地盘上的现在动不了，画空心小「?」。
            /// </summary>
            double FindSize(bool own) => own ? Math.Min(9, 7 + Zoom * 0.2) : 5;
            static Color FindC(Clue f) => f.Mine != null ? f.Mine.Silver ? SilverC : GoldC : HideC;
            void Treasure(List<(Texts.Word, Point)> put)
            {
                _marks.Clear(); var said = new HashSet<(int, string)>(); var say = new List<(string text, Point p, double q)>();
                foreach (var f in d.Finds.Where(f => f.Castle != null).OrderBy(f => Own(f.Castle) ? 1 : 0))
                {
                    bool own = Own(f.Castle); double q = FindSize(own); var p = f.Road != null ? At(new Point(f.Road.X, f.Road.Y)) : At(new Point(f.Mine.X, f.Mine.Y)); string what = f.Mine?.Name ?? "捷径";
                    _marks.Add(new Rect(p.X - q, p.Y - q, 2 * q, 2 * q)); if (own && (said.Add((f.Castle.Idx, what)) || Zoom >= 5)) say.Add((what + " · 巡察 " + f.Castle.Name, p, q));
                }
                // 「?」都放好了再写字：右、左、上、下、四个斜角，挑压到标记和城最少的地方
                foreach (var (text, p, q) in say)
                {
                    var s = _text.Cached(text, 13.5, A(HideC), true); double w = s.t.Width, h = s.t.Height;
                    double r = p.X + q + 5, l = p.X - q - 5 - w, m = p.X - w / 2, up = p.Y - q - 2 - h, dn = p.Y + q + 2, mid = p.Y - h / 2;
                    var go = new[] { (r, mid), (l, mid), (m, up), (m, dn), (r, up), (r, dn), (l, up), (l, dn) }.Select(z => new Rect(z.Item1, z.Item2, w, h))
                        .OrderBy(z => 100 * _marks.Count(k => k.IntersectsWith(z)) + d.Nodes.Count(n => Rect.Inflate(z, 4, 4).Contains(At(n.P)))).First().TopLeft;   // 一样好就按前后顺序
                    put.Add((s, go)); _marks.Add(new Rect(go.X, go.Y, w, h));
                }
            }
            public string Number(Node n, bool room) => n.C == null ? n.M.Size > 0 ? $"最多 {n.M.Size} 块 · {n.M.Cells} 格" : "没有区块" : d.Layer == "site" || d.Layer == "plan" ? "" : Plots ? Own(n.C) && n.Ready > 0 ? (d.Layer == "fit" ? "改 " : "") + n.Ready + " 块" : "" : room ? n.C.Troops.ToString("N0") : "";
            public Brush NumFg(Node n)
            {
                if (n.C == null) return Kit.B(n.M.Size >= 5 ? "Gold" : "Muted");
                bool own = Own(n.C); var r = own ? Role(n.C) : null;
                return Plots ? Kit.B(d.Layer == "fit" ? "Alert" : "Live") : d.Layer == "force" ? Kit.B(own ? "Gold" : "Muted") : r == "front" ? Kit.B("Gold") : r == "rear" ? Kit.B("RearFg") : own ? Kit.B("Muted") : FoeFg;
            }

            /// <summary>自己的城，还没有部署。</summary>
            bool Bare(Node n) => n.C != null && Own(n.C) && n.Tag.text.Length == 0;
            /// <summary>城名右边跟着什么、下面写什么：部署比兵力要紧，跟在城名后面，兵力放下面；专看兵力的图层反过来。</summary>
            public bool TagFirst => d.Layer == "role" || d.Layer == "force" || d.Layer == "plan";
            public Texts.Word TagWord(Node n, double size = 11.5) => d.Layer == "plan" && Bare(n) ? _text.Tag(Store.NoPlan, Kit.B("Muted"), size) : n.C != null && n.Tag.text.Length > 0 && !Calm ? _text.Tag(n.Tag.text, Kit.B(n.Tag.bad ? "Alert" : "Fg"), size) : null;
            /// <summary>一块标注排成的样子：城名、跟在右边的、下面一行的，各自相对左上角的位置；side = 下面那行靠左 0 / 居中 0.5 / 靠右 1。</summary>
            public struct Block { public Size Size; public double Line; public Point Name, Beside, Below; }
            public static Block Set(Size name, Size? beside, Size? below, double side)
            {
                double w1 = name.Width + (beside is Size a ? a.Width + 5 : 0), h1 = Math.Max(name.Height, beside?.Height ?? 0), w = Math.Max(w1, below?.Width ?? 0); var o = new Block { Line = h1, Size = new Size(w, h1 + (below?.Height ?? 0)) };
                double x = (w - w1) * side; o.Name = new Point(x, (h1 - name.Height) / 2); if (beside is Size b) o.Beside = new Point(x + name.Width + 5, (h1 - b.Height) / 2); if (below is Size c) o.Below = new Point((w - c.Width) * side, h1); return o;
            }
            static Size? SizeOf(Texts.Word w) => w == null ? (Size?)null : w.Plate ? new Size(w.W, w.H) : new Size(w.t.Width, w.t.Height);
            // 排一张图要比上万次，直接用数算：挨着边也算碰到（同 Rect.IntersectsWith）
            static bool Hits(List<Rect> used, Rect r)
            {
                double x0 = r.X, y0 = r.Y, x1 = r.X + r.Width, y1 = r.Y + r.Height;
                for (int i = 0; i < used.Count; i++) { var u = used[i]; if (u.X <= x1 && u.X + u.Width >= x0 && u.Y <= y1 && u.Y + u.Height >= y0) return true; }
                return false;
            }
            /// <summary>一共压住多少（每压一块另加 1）；已经不比 enough 好就不用算完。</summary>
            static double Cover(List<Rect> used, Rect r, double enough)
            {
                double x0 = r.X, y0 = r.Y, x1 = r.X + r.Width, y1 = r.Y + r.Height, sum = 0;
                for (int i = 0; i < used.Count; i++)
                {
                    var u = used[i]; double w = Math.Min(x1, u.X + u.Width) - Math.Max(x0, u.X); if (w < 0) continue; double h = Math.Min(y1, u.Y + u.Height) - Math.Max(y0, u.Y); if (h < 0) continue;
                    sum += w * h + 1; if (sum >= enough) return sum;
                }
                return sum;
            }
            /// <summary>在城的四周由近到远给一块小牌找地方，挑压得最少的；cost = 0 就是谁也没压着。</summary>
            static Rect Around(Point p, Texts.Word w, double q, List<Rect> used, out double cost, double most = 26)
            {
                Rect best = Rect.Empty; cost = double.MaxValue;
                foreach (double far in new[] { 0.0, 8, 16, 26 })
                {
                    if (far > most) break;
                    double o = q + far, m = p.X - w.W / 2, mid = p.Y - w.H / 2, r = p.X + o, l = p.X - o - w.W, up = p.Y - o - w.H, dn = p.Y + o;
                    foreach (var (x, y) in new[] { (r, mid), (l, mid), (m, dn), (m, up), (r, dn), (r, up), (l, dn), (l, up) })
                    {
                        var z = new Rect(x, y, w.W, w.H); double c = Cover(used, z, cost); if (c < cost - 0.01) { cost = c; best = z; }
                    }
                    if (cost == 0) break;
                }
                return best;
            }
            /// <summary>「部署」图层：只写部署，城名和兵力都不写。必须都看得到，近处放不下就放远一点。</summary>
            void Deploys(Dictionary<int, Rect> names, List<(Texts.Word, Point)> put)
            {
                bool sift = d.Nodes.Any(n => n.Off);
                var used = d.Nodes.Where(n => !n.Off && (n.Tag.text.Length > 0 || Bare(n))).Select(n => { double q = Radius(n); var p = At(n.P); return new Rect(p.X - q, p.Y - q, 2 * q, 2 * q); }).ToList();
                int marks = used.Count;
                foreach (var n in d.Nodes.Where(n => !n.Off && n.Tag.text.Length > 0).OrderByDescending(n => n.C.Troops))
                {
                    var w = TagWord(n, 12.5); var p = At(n.P); var best = Around(p, w, Radius(n) + 3, used, out _);
                    used.Add(Rect.Inflate(best, 2, 1)); Lead(n, best); names[n.Key] = new Rect(best.X - p.X, best.Y - p.Y, best.Width, best.Height); put.Add((w, best.TopLeft));
                }
                // 没有部署的写「无」，不垫底、颜色淡，压不过有部署的；紧挨着城，挤不下时宁可压住别的城标，也不压字。筛选以后城少了，连城名一起写，看得出是哪座
                foreach (var n in d.Nodes.Where(n => !n.Off && Bare(n)).OrderByDescending(n => n.C.Troops))
                {
                    var fg = Kit.B(Role(n.C) == "rear" ? "RearFg" : sift ? "Fg" : "Muted"); var p = At(n.P); double q = Radius(n) + 2, cost = 1; var best = Rect.Empty; Texts.Word w = null;
                    if (sift) { w = _text.Cached(n.Name + " " + Store.NoPlan, 13, fg, false); best = Around(p, w, q, used, out cost); }
                    if (cost > 0) { w = _text.Cached(Store.NoPlan, 12, fg, false); best = Around(p, w, q, used, out cost, 8); }
                    if (cost > 0) best = Around(p, w, q, used.Skip(marks).ToList(), out cost, 8);
                    if (cost > 0) continue;
                    used.Add(Rect.Inflate(best, 2, 1)); names[n.Key] = new Rect(best.X - p.X, best.Y - p.Y, best.Width, best.Height); put.Add((w, best.TopLeft));
                }
            }

            /// <summary>「势力」图层：各家的名字写在自己地盘中间，下面是城数和最大兵力合计。城多的字大、先放；小势力挤不下就等放大。</summary>
            void Names(List<Rect> used, List<(Texts.Word, Point)> put)
            {
                bool sift = d.Nodes.Any(n => n.Off);
                foreach (var r in d.Realms)
                {
                    if (sift && r.F != d.Player) continue;
                    var a = _text.Cached(r.Name, r.N >= 20 ? 21 : r.N >= 6 ? 17.5 : 15, r.F == d.Player ? Kit.B("Gold") : A(Mix(r.Tone, C(0xFF, 0xFF, 0xFF), 0.55)), true); var b = _text.Cached($"{r.N} 城 · {r.Troops:N0}", 12.5, Kit.B("Fg"), false); if (r.N < 3 && Zoom < 2) b = null;   // 小势力先只写名字，挤在一起时位子留给大的
                    double w = Math.Max(a.t.Width, b?.t.Width ?? 0), h = a.t.Height + (b?.t.Height ?? 0); var p = At(r.At); var box = Rect.Empty;
                    foreach (var (x, y) in new[] { (0.0, 0.0), (0, -0.7), (0, 0.7), (-0.6, 0), (0.6, 0), (-0.6, -0.8), (0.6, -0.8), (-0.6, 0.8), (0.6, 0.8), (0, -1.3), (0, 1.3), (-1.1, 0), (1.1, 0), (-1.1, -1), (1.1, -1), (-1.1, 1), (1.1, 1), (0, -2), (0, 2) }.Skip(Zoom >= 2.8 ? 9 : 0))   // 放大到写城名时，名字让开正中那座城
                    { var z = new Rect(p.X - w / 2 + x * w, p.Y - h / 2 + y * h, w, h); if (!Hits(used, z)) { box = z; break; } }
                    if (box.IsEmpty) continue; used.Add(Rect.Inflate(box, 5, 2));
                    put.Add((a, new Point(box.X + (w - a.t.Width) / 2, box.Y))); if (b != null) put.Add((b, new Point(box.X + (w - b.t.Width) / 2, box.Y + a.t.Height)));
                }
            }

            /// <summary>城名 + 部署 + 最大兵力：前线和要紧的先放，压住已放的就不放，放大后自然越来越全。</summary>
            void Labels(Dictionary<int, Rect> names, List<(Texts.Word, Point)> put)
            {
                if (d.Layer == "plan") { Deploys(names, put); return; }
                var ends = new HashSet<int>(d.Moves.Where(m => m.To != null).Select(m => m.To.Idx));
                int Rank(Node n)
                {
                    if (n.Off) return 99;
                    if (n.C == null) return n.M.Size >= 8 && !n.Later && !n.Foe && !n.Held ? 1 : n.M.Size >= (n.Foe || n.Held ? 8 : 5) ? 2 : n.M.Size >= 5 ? 5 : n.M.Size > 0 ? 7 : 99;   // 没有区块的不写名字，鼠标停上去才说
                    if (d.Layer == "site") return n.C.IsMain ? 6 : Own(n.C) ? 7 : 8;
                    if (ends.Contains(n.C.Idx) && d.Layer != "force" || n.Tag.text.Length > 0 && !Calm) return 1;
                    if (d.Layer == "force") return n.C.IsMain ? 7 : 8;   // 先看是哪家，放大了再写城名
                    if (!Own(n.C)) return n.C.IsMain ? 5 : 8;
                    if (Plots) return n.Ready > 0 ? 2 : n.Fit != null ? 7 : 9;
                    return Role(n.C) == "front" ? 2 : n.C.IsMain ? 6 : 7;
                }
                var used = new List<Rect>(_marks); Names(used, put);
                foreach (var n in d.Spots) if (n.M.Size > 0) { double q = Radius(n); var p = At(n.P); used.Add(new Rect(p.X - q, p.Y - q, 2 * q, 2 * q)); }   // 名字让开圆里的数字
                var seats = d.Nodes.Select(n => At(n.P)).ToArray();
                foreach (var (n, k) in d.Nodes.Concat(d.Spots).Select(n => (n, k: Rank(n))).OrderBy(x => x.k).ThenByDescending(x => x.n.C?.Troops ?? x.n.M.Cells))
                {
                    if (k == 99 || k >= 7 && Zoom < (k == 7 ? 2.8 : k == 8 ? 3.4 : 4)) continue;
                    var p = At(n.P); bool spot = n.C == null; double off = spot ? Math.Max(8, Radius(n) + 3) : 11;
                    bool own = Own(n.C), front = own && Role(n.C) == "front", rear = own && Role(n.C) == "rear";
                    var fg = spot ? Kit.B(k == 1 ? "Fg" : "Muted") : d.Layer == "site" ? Kit.B("Dim") : !own ? d.Layer == "role" || d.Layer == "troops" || d.Layer == "plan" ? FoeFg : Kit.B("Dim") : front ? Kit.B("Fg") : rear ? Kit.B("RearFg") : Kit.B("Muted");
                    var tc = _text.Cached(n.Name, k <= 1 ? 14 : front && !Calm ? 13.5 : 12.5, fg, k <= 1 || front && !Calm); var t = tc.t;
                    // 数字：可升级图层写几格，其余写最大兵力
                    string num = spot ? n.M.Cells.ToString() : Number(n, k <= 3 || d.Layer == "troops" || Zoom >= 3.4);
                    var uc = num.Length > 0 ? _text.Cached(num, k <= 1 ? 13.5 : 12.5, NumFg(n), front, num: true) : null; var u = uc?.t;
                    double th = t.Height; var tag = TagWord(n); bool first = TagFirst && !spot;
                    // 和名字一起找地方；放不下先舍下面那行；还不行就舍城名、只留部署，没有部署的只留城名（专看兵力的图层，兵力不舍）
                    Texts.Word beside = first ? tag : uc, below = first ? uc : tag; var box = Rect.Empty; var set = new Block(); var name = new Size(t.Width, t.Height);
                    bool named = true;
                    foreach (var (b1, b2, nm) in new[] { (beside, below, true), (beside, null, true), (null, null, !(first && tag != null)) }.Distinct())
                    {
                        if (b1 == null && beside != null && !first) break;
                        int least = int.MaxValue;   // 都不压字的几个位置里，挑压住别的城标最少的
                        foreach (var (h, v, side) in new[] { (1, 0, 0.0), (-1, 0, 1.0), (0, 1, 0.5), (0, -1, 0.5) })
                        {
                            var z = Set(nm ? name : SizeOf(tag).Value, SizeOf(b1), SizeOf(b2), side); double x = h > 0 ? off : h < 0 ? -off - z.Size.Width : -z.Size.Width / 2, y = v == 0 ? -0.5 * z.Line : v > 0 ? off - 11 + 0.6 * th : 11 - off - 0.65 * th - z.Size.Height;
                            var r = new Rect(p.X + x, p.Y + y, z.Size.Width, z.Size.Height); if (Hits(used, r)) continue;
                            int hits = 0; foreach (var c in seats) if (c.X > r.X - 4 && c.X < r.Right + 4 && c.Y > r.Y - 4 && c.Y < r.Bottom + 4) hits++; if (hits >= least) continue;
                            least = hits; box = r; set = z; beside = b1; below = b2; named = nm; if (hits == 0) break;
                        }
                        if (!box.IsEmpty) break;
                    }
                    if (box.IsEmpty && first && tag != null) { var z = Around(p, tag, off, used, out double cost); if (cost == 0) { box = z; named = false; beside = below = null; set = new Block(); } }
                    if (box.IsEmpty) continue;
                    if (!named) Lead(n, box);
                    used.Add(new Rect(box.X - 3, box.Y - 1, box.Width + 6, box.Height + 2));
                    names[n.Key] = new Rect(box.X - p.X, box.Y - p.Y, box.Width, box.Height);
                    put.Add((named ? tc : tag, box.TopLeft + (Vector)set.Name)); if (beside != null) put.Add((beside, box.TopLeft + (Vector)set.Beside)); if (below != null) put.Add((below, box.TopLeft + (Vector)set.Below));
                }
            }
        }
    }
}
