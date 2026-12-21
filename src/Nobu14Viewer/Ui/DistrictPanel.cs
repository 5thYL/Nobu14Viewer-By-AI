using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 城池详情的「城下区块」：标题行（各类型几格、特产、现状 / 规划切换）+ 左边区块地图 + 右边每格一张卡片（5 列）。
    /// 鼠标停在地图或卡片上，两边同时高亮这一格和相连的格。
    /// 规划模式：每张卡片一个下拉框选设施（设施决定类型），实时算各格和全城规划后的上限（DevPlan）；可以一键自动规划。
    /// 规划只在这次运行里按城记住，不保存、不写游戏。
    /// </summary>
    public sealed class DistrictPanel : StackPanel
    {
        // 这次运行里记住的：每座城的规划、是否规划模式、自动规划的两个选项
        static readonly Dictionary<int, Dictionary<int, DevPlan.Pick>> Saved = new Dictionary<int, Dictionary<int, DevPlan.Pick>>();
        static bool _planMode, _lock = true, _cond;

        /// <summary>区块地图高度：10 格的城每格约 70 px 宽，标注放得下；右边卡片两排比它矮。</summary>
        public const double MapHeight = 360;

        readonly int _castle;
        readonly List<District> _ds;
        readonly DevPlan _plan;
        readonly Dictionary<int, Card> _cards = new Dictionary<int, Card>();
        readonly SolidColorBrush _idle = new SolidColorBrush(Color.FromArgb(0x38, 0, 0, 0));
        DistrictMap _map;
        StackPanel _totals;

        /// <summary>测试用：现在是不是规划模式、规划本身、地图、各格卡片。</summary>
        public bool PlanMode => _planMode && _plan.Usable;
        public DevPlan Plan => _plan;
        public DistrictMap Map => _map;
        public IEnumerable<Border> Cards => _ds.Select(d => _cards[d.Slot].Box);
        public ComboBox ComboOf(int slot) => _cards[slot].Combo;
        public TextBlock CapOf(int slot) => _cards[slot].Cap;
        /// <summary>规划工具栏的按钮（测试按名字找）。</summary>
        public readonly Dictionary<string, Button> Buttons = new Dictionary<string, Button>();

        sealed class Card
        {
            public Border Box;
            public ContentControl Kind;
            public TextBlock Cap, Delta, Apt;
            public ComboBox Combo;
        }

        public DistrictPanel(Castle c, GameTables tables)
        {
            _castle = c.Idx;
            _ds = c.Districts;
            Saved.TryGetValue(_castle, out var start);
            _plan = new DevPlan(_ds, tables?.Facilities, start);
            Build();
        }

        void Build()
        {
            Children.Clear();
            _cards.Clear();
            Buttons.Clear();
            Children.Add(Header());
            if (PlanMode) Children.Add(Toolbar());

            _map = new DistrictMap(_ds, MapHeight) { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 10, 0) };
            if (PlanMode) { _map.KindOf = d => _plan.Picks[d.Slot].Kind; _map.TipOf = PlanTip; }
            _map.HotChanged += Highlight;
            var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 5, VerticalAlignment = VerticalAlignment.Top };
            foreach (var d in _ds) grid.Children.Add(MakeCard(d));
            var body = Kit.Cols(Kit.Auto, Kit.Star);
            body.Children.Add(_map.At(0, 0));
            body.Children.Add(grid.At(0, 1));
            Children.Add(body);
            Refresh();
        }

        // ---------- 标题行 ----------
        UIElement Header()
        {
            var dock = new DockPanel { Margin = new Thickness(0, 0, 10, 8), LastChildFill = true };
            if (_plan.Usable)
            {
                var bNow = Kit.Btn("现状", () => SetMode(false), "Btn.Small", "看游戏里现在的区块");
                var bPlan = Kit.Btn("规划", () => SetMode(true), "Btn.Small", "给每格选设施，算建完后的开发值上限（不保存、不写游戏）");
                Look(bNow, !_planMode); Look(bPlan, _planMode);
                Buttons["现状"] = bNow; Buttons["规划"] = bPlan;
                var seg = Kit.Row(4, bNow, bPlan);
                DockPanel.SetDock(seg, Dock.Right);
                dock.Children.Add(seg);
            }
            var head = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            head.Children.Add(Kit.Txt($"城下区块　{_ds.Count}", 14, "Gold", true));
            var parts = new List<string>();
            foreach (int k in new[] { District.Koku, District.Commerce, District.Barrack, District.Undeveloped })
            { int n = _ds.Count(x => x.Kind == k); if (n > 0) parts.Add($"{District.KindName(k)} {n}"); }
            head.Children.Add(Kit.Txt("　·　" + string.Join("　", parts), 13, "Muted").Margin(0, 1, 0, 0));
            var res = _ds.Where(x => x.Resource.Length > 0).Select(x => x.Resource).ToList();
            if (res.Count > 0)
            {
                head.Children.Add(Kit.Txt("　·　特产", 13, "Muted").Margin(0, 1, 6, 0));
                foreach (var r in res.Distinct()) head.Children.Add(ResPill(r + (res.Count(x => x == r) > 1 ? " ×" + res.Count(x => x == r) : "")).Margin(0, 0, 4, 0));
            }
            dock.Children.Add(head);
            return dock;
        }

        // ---------- 规划工具栏：左边规划后的合计，右边自动规划 ----------
        UIElement Toolbar()
        {
            var dock = new DockPanel { Margin = new Thickness(0, 0, 10, 10), LastChildFill = true };
            var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            tools.Children.Add(Kit.Txt("自动", 13, "Muted").Margin(0, 0, 6, 0));
            void Goal(string text, DevGoal g, string tip)
            {
                var b = Kit.Btn(text, () => { _plan.Optimize(g, _lock, _cond); Changed(); }, "Btn.Small", tip);
                b.Margin = new Thickness(0, 0, 4, 0);
                Buttons[text] = b; tools.Children.Add(b);
            }
            Goal("总和最大", DevGoal.Total, "三项上限加起来最大");
            Goal("石高最多", DevGoal.Koku, "石高上限最大（其次三项总和）");
            Goal("商业最多", DevGoal.Commerce, "商业上限最大（其次三项总和）");
            Goal("兵舍最多", DevGoal.Barrack, "兵舍上限最大（其次三项总和）");
            Button Toggle(string text, Func<bool> get, Action flip, string tip)
            {
                var b = Kit.Btn(text, () => { }, "Btn.Small", tip);
                b.Click += (s, e) => { flip(); Look(b, get()); };
                Look(b, get());
                b.Margin = new Thickness(8, 0, 0, 0);
                Buttons[text] = b; tools.Children.Add(b);
                return b;
            }
            Toggle("不改已开发类型", () => _lock, () => _lock = !_lock, "自动规划时已开发的格保持现在的类型（换类型要先撤掉设施）");
            Toggle("含铁砲·教会", () => _cond, () => _cond = !_cond, "自动规划时也考虑铁砲锻造、教会、大圣堂（游戏里要满足特殊条件才能建）");
            var reset = Kit.Btn("恢复现状", () => { _plan.Reset(); Changed(); }, "Btn.Small", "规划改回游戏里现在的样子");
            reset.Margin = new Thickness(8, 0, 0, 0);
            Buttons["恢复现状"] = reset; tools.Children.Add(reset);
            DockPanel.SetDock(tools, Dock.Right);
            dock.Children.Add(tools);
            _totals = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            dock.Children.Add(_totals);
            return dock;
        }

        void SetMode(bool plan)
        {
            if (_planMode == plan) return;
            _planMode = plan;
            Build();
        }

        static void Look(Button b, bool on)
        {
            b.Background = on ? Kit.B("HeadA") : Kit.B("Bg3");
            b.Foreground = on ? Kit.B("Gold") : Kit.B("Muted");
            b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }

        // ---------- 卡片 ----------
        Border MakeCard(District d)
        {
            var c = new Card { Kind = new ContentControl { VerticalAlignment = VerticalAlignment.Center } };
            var top = new DockPanel { LastChildFill = false };
            var num = Kit.Txt((d.Slot + 1).ToString(), 12, "Dim").Margin(0, 0, 6, 0);
            top.Children.Add(num);
            top.Children.Add(c.Kind);
            c.Delta = Kit.Txt("", 11.5, "Muted").Margin(4, 2, 0, 0);
            DockPanel.SetDock(c.Delta, Dock.Right); top.Children.Add(c.Delta);
            c.Cap = Kit.Txt("", 15, "Fg", true);
            DockPanel.SetDock(c.Cap, Dock.Right); top.Children.Add(c.Cap);
            var st = new StackPanel();
            st.Children.Add(top);

            if (PlanMode)
            {
                c.Combo = FacilityCombo(d);
                c.Combo.Margin = new Thickness(0, 6, 0, 0);
                st.Children.Add(c.Combo);
            }
            else
            {
                // 设施行：未开发的格本来就不能有设施，留空（类型胶囊已写「未开发」）
                var fac = Kit.Txt(d.Facility.Length > 0 ? d.Facility : d.Kind == District.Undeveloped ? "" : "无设施", 13, d.Facility.Length > 0 ? "Fg" : "Dim", false, true).Margin(0, 6, 0, 0);
                fac.MinHeight = 18;
                st.Children.Add(fac);
            }
            var mid = new WrapPanel { Margin = new Thickness(0, 4, 0, 0), MinHeight = 20 };
            if (d.Resource.Length > 0) mid.Children.Add(ResPill(d.Resource).Margin(0, 0, 4, 0));
            if (d.Building.Length > 0 && !PlanMode) mid.Children.Add(Kit.Pill("建 " + d.Building, "DirtyBg", "DirtyFg", "DirtyLine"));
            st.Children.Add(mid);
            c.Apt = Kit.Txt("", 12, "Muted").Margin(0, 5, 0, 0);
            st.Children.Add(c.Apt);
            st.Children.Add(Kit.Txt(d.Links.Count == 0 ? "不连其它区块" : "相连 " + string.Join("·", d.Links.Select(j => j + 1)), 12, "Muted").Margin(0, 3, 0, 0));
            c.Box = new Border
            {
                Padding = new Thickness(10, 7, 10, 8), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 10, 10),
                Background = _idle, BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(1), Child = st, Tag = d,
            };
            System.Windows.Automation.AutomationProperties.SetName(c.Box, $"区块 {d.Slot + 1}");
            int slot = d.Slot;
            c.Box.MouseEnter += (s, e) => Highlight(slot);
            c.Box.MouseLeave += (s, e) => Highlight(null);
            _cards[d.Slot] = c;
            return c.Box;
        }

        /// <summary>设施下拉框：不开发 + 按类型分组的能建设施（「名字　+本格加成　相邻 …」）；选了就重算。</summary>
        ComboBox FacilityCombo(District d)
        {
            var cb = new ComboBox { Height = 28, FontSize = 13, MaxDropDownHeight = 560 };
            System.Windows.Automation.AutomationProperties.SetName(cb, $"区块 {d.Slot + 1} 规划设施");
            ComboBoxItem Item(string text, DevPlan.Pick? p, string tip = null)
            {
                var it = new ComboBoxItem { Content = text, Tag = p, ToolTip = tip };
                if (p == null) { it.IsEnabled = false; it.Foreground = Kit.B("Dim"); it.FontSize = 12; }
                cb.Items.Add(it);
                return it;
            }
            Item("不开发", DevPlan.Pick.None);
            var cur = DevPlan.Current(d);
            for (int k = 0; k < 3; k++)
            {
                Item($"—— {District.KindName(k)} ——", null);
                if (cur.Kind == k && cur.Fac < 0) Item("无设施（现状）", cur);
                foreach (var f in _plan.Options(d, k, true))
                    Item(FacText(f, k) + (f.Id == d.FacId ? "（现状）" : ""), new DevPlan.Pick(k, f.Id), FacTip(f));
            }
            Select(cb, _plan.Picks[d.Slot]);
            cb.SelectionChanged += (s, e) =>
            {
                if (!(cb.SelectedItem is ComboBoxItem it) || !(it.Tag is DevPlan.Pick p) || _plan.Picks[d.Slot].Equals(p)) return;
                _plan.Picks[d.Slot] = p;
                Changed();
            };
            return cb;
        }

        static void Select(ComboBox cb, DevPlan.Pick p)
        {
            foreach (ComboBoxItem it in cb.Items)
                if (it.Tag is DevPlan.Pick q && q.Equals(p)) { if (!ReferenceEquals(cb.SelectedItem, it)) cb.SelectedItem = it; return; }
        }

        static readonly string[] Short = { "石", "商", "兵" };

        string FacText(RawFacility f, int kind)
        {
            var s = $"{f.Name}　+{f.Self[kind]}";
            var adj = Enumerable.Range(0, 3).Where(t => f.Adj[t] > 0).Select(t => Short[t] + "+" + f.Adj[t]).ToList();
            if (adj.Count > 0) s += "　邻 " + string.Join(" ", adj);
            if (f.Resource >= 0) s += "　◆" + (_plan.Fac(f.Resource)?.Name ?? "");
            if (f.Cond != 0) s += "　（条件）";
            return s;
        }

        string FacTip(RawFacility f)
        {
            var lines = new List<string>();
            for (int t = 0; t < 3; t++) if (f.Self[t] > 0) lines.Add($"本格{District.KindName(t)}适性 +{f.Self[t]}");
            var adj = Enumerable.Range(0, 3).Where(t => f.Adj[t] > 0).Select(t => $"{District.KindName(t)} +{f.Adj[t]}").ToList();
            if (adj.Count > 0) lines.Add("相连各格适性 " + string.Join("　", adj));
            if (f.Pre >= 0) lines.Add("由「" + (_plan.Fac(f.Pre)?.Name ?? "") + "」升级");
            if (f.Resource >= 0) lines.Add("要这一格有特产「" + (_plan.Fac(f.Resource)?.Name ?? "") + "」");
            if (f.Creat != 0) lines.Add($"创造性 {f.Creat:+0;-0}");
            if (f.Cond != 0) lines.Add("要满足特殊条件（铁砲锻造：铁炮传来；教会类：基督教，推测）");
            lines.Add($"费用 {f.Cost:N0}");
            return string.Join("\n", lines);
        }

        // ---------- 刷新 ----------
        void Changed()
        {
            Saved[_castle] = new Dictionary<int, DevPlan.Pick>(_plan.Picks);
            Refresh();
        }

        void Refresh()
        {
            foreach (var d in _ds)
            {
                var c = _cards[d.Slot];
                if (PlanMode)
                {
                    var p = _plan.Picks[d.Slot];
                    int cap = _plan.Cap(d.Slot), diff = cap - d.Cap;
                    c.Kind.Content = KindPill(p.Kind);
                    c.Cap.Text = cap > 0 ? cap.ToString("N0") : "";
                    // 和现状比：同类型写增减（相邻格换设施也会变）；新开发 / 换类型 / 不开发了写一个字
                    c.Delta.Text = p.Kind < 0 ? (d.Kind >= 0 ? "撤" : "") : d.Kind < 0 ? "新" : p.Kind != d.Kind ? "改" : diff == 0 ? "" : diff.ToString("+#,0;-#,0");
                    c.Delta.Foreground = Kit.B(p.Kind == d.Kind && diff < 0 || p.Kind < 0 ? "DirtyFg" : "KokuFg");
                    c.Apt.Text = p.Kind < 0 ? BaseAptText(d) : $"{d.Cells} 格 · 适性 {d.Apt[p.Kind]}" + Plus(_plan.Bonus(d.Slot, p.Kind));
                    c.Box.ToolTip = PlanTip(d);
                    Select(c.Combo, p);
                }
                else
                {
                    c.Kind.Content = KindPill(d.Kind);
                    c.Cap.Text = d.Cap > 0 ? d.Cap.ToString("N0") : "";
                    c.Apt.Text = d.Cells <= 0 ? "" : d.Kind < 0 ? BaseAptText(d) : $"{d.Cells} 格 · 适性 {d.Apt[d.Kind]}" + Plus(d.Inc[d.Kind]);
                    c.Box.ToolTip = DistrictMap.Describe(d);
                }
            }
            if (PlanMode) { FillTotals(); _map.InvalidateVisual(); }
            Highlight(_map.Hot);
        }

        static string Plus(int inc) => inc > 0 ? " + " + inc : "";
        static string BaseAptText(District d) => d.Cells <= 0 ? "" : $"{d.Cells} 格 · 适性 石{d.Apt[0]} 商{d.Apt[1]} 兵{d.Apt[2]}";

        void FillTotals()
        {
            _totals.Children.Clear();
            int[] now = DevPlan.CurrentTotals(_ds), plan = _plan.Totals();
            _totals.Children.Add(Kit.Txt("建完后上限", 13, "Muted").Margin(0, 0, 8, 0));
            for (int k = 0; k < 3; k++)
            {
                _totals.Children.Add(KindPill(k).Margin(0, 0, 6, 0));
                _totals.Children.Add(Kit.Txt(plan[k].ToString("N0"), 15, "Fg", true));
                int diff = plan[k] - now[k];
                var dt = Kit.Txt(diff == 0 ? "" : diff.ToString("+#,0;-#,0"), 12, diff < 0 ? "DirtyFg" : "KokuFg").Margin(4, 2, 14, 0);
                dt.ToolTip = $"现状 {now[k]:N0}";
                _totals.Children.Add(dt);
            }
            int n = _plan.ChangedCount;
            _totals.Children.Add(Kit.Txt(n == 0 ? "和现状一样" : $"改 {n} 格", 13, "Muted"));
        }

        string PlanTip(District d)
        {
            var p = _plan.Picks[d.Slot];
            var s = $"第 {d.Slot + 1} 格 · 规划 {District.KindName(p.Kind)}";
            if (p.Kind >= 0)
            {
                int inc = _plan.Bonus(d.Slot, p.Kind);
                s += $" 上限 {_plan.Cap(d.Slot):N0}\n= 3 × {d.Cells} 格 × (适性 {d.Apt[p.Kind]}" + (inc > 0 ? $" + 设施 {inc}" : "") + " + 1)";
                s += "\n设施：" + (_plan.Fac(p.Fac)?.Name ?? "无");
            }
            else s += $"\n{d.Cells} 格 · 基础适性 石高 {d.Apt[0]}　商业 {d.Apt[1]}　兵舍 {d.Apt[2]}";
            s += "\n现状：" + d.KindText + (d.Cap > 0 ? $" {d.Cap:N0}" : "") + (d.Facility.Length > 0 ? " · " + d.Facility : "");
            return s;
        }

        void Highlight(int? slot)
        {
            var hot = slot is int s0 ? _ds.FirstOrDefault(x => x.Slot == s0) : null;
            foreach (var kv in _cards)
            {
                bool on = hot != null && (kv.Key == hot.Slot || hot.Links.Contains(kv.Key));
                bool changed = PlanMode && _plan.Changed(kv.Key);
                kv.Value.Box.BorderBrush = Kit.B(on ? "Gold" : changed ? "DirtyLine" : "Line");
                kv.Value.Box.Background = hot != null && kv.Key == hot.Slot ? Kit.B("Head") : _idle;
            }
            if (_map != null) _map.Hot = slot;
        }

        static readonly string[] KindBg = { "KokuBg", "Head", "RearBg" }, KindFg = { "KokuFg", "Gold", "RearFg" }, KindLine = { "KokuLine", "HeadLine", "RearLine" };
        public static Border KindPill(int kind) => kind >= 0 && kind < 3
            ? Kit.Pill(District.KindName(kind), KindBg[kind], KindFg[kind], KindLine[kind])
            : Kit.Pill(District.KindName(kind), "Bg3", "Dim", "BorderB");
        public static Border ResPill(string res) => Kit.Pill(res, "ResBg", "ResFg", "ResLine");
    }
}
