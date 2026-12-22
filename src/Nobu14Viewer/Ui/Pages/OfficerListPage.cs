using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Ui.Pages
{
    // ============================== 武将列表 ==============================
    /// <summary>武将：左 列表（边打边找、按标记 / 编队 / 闲忙筛）· 右 武将面板，点谁看谁。</summary>
    public sealed class OfficerListPage : PageBase
    {
        readonly Grid _root = Kit.Cols(Kit.Star, Kit.Px(14), Kit.Px(400));
        readonly TextBlock _count;
        readonly StackPanel _bar;
        public readonly Table Table;
        public readonly OfficerPanel Panel;
        /// <summary>筛选：已标记 / 没编队 / 没命令 / 也看没登场的。</summary>
        public readonly Parts.Chip Marked, Free, Idle, Absent;
        public readonly TextBox Search;
        readonly int _squad;
        public override FrameworkElement HeadBar => _count;
        public override FrameworkElement Actions => _bar;

        public OfficerListPage(IShell shell) : base(shell)
        {
            // 登场 / 势力 平时每行都一样：只在看得到区别的时候才显示（带没登场的 / 看全部势力）
            var cols = Rows.ListCols(St);
            foreach (var x in cols)
                switch (x.Key)
                {
                    case "name": x.Width = 114; break;
                    case "growth": x.Width = 112; break;
                    case "tactic": x.Width = 90; break;
                    case "service": x.Width = 64; break;
                    case "corps": x.Width = 88; break;
                    case "castle": x.Width = 92; x.Fill = false; break;
                    case "dest": x.Width = 92; break;
                    case "action": x.Width = 116; break;
                    case "mark": x.Width = 58; break;
                    default: x.Width = 70; break;
                }
            _squad = cols.Count - 1;
            cols.Insert(_squad, new Col("squad", "编制", 120, CellKind.Muted, TextAlignment.Left) { Fill = true });
            Table = new Table(cols) { EmptyText = "没有符合的武将" };
            _count = PageKit.Count(Table, "人");
            Panel = new OfficerPanel(shell);
            Table.Activated += r => { if (r.Tag is Officer o) Shell.ShowOfficer(o); };
            Table.SelectionChanged += r => { if (r?.Tag is Officer o) Panel.Show(o); };
            Table.MarkClicked += r => { if (r.Tag is Officer o) { Shell.ToggleMark(o); Panel.Refresh(); } };
            Table.Status += Shell.Status;
            Marked = new Parts.Chip("已标记", _ => Render(null));
            Free = new Parts.Chip("没编队", _ => Render(null));
            Idle = new Parts.Chip("没命令", _ => Render(null));
            Absent = new Parts.Chip("也看没登场的", _ => Render(null));
            Search = Parts.Search("名字 / 战法 / 成长 / 城 / 专长", 220, _ => { if (St.Source != null) Render(null); });
            _bar = Kit.Row(8, Marked, Free, Idle, Absent, Search);
            _root.Children.Add(Table.At(0, 0));
            _root.Children.Add(Panel.At(0, 2));
            Parts.FoldSide(_root, Panel, 1420);
        }

        public override FrameworkElement View => _root;
        public override IEnumerable<Table> Tables { get { yield return Table; } }
        public override void FocusMain() => Table.FocusSelectedOrList();

        public override void Render(PageState s)
        {
            var q = Search.Text.Trim();
            HashSet<int> busy = null;
            if (Free.On) { busy = St.InAnySquad(); foreach (var p in St.Plan.Values) busy.UnionWith(p.Loose); }
            var list = St.CorpsMembers().Where(o => (Absent.On || o.DebutText == "是") && (!Marked.On || St.Marked.Contains(o.Idx)) && (busy == null || !busy.Contains(o.Idx))
                && (!Idle.On || o.Action.Length == 0) && PageKit.Match(St, o, q, skills: true))
                .OrderByDescending(o => o.Shown(0) + o.Shown(1) + o.Shown(2) + o.Shown(3)).ToList();   // 默认四维合计高的在前（内存里的存放顺序没有意义）
            Table.ShowCol("service", Absent.On);
            Table.ShowCol("corps", St.CurCorps == null);
            Table.SetRows(list.Select(o =>
            {
                var r = Rows.Officer(St, o, o.Addr.ToString(), true);
                var t = r.T.ToList();
                t.Insert(_squad, St.PlanText(o));
                r.T = t.ToArray();
                r.G = Rows.Grows(o, r.T.Length, 1);
                return r;
            }));
            if (Table.Selected == null && Table.Shown.Count > 0) Table.Select(Table.Shown[0].Id, scroll: false);
            Panel.Refresh();
        }
    }

    // ============================== 战法 ==============================
    /// <summary>战法：左 全部战法 · 右 本势力谁会。</summary>
    public sealed class TacticListPage : PageBase
    {
        readonly Grid _root = Kit.Cols(Kit.Star, Kit.Px(14), Kit.Px(540));
        readonly TextBlock _count, _title = Kit.Txt("", 20, "Fg", true, true), _desc = Kit.Txt("", 13, "Muted").Wrap();
        readonly StackPanel _bar;
        public readonly Table Table, Members;
        string _q = "", _sel;
        readonly Parts.Chip _trait;
        public override FrameworkElement HeadBar => _count;
        public override FrameworkElement Actions => _bar;

        public TacticListPage(IShell shell) : base(shell)
        {
            Table = new Table(new List<Col>
            {
                Rows.C("name", "战法", 120, CellKind.Name, TextAlignment.Left), Rows.C("sys", "系统", 70), Rows.C("cost", "采配", 70, num: true),
                Rows.C("n", "本势力", 74, num: true), new Col("eff", "效果", 400, CellKind.Cond, TextAlignment.Left) { Fill = true },
            }) { EmptyText = "没有符合的战法" };
            _count = PageKit.Count(Table, "种");
            Table.Status += Shell.Status;
            Table.SelectionChanged += r => { if (r?.Tag is string n && n != _sel) { _sel = n; Right(); } };
            Members = new Table(new List<Col>
            {
                Rows.C("name", "武将", 100, CellKind.Trainee, TextAlignment.Left),
                Rows.C("lead", "统率", 58, CellKind.Stat, num: true), Rows.C("valor", "武勇", 58, CellKind.Stat, num: true),
                Rows.C("intel", "智略", 58, CellKind.Stat, num: true), Rows.C("politics", "政治", 58, CellKind.Stat, num: true),
                new Col("plan", "编制", 100, CellKind.Muted, TextAlignment.Left) { Fill = true }, Rows.C("mark", "标记", 54, CellKind.Mark),
            }) { EmptyText = "本势力没有人会这个战法" };
            Members.Activated += r => { if (r.Tag is Officer o) Shell.ShowOfficer(o); };
            Members.MarkClicked += r => { if (r.Tag is Officer o) Shell.ToggleMark(o); };
            _bar = PageKit.RefBar(shell, "alltactic", q => { _q = q; Render(null); });
            _trait = new Parts.Chip("也看特性战法", _ => Render(null));   // 特性 = 专长在合战里自动触发的，不是谁「会」的战法
            _trait.Margin = new Thickness(0, 0, 10, 0);
            _bar.Children.Insert(0, _trait);
            var right = Kit.Rows(Kit.Auto, Kit.Star);
            right.Children.Add(new StackPanel { Children = { _title, _desc }, Margin = new Thickness(2, 0, 0, 12) }.At(0));
            right.Children.Add(Members.At(1));
            _root.Children.Add(Table.At(0, 0));
            _root.Children.Add(right.At(0, 2));
        }

        public override FrameworkElement View => _root;
        public override IEnumerable<Table> Tables { get { yield return Table; yield return Members; } }
        public override void FocusMain() => Table.FocusSelectedOrList();
        /// <summary>从别处点战法名过来：选中它。</summary>
        public void Focus(string name) { _sel = name; if (St.S.TacticRow(name).sys == "特性") _trait.Set(true); }

        public override void Render(PageState s)
        {
            var n = St.CorpsMembers().GroupBy(o => o.TacticName).ToDictionary(g => g.Key, g => g.Count());
            Table.SetRows(St.S.TacticById.Values.Distinct().Select(x => (x, r: St.S.TacticRow(x))).Where(x => (_trait.On || x.r.sys != "特性") && PageKit.Hit(_q, x.x, x.r.sys, x.r.effect)).Select(x => new Row
            {
                Id = "t" + x.x, Tag = x.x, T = new[] { x.x, x.r.sys, x.r.cost, n.TryGetValue(x.x, out var k) ? k.ToString() : "0", x.r.effect },
            }));
            if (_sel == null || !Table.Shown.Any(r => (string)r.Tag == _sel)) _sel = Table.Shown.FirstOrDefault()?.Tag as string;
            if (_sel != null) Table.Select("t" + _sel);
            Right();
        }

        void Right()
        {
            _title.Text = _sel ?? "";
            _desc.Text = _sel == null ? "" : St.S.TacticFullText(_sel);
            Members.SetRows(St.CorpsMembers().Where(o => o.TacticName == _sel).OrderByDescending(o => o.Shown(0) + o.Shown(1) + o.Shown(2)).Select(o =>
            {
                bool m = St.Marked.Contains(o.Idx);
                var r = new Row { Id = "o" + o.Idx, Tag = o, HasMark = true, Marked = m,
                    T = new[] { o.Name, o.Shown(0).ToString(), o.Shown(1).ToString(), o.Shown(2).ToString(), o.Shown(3).ToString(), St.PlanText(o, true), m ? Marks.On : Marks.Off } };
                r.G = Rows.Grows(o, r.T.Length, 1);
                TeamPage.Train(St, r, o);
                return r;
            }));
        }
    }
}
