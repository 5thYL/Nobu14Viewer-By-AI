using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 右侧抽屉：主区和面板之间的整条边都是把手，点一下开关，按住能拖着推拉。
    /// 滑动时主区先铺满、不动也不重画，面板盖在上面滑；停稳后才把宽度让回去。
    /// 收起后把手在窗口右边距里、一直到窗口边，窗口最大化时鼠标甩到底就能点中，也不挡主区。
    /// root 要有三列：主区（星号）、缝、面板。
    /// </summary>
    public sealed class SideDrawer
    {
        public const double Gap = 14, Reach = 18;
        /// <summary>true = 不放动画，直接到位（自测、截图）。</summary>
        internal static bool Still;

        readonly Grid _root; readonly FrameworkElement _main, _panel, _foot; readonly double _span; readonly Action<double> _spare;
        readonly TranslateTransform _slide = new TranslateTransform(), _footAt = new TranslateTransform();
        bool _wide, _sliding; double _from, _start, _to, _ms; readonly System.Diagnostics.Stopwatch _clock = new System.Diagnostics.Stopwatch();
        public readonly EdgeStrip Edge;
        /// <summary>开着（滑动途中 = 正要去的那头）。</summary>
        public bool Open { get; private set; } = true;
        public bool Sliding => _sliding;
        /// <summary>开关的那一刻；快要滑了（主区要是正绕过 WPF 直接送屏，这时交回来）。</summary>
        public event Action Toggled, Starting;

        /// <param name="foot">主区里靠右的浮层：滑动时跟着面板的边走，不被盖住。</param>
        /// <param name="spare">主区多铺了多宽（0 = 没多铺），在排版之前告诉它。</param>
        public SideDrawer(Grid root, FrameworkElement main, FrameworkElement panel, FrameworkElement foot, double width, Action<double> spare)
        {
            _root = root; _main = main; _panel = panel; _foot = foot; _span = width + Gap; _spare = spare;
            Edge = new EdgeStrip { HorizontalAlignment = HorizontalAlignment.Right, Width = Reach, Margin = new Thickness(0, 0, width + Gap - Reach, 0), RenderTransform = _slide };
            Grid.SetColumnSpan(Edge, 3); root.Children.Add(Edge);
            Panel.SetZIndex(Edge, 1); Panel.SetZIndex(panel, 2);   // 展开时把手多出来的 4 垫在面板下面
            RenderOptions.SetBitmapScalingMode(panel, BitmapScalingMode.NearestNeighbor);   // 只落在整像素上，不用插值，字也不发虚
            panel.RenderTransform = _slide; foot.RenderTransform = _footAt;
            Edge.Click += (s, e) => Go(!Open);
            Edge.Grab += () => { Stop(); Begin(); _from = _slide.X; };
            Edge.Pull += dx => Put(Math.Max(0, Math.Min(_span, _from + dx)));
            Edge.Released += v => Go(Math.Abs(v) > 0.35 ? v < 0 : _slide.X < _span / 2);
            Edge.Point(true);
        }

        public void Go(bool open, bool still = false)
        {
            Stop(); bool changed = open != Open; Open = open; Edge.Point(open);
            if (changed) Toggled?.Invoke();
            double to = open ? 0 : _span, at = _slide.X;
            if (still || Still || !_root.IsVisible || Math.Abs(to - at) < 0.5) { Settle(); return; }
            Begin(); _start = at; _to = to; _ms = 90 + 110 * Math.Abs(to - at) / _span;
            CompositionTarget.Rendering += Tick;
        }
        /// <summary>每帧按时间算该在哪，先快后慢；从真正出图的第一帧开始计时。</summary>
        void Tick(object sender, EventArgs e)
        {
            if (!_clock.IsRunning) { _clock.Restart(); return; }
            double t = _clock.Elapsed.TotalMilliseconds / _ms; if (t >= 1) { Stop(); Settle(); return; }
            Put(_start + (_to - _start) * (1 - Math.Pow(1 - t, 3)));
        }
        void Stop() { CompositionTarget.Rendering -= Tick; _clock.Reset(); }

        /// <summary>拖到离全开多远（截图、压测用）。</summary>
        internal void Hold(double x) { Stop(); Begin(); Put(x); }

        /// <summary>开始滑：主区铺满，面板先画成一张图，之后每帧只是挪位置。</summary>
        void Begin()
        {
            if (_sliding) return;
            Starting?.Invoke(); _sliding = true; _main.IsHitTestVisible = false; double at = _slide.X;
            _panel.Visibility = Visibility.Visible;
            _panel.CacheMode = new BitmapCache { RenderAtScale = VisualTreeHelper.GetDpi(_root).PixelsPerDip, SnapsToDevicePixels = true, EnableClearType = true };
            Widen(true); Put(at);
        }
        void Settle()
        {
            _sliding = false; _main.IsHitTestVisible = true; _panel.CacheMode = null;
            _panel.Visibility = Open ? Visibility.Visible : Visibility.Hidden;   // 藏着也照样排版，再打开不用等
            Widen(!Open); Put(Open ? 0 : _span);
        }
        void Put(double d)
        {
            double k = VisualTreeHelper.GetDpi(_root).PixelsPerDip; d = Math.Round(d * k) / k;
            _slide.X = d; _footAt.X = _wide ? d - _span : 0;
        }
        void Widen(bool wide)
        {
            if (_wide == wide) return;
            _wide = wide; _spare(wide ? _span : 0); Grid.SetColumnSpan(_main, wide ? 3 : 1);
            if (_root.IsVisible) _root.UpdateLayout();
        }
    }

    /// <summary>抽屉的边。整条都能点、能拖，看得见的只有正中一小截灰色短杠；鼠标移上来短杠变亮，弯成箭头，指向面板要滑去的那边。</summary>
    public sealed class EdgeStrip : Button
    {
        const double Mid = SideDrawer.Gap / 2, Half = 13, Bend = 2.5;   // 短杠在缝的正中
        readonly Path _bar = new Path { StrokeThickness = 3, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, Width = SideDrawer.Gap, Height = 2 * Half + 4, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        readonly PathFigure _line = new PathFigure { IsFilled = false }; readonly LineSegment _tip = new LineSegment(), _end = new LineSegment();
        bool _open = true, _lit;
        bool _pulled, _mute; double _downX, _lastX, _speed; int _lastAt;
        /// <summary>开始拖；离按下的地方多远；松手时的速度（像素 / 毫秒，往右为正）。</summary>
        public event Action Grab; public event Action<double> Pull, Released;

        public EdgeStrip()
        {
            Style = (Style)Application.Current.Resources["EdgeStrip"]; Focusable = false; Background = Kit.B("Bg");
            _line.Segments.Add(_tip); _line.Segments.Add(_end); var g = new PathGeometry(); g.Figures.Add(_line); _bar.Data = g; Content = _bar;
            Look(false);
        }
        public void Point(bool open)
        {
            _open = open; Shape();
            AutomationProperties.SetName(this, open ? "收起右侧" : "展开右侧");
        }
        void Look(bool on) { _lit = on; _bar.Stroke = Kit.B(on ? "Fg" : "Muted"); _bar.Opacity = on ? 0.8 : 0.5; Shape(); }
        /// <summary>平时是直的，鼠标在上面时弯成箭头。</summary>
        void Shape()
        {
            double b = !_lit ? 0 : _open ? Bend : -Bend, y = 2; Point A(double x, double at) => new Point(Mid + x, y + at);
            void To(Animatable o, DependencyProperty q, Point v) { if (SideDrawer.Still) { o.BeginAnimation(q, null); o.SetValue(q, v); } else o.BeginAnimation(q, new PointAnimation(v, new Duration(TimeSpan.FromMilliseconds(120)))); }
            To(_line, PathFigure.StartPointProperty, A(-b, 0)); To(_tip, LineSegment.PointProperty, A(b, Half)); To(_end, LineSegment.PointProperty, A(-b, 2 * Half));
        }
        /// <summary>鼠标在不在上面的样子（截图用）。</summary>
        internal void Lit(bool on) => Look(on);

        protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); Look(true); }
        protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); if (IsMouseCaptured) return; Look(false); }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { Press(e.GetPosition((IInputElement)Parent).X, e.Timestamp); base.OnMouseLeftButtonDown(e); }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) Move(e.GetPosition((IInputElement)Parent).X, e.Timestamp);
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            // 拖过了就不再算一次点击；先记下来，放开鼠标时 WPF 会先收走捕获
            bool was = _pulled; _pulled = false; _mute = was; base.OnMouseLeftButtonUp(e); _mute = false; _pulled = was; Release(e.Timestamp);
            if (!IsMouseOver) Look(false);
        }
        protected override void OnLostMouseCapture(MouseEventArgs e) { base.OnLostMouseCapture(e); if (_pulled) { _pulled = false; Released?.Invoke(0); } if (!IsMouseOver) Look(false); }

        internal void Press(double x, int at) { _downX = _lastX = x; _lastAt = at; _pulled = false; _speed = 0; }
        internal void Move(double x, int at)
        {
            if (!_pulled) { if (Math.Abs(x - _downX) < 4) return; _pulled = true; Grab?.Invoke(); }
            int ms = at - _lastAt; if (ms > 0) { _speed = _speed * 0.4 + (x - _lastX) / ms * 0.6; _lastX = x; _lastAt = at; }
            Pull?.Invoke(x - _downX);
        }
        /// <summary>松手。停住了再松：看停在哪，不看刚才的速度。</summary>
        internal void Release(int at) { if (!_pulled) return; _pulled = false; Released?.Invoke(at - _lastAt > 80 ? 0 : _speed); }
        protected override void OnClick() { if (!_mute) base.OnClick(); }
    }
}
