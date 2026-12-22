using System;
using System.Windows;
using System.Windows.Controls;
using Nobu14Viewer.Ui.Pages;

namespace Nobu14Viewer.Ui
{
    /// <summary>关窗口时配队 / 部署和上次保存不一样：保存、重置、下次继续，三选一。Esc 或点外面 = 不关了。</summary>
    public sealed class CloseCard : Border
    {
        public readonly Button Save, Reset, Later;

        public CloseCard(IShell sh, int squads, int castles, Action leave)
        {
            Width = 460; Background = Kit.B("PopBg"); BorderBrush = Kit.B("Line"); BorderThickness = new Thickness(1); CornerRadius = new CornerRadius(14); Padding = new Thickness(22, 20, 22, 18);
            var point = SaveBar.PointText(sh.Store).Trim();
            Save = Choice("保存", "记下现在的样子，以后「重置」回到这里", "Btn.Primary", () => { if (Acts.Save(sh)) leave(); else ModalHost.Of(this)?.Close(); });
            Reset = Choice("重置", $"退回 {point}的样子", "Btn.Small", () => { if (Acts.Reset(sh)) leave(); else ModalHost.Of(this)?.Close(); });
            Later = Choice("下次继续", "改动和撤销记录都留着，下次打开接着排", "Btn.Small", leave);
            var body = new StackPanel();
            body.Children.Add(Kit.Txt("关闭前，配队和部署要保存吗？", 18, "Fg", true));
            body.Children.Add(Kit.Txt($"和 {point}比，{SaveBar.DiffText(squads, castles)}不一样", 13.5, "Muted").Margin(0, 6, 0, 14));
            foreach (var b in new[] { Save, Reset, Later }) body.Children.Add(b);
            body.Children.Add(Kit.Txt("Esc = 不关了", 12.5, "Dim").Margin(0, 4, 0, 0));
            Child = body;
        }

        static Button Choice(string name, string what, string style, Action act)
        {
            var b = Kit.Btn("", act, style);
            b.Content = Kit.Row(0, new TextBlock { Text = name, FontSize = 15, FontWeight = FontWeights.SemiBold, Width = 88, VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = what, FontSize = 13.5, Opacity = 0.85, VerticalAlignment = VerticalAlignment.Center });
            ((FrameworkElement)b.Content).Width = 384;   // 按钮模板总是居中，定宽才能让三行对齐
            b.HorizontalAlignment = HorizontalAlignment.Stretch; b.Height = 44; b.Padding = new Thickness(16, 0, 12, 0); b.Margin = new Thickness(0, 0, 0, 8); b.Focusable = true;
            System.Windows.Automation.AutomationProperties.SetName(b, name);
            return b;
        }
    }
}
