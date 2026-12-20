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
    /// <summary>深色的标准模态对话框：系统标题栏（深色）、居中于主窗、Enter=确定、Esc=取消。</summary>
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
            OkBtn.Click += (s, e) => { if (Accept()) DialogResult = true; };
            foot.Children.Add(OkBtn);
            foot.Children.Add(CancelBtn);
            DockPanel.SetDock(foot, Dock.Bottom);
            root.Children.Add(foot);
            root.Children.Add(Body);
            Content = root;
        }

        protected virtual bool Accept() => true;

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
            discard.Click += (s, e) => { Result = Choice.Discard; DialogResult = true; };
            foot.Children.Insert(1, discard);
            Loaded += (s, e) => OkBtn.Focus();
            System.Media.SystemSounds.Question.Play();
        }

        protected override bool Accept() { Result = Choice.Save; return true; }
    }
}
