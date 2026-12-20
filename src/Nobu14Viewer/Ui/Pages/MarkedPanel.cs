using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Ui.Pages
{
    /// <summary>
    /// 「已标记武将」单列面板（配队 / 部署共用）：
    /// 已入队（或已部署）者排末尾、灰色删除线；培养目标已练成的名字是绿色（入队的是暗绿删除线，不占列）；
    /// 选中一行时状态栏显示他的培养目标；重排后保持滚动位置；「－」剔除标记（立即保存）。
    /// </summary>
    public sealed class MarkedPanel
    {
        public readonly Grid View = Kit.Rows(Kit.Auto, Kit.Star, Kit.Auto);
        public readonly Table Table;
        readonly TextBlock _count = Kit.Txt("", 13, "Gold");
        readonly IShell _shell;
        readonly Func<HashSet<int>> _inSet;

        public MarkedPanel(IShell shell, Func<HashSet<int>> inSet, Action<int> add, Action import, string importTip)
        {
            _shell = shell; _inSet = inSet;
            var head = Kit.Cols(Kit.Star, Kit.Auto);
            head.Children.Add(Kit.Row(8, Kit.H3("已标记武将"), _count).At(0, 0));
            head.Children.Add(Kit.IconBtn("－", Unmark, "剔除选中的标记（立即保存）").At(0, 1));
            head.Margin = new Thickness(0, 0, 0, 8);
            head.MinHeight = 30;

            Table = new Table(new List<Col> { new Col("name", "武将", 150, CellKind.Text, TextAlignment.Left) { Fill = true } })
            { KeepScroll = true, EmptyText = "还没有标记武将\n在武将列表点「标记」" };
            Table.Activated += r => { if (r.Tag is Officer o) add(o.Idx); };
            Table.Status += shell.Status;
            Table.SelectionChanged += r =>
            {
                if (r?.Tag is Officer o)
                {
                    var g = _shell.Store.GoalText(o);
                    _shell.Status(o.Name + "　培养：" + (g == "" ? "没有目标" : g));
                }
            };
            _count.ToolTip = "绿色 = 培养目标已练成\n删除线 = 已在阵容 / 计划里（暗绿删除线 = 入队且已练成）";

            View.Children.Add(head.At(0));
            View.Children.Add(Table.At(1));
            if (import != null)
            {
                var imp = Kit.Btn("导入配队…", import, null, importTip);
                imp.Margin = new Thickness(0, 8, 0, 0);
                imp.HorizontalAlignment = HorizontalAlignment.Stretch;
                View.Children.Add(imp.At(2));
            }
        }

        public void Refresh()
        {
            var st = _shell.Store;
            var inSet = _inSet();
            var order = st.Marked.Where(i => !inSet.Contains(i)).OrderBy(i => i)
                .Concat(st.Marked.Where(i => inSet.Contains(i)).OrderBy(i => i));
            var rows = new List<Row>();
            foreach (var idx in order)
                if (st.ByIdx.TryGetValue(idx, out var o))
                    rows.Add(new Row { Id = "m" + idx, Tag = o, T = new[] { o.Name }, Style = RowStyle(inSet.Contains(idx), st.GoalOf(o)?.Ok == true) });
            Table.SetRows(rows);
            _count.Text = rows.Count + " 人";
        }

        /// <summary>两个维度叠加：删除线 = 已在阵容 / 计划里；绿色 = 培养目标已练成（入队的是暗绿）。样式见 Theme.xaml CellText。</summary>
        public static string RowStyle(bool used, bool trained) => used ? (trained ? "strike-done" : "strike") : (trained ? "done" : null);

        void Unmark()
        {
            var r = Table.Selected;
            if (r == null) { _shell.Status("请先在「已标记武将」里选中要剔除的武将"); return; }
            int pos = Table.Shown.ToList().IndexOf(r);
            var o = (Officer)r.Tag;
            _shell.Store.Marked.Remove(o.Idx);
            _shell.Store.PersistMarks();
            _shell.MarksChanged();
            var rest = Table.Shown;
            if (rest.Count > 0)
            {
                var next = rest[Math.Min(pos, rest.Count - 1)];
                Table.Reveal(next.Id, focus: true);
            }
            _shell.Status("已剔除 1 个标记");
        }
    }

}
