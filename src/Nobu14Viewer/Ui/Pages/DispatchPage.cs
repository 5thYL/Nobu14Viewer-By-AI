using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Ui.Pages
{
    // ============================== 调动明细 ==============================
    /// <summary>
    /// 调动明细（地图 → 待办 → 调动明细）：所有城的「计划 vs 实际」汇总成一张待办，照着在游戏里操作，F5 后处理完的自动消失。
    /// 只管实际部署的人（配队的当前 + 候补、散将）；目标阵容不在这里。正在移动的人按目的地判断，「实际所在」显示「所在→目的地」。
    /// </summary>
    public sealed class DispatchPage : PageBase
    {
        readonly Grid _root = Kit.Rows(Kit.Auto, Kit.Star);
        readonly StackPanel _pills = new StackPanel { Orientation = Orientation.Horizontal };
        public readonly Table Table;

        static readonly (ReconKind k, string title)[] Order =
        {
            (ReconKind.Conflict, "冲突：同一人被计划在两处 / 在多个当前阵容 / 既在当前阵容又是散将"),
            (ReconKind.Off, "需调动"),
            (ReconKind.Away, "在途：正在移动、返回或出阵，抵达后才能调动"),
            (ReconKind.Missing, "不可用：被俘、未元服、已不在本局，或归属其他势力"),
            (ReconKind.Moving, "调动中"),
            (ReconKind.Extra, "计划外（仅提示）：身在有计划的城，但不在该城计划内"),
            (ReconKind.Ok, "已到位"),
        };

        public DispatchPage(IShell shell) : base(shell)
        {
            Table = new Table(new List<Col>
            {
                new Col("name", "武将", 110, CellKind.Name, TextAlignment.Left),
                Rows.C("lead", "统率", 58, CellKind.Stat, num: true), Rows.C("valor", "武勇", 58, CellKind.Stat, num: true), Rows.C("intel", "智略", 58, CellKind.Stat, num: true), Rows.C("politics", "政治", 58, CellKind.Stat, num: true),
                new Col("growth", "成长类型", 120) { Shed = 1 }, new Col("tactic", "战法", 86),
                Rows.Home(98), new Col("plan", "计划城", 98, CellKind.Text, TextAlignment.Left),
                new Col("owner", "编制", 100, CellKind.Text, TextAlignment.Left),
                new Col("action", "命令", 100, CellKind.Action, TextAlignment.Left),
                new Col("status", "状态", 84, CellKind.Status),
                new Col("note", "说明", 240, CellKind.Muted, TextAlignment.Left) { Fill = true },
                new Col("op", "地图", 104, CellKind.Pick) { Sortable = false, Filterable = false },
            }) { EmptyText = "没有待办：所有计划均与游戏一致\n（在「配队」页新建配队，在「部署」页将配队和散将部署到城，此处即显示核对结果）" };
            Table.Activated += r => { if (r.Tag is ReconItem it && it.O != null) Shell.ShowOfficer(it.O); };
            Table.PickClicked += r => { if (r.Tag is ReconItem it) Shell.ShowOnMap(it.Plan ?? St.CastleOfOfficer(it.O)); };   // 要去的那座；没有计划城的看他现在在哪
            Table.Status += Shell.Status; Table.HeadTools(_pills);
            _root.Children.Add(Table.At(1));
        }

        public override FrameworkElement View => _root;
        public override IEnumerable<Table> Tables { get { yield return Table; } }
        public override void FocusMain() => Table.FocusSelectedOrList();

        public override void Render(PageState s)
        {
            var r = St.Reconcile();
            var rows = new List<Row>();
            foreach (var (k, title) in Order)
            {
                var items = r.Items.Where(i => i.Kind == k).OrderBy(i => i.Plan?.Name ?? "").ThenBy(i => i.Name).ToList();
                if (items.Count == 0) continue;
                rows.Add(Row.Sec("h" + (int)k, $"{title}（{items.Count}）"));
                rows.AddRange(items.Select(i => new Row
                {
                    Id = (int)k + ":" + i.Idx + ":" + (i.Squad?.Id ?? "") + ":" + (i.Plan?.Idx ?? -1), Tag = i,
                    G = i.O == null ? null : Rows.Grows(i.O, 14, 1),
                    T = new[] { i.Name }.Concat(Enumerable.Range(0, 4).Select(k => i.O?.Shown(k).ToString() ?? "")).Concat(new[] { i.O?.GrowthName ?? "—", i.O?.TacticName ?? "—", i.O == null ? "—" : St.CastleOfOfficer(i.O)?.Name ?? i.O.CastleText, i.Plan?.Name ?? "—", i.OwnerText, i.O?.ActionText ?? "—", i.StatusText, PlanKit.ShortNote(i, "计划城"), (i.Plan ?? St.CastleOfOfficer(i.O)) == null ? "" : "查看地图" }).ToArray(),
                }));
            }
            Table.SetRows(rows);
            _pills.Children.Clear();
            foreach (var (k, _) in Order)
            {
                int n = r.Count(k);
                if (n == 0 || k == ReconKind.Ok || k == ReconKind.Moving || k == ReconKind.Extra) continue;   // 只写没到位的几种；其余没有事要做，段标题里有人数，不占表头
                var pill = Kit.Pill($"{ReconItem.KindText(k)} {n}");
                pill.Margin = new Thickness(0, 0, 6, 0);
                _pills.Children.Add(pill);
            }
        }
    }
}
