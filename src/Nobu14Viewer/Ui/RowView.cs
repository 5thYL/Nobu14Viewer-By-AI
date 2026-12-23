using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 自绘表格行：一行就是一个元素，按 GridView 的列宽把每格直接画出来（OnRender），没有子控件、绑定和转换器。
    /// 取代原来的 GridViewRowPresenter + 每格一棵 XAML 小树。
    ///
    /// 为什么：原来每格 6~8 个绑定 + 转换器，一行十几格就是上百个对象；拖动换配队、快速滚动时要成批新建 / 换绑行，
    /// 一下就是几十毫秒。现在新建一行只多一个元素，换内容只重画；排版好的文字录成冻结的字形绘图按
    /// （内容、字体、字号、颜色）缓存，同样的字只排一次（FormattedText 每次 Draw 都会重排，采样里占三成时间）。
    ///
    /// 外观与原 XAML 模板一一对应：格子左右各留 6（同 GridViewRowPresenter），配色调用原来的转换器类；
    /// 选中 / 前线 / 后方行变色走继承的前景色，只重画不重新布局。
    ///
    /// 按钮类格子（标记、前线/未标/后方、当前/目标/候补、培养）也自绘：自己算按钮区域、画悬停和提示，
    /// 按下时吃掉事件（不改行选中、不起拖动），松开在同一个按钮上就发 ButtonBase.ClickEvent
    /// （OriginalSource = 本行，ClickTag = 原来按钮的 Tag），Table.OnClick 照旧分发。
    /// </summary>
    public sealed class RowView : FrameworkElement
    {
        public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register("Columns", typeof(GridViewColumnCollection), typeof(RowView),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
        public GridViewColumnCollection Columns { get => (GridViewColumnCollection)GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }

        public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(RowView),
            new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner(typeof(RowView),
            new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(typeof(RowView),
            new FrameworkPropertyMetadata(15.0, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>GridViewRowPresenter 给每格留的左右边距。</summary>
        const double CellPad = 6;

        Row _row;

        public RowView()
        {
            DataContextChanged += (s, e) =>
            {
                if (_row != null) _row.PropertyChanged -= OnRowChanged;
                _row = e.NewValue as Row;
                if (_row != null) _row.PropertyChanged += OnRowChanged;
                _hoverCol = _hoverSeg = -1;
                InvalidateVisual();
            };
        }

        void OnRowChanged(object s, PropertyChangedEventArgs e) { SyncHover(); InvalidateVisual(); }

        // ---------------- 列 ----------------
        /// <summary>第 i 列：表头上的 HeaderVm 带着列定义（种类、对齐）和它在 Row.T 里的下标。</summary>
        static bool Spec(GridViewColumn c, out CellKind kind, out int index, out TextAlignment align)
        {
            if (c.Header is HeaderVm vm) { kind = vm.Col.Kind; index = vm.Index; align = vm.Col.Align; return true; }
            kind = CellKind.Text; index = -1; align = TextAlignment.Center; return false;
        }
        static double ColW(GridViewColumn c) => double.IsNaN(c.Width) ? c.ActualWidth : c.Width;

        /// <summary>某横坐标落在哪一列（-1 = 不在任何列）及该列左边界。</summary>
        int ColAt(double x, out double left)
        {
            left = 0;
            var cols = Columns;
            if (cols == null) return -1;
            for (int i = 0; i < cols.Count; i++)
            {
                double w = ColW(cols[i]);
                if (x >= left && x < left + w) return i;
                left += w;
            }
            return -1;
        }

        // ---------------- 当前正在画 / 命中的那一格 ----------------
        CellKind _kind; int _index; TextAlignment _align;
        void Use(GridViewColumn c) => Spec(c, out _kind, out _index, out _align);

        // ---------------- 资源与缓存 ----------------
        static Brush R(string k) => (Brush)Application.Current.FindResource(k);
        static FontFamily _ui;
        /// <summary>平常的数字细一档：这套数字字体本来就粗，和笔画细的人名、城名放一起会把名字压下去。</summary>
        static readonly FontWeight Slim = FontWeight.FromOpenTypeWeight(350);
        static FontFamily _num;
        static FontFamily Num => _num ?? (_num = (FontFamily)Application.Current.FindResource("NumFont"));
        static FontFamily Ui => _ui ?? (_ui = (FontFamily)Application.Current.FindResource("UiFont"));
        static Brush _muted, _cond, _live, _dim, _barTrack;
        static Brush _over; static Brush Over => _over ?? (_over = R("DirtyFg"));
        static Brush _koku; static Brush KokuFg => _koku ?? (_koku = R("KokuFg"));
        static Brush _alert; static Brush Alert => _alert ?? (_alert = R("Alert"));
        static Brush Muted => _muted ?? (_muted = R("Muted"));
        static Brush CondFg => _cond ?? (_cond = R("CondFg"));
        static Brush Live => _live ?? (_live = R("Live"));
        static Brush Dim => _dim ?? (_dim = R("Dim"));
        static Brush BarTrack => _barTrack ?? (_barTrack = R("BarTrack"));
        static readonly Brush ProgTrack = Frozen(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
        static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        static readonly StatBrushConv StatBrush = new StatBrushConv();
        static readonly GrowFgConv GrowFg = new GrowFgConv();
        static readonly NeedConv NeedFg = new NeedConv(0), NeedBar = new NeedConv(1);
        static readonly ProgConv ProgBar = new ProgConv(2);
        static readonly SquadFgConv SquadFg = new SquadFgConv();
        static readonly StatusConv StatusBg = new StatusConv(true), StatusFg = new StatusConv(false);
        static readonly RankConv RankBg = new RankConv(true), RankFg = new RankConv(false);
        static readonly ActionBgConv ActionBg = new ActionBgConv();
        static readonly ActionFgConv ActionFg = new ActionFgConv();
        static Brush Conv(System.Windows.Data.IValueConverter c, object v) => c.Convert(v, typeof(Brush), null, CultureInfo.InvariantCulture) as Brush;

        struct Key : IEquatable<Key>
        {
            public string Text; public FontFamily Family; public double Size; public FontWeight Weight; public Brush Brush; public double Dip;
            public bool Equals(Key o) => Text == o.Text && ReferenceEquals(Family, o.Family) && Size == o.Size && Weight == o.Weight && ReferenceEquals(Brush, o.Brush) && Dip == o.Dip;
            public override bool Equals(object o) => o is Key k && Equals(k);
            public override int GetHashCode()
            {
                unchecked
                {
                    int h = Text.GetHashCode();
                    h = h * 31 + (Family?.GetHashCode() ?? 0);
                    h = h * 31 + Size.GetHashCode();
                    h = h * 31 + Weight.GetHashCode();
                    h = h * 31 + (Brush?.GetHashCode() ?? 0);
                    return h * 31 + Dip.GetHashCode();
                }
            }
        }
        static readonly Dictionary<Key, Txt> _text = new Dictionary<Key, Txt>();

        /// <summary>
        /// 排好的一段字：字形绘图（GlyphRun）+ 尺寸。FormattedText 每次 Draw 都会重新排版（采样里占了三成时间），
        /// 所以排一次就录成冻结的 Drawing，之后每次只是贴上去。
        /// </summary>
        sealed class Txt
        {
            public string Text; public double Width, Height; public Drawing D;
            public Txt(FormattedText ft)
            {
                Text = ft.Text; Width = ft.Width; Height = ft.Height;
                var g = new DrawingGroup();
                using (var c = g.Open()) c.DrawText(ft, new Point(0, 0));
                g.Freeze();
                D = g;
            }
        }

        /// <summary>平移变换按位置缓存（冻结）：每格每次画都要平移，新建 Freezable 也是开销。位置都是像素对齐的，种类不多。</summary>
        static readonly Dictionary<(double, double), TranslateTransform> _shifts = new Dictionary<(double, double), TranslateTransform>();
        static TranslateTransform Shift(double x, double y)
        {
            if (_shifts.TryGetValue((x, y), out var t)) return t;
            if (_shifts.Count > 20000) _shifts.Clear();
            t = new TranslateTransform(x, y);
            t.Freeze();
            return _shifts[(x, y)] = t;
        }

        static void Draw(DrawingContext dc, Txt t, double x, double y)
        {
            dc.PushTransform(Shift(x, y));
            dc.DrawDrawing(t.D);
            dc.Pop();
        }
        static readonly Dictionary<(FontFamily, FontWeight), Typeface> _faces = new Dictionary<(FontFamily, FontWeight), Typeface>();

        double Dip => _dip > 0 ? _dip : (_dip = VisualTreeHelper.GetDpi(this).PixelsPerDip);
        double _dip;
        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi) { _dip = newDpi.PixelsPerDip; InvalidateVisual(); }

        Txt Text(string s, FontFamily f, double size, FontWeight w, Brush b)
        {
            var k = new Key { Text = s, Family = f, Size = size, Weight = w, Brush = b, Dip = Dip };
            if (_text.TryGetValue(k, out var hit)) return hit;
            if (_text.Count > 40000) _text.Clear();
            if (!_faces.TryGetValue((f, w), out var tf)) _faces[(f, w)] = tf = new Typeface(f, FontStyles.Normal, w, FontStretches.Normal);
            var t = new Txt(new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, size, b, null, TextFormattingMode.Display, k.Dip));
            _text[k] = t;
            return t;
        }


        // ---------------- 布局 ----------------
        static double LineH(FontFamily f, double size) => f.LineSpacing * size;

        /// <summary>这一格（_kind）要的高度，与原 XAML 模板一致（行内纵向居中靠它）。</summary>
        double CellH()
        {
            switch (_kind)
            {
                case CellKind.Need: case CellKind.Gauge: return LineH(Ui, 13) + 5;
                case CellKind.Rank: return 20;
                case CellKind.Status: return LineH(Ui, 13) + 3;
                case CellKind.Action: return Math.Max(LineH(Ui, 13) + 2, LineH(FamilyOf(), (double)GetValue(FontSizeProperty)));
                case CellKind.Stat: return LineH((FontFamily)GetValue(FontFamilyProperty), (double)GetValue(FontSizeProperty));
                case CellKind.Mark: return 20;
                case CellKind.Pick: return 22;
                case CellKind.Role: case CellKind.Lineup: return 28;   // 22 高按钮 + 内边距 2 + 边框 1
                default: return LineH(FamilyOf(), SizeOf());
            }
        }

        /// <summary>宽 = 各列宽之和，高 = 最高那格（同 GridViewRowPresenter）。只取决于列和字体，换行数据不用重新测量。</summary>
        protected override Size MeasureOverride(Size available)
        {
            var cols = Columns;
            if (cols == null) return new Size(0, 0);
            double w = 0, h = 0;
            foreach (var c in cols) { w += ColW(c); Use(c); h = Math.Max(h, CellH()); }
            return new Size(w, h);
        }

        /// <summary>对齐到设备像素（窗口开了 UseLayoutRounding，原来的 TextBlock 也落在整像素上）。</summary>
        double Px(double v) { double d = Dip; return Math.Round(v * d) / d; }

        FontFamily FamilyOf()
        {
            switch (_kind)
            {
                case CellKind.Muted: case CellKind.Cond: case CellKind.Squad: case CellKind.Status: case CellKind.Need: case CellKind.Plan: case CellKind.Gauge: return Ui;
                default: return (FontFamily)GetValue(FontFamilyProperty);
            }
        }
        double SizeOf()
        {
            switch (_kind)
            {
                case CellKind.Muted: case CellKind.Cond: case CellKind.Squad: return 14;
                case CellKind.Status: case CellKind.Need: case CellKind.Gauge: return 13;
                case CellKind.Plan: return 13;
                default: return (double)GetValue(FontSizeProperty);
            }
        }

        // ---------------- 绘制 ----------------
        protected override void OnRender(DrawingContext dc)
        {
            double H = RenderSize.Height;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, RenderSize.Width, H));   // 整行可命中（悬停提示、拖动按纵坐标找行）
            var cols = Columns;
            if (_row == null || cols == null) return;
            if (_row.IsSection) { DrawSection(dc, _row.Section, H, SectionFg(_row.Style)); return; }
            double x = 0;
            for (int i = 0; i < cols.Count; i++)
            {
                double cw = ColW(cols[i]);
                double ind = cols[i].Header is HeaderVm hv ? hv.Col.Indent : 0;
                double W = cw - 2 * CellPad - ind;
                if (W > 0)
                {
                    Use(cols[i]);
                    _cellCol = i;
                    _numeric = cols[i].Header is HeaderVm nv && nv.Col.Numeric && nv.Col.Key != "service";   // 登场年份不是数量
                    dc.PushTransform(Shift(Px(x + CellPad + ind), 0));
                    DrawCell(dc, _row, W, H);
                    dc.Pop();
                }
                x += cw;
            }
            if (_row.Stripe != null)   // 行首状态色条：画在第一列的左边距里，不占列宽
                dc.DrawRoundedRectangle(_row.Stripe == "bad" ? StatusConv.StripeBad : StatusConv.StripeOk, null, new Rect(3, 1, 3, Math.Max(0, H - 2)), 1.5, 1.5);
        }

        bool _numeric;
        int _cellCol;   // 正在画的那一格是第几列（按钮悬停高亮用）

        /// <summary>段标题文字色：rear = 蓝（后方），front = 金（前线），alert = 朱红（待办），其余暖白。底色和底线在行模板 / 吸顶标题里按同一个 Style 配。</summary>
        internal static Brush SectionFg(string style) => style == "rear" ? RearFg : style == "front" ? Gold : style == "alert" ? Alert : Fg;

        /// <summary>分段标题行：左边距 14，「◆」（9 号、七成透明）+ 间隔 9 + 标题（13.5 号半粗），纵向居中；颜色见 SectionFg。底色和底线由行模板给。</summary>
        void DrawSection(DrawingContext dc, string title, double H, Brush color)
        {
            if (title != null && (title.StartsWith("▸") || title.StartsWith("▾")))   // 能折叠的段：自带三角，不再画小方块
            {
                var tri = Text(title.Substring(0, 1), Ui, 11, FontWeights.Normal, color);
                var tt = Text(title.Substring(1).TrimStart(), Ui, 14.5, FontWeights.SemiBold, color);
                dc.PushOpacity(0.7); Draw(dc, tri, 10, Px((H - tri.Height) / 2)); dc.Pop();
                Draw(dc, tt, Px(10 + tri.Width + 6), Px((H - tt.Height) / 2));
                return;
            }
            var dia = Text("■", (FontFamily)GetValue(FontFamilyProperty), 7, FontWeights.Normal, color);
            var t = Text(title ?? "", Ui, 14.5, FontWeights.SemiBold, color);
            dc.PushOpacity(0.7);
            Draw(dc, dia, 14, Px((H - dia.Height) / 2));
            dc.Pop();
            Draw(dc, t, Px(14 + dia.Width + 9), Px((H - t.Height) / 2));
        }

        void DrawCell(DrawingContext dc, Row r, double W, double H)
        {
            if (IsButtons(_kind)) { DrawButtons(dc, r, W, H); return; }
            if (r.T == null || _index >= r.T.Length) return;
            string s = r.T[_index];
            var fam = (FontFamily)GetValue(FontFamilyProperty);
            double size = (double)GetValue(FontSizeProperty);
            var fg = (Brush)GetValue(ForegroundProperty);
            bool done = r.Style == "done" || r.Style == "dim-done", hot = _hoverSeg >= 0 && _hoverCol == _cellCol;
            if (hot) { fg = Gold; done = false; }   // 链接列悬停

            switch (_kind)
            {
                case CellKind.Stat:
                {
                    if (string.IsNullOrEmpty(s)) return;
                    bool bold = int.TryParse(s, out int n) && n >= 90;
                    var v = Text(s, Num, size + 0.5, bold ? FontWeights.SemiBold : Slim, Conv(StatBrush, s) ?? fg);
                    string g = r.G != null && _index < r.G.Length ? r.G[_index] : null;
                    double x0 = (W - 55) / 2;   // [值 28 右对齐][3][成长 24]
                    Draw(dc, v, Px(x0 + 28 - v.Width), Px((H - v.Height) / 2));
                    if (!string.IsNullOrEmpty(g))
                    {
                        var gt = Text(g, Num, 11.5, FontWeights.Normal, Conv(GrowFg, g));
                        Draw(dc, gt, Px(x0 + 31), Px(1 + (H - gt.Height) / 2));
                    }
                    return;
                }
                case CellKind.Need:
                {
                    if (string.IsNullOrEmpty(s)) return;
                    var t = Text(s, Ui, 13, FontWeights.Normal, Conv(NeedFg, s));
                    double bh = t.Height + 5, y = Px((H - bh) / 2), x0 = Px((W - 56) / 2);
                    Draw(dc, t, Px(x0 + (56 - t.Width) / 2), y);
                    var track = new Rect(x0 + 4, y + t.Height + 2, 48, 3);
                    dc.DrawRoundedRectangle(BarTrack, null, track, 1.5, 1.5);
                    double f = r.Frac != null && _index < r.Frac.Length ? r.Frac[_index] : NeedConv.Frac(s);
                    if (f > 0) dc.DrawRoundedRectangle(Conv(NeedBar, s), null, new Rect(track.X, track.Y, 48 * f, 3), 1.5, 1.5);
                    return;
                }
                case CellKind.Gauge:
                {
                    // 「现在/上限」：现在值亮、上限灰，下面一条按比例的细条；颜色按 K（koku 石高绿 / com 商业金 / rear 兵舍蓝 / 其余暖白），满了整条亮
                    if (string.IsNullOrEmpty(s)) return;
                    int cut = s.IndexOf('/');
                    long.TryParse(cut < 0 ? s : s.Substring(0, cut), out long now); long.TryParse(cut < 0 ? s : s.Substring(cut + 1), out long max);
                    string kind = r.K != null && _index < r.K.Length ? r.K[_index] : null;
                    if (kind == "cells")
                    {
                        // 格数：数字后面一条，总长 = 格数（和最大的地点比），一段 = 一块；前 3 块随城建成，依次商业、兵舍、石高
                        var g = r.G != null && _index < r.G.Length ? r.G[_index] : null; if (g == null) return;
                        var full = double.Parse(g.Substring(0, g.IndexOf(':'))); var part = g.Substring(g.IndexOf(':') + 1).Split(',').Select(int.Parse).ToArray();
                        var n0 = Text(s, Num, 14.5, FontWeights.SemiBold, Fg); double nx = 34, bx0 = nx + 8, unit = (W - bx0 - 6) / full, at = bx0, by = Px(H / 2 - 4);
                        Draw(dc, n0, Px(nx - n0.Width), Px((H - n0.Height) / 2));
                        for (int i = 0; i < part.Length; i++) { double x0 = Px(at), x9 = Px(at + part[i] * unit); at += part[i] * unit; dc.DrawRoundedRectangle(i == 0 ? Gold : i == 1 ? RearFg : i == 2 ? KokuFg : Dim, null, new Rect(x0, by, Math.Max(2, x9 - x0 - 2), 8), 1.5, 1.5); }
                        return;
                    }
                    if (kind == "peak-front" || kind == "peak-rear")
                    {
                        // 最大开发：两项之和，下面一条按最好的那处比长短，两段 = 兵舍 + 商业 / 商业 + 石高
                        var g = r.G != null && _index < r.G.Length ? r.G[_index] : null; if (g == null) return;
                        var v = g.Split(',').Select(double.Parse).ToArray(); double all9 = Math.Min(W - 12, 104), u9 = all9 / v[0], x8 = Px((W - all9) / 2), w1 = Px(v[1] * u9), w2 = Px(v[2] * u9);
                        // 写成「兵舍 + 商业」/「商业 + 石高」，颜色和下面的细条一致
                        Brush c1 = kind == "peak-front" ? RearFg : Gold, c2 = kind == "peak-front" ? Gold : KokuFg; Txt a9 = Text(v[1].ToString("N0"), Num, 14.5, FontWeights.SemiBold, c1), p9 = Text("+", Num, 12.5, FontWeights.Normal, Muted), b9 = Text(v[2].ToString("N0"), Num, 14.5, FontWeights.SemiBold, c2);
                        double wide = a9.Width + p9.Width + b9.Width + 8, y9 = Px((H - a9.Height - (v.Length > 3 ? 12 : 6)) / 2), by9 = y9 + a9.Height + 2, tx9 = Px((W - wide) / 2);
                        Draw(dc, a9, tx9, y9); Draw(dc, p9, Px(tx9 + a9.Width + 4), Px(y9 + (a9.Height - p9.Height) / 2)); Draw(dc, b9, Px(tx9 + a9.Width + p9.Width + 8), y9);
                        if (v.Length > 3)
                        {
                            // 要拿一座城去换的：下面不画条，写合计比那座城多（绿）还是少（红）
                            var more = Text((v[3] >= 0 ? "+" : "−") + Math.Abs(v[3]).ToString("N0"), Num, 12, FontWeights.SemiBold, v[3] >= 0 ? Live : Alert); Draw(dc, more, Px((W - more.Width) / 2), Px(by9 - 4)); return;
                        }
                        dc.DrawRoundedRectangle(BarTrack, null, new Rect(x8, by9, all9, 4), 1.5, 1.5);
                        dc.DrawRectangle(c1, null, new Rect(x8, by9, w1, 4)); if (w2 > 0) dc.DrawRectangle(c2, null, new Rect(x8 + w1 + 1, by9, Math.Max(1, w2 - 1), 4));
                        return;
                    }
                    if (kind == "plot")
                    {
                        if (max == 0) { var no = Text("无", fam, 13, FontWeights.Normal, Muted); Draw(dc, no, Px((W - no.Width) / 2), Px((H - no.Height) / 2)); return; }
                        // 一块一段：段数 = 最多几块，亮的 = 已开发，一眼看出城能长多大
                        var pa = Text(now.ToString(), Num, 14, FontWeights.SemiBold, Fg); var pm = Text(" / " + max, Num, 14, FontWeights.Normal, max >= 8 ? Gold : Muted);
                        double pt = Px((H - pm.Height - 6) / 2), px = Px((W - pa.Width - pm.Width) / 2), sw = 7, step = 9, sx = Px((W - (max * step - (step - sw))) / 2);
                        Draw(dc, pa, px, pt); Draw(dc, pm, px + pa.Width, pt);
                        for (int i = 0; i < max; i++) dc.DrawRoundedRectangle(i < now ? Gold : PlotOff, null, new Rect(sx + i * step, pt + pm.Height + 2, sw, 4), 1, 1);
                        return;
                    }
                    Brush bar = kind == "koku" ? KokuFg : kind == "com" ? Gold : kind == "rear" ? RearFg : Muted;
                    double f = max > 0 ? Math.Max(0, Math.Min(1, now / (double)max)) : 0;
                    var a = Text(now.ToString("N0"), Num, 14, FontWeights.Normal, Fg);
                    var m = Text(" / " + max.ToString("N0"), Num, 11.5, FontWeights.Normal, Dim);
                    double tw = a.Width + m.Width, top = Px((H - a.Height - 5) / 2), x1 = Px((W - tw) / 2), bw2 = Math.Min(W - 8, 104), bx = Px((W - bw2) / 2);
                    Draw(dc, a, x1, top);
                    Draw(dc, m, x1 + a.Width, Px(top + (a.Height - m.Height) * 0.8));
                    dc.DrawRoundedRectangle(BarTrack, null, new Rect(bx, top + a.Height + 2, bw2, 3), 1.5, 1.5);
                    if (f > 0) { if (f < 1) dc.PushOpacity(0.75); dc.DrawRoundedRectangle(bar, null, new Rect(bx, top + a.Height + 2, Math.Max(3, bw2 * f), 3), 1.5, 1.5); if (f < 1) dc.Pop(); }
                    return;
                }
                case CellKind.Trainee:
                {
                    var t = Text(s ?? "", fam, size, FontWeights.SemiBold, done ? Live : fg);
                    t = Fit(t, W, fam, size, FontWeights.SemiBold, done ? Live : fg);
                    if (r.Prog < 0) { Draw(dc, t, Px(AlignX(t.Width, W)), Px((H - t.Height) / 2)); return; }
                    // 名字和细条一起在本行内居中（细条以前画在行外下方，会被下一行的选中底色盖住）
                    double ty = Px((H - t.Height - 3) / 2);
                    Draw(dc, t, Px(AlignX(t.Width, W)), ty);
                    double by = ty + t.Height;
                    // 按要求的属性分段：每段一个属性（统 / 武 / 智 / 政 中要求的那几项），一眼看出哪项还没练够
                    var parts = r.ProgParts;
                    int n = parts != null && parts.Length > 0 ? parts.Length : 1;
                    double gap = 2, sw = (44 - gap * (n - 1)) / n;
                    for (int k = 0; k < n; k++)
                    {
                        double f = Math.Max(0, Math.Min(1, parts != null && parts.Length > 0 ? parts[k] : r.Prog));
                        var seg = new Rect(k * (sw + gap), by, sw, 3);
                        dc.DrawRoundedRectangle(ProgTrack, null, seg, 1.5, 1.5);
                        if (f > 0) dc.DrawRoundedRectangle(Conv(ProgBar, f), null, new Rect(seg.X, by, sw * f, 3), 1.5, 1.5);
                    }
                    return;
                }
                case CellKind.Rank:
                {
                    if (string.IsNullOrEmpty(s)) return;
                    var box = new Rect(Px((W - 24) / 2), Px((H - 20) / 2), 24, 20);
                    dc.DrawRoundedRectangle(Conv(RankBg, s), null, box, 4, 4);
                    var t = Text(s, Ui, 12.5, FontWeights.SemiBold, Conv(RankFg, s));
                    Draw(dc, t, Px(box.X + (24 - t.Width) / 2), Px(box.Y + (20 - t.Height) / 2));
                    return;
                }
                case CellKind.Status:
                {
                    if (string.IsNullOrEmpty(s)) return;
                    Pill(dc, s, Conv(StatusFg, s), Conv(StatusBg, s), W, H);
                    return;
                }
                case CellKind.Plan:
                {
                    // 「1队 2散」按空格分段，每段一个小胶囊：平常灰，K 里列出的段号红（哪组有人未到位），整体居中
                    if (string.IsNullOrEmpty(s)) return;
                    string bad = r.K != null && _index < r.K.Length ? r.K[_index] ?? "" : "";
                    if (s == Core.Store.NoPlan) { var no = Text(s, Ui, 13, FontWeights.Normal, Dim); Draw(dc, no, Px(Math.Max(0, (W - no.Width) / 2)), Px((H - no.Height) / 2)); return; }   // 没部署：淡淡一个字，不做胶囊
                    var parts = s.Split(' ');
                    var ts = new Txt[parts.Length];
                    const double pad = 4, gap = 3;
                    double total = 0;
                    for (int k = 0; k < parts.Length; k++)
                    {
                        ts[k] = Text(parts[k], Ui, 13, FontWeights.Normal, bad.Contains(k.ToString()) ? StatusConv.BadFg : StatusConv.PlainFg);
                        total += Math.Ceiling(ts[k].Width) + 2 * pad + (k > 0 ? gap : 0);
                    }
                    double px = Px(Math.Max(0, (W - total) / 2));
                    for (int k = 0; k < ts.Length; k++)
                    {
                        double bw = Math.Ceiling(ts[k].Width) + 2 * pad, bh = ts[k].Height + 3;
                        var box = new Rect(px, Px((H - bh) / 2), bw, bh);
                        dc.DrawRoundedRectangle(bad.Contains(k.ToString()) ? StatusConv.BadBg : StatusConv.PlainBg, null, box, 5, 5);
                        Draw(dc, ts[k], box.X + pad, box.Y + 1);
                        px += bw + gap;
                    }
                    return;
                }
                case CellKind.Action:
                {
                    if (string.IsNullOrEmpty(s)) return;
                    if (s == "—")
                    {
                        var d = Text("—", fam, size, FontWeights.Normal, Dim);
                        Draw(dc, d, 8, Math.Round((H - d.Height) / 2));   // 原模板：左边距 8、顶对齐
                        return;
                    }
                    var t = Fit(Text(s, Ui, 13, FontWeights.Normal, Conv(ActionFg, s)), W - 14, Ui, 13, FontWeights.Normal, Conv(ActionFg, s));
                    double bw = Math.Min(W, Math.Ceiling(t.Width) + 14);
                    var box = new Rect(0, 0, bw, H);   // 原模板：胶囊左对齐、纵向撑满格子，字居中
                    dc.DrawRoundedRectangle(Conv(ActionBg, s), null, box, 5, 5);
                    Draw(dc, t, 7, Math.Round((H - t.Height) / 2));
                    return;
                }
                default:
                {
                    if (string.IsNullOrEmpty(s)) return;
                    FontFamily f2 = fam; double sz = size; FontWeight wt = FontWeights.Normal; Brush b = done ? Live : fg;
                    if (_kind == CellKind.Text && r.K != null && _index < r.K.Length && r.K[_index] == "good") { Pill(dc, s, Conv(StatusFg, "到位"), Conv(StatusBg, "到位"), W, H); return; }
                    if (_kind == CellKind.Text && r.K != null && _index < r.K.Length && r.K[_index] == "bad")
                    {
                        Pill(dc, s, StatusConv.BadFg, StatusConv.BadBg, W, H);   // 平时是普通文字，待办时才画红胶囊
                        return;
                    }
                    // 大数字加千位分隔（只是显示，筛选 / 复制 / 排序仍用原数字）
                    if (_numeric && _kind == CellKind.Text && s.Length > 3 && s.All(char.IsDigit) && long.TryParse(s, out long big)) { s = big.ToString("N0"); f2 = Num; sz = size + 0.5; }
                    else if (_kind == CellKind.Text && s.Length > 0 && s.All(char.IsDigit)) { f2 = Num; sz = size + 0.5; }
                    switch (_kind)
                    {
                        case CellKind.Name: wt = FontWeights.SemiBold; break;
                        case CellKind.Muted: f2 = Ui; sz = 13.5; b = Muted; break;
                        case CellKind.Cond: f2 = Ui; sz = 13.5; b = CondFg; break;
                        case CellKind.Squad: f2 = Ui; sz = 13.5; b = Conv(SquadFg, r.K != null && _index < r.K.Length ? r.K[_index] : null); break;
                    }
                    if (hot) b = Gold;
                    if (_numeric && _kind == CellKind.Text && r.K != null && _index < r.K.Length && r.K[_index] == "over") b = Over;
                    if (_kind == CellKind.Text && r.K != null && _index < r.K.Length && r.K[_index] is string tone)
                    {
                        if (tone == "main") { b = Gold; wt = FontWeights.SemiBold; } else if (tone == "dim") b = Muted; else if (tone == "new") b = RearFg;
                    }
                    string after = _kind == CellKind.Name && r.G != null && _index < r.G.Length ? r.G[_index] : null;
                    if (!string.IsNullOrEmpty(after))
                    {
                        var nm = Fit(Text(s, f2, sz, wt, b), W, f2, sz, wt, b); Draw(dc, nm, 0, Px((H - nm.Height) / 2));
                        double room = W - nm.Width - 8; if (room < 24) return;
                        var side = Fit(Text(after, Ui, 13, FontWeights.Normal, Dim), room, Ui, 13, FontWeights.Normal, Dim); Draw(dc, side, Px(nm.Width + 8), Px((H - side.Height) / 2 + 1));
                        return;
                    }
                    string plus = _numeric && _kind == CellKind.Text && r.G != null && _index < r.G.Length ? r.G[_index] : null;
                    if (!string.IsNullOrEmpty(plus))
                    {
                        var nt = Text(s, f2, sz, wt, b); var pt = Text(plus, Num, 11.5, FontWeights.Normal, Live);
                        double nx = Px((W - nt.Width - 4 - pt.Width) / 2);
                        Draw(dc, nt, nx, Px((H - nt.Height) / 2)); Draw(dc, pt, Px(nx + nt.Width + 4), Px(1 + (H - pt.Height) / 2));
                        return;
                    }
                    if (f2 == Num && wt == FontWeights.Normal) wt = Slim;
                    int to = _kind == CellKind.Muted ? s.LastIndexOf(Rows.Arrow, StringComparison.Ordinal) : -1;
                    if (to >= 0)
                    {
                        // 没到位：「→ 城」红字，放不下时先省前面的
                        var city = Text(s.Substring(to).TrimStart(), f2, sz, wt, Alert); var who = Fit(Text(s.Substring(0, to), f2, sz, wt, b), Math.Max(20, W - city.Width - 7), f2, sz, wt, b);
                        Draw(dc, who, 0, Px((H - who.Height) / 2)); Draw(dc, city, Px(who.Width + 7), Px((H - city.Height) / 2)); return;
                    }
                    var t = Fit(Text(s, f2, sz, wt, b), W, f2, sz, wt, b);
                    Draw(dc, t, Px(AlignX(t.Width, W)), Px((H - t.Height) / 2));
                    return;
                }
            }
        }

        /// <summary>居中的状态胶囊（13px 字，左右各留 8）。</summary>
        void Pill(DrawingContext dc, string s, Brush fg, Brush bg, double W, double H)
        {
            var t = Fit(Text(s, Ui, 13, FontWeights.Normal, fg), W - 16, Ui, 13, FontWeights.Normal, fg);
            double bw = Math.Min(W, Math.Ceiling(t.Width) + 16), bh = t.Height + 3;
            var box = new Rect(Px((W - bw) / 2), Px((H - bh) / 2), bw, bh);
            dc.DrawRoundedRectangle(bg, null, box, 5, 5);
            Draw(dc, t, box.X + 8, box.Y + 1);
        }

        double AlignX(double tw, double W) => _align == TextAlignment.Left ? 0 : _align == TextAlignment.Right ? Math.Max(0, W - tw) : Math.Max(0, (W - tw) / 2);

        static readonly Dictionary<(string, FontFamily, double, FontWeight, Brush, int), Txt> _fit = new Dictionary<(string, FontFamily, double, FontWeight, Brush, int), Txt>();

        /// <summary>超宽就按宽度省略（…），同一宽度的结果也缓存。</summary>
        Txt Fit(Txt ft, double max, FontFamily f, double size, FontWeight w, Brush b)
        {
            if (ft.Width <= max + 0.5 || max <= 4) return ft;
            var k = (ft.Text, f, size, w, b, (int)max);
            if (_fit.TryGetValue(k, out var t)) return t;
            if (_fit.Count > 4000) _fit.Clear();
            if (!_faces.TryGetValue((f, w), out var tf)) _faces[(f, w)] = tf = new Typeface(f, FontStyles.Normal, w, FontStretches.Normal);
            t = new Txt(new FormattedText(ft.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, size, b, null, TextFormattingMode.Display, Dip)
            { MaxTextWidth = max, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis });
            _fit[k] = t;
            return t;
        }
        // ======================= 按钮类格子 =======================
        static bool IsButtons(CellKind k) => k == CellKind.Mark || k == CellKind.Role || k == CellKind.Lineup || k == CellKind.Pick;

        struct Seg { public Rect Box; public string Tag, Label, Tip; public bool On; public Brush OnBg, OnFg; }
        readonly List<Seg> _segs = new List<Seg>(3);
        int _hoverCol = -1, _hoverSeg = -1, _downCol = -1, _downSeg = -1;
        int HoverSeg() => _hoverCol == _cellCol ? _hoverSeg : -1;

        /// <summary>
        /// 点 p（本行坐标）落在哪一列、该列的哪个按钮（没有按钮 = -1）；_segs 留着那一格的按钮布局。
        /// Table 也用它判断按下是不是点在按钮上（不起拖动、双击不算打开）。
        /// </summary>
        int Hit(Point p, out int col)
        {
            col = ColAt(p.X, out double left);
            _segs.Clear();
            if (col < 0 || _row == null) return -1;
            Use(Columns[col]);
            double W = ColW(Columns[col]) - 2 * CellPad;
            if (!IsButtons(_kind))
            {
                // 链接列：整格当一个按钮
                if (_row.IsSection || !(Columns[col].Header is HeaderVm lv) || lv.Col.Link?.Invoke(_row) == null) return -1;
                _segs.Add(new Seg { Box = new Rect(-CellPad, 0, W + 2 * CellPad, RenderSize.Height), Tag = "link:" + lv.Col.Key, Tip = _kind == CellKind.Trainee ? _row.ProgTip : null });
                return 0;
            }
            Layout(_row, W, RenderSize.Height);
            var q = new Point(p.X - Px(left + CellPad), p.Y);
            for (int i = 0; i < _segs.Count; i++) if (_segs[i].Box.Contains(q)) return i;
            return -1;
        }
        public int ButtonAt(Point p) => Hit(p, out _);

        /// <summary>最近一次点击的按钮 Tag（mark / role:front / lu:current / pick …），Table.OnClick 读它。</summary>
        public string ClickTag { get; private set; }

        static Brush _gold, _fg, _headA, _bg3, _rearFg, _borderB, _head;
        static Brush Gold => _gold ?? (_gold = R("Gold"));
        static Brush Fg => _fg ?? (_fg = R("Fg"));
        static Brush HeadA => _headA ?? (_headA = R("HeadA"));
        static Brush Bg3 => _bg3 ?? (_bg3 = R("Bg3"));
        static Brush RearFg => _rearFg ?? (_rearFg = R("RearFg"));
        static Brush BorderB => _borderB ?? (_borderB = R("BorderB"));
        static Brush Head => _head ?? (_head = R("Head"));
        static readonly Brush PlotOff = Frozen(Color.FromRgb(0x3C, 0x3F, 0x48));
        static readonly Brush MarkOn = Frozen(Color.FromRgb(0x8A, 0x70, 0x3E));
        static readonly Brush SegGroupBg = Frozen(Color.FromRgb(0x0F, 0x10, 0x13)), MarkLine = Frozen(Color.FromRgb(0x3A, 0x3D, 0x47)),
            RearBg = Frozen(Color.FromRgb(0x1A, 0x1F, 0x25)), TgtBg = Frozen(Color.FromRgb(0x1E, 0x20, 0x26)), TgtFg = Frozen(Color.FromRgb(0xC1, 0xAF, 0x7E)),
            BenchBg = Frozen(Color.FromRgb(0x15, 0x1A, 0x20)), PickBg = Frozen(Color.FromRgb(0x1A, 0x1C, 0x21));
        static readonly Pen MarkPen = MakePen(MarkLine, 1.5);
        static Pen MakePen(Brush b, double w) { if (b == null) return null; var p = new Pen(b, w); p.Freeze(); return p; }
        static Pen _goldPen15, _groupPen, _checkPen;
        static Pen GoldPen15 => _goldPen15 ?? (_goldPen15 = MakePen(Gold, 1.5));
        static Pen GroupBorder => _groupPen ?? (_groupPen = MakePen(BorderB, 1));
        static Pen CheckPen
        {
            get
            {
                if (_checkPen != null) return _checkPen;
                var p = new Pen(Head, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
                p.Freeze();
                return _checkPen = p;
            }
        }
        static readonly Geometry Check = MakeCheck();
        static Geometry MakeCheck() { var g = Geometry.Parse("M3.5,8.5 L6.8,11.5 12.5,4.8"); g.Freeze(); return g; }

        const double SegH = 22, SegFont = 12.5;

        /// <summary>按原 XAML 样式排按钮：按钮宽 = 字宽 + 左右内边距，三段式外框 内边距 2、边框 1、按钮间隔 2，整组在格内居中。</summary>
        void Layout(Row r, double W, double H)
        {
            _segs.Clear();
            switch (_kind)
            {
                case CellKind.Mark:
                    if (!r.HasMark) return;
                    _segs.Add(new Seg { Box = new Rect(Px((W - 20) / 2), Px((H - 20) / 2), 20, 20), Tag = "mark", Tip = "标记 / 取消标记（立即保存）", On = r.Marked });
                    return;
                case CellKind.Pick:
                {
                    string s = r.T != null && _index < r.T.Length ? r.T[_index] ?? "" : "";
                    double bw = Math.Ceiling(SegText(s, Fg).Width) + 16;
                    _segs.Add(new Seg { Box = new Rect(Px((W - bw) / 2), Px((H - SegH) / 2), bw, SegH), Tag = "pick", Label = s, Tip = r.ProgTip,
                        On = r.Role == "pick-on", OnBg = HeadA, OnFg = Gold });
                    return;
                }
                case CellKind.Role:
                    if (r.T == null || _index >= r.T.Length || string.IsNullOrEmpty(r.T[_index])) return;   // 未建成的城没有定位
                    Group(W, H, 9,
                        new Seg { Tag = "role:front", Label = "前线", On = r.Role == "front", OnBg = HeadA, OnFg = Gold },
                        new Seg { Tag = "role:none", Label = "未标", On = r.Role == null, OnBg = Bg3, OnFg = Fg },
                        new Seg { Tag = "role:rear", Label = "后方", On = r.Role == "rear", OnBg = RearBg, OnFg = RearFg });
                    return;
                case CellKind.Lineup:
                    Group(W, H, 4,
                        new Seg { Tag = "lu:current", Label = "当前", Tip = "加入当前阵容（亮着时点 = 移出当前）", On = r.Role == "lu-c" || r.Role == "lu-ct", OnBg = HeadA, OnFg = Gold },
                        new Seg { Tag = "lu:target", Label = "目标", Tip = "加入目标阵容（亮着时点 = 移出目标）", On = r.Role == "lu-t" || r.Role == "lu-ct", OnBg = TgtBg, OnFg = TgtFg },
                        new Seg { Tag = "lu:bench", Label = "候补", Tip = "加入候补（亮着时点 = 移出候补）", On = r.Role == "lu-b", OnBg = BenchBg, OnFg = RearFg });
                    return;
            }
        }

        Rect _group;
        void Group(double W, double H, double pad, params Seg[] segs)
        {
            double total = 0;
            var ws = new double[segs.Length];
            for (int i = 0; i < segs.Length; i++) { ws[i] = Math.Ceiling(SegText(segs[i].Label, Fg).Width) + pad * 2; total += ws[i]; }
            double gw = total + 2 * (segs.Length - 1) + 4 + 2, gh = SegH + 4 + 2;
            _group = new Rect(Px((W - gw) / 2), Px((H - gh) / 2), gw, gh);
            double x = _group.X + 3;
            for (int i = 0; i < segs.Length; i++)
            {
                segs[i].Box = new Rect(x, _group.Y + 3, ws[i], SegH);
                _segs.Add(segs[i]);
                x += ws[i] + 2;
            }
        }

        Txt SegText(string s, Brush b) => Text(s ?? "", Ui, SegFont, FontWeights.Normal, b);

        void DrawButtons(DrawingContext dc, Row r, double W, double H)
        {
            Layout(r, W, H);
            if (_segs.Count == 0) return;
            if (_kind == CellKind.Mark)
            {
                var g = _segs[0];
                var box = new Rect(g.Box.X + 0.75, g.Box.Y + 0.75, 18.5, 18.5);   // 1.5 粗边框画在框内
                if (g.On) dc.DrawRoundedRectangle(MarkOn, null, box, 4.25, 4.25);
                else dc.DrawRoundedRectangle(Brushes.Transparent, HoverSeg() == 0 ? GoldPen15 : MarkPen, box, 4.25, 4.25);
                if (g.On)
                {
                    dc.PushTransform(Shift(g.Box.X + 2, g.Box.Y + 2));
                    dc.DrawGeometry(null, CheckPen, Check);
                    dc.Pop();
                }
                return;
            }
            if (_kind != CellKind.Pick)
                dc.DrawRoundedRectangle(SegGroupBg, GroupBorder, new Rect(_group.X + 0.5, _group.Y + 0.5, _group.Width - 1, _group.Height - 1), 6.5, 6.5);
            for (int i = 0; i < _segs.Count; i++)
            {
                var g = _segs[i];
                Brush bg = g.On ? g.OnBg : _kind == CellKind.Pick ? PickBg : null;
                Brush fg = g.On ? g.OnFg : HoverSeg() == i ? Gold : _kind == CellKind.Pick ? CondFg : r.Style != null && r.Style.StartsWith("dim") ? Dim : Muted;
                if (bg != null) dc.DrawRoundedRectangle(bg, _kind == CellKind.Pick && !g.On ? GroupBorder : null, _kind == CellKind.Pick && !g.On ? new Rect(g.Box.X + 0.5, g.Box.Y + 0.5, g.Box.Width - 1, g.Box.Height - 1) : g.Box, 5, 5);
                var t = SegText(g.Label, fg);
                double pad = _kind == CellKind.Role ? 9 : _kind == CellKind.Lineup ? 5 : 8;
                Draw(dc, t, g.Box.X + pad, Px(g.Box.Y + (SegH - t.Height) / 2));
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _mouse = e.GetPosition(this);
            SyncHover();
        }

        Point? _mouse;

        /// <summary>按鼠标位置更新悬停的按钮、手形光标和提示（行内容换了也要重算：拖动换配队时鼠标不动、行换人）。</summary>
        void SyncHover()
        {
            if (_mouse == null || !IsMouseOver) return;
            int seg = Hit(_mouse.Value, out int col);
            string tip = seg >= 0 ? _segs[seg].Tip : col >= 0 && _kind == CellKind.Trainee ? _row?.ProgTip : null;
            if (!Equals(ToolTip, tip)) ToolTip = string.IsNullOrEmpty(tip) ? null : tip;
            var cur = seg >= 0 ? Cursors.Hand : null;
            if (Cursor != cur) Cursor = cur;
            if (col == _hoverCol && seg == _hoverSeg) return;
            bool repaint = _hoverSeg >= 0 || seg >= 0;
            _hoverCol = col; _hoverSeg = seg;
            if (repaint) InvalidateVisual();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            _mouse = null;
            bool repaint = _hoverSeg >= 0;
            _hoverCol = _hoverSeg = -1;
            Cursor = null;
            if (repaint) InvalidateVisual();
        }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            int seg = Hit(e.GetPosition(this), out int col);
            if (seg < 0) return;
            _downCol = col; _downSeg = seg;
            CaptureMouse();
            e.Handled = true;   // 同原按钮：点按钮不改行选中
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (_downSeg < 0) return;
            int seg = Hit(e.GetPosition(this), out int col);
            bool same = seg == _downSeg && col == _downCol;
            _downCol = _downSeg = -1;
            ReleaseMouseCapture();
            e.Handled = true;
            if (!same || seg >= _segs.Count) return;
            ClickTag = _segs[seg].Tag;
            RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, this));
        }
        protected override void OnLostMouseCapture(MouseEventArgs e) { base.OnLostMouseCapture(e); _downCol = _downSeg = -1; }
    }
}
