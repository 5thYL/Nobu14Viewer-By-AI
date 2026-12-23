using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 窗口内的模态层：盖住整个主窗口的深色遮罩 + 居中一张卡片。
    /// 进场要利落：先把卡片同步排好版（排版的时间不吃掉动画的开头几帧），动画期间卡片按位图缓存（BitmapCache），
    /// 每帧只是 GPU 缩放 / 淡入一张图，不重画里面几百个元素和阴影；遮罩 120 ms 淡入，卡片 160 ms 从 96% 放大、上移 12 px、淡入，
    /// 用很陡的减速曲线（ExponentialEase EaseOut），前几帧就到位，尾巴轻轻落定。动画完了去掉缓存，字回到清晰渲染。
    /// 退场 90 ms 淡出 + 缩到 98%（状态立即算关，点击穿过不到它）。
    /// 点遮罩 / Esc / 卡片里的关闭 = 关；开着时主窗口的快捷键不生效（MainWindow 的 PreviewKeyDown 拦掉），刷新 / 换页时自动关。
    /// </summary>
    public sealed class ModalHost : Grid
    {
        readonly Border _scrim;
        readonly Stage _slot; bool _keep;
        readonly ScaleTransform _scale = new ScaleTransform(1, 1);
        readonly TranslateTransform _move = new TranslateTransform(0, 0);
        Action _onClose;
        bool _open;
        int _gen;

        static readonly TimeSpan ScrimIn = TimeSpan.FromMilliseconds(120), CardIn = TimeSpan.FromMilliseconds(160), Out = TimeSpan.FromMilliseconds(90);
        static readonly IEasingFunction Snap = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5 };
        static readonly IEasingFunction Fall = new QuadraticEase { EasingMode = EasingMode.EaseIn };

        /// <summary>测试 / 计时用：上次打开时同步排版花的毫秒数。</summary>
        public double LastLayoutMs { get; private set; }

        public ModalHost()
        {
            Visibility = Visibility.Collapsed;
            Focusable = true;
            _scrim = new Border { Background = new SolidColorBrush(Color.FromArgb(0xC0, 0x07, 0x07, 0x0A)) };
            _scrim.MouseLeftButtonDown += (s, e) => { e.Handled = true; Close(); };
            Children.Add(_scrim);
            _slot = new Stage
            {
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(28, 20, 28, 20),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new TransformGroup { Children = { _scale, _move } },
            };
            Children.Add(_slot);
        }

        /// <summary>卡片里要打字（搜索窗）：键盘不拦，只留 Esc 关闭。</summary>
        public bool Typing { get; private set; }
        public bool IsOpen => _open;
        public FrameworkElement Card => _open ? _slot.Now as FrameworkElement : null;

        /// <summary>打开（已经开着就换内容，不再播进场动画）。onClose 在关的时候调一次。keep = 关了也留在窗口里藏着，下次打开只换内容，不用重新装进来。</summary>
        public void Show(FrameworkElement card, Action onClose = null, bool typing = false, bool center = false, bool keep = false)
        {
            if (!_keep && _slot.Now != null && !ReferenceEquals(_slot.Now, card)) _slot.TakeOut(_slot.Now); _keep = keep;
            Typing = typing;
            bool was = _open;
            _open = true;
            _gen++;
            _onClose = onClose;
            _slot.Show(card);
            // 搜索窗钉在靠上的位置：结果多少只往下伸缩，输入框不跳
            _slot.VerticalAlignment = typing && !center ? VerticalAlignment.Top : VerticalAlignment.Center;
            _slot.Margin = typing && !center ? new Thickness(28, 84, 28, 20) : new Thickness(28, 20, 28, 20);
            IsHitTestVisible = true;
            Visibility = Visibility.Visible;
            Keyboard.Focus(this);
            if (was) { Settle(); return; }

            // 先把排版做完再开动画，计时从卡片能画出来的那一帧开始
            var sw = Stopwatch.StartNew();
            UpdateLayout();
            LastLayoutMs = sw.Elapsed.TotalMilliseconds;

            _slot.CacheMode = new BitmapCache { RenderAtScale = 1, SnapsToDevicePixels = true };
            _scrim.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, ScrimIn));
            _slot.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, CardIn) { EasingFunction = Snap });
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, 1, CardIn) { EasingFunction = Snap });
            var sy = new DoubleAnimation(0.96, 1, CardIn) { EasingFunction = Snap };
            int gen = _gen;
            sy.Completed += (s, e) => { if (gen == _gen) _slot.CacheMode = null; };
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, sy);
            _move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, CardIn) { EasingFunction = Snap });
        }

        /// <summary>停掉进行中的动画，直接到「开着」的样子（换内容、或退场途中又打开）。</summary>
        void Settle()
        {
            _scrim.BeginAnimation(OpacityProperty, null); _scrim.Opacity = 1;
            _slot.BeginAnimation(OpacityProperty, null); _slot.Opacity = 1;
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, null); _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _scale.ScaleX = _scale.ScaleY = 1;
            _move.BeginAnimation(TranslateTransform.YProperty, null); _move.Y = 0;
            _slot.CacheMode = null;
        }

        public void Close()
        {
            if (!_open) return;
            _open = false;
            int gen = ++_gen;
            IsHitTestVisible = false;
            var c = _onClose;
            _onClose = null;
            c?.Invoke();

            _slot.CacheMode = new BitmapCache { RenderAtScale = 1, SnapsToDevicePixels = true };
            var fade = new DoubleAnimation(0, Out) { EasingFunction = Fall };
            fade.Completed += (s, e) =>
            {
                if (gen != _gen) return;   // 退场途中又打开了
                Visibility = Visibility.Collapsed;
                if (_keep) _slot.Show(null); else _slot.TakeOut(_slot.Now);
                Settle();
            };
            _scrim.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Out));
            _slot.BeginAnimation(OpacityProperty, fade);
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.98, Out) { EasingFunction = Fall });
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.98, Out) { EasingFunction = Fall });
        }

        /// <summary>这个控件所在主窗口的模态层（不在主窗口里 = null）。</summary>
        public static ModalHost Of(DependencyObject d) => (Window.GetWindow(d) as MainWindow)?.Modal;
    }
}
