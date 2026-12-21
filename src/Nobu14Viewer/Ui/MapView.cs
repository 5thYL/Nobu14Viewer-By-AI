using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 势力地图。城的位置 = 它城下区块边界点的平均（区块坐标就是游戏大地图坐标，不用另存位置）。
    /// 领地 = 每座城的泰森多边形，再用固定半径裁一圈，没有城的海面自然留空，连起来就是列岛的样子；同势力相邻的格之间不画线。
    /// 滚轮缩放、拖动平移；悬停 / 点城；Moves 画调动箭头。
    /// </summary>
    public sealed class MapView : FrameworkElement
    {
        /// <summary>陆地那几层（海岸、领地、城区、边界）只在视野 / 数据变了时重画；悬停、选中只画上面的薄层。</summary>
        DrawingGroup _land; (double, double, double, string) _landKey; Point _landCenter;
        /// <summary>一条调动：从哪座城到哪座城、几个人。Going = 已经在路上（蓝），否则还要你去调（朱红）。</summary>
        public sealed class Move { public Castle From, To; public int N; public bool Going; }

        sealed class Node { public Castle C; public Point P; public Point[] Cell; public int[] Owner; public Geometry G; }

        readonly List<Node> _nodes = new List<Node>();
        readonly Dictionary<int, Node> _byIdx = new Dictionary<int, Node>();
        public List<Move> Moves = new List<Move>();
        public Func<Castle, string> RoleOf = c => null;
        public Func<Castle, bool> Issue = c => false;
        public int? Player;
        /// <summary>force 势力 / role 定位 / troops 兵力。</summary>
        public string Layer = "force";
        double _zoom = 1; Point _center; bool _fitted;
        /// <summary>自己拖过、缩放过或跳到了某座城：不再自动对准。_all = 现在停在「全国」。</summary>
        bool _touched, _all;
        Node _hot; int? _sel;
        Point? _drag; Point _dragCenter; bool _moved;

        public event Action<Castle> Hover, Picked, Opened;
        public int? Selected { get => _sel; set { if (_sel != value) { _sel = value; InvalidateVisual(); } } }
        public int Count => _nodes.Count;

        public MapView()
        {
            ClipToBounds = true; Focusable = false;
            SizeChanged += (s, e) => { if (_all) FitAll(); else if (!_touched) FitOwn(); };   // 没自己拖过 / 缩放过，窗口变大小就重新对准
        }

        const double Reach = 21500;   // 一座城的领地最多伸多远（相邻城中位距离约 10,000）

        public void SetCastles(IEnumerable<Castle> castles)
        {
            var list = castles.Select(c => (c, pts: c.Districts.SelectMany(d => d.Poly).ToList())).Where(x => x.pts.Count > 0)
                .Select(x => (x.c, p: new Point(x.pts.Average(q => (double)q.x), x.pts.Average(q => (double)q.y)))).ToList();
            bool same = list.Count == _nodes.Count && list.Zip(_nodes, (a, b) => a.c.Idx == b.C.Idx && (a.p - b.P).Length < 1).All(x => x);
            if (same) { for (int i = 0; i < list.Count; i++) _nodes[i].C = list[i].c; }
            else
            {
                _nodes.Clear(); _byIdx.Clear();
                foreach (var (c, p) in list) { var n = new Node { C = c, P = p }; _nodes.Add(n); _byIdx[c.Idx] = n; }
                foreach (var n in _nodes) Cut(n);
            }
            _hot = null; _land = null;
            if (!_fitted) FitOwn();
            InvalidateVisual();
        }

        /// <summary>泰森多边形：从半径 Reach 的正多边形开始，用和每个近邻的中垂线切。Owner[i] = 第 i 条边是和谁切出来的（-1 = 外圈）。</summary>
        void Cut(Node n)
        {
            // 外圈不是正圆：按城的序号加几道起伏，连起来像海岸线，而不是一枚枚硬币
            const int K = 72;
            double f1 = n.C.Idx * 2.399, f2 = n.C.Idx * 1.117, f3 = n.C.Idx * 3.77;
            double Rad(double a) => Reach * (0.80 + 0.085 * Math.Sin(3 * a + f1) + 0.055 * Math.Sin(5 * a + f2) + 0.035 * Math.Sin(11 * a + f3));
            var poly = Enumerable.Range(0, K).Select(i => i * 2 * Math.PI / K).Select(a => (p: new Point(n.P.X + Rad(a) * Math.Cos(a), n.P.Y + Rad(a) * Math.Sin(a)), o: -1)).ToList();
            for (int m = 0; m < _nodes.Count; m++)
            {
                var q = _nodes[m];
                if (q == n || (q.P - n.P).Length > 2 * Reach) continue;
                var mid = new Point((n.P.X + q.P.X) / 2, (n.P.Y + q.P.Y) / 2); var dir = q.P - n.P;
                double Side(Point p) => (p.X - mid.X) * dir.X + (p.Y - mid.Y) * dir.Y;
                var outp = new List<(Point p, int o)>();
                for (int i = 0; i < poly.Count; i++)
                {
                    var a = poly[i]; var b = poly[(i + 1) % poly.Count];
                    double sa = Side(a.p), sb = Side(b.p);
                    if (sa <= 0) outp.Add(a);
                    if (sa <= 0 != sb <= 0)
                    {
                        double t = sa / (sa - sb); var x = a.p + (b.p - a.p) * t;
                        outp.Add((x, sa <= 0 ? m : a.o));   // 出去的点起，这条边归 m；回来的点起，接着走原来那条边
                    }
                }
                poly = outp;
                if (poly.Count < 3) break;
            }
            n.Cell = poly.Select(x => x.p).ToArray(); n.Owner = poly.Select(x => x.o).ToArray();
        }

        // ---------------- 视图 ----------------
        double Base => Math.Min(ActualWidth / 760000, ActualHeight / 420000);
        double S => Base * _zoom;
        Point At(Point w) => new Point(ActualWidth / 2 + (w.X - _center.X) * S, ActualHeight / 2 + (w.Y - _center.Y) * S);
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
            Fit(own.Count > 0 ? own : _nodes, 22000);
        }
        public void FitAll() { _touched = _all = true; Fit(_nodes, 24000); }
        public void Focus(Castle c, double zoom = 5)
        {
            if (c == null || !_byIdx.TryGetValue(c.Idx, out var n)) return;
            _touched = true; _all = false;
            _center = n.P; _zoom = Math.Max(_zoom, zoom); _fitted = true; Selected = c.Idx; InvalidateVisual();
        }
        /// <summary>屏幕上某座城的位置（测试用）。</summary>
        public Point PointOf(Castle c) => _byIdx.TryGetValue(c.Idx, out var n) ? At(n.P) : new Point(-1, -1);

        Node Hit(Point s)
        {
            Node best = null; double bd = double.MaxValue; var w = World(s);
            foreach (var n in _nodes) { double d = (n.P - w).Length; if (d < bd) { bd = d; best = n; } }
            return bd <= Reach && bd * S <= 60 ? best : null;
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

        // ---------------- 画 ----------------
        // 别家的领地：低饱和、亮度相近的一组色，按势力序号取；自己 = 金
        static readonly Color[] Others = { C(0x4E, 0x6B, 0x8C), C(0x6B, 0x5A, 0x86), C(0x4C, 0x7A, 0x70), C(0x86, 0x5C, 0x66), C(0x66, 0x74, 0x4E), C(0x56, 0x62, 0x9A), C(0x7C, 0x6A, 0x50), C(0x4A, 0x74, 0x86), C(0x7A, 0x58, 0x7C), C(0x5C, 0x78, 0x5C) };
        static Color C(int r, int g, int b) => Color.FromRgb((byte)r, (byte)g, (byte)b);
        static Color Res(string k) => ((SolidColorBrush)Kit.B(k)).Color;
        static Brush A(Color c, double a) { var b = new SolidColorBrush(Color.FromArgb((byte)(a * 255), c.R, c.G, c.B)); b.Freeze(); return b; }
        static Pen Pen(Color c, double a, double w) { var p = new Pen(A(c, a), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; p.Freeze(); return p; }
        public Color ForceColor(int force) => force == Player ? Res("Gold") : force == 0 ? C(0x4A, 0x50, 0x5C) : Others[force % Others.Length];

        Color Fill(Castle c, double maxTroops, out double a)
        {
            bool own = c.Force == Player;
            if (Layer == "role" && own)
            {
                var r = RoleOf(c); a = r == null ? 0.16 : 0.42;
                return r == "front" ? Res("Gold") : r == "rear" ? Res("RearFg") : Res("Muted");
            }
            if (Layer == "troops") { a = 0.10 + 0.60 * Math.Pow(Math.Min(1, c.Troops / maxTroops), 0.8); return own ? Res("Gold") : ForceColor(c.Force); }
            a = own ? 0.30 : Layer == "role" ? 0.16 : 0.34;
            return ForceColor(c.Force);
        }

        protected override void OnRender(DrawingContext dc)
        {
            double W = ActualWidth, H = ActualHeight;
            var sea = new LinearGradientBrush(Color.FromRgb(0x10, 0x15, 0x20), Color.FromRgb(0x0C, 0x10, 0x18), 90); sea.Freeze();
            dc.DrawRoundedRectangle(sea, null, new Rect(0, 0, W, H), 12, 12);
            if (_nodes.Count == 0) return;
            double max = _nodes.Max(n => (double)n.C.Troops);

            var key = (_zoom, W, H, Layer);   // 平移不重画，整层挪过去就行
            if (_land == null || !_landKey.Equals(key))
            {
                _land = new DrawingGroup(); _landKey = key; _landCenter = _center;
                using (var d = _land.Open()) Land(d, max);
                _land.Freeze();
            }
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, W, H), 12, 12));
            var shift = new TranslateTransform((_landCenter.X - _center.X) * S, (_landCenter.Y - _center.Y) * S); shift.Freeze();
            dc.PushTransform(shift);
            dc.DrawDrawing(_land);
            foreach (var n in _nodes)
                if (n == _hot || n.C.Idx == _sel) dc.DrawGeometry(A(Res("Fg"), n == _hot ? 0.13 : 0.09), Pen(Res("Fg"), 0.55, 1.3), n.G);
            dc.Pop(); dc.Pop();

            // 调动箭头
            foreach (var m in Moves.OrderBy(x => x.Going ? 0 : 1))
                if (m.From != null && m.To != null && _byIdx.TryGetValue(m.From.Idx, out var a) && _byIdx.TryGetValue(m.To.Idx, out var b) && a != b) Arrow(dc, At(a.P), At(b.P), m);

            // 城
            foreach (var n in _nodes)
            {
                var p = At(n.P);
                if (p.X < -20 || p.Y < -20 || p.X > W + 20 || p.Y > H + 20) continue;
                bool own = n.C.Force == Player; double r = (n.C.IsMain ? 4.2 : 2.6) * Math.Min(1.5, 0.75 + _zoom * 0.09);
                var fill = own ? Issue(n.C) ? Res("Alert") : RoleOf(n.C) == "rear" ? Res("RearFg") : Res("Fg") : ForceColor(n.C.Force);
                if (n.C.IsMain) dc.DrawRectangle(A(fill, own ? 1 : 0.9), Pen(Res("Bg"), 0.9, 1.4), new Rect(p.X - r, p.Y - r, 2 * r, 2 * r));
                else dc.DrawEllipse(A(fill, own ? 1 : 0.8), Pen(Res("Bg"), 0.9, 1.2), p, r, r);
                if (n.C.Idx == _sel || n == _hot) dc.DrawEllipse(null, Pen(Res("Gold"), 1, 2), p, r + 5, r + 5);
            }
            Labels(dc, W, H);
        }

        void Land(DrawingContext dc, double max)
        {
            var pts = _nodes.Select(n => n.Cell.Select(At).ToArray()).ToArray();
            // 边：海岸 / 各势力边界 / 势力内部，各拼成一个图形一次画完
            var coast = new StreamGeometry(); var inner = new StreamGeometry(); var edges = new Dictionary<int, StreamGeometry>(); var open = new Dictionary<int, StreamGeometryContext>();
            using (var cc = coast.Open()) using (var ic = inner.Open())
            {
                for (int k = 0; k < _nodes.Count; k++)
                {
                    var n = _nodes[k]; var p = pts[k];
                    if (!open.TryGetValue(n.C.Force, out var ec)) { var g = new StreamGeometry(); edges[n.C.Force] = g; open[n.C.Force] = ec = g.Open(); }
                    void Runs(Func<int, bool> take, StreamGeometryContext to)
                    {
                        bool on = false;
                        for (int i = 0; i < p.Length; i++)
                        {
                            if (!take(n.Owner[i])) { on = false; continue; }
                            if (!on) to.BeginFigure(p[i], false, false);
                            to.LineTo(p[(i + 1) % p.Length], true, true);
                            on = true;
                        }
                    }
                    Runs(o => o < 0, cc);
                    Runs(o => o >= 0 && _nodes[o].C.Force == n.C.Force, ic);
                    Runs(o => o < 0 || _nodes[o].C.Force != n.C.Force, ec);
                }
                foreach (var x in open.Values) x.Close();
            }
            coast.Freeze(); inner.Freeze(); foreach (var g in edges.Values) g.Freeze();

            // 近岸浅水：由宽到窄叠三道
            var shore = C(0x5A, 0x86, 0xA8); double z = Math.Min(1.6, 0.6 + _zoom * 0.12);
            foreach (var (w, a) in new[] { (30.0, 0.045), (17.0, 0.06), (7.0, 0.10) }) dc.DrawGeometry(null, Pen(shore, a, w * z), coast);

            double town = 6000 * S;   // 一座城的城区在屏幕上大约多宽
            for (int k = 0; k < _nodes.Count; k++)
            {
                var n = _nodes[k];
                var g = new StreamGeometry();
                using (var c = g.Open()) { c.BeginFigure(pts[k][0], true, true); c.PolyLineTo(pts[k].Skip(1).ToList(), true, true); }
                g.Freeze(); n.G = g;
                var col = Fill(n.C, max, out double a);
                dc.DrawGeometry(A(Res("Bg2"), 1), null, g);   // 先垫一层陆地底色，浅水不透上来
                dc.DrawGeometry(A(col, a), null, g);
                // 城区：游戏里真实的区块形状。远看是一片亮斑，放大后按 石高 / 商业 / 兵舍 上色
                if (town < 7) continue;
                if (town < 64)
                {
                    var tg = new StreamGeometry();
                    using (var c = tg.Open()) foreach (var d in n.C.Districts) Poly(c, d);
                    tg.Freeze();
                    dc.DrawGeometry(A(col, Math.Min(0.5, a * 0.75 + 0.06)), null, tg);
                }
                else
                    foreach (var d in n.C.Districts)
                    {
                        var dg = new StreamGeometry();
                        using (var c = dg.Open()) Poly(c, d);
                        dg.Freeze();
                        var dk = Res(d.Kind == District.Koku ? "KokuFg" : d.Kind == District.Commerce ? "Gold" : d.Kind == District.Barrack ? "RearFg" : "Dim");
                        dc.DrawGeometry(A(dk, d.Kind < 0 ? 0.18 : 0.42), Pen(Res("Bg"), 0.8, 1.2), dg);
                    }
            }
            dc.DrawGeometry(null, Pen(Res("Bg"), 0.55, 1), inner);
            foreach (var kv in edges.OrderBy(x => x.Key == Player))
                dc.DrawGeometry(null, Pen(ForceColor(kv.Key), kv.Key == Player ? 0.8 : 0.5, kv.Key == Player ? 1.6 : 1.1), kv.Value);
        }
        void Poly(StreamGeometryContext c, District d)
        {
            if (d.Poly.Count < 3) return;
            c.BeginFigure(At(new Point(d.Poly[0].x, d.Poly[0].y)), true, true);
            c.PolyLineTo(d.Poly.Skip(1).Select(q => At(new Point(q.x, q.y))).ToList(), true, true);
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
            double w = 1.4 + Math.Min(3, m.N * 0.55);
            dc.DrawGeometry(null, Pen(Res("Bg"), 0.55, w + 2.5), g);
            dc.DrawGeometry(null, Pen(col, 0.95, w), g);
            var t = b - ctl; t.Normalize(); var q = new Vector(-t.Y, t.X); double hd = 5 + w;
            var head = new StreamGeometry();
            using (var c = head.Open()) { c.BeginFigure(b + t * 4, true, true); c.LineTo(b - t * hd + q * hd * 0.62, true, true); c.LineTo(b - t * hd - q * hd * 0.62, true, true); }
            head.Freeze();
            dc.DrawGeometry(A(col, 1), null, head);
        }

        FormattedText Txt(string s, double size, Brush b, bool bold) => new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(Kit.GameFont, FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);

        /// <summary>城名：要紧的先放（选中、箭头两端、有问题的、自己的本城），压住已放的就不放，放大后自然越来越全。</summary>
        void Labels(DrawingContext dc, double W, double H)
        {
            var ends = new HashSet<int>(Moves.Where(m => m.To != null).Select(m => m.To.Idx)); var from = new HashSet<int>(Moves.Where(m => m.From != null).Select(m => m.From.Idx));
            int Rank(Node n) => n == _hot || n.C.Idx == _sel ? 0 : ends.Contains(n.C.Idx) ? 1 : Issue(n.C) ? 2 : from.Contains(n.C.Idx) ? 3 : n.C.Force == Player ? (n.C.IsMain ? 4 : 6) : n.C.IsMain ? 5 : 7;
            var used = new List<Rect>();
            foreach (var n in _nodes.OrderBy(Rank).ThenByDescending(n => n.C.Troops))
            {
                int k = Rank(n);
                if (k >= 6 && _zoom < (k == 6 ? 2.6 : 3.4)) continue;
                var p = At(n.P);
                if (p.X < 0 || p.Y < 0 || p.X > W || p.Y > H) continue;
                var t = Txt(n.C.Name, k <= 1 ? 13 : 11.5, k == 0 ? Kit.B("Gold") : k <= 3 || n.C.Force == Player ? Kit.B("Fg") : Kit.B("Muted"), k <= 1);
                Rect box = Rect.Empty;
                foreach (var (dx, dy) in new[] { (9.0, -0.5), (-9 - t.Width, -0.5), (-t.Width / 2, 0.55), (-t.Width / 2, -1.6) })
                {
                    var r = new Rect(p.X + dx, p.Y + dy * t.Height, t.Width, t.Height);
                    if (r.Left < 2 || r.Right > W - 2 || r.Top < 2 || r.Bottom > H - 2 || used.Any(u => u.IntersectsWith(r))) continue;
                    box = r; break;
                }
                if (box.IsEmpty) continue;
                used.Add(new Rect(box.X - 3, box.Y - 1, box.Width + 6, box.Height + 2));
                // 描一圈底色，压在领地和箭头上也看得清
                var geo = t.BuildGeometry(box.TopLeft);
                dc.DrawGeometry(null, Pen(Color.FromRgb(0x0C, 0x10, 0x18), 0.8, 3), geo);
                dc.DrawText(t, box.TopLeft);
            }
        }
    }
}
