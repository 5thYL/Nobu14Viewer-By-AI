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
    /// 部署页「已标记武将」面板：武将 + 所属配队两列。
    /// 所属配队优先显示当前 / 候补所在的配队（金 = 当前，蓝 = 候补），没有再显示目标配队（灰）；
    /// 默认排序 没配队 → 只在目标 → 当前 / 候补；已部署（在计划里）的整行变暗（同配队页规格）；
    /// 培养目标已练成 = 绿色；选中一行时状态栏显示他的培养目标；重排后保持滚动位置；「－」剔除标记（立即保存）。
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

            Table = new Table(new List<Col>
            {
                new Col("name", "武将", 86, CellKind.Trainee, TextAlignment.Left) { Fill = true },
                new Col("squad", "配队", 74, CellKind.Squad, TextAlignment.Left),
            }) { KeepScroll = true, EmptyText = "还没有标记武将\n在武将列表点「标记」" };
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
            _count.ToolTip = "绿色 = 培养目标已练成 · 变暗 = 已在部署计划里\n所属配队：金 = 当前，蓝 = 候补，灰 = 只在目标";

            View.Children.Add(head.At(0));
            View.Children.Add(Table.At(1));
            if (import == null)
            {
                var legend = new TextBlock { FontSize = 12, Margin = new Thickness(2, 6, 0, 0), Foreground = Kit.B("Dim") };
                legend.Inlines.Add(new System.Windows.Documents.Run("配队色："));
                legend.Inlines.Add(new System.Windows.Documents.Run("当前") { Foreground = new SolidColorBrush(Color.FromRgb(0xE6, 0xC0, 0x5C)) });
                legend.Inlines.Add(new System.Windows.Documents.Run(" · "));
                legend.Inlines.Add(new System.Windows.Documents.Run("候补") { Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xBF, 0xD0)) });
                legend.Inlines.Add(new System.Windows.Documents.Run(" · 目标") { Foreground = new SolidColorBrush(Color.FromRgb(0x8E, 0x8B, 0x84)) });
                legend.ToolTip = "所属配队的颜色：金 = 当前，蓝 = 候补，灰 = 只在目标\n整行变暗 = 已在部署计划里";
                View.Children.Add(legend.At(2));
            }
            else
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
            var rows = new List<(int key, Row row)>();
            foreach (var idx in st.Marked)
                if (st.ByIdx.TryGetValue(idx, out var o))
                {
                    var (name, kind) = SquadOf(st, idx);
                    int key = kind == null ? 0 : kind == "target" ? 1 : 2;   // 没配队 → 只在目标 → 当前 / 候补
                    var row = new Row
                    {
                        Id = "m" + idx, Tag = o, T = new[] { o.Name, name }, K = new[] { null, kind },
                        Style = RowStyle(inSet.Contains(idx), st.GoalOf(o)?.Ok == true),
                    };
                    TeamPage.Train(st, row, o);
                    rows.Add((key, row));
                }
            var ordered = rows.OrderBy(x => x.key).ThenBy(x => x.row.Style != null && x.row.Style.StartsWith("dim") ? 1 : 0)
                .ThenBy(x => ((Officer)x.row.Tag).Idx).Select(x => x.row).ToList();
            Table.SetRows(ordered);
            _count.Text = ordered.Count + " 人";
        }

        /// <summary>两个维度叠加：变暗 = 已在部署计划里；绿色 = 培养目标已练成。样式见 Theme.xaml（与配队页同一套 dim / dim-done）。</summary>
        public static string RowStyle(bool used, bool trained) => used ? (trained ? "dim-done" : "dim") : (trained ? "done" : null);

        /// <summary>所属配队：先找当前、再找候补（kind = current / bench），都没有再找目标（target）；没有配队 = ("", null)。</summary>
        public static (string name, string kind) SquadOf(Store st, int idx)
        {
            var q = st.Squads.FirstOrDefault(s => s.Current.Contains(idx));
            if (q != null) return (q.Name, "current");
            q = st.Squads.FirstOrDefault(s => s.Bench.Contains(idx));
            if (q != null) return (q.Name, "bench");
            q = st.Squads.FirstOrDefault(s => s.Target.Contains(idx));
            return q != null ? (q.Name, "target") : ("", null);
        }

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
