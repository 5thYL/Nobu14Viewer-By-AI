using System.Windows;
using System.Windows.Controls;
using Nobu14Viewer.Core;
using Nobu14Viewer.Ui.Pages;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 配队 / 部署页右下角：状态 + 重置 + 保存。改动仍是每次自动存盘；「保存」核对文件并记下这一点，「重置」回到那一点（Store.SavePoint / ResetToPoint）。
    /// 放在右侧武将面板底下，不占表格的高度；窗口窄、面板收起时移到中间那栏的底下。
    /// </summary>
    public sealed class SaveBar : DockPanel
    {
        readonly IShell _sh;
        readonly TextView _state = Kit.Txt("", 13, "Muted");
        public readonly Button Save, Reset;
        public string StateText => _state.Text;

        public SaveBar(IShell sh)
        {
            _sh = sh; LastChildFill = true; Margin = new Thickness(0, 10, 0, 0);
            Save = Kit.Btn("保存", () => Acts.Save(_sh), "Btn.Primary"); Reset = Kit.Btn("重置", () => Acts.Reset(_sh), "Btn.Small");
            foreach (var b in new[] { Save, Reset }) { b.Height = 32; b.MinWidth = 60; b.FontSize = 14; b.Margin = new Thickness(8, 0, 0, 0); SetDock(b, System.Windows.Controls.Dock.Right); ToolTipService.SetShowOnDisabled(b, true); Children.Add(b); }
            _state.VerticalAlignment = VerticalAlignment.Center; _state.TextTrimming = TextTrimming.CharacterEllipsis; _state.TextAlignment = TextAlignment.Right; _state.Margin = new Thickness(0, 0, 4, 0);
            Children.Add(_state);
        }

        /// <summary>把右侧面板和这一条放进最右一栏；面板收起时这一条挪到中间那栏的第 row 行。</summary>
        public void Dock(Grid root, FrameworkElement panel, Grid mid, int row, double need, int col = 4)
        {
            var side = Kit.Rows(Kit.Star, Kit.Auto);
            side.Children.Add(panel.At(0)); side.Children.Add(this.At(1));
            root.Children.Add(side.At(0, col));
            Parts.FoldSide(root, side, need, shown =>
            {
                ((Panel)Parent).Children.Remove(this);
                if (shown) side.Children.Add(this.At(1)); else mid.Children.Add(this.At(row));
            });
        }

        internal static string PointText(Store st) => $" {When(st.PointAt)} {(st.PointSaved ? "保存时" : "打开程序时")}";
        static string When(System.DateTime t) => t.ToString(t.Date == System.DateTime.Today ? "HH:mm" : t.Year == System.DateTime.Today.Year ? "M 月 d 日 HH:mm" : "yyyy 年 M 月 d 日 HH:mm");
        internal static string DiffText(int q, int c) => (q > 0 ? $"{q} 个配队" : "") + (q > 0 && c > 0 ? "、" : "") + (c > 0 ? $"{c} 座城的部署" : "");

        public void Refresh()
        {
            var st = _sh.Store; var (q, c) = st.SincePoint(); bool moved = q + c > 0, bad = st.PlanUnsaved;
            _state.Text = bad ? "保存失败" : moved ? "已自动存盘" : st.PointSaved && st.PointAt.Date == System.DateTime.Today ? $"已保存 {When(st.PointAt)}" : "已保存";
            _state.ToolTip = bad ? "没有写进存档文件，点「保存」再试一次" : moved ? "有改动，已自动存盘；点「保存」记下这一点" : null;
            _state.Foreground = Kit.B(bad ? "Alert" : moved ? "Fg" : "Muted");
            Reset.IsEnabled = moved;
            Reset.ToolTip = moved ? $"配队和部署回到{PointText(st)}的样子（{DiffText(q, c)}会变）。可撤销" : $"和{PointText(st)}一样，没有可重置的";
            Save.ToolTip = "核对存档文件，并记下现在的配队和部署，「重置」会回到这里，关掉程序再打开也一样（Ctrl+S）。不点也不会丢：每次改动都自动存盘";
        }
    }
}
