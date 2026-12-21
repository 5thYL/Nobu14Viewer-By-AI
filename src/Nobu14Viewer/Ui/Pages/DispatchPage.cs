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
    // ============================== 调度 ==============================
    /// <summary>
    /// 调度：所有城的「计划 vs 实际」汇总成一张待办，照着在游戏里操作，F5 后处理完的自动消失。
    /// 只管实际部署的人（配队的当前 + 候补、散将）；目标阵容不在这里。正在移动的人按目的地判断，「实际所在」显示「所在→目的地」。
    /// </summary>
    public sealed class DispatchPage : PageBase
    {
        readonly Grid _root = Kit.Rows(Kit.Auto, Kit.Star);
        readonly TextBlock _count = PageKit.Count();
        readonly StackPanel _pills = new StackPanel { Orientation = Orientation.Horizontal };
        public readonly Table Table;

        static readonly (ReconKind k, string title)[] Order =
        {
            (ReconKind.Conflict, "冲突：同一人被计划在两处 / 在多个当前 / 既在当前又是散将"),
            (ReconKind.Off, "需调动"),
            (ReconKind.Missing, "失踪：不在本势力 / 未登场"),
            (ReconKind.Moving, "调动中"),
            (ReconKind.Extra, "计划外（只是提示）：在计划过的城里、但不在计划里"),
            (ReconKind.Ok, "已就位"),
        };

        readonly StackPanel _bar;
        public override FrameworkElement HeadBar => _bar;

        public DispatchPage(IShell shell) : base(shell)
        {
            _bar = PageKit.Bar(_count, _pills);
            Table = new Table(new List<Col>
            {
                new Col("name", "武将", 110, CellKind.Name, TextAlignment.Left),
                new Col("tactic", "战法", 96),
                new Col("status", "状态", 84, CellKind.Status),
                new Col("owner", "所属", 110, CellKind.Text, TextAlignment.Left),
                new Col("plan", "计划城", 110, CellKind.Text, TextAlignment.Left),
                new Col("actual", "所在", 110, CellKind.Text, TextAlignment.Left),   // 只写城名，目的地看命令列
                new Col("action", "当前命令", 120, CellKind.Action, TextAlignment.Left),
                new Col("note", "说明", 240, CellKind.Muted, TextAlignment.Left) { Fill = true },
            }) { EmptyText = "没有待办：所有计划都和游戏一致\n（在「配队」建配队、在「部署」把配队和散将挂到城上，这里就会出现对账结果）" };
            Table.Activated += r => { if (r.Tag is ReconItem it && it.O != null) Shell.ShowOfficer(it.O); };
            Table.Status += Shell.Status;
            _root.Children.Add(Table.At(1));
        }

        public override FrameworkElement View => _root;
        public override string Hint => "照着清单在游戏里调动，回来按 F5，处理完的会自动消失 · 双击看武将详情";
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
                    T = new[] { i.Name, i.O?.TacticName ?? "—", i.StatusText, i.OwnerText, i.Plan?.Name ?? "—", i.O == null ? "—" : St.CastleOfOfficer(i.O)?.Name ?? i.O.CastleText, i.O?.ActionText ?? "—", PlanKit.ShortNote(i, "计划城") },
                }));
            }
            Table.SetRows(rows);
            _count.Text = r.Issues > 0 ? $"{r.Issues} 条要处理" : "全部一致";
            _pills.Children.Clear();
            foreach (var (k, _) in Order)
            {
                int n = r.Count(k);
                if (n == 0) continue;
                var pill = Kit.Pill($"{ReconItem.KindText(k)} {n}");
                pill.Margin = new Thickness(0, 0, 6, 0);
                _pills.Children.Add(pill);
            }
        }
    }
}
