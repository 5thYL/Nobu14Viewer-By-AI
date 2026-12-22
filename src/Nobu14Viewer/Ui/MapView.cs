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
    /// 主要看三件事：哪些是前线（亮、大、写最大兵力）、哪些是后方（暗、小）、哪几段路直接通到敌城（红）。
    /// 滚轮缩放、拖动平移；悬停 / 点城；Moves 画调动箭头。
    ///
    /// 跟手靠分层：整个画面（地面、路、城、字、箭头）在后台线程烘成一张比窗口大一圈的图，拖动只挪这张图、滚轮先把它拉伸，
    /// 停手以后再按新的缩放烘一张清楚的换上；悬停、选中只画最上面那一座城的圈和名字。鼠标动的时候界面线程几乎没有活。
    /// </summary>
    public sealed class MapView : FrameworkElement
    {
        /// <summary>一条调动：从哪座城到哪座城、几个人。Going = 已经在路上（蓝），否则还要你去调（朱红）。</summary>
        public sealed class Move { public Castle From, To; public int N; public bool Going; }
        sealed class Node { public Castle C; public MapNode M; public Point P; public string Role; public int Depth, Ready; public HashSet<District> Ups; }

        List<Node> _nodes = new List<Node>();
        Dictionary<int, Node> _byIdx = new Dictionary<int, Node>();
        Geo _geo = new Geo(null);
        Dictionary<int, int> _area = new Dictionary<int, int>();
        public List<Move> Moves = new List<Move>();
        public Func<Castle, string> RoleOf = c => null;
        public Func<Castle, bool> Issue = c => false;
        /// <summary>城 → 能升级的区块数；离敌几座城（1 = 接敌）。</summary>
        public Func<Castle, int> ReadyOf = c => 0, DepthOf = c => 0;
        public Func<Castle, District, bool> CanUp = (c, d) => false;
        public HashSet<int> Sites = new HashSet<int>(), LaterSites = new HashSet<int>();
        /// <summary>巡察能找到的东西（捷径、矿山）。</summary>
        public List<Clue> Finds = new List<Clue>();
        public int? Player;
        /// <summary>role 前线 / 后方；troops 最大兵力；build 可升级；force 势力。</summary>
        public string Layer = "role";
        /// <summary>画出能筑城的路口。</summary>
        public bool ShowSites;

        double _zoom = 1; Point _center; bool _fitted;
        /// <summary>自己拖过、缩放过或跳到了某座城：不再自动对准。_all = 现在停在「全国」。</summary>
        bool _touched, _all;
        Node _hot; int? _sel;
        Point? _drag; Point _dragCenter; bool _moved;
        public event Action<Castle> Hover, Picked, Opened;
        /// <summary>鼠标停在城上时每动一下；画面挪了或缩放了；点了空地。</summary>
        public event Action<Point> Pointer; public event Action ViewMoved, Cleared;
        public int? Selected { get => _sel; set { if (_sel != value) { _sel = value; Top(); Frame(); } } }
        public int Count => _nodes.Count;

        public MapView()
        {
            ClipToBounds = true; Focusable = false;
            foreach (var v in new[] { _far, _near, _mark, _over, _corner }) AddVisualChild(v);
            RenderOptions.SetBitmapScalingMode(_far, BitmapScalingMode.LowQuality);
            _settle.Tick += (s, e) => { _settle.Stop(); if (Baked && _sheet.Center == _center) Land(); else Bake(); };
            IsVisibleChanged += (s, e) => { if (IsVisible) Refresh(); else Close(); };
            SizeChanged += (s, e) => { Close(); if (_all) FitAll(); else if (!_touched) FitOwn(); else Moved(); Corners(); };   // 没自己拖过 / 缩放过，窗口变大小就重新对准
        }

        long _stamp; object _list;
        /// <summary>换数据。stamp = 影响上色的东西（定位、能升级）的指纹，和上次一样、数据也没重读就不重画。</summary>
        public void SetWorld(Geo geo, List<Castle> castles, Dictionary<int, int> areaForce, long stamp)
        {
            if (ReferenceEquals(geo, _geo) && ReferenceEquals(castles, _list) && stamp == _stamp && _nodes.Count > 0) return;
            _stamp = stamp; _list = castles;
            _geo = geo; _area = areaForce;
            var at = geo.Map.Nodes.Where(n => n.Castle >= 0).GroupBy(n => n.Castle).ToDictionary(g => g.Key, g => g.First());
            _nodes = new List<Node>(); _byIdx = new Dictionary<int, Node>();   // 后台可能还在画旧的，不能就地清空
            foreach (var c in castles)
                if (at.TryGetValue(c.Idx, out var m)) { var n = new Node { C = c, M = m, P = new Point(m.X, m.Y) }; _nodes.Add(n); _byIdx[c.Idx] = n; }
            _hot = null; _placed = new Dictionary<int, Rect>(); Top(); Redraw();
            if (!_fitted) FitOwn();
        }
        // ---------------- 分层 ----------------
        sealed class Layer2 : DrawingVisual { protected override HitTestResult HitTestCore(PointHitTestParameters p) => null; }   // 鼠标都归 MapView 自己算
        /// <summary>_far 全国的地面（粗），垫在下面，缩小或拖得太快时不露白；_near 当前这一片的完整画面；_mark 选中、_over 悬停的城；_corner 四个圆角。</summary>
        readonly Layer2 _far = new Layer2(), _near = new Layer2(), _mark = new Layer2(), _over = new Layer2(), _corner = new Layer2();
        protected override int VisualChildrenCount => 5;
        protected override Visual GetVisualChild(int i) => i == 0 ? _far : i == 1 ? _near : i == 2 ? _mark : i == 3 ? _over : _corner;

        /// <summary>一张烘好的图：按哪个中心、缩放、窗口大小画的，盖住多大一块（那时的屏幕坐标），城名都放在哪（相对城）。</summary>
        sealed class Sheet { public BitmapSource Bmp; public DirectBlit.Pixels Px; public Point Center; public double Zoom, S, W, H, Dpi; public Rect At; public int Version; public Dictionary<int, Rect> Names; public double Ms; }
        Sheet _sheet, _wide; int _version; bool _baking, _again;
        Dictionary<int, Rect> _placed = new Dictionary<int, Rect>();
        readonly DispatcherTimer _settle = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(90) };
        const double Extra = 0.4;   // 四周各多画窗口的四成
        /// <summary>true = 在界面线程上当场烘好（只有截图用，保证拍到的是最终画面）。</summary>
        internal static bool Sync;
        /// <summary>现在显示的就是最终画面：数据、缩放都对，也盖满了（测试用）。</summary>
        public bool Baked => _sheet?.Bmp != null && _sheet.Version == _version && _sheet.Zoom == _zoom && _sheet.W == ActualWidth && _sheet.H == ActualHeight && Covers(_sheet, 0);

        /// <summary>数据或图层变了：重新烘一张，烘好之前先留着旧的。</summary>
        public void Redraw() { _version++; _data = null; _plates.Clear(); if (IsVisible) Refresh(); }
        void Refresh()
        {
            if (_nodes.Count == 0) return;
            Frame();
            if (!Baked) Bake();
        }
        /// <summary>位置或缩放变了：把现有的图挪过去 / 拉伸，停手再烘清楚的。</summary>
        void Moved()
        {
            if (!IsVisible) return;
            Frame(); ViewMoved?.Invoke();
            bool pan = _sheet != null && _sheet.Zoom == _zoom && _sheet.Version == _version;
            // 只是平移：快拖到图的边上就提前烘下一张；缩放：停手再烘
            if (_sheet == null || pan && !Covers(_sheet, 0.12)) Bake();
            else if (Sync) Bake();
            else { _settle.Stop(); _settle.Start(); }
        }
        /// <summary>那张图现在在屏幕上的位置。</summary>
        Matrix Now(Sheet s)
        {
            double q = S / s.S, dx = ActualWidth / 2 - q * s.W / 2 + (s.Center.X - _center.X) * S, dy = ActualHeight / 2 - q * s.H / 2 + (s.Center.Y - _center.Y) * S;
            if (Math.Abs(q - 1) < 1e-9) { q = 1; dx = Math.Round(dx * s.Dpi) / s.Dpi; dy = Math.Round(dy * s.Dpi) / s.Dpi; }   // 只平移时对齐整像素，不发虚
            return new Matrix(q, 0, 0, q, dx, dy);
        }
        bool Covers(Sheet s, double spare)
        {
            var r = Rect.Transform(s.At, Now(s)); double x = ActualWidth * spare, y = ActualHeight * spare;
            return r.Left <= 0.5 - x && r.Top <= 0.5 - y && r.Right >= ActualWidth - 0.5 + x && r.Bottom >= ActualHeight - 0.5 + y;
        }
        // ---------------- 出一帧 ----------------
        /// <summary>跟着鼠标的信息、固定在城边的卡片、浮在地图上的按钮和图例（直接送屏时让开）。</summary>
        public TipLayer Tip { get => _tip; set { _tip = value; value.Changed = Frame; } }
        TipLayer _tip;
        public FrameworkElement Pin; bool _pinOn; Point _pinAt; DirectBlit.Art _pinArt;
        public readonly List<FrameworkElement> Above = new List<FrameworkElement>();
        /// <summary>卡片放到哪（on = 城在画面里）。</summary>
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
        internal uint[] WpfFrame() { int W = (int)Math.Round(ActualWidth * Dpi), H = (int)Math.Round(ActualHeight * Dpi); var v = new DrawingVisual(); using (var d = v.RenderOpen()) d.DrawRectangle(new VisualBrush(this) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, ActualWidth, ActualHeight) }, null, new Rect(0, 0, ActualWidth, ActualHeight)); var rt = new RenderTargetBitmap(W, H, 96 * Dpi, 96 * Dpi, PixelFormats.Pbgra32); rt.Render(v); var o = new uint[W * H]; rt.CopyPixels(o, W * 4, 0); return o; }
        double Dpi => VisualTreeHelper.GetDpi(this).PixelsPerDip;

        int _act; bool _want, _live; DirectBlit.Canvas _back; DirectBlit.Target _screen;
        (Point, double, Sheet, Sheet) _liveView; DirectBlit.Area _liveBox;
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
        internal void Land() { if (!_live) return; Close(); Commit(); }
        void Close() { _live = false; _screen?.Dispose(); _screen = null; }

        /// <summary>直接送屏。用不了（有显卡加速、还没烘好图）返回 false。</summary>
        bool Direct()
        {
            if (!DirectBlit.On || Sync || !IsVisible || _sheet?.Px == null) return false;
            double k = Dpi; int W = (int)Math.Round(ActualWidth * k), H = (int)Math.Round(ActualHeight * k); if (W < 50 || H < 50) return false;
            if (_back == null || _back.W != W || _back.H != H) { _back?.Dispose(); _back = new DirectBlit.Canvas(W, H); Close(); }
            bool first = !_live; if (first && (_screen = DirectBlit.Target.Of(this, k, 12, Above.Concat(DirectBlit.Above))) == null) return false;
            _live = true;

            // 浮在上面的几小块：放哪、占多大
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp(); double Since() { long t = System.Diagnostics.Stopwatch.GetTimestamp(); double ms = (t - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; t0 = t; return ms; }
            var top = new List<(DirectBlit.Art a, int x, int y)>(4); var box = default(DirectBlit.Area);
            void Put(DirectBlit.Art a, double x, double y) { if (a == null) return; var z = (a, x: (int)Math.Round(x * k), y: (int)Math.Round(y * k)); top.Add(z); box = box.Join(new DirectBlit.Area(z.x, z.y, z.x + a.W, z.y + a.H)); }
            foreach (var n in new[] { _markOn, _overOn }) if (n != null) { var a = PlateOf(n).Raster(k); var p = At(n.P); Put(a, p.X + a.Box.X, p.Y + a.Box.Y); }
            if (_pinOn) Put(PinArt(), _pinAt.X, _pinAt.Y);
            if (_tip?.Now != null) Put(_tip.Now.Art.Raster(k), _tip.Box.X, _tip.Box.Y);

            // 地图没动就只重画浮层碰过的地方
            var view = (_center, _zoom, _sheet, _wide); var all = new DirectBlit.Area(0, 0, W, H);
            var cut = first || !view.Equals(_liveView) ? all : box.Join(_liveBox).Cut(all); _liveView = view; _liveBox = box;
            DirectBlit.MsTop = Since(); if (cut.Empty) return true;
            void Lay(Sheet s)
            {
                var m = Now(s); double x = (m.M11 * s.At.X + m.OffsetX) * k, y = (m.M11 * s.At.Y + m.OffsetY) * k;
                if (m.M11 == 1) DirectBlit.Copy(s.Px, _back, (int)Math.Round(x), (int)Math.Round(y), cut); else DirectBlit.Scale(s.Px, _back, m.M11, x, y, cut);
            }
            if (!Covers(_sheet, 0)) { DirectBlit.Fill(_back, cut, 0xFF000000u | (uint)(Ground.R << 16 | Ground.G << 8 | Ground.B)); if (_wide?.Px != null) Lay(_wide); }
            Lay(_sheet);
            foreach (var (a, x, y) in top) DirectBlit.Blend(a, _back, x, y, cut);
            DirectBlit.MsMix = Since(); bool ok = _screen.Show(_back, cut); DirectBlit.MsShow = Since(); if (ok) return true;
            Close(); return false;
        }

        Sheet _shown, _wideShown; DirectBlit.Art _markArt, _overArt;
        /// <summary>让 WPF 画成现在的样子：底图换了才换，其余只挪。</summary>
        void Commit()
        {
            if (_sheet != null)
            {
                if (_shown != _sheet) { _shown = _sheet; using (var d = _near.RenderOpen()) d.DrawImage(_sheet.Bmp, _sheet.At); }
                var m = Now(_sheet);
                var mode = m.M11 == 1 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.LowQuality;
                if (RenderOptions.GetBitmapScalingMode(_near) != mode) RenderOptions.SetBitmapScalingMode(_near, mode);
                Shift(_near, m);
            }
            // 盖得满就不画下面那层，省一半
            var far = _wide != null && (_sheet == null || !Covers(_sheet, 0)) ? _wide : null;
            if (far != null) Shift(_far, Now(far));
            if (far != _wideShown) { _wideShown = far; using (var d = _far.RenderOpen()) if (far != null) d.DrawImage(far.Bmp, far.At); }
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
        static void Shift(DrawingVisual v, Matrix m) { if (v.Transform is MatrixTransform t && !t.IsFrozen) t.Matrix = m; else v.Transform = new MatrixTransform(m); }

        Scene _data; Texts _uiText, _bakeText;
        /// <summary>备好要画的数据：定位、离敌、能升级这些先问好，画的时候不再碰 Store。</summary>
        Scene Data()
        {
            if (_data != null) return _data;
            foreach (var n in _nodes)
            {
                n.Role = RoleOf(n.C); n.Depth = DepthOf(n.C); n.Ready = ReadyOf(n.C);
                n.Ups = Player != null && n.C.Force == Player ? new HashSet<District>(n.C.Districts.Where(d => CanUp(n.C, d))) : null;
            }
            return _data = new Scene { Geo = _geo, Nodes = _nodes, ByIdx = _byIdx, Area = _area, Player = Player, Layer = Layer, ShowSites = ShowSites, Sites = Sites, Later = LaterSites, Finds = Finds, Moves = Moves, Max = _nodes.Count > 0 ? _nodes.Max(n => (double)n.C.Troops) : 1 };
        }
        Painter _brushy; (Scene, Point, double, double, double) _brushyKey;
        Painter Brushy()
        {
            var key = (Data(), _center, _zoom, ActualWidth, ActualHeight); if (_brushy != null && _brushyKey.Equals(key)) return _brushy;
            _brushyKey = key; return _brushy = new Painter(_data, _uiText ?? (_uiText = new Texts(VisualTreeHelper.GetDpi(this).PixelsPerDip)), _center, _zoom, ActualWidth, ActualHeight);
        }

        /// <summary>按现在的位置和缩放在后台烘一张。同时只烘一张，烘的时候又变了就接着烘。</summary>
        void Bake()
        {
            _settle.Stop();
            if (_nodes.Count == 0 || ActualWidth < 50 || ActualHeight < 50 || !IsVisible) return;
            if (_baking) { _again = true; return; }
            double W = ActualWidth, H = ActualHeight;
            Render(_center, _zoom, new Rect(-W * Extra, -H * Extra, W * (1 + 2 * Extra), H * (1 + 2 * Extra)), true, s =>
            {
                var old = _sheet; _sheet = s; _placed = s.Names; _plates.Clear(); Frame(); old?.Px?.Dispose();
                if (_live && _drag == null && !_settle.IsEnabled) Land();
                if (!_again && _wide?.Version != s.Version) Wide();
            });
        }
        void Wide()
        {
            double x0 = _nodes.Min(n => n.P.X) - 24000, x1 = _nodes.Max(n => n.P.X) + 24000, y0 = _nodes.Min(n => n.P.Y) - 24000, y1 = _nodes.Max(n => n.P.Y) + 24000;
            double z = Math.Min(3, 2200 / ((x1 - x0) * Base)), k = Base * z, W = ActualWidth, H = ActualHeight;
            Render(new Point((x0 + x1) / 2, (y0 + y1) / 2), z, new Rect(W / 2 - (x1 - x0) * k / 2, H / 2 - (y1 - y0) * k / 2, (x1 - x0) * k, (y1 - y0) * k), false, s => { var old = _wide; _wide = s; Frame(); old?.Px?.Dispose(); });
        }
        /// <summary>上一张从开始画到换上用了多久（压测用）。</summary>
        internal double BakeMs => _sheet?.Ms ?? 0;
        void Render(Point center, double zoom, Rect at, bool all, Action<Sheet> done)
        {
            double k = VisualTreeHelper.GetDpi(this).PixelsPerDip, W = ActualWidth, H = ActualHeight; var world = Data(); int ver = _version; var sw = System.Diagnostics.Stopwatch.StartNew();
            var text = _bakeText ?? (_bakeText = new Texts(k));
            at = new Rect(Math.Floor(at.X * k) / k, Math.Floor(at.Y * k) / k, Math.Ceiling(at.Width * k) / k, Math.Ceiling(at.Height * k) / k);
            Sheet Draw()
            {
                try
                {
                    var s = new Sheet { Center = center, Zoom = zoom, S = Math.Min(W / 760000, H / 420000) * zoom, W = W, H = H, Dpi = k, At = at, Version = ver, Names = new Dictionary<int, Rect>() };
                    var p = new Painter(world, text, center, zoom, W, H); var v = new DrawingVisual();
                    using (var d = v.RenderOpen()) { d.PushTransform(new TranslateTransform(-at.X, -at.Y)); d.DrawRectangle(A(Ground), null, at); p.Paint(d, at); if (all) p.Marks(d, at, s.Names); }
                    var rt = new RenderTargetBitmap((int)Math.Round(at.Width * k), (int)Math.Round(at.Height * k), 96 * k, 96 * k, PixelFormats.Pbgra32);
                    rt.Render(v);
                    var o = new CachedBitmap(new FormatConvertedBitmap(rt, PixelFormats.Bgr32, null, 0), BitmapCreateOptions.None, BitmapCacheOption.OnLoad); o.Freeze();   // 不透明的格式，贴的时候不用逐点混色
                    s.Bmp = o; if (DirectBlit.Soft && !Sync) { s.Px = new DirectBlit.Pixels(rt.PixelWidth, rt.PixelHeight); s.Px.Load(o); }
                    return s;
                }
                catch (OutOfMemoryException) { return null; }   // 留着旧图
            }
            void End(Sheet s) { if (s == null) return; s.Ms = sw.Elapsed.TotalMilliseconds; done(s); }
            if (Sync) { End(Draw()); return; }
            _baking = true;
            var th = new Thread(() =>
            {
                Sheet s = null; Exception bad = null;
                try { s = Draw(); } catch (Exception ex) { bad = ex; }
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                {
                    _baking = false; if (bad != null) throw new InvalidOperationException("地图没画成", bad);
                    End(s); if (_again && !_baking) { _again = false; if (!Baked) Bake(); }
                }));
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
            th.SetApartmentState(ApartmentState.STA); th.Start();
        }
        Node _markOn, _overOn; readonly Dictionary<int, DirectBlit.Art> _plates = new Dictionary<int, DirectBlit.Art>();
        void Top()
        {
            _markOn = _sel is int i && _byIdx.TryGetValue(i, out var z) ? z : null; _overOn = _hot == _markOn ? null : _hot;
        }
        /// <summary>悬停和选中的城：圈，加一块垫底的名牌（盖住图上原来的名字）。原点在城上；换了底图（名字的位置会变）才重画。</summary>
        DirectBlit.Art PlateOf(Node n)
        {
            if (_plates.TryGetValue(n.C.Idx, out var hit)) return hit;
            var g = new DrawingGroup(); Rect box;
            using (var dc = g.Open())
            {
                var pt = Brushy(); double r = pt.Radius(n) + 7;
                dc.DrawEllipse(null, Ring, new Point(0, 0), r, r); box = new Rect(-r - 1, -r - 1, 2 * r + 2, 2 * r + 2);
                var (name, num) = Words(n, pt); double tw = name.Width + (num != null ? num.Width + 4 : 0), th = name.Height;
                var at = new Point(11, -th / 2); var plate = new Rect(at.X, at.Y, tw, th);
                if (_placed.TryGetValue(n.C.Idx, out var old))
                {
                    at = new Point(old.Right <= 0 ? old.Right - tw : old.Left > 0 ? old.Left : old.X + (old.Width - tw) / 2, old.Y + (old.Height - th) / 2);
                    plate = Rect.Union(old, new Rect(at, new Size(tw, th)));
                }
                plate.Inflate(5, 2); box.Union(Rect.Inflate(plate, 1, 1));
                dc.DrawRoundedRectangle(Back, Edge, plate, 5, 5);
                dc.DrawText(name, at);
                if (num != null) dc.DrawText(num, new Point(at.X + name.Width + 4, at.Y + (th - num.Height) / 2 + 0.5));
            }
            g.Freeze(); double x0 = Math.Floor(box.X), y0 = Math.Floor(box.Y);
            return _plates[n.C.Idx] = new DirectBlit.Art(g, new Rect(x0, y0, Math.Ceiling(box.Right) - x0, Math.Ceiling(box.Bottom) - y0));
        }
        static readonly Brush Back = A(Ground); static readonly Pen Edge = Pen(C(0x3A, 0x3F, 0x48), 1, 1); static readonly Pen Ring = Pen(C(0xE6, 0xE4, 0xDE), 1, 1.8);
        (FormattedText name, FormattedText num) Words(Node n, Painter pt)
        {
            string s = pt.Number(n, true);
            return (_uiText.Plain(n.C.Name, 13, Kit.B("Fg"), true), s.Length > 0 ? _uiText.Plain(s, 13, pt.NumFg(n), true, true) : null);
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
        double Base => Math.Min(ActualWidth / 760000, ActualHeight / 420000);
        double S => Base * _zoom;
        Point At(Point w) => new Point(ActualWidth / 2 + (w.X - _center.X) * S, ActualHeight / 2 + (w.Y - _center.Y) * S);
        Point At(MapNode n) => At(new Point(n.X, n.Y));
        Point World(Point s) => new Point(_center.X + (s.X - ActualWidth / 2) / S, _center.Y + (s.Y - ActualHeight / 2) / S);

        void Fit(List<Node> ns, double pad)
        {
            if (ns.Count == 0 || ActualWidth < 50 || ActualHeight < 50) return;
            double x0 = ns.Min(n => n.P.X) - pad, x1 = ns.Max(n => n.P.X) + pad, y0 = ns.Min(n => n.P.Y) - pad, y1 = ns.Max(n => n.P.Y) + pad;
            Unhover(); _center = new Point((x0 + x1) / 2, (y0 + y1) / 2);
            _zoom = Math.Max(0.6, Math.Min(14, Math.Min(ActualWidth / (x1 - x0), ActualHeight / (y1 - y0)) / Base));
            _fitted = true;
            Moved();
        }
        public void FitOwn()
        {
            _touched = _all = false;
            var own = _nodes.Where(n => Player != null && n.C.Force == Player).ToList();
            Fit(own.Count > 0 ? own : _nodes, 18000);
        }
        public void FitAll() { _touched = _all = true; Fit(_nodes, 20000); }
        public void Focus(Castle c, double zoom = 5)
        {
            if (c == null || !_byIdx.TryGetValue(c.Idx, out var n)) return;
            _touched = true; _all = false;
            Unhover(); _center = n.P; _zoom = Math.Max(_zoom, zoom); _fitted = true; _sel = c.Idx; Top(); Act(Moved);
        }
        /// <summary>选中一座城；在画面外才挪过去，不改缩放。</summary>
        public void Reveal(Castle c)
        {
            if (c == null || !_byIdx.TryGetValue(c.Idx, out var n)) return;
            var p = At(n.P);
            if (p.X < 40 || p.Y < 60 || p.X > ActualWidth - 40 || p.Y > ActualHeight - 40) { Unhover(); _touched = true; _all = false; _center = n.P; }
            _sel = c.Idx; Top(); Act(Moved);
        }
        /// <summary>屏幕上某座城的位置（测试用）。</summary>
        public Point PointOf(Castle c) => _byIdx.TryGetValue(c.Idx, out var n) ? At(n.P) : new Point(-1, -1);

        Node Hit(Point s)
        {
            Node best = null; double bd = double.MaxValue; var w = World(s);
            foreach (var n in _nodes) { double d = (n.P - w).Length; if (d < bd) { bd = d; best = n; } }
            return bd * S <= Math.Max(18, Math.Min(60, 5000 * S)) ? best : null;
        }
        /// <summary>图上实际把这座城画在屏幕的哪里：应该和 PointOf 一样（测试用）。</summary>
        internal Point Drawn(Castle c) { var s = _sheet; var p = _byIdx[c.Idx].P; return Now(s).Transform(new Point(s.W / 2 + (p.X - s.Center.X) * s.S, s.H / 2 + (p.Y - s.Center.Y) * s.S)); }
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
            _zoom = Math.Max(0.8, Math.Min(16, _zoom * Math.Pow(1.0015, delta)));
            _center = new Point(w.X - (s.X - ActualWidth / 2) / S, w.Y - (s.Y - ActualHeight / 2) / S);
            Act(Moved);
        }
        /// <summary>画面自己挪了（拖、缩放、跳到某座城）：鼠标底下已经不是那座城，悬停的信息收起来。</summary>
        void Unhover() { if (_hot != null) { _hot = null; Act(() => { Top(); Frame(); Hover?.Invoke(null); }); } }
        internal void DragFrom(Point s) { _drag = s; _dragCenter = _center; _moved = false; }
        internal void DragTo(Point s)
        {
            var v = s - _drag.Value;
            if (v.Length > 4 && !_moved) { _moved = true; Unhover(); }
            if (_moved) { _touched = true; _all = false; _center = new Point(_dragCenter.X - v.X / S, _dragCenter.Y - v.Y / S); Cursor = Cursors.SizeAll; Act(Moved); }
        }
        internal void DragEnd() { _drag = null; Cursor = null; if (_live) { _settle.Stop(); _settle.Start(); } }
        internal void HoverAt(Point s)
        {
            var h = Hit(s); if (h == null && _hot == null) return;
            Act(() =>
            {
                if (h != _hot) { _hot = h; Cursor = h != null ? Cursors.Hand : null; Top(); Frame(); Hover?.Invoke(h?.C); }
                if (h != null) Pointer?.Invoke(s);
            });
        }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2) { if (Hit(e.GetPosition(this)) is Node n) Opened?.Invoke(n.C); return; }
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
            if (!_moved) { if (Hit(e.GetPosition(this)) is Node n) Pick(n.C); else Cleared?.Invoke(); }
        }
        public void Pick(Castle c) { Selected = c.Idx; Picked?.Invoke(c); }
        protected override void OnMouseLeave(MouseEventArgs e) { if (_drag == null) Unhover(); }

        // ---------------- 颜色 ----------------
        // 别家：低饱和、偏暗的一组，按势力序号取
        static readonly Color[] Others = { C(0x3E, 0x55, 0x70), C(0x55, 0x48, 0x6B), C(0x3D, 0x62, 0x5A), C(0x6B, 0x4A, 0x52), C(0x52, 0x5D, 0x3F), C(0x45, 0x4F, 0x7B), C(0x63, 0x55, 0x40), C(0x3B, 0x5D, 0x6B), C(0x62, 0x47, 0x63), C(0x4A, 0x60, 0x4A) };
        static readonly Color Ground = C(0x0B, 0x0C, 0x0E), Soil = C(0x17, 0x19, 0x1D);
        static Color C(int r, int g, int b) => Color.FromRgb((byte)r, (byte)g, (byte)b);
        static Color Res(string k) => ((SolidColorBrush)Kit.B(k)).Color;
        static Color Mix(Color a, Color b, double t) => C((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        static Brush A(Color c, double a = 1) { var b = new SolidColorBrush(Color.FromArgb((byte)(a * 255), c.R, c.G, c.B)); b.Freeze(); return b; }
        static Pen Pen(Color c, double a, double w, bool dash = false)
        {
            var p = new Pen(A(c, a), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            if (dash) p.DashStyle = new DashStyle(new[] { 1.0, 4.0 }, 0);
            p.Freeze(); return p;
        }
        static Pen Dashes(Color c, double a, double w, double on, double off) { var p = new Pen(A(c, a), w) { DashCap = PenLineCap.Round, DashStyle = new DashStyle(new[] { on, off }, 0) }; p.Freeze(); return p; }
        /// <summary>捷径、没探明的东西、金山、银山。</summary>
        public static readonly Color ShortC = C(0xD9, 0xD3, 0xC4), HideC = C(0xE0, 0x8F, 0xD6), GoldC = C(0xF2, 0xC1, 0x3D), SilverC = C(0xC9, 0xD3, 0xE0);
        static Color FrontC => Res("Gold"); static Color RearC => Res("RearFg");
        /// <summary>别家：暗红。和前线的金、后方的蓝是三个不同色系；要分是哪一家看「势力」图层。</summary>
        public static readonly Color FoeC = C(0xA8, 0x4C, 0x48);
        static readonly Brush FoeFg = A(C(0xA0, 0x74, 0x70));
        static Color ForceColor(int force, int? player) => force == player ? Res("Gold") : force == 0 ? C(0x3A, 0x3E, 0x46) : Others[force % Others.Length];
        /// <summary>城的底色（测试用）。</summary>
        public Color LandOf(Castle c) => Brushy().Land(c);
        protected override void OnRender(DrawingContext dc) => dc.DrawRectangle(A(Ground), null, new Rect(0, 0, ActualWidth, ActualHeight));   // 底色，也让鼠标点得到


        /// <summary>一次要画的全部数据，备好以后不再变：后台线程画的时候，界面线程照常换数据。</summary>
        sealed class Scene
        {
            public Geo Geo; public List<Node> Nodes; public Dictionary<int, Node> ByIdx; public Dictionary<int, int> Area; public int? Player; public string Layer; public bool ShowSites;
            public HashSet<int> Sites, Later; public List<Clue> Finds; public List<Move> Moves; public double Max; public Dictionary<int, Castle> Owner;
        }
        /// <summary>排好的字和描边的轮廓，留着反复用。界面线程和后台线程各有一份。</summary>
        sealed class Texts
        {
            readonly double _dpi;
            public Texts(double dpi) { _dpi = dpi; }
            public FormattedText Txt(string s, double size, Brush b, bool bold, bool num = false) => new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(num ? Parts.NumFont : Kit.GameFont, FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, b, _dpi);

            // 城名反复画（悬停、平移每帧都画）：排好的字和描边的轮廓留着用
            readonly Dictionary<(string, double, Brush, bool, bool), (FormattedText t, Geometry g)> _text = new Dictionary<(string, double, Brush, bool, bool), (FormattedText, Geometry)>();
            public (FormattedText t, Geometry g) Cached(string s, double size, Brush b, bool bold, bool num = false)
            {
                var k = (s, size, b, bold, num);
                if (_text.TryGetValue(k, out var x)) return x;
                if (_text.Count > 3000) _text.Clear();
                var t = Txt(s, size, b, bold, num); var g = t.BuildGeometry(new Point(0, 0)); g.Freeze();
                return _text[k] = (t, g);
            }
            readonly Dictionary<(string, double, Brush, bool, bool), FormattedText> _plain = new Dictionary<(string, double, Brush, bool, bool), FormattedText>();
            /// <summary>不要描边的：省掉算轮廓。</summary>
            public FormattedText Plain(string s, double size, Brush b, bool bold, bool num = false)
            {
                var k = (s, size, b, bold, num); if (_plain.TryGetValue(k, out var x)) return x;
                if (_plain.Count > 3000) _plain.Clear();
                return _plain[k] = Txt(s, size, b, bold, num);
            }
            public static void Draw(DrawingContext dc, (FormattedText t, Geometry g) x, Pen halo, Point at)
            {
                var m = new TranslateTransform(at.X, at.Y); m.Freeze();
                dc.PushTransform(m); dc.DrawGeometry(null, halo, x.g); dc.Pop();
                dc.DrawText(x.t, at);
            }
        }

        /// <summary>按一个中心、缩放把 Scene 画出来。不碰控件，哪个线程都能用。</summary>
        sealed class Painter
        {
            readonly Scene d; readonly Texts _text; readonly double _w, _h, S; readonly Point _center; public readonly double Zoom;
            public Painter(Scene data, Texts text, Point center, double zoom, double w, double h) { d = data; _text = text; _center = center; Zoom = zoom; _w = w; _h = h; S = Math.Min(w / 760000, h / 420000) * zoom; }
            Point At(Point w) => new Point(_w / 2 + (w.X - _center.X) * S, _h / 2 + (w.Y - _center.Y) * S);
            Point At(MapNode n) => At(new Point(n.X, n.Y));
            bool Own(Castle c) => d.Player != null && c != null && c.Force == d.Player;
            string Role(Castle c) => d.ByIdx.TryGetValue(c.Idx, out var n) ? n.Role : null;
            int Ready(Castle c) => d.ByIdx.TryGetValue(c.Idx, out var n) ? n.Ready : 0;
            Color ForceColor(int force) => MapView.ForceColor(force, d.Player);

            /// <summary>一座城周围地面的颜色。</summary>
            public Color Land(Castle c)
            {
                if (c == null) return Soil;
                bool own = Own(c);
                if (d.Layer == "force") return Mix(Soil, ForceColor(c.Force), own ? 0.27 : 0.5);
                if (d.Layer == "troops") return Mix(Soil, own ? FrontC : FoeC, 0.04 + 0.60 * Math.Pow(Math.Min(1, c.Troops / d.Max), 0.9));
                if (d.Layer == "build") return own && Ready(c) > 0 ? Mix(Soil, Res("Live"), Math.Min(0.6, 0.22 + 0.1 * Ready(c))) : Mix(Soil, C(0x60, 0x66, 0x70), own ? 0.18 : 0.04);
                if (!own) return Mix(Soil, FoeC, 0.20 + 0.06 * (c.Force % 3));   // 深浅略有别，看得出换了一家
                var r = Role(c);
                return r == "front" ? Mix(Soil, FrontC, 0.27) : r == "rear" ? Mix(Soil, RearC, 0.27) : Mix(Soil, C(0x80, 0x84, 0x8C), 0.16);
            }

            /// <summary>地面以上的：箭头、城、矿山、名字。</summary>
            public void Marks(DrawingContext dc, Rect see, Dictionary<int, Rect> names)
            {
                foreach (var m in d.Moves.OrderBy(x => x.Going ? 0 : 1))
                    if (m.From != null && m.To != null && d.ByIdx.TryGetValue(m.From.Idx, out var a) && d.ByIdx.TryGetValue(m.To.Idx, out var b) && a != b) Arrow(dc, At(a.P), At(b.P), m);
                // 城：越要紧的越后画（压在上面）
                foreach (var n in d.Nodes.OrderBy(n => Own(n.C) ? Role(n.C) == "front" ? 2 : 1 : 0)) { var p = At(n.P); if (see.Contains(p)) CastleMark(dc, n, p); }
                Treasure(dc, see);
                Labels(dc, see, names);
            }

            public double Radius(Node n) => (2.0 + 4.2 * Math.Sqrt(n.C.Troops / d.Max)) * Math.Min(1.7, 0.7 + Zoom * 0.10);
            void CastleMark(DrawingContext dc, Node n, Point p)
            {
                bool own = Own(n.C), front = own && Role(n.C) == "front", rear = own && Role(n.C) == "rear";
                double k = Math.Min(1.7, 0.7 + Zoom * 0.10), r = Radius(n);
                var rim = Pen(Ground, 0.95, 1.6);
                void Shape(Brush f, Pen pen, double rr) { if (n.C.IsMain) dc.DrawRectangle(f, pen, new Rect(p.X - rr, p.Y - rr, 2 * rr, 2 * rr)); else dc.DrawEllipse(f, pen, p, rr, rr); }
                if (d.Layer == "build" && own)
                {
                    int u = n.Ready;
                    if (u == 0) Shape(A(C(0x55, 0x5A, 0x63)), rim, 2.2 * k);
                    else
                    {
                        Shape(A(Res("Live")), rim, r + 1.5);
                        if (Zoom > 2.2) { var t = _text.Txt(u.ToString(), 10.5, A(Ground), true); dc.DrawText(t, new Point(p.X - t.Width / 2, p.Y - t.Height / 2)); }
                    }
                }
                else if (front) Shape(A(FrontC), rim, r + 0.8);
                else if (rear) Shape(A(Ground), Pen(RearC, 0.85, 1.4), Math.Max(2.2, r * 0.72));
                else if (own) Shape(A(C(0xA6, 0xAB, 0xB5)), rim, r * 0.85);
                else Shape(A(d.Layer == "force" ? Mix(ForceColor(n.C.Force), C(0xC0, 0xC4, 0xCC), 0.25) : d.Layer == "build" ? C(0x4A, 0x4E, 0x56) : FoeC), rim, r * 0.8);
                // 出门就是敌城：外面套一圈红
                if (own && n.Depth == 1 && d.Layer != "build") dc.DrawEllipse(null, Pen(Res("Alert"), 0.9, 1.3), p, r + 4, r + 4);
            }

            public void Paint(DrawingContext dc, Rect see)
            {
                see.Inflate(90, 90);   // 粗线的一半宽、区块探出去的部分
                // 每段路归两头各自最近的城；领地是谁的，用游戏里的归属
                Castle Of(MapNode n)
                {
                    if (d.Geo.Nearest.TryGetValue(n.Id, out int ci) && d.ByIdx.TryGetValue(ci, out var x) && (!d.Area.TryGetValue(n.Area, out int f) || f == x.C.Force)) return x.C;
                    return d.Area.TryGetValue(n.Area, out int af) ? d.Nodes.Where(z => z.M.Area == n.Area && z.C.Force == af).Select(z => z.C).FirstOrDefault() : null;
                }
                var owner = d.Owner ?? (d.Owner = d.Geo.Map.Nodes.ToDictionary(n => n.Id, Of));   // 只跟数据有关，换位置不重算
                double wide = Math.Max(9, Math.Min(84, 9500 * S));   // 路两边铺开的地面
                var soil = new StreamGeometry(); var by = new Dictionary<Color, StreamGeometry>(); var open = new Dictionary<Color, StreamGeometryContext>();
                var own = new StreamGeometry(); var other = new StreamGeometry(); var minor = new StreamGeometry(); var hide = new StreamGeometry(); var sea = new StreamGeometry(); var clash = new StreamGeometry();
                // 路是弯的：过中间那一点画一段二次曲线；弯得不到 2 像素看不出来，画直线（快）
                bool Flat(Point a, Point m, Point b) => (m - new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2)).Length < 2;
                void Line(StreamGeometryContext g, Point a, Point m, Point b) { g.BeginFigure(a, false, false); if (Flat(a, m, b)) g.LineTo(b, true, true); else g.QuadraticBezierTo(new Point(2 * m.X - (a.X + b.X) / 2, 2 * m.Y - (a.Y + b.Y) / 2), b, true, true); }
                void Half(StreamGeometryContext g, Point a, Point m, Point b) { g.BeginFigure(a, false, false); if (Flat(a, m, b)) { g.LineTo(m, true, true); return; } var k = new Point(2 * m.X - (a.X + b.X) / 2, 2 * m.Y - (a.Y + b.Y) / 2); g.QuadraticBezierTo(new Point((a.X + k.X) / 2, (a.Y + k.Y) / 2), m, true, true); }
                using (var sg = soil.Open()) using (var o1 = own.Open()) using (var o2 = other.Open()) using (var o3 = minor.Open()) using (var o6 = hide.Open()) using (var o4 = sea.Open()) using (var o5 = clash.Open())
                {
                    foreach (var r in d.Geo.Map.Roads)
                    {
                        if (r.Absent) continue;   // 这一局没有的路
                        if (!d.Geo.Node.TryGetValue(r.A, out var a) || !d.Geo.Node.TryGetValue(r.B, out var b)) continue;
                        Point pa = At(a), pb = At(b), mid = At(new Point(r.X, r.Y));
                        if (!see.IntersectsWith(new Rect(pa, pb)) && !see.Contains(mid)) continue;   // 画面外的不录
                        if (r.Sea) { Line(o4, pa, mid, pb); continue; }
                        Line(sg, pa, mid, pb);
                        Castle ca = owner[r.A], cb = owner[r.B];
                        foreach (var (c, from, to) in new[] { (ca, pa, pb), (cb, pb, pa) })
                        {
                            var col = Land(c);
                            if (!open.TryGetValue(col, out var g)) { var geo = new StreamGeometry(); by[col] = geo; open[col] = g = geo.Open(); }
                            Half(g, from, mid, to);
                        }
                        if (r.Hidden) { Line(o6, pa, mid, pb); continue; }
                        if (r.Shortcut) Line(o3, pa, mid, pb);
                        if (Own(ca) != Own(cb) && ca != null && cb != null) Line(o5, pa, mid, pb);
                        else if (!r.Shortcut) Line(Own(ca) ? o1 : o2, pa, mid, pb);
                    }
                    foreach (var g in open.Values) g.Close();
                }
                foreach (var g in by.Values.Concat(new[] { soil, own, other, minor, hide, sea, clash })) g.Freeze();
                dc.DrawGeometry(null, Pen(C(0x26, 0x2B, 0x33), 1, wide + 3), soil);   // 海岸：一圈细边
                // 暗的先铺，亮的盖在上面，前线最清楚
                foreach (var kv in by.OrderBy(k => k.Key.R + k.Key.G + k.Key.B)) dc.DrawGeometry(null, Pen(kv.Key, 1, wide), kv.Value);
                dc.DrawGeometry(null, Pen(C(0x2B, 0x3D, 0x4E), 0.55, 1, dash: true), sea);

                // 城下的区块：放得够大才画，按 石高 / 商业 / 兵舍 上色；能升级的描亮边
                double town = 6000 * S;
                if (town >= 44)
                    foreach (var n in d.Nodes)
                        foreach (var q in n.C.Districts)
                        {
                            if (q.Poly.Count < 3 || !see.Contains(At(new Point(q.Poly[0].x, q.Poly[0].y)))) continue;
                            var dg = new StreamGeometry();
                            using (var c = dg.Open()) { c.BeginFigure(At(new Point(q.Poly[0].x, q.Poly[0].y)), true, true); c.PolyLineTo(q.Poly.Skip(1).Select(z => At(new Point(z.x, z.y))).ToList(), true, true); }
                            dg.Freeze();
                            var dk = Res(q.Kind == District.Koku ? "KokuFg" : q.Kind == District.Commerce ? "Gold" : q.Kind == District.Barrack ? "RearFg" : "Dim");
                            bool up = n.Ups != null && n.Ups.Contains(q);
                            dc.DrawGeometry(A(Mix(Soil, dk, q.Kind < 0 ? 0.12 : 0.36)), up ? Pen(Res("Live"), 1, 1.8) : Pen(Ground, 0.9, 1.2), dg);
                        }

                double lw = Math.Min(2.4, 0.7 + Zoom * 0.13);
                dc.DrawGeometry(null, Pen(C(0x3A, 0x3F, 0x48), 0.9, lw), other);
                dc.DrawGeometry(null, Pen(C(0x8A, 0x86, 0x7A), 0.55, lw), own);
                if (d.Layer != "build") dc.DrawGeometry(null, Pen(Res("Alert"), 0.85, lw + 1), clash);
                dc.DrawGeometry(null, Dashes(ShortC, 0.95, Math.Max(1.1, lw * 0.75), 3.5, 2.5), minor);   // 捷径：亮的短划线
                dc.DrawGeometry(null, Dashes(HideC, 0.95, Math.Max(1.3, lw * 0.8), 0.6, 3), hide);        // 没探明的：点线，中间一个「?」

                // 路口：放大后画小点；打开「可筑城」时画出能筑的（白）和收拢国人众后能筑的（空心）
                double nr = Math.Min(5.5, 1.6 + Zoom * 0.42);
                foreach (var n in d.Geo.Map.Nodes)
                {
                    if (n.Castle >= 0 || n.Sea) continue;
                    var p = At(n); if (!see.Contains(p)) continue;
                    if (d.ShowSites && d.Sites.Contains(n.Id)) dc.DrawEllipse(A(C(0xD8, 0xDA, 0xDF)), Pen(Ground, 0.9, 1.2), p, nr, nr);
                    else if (d.ShowSites && d.Later.Contains(n.Id)) dc.DrawEllipse(A(Ground), Pen(C(0xB9, 0x9B, 0xD6), 1, 1.5), p, nr, nr);
                    else if (Zoom >= 4) dc.DrawEllipse(A(n.Kind == MapNode.Village ? C(0x7E, 0x6A, 0x96) : C(0x55, 0x5A, 0x63)), null, p, nr * 0.55, nr * 0.55);
                }
            }

            readonly List<Rect> _marks = new List<Rect>();   // 矿山和「?」占的地方，城名让开
            /// <summary>
            /// 已经发现的矿山只留个小点，不用管它。要紧的是没发现的：自己的城能找到的画实心大「?」，任何缩放都写明巡察哪座城；
            /// 别家地盘上的现在动不了，画空心小「?」。
            /// </summary>
            void Treasure(DrawingContext dc, Rect see)
            {
                _marks.Clear();
                foreach (var m in d.Geo.Map.Mines.Where(m => m.Found)) { var p = At(new Point(m.X, m.Y)); if (see.Contains(p)) Diamond(dc, p, Math.Min(4.5, 2.6 + Zoom * 0.2), A(m.Silver ? SilverC : GoldC, 0.6), null); }
                var halo = Pen(Ground, 0.85, 3); var said = new HashSet<int>(); var say = new List<(string name, Point p, double q)>();
                foreach (var f in d.Finds.Where(f => f.Castle != null).OrderBy(f => Own(f.Castle) ? 1 : 0))
                {
                    bool own = Own(f.Castle); if (f.Slot != null && !own) continue;
                    var home = d.ByIdx.TryGetValue(f.Castle.Idx, out var hn) ? At(hn.P) : (Point?)null; Point p;
                    if (f.Road != null) p = At(new Point(f.Road.X, f.Road.Y)); else if (f.Mine != null) p = At(new Point(f.Mine.X, f.Mine.Y));
                    else if (f.Slot.Poly.Count > 2 && 6000 * S >= 44) p = At(new Point(f.Slot.Poly.Average(z => (double)z.x), f.Slot.Poly.Average(z => (double)z.y)));
                    else if (home != null && !said.Contains(f.Castle.Idx)) p = home.Value + new Vector(-13, -11); else continue;   // 缩小时区块挤成一点：城旁边标一个就够
                    if (!see.Contains(p)) continue;
                    double q = own ? Math.Min(9, 7 + Zoom * 0.2) : 5;
                    var ring = f.Mine != null ? f.Mine.Silver ? SilverC : GoldC : HideC;
                    if (f.Mine != null) Diamond(dc, p, q + 3.5, A(own ? ring : Ground), Pen(own ? Ground : ring, 0.9, 1.4)); else dc.DrawEllipse(A(own ? HideC : Ground), Pen(own ? Ground : HideC, own ? 0.95 : 0.7, own ? 1.6 : 1.1), p, q, q);
                    var t = _text.Cached("?", own ? 13 : 9.5, A(own ? Ground : ring), true); dc.DrawText(t.t, new Point(p.X - t.t.Width / 2, p.Y - t.t.Height / 2));
                    _marks.Add(new Rect(p.X - q, p.Y - q, 2 * q, 2 * q));
                    if (own && (said.Add(f.Castle.Idx) || Zoom >= 5)) say.Add((f.Castle.Name, p, q));
                }
                // 「?」都放好了再写字：右、左、上、下，哪边不压到别的就放哪边
                foreach (var (name, p, q) in say)
                {
                    var s = _text.Cached("巡察 " + name, 12.5, A(HideC), true); double w = s.t.Width, h = s.t.Height;
                    var at = new[] { new Point(p.X + q + 5, p.Y - h / 2), new Point(p.X - q - 5 - w, p.Y - h / 2), new Point(p.X - w / 2, p.Y - q - 2 - h), new Point(p.X - w / 2, p.Y + q + 2) };
                    var ok = at.Where(z => !_marks.Any(m => m.IntersectsWith(new Rect(z.X, z.Y, w, h)))).ToList(); var go = ok.Count > 0 ? ok[0] : at[0];
                    Texts.Draw(dc, s, halo, go); _marks.Add(new Rect(go.X, go.Y, w, h));
                }
            }
            static void Diamond(DrawingContext dc, Point p, double r, Brush f, Pen pen)
            {
                var g = new StreamGeometry();
                using (var c = g.Open()) { c.BeginFigure(new Point(p.X, p.Y - r), true, true); c.PolyLineTo(new[] { new Point(p.X + r, p.Y), new Point(p.X, p.Y + r), new Point(p.X - r, p.Y) }, true, true); }
                g.Freeze(); dc.DrawGeometry(f, pen, g);
            }

            void Arrow(DrawingContext dc, Point a, Point b, Move m)
            {
                var v = b - a; double L = v.Length; if (L < 6) return;
                v.Normalize(); var nrm = new Vector(-v.Y, v.X);
                a += v * 7; b -= v * 9;
                var ctl = new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2) + nrm * Math.Min(60, L * 0.18);
                var col = Res(m.Going ? "RearFg" : "Alert");
                var g = new StreamGeometry();
                using (var c = g.Open()) { c.BeginFigure(a, false, false); c.QuadraticBezierTo(ctl, b, true, true); }
                g.Freeze();
                double w = 1.2 + Math.Min(2.6, m.N * 0.5);
                dc.DrawGeometry(null, Pen(Ground, 0.6, w + 2.5), g);
                dc.DrawGeometry(null, Pen(col, 0.95, w), g);
                var t = b - ctl; t.Normalize(); var q = new Vector(-t.Y, t.X); double hd = 5 + w;
                var head = new StreamGeometry();
                using (var c = head.Open()) { c.BeginFigure(b + t * 4, true, true); c.LineTo(b - t * hd + q * hd * 0.62, true, true); c.LineTo(b - t * hd - q * hd * 0.62, true, true); }
                head.Freeze();
                dc.DrawGeometry(A(col), null, head);
            }

            public string Number(Node n, bool room) => d.Layer == "build" ? Own(n.C) && n.Ready > 0 ? n.Ready + " 格" : "" : room ? n.C.Troops.ToString("N0") : "";
            public Brush NumFg(Node n)
            {
                bool own = Own(n.C); var r = own ? Role(n.C) : null;
                return d.Layer == "build" ? Kit.B("Live") : r == "front" ? Kit.B("Gold") : r == "rear" ? Kit.B("RearFg") : own ? Kit.B("Muted") : d.Layer == "force" ? Kit.B("Dim") : FoeFg;
            }

            /// <summary>城名 + 最大兵力：前线和要紧的先放，压住已放的就不放，放大后自然越来越全。</summary>
            void Labels(DrawingContext dc, Rect see, Dictionary<int, Rect> names)
            {
                var win = new Rect(0, 0, _w, _h);
                var ends = new HashSet<int>(d.Moves.Where(m => m.To != null).Select(m => m.To.Idx));
                int Rank(Node n)
                {
                    if (ends.Contains(n.C.Idx)) return 1;
                    if (!Own(n.C)) return n.C.IsMain ? 5 : 8;
                    if (d.Layer == "build") return n.Ready > 0 ? 2 : 9;
                    return Role(n.C) == "front" ? n.Depth == 1 ? 2 : 3 : n.C.IsMain ? 6 : 7;
                }
                var used = new List<Rect>(_marks);
                var halo = Pen(Ground, 0.85, 3);
                foreach (var (n, k) in d.Nodes.Select(n => (n, k: Rank(n))).OrderBy(x => x.k).ThenByDescending(x => x.n.C.Troops))
                {
                    if (k >= 7 && Zoom < (k == 7 ? 2.8 : k == 8 ? 3.4 : 4)) continue;
                    var p = At(n.P);
                    if (!see.Contains(p)) continue;
                    var room = win.Contains(p) ? win : see; room.Inflate(-2, -2);   // 看得见的城，名字也要整个看得见
                    bool own = Own(n.C), front = own && Role(n.C) == "front", rear = own && Role(n.C) == "rear";
                    var fg = !own ? d.Layer == "role" || d.Layer == "troops" ? FoeFg : Kit.B("Dim") : front ? Kit.B("Fg") : rear ? Kit.B("RearFg") : Kit.B("Muted");
                    var tc = _text.Cached(n.C.Name, k <= 1 ? 13 : front ? 12 : 11, fg, k <= 1 || front); var t = tc.t;
                    // 数字：可升级图层写几格，其余写最大兵力
                    string num = Number(n, k <= 3 || d.Layer == "troops" || Zoom >= 3.4);
                    (FormattedText t, Geometry g)? uc = num.Length > 0 ? _text.Cached(num, k <= 1 ? 13 : 11.5, NumFg(n), front, num: true) : ((FormattedText, Geometry)?)null; var u = uc?.t;
                    double tw = t.Width + (u != null ? u.Width + 4 : 0), th = t.Height;
                    Rect box = Rect.Empty;
                    foreach (var (dx, dy) in new[] { (11.0, -0.5), (-11 - tw, -0.5), (-tw / 2, 0.6), (-tw / 2, -1.65) })
                    {
                        var r = new Rect(p.X + dx, p.Y + dy * th, tw, th);
                        if (!room.Contains(r) || used.Any(z => z.IntersectsWith(r))) continue;
                        box = r; break;
                    }
                    if (box.IsEmpty) continue;
                    used.Add(new Rect(box.X - 3, box.Y - 1, box.Width + 6, box.Height + 2));
                    names[n.C.Idx] = new Rect(box.X - p.X, box.Y - p.Y, box.Width, box.Height);
                    Texts.Draw(dc, tc, halo, box.TopLeft);
                    if (uc != null) Texts.Draw(dc, uc.Value, halo, new Point(box.X + t.Width + 4, box.Y + (t.Height - u.Height) / 2 + 0.5));
                }
            }
        }
    }
}
