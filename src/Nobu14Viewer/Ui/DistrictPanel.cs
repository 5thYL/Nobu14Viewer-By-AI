﻿using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 城池详情的「城下区块」：标题行（各类型几格、特产、现状 / 规划切换）+ 左边区块地图 + 右边每格一张卡片（5 列）。
    /// 鼠标停在地图或卡片上，两边同时高亮这一格和相连的格。
    /// 规划模式：上面一张汇总卡（建完后三项上限、改动和费用、自动规划和要保留的设施效果）；
    /// 点地图上的区块或卡片 = 弹出这一格的设施选择（窗口内模态：三栏设施块，加成、效果、换上后本块上限和全城增减，点一块就换上）。
    /// 规划只在这次运行里按城记住，不保存、不写游戏。
    /// </summary>
    public sealed class DistrictPanel : StackPanel
    {
        // 这次运行里记住的：每座城的规划、锚定的格；是否规划模式
        static readonly Dictionary<int, Dictionary<int, DevPlan.Pick>> Saved = new Dictionary<int, Dictionary<int, DevPlan.Pick>>();
        static readonly Dictionary<int, HashSet<int>> SavedAnchor = new Dictionary<int, HashSet<int>>();
        static bool _planMode;
        readonly Store _st;      // 两个选项（所有城共用、存档）在这里

        /// <summary>区块地图高度：10 格的城每格约 70 px 宽，标注放得下；右边卡片两排比它矮。</summary>
        public const double MapHeight = 360;

        readonly int _castle;
        readonly List<District> _ds;
        readonly DevPlan _plan;
        readonly Dictionary<int, Card> _cards = new Dictionary<int, Card>();
        readonly SolidColorBrush _idle = new SolidColorBrush(Color.FromArgb(0x38, 0, 0, 0));
        DistrictMap _map;
        Border _summary;
        int? _sel;          // 设施选择弹窗正在编辑的格
        DevPlan.Outcome _lastOutcome;
        int? _hot;

        /// <summary>测试用：是不是规划模式、规划本身、地图、弹窗正在编辑的格、各格卡片、弹窗里的设施块（Tag = DevPlan.Pick）、要保留的效果。</summary>
        public bool PlanMode => (_planMode || NotBuilt) && _plan.Usable;
        /// <summary>还没建成的地点：没有「现状」可看，一直是规划；拿来比的是完工那一刻的样子。</summary>
        bool NotBuilt => _me.Site != null;
        string NowWord => NotBuilt ? "完工时" : "现在";
        public DevPlan Plan => _plan;
        public DistrictMap Map => _map;
        public int? EditingSlot => _sel;
        public IEnumerable<Border> Cards => _ds.Select(d => _cards[d.Slot].Box);
        public TextBlock CapOf(int slot) => _cards[slot].Cap;
        public readonly List<Border> Tiles = new List<Border>();
        /// <summary>锚定的格（自己在弹窗里选的；自动规划不动它们）。</summary>
        public HashSet<int> Anchors => SavedAnchor[_castle];
        public DevPlan.Outcome LastOutcome => _lastOutcome;
        /// <summary>计时：上次打开弹窗时搭卡片花的毫秒数（排版另算，见 ModalHost.LastLayoutMs）。</summary>
        public double LastBuildMs { get; private set; }
        /// <summary>弹窗卡片（开着时）。</summary>
        public Border PickerCard { get; private set; }
        /// <summary>按钮（测试按名字找）：现状、规划、四个自动目标、两个开关、一:X / 二:X（优先顺序）、自动规划、其他方案、清空规划、恢复现状、全部解除；弹窗里 设为不开发、恢复此块、解除锚定、上一块、下一块、关闭。</summary>
        public readonly Dictionary<string, Button> Buttons = new Dictionary<string, Button>();

        readonly Castle _me;
        sealed class Card
        {
            public Border Box;
            public ContentControl Kind, Pin, Prog;
            public TextBlock Cap, Delta, Fac, Was, Apt;
        }

        public DistrictPanel(Castle c, Store st, string role)
        {
            _st = st;
            var tables = st.Tables;
            _role = role;
            _castle = c.Idx; _me = c;
            _ds = c.Districts;
            // 照着规划把城筑起来以后：那个地点上做过的规划接着用
            if (c.Site == null && !Saved.ContainsKey(_castle) && st.Geo.Map.Nodes.FirstOrDefault(n => n.Castle == c.Idx) is MapNode at && Saved.TryGetValue(Store.SiteKey(at.Id), out var early))
            {
                int key = Store.SiteKey(at.Id); Saved[_castle] = new Dictionary<int, DevPlan.Pick>(early);
                if (SavedAnchor.TryGetValue(key, out var pins)) SavedAnchor[_castle] = new HashSet<int>(pins);
                if (SavedAim.TryGetValue(key, out var goal)) SavedAim[_castle] = goal;
            }
            Saved.TryGetValue(_castle, out var start);
            _plan = new DevPlan(_ds, tables?.Facilities, start);
            if (!SavedAnchor.ContainsKey(_castle)) SavedAnchor[_castle] = new HashSet<int>();
            Build();
            if (!_warm && _plan.Usable)
            {
                // 求解器第一次跑要现编译（约 30 ms）：打开城池页时在后台先跑一次，点「自动规划」就不用等
                _warm = true;
                System.Threading.Tasks.Task.Run(() => new DevPlan(_ds, tables.Facilities).Optimize(new DevAim(2, 1), false));
            }
        }
        static bool _warm;

        void Build()
        {
            Children.Clear();
            _cards.Clear();
            Buttons.Clear();
            Tiles.Clear();
            Children.Add(Header());
            if (PlanMode) Children.Add(_summary = new Border { Margin = new Thickness(0, 0, 10, 12) });

            // 悬停不弹提示：地图和卡片互相高亮，卡片上已经写全了
            _map = new DistrictMap(_ds, MapHeight) { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 10, 0), Tips = false };
            if (PlanMode)
            {
                _map.KindOf = d => _plan.Picks[d.Slot].Kind;
                _map.FacOf = d => _plan.Picks[d.Slot].Kind < 0 ? "" : _plan.Fac(_plan.Picks[d.Slot].Fac)?.Name;
                _map.Clicked += OpenPicker;
                _map.Cursor = Cursors.Hand;
            }
            _map.HotChanged += h => { _hot = h; Highlight(); };
            var grid = new UniformGrid { Columns = 5, VerticalAlignment = VerticalAlignment.Top };
            foreach (var d in _ds) grid.Children.Add(MakeCard(d));
            var body = Kit.Cols(Kit.Auto, Kit.Star);
            body.Children.Add(_map.At(0, 0));
            body.Children.Add(grid.At(0, 1));
            Children.Add(body);
            Refresh();
        }

        // ================= 标题行 =================
        UIElement Header()
        {
            var dock = new DockPanel { Margin = new Thickness(0, 0, 10, 10), LastChildFill = true };
            if (_plan.Usable)
            {
                var seg = Segment(new (string, string, Action)[] { ("现状", "查看游戏中当前的区块", () => SetMode(false)), ("规划", "为每块选择设施，计算建成后的开发值上限（不保存，不写入游戏）", () => SetMode(true)) });
                SegLook(Buttons["现状"], !_planMode); SegLook(Buttons["规划"], _planMode);
                DockPanel.SetDock(seg, Dock.Right);
                if (!NotBuilt) dock.Children.Add(seg);
                if (PlanMode)
                {
                    var hint = Kit.Txt("点地图上的区块或右边的卡片 = 选设施", 12, "Dim").Margin(0, 5, 12, 0);
                    DockPanel.SetDock(hint, Dock.Right);
                    dock.Children.Add(hint);
                }
            }
            var head = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            // 和页面其它小标题一个样子：标题 + 金色计数，后面每类几格（类型色）、特产
            head.Children.Add(Kit.Txt("城下区块", 15, "Fg", true));
            head.Children.Add(Kit.Txt($"{_ds.Count} 块 · {_me.Cells} 格", 13.5, "Muted").Margin(10, 1, 6, 0));
            foreach (int k in new[] { District.Koku, District.Commerce, District.Barrack, District.Undeveloped })
            {
                int n = _ds.Count(x => x.Kind == k);
                if (n == 0) continue;
                head.Children.Add(Kit.Txt(District.KindName(k), 13, k >= 0 && k < 3 ? KindFg[k] : "Dim").Margin(12, 1, 4, 0));
                head.Children.Add(Kit.Txt(n.ToString(), 13, "Fg", true).Margin(0, 1, 0, 0));
            }
            var res = _ds.Where(x => x.Resource.Length > 0).Select(x => x.Resource).ToList();
            if (res.Count > 0)
            {
                head.Children.Add(new Border { Width = 1, Height = 14, Background = Kit.B("Line"), Margin = new Thickness(14, 2, 12, 0), VerticalAlignment = VerticalAlignment.Center });
                head.Children.Add(Kit.Txt("特产", 13, "Muted").Margin(0, 1, 6, 0));
                foreach (var r in res.Distinct()) head.Children.Add(ResPill("◆ " + r + (res.Count(x => x == r) > 1 ? " ×" + res.Count(x => x == r) : "")).Margin(0, 0, 4, 0));
            }
            int open = PlanMode ? 0 : _ds.Count(x => Up(x).Left > 0);
            if (!PlanMode) head.Children.Add((open > 0 ? Kit.Pill($"{open} 块可升级", "KokuBg", "Live", "KokuLine") : Kit.Pill("现有区块均已满级")).Margin(14, 1, 0, 0));
            if (NotBuilt) { head.Children.Add(Kit.Txt("特产完工时才随机出现，要特产的设施现在不能选", 12.5, "Muted").Margin(14, 1, 0, 0)); dock.Children.Add(head); return dock; }
            var room = _st.RoomOf(_me);
            if (room.OpenNow > 0) head.Children.Add(Kit.Pill($"人口已足，可扩张 {room.OpenNow} 块", "ComBg", "Gold", "ComLine").Margin(8, 1, 0, 0));
            if (room.PopGap > 0) head.Children.Add(Kit.Txt($"扩张第 {_ds.Count - room.Empty + room.OpenNow + 1} 块需人口 {room.NextPop:N0}，尚缺 {room.PopGap:N0}", 12.5, "Muted").Margin(10, 1, 0, 0));
            var finds = _st.FindsOf(_me);
            if (_me.Force == _st.PlayerCid && finds.Count > 0) { var ft = Kit.Txt("巡察可发现　" + Store.FindText(finds), 12.5, "Fg"); ft.Foreground = new SolidColorBrush(MapView.HideC); head.Children.Add(ft.Margin(14, 1, 0, 0)); }
            dock.Children.Add(head);
            return dock;
        }

        void SetMode(bool plan)
        {
            if (_planMode == plan) return;
            _planMode = plan;
            Build();
        }

        /// <summary>分段按钮组（和顶栏「基准 / 当前」同一个样子）：一个深色圆角底，里面几个小按钮。</summary>
        Border Segment((string text, string tip, Action click)[] items, string key = "")
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var (text, tip, click) in items)
            {
                var b = Kit.Btn(text, click, "Btn.Small", tip);
                b.Height = 26; b.MinWidth = 46; b.FontSize = 12.5; b.BorderThickness = new Thickness(0);
                b.Margin = new Thickness(row.Children.Count == 0 ? 0 : 2, 0, 0, 0);
                SegLook(b, false);
                Buttons[key + text] = b;
                row.Children.Add(b);
            }
            return new Border
            {
                Background = Kit.B("Bg3"), BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7),
                Padding = new Thickness(2), VerticalAlignment = VerticalAlignment.Center, Child = row,
            };
        }

        static void SegLook(Button b, bool on)
        {
            b.Background = on ? Kit.B("HeadA") : Brushes.Transparent;
            b.Foreground = on ? Kit.B("Gold") : Kit.B("Muted");
            b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }

        /// <summary>开关胶囊：开 = 金边金字 ☑，关 = 灰边灰字 ☐。内容是「圆点 + 字」时只改字。</summary>
        Button Toggle(string key, string text, Func<bool> get, Action flip, string tip)
        {
            var b = Kit.Btn(text, () => { }, "Btn.Small", tip);
            b.Height = 24; b.FontSize = 12; b.Padding = new Thickness(9, 0, 10, 0);
            void Look()
            {
                bool on = get();
                var label = (on ? Marks.On : Marks.Off) + " " + text;   // 关着也画个空框：只变灰看不出它是「关」还是个普通按钮
                if (b.Content is StackPanel sp && sp.Children.Count > 1 && sp.Children[1] is TextBlock inner) inner.Text = label; else b.Content = label;
                b.Background = on ? Kit.B("Head") : Brushes.Transparent;
                b.BorderBrush = on ? Kit.B("HeadLine") : Kit.B("BorderB");
                b.Foreground = on ? Kit.B("Gold") : Kit.B("Muted");
            }
            b.Click += (s, e) => { flip(); Look(); };
            Look();
            Buttons[key] = b;
            return b;
        }

        static Button SmallBtn(string text, Action click, string tip, string style = "Btn.Ghost")
        {
            var b = Kit.Btn(text, click, style, tip);
            b.Height = 28; b.FontSize = 12.5; b.Padding = new Thickness(12, 0, 12, 0);
            return b;
        }

        // ================= 汇总卡 =================
        void FillSummary()
        {
            foreach (var gone in new[] { "其他方案", "全部解除" }) Buttons.Remove(gone);   // 这几个不一定有，按这次画的算
            int[] now = DevPlan.CurrentTotals(_ds), plan = _plan.Totals();
            var g = Kit.Cols(Kit.Auto, Kit.Auto, Kit.Auto, Kit.Auto, Kit.Star, Kit.Auto);
            int[] usePlan = Useful(plan), useNow = Useful(now);
            for (int k = 0; k < 3; k++) g.Children.Add(Kpi(k, plan[k], now[k], usePlan[k], usePlan[k] - useNow[k]).At(0, k));

            int n = _plan.ChangedCount;
            int cost = _plan.TotalCost(), rezone = _ds.Count(d => _plan.Picks[d.Slot].Kind >= 0 && _plan.Picks[d.Slot].Kind != d.Kind);
            var ch = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MinWidth = 110 };
            ch.Children.Add(Kit.Txt("改动", 12, "Muted"));
            var big = new StackPanel { Orientation = Orientation.Horizontal };
            big.Children.Add(Kit.Txt(n.ToString(), 22, n > 0 ? "DirtyFg" : "Dim", true, true));
            big.Children.Add(Kit.Txt(" 块", 13, "Muted").Margin(2, 6, 0, 0));
            ch.Children.Add(big);
            ch.Children.Add(Kit.Txt(n == 0 ? (NotBuilt ? "与完工时一致" : "与游戏现状一致") : $"总费用 {cost:N0}" + (rezone > 0 ? $" · 扩张 / 改类型 {rezone} 块" : ""), 11.5, "Dim"));
            // 规划开的地比现在的人口能开的多：写明要涨到多少人口
            int plots = _ds.Count(d => _plan.Picks[d.Slot].Kind >= 0), need = _st.Tables.Params?.PopFor(plots) ?? 0;
            if (plots > _ds.Count(d => d.Kind >= 0)) ch.Children.Add(Kit.Txt(need <= _me.Population ? $"扩张到 {plots} 块，人口已足" : $"扩张到 {plots} 块需人口 {need:N0}，尚缺 {need - _me.Population:N0}", 11.5, need <= _me.Population ? "Live" : "DirtyFg").Margin(0, 2, 0, 0));
            g.Children.Add(Sep(ch).At(0, 3));

            // 自动规划：第一优先 + 第二优先 + 按钮（换优先、换选项都不动规划，点「自动规划」才排）；下一行两个开关 + 清空 / 恢复
            var auto = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            var t1 = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0, 6) };
            var aim = Aim;
            var order = new[] { District.Koku, District.Commerce, District.Barrack, DevAim.Sum };
            t1.Children.Add(Kit.Txt("第一优先", 12, "Muted").Margin(0, 6, 8, 0));
            t1.Children.Add(Segment(order.Select(k => (DevAim.Name(k), (string)null, (Action)(() => SetAim(k == Aim.First ? Aim.WithRate(0) : new DevAim(k, NextOf(k)))))).ToArray(), "一:"));
            t1.Children.Add(Kit.Txt("第二优先", 12, "Muted").Margin(14, 6, 8, 0));
            t1.Children.Add(Segment(order.Select(k => (DevAim.Name(k), (string)null, (Action)(() => SetAim(new DevAim(Aim.First, k))))).ToArray(), "二:"));
            foreach (int k in order)
            {
                Button b1 = Buttons["一:" + DevAim.Name(k)], b2 = Buttons["二:" + DevAim.Name(k)];
                b1.MinWidth = b2.MinWidth = 42;
                SegLook(b1, aim.First == k);
                SegLook(b2, aim.First != DevAim.Sum && aim.Second == k);
                b2.IsEnabled = aim.First != DevAim.Sum && aim.First != k;   // 第一优先按合计时没有第二；和第一相同的不能选
            }
            var run = Kit.Btn("自动规划", () => Auto(Aim), "Btn.Primary", null);
            run.Height = 30; run.FontSize = 13; run.Padding = new Thickness(14, 0, 14, 0); run.Margin = new Thickness(14, 0, 0, 0);
            Buttons["自动规划"] = run;
            t1.Children.Add(run);
            auto.Children.Add(t1);
            var t2 = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            // 两个选项：所有城共用、立即存档
            Button Opt(string text, Func<bool> get, Action flip) => Toggle(text, text, get, () =>
            {
                flip();
                _st.PersistPlanOptions();
                FillSummary();
            }, null);
            t2.Children.Add(Opt("铁炮·教会已传入", () => _st.PlanGated, () => _st.PlanGated = !_st.PlanGated));
            t2.Children.Add(Opt("兵舍不超过石高", () => _st.PlanLink, () => _st.PlanLink = !_st.PlanLink).Margin(6, 0, 0, 0));
            var clear = SmallBtn("清空规划", () => { _plan.Clear(); Anchors.Clear(); _lastOutcome = null; Changed(); }, null);
            clear.Height = 24; clear.FontSize = 12; clear.Padding = new Thickness(10, 0, 10, 0); clear.Margin = new Thickness(8, 0, 0, 0);
            clear.IsEnabled = _ds.Any(x => _plan.Picks[x.Slot].Kind >= 0) || Anchors.Count > 0;
            Buttons["清空规划"] = clear;
            t2.Children.Add(clear);
            var only = SmallBtn("只留锚定", () =>
            {
                foreach (var x in _ds) if (!Anchors.Contains(x.Slot)) _plan.Picks[x.Slot] = DevPlan.Pick.None;
                _lastOutcome = null; Changed();
            }, null);
            only.Height = 24; only.FontSize = 12; only.Padding = new Thickness(10, 0, 10, 0); only.Margin = new Thickness(6, 0, 0, 0);
            only.IsEnabled = Anchors.Count > 0 && _ds.Any(x => !Anchors.Contains(x.Slot) && _plan.Picks[x.Slot].Kind >= 0);
            Buttons["只留锚定"] = only;
            t2.Children.Add(only);
            var reset = SmallBtn(NotBuilt ? "恢复完工时" : "恢复现状", () => { _plan.Reset(); Anchors.Clear(); Anchors.UnionWith(_plan.Built); _lastOutcome = null; Changed(); }, null);
            reset.Height = 24; reset.FontSize = 12; reset.Padding = new Thickness(10, 0, 10, 0); reset.Margin = new Thickness(6, 0, 0, 0);
            reset.IsEnabled = n > 0 || !Anchors.SetEquals(_plan.Built);
            Buttons["恢复现状"] = reset;
            t2.Children.Add(reset);
            auto.Children.Add(t2);
            g.Children.Add(auto.At(0, 5));

            // 第二行：锚定的格（自己在弹窗里选的，自动规划不动它们）+ 上次自动规划的结果
            var row2 = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 12, 0, 0) };
            var pinLabel = Kit.Txt("锚定", 12, "Muted").Margin(0, 0, 12, 0);
            pinLabel.VerticalAlignment = VerticalAlignment.Center;
            row2.Children.Add(pinLabel);
            var status = Kit.Txt(OutcomeText(), 11.5, Stale ? "DirtyFg" : "Dim").Margin(12, 0, 0, 0);
            status.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(status, Dock.Right);
            row2.Children.Add(status);
            if (_lastOutcome != null && !Stale)
            {
                void Offer(Button b) { b.Margin(10, 0, 0, 0); b.VerticalAlignment = VerticalAlignment.Center; DockPanel.SetDock(b, Dock.Right); row2.Children.Add(b); }
                if (_other != null) Offer(SwapBtn("其他方案", Aim.Rate == 0 ? "备选" : "换回", _other, () => Auto(Aim.WithRate(Aim.Rate == 0 ? LeastRate(Aim) : 0))));
            }
            var wrap = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            var pinned = _ds.Where(x => Anchors.Contains(x.Slot)).ToList();
            foreach (var x in pinned)
            {
                var p = _plan.Picks[x.Slot];
                var pill = new StackPanel { Orientation = Orientation.Horizontal };
                pill.Children.Add(Kit.Txt((x.Slot + 1).ToString(), 12, "Dim", true).Margin(0, 0, 6, 0));
                pill.Children.Add(Kit.Txt(p.Kind < 0 ? "不开发" : _plan.Fac(p.Fac)?.Name ?? "无设施", 12.5, p.Kind >= 0 ? KindFg[p.Kind] : "Muted", true, true));
                wrap.Children.Add(new Border
                {
                    Background = Kit.B("Bg3"), BorderBrush = Kit.B("HeadLine"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(9, 1, 10, 2), Margin = new Thickness(0, 2, 6, 2), Child = pill,
                });
            }
            if (pinned.Count > 0)
            {
                var un = SmallBtn("全部解除", () => { Anchors.Clear(); _lastOutcome = null; Changed(); }, null);
                un.Height = 22; un.FontSize = 11.5; un.Padding = new Thickness(8, 0, 8, 0); un.Margin = new Thickness(2, 2, 0, 2);
                Buttons["全部解除"] = un;
                wrap.Children.Add(un);
            }
            else wrap.Children.Add(Kit.Txt(NotBuilt ? "自动规划会重排所有未锚定的块。指定设施：点该块自行选择，选过的会锚定。" : "自动规划会重排所有未锚定的块。保留现有设施：点「恢复现状」；指定设施：点该块自行选择。两者都会锚定。", 12, "Dim"));
            row2.Children.Add(wrap);

            var outer = new StackPanel();
            outer.Children.Add(g);
            outer.Children.Add(new Border { Height = 1, Background = Kit.B("Line"), Margin = new Thickness(0, 12, 0, 0) });
            outer.Children.Add(row2);

            _summary.Background = Kit.B("Bg2");
            _summary.BorderBrush = Kit.B("Line");
            _summary.BorderThickness = new Thickness(1);
            _summary.CornerRadius = new CornerRadius(10);
            _summary.Padding = new Thickness(18, 12, 16, 10);
            _summary.Child = outer;
        }

        string OutcomeText()
        {
            var o = _lastOutcome;
            if (Anchors.Count == _ds.Count) return "所有区块均已锚定，没有可重排的区块：请先解除锚定，或「清空规划」";
            if (o == null) return SavedAim.ContainsKey(_castle) || _role == null ? "" : $"{(_role == "front" ? "前线" : "后方")}默认 {DevAim.Name(Aim.First)} → {DevAim.Name(Aim.Second)}";
            if (Stale) return "优先顺序或选项已更改，点「自动规划」重新计算";
            var s = $"已是最优 · {o.Ms:0.#} ms";
            if (o.Dropped.Count > 0) s += " · 无法满足：" + string.Join("、", o.Dropped);
            return s;
        }

        /// <summary>一项上限：类型小字、建完后的大数字和增减、现在的值；超过 9999 的写溢出多少（不算数）。</summary>
        UIElement Kpi(int k, int plan, int now, int shown, int diff)
        {
            var st = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MinWidth = 150 };
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(Kit.Txt(District.KindName(k) + "上限", 12, KindFg[k]));
            var aim = Aim;
            if (aim.First != DevAim.Sum && (aim.First == k || aim.Second == k)) head.Children.Add(Kit.Txt(aim.First == k ? "第一优先" : "第二优先", 11, "Dim").Margin(7, 1, 0, 0));
            st.Children.Add(head);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Kit.Txt(shown.ToString("N0"), 22, "Fg", true, true));
            if (diff != 0) row.Children.Add(Kit.Txt(diff.ToString("+#,0;−#,0"), 13, diff > 0 ? "KokuFg" : "DirtyFg", true).Margin(8, 6, 0, 0));
            st.Children.Add(row);
            st.Children.Add(shown < plan && shown < DevPlan.HardCap
                ? Kit.Txt($"以石高为限 · 超出 {plan - shown:N0} 无效", 11.5, "DirtyFg")
                : plan > DevPlan.HardCap
                ? Kit.Txt($"已满 · 溢出 {plan - DevPlan.HardCap:N0}", 11.5, "KokuFg")
                : Kit.Txt($"{NowWord} {now:N0}", 11.5, "Dim"));
            return k == 0 ? (UIElement)st : Sep(st);
        }

        /// <summary>左边一条竖线隔开的块。</summary>
        static Border Sep(FrameworkElement inner)
        {
            inner.Margin = new Thickness(22, 0, 4, 0);
            return new Border { BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(1, 0, 0, 0), Margin = new Thickness(0, 2, 0, 2), Child = inner };
        }

        /// <summary>
        /// 自动规划用的优先顺序：自己选过的（按城记住），没选过就按定位：
        /// 前线 = 兵舍 → 商业，后方 = 商业 → 石高，没标 = 三项合计最大。
        /// </summary>
        public DevAim Aim => (SavedAim.TryGetValue(_castle, out var a) ? a : _role == "front" ? new DevAim(District.Barrack, District.Commerce)
            : _role == "rear" ? new DevAim(District.Commerce, District.Koku) : DevAim.Total).WithLink(_st.PlanLink);
        /// <summary>三项里真正算数的部分（各封顶 9999；开着「兵舍不超过石高」时兵舍还不超过石高）。</summary>
        int[] Useful(int[] totals) => Aim.Useful(totals);
        static readonly Dictionary<int, DevAim> SavedAim = new Dictionary<int, DevAim>();

        /// <summary>选了第一优先后，第二优先先给个常用的：兵舍 → 商业，商业 → 石高，石高 → 商业。</summary>
        static int NextOf(int first) => first == District.Barrack || first == District.Koku ? District.Commerce : first == District.Commerce ? District.Koku : DevAim.Sum;

        string _role;
        /// <summary>城池定位（front / rear / null）变了：没自己选过优先顺序的话，默认跟着变。</summary>
        public void SetRole(string role)
        {
            if (_role == role) return;
            _role = role;
            if (PlanMode) FillSummary();
        }

        /// <summary>只换优先顺序，不动规划。</summary>
        void SetAim(DevAim aim) { SavedAim[_castle] = aim; FillSummary(); }

        (DevAim aim, bool gated) _lastFor;
        /// <summary>现在的规划是按别的优先顺序 / 选项排的（换回去就不算）。</summary>
        bool Stale => _lastOutcome != null && !_lastFor.Equals((Aim, _st.PlanGated));

        void Auto(DevAim aim)
        {
            aim = aim.WithLink(_st.PlanLink);
            if (!aim.Equals(Aim)) SavedAim[_castle] = aim;
            _lastOutcome = _plan.Optimize(aim, _st.PlanGated, Anchors);
            _lastFor = (aim, _st.PlanGated);
            var now = Useful(_plan.Totals());
            _other = null;
            int[] Try(DevAim goal)
            {
                var p = new DevPlan(_ds, _plan.AllFacilities.ToList(), _plan.Picks);
                p.Optimize(goal, _st.PlanGated, Anchors);
                return p.Totals();
            }
            if (aim.First != DevAim.Sum)
            {
                // 其他方案：第一优先让一点，第二优先多得多。让太多（剩不到八成）就是另一种城了，不列
                var t = Try(aim.WithRate(aim.Rate == 0 ? LeastRate(aim) : 0));
                var u = Useful(t);
                if (!u.SequenceEqual(now) && Math.Min(u[aim.First], now[aim.First]) * 10L >= Math.Max(u[aim.First], now[aim.First]) * 8L) _other = t;
            }
            Changed();
        }

        /// <summary>
        /// 「备选」的取舍：第一优先每让 1，第二优先至少多几。平时 2；兵舍受石高限制时，1 点兵舍还要搭 1 点石高，等于贵一倍，取 4。
        /// </summary>
        static int LeastRate(DevAim aim) => aim.Link && aim.First == District.Barrack ? 4 : 2;
        int[] _other;   // 其他方案的三项上限（和现在的一样 = null）

        /// <summary>「备选　兵舍 −144　商业 +372　石高 +63」：写出三项各差多少，点一下换成那一种。</summary>
        Button SwapBtn(string name, string text, int[] to, Action click)
        {
            var aim = Aim;
            int[] now = Useful(_plan.Totals()), then = Useful(to);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Kit.Txt(text, 12, "Muted").Margin(0, 0, 4, 0));
            foreach (int k in Enumerable.Range(0, 3).OrderBy(k => k == aim.First ? 0 : k == aim.Second ? 1 : 2))
            {
                int d = then[k] - now[k];
                if (d == 0) continue;
                row.Children.Add(Kit.Txt(District.KindName(k), 12, KindFg[k]).Margin(12, 0, 5, 0));
                row.Children.Add(Kit.Txt(d.ToString("+#,0;−#,0"), 12.5, d > 0 ? "KokuFg" : "DirtyFg", true));
            }
            var b = SmallBtn("", click, null, "Btn.Small");
            b.Content = row;
            b.Height = 24; b.Padding = new Thickness(10, 0, 10, 0);
            AutomationProperties.SetName(b, name);
            Buttons[name] = b;
            return b;
        }

        // ================= 卡片 =================
        Border MakeCard(District d)
        {
            var c = new Card { Kind = new ContentControl { VerticalAlignment = VerticalAlignment.Center } };
            var top = new DockPanel { LastChildFill = false };
            top.Children.Add(Kit.Txt((d.Slot + 1).ToString(), 12.5, "Dim", true).Margin(0, 1, 7, 0));
            top.Children.Add(c.Kind);
            c.Pin = new ContentControl { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) };
            top.Children.Add(c.Pin);
            c.Delta = Kit.Txt("", 11.5, "Muted", true).Margin(5, 3, 0, 0);
            DockPanel.SetDock(c.Delta, Dock.Right); top.Children.Add(c.Delta);
            c.Cap = Kit.Txt("", 16, "Fg", true, true);
            DockPanel.SetDock(c.Cap, Dock.Right); top.Children.Add(c.Cap);
            var st = new StackPanel();
            st.Children.Add(top);
            // 设施行：规划模式写规划的设施，右边小字写原来的；现状模式右边写建设中的
            var facRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 8, 0, 0) };
            c.Was = Kit.Txt("", 11.5, "Dim").Margin(6, 2, 0, 0);
            DockPanel.SetDock(c.Was, Dock.Right); facRow.Children.Add(c.Was);
            if (d.Resource.Length > 0)
            {
                var rp = ResPill("◆ " + d.Resource).Margin(6, 0, 0, 0);
                DockPanel.SetDock(rp, Dock.Right); facRow.Children.Add(rp);
            }
            if (d.Building.Length > 0 && !PlanMode)
            {
                var bp = Kit.Pill("建设中 " + d.Building, "DirtyBg", "DirtyFg", "DirtyLine");
                DockPanel.SetDock(bp, Dock.Right); facRow.Children.Add(bp);
            }
            c.Fac = Kit.Txt("", 14, "Fg", true, true);
            facRow.Children.Add(c.Fac);
            st.Children.Add(facRow);
            c.Apt = Kit.Txt("", 12, "Muted").Margin(0, 7, 0, 0);
            st.Children.Add(c.Apt);
            c.Prog = new ContentControl { Focusable = false, Margin = new Thickness(0, 7, 0, 1) };
            st.Children.Add(c.Prog);
            st.Children.Add(Kit.Txt(d.Links.Count == 0 ? "不连其它区块" : "相连 " + string.Join(" · ", d.Links.Select(j => j + 1)), 12, "Dim").Margin(0, 3, 0, 0));
            c.Box = new Border
            {
                Padding = new Thickness(10, 7, 10, 8), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 10, 10),
                Background = _idle, BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(1), Child = st, Tag = d,
            };
            AutomationProperties.SetName(c.Box, $"区块 {d.Slot + 1}");
            int slot = d.Slot;
            c.Box.MouseEnter += (s, e) => { _hot = slot; Highlight(); };
            c.Box.MouseLeave += (s, e) => { _hot = null; Highlight(); };
            if (PlanMode)
            {
                c.Box.Cursor = Cursors.Hand;
                c.Box.MouseLeftButtonUp += (s, e) => OpenPicker(slot);
            }
            _cards[d.Slot] = c;
            return c.Box;
        }

        // ================= 设施选择弹窗 =================
        /// <summary>打开（或换到）第 slot 格的设施选择弹窗。不在主窗口里（没有模态层）时什么也不做。</summary>
        public void OpenPicker(int slot)
        {
            if (!PlanMode || !_cards.ContainsKey(slot)) return;
            var host = ModalHost.Of(this);
            if (host == null) return;
            _sel = slot;
            _map.Selected = slot;
            Highlight();
            var win = Window.GetWindow(this);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            PickerCard = BuildPicker(slot, win.ActualWidth, win.ActualHeight);
            LastBuildMs = sw.Elapsed.TotalMilliseconds;
            // 阴影单独一层垫在卡片后面：卡片里悬停变色不会让整张卡的模糊阴影跟着重画
            var shell = new Grid();
            shell.Children.Add(new Border
            {
                Background = Kit.B("PopBg"), CornerRadius = new CornerRadius(14), IsHitTestVisible = false,
                Effect = new DropShadowEffect { BlurRadius = 40, ShadowDepth = 12, Opacity = 0.6, Color = Colors.Black, RenderingBias = RenderingBias.Performance },
            });
            shell.Children.Add(PickerCard);
            host.Show(shell, () =>
            {
                _sel = null;
                PickerCard = null;
                Tiles.Clear();
                if (_map != null) _map.Selected = null;
                Highlight();
            });
        }

        void ClosePicker() => ModalHost.Of(this)?.Close();

        Border BuildPicker(int slot, double winW, double winH)
        {
            Tiles.Clear();
            var d = _ds.First(x => x.Slot == slot);
            var cur = _plan.Picks[slot];
            int idx = _ds.IndexOf(d);
            var nowFac = _plan.Fac(cur.Fac);

            // ---- 头部第一行：第几格 + 规划类型 + 特产 + 格数 / 适性；右边 上一块 / 下一块 / 关闭 ----
            var row1 = new DockPanel { LastChildFill = true };
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var nav = Segment(new (string, string, Action)[] { ("‹ 上一块", null, () => OpenPicker(_ds[(idx + _ds.Count - 1) % _ds.Count].Slot)),
                              ("下一块 ›", null, () => OpenPicker(_ds[(idx + 1) % _ds.Count].Slot)) });
            Buttons["上一块"] = Buttons["‹ 上一块"]; Buttons["下一块"] = Buttons["下一块 ›"];
            right.Children.Add(nav);
            var close = new Button { Width = 32, Height = 32, Margin = new Thickness(10, 0, 0, 0), Style = (Style)Application.Current.Resources["Btn.Top"] };
            close.Click += (s, e) => ClosePicker();
            close.Loaded += (s, e) => { if (close.Template.FindName("a", close) is Path p) p.Data = Geometry.Parse("M1,1 L11,11 M11,1 L1,11"); };
            Buttons["关闭"] = close;
            right.Children.Add(close);
            DockPanel.SetDock(right, Dock.Right);
            row1.Children.Add(right);
            var title = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            title.Children.Add(Kit.Txt($"第 {d.Slot + 1} 块", 24, "Fg", true, true).Margin(0, 0, 14, 0));
            title.Children.Add(KindPill(cur.Kind).Margin(0, 3, 6, 0));
            if (d.Resource.Length > 0) title.Children.Add(ResPill("◆ " + d.Resource).Margin(0, 3, 6, 0));
            title.Children.Add(Divider());
            title.Children.Add(Fact("格数", $"{d.Cells}"));
            title.Children.Add(Kit.Txt("基础适性", 12.5, "Muted").Margin(18, 4, 8, 0));
            for (int k = 0; k < 3; k++) title.Children.Add(AptChip(k, d.Apt[k]).Margin(0, 2, 4, 0));
            row1.Children.Add(title);

            // ---- 第二行：规划 → 游戏里；本块上限 ----
            var row2 = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            row2.Children.Add(Fact("规划", cur.Kind < 0 ? "不开发" : nowFac?.Name ?? "无设施", cur.Kind >= 0 && nowFac != null ? "Gold" : "Muted", true));
            if (cur.Kind >= 0) row2.Children.Add(Fact("本块上限", _plan.Cap(slot).ToString("N0"), "Fg").Margin(22, 0, 0, 0));
            row2.Children.Add(Fact(NotBuilt ? "完工时" : "游戏里", d.Kind < 0 ? "未开发" : (d.Facility.Length > 0 ? d.Facility : "无设施") + $" · {d.Cap:N0}", "Muted", true).Margin(22, 0, 0, 0));

            // ---- 第三行：相连的格各给这一格什么 ----
            var row3 = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            row3.Children.Add(Kit.Txt(d.Links.Count == 0 ? "不连其它区块" : "相连", 12.5, "Muted").Margin(0, 4, 10, 0));
            var sum = new int[3];
            foreach (int j in d.Links)
            {
                var pj = _plan.Picks.TryGetValue(j, out var q) ? q : DevPlan.Pick.None;
                var fj = _plan.Fac(pj.Fac);
                var r = new StackPanel { Orientation = Orientation.Horizontal };
                r.Children.Add(Kit.Txt($"{j + 1}", 11.5, "Dim").Margin(0, 1, 6, 0));
                r.Children.Add(Kit.Txt(pj.Kind < 0 ? "不开发" : fj?.Name ?? "无设施", 12.5, fj != null ? "Fg" : "Dim", false, true));
                bool any = false;
                for (int t = 0; t < 3; t++)
                    if (fj != null && fj.Adj[t] > 0) { r.Children.Add(Kit.Txt($"{Short[t]}+{fj.Adj[t]}", 12, KindFg[t], true).Margin(7, 0, 0, 0)); sum[t] += fj.Adj[t]; any = true; }
                if (!any) r.Children.Add(Kit.Txt("—", 12, "Dim").Margin(7, 0, 0, 0));
                row3.Children.Add(new Border
                {
                    Background = Kit.B("Bg3"), BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(10, 2, 11, 3), Margin = new Thickness(0, 0, 6, 4), Child = r,
                });
            }
            if (d.Links.Count > 0)
            {
                var tot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 3, 0, 0) };
                tot.Children.Add(Kit.Txt("合计", 12.5, "Muted").Margin(0, 0, 4, 0));
                for (int t = 0; t < 3; t++) tot.Children.Add(Kit.Txt($"{Short[t]}+{sum[t]}", 12.5, sum[t] > 0 ? KindFg[t] : "Dim", true).Margin(6, 0, 0, 0));
                row3.Children.Add(tot);
            }
            var head = new StackPanel();
            // 第二行：规划 / 本块上限 / 游戏里，竖线，相连各格（一行放下，不够再折）
            row2.Margin = new Thickness(0, 2, 0, 0);
            row3.Margin = new Thickness(0, 0, 0, 0);
            var row23 = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 12, 0, 0) };
            DockPanel.SetDock(row2, Dock.Left); row23.Children.Add(row2);
            var dv = Divider(); DockPanel.SetDock(dv, Dock.Left); row23.Children.Add(dv);
            row23.Children.Add(row3);
            head.Children.Add(row1); head.Children.Add(row23);

            // ---- 主体：三栏，每栏两列设施块（每条升级线只列能建到的最高一级）----
            double cardW = Math.Min(1500, Math.Max(900, winW - 64));
            int[] baseT = _plan.Totals();
            int baseTotal = Useful(baseT).Sum();
            var cols = Kit.Cols(Kit.Star, Kit.Px(22), Kit.Star, Kit.Px(22), Kit.Star);
            for (int k = 0; k < 3; k++)
            {
                var col = new StackPanel();
                var tops = Tops(d, k);
                var ch = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 6) };
                var chl = new StackPanel { Orientation = Orientation.Horizontal };
                chl.Children.Add(new Ellipse { Width = 9, Height = 9, Fill = Kit.B(KindFg[k]), Margin = new Thickness(0, 1, 9, 0), VerticalAlignment = VerticalAlignment.Center });
                chl.Children.Add(Kit.Txt(District.KindName(k), 16, KindFg[k], true));
                int nb = d.Links.Sum(j => _plan.Fac(_plan.Picks.TryGetValue(j, out var q2) ? q2.Fac : -1)?.Adj[k] ?? 0);
                chl.Children.Add(Kit.Txt($"适性 {d.Apt[k]}", 12.5, "Muted").Margin(12, 3, 0, 0));
                chl.Children.Add(Kit.Txt(nb > 0 ? $"邻块 +{nb}" : "邻块 +0", 12.5, nb > 0 ? KindFg[k] : "Dim").Margin(10, 3, 0, 0));
                ch.Children.Add(chl);
                var cnt = Kit.Txt($"{tops.Count} 种", 12, "Dim").Margin(0, 4, 0, 0);
                DockPanel.SetDock(cnt, Dock.Right); ch.Children.Add(cnt);
                col.Children.Add(ch);
                col.Children.Add(new Border { Height = 2, Background = Kit.B(KindLine[k]), CornerRadius = new CornerRadius(1), Margin = new Thickness(0, 0, 0, 8) });

                var opts = tops.Select(f => (f, sim: Simulate(slot, new DevPlan.Pick(k, f.Id))))
                    .OrderByDescending(x => x.f.Resource >= 0)   // 要特产的只有这一格能建：排最上面，好找
                    .ThenByDescending(x => Rank(x.sim.totals)).ThenBy(x => Blocked(x.f)).ThenByDescending(x => x.sim.cap).ToList();
                long best = opts.Where(x => !Blocked(x.f)).Select(x => Rank(x.sim.totals)).DefaultIfEmpty(long.MinValue).Max();
                var ug = new StackPanel();
                bool bestTagged = false;
                foreach (var (f, sim) in opts)
                {
                    bool isBest = !bestTagged && !Blocked(f) && Rank(sim.totals) == best;
                    if (isBest) bestTagged = true;
                    ug.Children.Add(Tile(d, k, f, sim, baseT, baseTotal, isBest));
                }
                col.Children.Add(ug);
                // 缺特产建不了的（只列各升级线最高一级），栏底一行
                var missing = _plan.AllFacilities.Where(f => f.IsDistrictFacility && f.Fits(k) && f.Resource >= 0 && f.Resource != d.ResId && f.Id != d.FacId).ToList();
                missing = missing.Where(f => !missing.Any(g => g.Pre == f.Id)).ToList();
                if (missing.Count > 0)
                {
                    var mw = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
                    mw.Children.Add(Kit.Txt("缺特产", 11.5, "Dim").Margin(0, 2, 8, 0));
                    foreach (var f in missing)
                        mw.Children.Add(new Border
                        {
                            BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(8, 0, 8, 1), Margin = new Thickness(0, 0, 4, 4),
                            Child = Kit.Txt($"{f.Name} 需{_plan.Fac(f.Resource)?.Name}", 11.5, "Dim"),
                        });
                    col.Children.Add(mw);
                }
                cols.Children.Add(col.At(0, k * 2));
            }
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(28, 14, 20, 6), Content = cols,
            };

            // ---- 底部：怎么读 + 设为不开发 / 恢复此块 ----
            var foot = new DockPanel { LastChildFill = true };
            var fr = new StackPanel { Orientation = Orientation.Horizontal };
            var none = SmallBtn("设为不开发", () => Choose(DevPlan.Pick.None), null);
            var back = SmallBtn("恢复此块" + (d.Kind < 0 ? "（未开发）" : d.Facility.Length > 0 ? $"（{d.Facility}）" : ""), () => Choose(DevPlan.Current(d)), null);
            back.Margin = new Thickness(8, 0, 0, 0);
            var free = SmallBtn("解除锚定", () => { Anchors.Remove(slot); _lastOutcome = null; ClosePicker(); Changed(); }, null);
            free.Margin = new Thickness(8, 0, 0, 0);
            none.IsEnabled = cur.Kind >= 0 || !Anchors.Contains(slot);
            back.IsEnabled = _plan.Changed(slot) || !Anchors.Contains(slot);
            free.IsEnabled = Anchors.Contains(slot);
            Buttons["设为不开发"] = none; Buttons["恢复此块"] = back; Buttons["解除锚定"] = free;
            fr.Children.Add(none); fr.Children.Add(back); fr.Children.Add(free);
            DockPanel.SetDock(fr, Dock.Right);
            foot.Children.Add(fr);
            var legend = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            void Leg(string mark, string markFg, string text) => legend.Children.Add(Kit.Row(0, Kit.Txt(mark, 12, markFg, true).Margin(0, 0, 5, 0), Kit.Txt(text, 12, "Dim").Margin(0, 0, 18, 0)));   // 一条一块，换行不拆开
            Leg("+369", "KokuFg", "更换后全城三项上限（各封顶 9999）合计的变化");
            Leg("最优", "Gold", Aim.First == DevAim.Sum ? "按合计" : $"按 {DevAim.Name(Aim.First)} → {DevAim.Name(Aim.Second)}");
            Leg("已选 = 锚定", "Gold", "自动规划予以保留，只补全其余的块");
            Leg("▼", "DirtyFg", "负面效果");
            Leg("›", "Muted", "逐级建造，亮色步骤需花费：扩张 / 改类型 3,000，每级 500 / 1,000 / 1,500，更换路线先退回一级");
            foot.Children.Add(legend);

            var grid = Kit.Rows(Kit.Auto, Kit.Auto, Kit.Star, Kit.Auto, Kit.Auto);
            grid.Children.Add(new Border { Padding = new Thickness(28, 16, 20, 12), Child = head }.At(0));
            grid.Children.Add(new Border { Height = 1, Background = Kit.B("Line") }.At(1));
            grid.Children.Add(scroll.At(2));
            grid.Children.Add(new Border { Height = 1, Background = Kit.B("Line") }.At(3));
            grid.Children.Add(new Border { Padding = new Thickness(28, 10, 20, 11), Child = foot }.At(4));

            var card = new Border
            {
                Width = cardW, MaxHeight = Math.Max(500, winH - 40),
                Background = Kit.B("PopBg"), BorderBrush = Kit.B("BorderB"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
                Child = grid, ClipToBounds = false,
            };
            AutomationProperties.SetName(card, $"第 {d.Slot + 1} 块设施");
            return card;
        }

        /// <summary>
        /// 这一格这一类能建的设施里，每条升级线只留能建到的最高一级：下一级要特产而这格没有，就停在这一级（米問屋之类）。
        /// 一级往上可以分几个同级分支（鍛造場 → 工房 / 鐵砲鍛造），能建的分支都列，它们的下一级（鍛造場）就不列。
        /// 只有需特殊条件的分支（鐵砲鍛造需铁炮传来）不算数——条件不一定满足，只靠它挡不住下一级；
        /// 条件一样（教会 → 大圣堂）就只列上一级。现有数据里鍛造場还有工房、工匠館还有别的分支，所以实际上都只列最上面那级。
        /// </summary>
        public List<RawFacility> Tops(District d, int kind)
        {
            var opts = _plan.Options(d, kind, true);
            return opts.Where(f => !opts.Any(g => g.Pre == f.Id && (!Blocked(g) || g.Cond == f.Cond))).ToList();
        }

        static FrameworkElement Fact(string label, string value, string fg = "Fg", bool game = false)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            p.Children.Add(Kit.Txt(label, 12.5, "Muted").Margin(0, 2, 7, 0));
            p.Children.Add(Kit.Txt(value, 14, fg, true, game));
            return p;
        }

        static Border Divider() => new Border { Width = 1, Height = 18, Background = Kit.B("Line"), Margin = new Thickness(10, 3, 18, 0), VerticalAlignment = VerticalAlignment.Center };

        /// <summary>需特殊条件、而条件不算满足的（「铁炮·教会已传入」没勾）。</summary>
        bool Blocked(RawFacility f) => f.Cond != 0 && !_st.PlanGated;

        /// <summary>弹窗里的排序和「最优」：按自动规划的优先顺序比（第一优先 → 第二优先 → 剩下的，各封顶 9999）。</summary>
        long Rank(int[] totals) { var pt = Aim.Points(); return Useful(totals).Select((v, k) => pt[k] * v).Sum(); }

        (int cap, int total, int[] totals) Simulate(int slot, DevPlan.Pick p)
        {
            var keep = _plan.Picks[slot];
            _plan.Picks[slot] = p;
            var t = _plan.Totals();
            var r = (_plan.Cap(slot), Useful(t).Sum(), t);
            _plan.Picks[slot] = keep;
            return r;
        }

        static string CondText(int cond) => cond == 2 ? "需铁炮传来" : cond == 4 ? "需基督教传入" : "需特殊条件";

        /// <summary>
        /// 一个设施（一行，不靠悬停，信息都摆出来；一栏竖着排下来，1580×900 不用滚动就能看完一格的全部设施）：
        /// 第一行 名字（游戏字体）+ 现 / 升级 / 最优 + 加成胶囊（本块、邻块、特产、条件）+ 右边换上后全城合计的变化（大字）；
        /// 第二行 游戏里的效果（▼ 负面）+ 右边本块上限 · 从现状做到它总共花多少；
        /// 第三行（有才显示）升级线（现在建着的 / 已选的标出来）+ 右边各项上限的变化。
        /// </summary>
        Border Tile(District d, int kind, RawFacility f, (int cap, int total, int[] totals) sim, int[] baseT, int baseTotal, bool isBest)
        {
            var pick = new DevPlan.Pick(kind, f.Id);
            var curPick = _plan.Picks[d.Slot];
            bool chosen = curPick.Equals(pick);
            var chain = _plan.Chain(f);
            bool upgradeOfChosen = !chosen && curPick.Kind == kind && chain.Any(x => x.Id == curPick.Fac && x.Id != f.Id);

            // 第一行
            var l1 = new DockPanel { LastChildFill = true };
            int diff = sim.total - baseTotal;
            var delta = chosen ? Kit.Txt("已选", 14, "Gold", true)
                               : Kit.Txt(diff == 0 ? "±0" : diff.ToString("+#,0;−#,0"), 16, diff > 0 ? "KokuFg" : diff < 0 ? "DirtyFg" : "Dim", true, true);
            delta.VerticalAlignment = VerticalAlignment.Center;
            delta.Margin = new Thickness(10, 0, 0, 0);
            DockPanel.SetDock(delta, Dock.Right); l1.Children.Add(delta);
            var left = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            var nm = Kit.Txt(f.Name, 15, chosen ? "Gold" : "Fg", true, true).Margin(0, 0, 2, 0);
            nm.VerticalAlignment = VerticalAlignment.Center;
            left.Children.Add(nm);
            if (f.Id == d.FacId) left.Children.Add(Badge("现", "Bg3", "Muted", "BorderB"));
            if (upgradeOfChosen) left.Children.Add(Badge("升级", "Bg3", "Gold", "HeadLine"));
            if (isBest) left.Children.Add(Badge("最优", "HeadA", "Gold", "HeadLine"));
            var chips = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            if (f.Self[kind] > 0) chips.Children.Add(Chip($"本块 +{f.Self[kind]}", KindBg[kind], KindFg[kind], KindLine[kind]));
            if (f.Adj.Any(v => v > 0))
            {
                // 给相连各格的加成合成一个胶囊：「邻块 石+1 商+1」，每项用类型色
                var adj = new StackPanel { Orientation = Orientation.Horizontal };
                adj.Children.Add(Kit.Txt("邻块", 11.5, "Muted"));
                for (int t = 0; t < 3; t++)
                    if (f.Adj[t] > 0) adj.Children.Add(Kit.Txt($"{Short[t]}+{f.Adj[t]}", 11.5, KindFg[t], true).Margin(5, 0, 0, 0));
                chips.Children.Add(new Border
                {
                    BorderBrush = Kit.B("BorderB"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(8, 0, 8, 1), Margin = new Thickness(0, 0, 5, 0), Child = adj,
                });
            }
            if (f.Resource >= 0) chips.Children.Add(Chip("◆ " + (_plan.Fac(f.Resource)?.Name ?? ""), "ResBg", "ResFg", "ResLine"));
            if (Blocked(f)) chips.Children.Add(Chip(CondText(f.Cond), "DirtyBg", "DirtyFg", "DirtyLine"));
            if (chips.Children.Count == 0) chips.Children.Add(Kit.Txt("不加适性", 11.5, "Dim"));
            left.Children.Add(chips);
            l1.Children.Add(left);

            // 第二行：效果 | 本块 · 费用
            var l2 = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 4, 0, 0) };
            var nums = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 0, 0, 0) };
            nums.Children.Add(Kit.Txt("本块", 11.5, "Dim").Margin(0, 1, 4, 0));
            nums.Children.Add(Kit.Txt(sim.cap.ToString("N0"), 12.5, "Fg", true));
            nums.Children.Add(Kit.Txt("费用", 11.5, "Dim").Margin(10, 1, 4, 0));
            nums.Children.Add(Kit.Txt(_plan.CostOf(d, pick).ToString("N0"), 12.5, "Fg", true));
            DockPanel.SetDock(nums, Dock.Right); l2.Children.Add(nums);
            var effs = new WrapPanel();
            foreach (var e in f.Effects)
            {
                var key = RawFacility.EffectKey(e);
                bool neg = RawFacility.IsNegative(key);
                var one = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 0) };
                one.Children.Add(Kit.Txt(neg ? "▼" : "•", 10.5, neg ? "DirtyFg" : "Muted", true).Margin(0, 1, 5, 0));
                var et = Kit.Txt(e.TrimEnd('。'), 12, neg ? "DirtyFg" : "Fg");
                et.TextTrimming = TextTrimming.None;
                one.Children.Add(et);
                effs.Children.Add(one);
            }
            if (f.Effects.Count == 0) effs.Children.Add(Kit.Txt("无其他效果", 11.5, "Dim"));
            l2.Children.Add(effs);

            var st = new StackPanel();
            st.Children.Add(l1); st.Children.Add(l2);

            // 第三行：升级线 | 各项上限变化
            int[] useSim = Useful(sim.totals), useBase = Useful(baseT);
            var kinds = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0) };
            if (!chosen)
                for (int t = 0; t < 3; t++)
                {
                    int dt = useSim[t] - useBase[t];
                    if (dt != 0) kinds.Children.Add(Kit.Txt($"{Short[t]} {dt:+#,0;−#,0}", 11.5, dt > 0 ? KindFg[t] : "DirtyFg", true).Margin(8, 0, 0, 0));
                }
            // 要花钱的步骤亮、已经有的灰：扩张 › 工匠館 › 教會 › 大聖堂
            int done = _plan.StepsDone(d, pick);
            bool same = pick.Equals(DevPlan.Current(d));
            string first = same || kind == d.Kind && (d.FacId < 0 || done > 0) ? "" : d.Kind < 0 ? "扩张" : kind != d.Kind ? "改类型" : "退回";
            if (chain.Count > 1 || first.Length > 0 || kinds.Children.Count > 1)
            {
                var l3 = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 3, 0, 0) };
                if (kinds.Children.Count > 1) { DockPanel.SetDock(kinds, Dock.Right); l3.Children.Add(kinds); }
                var path = new WrapPanel();
                void Step(string text, string fg)
                {
                    if (path.Children.Count > 0) path.Children.Add(Kit.Txt("›", 11.5, "Dim").Margin(5, 0, 5, 0));
                    path.Children.Add(Kit.Txt(text, 11.5, fg));
                }
                if (first.Length > 0) Step(first, "DirtyFg");
                for (int i = 0; i < chain.Count; i++)
                {
                    var x = chain[i];
                    bool last = i == chain.Count - 1;
                    string mark = x.Id == d.FacId && kind == d.Kind && !last ? "（现）" : x.Id == curPick.Fac && curPick.Kind == kind && !last ? "（已选）" : "";
                    Step(x.Name + mark, mark.Length > 0 ? "Gold" : same || i < done ? "Dim" : "Fg");
                }
                l3.Children.Add(path);
                st.Children.Add(l3);
            }

            var box = new Border
            {
                Padding = new Thickness(12, 7, 12, 8), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 6),
                Background = chosen ? Kit.B("Head") : Kit.B("Bg4"), BorderBrush = chosen ? Kit.B("Gold") : Kit.B("Line"), BorderThickness = new Thickness(chosen ? 1.5 : 1),
                Child = st, Tag = pick, Cursor = Cursors.Hand,
            };
            AutomationProperties.SetName(box, f.Name);
            if (!chosen)
            {
                box.MouseEnter += (s, e) => { box.BorderBrush = Kit.B("HeadLine"); box.Background = Kit.B("Bg3"); };
                box.MouseLeave += (s, e) => { box.BorderBrush = Kit.B("Line"); box.Background = Kit.B("Bg4"); };
            }
            box.MouseLeftButtonUp += (s, e) => Choose(pick);
            Tiles.Add(box);
            return box;
        }

        static Border Badge(string text, string bg, string fg, string line) => new Border
        {
            Background = Kit.B(bg), BorderBrush = Kit.B(line), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
            Padding = new Thickness(4, 0, 4, 1), Margin = new Thickness(7, 3, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = Kit.Txt(text, 10.5, fg),
        };

        static Border Chip(string text, string bg, string fg, string line) => new Border
        {
            Background = bg == null ? Brushes.Transparent : Kit.B(bg), BorderBrush = Kit.B(line), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5), Padding = new Thickness(8, 0, 8, 1), Margin = new Thickness(0, 0, 5, 3),
            Child = Kit.Txt(text, 11.5, fg),
        };

        static Border AptChip(int k, int v) => new Border
        {
            BorderBrush = Kit.B(KindLine[k]), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 0, 6, 1),
            Child = Kit.Txt($"{Short[k]} {v}", 12.5, KindFg[k]), VerticalAlignment = VerticalAlignment.Center,
        };

        /// <summary>弹窗里点了一个设施 / 设为不开发 / 恢复此块：这一格换上它并锚定（自动规划不再动它），关掉弹窗。</summary>
        public void Choose(DevPlan.Pick p)
        {
            if (_sel is int slot && (!_plan.Picks[slot].Equals(p) || !Anchors.Contains(slot)))
            {
                _plan.Picks[slot] = p;
                Anchors.Add(slot);
                _lastOutcome = null;
                ClosePicker();
                Changed();
            }
            else ClosePicker();
        }

        static readonly string[] Short = { "石", "商", "兵" };

        // ================= 刷新 =================
        void Changed()
        {
            // 只记和现状不同的格：其余的（锚定着现状的也算）跟着游戏走，游戏里建了新设施、按 F5 后不会被当成「改动」
            Saved[_castle] = _plan.Picks.Where(p => _plan.Changed(p.Key)).ToDictionary(p => p.Key, p => p.Value);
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
                    // 和现状比：同类型写增减（相邻块换设施也会变）；新开发 / 换类型 / 不开发了写一个字
                    c.Delta.Text = p.Kind < 0 ? (d.Kind >= 0 ? "撤" : "") : d.Kind < 0 ? "新" : p.Kind != d.Kind ? "改" : diff == 0 ? "" : diff.ToString("+#,0;−#,0");
                    c.Delta.Foreground = Kit.B(p.Kind == d.Kind && diff < 0 || p.Kind < 0 ? "DirtyFg" : "KokuFg");
                    var pf = _plan.Fac(p.Fac);
                    bool pin = Anchors.Contains(d.Slot);
                    c.Pin.Content = pin ? Kit.Pill("锚定", "Bg3", "Gold", "HeadLine") : null;
                    c.Fac.Text = p.Kind < 0 ? (pin || d.Kind < 0 && !_plan.Changed(d.Slot) ? "不开发" : "未规划") : pf?.Name ?? "无设施";
                    c.Fac.Foreground = Kit.B(pf != null ? (_plan.Changed(d.Slot) ? "Gold" : "Fg") : "Dim");
                    c.Was.Text = _plan.Changed(d.Slot) ? "原 " + (d.Kind < 0 ? "未开发" : d.Facility.Length > 0 ? d.Facility : "无设施") : "";
                    c.Fac.FontWeight = FontWeights.SemiBold;
                    c.Apt.Text = p.Kind < 0 ? BaseAptText(d) : $"{d.Cells} 格 · 适性 {d.Apt[p.Kind]}" + Plus(_plan.Bonus(d.Slot, p.Kind));
                }
                else
                {
                    c.Kind.Content = KindPill(d.Kind);
                    c.Pin.Content = null;
                    c.Cap.Text = d.Cap > 0 ? d.Cap.ToString("N0") : "";
                    c.Fac.Text = d.Facility.Length > 0 ? d.Facility : d.Kind == District.Undeveloped ? BestFit(d) : "无设施";
                    c.Fac.Foreground = Kit.B(d.Facility.Length > 0 ? "Fg" : "Dim");
                    c.Was.Text = "";
                    c.Apt.Text = d.Cells <= 0 ? "" : d.Kind < 0 ? BaseAptText(d) : $"{d.Cells} 格 · 适性 {d.Apt[d.Kind]}" + Plus(d.Inc[d.Kind]);
                }
                c.Prog.Content = PlanMode ? null : Progress(d);
                c.Prog.Visibility = c.Prog.Content == null ? Visibility.Collapsed : Visibility.Visible;
                c.Was.Visibility = c.Was.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            if (PlanMode) { FillSummary(); _map.InvalidateVisual(); }
            Highlight();
        }

        UpState Up(District d) => _st.UpOf(_me, d);

        /// <summary>开发度细条 + 两道门槛 + 尚缺多少到下一级、最后能到什么。到顶的整块变暗。门槛读自游戏参数。</summary>
        FrameworkElement Progress(District d)
        {
            if (d.Kind < 0 || d.Cap <= 0) return null;
            var u = Up(d); var p = _st.Tables.Params;
            var g = Kit.Cols(Kit.Auto, Kit.Star);
            g.Children.Add(Kit.Txt(u.Text.Length > 0 ? u.Text : "", 12, u.Top ? "Dim" : u.Building ? "DirtyFg" : "Live", u.Left > 0 && !u.Building).At(0, 0));
            g.Children.Add(new TextBlock { Text = u.Percent + "%", FontFamily = Parts.NumFont, FontSize = 12.5, Foreground = Kit.B(u.Left > 0 ? "Fg" : "Dim"), HorizontalAlignment = HorizontalAlignment.Right }.At(0, 1));
            var bar = new Grid { Height = 5, Margin = new Thickness(0, 3, 0, 0) };
            bar.Children.Add(new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Background = Kit.B("BarTrack") });
            var fill = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Background = Kit.B(u.Left > 0 ? "Live" : "BorderB"), HorizontalAlignment = HorizontalAlignment.Left };
            bar.Children.Add(fill);
            var ticks = p == null || u.Left == 0 ? new Border[0] : new[] { p.Up2, p.Up3 }.Select(v => new Border { Width = 1.5, Background = Kit.B("Muted"), HorizontalAlignment = HorizontalAlignment.Left, Tag = v }).ToArray();
            foreach (var k in ticks) bar.Children.Add(k);
            bar.SizeChanged += (s, e) => { fill.Width = bar.ActualWidth * Math.Min(100, u.Percent) / 100; foreach (var k in ticks) k.Margin = new Thickness(bar.ActualWidth * (int)k.Tag / 100, 0, 0, 0); };
            var body = new StackPanel { Children = { g, bar } };
            if (u.Left > 0) body.Children.Add(Kit.Txt($"可升级 {u.Left} 级，可到 " + string.Join(" / ", u.Best.Select(f => f.Name)), 12, "Muted").Margin(0, 3, 0, 0));
            return body;
        }

        static string Plus(int inc) => inc > 0 ? " · 设施加成 +" + inc : "";

        /// <summary>未开发的格：基础适性最高的类型（并列都写），「适合 商业」。</summary>
        static string BestFit(District d)
        {
            if (d.Cells <= 0) return "";
            int m = d.Apt.Take(3).Max();
            return "适合 " + string.Join(" / ", Enumerable.Range(0, 3).Where(k => d.Apt[k] == m).Select(District.KindName));
        }
        static string BaseAptText(District d) => d.Cells <= 0 ? "" : $"{d.Cells} 格 · 适性 石{d.Apt[0]} 商{d.Apt[1]} 兵{d.Apt[2]}";

        /// <summary>卡片边框：悬停的格和它相连的 = 金；弹窗正在编辑的 = 金边深金底；改过的 = 橙边。</summary>
        void Highlight()
        {
            var hot = _hot is int s0 ? _ds.FirstOrDefault(x => x.Slot == s0) : null;
            foreach (var kv in _cards)
            {
                bool sel = PlanMode && kv.Key == _sel;
                bool on = hot != null && (kv.Key == hot.Slot || hot.Links.Contains(kv.Key));
                bool changed = PlanMode && _plan.Changed(kv.Key);
                kv.Value.Box.BorderBrush = Kit.B(on || sel ? "Gold" : changed ? "DirtyLine" : !PlanMode && Up(_ds.First(x => x.Slot == kv.Key)).Left > 0 ? "KokuLine" : "Line");
                kv.Value.Box.Background = sel ? Kit.B("HeadA") : hot != null && kv.Key == hot.Slot ? Kit.B("Head") : _idle;
            }
            if (_map != null) _map.Hot = _hot;
        }

        static readonly string[] KindBg = { "KokuBg", "ComBg", "RearBg" }, KindFg = { "KokuFg", "Gold", "RearFg" }, KindLine = { "KokuLine", "ComLine", "RearLine" };
        public static Border KindPill(int kind) => kind >= 0 && kind < 3
            ? Kit.Pill(District.KindName(kind), KindBg[kind], KindFg[kind], KindLine[kind])
            : Kit.Pill(District.KindName(kind), "Bg3", "Dim", "BorderB");
        public static Border ResPill(string res) => Kit.Pill(res, "ResBg", "ResFg", "ResLine");
    }
}
