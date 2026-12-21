using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 窗口内的模态层：盖住整个主窗口的深色遮罩 + 居中一张卡片（淡入、轻微放大进场）。
    /// 点遮罩 / Esc / 卡片里的关闭 = 关；开着时主窗口的快捷键不生效（MainWindow 的 PreviewKeyDown 拦掉），刷新 / 换页时自动关。
    /// </summary>
    public sealed class ModalHost : Grid
    {
        readonly Border _scrim;
        readonly ContentControl _slot;
        Action _onClose;

        public ModalHost()
        {
            Visibility = Visibility.Collapsed;
            Focusable = true;
            _scrim = new Border { Background = new SolidColorBrush(Color.FromArgb(0xC0, 0x07, 0x07, 0x0A)) };
            _scrim.MouseLeftButtonDown += (s, e) => { e.Handled = true; Close(); };
            Children.Add(_scrim);
            _slot = new ContentControl
            {
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(28, 22, 28, 22),
                RenderTransformOrigin = new Point(0.5, 0.5),
            };
            Children.Add(_slot);
        }

        public bool IsOpen => Visibility == Visibility.Visible;
        public FrameworkElement Card => _slot.Content as FrameworkElement;

        /// <summary>打开（已经开着就换内容，不再播进场动画）。onClose 在关的时候调一次。</summary>
        public void Show(FrameworkElement card, Action onClose = null)
        {
            bool was = IsOpen;
            _onClose = onClose;
            _slot.Content = card;
            Visibility = Visibility.Visible;
            Keyboard.Focus(this);
            if (was) return;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            _scrim.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
            _slot.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease });
            var st = new ScaleTransform(0.97, 0.97);
            var tt = new TranslateTransform(0, 10);
            _slot.RenderTransform = new TransformGroup { Children = { st, tt } };
            var d = TimeSpan.FromMilliseconds(200);
            st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.97, 1, d) { EasingFunction = ease });
            st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.97, 1, d) { EasingFunction = ease });
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, d) { EasingFunction = ease });
        }

        public void Close()
        {
            if (!IsOpen) return;
            Visibility = Visibility.Collapsed;
            _slot.Content = null;
            var c = _onClose;
            _onClose = null;
            c?.Invoke();
        }

        /// <summary>这个控件所在主窗口的模态层（不在主窗口里 = null）。</summary>
        public static ModalHost Of(DependencyObject d) => (Window.GetWindow(d) as MainWindow)?.Modal;
    }
}
