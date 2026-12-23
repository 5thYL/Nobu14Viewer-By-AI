using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 排好的一段字：录成冻结的字形绘图 + 尺寸。全程序共用一份：同样的字（内容、字体、字号、粗细、颜色、折行宽度）只排一次，之后量尺寸是查表，画是贴上去。
    /// 界面里的字来来回回就那些（人名、城名、数字、标签），而排版是整个界面最贵的一步。
    /// </summary>
    public sealed class Glyphs
    {
        public readonly string Text; public readonly double Width, Height; public readonly Drawing D;
        Glyphs(FormattedText t, double dip)
        {
            Text = t.Text; Width = t.MaxTextWidth > 0 ? t.Width : t.WidthIncludingTrailingWhitespace; Height = dip > 0 ? Math.Ceiling(t.Height * dip - 0.01) / dip : t.Height;   // 落在整像素上，后面的东西不会跟着发虚
            var g = new DrawingGroup(); using (var c = g.Open()) c.DrawText(t, new Point(0, 0)); g.Freeze(); D = g;
        }

        /// <summary>数字等宽：每个数字占一样宽的格子（cell），在格子里居中。这套数字字体的「1」窄，不这样的话上下两行的数字对不齐；粗体、常规也用同一个格子。</summary>
        Glyphs(FormattedText whole, string s, double dip, double cell, Func<char, FormattedText> one)
        {
            Text = s; Height = Math.Ceiling(whole.Height * dip - 0.01) / dip; double x = 0; var g = new DrawingGroup();
            using (var c = g.Open()) foreach (var ch in s) { var t = one(ch); double w = t.WidthIncludingTrailingWhitespace, slot = char.IsDigit(ch) ? cell : w; c.DrawText(t, new Point(Math.Round((x + (slot - w) / 2) * dip) / dip, 0)); x += slot; }
            g.Freeze(); D = g; Width = x;
        }

        struct Key : IEquatable<Key>
        {
            public string Text; public FontFamily Family; public double Size, Dip, Wide, Line; public FontWeight Weight; public Brush Brush; public bool Wrap, Dots, Free, Even; public TextAlignment Align;
            public bool Equals(Key o) => Text == o.Text && ReferenceEquals(Family, o.Family) && Size == o.Size && Weight == o.Weight && ReferenceEquals(Brush, o.Brush) && Dip == o.Dip && Wide == o.Wide && Line == o.Line && Wrap == o.Wrap && Dots == o.Dots && Free == o.Free && Align == o.Align && Even == o.Even;
            public override bool Equals(object o) => o is Key k && Equals(k);
            public override int GetHashCode()
            {
                unchecked
                {
                    int h = Text.GetHashCode(); h = h * 31 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Family); h = h * 31 + Size.GetHashCode(); h = h * 31 + Weight.GetHashCode();
                    h = h * 31 + (Brush == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Brush)); return h * 31 + Wide.GetHashCode();
                }
            }
        }
        static readonly Dictionary<Key, Glyphs> _all = new Dictionary<Key, Glyphs>();
        static readonly Dictionary<(FontFamily, FontWeight), Typeface> _faces = new Dictionary<(FontFamily, FontWeight), Typeface>();
        static Typeface Face(FontFamily f, FontWeight w) { if (!_faces.TryGetValue((f, w), out var t)) _faces[(f, w)] = t = new Typeface(f, FontStyles.Normal, w, FontStretches.Normal); return t; }

        /// <summary>free = 画在图上、位置和大小跟着图走的字：按真实比例排，不凑整像素。wide = 0：一行写到底。大于 0：wrap 折行，否则放不下的末尾省略。line = 行高，0 = 按字体。</summary>
        public static Glyphs Of(string s, FontFamily f, double size, FontWeight w, Brush b, double dip, double wide = 0, bool wrap = false, bool dots = false, double line = 0, TextAlignment align = TextAlignment.Left, bool free = false, bool even = false)
        {
            var k = new Key { Free = free, Even = even, Text = s, Family = f, Size = size, Weight = w, Brush = b, Dip = dip, Wide = wide, Line = line, Wrap = wrap, Dots = dots, Align = align };
            if (_all.TryGetValue(k, out var hit)) return hit;
            if (_all.Count > 40000) _all.Clear();
            var t = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face(f, w), size, b, null, free ? TextFormattingMode.Ideal : TextFormattingMode.Display, dip) { Trimming = dots ? TextTrimming.CharacterEllipsis : TextTrimming.None };
            if (line > 0) t.LineHeight = line;
            if (wide > 0) { t.MaxTextWidth = wide; t.TextAlignment = align; if (!wrap) t.MaxLineCount = 1; }
            if (even) return _all[k] = new Glyphs(t, s, dip, Math.Max(One('0', w), One('0', FontWeights.SemiBold)), c => new FormattedText(c.ToString(), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face(f, w), size, b, null, TextFormattingMode.Display, dip));
            double One(char c, FontWeight x) => new FormattedText(c.ToString(), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face(f, x), size, b, null, TextFormattingMode.Display, dip).WidthIncludingTrailingWhitespace;
            return _all[k] = new Glyphs(t, free ? 0 : dip);
        }

        /// <summary>平移变换按位置留着（冻结）：每次画都要平移，位置都是像素对齐的，种类不多。</summary>
        static readonly Dictionary<(double, double), TranslateTransform> _shifts = new Dictionary<(double, double), TranslateTransform>();
        public static TranslateTransform Shift(double x, double y)
        {
            if (_shifts.TryGetValue((x, y), out var t)) return t;
            if (_shifts.Count > 20000) _shifts.Clear();
            t = new TranslateTransform(x, y); t.Freeze(); return _shifts[(x, y)] = t;
        }
        /// <summary>
        /// 放在 left 起、wide 宽的框正中时，从哪里画起。按笔画实际占的位置算，不按字身：「目」左边、「候」右边自带的空白不一样，按字身居中看着是偏的。
        /// </summary>
        public double Mid(double left, double wide) { if (double.IsNaN(_ink)) { var b = D.Bounds; _ink = b.IsEmpty ? Width / 2 : b.X + b.Width / 2; } return left + wide / 2 - _ink; }
        double _ink = double.NaN;
        public void Draw(DrawingContext dc, double x, double y) { dc.PushTransform(Shift(x, y)); dc.DrawDrawing(D); dc.Pop(); }
    }

    /// <summary>
    /// 界面上的一段字，用法和 TextBlock 一样（字体、颜色照样从上级继承，折行、省略、对齐、行高、无障碍朗读都有），区别是排过的字直接用（Glyphs）。
    /// TextBlock 量一次排一次、画的时候又排一次，换个人、切个页全部重来。一句话里要夹不同颜色、能点的字，才用 TextBlock。
    /// </summary>
    public sealed class TextView : FrameworkElement
    {
        const FrameworkPropertyMetadataOptions Size2 = FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, From = FrameworkPropertyMetadataOptions.Inherits;
        public static readonly DependencyProperty TextProperty = DependencyProperty.Register("Text", typeof(string), typeof(TextView), new FrameworkPropertyMetadata("", Size2, null, (d, v) => v ?? ""));
        public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(TextView), new FrameworkPropertyMetadata(Brushes.Black, From | FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner(typeof(TextView), new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, From | Size2));
        public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(typeof(TextView), new FrameworkPropertyMetadata(12.0, From | Size2));
        public static readonly DependencyProperty FontWeightProperty = TextElement.FontWeightProperty.AddOwner(typeof(TextView), new FrameworkPropertyMetadata(FontWeights.Normal, From | Size2));
        public static readonly DependencyProperty TextWrappingProperty = TextBlock.TextWrappingProperty.AddOwner(typeof(TextView), new FrameworkPropertyMetadata(TextWrapping.NoWrap, Size2));
        public static readonly DependencyProperty TextTrimmingProperty = TextBlock.TextTrimmingProperty.AddOwner(typeof(TextView), new FrameworkPropertyMetadata(TextTrimming.None, Size2));
        public static readonly DependencyProperty TextAlignmentProperty = DependencyProperty.Register("TextAlignment", typeof(TextAlignment), typeof(TextView), new FrameworkPropertyMetadata(TextAlignment.Left, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty LineHeightProperty = DependencyProperty.Register("LineHeight", typeof(double), typeof(TextView), new FrameworkPropertyMetadata(0.0, Size2));

        public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
        public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
        public FontFamily FontFamily { get => (FontFamily)GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }
        public double FontSize { get => (double)GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
        public FontWeight FontWeight { get => (FontWeight)GetValue(FontWeightProperty); set => SetValue(FontWeightProperty, value); }
        public TextWrapping TextWrapping { get => (TextWrapping)GetValue(TextWrappingProperty); set => SetValue(TextWrappingProperty, value); }
        public TextTrimming TextTrimming { get => (TextTrimming)GetValue(TextTrimmingProperty); set => SetValue(TextTrimmingProperty, value); }
        public TextAlignment TextAlignment { get => (TextAlignment)GetValue(TextAlignmentProperty); set => SetValue(TextAlignmentProperty, value); }
        public double LineHeight { get => (double)GetValue(LineHeightProperty); set => SetValue(LineHeightProperty, value); }

        static readonly Style Plain = new Style(typeof(TextView));
        /// <summary>样子全由属性定，没有默认样式。明说没有，挂进界面时就不用一层层往上找。</summary>
        public TextView() { Style = Plain; }

        double _dip;
        double Dip => _dip > 0 ? _dip : _dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        protected override void OnDpiChanged(DpiScale was, DpiScale now) { _dip = now.PixelsPerDip; InvalidateMeasure(); InvalidateVisual(); }

        /// <summary>这么宽的地方，字排成什么样。放得下一行的都是同一份，不按宽度各留一份。</summary>
        Glyphs In(double wide, out bool whole)
        {
            var one = Glyphs.Of(Text, FontFamily, FontSize, FontWeight, Foreground, Dip, line: LineHeight); bool wrap = TextWrapping != TextWrapping.NoWrap, dots = TextTrimming != TextTrimming.None;
            if (!wrap && !dots || double.IsInfinity(wide) || wide <= 0 || one.Width <= wide + 0.51 / Dip) { whole = true; return one; }   // 布局按整像素取整，会少掉半个像素以内
            whole = false;
            return Glyphs.Of(Text, FontFamily, FontSize, FontWeight, Foreground, Dip, wide, wrap, dots, LineHeight, TextAlignment);
        }
        protected override Size MeasureOverride(Size room)
        {
            var g = In(room.Width, out _); return new Size(double.IsInfinity(room.Width) || TextWrapping == TextWrapping.NoWrap && TextTrimming == TextTrimming.None ? g.Width : Math.Min(g.Width, room.Width), g.Height);
        }
        protected override Size ArrangeOverride(Size got) => got;
        protected override void OnRender(DrawingContext dc)
        {
            if (Text.Length == 0) return; var g = In(RenderSize.Width, out bool whole); double x = 0, free = RenderSize.Width - g.Width;
            if (whole && free > 0) x = TextAlignment == TextAlignment.Right ? free : TextAlignment == TextAlignment.Center ? free / 2 : 0;   // 折了行的，对齐已经排在里面
            g.Draw(dc, Math.Round(x * Dip) / Dip, 0);
        }
        /// <summary>整块都算，不只是笔画上（和 TextBlock 一样）。</summary>
        protected override HitTestResult HitTestCore(PointHitTestParameters p) => new Rect(RenderSize).Contains(p.HitPoint) ? new PointHitTestResult(this, p.HitPoint) : null;
        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);
        sealed class Peer : FrameworkElementAutomationPeer
        {
            public Peer(TextView v) : base(v) { }
            protected override string GetNameCore() { var n = base.GetNameCore(); return string.IsNullOrEmpty(n) ? ((TextView)Owner).Text : n; }
            protected override string GetClassNameCore() => "Text";
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
        }
    }
}
