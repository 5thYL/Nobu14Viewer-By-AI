using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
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
    /// </summary>
    public sealed class MapView : FrameworkElement
    {
        /// <summary>一条调动：从哪座城到哪座城、几个人。Going = 已经在路上（蓝），否则还要你去调（朱红）。</summary>
        public sealed class Move { public Castle From, To; public int N; public bool Going; }
        sealed class Node { public Castle C; public MapNode M; public Point P; }

        readonly List<Node> _nodes = new List<Node>();
        readonly Dictionary<int, Node> _byIdx = new Dictionary<int, Node>();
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
        /// <summary>陆地和路只在缩放 / 数据变了时重画；平移整层挪过去，悬停、选中只画上面的薄层。</summary>
        DrawingGroup _land; (double, double, double, string, bool) _landKey; Point _landCenter;

        public event Action<Castle> Hover, Picked, Opened;
        public int? Selected { get => _sel; set { if (_sel != value) { _sel = value; InvalidateVisual(); } } }
        public int Count => _nodes.Count;

        public MapView()
        {
            ClipToBounds = true; Focusable = false;
            SizeChanged += (s, e) => { if (_all) FitAll(); else if (!_touched) FitOwn(); };   // 没自己拖过 / 缩放过，窗口变大小就重新对准
        }

        long _stamp; object _list;
        /// <summary>换数据。stamp = 影响上色的东西（定位、能升级）的指纹，和上次一样、数据也没重读就不重画。</summary>
        public void SetWorld(Geo geo, List<Castle> castles, Dictionary<int, int> areaForce, long stamp)
        {
            if (ReferenceEquals(geo, _geo) && ReferenceEquals(castles, _list) && stamp == _stamp && _nodes.Count > 0) return;
            _stamp = stamp; _list = castles;
            _geo = geo; _area = areaForce;
            var at = geo.Map.Nodes.Where(n => n.Castle >= 0).GroupBy(n => n.Castle).ToDictionary(g => g.Key, g => g.First());
            _nodes.Clear(); _byIdx.Clear();
            foreach (var c in castles)
                if (at.TryGetValue(c.Idx, out var m)) { var n = new Node { C = c, M = m, P = new Point(m.X, m.Y) }; _nodes.Add(n); _byIdx[c.Idx] = n; }
            _hot = null; Redraw();
            if (!_fitted) FitOwn();
        }
        /// <summary>数据或图层变了：整张重画。</summary>
        public void Redraw() { _land = null; InvalidateVisual(); }

        // 底图几千段粗线，没有显卡加速（远程桌面）时每画一次要几十毫秒。停下来以后在后台线程烘成一张图，悬停、平移只贴图；
        // 四周多画一圈，拖出这一圈才临时用矢量，松手后按新位置重烘。
        const double Margin0 = 0.25;
        BitmapSource _baked; DrawingGroup _bakedOf; Rect _bakedAt; DispatcherTimer _bakeWait;
        /// <summary>底图已经烘好（测试用）。</summary>
        public bool Baked => _baked != null && ReferenceEquals(_bakedOf, _land);
        void BakeSoon()
        {
            if (_bakeWait == null) { _bakeWait = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) }; _bakeWait.Tick += (s, e) => { _bakeWait.Stop(); Bake(); }; }
            _bakeWait.Stop(); _bakeWait.Start();
        }
        void Bake()
        {
            var land = _land; if (land == null || ActualWidth < 50 || ActualHeight < 50) return;
            double W = ActualWidth, H = ActualHeight, k = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var sh = Shift();
            var at = new Rect(-W * Margin0 - sh.X, -H * Margin0 - sh.Y, W * (1 + 2 * Margin0), H * (1 + 2 * Margin0));   // 底图坐标里的范围
            var th = new Thread(() =>
            {
                BitmapSource bmp = null;
                try
                {
                    var v = new DrawingVisual();
                    using (var d = v.RenderOpen()) { d.PushTransform(new TranslateTransform(-at.X, -at.Y)); d.DrawDrawing(land); }
                    var rt = new RenderTargetBitmap((int)Math.Ceiling(at.Width * k), (int)Math.Ceiling(at.Height * k), 96 * k, 96 * k, PixelFormats.Pbgra32);
                    rt.Render(v); rt.Freeze(); bmp = rt;
                }
                catch (Exception) { }   // 内存不够之类：继续用矢量画，只是慢
                Dispatcher.BeginInvoke(new Action(() => { if (bmp == null || !ReferenceEquals(land, _land)) return; _baked = bmp; _bakedOf = land; _bakedAt = at; InvalidateVisual(); }));
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
            th.SetApartmentState(ApartmentState.STA); th.Start();
        }
        /// <summary>底图从画的时候到现在挪了多少（取整像素，贴图不发虚）。</summary>
        Vector Shift()
        {
            double k = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            return new Vector(Math.Round((_landCenter.X - _center.X) * S * k) / k, Math.Round((_landCenter.Y - _center.Y) * S * k) / k);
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
            _center = new Point((x0 + x1) / 2, (y0 + y1) / 2);
            _zoom = Math.Max(0.6, Math.Min(14, Math.Min(ActualWidth / (x1 - x0), ActualHeight / (y1 - y0)) / Base));
            _fitted = true;
            InvalidateVisual();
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
            _center = n.P; _zoom = Math.Max(_zoom, zoom); _fitted = true; Selected = c.Idx; InvalidateVisual();
        }
        /// <summary>选中一座城；在画面外才挪过去，不改缩放。</summary>
        public void Reveal(Castle c)
        {
            if (c == null || !_byIdx.TryGetValue(c.Idx, out var n)) return;
            var p = At(n.P);
            if (p.X < 40 || p.Y < 60 || p.X > ActualWidth - 40 || p.Y > ActualHeight - 40) { _touched = true; _all = false; _center = n.P; }
            _sel = c.Idx; InvalidateVisual();
        }
        /// <summary>屏幕上某座城的位置（测试用）。</summary>
        public Point PointOf(Castle c) => _byIdx.TryGetValue(c.Idx, out var n) ? At(n.P) : new Point(-1, -1);

        Node Hit(Point s)
        {
            Node best = null; double bd = double.MaxValue; var w = World(s);
            foreach (var n in _nodes) { double d = (n.P - w).Length; if (d < bd) { bd = d; best = n; } }
            return bd * S <= Math.Max(18, Math.Min(60, 5000 * S)) ? best : null;
        }
        public Castle HitCastle(Point s) => Hit(s)?.C;

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            var s = e.GetPosition(this); var w = World(s);
            _touched = true; _all = false;
            _zoom = Math.Max(0.8, Math.Min(16, _zoom * Math.Pow(1.0015, e.Delta)));
            _center = new Point(w.X - (s.X - ActualWidth / 2) / S, w.Y - (s.Y - ActualHeight / 2) / S);
            e.Handled = true;
            InvalidateVisual();
        }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2) { if (Hit(e.GetPosition(this)) is Node n) Opened?.Invoke(n.C); return; }
            _drag = e.GetPosition(this); _dragCenter = _center; _moved = false; CaptureMouse();
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            var s = e.GetPosition(this);
            if (_drag is Point d)
            {
                var v = s - d;
                if (v.Length > 4) _moved = true;
                if (_moved) { _touched = true; _all = false; _center = new Point(_dragCenter.X - v.X / S, _dragCenter.Y - v.Y / S); Cursor = Cursors.SizeAll; InvalidateVisual(); }
                return;
            }
            var h = Hit(s);
            if (h == _hot) return;
            _hot = h; Cursor = h != null ? Cursors.Hand : null;
            Hover?.Invoke(h?.C); InvalidateVisual();
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (_drag == null) return;
            _drag = null; ReleaseMouseCapture(); Cursor = null;
            if (!_moved && Hit(e.GetPosition(this)) is Node n) Pick(n.C);
        }
        public void Pick(Castle c) { Selected = c.Idx; Picked?.Invoke(c); }
        protected override void OnMouseLeave(MouseEventArgs e) { if (_hot != null && _drag == null) { _hot = null; Hover?.Invoke(null); InvalidateVisual(); } }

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
        public Color ForceColor(int force) => force == Player ? Res("Gold") : force == 0 ? C(0x3A, 0x3E, 0x46) : Others[force % Others.Length];
        static Color FrontC => Res("Gold"); static Color RearC => Res("RearFg");
        /// <summary>别家：暗红。和前线的金、后方的蓝是三个不同色系；要分是哪一家看「势力」图层。</summary>
        public static readonly Color FoeC = C(0xA8, 0x4C, 0x48);
        static readonly Brush FoeFg = A(C(0xA0, 0x74, 0x70));
        /// <summary>城的底色（测试用）。</summary>
        public Color LandOf(Castle c) => Land(c, _nodes.Count > 0 ? _nodes.Max(n => (double)n.C.Troops) : 1);

        bool Own(Castle c) => Player != null && c != null && c.Force == Player;
        /// <summary>一座城周围地面的颜色。</summary>
        Color Land(Castle c, double max)
        {
            if (c == null) return Soil;
            bool own = Own(c);
            if (Layer == "force") return Mix(Soil, ForceColor(c.Force), own ? 0.27 : 0.5);
            if (Layer == "troops") return Mix(Soil, own ? FrontC : FoeC, 0.04 + 0.60 * Math.Pow(Math.Min(1, c.Troops / max), 0.9));
            if (Layer == "build") return own && ReadyOf(c) > 0 ? Mix(Soil, Res("Live"), Math.Min(0.6, 0.22 + 0.1 * ReadyOf(c))) : Mix(Soil, C(0x60, 0x66, 0x70), own ? 0.18 : 0.04);
            if (!own) return Mix(Soil, FoeC, 0.20 + 0.06 * (c.Force % 3));   // 深浅略有别，看得出换了一家
            var r = RoleOf(c);
            return r == "front" ? Mix(Soil, FrontC, 0.27) : r == "rear" ? Mix(Soil, RearC, 0.27) : Mix(Soil, C(0x80, 0x84, 0x8C), 0.16);
        }

        protected override void OnRender(DrawingContext dc)
        {
            double W = ActualWidth, H = ActualHeight;
            dc.DrawRoundedRectangle(A(Ground), null, new Rect(0, 0, W, H), 12, 12);
            if (_nodes.Count == 0) return;
            double max = _nodes.Max(n => (double)n.C.Troops);
            var key = (_zoom, W, H, Layer, ShowSites);
            if (_land == null || !_landKey.Equals(key))
            {
                _land = new DrawingGroup(); _landKey = key; _landCenter = _center;
                using (var d = _land.Open()) Paint(d, max);
                _land.Freeze(); _baked = null; BakeSoon();
            }
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, W, H), 12, 12));
            var mv = Shift(); var shift = new TranslateTransform(mv.X, mv.Y); shift.Freeze();
            dc.PushTransform(shift);
            if (Baked && _bakedAt.Contains(new Rect(-mv.X, -mv.Y, W, H))) dc.DrawImage(_baked, new Rect(_bakedAt.X, _bakedAt.Y, _baked.Width, _baked.Height));
            else { dc.DrawDrawing(_land); if (Baked) BakeSoon(); }
            dc.Pop();

            foreach (var m in Moves.OrderBy(x => x.Going ? 0 : 1))
                if (m.From != null && m.To != null && _byIdx.TryGetValue(m.From.Idx, out var a) && _byIdx.TryGetValue(m.To.Idx, out var b) && a != b) Arrow(dc, At(a.P), At(b.P), m);

            // 城：越要紧的越后画（压在上面）
            foreach (var n in _nodes.OrderBy(n => Own(n.C) ? RoleOf(n.C) == "front" ? 2 : 1 : 0))
            {
                var p = At(n.P);
                if (p.X < -20 || p.Y < -20 || p.X > W + 20 || p.Y > H + 20) continue;
                CastleMark(dc, n, p, max);
            }
            Treasure(dc, W, H);
            Labels(dc, W, H);
            dc.Pop();
        }

        void CastleMark(DrawingContext dc, Node n, Point p, double max)
        {
            bool own = Own(n.C), front = own && RoleOf(n.C) == "front", rear = own && RoleOf(n.C) == "rear";
            double k = Math.Min(1.7, 0.7 + _zoom * 0.10), r = (2.0 + 4.2 * Math.Sqrt(n.C.Troops / max)) * k;
            var rim = Pen(Ground, 0.95, 1.6);
            void Shape(Brush f, Pen pen, double rr) { if (n.C.IsMain) dc.DrawRectangle(f, pen, new Rect(p.X - rr, p.Y - rr, 2 * rr, 2 * rr)); else dc.DrawEllipse(f, pen, p, rr, rr); }
            if (Layer == "build" && own)
            {
                int u = ReadyOf(n.C);
                if (u == 0) Shape(A(C(0x55, 0x5A, 0x63)), rim, 2.2 * k);
                else
                {
                    Shape(A(Res("Live")), rim, r + 1.5);
                    if (_zoom > 2.2) { var t = Txt(u.ToString(), 10.5, A(Ground), true); dc.DrawText(t, new Point(p.X - t.Width / 2, p.Y - t.Height / 2)); }
                }
            }
            else if (front) Shape(A(FrontC), rim, r + 0.8);
            else if (rear) Shape(A(Ground), Pen(RearC, 0.85, 1.4), Math.Max(2.2, r * 0.72));
            else if (own) Shape(A(C(0xA6, 0xAB, 0xB5)), rim, r * 0.85);
            else Shape(A(Layer == "force" ? Mix(ForceColor(n.C.Force), C(0xC0, 0xC4, 0xCC), 0.25) : Layer == "build" ? C(0x4A, 0x4E, 0x56) : FoeC), rim, r * 0.8);
            // 出门就是敌城：外面套一圈红
            if (own && DepthOf(n.C) == 1 && Layer != "build") dc.DrawEllipse(null, Pen(Res("Alert"), 0.9, 1.3), p, r + 4, r + 4);
            if (n.C.Idx == _sel || n == _hot) dc.DrawEllipse(null, Pen(Res("Fg"), 1, 1.8), p, r + 7, r + 7);
        }

        void Paint(DrawingContext dc, double max)
        {
            // 每段路归两头各自最近的城；领地是谁的，用游戏里的归属
            Castle Of(MapNode n)
            {
                if (_geo.Nearest.TryGetValue(n.Id, out int ci) && _byIdx.TryGetValue(ci, out var x) && (!_area.TryGetValue(n.Area, out int f) || f == x.C.Force)) return x.C;
                return _area.TryGetValue(n.Area, out int af) ? _nodes.Where(z => z.M.Area == n.Area && z.C.Force == af).Select(z => z.C).FirstOrDefault() : null;
            }
            var owner = _geo.Map.Nodes.ToDictionary(n => n.Id, Of);
            double wide = Math.Max(9, Math.Min(84, 9500 * S));   // 路两边铺开的地面
            var soil = new StreamGeometry(); var by = new Dictionary<Color, StreamGeometry>(); var open = new Dictionary<Color, StreamGeometryContext>();
            var own = new StreamGeometry(); var other = new StreamGeometry(); var minor = new StreamGeometry(); var hide = new StreamGeometry(); var sea = new StreamGeometry(); var clash = new StreamGeometry();
            // 路是弯的：过中间那一点画一段二次曲线；弯得不到 2 像素看不出来，画直线（快）
            bool Flat(Point a, Point m, Point b) => (m - new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2)).Length < 2;
            void Line(StreamGeometryContext g, Point a, Point m, Point b) { g.BeginFigure(a, false, false); if (Flat(a, m, b)) g.LineTo(b, true, true); else g.QuadraticBezierTo(new Point(2 * m.X - (a.X + b.X) / 2, 2 * m.Y - (a.Y + b.Y) / 2), b, true, true); }
            void Half(StreamGeometryContext g, Point a, Point m, Point b) { g.BeginFigure(a, false, false); if (Flat(a, m, b)) { g.LineTo(m, true, true); return; } var k = new Point(2 * m.X - (a.X + b.X) / 2, 2 * m.Y - (a.Y + b.Y) / 2); g.QuadraticBezierTo(new Point((a.X + k.X) / 2, (a.Y + k.Y) / 2), m, true, true); }
            using (var sg = soil.Open()) using (var o1 = own.Open()) using (var o2 = other.Open()) using (var o3 = minor.Open()) using (var o6 = hide.Open()) using (var o4 = sea.Open()) using (var o5 = clash.Open())
            {
                foreach (var r in _geo.Map.Roads)
                {
                    if (r.Absent) continue;   // 这一局没有的路
                    if (!_geo.Node.TryGetValue(r.A, out var a) || !_geo.Node.TryGetValue(r.B, out var b)) continue;
                    Point pa = At(a), pb = At(b), mid = At(new Point(r.X, r.Y));
                    if (r.Sea) { Line(o4, pa, mid, pb); continue; }
                    Line(sg, pa, mid, pb);
                    Castle ca = owner[r.A], cb = owner[r.B];
                    foreach (var (c, from, to) in new[] { (ca, pa, pb), (cb, pb, pa) })
                    {
                        var col = Land(c, max);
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
                foreach (var n in _nodes)
                    foreach (var d in n.C.Districts)
                    {
                        if (d.Poly.Count < 3) continue;
                        var dg = new StreamGeometry();
                        using (var c = dg.Open()) { c.BeginFigure(At(new Point(d.Poly[0].x, d.Poly[0].y)), true, true); c.PolyLineTo(d.Poly.Skip(1).Select(q => At(new Point(q.x, q.y))).ToList(), true, true); }
                        dg.Freeze();
                        var dk = Res(d.Kind == District.Koku ? "KokuFg" : d.Kind == District.Commerce ? "Gold" : d.Kind == District.Barrack ? "RearFg" : "Dim");
                        bool up = Own(n.C) && CanUp(n.C, d);
                        dc.DrawGeometry(A(Mix(Soil, dk, d.Kind < 0 ? 0.12 : 0.36)), up ? Pen(Res("Live"), 1, 1.8) : Pen(Ground, 0.9, 1.2), dg);
                    }

            double lw = Math.Min(2.4, 0.7 + _zoom * 0.13);
            dc.DrawGeometry(null, Pen(C(0x3A, 0x3F, 0x48), 0.9, lw), other);
            dc.DrawGeometry(null, Pen(C(0x8A, 0x86, 0x7A), 0.55, lw), own);
            if (Layer != "build") dc.DrawGeometry(null, Pen(Res("Alert"), 0.85, lw + 1), clash);
            dc.DrawGeometry(null, Dashes(ShortC, 0.95, Math.Max(1.1, lw * 0.75), 3.5, 2.5), minor);   // 捷径：亮的短划线
            dc.DrawGeometry(null, Dashes(HideC, 0.95, Math.Max(1.3, lw * 0.8), 0.6, 3), hide);        // 没探明的：点线，中间一个「?」

            // 路口：放大后画小点；打开「可筑城」时画出能筑的（白）和收拢国人众后能筑的（空心）
            double nr = Math.Min(5.5, 1.6 + _zoom * 0.42);
            foreach (var n in _geo.Map.Nodes)
            {
                if (n.Castle >= 0 || n.Sea) continue;
                var p = At(n);
                if (ShowSites && Sites.Contains(n.Id)) dc.DrawEllipse(A(C(0xD8, 0xDA, 0xDF)), Pen(Ground, 0.9, 1.2), p, nr, nr);
                else if (ShowSites && LaterSites.Contains(n.Id)) dc.DrawEllipse(A(Ground), Pen(C(0xB9, 0x9B, 0xD6), 1, 1.5), p, nr, nr);
                else if (_zoom >= 4) dc.DrawEllipse(A(n.Kind == MapNode.Village ? C(0x7E, 0x6A, 0x96) : C(0x55, 0x5A, 0x63)), null, p, nr * 0.55, nr * 0.55);
            }
        }

        readonly List<Rect> _marks = new List<Rect>();   // 矿山和「?」占的地方，城名让开
        /// <summary>金山银山（菱形）和没探明的东西（「?」，放大后写巡察哪座城能找到）。</summary>
        void Treasure(DrawingContext dc, double W, double H)
        {
            _marks.Clear();
            var halo = Pen(Ground, 0.85, 3); double r = Math.Min(8, 4.2 + _zoom * 0.4);
            void Say(string s, Point p, Brush fg, double off)
            {
                var t = Cached(s, 11.5, fg, false); var at = new Point(p.X + off, p.Y - t.t.Height / 2);
                Draw(dc, t, halo, at); _marks.Add(new Rect(at.X, at.Y, t.t.Width, t.t.Height));
            }
            bool Out(Point p) => p.X < 0 || p.Y < 0 || p.X > W || p.Y > H;
            foreach (var m in _geo.Map.Mines.Where(m => m.Found))
            {
                var p = At(new Point(m.X, m.Y)); if (Out(p)) continue;
                Diamond(dc, p, r, A(m.Silver ? SilverC : GoldC), Pen(Ground, 0.95, 1.6));
                _marks.Add(new Rect(p.X - r, p.Y - r, 2 * r, 2 * r));
                if (_zoom >= 3.4) Say(m.Name, p, A(m.Silver ? SilverC : GoldC), r + 3);
            }
            foreach (var f in Finds.Where(f => f.Road != null || f.Mine != null))
            {
                var p = At(f.Road != null ? new Point(f.Road.X, f.Road.Y) : new Point(f.Mine.X, f.Mine.Y)); if (Out(p)) continue;
                double q = Math.Max(6.5, r);
                if (f.Mine != null) Diamond(dc, p, q + 3, A(Ground), Pen(f.Mine.Silver ? SilverC : GoldC, 1, 1.5)); else dc.DrawEllipse(A(Ground), Pen(HideC, 1, 1.4), p, q, q);
                var t = Cached("?", 11.5, A(HideC), true); dc.DrawText(t.t, new Point(p.X - t.t.Width / 2, p.Y - t.t.Height / 2));
                _marks.Add(new Rect(p.X - q, p.Y - q, 2 * q, 2 * q));
                if (_zoom >= 3) Say((f.Mine != null ? f.Mine.Name + " · " : "") + (Own(f.Castle) ? "巡察 " + f.Castle.Name : "没探明"), p, A(HideC), q + 5);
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

        FormattedText Txt(string s, double size, Brush b, bool bold, bool num = false) => new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(num ? Parts.NumFont : Kit.GameFont, FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);

        // 城名反复画（悬停、平移每帧都画）：排好的字和描边的轮廓留着用
        readonly Dictionary<(string, double, Brush, bool, bool), (FormattedText t, Geometry g)> _text = new Dictionary<(string, double, Brush, bool, bool), (FormattedText, Geometry)>();
        (FormattedText t, Geometry g) Cached(string s, double size, Brush b, bool bold, bool num = false)
        {
            var k = (s, size, b, bold, num);
            if (_text.TryGetValue(k, out var x)) return x;
            if (_text.Count > 3000) _text.Clear();
            var t = Txt(s, size, b, bold, num); var g = t.BuildGeometry(new Point(0, 0)); g.Freeze();
            return _text[k] = (t, g);
        }
        static void Draw(DrawingContext dc, (FormattedText t, Geometry g) x, Pen halo, Point at)
        {
            var m = new TranslateTransform(at.X, at.Y); m.Freeze();
            dc.PushTransform(m); dc.DrawGeometry(null, halo, x.g); dc.Pop();
            dc.DrawText(x.t, at);
        }

        /// <summary>城名 + 最大兵力：前线和要紧的先放，压住已放的就不放，放大后自然越来越全。</summary>
        void Labels(DrawingContext dc, double W, double H)
        {
            var ends = new HashSet<int>(Moves.Where(m => m.To != null).Select(m => m.To.Idx));
            int Rank(Node n)
            {
                if (n == _hot || n.C.Idx == _sel) return 0;
                if (ends.Contains(n.C.Idx)) return 1;
                if (!Own(n.C)) return n.C.IsMain ? 5 : 8;
                if (Layer == "build") return ReadyOf(n.C) > 0 ? 2 : 9;
                return RoleOf(n.C) == "front" ? DepthOf(n.C) == 1 ? 2 : 3 : n.C.IsMain ? 6 : 7;
            }
            var used = new List<Rect>(_marks);
            var halo = Pen(Ground, 0.85, 3);
            foreach (var (n, k) in _nodes.Select(n => (n, k: Rank(n))).OrderBy(x => x.k).ThenByDescending(x => x.n.C.Troops))
            {
                if (k >= 7 && _zoom < (k == 7 ? 2.8 : k == 8 ? 3.4 : 4)) continue;
                var p = At(n.P);
                if (p.X < 0 || p.Y < 0 || p.X > W || p.Y > H) continue;
                bool own = Own(n.C), front = own && RoleOf(n.C) == "front", rear = own && RoleOf(n.C) == "rear";
                var fg = k == 0 ? Kit.B("Fg") : !own ? Layer == "role" || Layer == "troops" ? FoeFg : Kit.B("Dim") : front ? Kit.B("Fg") : rear ? Kit.B("RearFg") : Kit.B("Muted");
                var tc = Cached(n.C.Name, k <= 1 ? 13 : front ? 12 : 11, fg, k <= 1 || front); var t = tc.t;
                // 数字：可升级图层写几格，其余写最大兵力
                string num = Layer == "build" ? own && ReadyOf(n.C) > 0 ? ReadyOf(n.C) + " 格" : "" : k <= 3 || Layer == "troops" || _zoom >= 3.4 ? n.C.Troops.ToString("N0") : "";
                (FormattedText t, Geometry g)? uc = num.Length > 0 ? Cached(num, k <= 1 ? 13 : 11.5, Layer == "build" ? Kit.B("Live") : front ? Kit.B("Gold") : rear ? Kit.B("RearFg") : own ? Kit.B("Muted") : Layer == "force" ? Kit.B("Dim") : FoeFg, front, num: true) : ((FormattedText, Geometry)?)null; var u = uc?.t;
                double tw = t.Width + (u != null ? u.Width + 4 : 0), th = t.Height;
                Rect box = Rect.Empty;
                foreach (var (dx, dy) in new[] { (11.0, -0.5), (-11 - tw, -0.5), (-tw / 2, 0.6), (-tw / 2, -1.65) })
                {
                    var r = new Rect(p.X + dx, p.Y + dy * th, tw, th);
                    if (r.Left < 2 || r.Right > W - 2 || r.Top < 2 || r.Bottom > H - 2 || used.Any(z => z.IntersectsWith(r))) continue;
                    box = r; break;
                }
                if (box.IsEmpty) continue;
                used.Add(new Rect(box.X - 3, box.Y - 1, box.Width + 6, box.Height + 2));
                Draw(dc, tc, halo, box.TopLeft);
                if (uc != null) Draw(dc, uc.Value, halo, new Point(box.X + t.Width + 4, box.Y + (t.Height - u.Height) / 2 + 0.5));
            }
        }
    }
}
