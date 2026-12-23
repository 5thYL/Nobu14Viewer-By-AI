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
        readonly Grid _root = Kit.Cols(Kit.Star, Kit.Px(14), Kit.Px(290));   // 够放四个筛选按钮
        readonly StackPanel _bar;
        public readonly Table Table;
        public readonly OfficerPanel Panel;
        /// <summary>筛选：已标记 / 未编队 / 待命 / 含未登场。</summary>
        public readonly Parts.Chip Marked, Free, Idle, Absent;

        public OfficerListPage(IShell shell) : base(shell)
        {
            var cols = Rows.ListCols(St); foreach (var x in cols) if (x.Key == "name") x.Width = 114; else if (x.Kind == CellKind.Stat) x.Width = 70; else if (x.Key == "mark") x.Width = 58;
            Table = new Table(cols) { EmptyText = "没有符合的武将" };
            Table.CountIn("name");
            Panel = new OfficerPanel(shell);
            Table.Activated += r => { if (r.Tag is Officer o) Shell.ShowOfficer(o); };
            Table.SelectionChanged += r => { if (r?.Tag is Officer o) Panel.Show(o); };
            Table.MarkClicked += r => { if (r.Tag is Officer o) { Shell.ToggleMark(o); Panel.Refresh(); } };
            Table.Status += Shell.Status;
            Marked = Filter(new Parts.Chip("已标记", _ => Render(null)));
            Free = Filter(new Parts.Chip("未编队", _ => Render(null)));
            Idle = Filter(new Parts.Chip("待命", _ => Render(null)));
            Absent = Filter(new Parts.Chip("含未登场", _ => Render(null)));
            // 筛选放在右栏顶上，表格从最上面开始；窗口窄、右栏收起时放回表格上方。找人用顶栏搜索，按成长、战法、城筛用表头右键
            _bar = Kit.Row(8, Marked, Free, Idle, Absent); _bar.Margin = new Thickness(0, 0, 0, 10); _bar.HorizontalAlignment = HorizontalAlignment.Left;
            _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); _root.RowDefinitions.Add(new RowDefinition());
            _root.Children.Add(Table.At(0, 0)); Grid.SetRowSpan(Table, 2);
            _root.Children.Add(_bar.At(0, 2));
            _root.Children.Add(Panel.At(1, 2));
            Parts.FoldSide(_root, Panel, 1310);
            Panel.IsVisibleChanged += (s, e) => { bool wide = Panel.Visibility == Visibility.Visible; _bar.At(0, wide ? 2 : 0); Table.At(wide ? 0 : 1, 0); Grid.SetRowSpan(Table, wide ? 2 : 1); };
        }

        public override FrameworkElement View => _root;
        public override IEnumerable<Table> Tables { get { yield return Table; } }
        public override void FocusMain() => Table.FocusSelectedOrList();

        public override void Render(PageState s)
        {
            HashSet<int> busy = null;
            if (Free.On) { busy = St.InAnySquad(); foreach (var p in St.Plan.Values) busy.UnionWith(p.Loose); }
            var list = St.CorpsMembers().Where(o => (Absent.On || o.InPlay || o.Held) && (!Marked.On || St.Marked.Contains(o.Idx)) && (busy == null || !busy.Contains(o.Idx))
                && (!Idle.On || o.Free))
                .OrderByDescending(o => o.Shown(0) + o.Shown(1) + o.Shown(2) + o.Shown(3)).ToList();   // 默认四维合计高的在前（内存里的存放顺序没有意义）
            Table.SetRows(list.Select(o => Rows.Officer(St, o, o.Idx.ToString(), true))); Rows.Trim(Table);
            if (Table.Selected == null && Table.Shown.Count > 0) Table.Select(Table.Shown[0].Id, scroll: false);
            Panel.Refresh();
        }
    }

    // ============================== 战法 ==============================
    /// <summary>战法：左 全部战法 · 右 本势力谁会。</summary>
    public sealed class TacticListPage : PageBase
    {
        readonly Grid _root = Kit.Cols(Kit.Star, Kit.Px(14), Kit.Px(640));
        readonly TextView _title = Kit.Txt("", 20, "Fg", true, true), _desc = Kit.Txt("", 13, "Muted").Wrap();
        public readonly Table Table, Members;
        string _q = "", _sel;
        readonly Parts.Chip _trait;

        public TacticListPage(IShell shell) : base(shell)
        {
            Table = new Table(new List<Col>
            {
                Rows.C("name", "战法", 120, CellKind.Name, TextAlignment.Left), Rows.C("sys", "系统", 70), Rows.C("cost", "采配", 70, num: true),
                Rows.C("n", "本势力", 74, num: true), new Col("eff", "效果", 400, CellKind.Cond, TextAlignment.Left) { Fill = true },
            }) { EmptyText = "没有符合的战法" };
            Table.CountIn("name");
            Table.Status += Shell.Status;
            Table.SelectionChanged += r => { if (r?.Tag is string n && n != _sel) { _sel = n; Right(); } };
            Members = new Table(new List<Col>
            {
                Rows.C("name", "武将", 100, CellKind.Trainee, TextAlignment.Left),
                Rows.C("lead", "统率", 58, CellKind.Stat, num: true), Rows.C("valor", "武勇", 58, CellKind.Stat, num: true),
                Rows.C("intel", "智略", 58, CellKind.Stat, num: true), Rows.C("politics", "政治", 58, CellKind.Stat, num: true),
                Rows.Home(), Rows.Plan(150), Rows.C("mark", "标记", 54, CellKind.Mark),
            }) { EmptyText = "本势力无人掌握此战法" };
            Members.Activated += r => { if (r.Tag is Officer o) Shell.ShowOfficer(o); };
            Members.MarkClicked += r => { if (r.Tag is Officer o) Shell.ToggleMark(o); };
            _trait = Filter(new Parts.Chip("含特性战法", _ => Render(null)));   // 特性 = 专长在合战里自动触发的，不是谁「会」的战法
            _trait.Height = 26; Table.HeadTools(_trait, Filter(PageKit.RefBar("筛选：名字、效果", q => { _q = q; Render(null); })));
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
        public void Focus(string name) { _sel = name; Stale(); if (St.S.TacticRow(name).sys == "特性") _trait.Set(true); }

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
                    T = new[] { o.Name, o.Shown(0).ToString(), o.Shown(1).ToString(), o.Shown(2).ToString(), o.Shown(3).ToString(), o.CastleText, Rows.PlanCell(St, o), m ? Marks.On : Marks.Off } };
                r.G = Rows.Grows(o, r.T.Length, 1);
                TeamPage.Train(St, r, o);
                return r;
            }));
        }
    }
}
