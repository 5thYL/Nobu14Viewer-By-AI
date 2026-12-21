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
    /// 城下区块地图：按游戏地图坐标（x 向东、y 向南）画各格边界，类型着色（石高绿、商业金、兵舍蓝、未开发灰虚线），
    /// 相连的格之间画线（游戏只在悬停时画，这里一直画、悬停时加亮）。每格标格号 + 类型和特产（上限、设施看卡片 / 悬停提示）。
    /// 鼠标停在一格上 = 它描金边、它的连线和相连的格加亮（Hot / HotChanged，和右边卡片联动）。
    /// </summary>
    public sealed class DistrictMap : FrameworkElement
    {
        const double Pad = 14;
        readonly List<District> _ds;
        readonly Dictionary<int, District> _bySlot;
        readonly Dictionary<int, Point> _label = new Dictionary<int, Point>();   // 地图坐标里的标注点（形状内部离边最远的点）
        readonly double _minX, _minY, _w, _h;
        int? _hot;

        /// <summary>悬停的格变了（null = 移出地图）。</summary>
        public event Action<int?> HotChanged;

        public DistrictMap(IEnumerable<District> ds, double height)
        {
            _ds = ds.Where(d => d.Poly.Count >= 3).ToList();
            _bySlot = _ds.ToDictionary(d => d.Slot);
            Height = height;
            ClipToBounds = true;
            if (_ds.Count == 0) return;
            _minX = _ds.SelectMany(d => d.Poly).Min(p => p.x);
            _minY = _ds.SelectMany(d => d.Poly).Min(p => p.y);
            _w = Math.Max(1, _ds.SelectMany(d => d.Poly).Max(p => p.x) - _minX);
            _h = Math.Max(1, _ds.SelectMany(d => d.Poly).Max(p => p.y) - _minY);
            foreach (var d in _ds) _label[d.Slot] = LabelPoint(d.Poly);
        }

        /// <summary>规划模式：按格号改显示的类型（null = 现状）；改完调 InvalidateVisual。</summary>
        public Func<District, int> KindOf;
        /// <summary>悬停提示文字（null = Describe 现状）。</summary>
        public Func<District, string> TipOf;
        /// <summary>悬停是否弹提示（城池详情关掉：旁边的卡片已经把同样的内容摆出来，提示只会挡住地图）。</summary>
        public bool Tips = true;
        int K(District d) => KindOf?.Invoke(d) ?? d.Kind;
        /// <summary>规划模式里选中的格（描粗金边）；点地图上的格 = Clicked。</summary>
        public int? Selected { get => _sel; set { if (_sel != value) { _sel = value; InvalidateVisual(); } } }
        int? _sel;
        public event Action<int> Clicked;

        public int? Hot
        {
            get => _hot;
            set { if (_hot != value) { _hot = value; InvalidateVisual(); } }
        }

        protected override Size MeasureOverride(Size avail)
        {
            double s = (Height - 2 * Pad) / _h;
            double w = Math.Max(Height * 0.8, _w * s + 2 * Pad);   // 很扁的城也留出最小宽度
            if (!double.IsInfinity(avail.Width)) w = Math.Min(w, avail.Width);
            return new Size(w, Height);
        }

        double Scale => Math.Min((ActualWidth - 2 * Pad) / _w, (ActualHeight - 2 * Pad) / _h);

        Point ToScreen(double x, double y)
        {
            double s = Scale, ox = (ActualWidth - _w * s) / 2, oy = (ActualHeight - _h * s) / 2;
            return new Point(ox + (x - _minX) * s, oy + (y - _minY) * s);
        }

        Geometry Shape(District d)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(ToScreen(d.Poly[0].x, d.Poly[0].y), true, true);
                c.PolyLineTo(d.Poly.Skip(1).Select(p => ToScreen(p.x, p.y)).ToList(), true, true);
            }
            g.Freeze();
            return g;
        }

        /// <summary>屏幕坐标里第 slot 格的标注点（测试用：悬停这里 = 悬停这一格）。</summary>
        public Point LabelAt(int slot) => _label.TryGetValue(slot, out var p) ? ToScreen(p.X, p.Y) : new Point(-1, -1);

        /// <summary>屏幕坐标 p 落在哪一格（没有 = null）。</summary>
        public int? HitSlot(Point p)
        {
            foreach (var d in _ds) if (Shape(d).FillContains(p)) return d.Slot;
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            SetHot(HitSlot(e.GetPosition(this)));
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (HitSlot(e.GetPosition(this)) is int s) Clicked?.Invoke(s);
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            SetHot(null);
        }

        void SetHot(int? slot)
        {
            if (_hot == slot) return;
            Hot = slot;
            ToolTip = Tips && slot is int s && _bySlot.TryGetValue(s, out var d) ? (TipOf ?? Describe)(d) : null;
            HotChanged?.Invoke(slot);
        }

        public static string Describe(District d) =>
            $"第 {d.Slot + 1} 格 · {d.KindText}" + (d.Cap > 0 ? $" 上限 {d.Cap:N0}" : "") + Formula(d) + (d.Facility.Length > 0 ? $"\n设施：{d.Facility}" : "")
            + (d.Building.Length > 0 ? $"\n建设中：{d.Building}" : "") + (d.Resource.Length > 0 ? $"\n特产：{d.Resource}" : "")
            + "\n" + (d.Links.Count == 0 ? "不和其它区块相连" : "相连：第 " + string.Join("、", d.Links.Select(j => j + 1)) + " 格");

        /// <summary>「上限 = 3 × 格数 × (适性 + 加成 + 1)」那一行；没有格数（旧快照）= 空。未开发的格列三种基础适性。</summary>
        public static string Formula(District d)
        {
            if (d.Cells <= 0) return "";
            if (d.Kind < 0) return $"\n{d.Cells} 格 · 基础适性 石高 {d.Apt[0]}　商业 {d.Apt[1]}　兵舍 {d.Apt[2]}";
            return $"\n= 3 × {d.Cells} 格 × (适性 {d.Apt[d.Kind]}" + (d.Inc[d.Kind] > 0 ? $" + 设施 {d.Inc[d.Kind]}" : "") + " + 1)";
        }

        static readonly string[] KindFg = { "KokuFg", "Gold", "RearFg" };
        static Color C(string key) => ((SolidColorBrush)Kit.B(key)).Color;
        static Brush A(Color c, byte a) { var b = new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B)); b.Freeze(); return b; }
        static Color KindColor(int kind) => kind >= 0 && kind < 3 ? C(KindFg[kind]) : C("Dim");

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRoundedRectangle(A(Colors.Black, 0x38), new Pen(Kit.B("Line"), 1), new Rect(0.5, 0.5, Math.Max(0, ActualWidth - 1), Math.Max(0, ActualHeight - 1)), 8, 8);
            if (_ds.Count == 0) return;
            var hotD = _hot is int hs && _bySlot.TryGetValue(hs, out var hd) ? hd : null;
            var lit = new HashSet<int>(hotD?.Links ?? new List<int>());
            var gold = C("Gold");

            // 地块
            foreach (var d in _ds)
            {
                int kind = K(d);
                var col = KindColor(kind);
                bool isHot = hotD == d || _sel == d.Slot, isLit = lit.Contains(d.Slot);
                var pen = _sel == d.Slot ? new Pen(Kit.B("Gold"), 3) : isHot ? new Pen(Kit.B("Gold"), 2.2) : isLit ? new Pen(A(gold, 0xD0), 1.6) : new Pen(A(col, kind < 0 ? (byte)0x80 : (byte)0xB0), 1.2);
                if (kind < 0 && !isHot && !isLit) pen.DashStyle = new DashStyle(new double[] { 3, 3 }, 0);
                byte fill = kind < 0 ? (byte)0x18 : isHot ? (byte)0x70 : (byte)0x40;
                dc.DrawGeometry(A(col, fill), pen, Shape(d));
            }

            // 连线：两格标注点之间；和悬停格相连的加亮
            var muted = C("Muted");
            foreach (var d in _ds)
                foreach (int j in d.Links)
                {
                    if (j <= d.Slot || !_bySlot.ContainsKey(j)) continue;
                    bool on = hotD != null && (hotD.Slot == d.Slot || hotD.Slot == j);
                    var a = LabelAt(d.Slot); var b = LabelAt(j);
                    var pen = on ? new Pen(Kit.B("Gold"), 2.2) : new Pen(A(muted, 0x70), 1.2);
                    dc.DrawLine(pen, a, b);
                    var dot = on ? Kit.B("Gold") : A(muted, 0xB0);
                    dc.DrawEllipse(dot, null, a, 2.6, 2.6);
                    dc.DrawEllipse(dot, null, b, 2.6, 2.6);
                }

            // 标注：格号 + 类型（+ 上限）、设施、特产，压一块半透明底，连线从底下穿过
            double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            FormattedText T(string s, double size, Brush b, bool bold = false, bool game = false) =>
                new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface(game ? Kit.GameFont : Kit.UiFont, FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, b, ppd);
            foreach (var d in _ds)
            {
                // 图上只标格号 + 类型和特产（像游戏的图标）；上限、设施在右边卡片和悬停提示里，标多了地块小的城会挤成一团
                var lines = new List<FormattedText> { T($"{d.Slot + 1} {District.KindName(K(d))}", 12, new SolidColorBrush(KindColor(K(d))), true) };
                if (d.Resource.Length > 0) lines.Add(T("◆ " + d.Resource, 11.5, Kit.B("ResFg"), false, true));
                double w = lines.Max(t => t.Width), h = lines.Sum(t => t.Height);
                var c = LabelAt(d.Slot);
                var box = new Rect(c.X - w / 2 - 4, c.Y - h / 2 - 2, w + 8, h + 4);
                dc.DrawRoundedRectangle(A(C("Bg"), hotD == d ? (byte)0xF0 : (byte)0xC8), hotD == d ? new Pen(Kit.B("Gold"), 1) : null, box, 4, 4);
                double y = box.Top + 2;
                foreach (var t in lines) { dc.DrawText(t, new Point(c.X - t.Width / 2, y)); y += t.Height; }
            }
        }

        /// <summary>
        /// 多边形内部离边界最远的点（近似「最大内切圆圆心」）：包围盒里撒 24×24 个点，取在形状内、到各边最远的那个。
        /// 凹形（L 形）区块的形心可能落在形状外面，所以不用形心。
        /// </summary>
        static Point LabelPoint(List<(int x, int y)> poly)
        {
            double x0 = poly.Min(p => p.x), x1 = poly.Max(p => p.x), y0 = poly.Min(p => p.y), y1 = poly.Max(p => p.y);
            Point best = new Point(poly.Average(p => p.x), poly.Average(p => p.y));
            double bestD = -1;
            const int N = 24;
            for (int i = 1; i < N; i++)
                for (int j = 1; j < N; j++)
                {
                    double x = x0 + (x1 - x0) * i / N, y = y0 + (y1 - y0) * j / N;
                    if (!Inside(poly, x, y)) continue;
                    double dmin = double.MaxValue;
                    for (int k = 0; k < poly.Count; k++)
                    {
                        var a = poly[k]; var b = poly[(k + 1) % poly.Count];
                        dmin = Math.Min(dmin, SegDist(x, y, a.x, a.y, b.x, b.y));
                    }
                    if (dmin > bestD) { bestD = dmin; best = new Point(x, y); }
                }
            return best;
        }

        static bool Inside(List<(int x, int y)> poly, double x, double y)
        {
            bool c = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
                if ((poly[i].y > y) != (poly[j].y > y) && x < (double)(poly[j].x - poly[i].x) * (y - poly[i].y) / (poly[j].y - poly[i].y) + poly[i].x) c = !c;
            return c;
        }

        static double SegDist(double px, double py, double ax, double ay, double bx, double by)
        {
            double dx = bx - ax, dy = by - ay, l = dx * dx + dy * dy;
            double t = l == 0 ? 0 : Math.Max(0, Math.Min(1, ((px - ax) * dx + (py - ay) * dy) / l));
            double qx = ax + t * dx - px, qy = ay + t * dy - py;
            return Math.Sqrt(qx * qx + qy * qy);
        }
    }
}
