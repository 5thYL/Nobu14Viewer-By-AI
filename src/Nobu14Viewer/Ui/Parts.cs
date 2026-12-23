using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Nobu14Viewer.Ui
{
    /// <summary>页面里反复用到的小部件：搜索框、开关胶囊、分段按钮、提示条、数字、细进度条。</summary>
    public static class Parts
    {
        public static FontFamily NumFont => Kit.NumFont;

        /// <summary>数字（等宽数字字体，成列好比）。</summary>
        public static TextView Num(string text, double size = 14, string brush = "Fg", bool bold = false)
        {
            var t = Kit.Txt(text, size, brush, bold);
            t.FontFamily = NumFont;
            return t;
        }

        /// <summary>搜索框：边打边筛，Esc 清空。</summary>
        public static TextBox Search(string hint, double width, Action<string> changed)
        {
            var b = new TextBox { Tag = hint, Width = width, Height = 30, FontSize = 13, Padding = new Thickness(8, 0, 8, 0) };
            AutomationProperties.SetName(b, hint);
            b.TextChanged += (s, e) => changed(b.Text.Trim());
            b.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape && b.Text.Length > 0) { b.Text = ""; e.Handled = true; } };
            return b;
        }

        /// <summary>分段按钮：一组里亮一个。Select 只改样子，点击才回调。</summary>
        public sealed class Seg : Border
        {
            readonly List<(string key, Button b)> _items = new List<(string, Button)>();
            public Seg(Action<string> pick, params (string key, string text)[] items)
            {
                Background = Kit.B("Bg2"); BorderBrush = Kit.B("Line"); BorderThickness = new Thickness(1); CornerRadius = new CornerRadius(8);
                Padding = new Thickness(2); VerticalAlignment = VerticalAlignment.Center;
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                foreach (var (key, text) in items)
                {
                    var k = key;
                    var b = Kit.Btn(text, () => pick(k), "Btn.Small");
                    b.Height = 26; b.FontSize = 13; b.Padding = new Thickness(11, 0, 11, 0); b.BorderThickness = new Thickness(0);
                    _items.Add((key, b));
                    row.Children.Add(b);
                }
                Child = row;
            }
            public void Select(string key) { foreach (var (k, b) in _items) Look(b, k == key); }
            public Button this[string key] => _items.First(x => x.key == key).b;
            public static void Look(Button b, bool on)
            {
                b.Background = on ? Kit.B("HeadA") : Brushes.Transparent;
                b.Foreground = Kit.B(on ? "Fg" : "Muted");
                b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        /// <summary>三栏页：窗口窄到主表放不下时收起右侧面板（列宽 0），宽了再出来。need = 不收面板时整页至少要多宽。</summary>
        public static void FoldSide(Grid root, FrameworkElement side, double need, Action<bool> shown = null)
        {
            int col = Grid.GetColumn(side);
            var w = root.ColumnDefinitions[col].Width; var gap = root.ColumnDefinitions[col - 1].Width;
            root.SizeChanged += (s, e) =>
            {
                bool show = root.ActualWidth >= need;
                if (show == (side.Visibility == Visibility.Visible)) return;
                side.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                root.ColumnDefinitions[col].Width = show ? w : new GridLength(0);
                root.ColumnDefinitions[col - 1].Width = show ? gap : new GridLength(0);
                shown?.Invoke(show);
            };
        }

        /// <summary>开关胶囊（筛选用）：开着是蓝底亮字。</summary>
        public sealed class Chip : Button
        {
            public bool On { get; private set; }
            readonly string _text;
            public Chip(string text, Action<bool> changed)
            {
                _text = text;
                Style = (Style)Application.Current.Resources["Btn.Small"];
                Height = 30; FontSize = 13; Padding = new Thickness(12, 0, 12, 0); Content = text;
                AutomationProperties.SetName(this, text);
                Click += (s, e) => { Set(!On); changed(On); };
                Set(false);
            }
            public void Set(bool on)
            {
                On = on;
                Background = on ? Kit.B("HeadA") : Kit.B("Bg2");
                BorderBrush = Kit.B(on ? "HeadLine" : "Line");
                Foreground = Kit.B(on ? "Fg" : "Muted");
            }
            public void Count(int n) => Content = n >= 0 ? $"{_text} {n}" : _text;
        }

        /// <summary>细进度条。</summary>
        public static FrameworkElement Bar(double frac, double width, string brush = "Gold", double h = 4)
        {
            var g = new Grid { Width = width, Height = h, VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(new Border { Background = Kit.B("BarTrack"), CornerRadius = new CornerRadius(h / 2) });
            g.Children.Add(new Border { Background = Kit.B(brush), CornerRadius = new CornerRadius(h / 2), HorizontalAlignment = HorizontalAlignment.Left, Width = Math.Max(0, Math.Min(1, frac)) * width });
            return g;
        }

        /// <summary>整块可点的卡 / 行：悬停变底色，手形。</summary>
        public static T Clickable<T>(this T b, Action click, string hover = "Bg3") where T : Border
        {
            var idle = b.Background ?? Brushes.Transparent;
            b.Background = idle;
            b.Cursor = Cursors.Hand;
            b.MouseEnter += (s, e) => b.Background = Kit.B(hover);
            b.MouseLeave += (s, e) => b.Background = idle;
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; click(); };
            return b;
        }

        public static TextView Wrap(this TextView t) { t.TextWrapping = TextWrapping.Wrap; t.TextTrimming = TextTrimming.None; return t; }
    }

    static class Seqs
    {
        /// <summary>按 far 最近的 n 个，近的在前。只留 n 个，不用把整串排序。</summary>
        public static T[] Nearest<T>(this IEnumerable<T> all, int n, Func<T, double> far)
        {
            var best = new T[n]; var at = new double[n]; int k = 0;
            foreach (var x in all)
            {
                double d = far(x); if (k == n && d >= at[n - 1]) continue; int i = k < n ? k++ : n - 1;
                for (; i > 0 && at[i - 1] > d; i--) { at[i] = at[i - 1]; best[i] = best[i - 1]; } at[i] = d; best[i] = x;
            }
            if (k < n) Array.Resize(ref best, k); return best;
        }
    }

    /// <summary>
    /// 同一块地方轮流显示几样东西（页面、工具条）：显示过的都留在里面，换的时候只切换可见性。
    /// 不用 ContentControl 换内容：那要把整棵控件树拆下来再装上，样式、继承的字体颜色、尺寸全部重算一遍。藏着的不参与排版，不花时间。
    /// </summary>
    public sealed class Stage : Grid
    {
        public UIElement Now { get; private set; }
        public void Show(UIElement x)
        {
            if (ReferenceEquals(Now, x)) return;
            if (x != null && !Children.Contains(x)) Children.Add(x);
            if (Now != null) Now.Visibility = Visibility.Collapsed;
            if (x != null) x.Visibility = Visibility.Visible;
            Now = x;
        }
        /// <summary>不再用了：拿出去。</summary>
        public void TakeOut(UIElement x) { if (x == null) return; if (ReferenceEquals(Now, x)) Now = null; Children.Remove(x); x.Visibility = Visibility.Visible; }
    }

    /// <summary>底部中间的提示条：做了什么 + 「撤销」。几秒后自己收起，鼠标停在上面不收。</summary>
    public sealed class Toast : Border
    {
        readonly TextView _text = Kit.Txt("", 13.5);
        readonly Button _undo;
        readonly DispatcherTimer _t = new DispatcherTimer();
        public bool Showing => Visibility == Visibility.Visible;
        public bool OffersUndo => Showing && _undo.Visibility == Visibility.Visible;

        public Toast(Action undo)
        {
            HorizontalAlignment = HorizontalAlignment.Center; VerticalAlignment = VerticalAlignment.Bottom;
            Margin = new Thickness(0, 0, 0, 22); MaxWidth = 900;
            Background = Kit.B("Bg3"); BorderBrush = Kit.B("BorderB"); BorderThickness = new Thickness(1); CornerRadius = new CornerRadius(10);
            Padding = new Thickness(16, 8, 10, 8); Visibility = Visibility.Collapsed;
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Opacity = 0.5, Color = Colors.Black };
            _undo = Kit.Btn("撤销", undo, "Btn.Ghost");
            _undo.Height = 26; _undo.Foreground = Kit.B("Gold"); _undo.Margin = new Thickness(10, 0, 0, 0); _undo.Padding = new Thickness(10, 0, 10, 0);
            _text.Margin = new Thickness(0, 0, 6, 0);
            var row = new DockPanel();
            DockPanel.SetDock(_undo, Dock.Right);
            row.Children.Add(_undo); row.Children.Add(_text);
            Child = row; DirectBlit.Above.Add(this);
            _t.Tick += (s, e) => { if (IsMouseOver) return; _t.Stop(); Hide(); };
        }

        public void Show(string msg, bool undo)
        {
            if (string.IsNullOrEmpty(msg)) { Hide(); return; }
            _text.Text = msg;
            _undo.Visibility = undo ? Visibility.Visible : Visibility.Collapsed;
            bool was = Showing;
            Visibility = Visibility.Visible;
            if (!was)
            {
                var tt = new TranslateTransform(); RenderTransform = tt;
                var d = TimeSpan.FromMilliseconds(140); var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, d));
                tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, d) { EasingFunction = ease });
            }
            _t.Stop(); _t.Interval = TimeSpan.FromSeconds(undo ? 6 : 3.5); _t.Start();
        }
        public void Hide() => Visibility = Visibility.Collapsed;
    }
}
