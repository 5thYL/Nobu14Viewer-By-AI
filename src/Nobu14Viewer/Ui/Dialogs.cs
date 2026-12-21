using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;
using Nobu14Viewer.Infra;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 深色的标准对话框：系统标题栏（深色）、居中于主窗、Enter=确定、Esc=取消。
    /// 「轻模态」：ShowDialog 和模态一样会等结果，但主窗口不被禁用——在主窗口里点任何地方（或切回主窗口）= 取消并关闭，
    /// 那一下点击不会落到主窗口上（免得误操作）。用 Finish(true/false) 结束，不要直接设 DialogResult。
    /// </summary>
    public class DarkDialog : Window
    {
        protected readonly StackPanel Body = new StackPanel { Margin = new Thickness(20, 16, 20, 18) };
        protected readonly Button OkBtn, CancelBtn;

        public DarkDialog(Window owner, string title, string okText = "确定")
        {
            Owner = owner;
            Title = title;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            Background = (Brush)Application.Current.Resources["Bg"];
            Foreground = (Brush)Application.Current.Resources["Fg"];
            FontFamily = (FontFamily)Application.Current.Resources["UiFont"];
            FontSize = 14;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            SourceInitialized += (s, e) => Native.UseDarkTitleBar(new WindowInteropHelper(this).Handle);

            var root = new DockPanel();
            var foot = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(20, 0, 20, 18) };
            OkBtn = new Button { Content = okText, IsDefault = true, Style = (Style)Application.Current.Resources["Btn.Primary"], MinWidth = 84 };
            CancelBtn = new Button { Content = "取消", IsCancel = true, MinWidth = 84, Margin = new Thickness(8, 0, 0, 0) };
            OkBtn.Click += (s, e) => { if (Accept()) Finish(true); };
            CancelBtn.Click += (s, e) => Finish(false);
            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; Finish(false); } };
            foot.Children.Add(OkBtn);
            foot.Children.Add(CancelBtn);
            DockPanel.SetDock(foot, Dock.Bottom);
            root.Children.Add(foot);
            root.Children.Add(Body);
            Content = root;
        }

        protected virtual bool Accept() => true;

        bool? _result;
        bool _done;

        /// <summary>结束对话框：ok = 确定（ShowDialog 返回 true），否则取消。</summary>
        protected void Finish(bool ok)
        {
            if (_done) return;
            _done = true;
            _result = ok;
            Close();
        }

        /// <summary>
        /// 点标题栏 × / Alt+F4 是系统直接关窗、不经过 Finish：这里也记为已结束。
        /// 否则关窗过程中主窗口被重新激活，「点主窗口 = 取消」会在窗口正在关闭时再调一次 Close，WPF 直接抛异常。
        /// </summary>
        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            bool was = _done;
            _done = true;              // 先记上：Closing 事件里主窗口可能已经被激活
            base.OnClosing(e);
            if (e.Cancel) _done = was;
        }

        /// <summary>等用户结束；期间点主窗口 = 取消。没有主窗口时退回系统模态。</summary>
        public new bool? ShowDialog()
        {
            var owner = Owner;
            if (owner == null || !owner.IsVisible) return base.ShowDialog();
            var frame = new System.Windows.Threading.DispatcherFrame();
            MouseButtonEventHandler click = (s, e) => { e.Handled = true; Finish(false); };
            EventHandler activated = (s, e) => Finish(false);
            owner.PreviewMouseDown += click;
            Closing += (s, e) => { if (!e.Cancel) { owner.PreviewMouseDown -= click; owner.Activated -= activated; } };
            Closed += (s, e) => frame.Continue = false;
            Show();
            owner.Activated += activated;   // Show 之后再挂：Show 本身会先让主窗口失去激活
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            owner.PreviewMouseDown -= click;
            owner.Activated -= activated;
            owner.Activate();
            return _result == true;
        }

        protected static TextBlock Label(string text, bool gold = false) => new TextBlock
        {
            Text = text,
            Foreground = (Brush)Application.Current.Resources[gold ? "Gold" : "Muted"],
            FontSize = gold ? 15 : 13,
            FontWeight = gold ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        };
    }

    public sealed class RenameDialog : DarkDialog
    {
        readonly TextBox _box = new TextBox { Width = 320, FontFamily = (FontFamily)Application.Current.Resources["GameFont"], FontSize = 15 };
        public string Value => _box.Text.Trim();

        public RenameDialog(Window owner, string current) : base(owner, "修改配队名称")
        {
            Body.Children.Add(Label("配队名称", true));
            _box.Text = current;
            System.Windows.Automation.AutomationProperties.SetName(_box, "配队名称");
            Body.Children.Add(_box);
            Loaded += (s, e) => { _box.Focus(); _box.SelectAll(); };
        }
    }

    /// <summary>关闭时的「保存修改」对话框（Windows 惯例：保存 / 不保存 / 取消；Enter = 保存，Esc = 取消，Alt+N = 不保存）。</summary>
    public sealed class SaveChangesDialog : DarkDialog
    {
        public enum Choice { Save, Discard, Cancel }
        public Choice Result { get; private set; } = Choice.Cancel;

        public SaveChangesDialog(Window owner, string what, string detail) : base(owner, "Nobu14Viewer-By-AI", "保存(_S)")
        {
            var msg = Label($"要保存对{what}的修改吗？", true);
            msg.FontSize = 16;
            Body.Children.Add(msg);
            var d = Label(detail);
            d.MaxWidth = 380;
            Body.Children.Add(d);
            Body.MinWidth = 380;
            var foot = (StackPanel)OkBtn.Parent;
            var discard = new Button { Content = "不保存(_N)", MinWidth = 84, Margin = new Thickness(8, 0, 0, 0) };
            discard.Click += (s, e) => { Result = Choice.Discard; Finish(true); };
            foot.Children.Insert(1, discard);
            Loaded += (s, e) => OkBtn.Focus();
            System.Media.SystemSounds.Question.Play();
        }

        protected override bool Accept() { Result = Choice.Save; return true; }
    }
}
