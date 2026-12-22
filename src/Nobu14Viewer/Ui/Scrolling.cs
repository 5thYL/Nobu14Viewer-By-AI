using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 滚动条滑块的最小长度。WPF 的 Track 按「可见 / 总长」算滑块长，自己只保底约 8 px，Thumb 的 MinHeight 它不看
    /// （滑块会被裁成那 8 px），两千行的表滑块小到点不中。这里把交给 Track 的 ViewportSize 放大到「滑块正好 Min 长」：
    /// Track 拖动的换算（每像素多少值）也按放大后的数算，拖动仍然跟手。主题里 ScrollBar 模板的 Track.ViewportSize 绑这个。
    /// 绑定：[0] ScrollBar.ViewportSize、[1] Minimum、[2] Maximum、[3] Track 的长度（ActualHeight / ActualWidth）。
    /// </summary>
    public sealed class ThumbViewport : IMultiValueConverter
    {
        public static readonly ThumbViewport Instance = new ThumbViewport();
        /// <summary>滑块最短（px）。</summary>
        public const double Min = 36;

        public object Convert(object[] v, Type t, object p, CultureInfo c)
        {
            double D(int i) => v.Length > i && v[i] is double d ? d : double.NaN;
            double vp = D(0), range = D(2) - D(1), len = D(3);
            if (double.IsNaN(vp) || double.IsNaN(range) || double.IsNaN(len) || range <= 0 || vp <= 0 || len <= Min * 1.5) return vp;
            double thumb = len * vp / (range + vp);
            return thumb >= Min ? vp : Min * range / (len - Min);   // 解 len × vp' / (range + vp') = Min
        }

        public object[] ConvertBack(object v, Type[] t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>
    /// 「回到顶部」：圆按钮浮在滚动区右下角。只给长列表（内容 ≥ 3 屏）用，滚离顶部才出现，点了回到最上面。
    /// 不按行数判断：行高不同、窗口高矮不同，「几屏」才是要不要这个按钮的真实标准（列表页约 50 行起）。
    /// </summary>
    public sealed class BackToTop : Button
    {
        public const double Screens = 3;
        ScrollViewer _sv;

        public BackToTop()
        {
            Width = Height = 40;
            HorizontalAlignment = HorizontalAlignment.Right;
            VerticalAlignment = VerticalAlignment.Bottom;
            Margin = new Thickness(0, 0, Side, Low);
            Visibility = Visibility.Collapsed;
            Focusable = false;
            Cursor = System.Windows.Input.Cursors.Hand;
            ToolTip = "回到顶部";
            AutomationProperties.SetName(this, "回到顶部");
            Style = (Style)Application.Current.Resources["Btn.Top"];
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.55, Color = Colors.Black };
            Click += (s, e) => _sv?.ScrollToTop();
        }

        /// <summary>跟着这个滚动区显示 / 隐藏。</summary>
        public void Attach(ScrollViewer sv)
        {
            if (ReferenceEquals(_sv, sv) || sv == null) return;
            _sv = sv;
            sv.ScrollChanged += (s, e) => Update();
            Update();
        }

        /// <summary>长列表（内容 ≥ 3 屏）且离开顶部（滚过约一行）才显示。</summary>
        public bool ShouldShow => _sv != null && _sv.ViewportHeight > 0 && _sv.ExtentHeight >= Screens * _sv.ViewportHeight && _sv.VerticalOffset > 40;

        const double Side = 20, Low = 16;
        /// <summary>会压住右边几行的操作列。中途滚一滚就露出来了；到底时没法再往下滚，自己让上去两行，最后几行照样点得到。</summary>
        void Update()
        {
            Visibility = ShouldShow ? Visibility.Visible : Visibility.Collapsed; if (_sv == null) return;
            double low = _sv.VerticalOffset >= _sv.ScrollableHeight - 1 ? Low + 80 : Low; if (Margin.Bottom != low) Margin = new Thickness(0, 0, Side, low);
        }
    }

    /// <summary>
    /// 分段面板的吸顶标题：滚到哪一段，那段的标题就停在最上面，上面的按钮随时点得到；下一段的标题上来时把它顶走。表格里的分段标题由 Table 自己管。
    /// </summary>
    public static class StickyHeads
    {
        static readonly object Head = new object();
        /// <summary>把一个标题标成要吸顶的（要有不透明的底色，盖得住下面滚过去的内容）。</summary>
        public static FrameworkElement Mark(FrameworkElement head) { head.Tag = Head; head.RenderTransform = new TranslateTransform(); Panel.SetZIndex(head, 1); return head; }
        public static void Attach(ScrollViewer sv, Panel panel) => sv.ScrollChanged += (s, e) => Update(sv, panel);
        static void Update(ScrollViewer sv, Panel panel)
        {
            FrameworkElement last = null; double lastY = 0;
            void Put(double next) { if (last != null) ((TranslateTransform)last.RenderTransform).Y = Math.Max(0, Math.Min(-lastY, next - lastY - last.ActualHeight)); }
            foreach (var h in panel.Children.OfType<FrameworkElement>().Where(x => x.Tag == Head)) { double y = VisualTreeHelper.GetOffset(h).Y - sv.VerticalOffset; Put(y); last = h; lastY = y; }
            Put(panel.ActualHeight - sv.VerticalOffset);
        }
    }
}
