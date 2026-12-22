using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 跟着鼠标走的信息框。内容事先画成一张冻结的矢量图，显示只是换图、挪位置，不经过排版，一次几十微秒。
    /// </summary>
    public sealed class TipLayer : FrameworkElement
    {
        /// <summary>一张画好的信息框。</summary>
        public sealed class Sheet { internal DirectBlit.Art Art; public Size Size; }
        /// <summary>一段字：内容、字号、颜色、粗、数字字体 / 游戏字体。</summary>
        public struct Run { public string Text; public double Size; public string Fg; public bool Bold, Num, Game; public double Gap; }

        sealed class V : DrawingVisual { protected override HitTestResult HitTestCore(PointHitTestParameters p) => null; }
        readonly V _v = new V(); readonly TranslateTransform _at = new TranslateTransform(); Sheet _now, _shown; Point _pos;
        /// <summary>内容或位置变了。由地图决定直接送屏还是交给 WPF（Apply）。</summary>
        public Action Changed = () => { };
        public TipLayer() { IsHitTestVisible = false; ClipToBounds = true; _v.Transform = _at; AddVisualChild(_v); }
        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int i) => _v;
        /// <summary>正在显示的那张（没有 = null）和它的位置（测试用）。</summary>
        public Sheet Now => _now;
        public Rect Box => _now == null ? Rect.Empty : new Rect(_pos, _now.Size);

        public void Show(Sheet s)
        {
            if (ReferenceEquals(s, _now)) return;
            _now = s; Changed();
        }
        /// <summary>让 WPF 画成现在的样子。</summary>
        public void Apply()
        {
            if (_shown != _now) { _shown = _now; using (var dc = _v.RenderOpen()) if (_now != null) dc.DrawDrawing(_now.Art.Draw); }
            if (_at.X != _pos.X) _at.X = _pos.X; if (_at.Y != _pos.Y) _at.Y = _pos.Y;
        }
        /// <summary>鼠标右下方；放不下就换到左边 / 上边。</summary>
        public void Follow(Point m)
        {
            if (_now == null) return;
            double w = _now.Size.Width, h = _now.Size.Height, x = m.X + 18, y = m.Y + 20;
            if (x + w > ActualWidth - 6) x = Math.Max(6, m.X - 14 - w);
            if (y + h > ActualHeight - 6) y = Math.Max(6, m.Y - 12 - h);
            var p = new Point(Math.Round(x), Math.Round(y)); if (p != _pos) { _pos = p; Changed(); }
        }

        /// <summary>一行行排好，太长就折行，画成一张图。</summary>
        public static Sheet Draw(IEnumerable<List<Run>> lines, double dpi, double wide = 330)
        {
            var g = new DrawingGroup(); TextOptions.SetTextFormattingMode(g, TextFormattingMode.Display); double y = 11, max = 0; const double px = 15;
            var put = new List<(FormattedText t, Point p)>();
            foreach (var line in lines)
            {
                double x = 0, low = 0; var row = new List<(FormattedText t, double x)>();
                foreach (var r in line)
                {
                    var t = new FormattedText(r.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(r.Num ? Parts.NumFont : r.Game ? Kit.GameFont : Kit.UiFont, FontStyles.Normal, r.Bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), r.Size, Kit.B(r.Fg), null, TextFormattingMode.Display, dpi);
                    x += r.Gap; if (x + t.Width > wide) t.MaxTextWidth = Math.Max(60, wide - x);
                    row.Add((t, x)); x += t.WidthIncludingTrailingWhitespace; low = Math.Max(low, t.Baseline);
                }
                double h = 0; foreach (var (t, rx) in row) { put.Add((t, new Point(Math.Round(px + rx), Math.Round(y + low - t.Baseline)))); h = Math.Max(h, low - t.Baseline + t.Height); }
                max = Math.Max(max, Math.Min(wide, x)); y += Math.Ceiling(h) + 5;
            }
            var size = new Size(Math.Ceiling(max) + 2 * px, Math.Ceiling(y) + 6);
            using (var dc = g.Open())
            {
                var pen = new Pen(Kit.B("BorderB"), 1); pen.Freeze();
                dc.DrawRoundedRectangle(Kit.B("PopBg"), pen, new Rect(0.5, 0.5, size.Width - 1, size.Height - 1), 10, 10);
                foreach (var (t, p) in put) dc.DrawText(t, p);
            }
            g.Freeze(); return new Sheet { Art = new DirectBlit.Art(g, new Rect(size)), Size = size };
        }
    }
}
