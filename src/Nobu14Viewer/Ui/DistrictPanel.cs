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
    /// 规划、锚定、优先顺序改了立即存档（Store.SavePlotPlan，Ctrl+Z 撤销），不写游戏。
    /// </summary>
    public sealed class DistrictPanel : StackPanel
    {
        static bool _planMode;   // 看现状还是规划：换一座城也沿用
        readonly PlotPlan _saved;
        readonly Store _st;      // 两个选项（所有城共用、存档）在这里

        /// <summary>区块地图高度：10 格的城每格约 70 px 宽，标注放得下；右边卡片两排比它矮。</summary>
        public const double MapHeight = 360;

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
        public TextView CapOf(int slot) => _cards[slot].Cap;
        public readonly List<Border> Tiles = new List<Border>();
        /// <summary>锚定的格（自己在弹窗里选的；自动规划不动它们）。</summary>
        public HashSet<int> Anchors => _saved.Pins;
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
            public Border Kind, Pin; public ContentControl Prog;
            public TextView Cap, Delta, Fac, Was, Apt;
        }

        public DistrictPanel(Castle c, Store st, string role)
        {
            _st = st;
            var tables = st.Tables;
            _role = role;
            _me = c; _saved = st.PlotPlanOf(c);
            _ds = c.Districts;
            _plan = new DevPlan(_ds, tables?.Facilities, _saved.Picks);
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
            Children.Clear(); _sum = null;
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
            // 一行最多五张；窗口窄就少排几张，一张至少 150，字才放得下
            grid.SizeChanged += (s, e) => { int per = Math.Max(2, Math.Min(5, (int)(grid.ActualWidth / 150))); if (grid.Columns != per) grid.Columns = per; };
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
                var seg = Segment(new (string, string, Action)[] { ("现状", "查看游戏中当前的区块", () => SetMode(false)), ("规划", "为每块选择设施，计算建成后的开发值上限（自动保存，不写入游戏）", () => SetMode(true)) });
                SegLook(Buttons["现状"], !_planMode); SegLook(Buttons["规划"], _planMode);
                // 看现状时也看得出这座城排过规划
                if (!_planMode && _plan.ChangedCount is int made && made > 0) Buttons["规划"].Content = $"规划 {made} 块";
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
                b.Height = 26; b.MinWidth = 46; b.FontSize = 13; b.BorderThickness = new Thickness(0);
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
        Button Toggle(string key, string text, Func<bool> get, Action flip, string tip, List<Action> looks = null)
        {
            var b = Kit.Btn(text, () => { }, "Btn.Small", tip);
            b.Height = 24; b.FontSize = 13; b.Padding = new Thickness(9, 0, 10, 0);
            void Look()
            {
                bool on = get();
                var label = (on ? Marks.On : Marks.Off) + " " + text;   // 关着也画个空框：只变灰看不出它是「关」还是个普通按钮
                if (b.Content is StackPanel sp && sp.Children.Count > 1 && sp.Children[1] is TextView inner) inner.Text = label; else b.Content = label;
                b.Background = on ? Kit.B("Head") : Brushes.Transparent;
                b.BorderBrush = on ? Kit.B("HeadLine") : Kit.B("BorderB");
                b.Foreground = on ? Kit.B("Gold") : Kit.B("Muted");
            }
            b.Click += (s, e) => { flip(); Look(); };
            Look(); looks?.Add(Look);
            Buttons[key] = b;
            return b;
        }

        static Button SmallBtn(string text, Action click, string tip, string style = "Btn.Ghost")
        {
            var b = Kit.Btn(text, click, style, tip);
            b.Height = 28; b.FontSize = 13; b.Padding = new Thickness(12, 0, 12, 0);
            return b;
        }

        // ================= 汇总卡 =================
        // 控件建一次，规划、优先顺序、锚定变了只换内容（Redo）
        sealed class Sum { public readonly StackPanel[] Kpi = new StackPanel[3]; public StackPanel Changes, Auto; public WrapPanel Pins; public TextView Status; public Button Clear, Only, Reset, Other; public StackPanel OtherRow; public readonly List<Action> Look = new List<Action>(); public Grid Top; }
        Sum _sum;
        static readonly int[] Order = { District.Koku, District.Commerce, District.Barrack, DevAim.Sum };
        void BuildSummary()
        {
            var z = _sum = new Sum(); var g = z.Top = Kit.Cols(Kit.Auto, Kit.Auto, Kit.Auto, Kit.Auto, Kit.Star, Kit.Auto); g.RowDefinitions.Add(new RowDefinition()); g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int k = 0; k < 3; k++) { z.Kpi[k] = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MinWidth = 150 }; g.Children.Add((k == 0 ? (UIElement)z.Kpi[k] : Sep(z.Kpi[k])).At(0, k)); }
            z.Changes = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MinWidth = 110 }; g.Children.Add(Sep(z.Changes).At(0, 3));

            // 自动规划：第一优先 + 第二优先 + 按钮（换优先、换选项都不动规划，点「自动规划」才排）；下一行两个开关 + 清空 / 恢复
            var auto = z.Auto = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            var t1 = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0, 6) };
            t1.Children.Add(Kit.Txt("第一优先", 12, "Muted").Margin(0, 6, 8, 0));
            t1.Children.Add(Segment(Order.Select(k => (DevAim.Name(k), (string)null, (Action)(() => SetAim(k == Aim.First ? Aim.WithRate(0) : new DevAim(k, NextOf(k)))))).ToArray(), "一:"));
            t1.Children.Add(Kit.Txt("第二优先", 12, "Muted").Margin(14, 6, 8, 0));
            t1.Children.Add(Segment(Order.Select(k => (DevAim.Name(k), (string)null, (Action)(() => SetAim(new DevAim(Aim.First, k))))).ToArray(), "二:"));
            foreach (int k in Order) Buttons["一:" + DevAim.Name(k)].MinWidth = Buttons["二:" + DevAim.Name(k)].MinWidth = 42;
            var run = Kit.Btn("自动规划", () => Auto(Aim), "Btn.Primary", null); run.Height = 30; run.FontSize = 13; run.Padding = new Thickness(14, 0, 14, 0); run.Margin = new Thickness(14, 0, 0, 0);
            Buttons["自动规划"] = run; t1.Children.Add(run); auto.Children.Add(t1);
            var t2 = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            // 两个选项：所有城共用、立即存档
            Button Opt(string text, Func<bool> get, Action flip) => Toggle(text, text, get, () => { flip(); _st.PersistPlanOptions(); FillSummary(); }, null, z.Look);
            t2.Children.Add(Opt("铁炮·教会已传入", () => _st.PlanGated, () => _st.PlanGated = !_st.PlanGated));
            t2.Children.Add(Opt("兵舍不超过石高", () => _st.PlanLink, () => _st.PlanLink = !_st.PlanLink).Margin(6, 0, 0, 0));
            Button Small(string key, string text, double left, Action act) { var b = SmallBtn(text, act, null); b.Height = 24; b.FontSize = 13; b.Padding = new Thickness(10, 0, 10, 0); b.Margin = new Thickness(left, 0, 0, 0); Buttons[key] = b; t2.Children.Add(b); return b; }
            z.Clear = Small("清空规划", "清空规划", 8, () => { _plan.Clear(); Anchors.Clear(); _lastOutcome = null; Changed(); });
            z.Only = Small("只留锚定", "只留锚定", 6, () => { foreach (var x in _ds) if (!Anchors.Contains(x.Slot)) _plan.Picks[x.Slot] = DevPlan.Pick.None; _lastOutcome = null; Changed(); });
            z.Reset = Small("恢复现状", NotBuilt ? "恢复完工时" : "恢复现状", 6, () => { _plan.Reset(); Anchors.Clear(); Anchors.UnionWith(_plan.Built); _lastOutcome = null; Changed(); });
            auto.Children.Add(t2); g.Children.Add(auto.At(0, 5));
            // 窗口窄、一行放不下：操作这一块挪到下一行，不然「自动规划」会被切在外面
            void Fold()
            {
                bool low = g.Children.Cast<UIElement>().Sum(x => x.DesiredSize.Width) + 12 > g.ActualWidth; if (g.ActualWidth <= 0 || low == (Grid.GetRow(auto) == 1)) return;
                Grid.SetRow(auto, low ? 1 : 0); Grid.SetColumn(auto, low ? 0 : 5); Grid.SetColumnSpan(auto, low ? 6 : 1); auto.Margin = new Thickness(0, low ? 12 : 0, 0, 0);
            }
            g.SizeChanged += (s, e) => Fold(); foreach (var p in z.Kpi.Append(z.Changes)) p.SizeChanged += (s, e) => Fold();

            // 第二行：锚定的格（自己在弹窗里选的，自动规划不动它们）+ 上次自动规划的结果
            z.Status = Kit.Txt("", 11.5, "Dim").Margin(12, 0, 0, 0); z.OtherRow = new StackPanel { Orientation = Orientation.Horizontal };
            z.Other = SmallBtn("", () => Auto(Aim.WithRate(Aim.Rate == 0 ? LeastRate(Aim) : 0)), null, "Btn.Small"); z.Other.Content = z.OtherRow; z.Other.Height = 24; z.Other.Padding = new Thickness(10, 0, 10, 0); z.Other.Margin = new Thickness(10, 0, 0, 0); AutomationProperties.SetName(z.Other, "其他方案");
            z.Pins = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            var left = Kit.Cols(Kit.Auto, Kit.Star); left.Children.Add(Kit.Txt("锚定", 12, "Muted").Margin(0, 0, 12, 0).At(0, 0)); left.Children.Add(z.Pins.At(0, 1));
            var row2 = new Ends(left, new Thickness(0, 12, 0, 0)); row2.Right.Children.Add(z.Other); row2.Right.Children.Add(z.Status);
            _summary.Background = Kit.B("Bg2"); _summary.BorderBrush = Kit.B("Line"); _summary.BorderThickness = new Thickness(1); _summary.CornerRadius = new CornerRadius(10); _summary.Padding = new Thickness(18, 12, 16, 10);
            _summary.Child = new StackPanel { Children = { g, new Border { Height = 1, Background = Kit.B("Line"), Margin = new Thickness(0, 12, 0, 0) }, row2 } };
        }

        void FillSummary()
        {
            if (_sum == null) BuildSummary(); var z = _sum; var aim = Aim;
            int[] now = DevPlan.CurrentTotals(_ds), plan = _plan.Totals(), usePlan = Useful(plan), useNow = Useful(now);
            for (int k = 0; k < 3; k++) Kpi(z.Kpi[k], k, plan[k], now[k], usePlan[k], usePlan[k] - useNow[k]);

            int n = _plan.ChangedCount, cost = _plan.TotalCost(), rezone = _ds.Count(d => _plan.Picks[d.Slot].Kind >= 0 && _plan.Picks[d.Slot].Kind != d.Kind);
            // 规划开的地比现在的人口能开的多：写明要涨到多少人口
            int plots = _ds.Count(d => _plan.Picks[d.Slot].Kind >= 0), need = _st.Tables.Params?.PopFor(plots) ?? 0;
            Redo.Fill(z.Changes, r =>
            {
                r.Txt("改动", 12, "Muted"); r.Row(default, x => { x.Txt(n.ToString(), 22, n > 0 ? "DirtyFg" : "Dim", true, true); x.Txt(" 块", 13, "Muted", m: Redo.M(2, 6, 0, 0)); });
                r.Txt(n == 0 ? (NotBuilt ? "与完工时一致" : "与游戏现状一致") : $"总费用 {cost:N0}" + (rezone > 0 ? $" · 扩张 / 改类型 {rezone} 块" : ""), 11.5, "Dim");
                if (plots > _ds.Count(d => d.Kind >= 0)) r.Txt(need <= _me.Population ? $"扩张到 {plots} 块，人口已足" : $"扩张到 {plots} 块需人口 {need:N0}，尚缺 {need - _me.Population:N0}", 11.5, need <= _me.Population ? "Live" : "DirtyFg", m: Redo.M(0, 2, 0, 0));
            });

            foreach (int k in Order)
            {
                Button b1 = Buttons["一:" + DevAim.Name(k)], b2 = Buttons["二:" + DevAim.Name(k)]; SegLook(b1, aim.First == k); SegLook(b2, aim.First != DevAim.Sum && aim.Second == k);
                b2.IsEnabled = aim.First != DevAim.Sum && aim.First != k;   // 第一优先按合计时没有第二；和第一相同的不能选
            }
            foreach (var look in z.Look) look();
            z.Clear.IsEnabled = _ds.Any(x => _plan.Picks[x.Slot].Kind >= 0) || Anchors.Count > 0;
            z.Only.IsEnabled = Anchors.Count > 0 && _ds.Any(x => !Anchors.Contains(x.Slot) && _plan.Picks[x.Slot].Kind >= 0);
            z.Reset.IsEnabled = n > 0 || !Anchors.SetEquals(_plan.Built);

            z.Status.Text = OutcomeText(); z.Status.Foreground = Kit.B(Stale ? "DirtyFg" : "Dim");
            bool swap = _lastOutcome != null && !Stale && _other != null; z.Other.Visibility = swap ? Visibility.Visible : Visibility.Collapsed;
            if (swap) { Buttons["其他方案"] = z.Other; FillSwap(z.OtherRow, aim.Rate == 0 ? "备选" : "换回", _other); } else Buttons.Remove("其他方案");   // 不一定有，按这次画的算
            var pinned = _ds.Where(x => Anchors.Contains(x.Slot)).ToList(); Buttons.Remove("全部解除");
            Redo.Fill(z.Pins, r =>
            {
                if (pinned.Count == 0) { r.Txt(NotBuilt ? "自动规划会重排所有未锚定的块。指定设施：点该块自行选择，选过的会锚定。" : "自动规划会重排所有未锚定的块。保留现有设施：点「恢复现状」；指定设施：点该块自行选择。两者都会锚定。", 12, "Dim"); return; }
                foreach (var x in pinned)
                {
                    var p = _plan.Picks[x.Slot];
                    r.Box("Bg3", "HeadLine", 5, Redo.M(9, 1, 10, 2), Redo.M(0, 2, 6, 2), q => { q.Txt((x.Slot + 1).ToString(), 12, "Dim", true, m: Redo.M(0, 0, 6, 0)); q.Txt(p.Kind < 0 ? "不开发" : _plan.Fac(p.Fac)?.Name ?? "无设施", 12.5, p.Kind >= 0 ? KindFg[p.Kind] : "Muted", true, true); });
                }
                Buttons["全部解除"] = r.Next("解除", () => { var b = SmallBtn("全部解除", () => { Anchors.Clear(); _lastOutcome = null; Changed(); }, null); b.Height = 22; b.FontSize = 13; b.Padding = new Thickness(8, 0, 8, 0); b.Margin = new Thickness(2, 2, 0, 2); return b; });
            });
        }

        string OutcomeText()
        {
            var o = _lastOutcome;
            if (Anchors.Count == _ds.Count) return "所有区块均已锚定，没有可重排的区块：请先解除锚定，或「清空规划」";
            if (o == null) return _saved.Aim != null || _role == null ? "" : $"{(_role == "front" ? "前线" : "后方")}默认 {DevAim.Name(Aim.First)} → {DevAim.Name(Aim.Second)}";
            if (Stale) return "优先顺序或选项已更改，点「自动规划」重新计算";
            var s = $"已是最优 · {o.Ms:0.#} ms";
            if (o.Dropped.Count > 0) s += " · 无法满足：" + string.Join("、", o.Dropped);
            return s;
        }

        /// <summary>一项上限：类型小字、建完后的大数字和增减、现在的值；超过 9999 的写溢出多少（不算数）。</summary>
        void Kpi(StackPanel host, int k, int plan, int now, int shown, int diff)
        {
            var aim = Aim;
            Redo.Fill(host, r =>
            {
                r.Row(default, x => { x.Txt(District.KindName(k) + "上限", 12, KindFg[k]); if (aim.First != DevAim.Sum && (aim.First == k || aim.Second == k)) x.Txt(aim.First == k ? "第一优先" : "第二优先", 11, "Dim", m: Redo.M(7, 1, 0, 0)); });
                r.Row(default, x => { x.Txt(shown.ToString("N0"), 22, "Fg", true, true); if (diff != 0) x.Txt(diff.ToString("+#,0;−#,0"), 13, diff > 0 ? "KokuFg" : "DirtyFg", true, m: Redo.M(8, 6, 0, 0)); });
                if (shown < plan && shown < DevPlan.HardCap) r.Txt($"以石高为限 · 超出 {plan - shown:N0} 无效", 11.5, "DirtyFg");
                else if (plan > DevPlan.HardCap) r.Txt($"已满 · 溢出 {plan - DevPlan.HardCap:N0}", 11.5, "KokuFg"); else r.Txt($"{NowWord} {now:N0}", 11.5, "Dim");
            });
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
        public DevAim Aim => (_saved.Aim is DevAim a ? a : _role == "front" ? Store.FrontAim
            : _role == "rear" ? Store.RearAim : DevAim.Total).WithLink(_st.PlanLink);
        /// <summary>三项里真正算数的部分（各封顶 9999；开着「兵舍不超过石高」时兵舍还不超过石高）。</summary>
        int[] Useful(int[] totals) => Aim.Useful(totals);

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
        void SetAim(DevAim aim) { _saved.Aim = aim; _st.SavePlotPlan(_me, _saved); FillSummary(); }

        (DevAim aim, bool gated) _lastFor;
        /// <summary>现在的规划是按别的优先顺序 / 选项排的（换回去就不算）。</summary>
        bool Stale => _lastOutcome != null && !_lastFor.Equals((Aim, _st.PlanGated));

        void Auto(DevAim aim)
        {
            aim = aim.WithLink(_st.PlanLink);
            if (!aim.Equals(Aim)) _saved.Aim = aim;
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
        void FillSwap(StackPanel host, string text, int[] to)
        {
            var aim = Aim; int[] now = Useful(_plan.Totals()), then = Useful(to);
            Redo.Fill(host, r =>
            {
                r.Txt(text, 12, "Muted", m: Redo.M(0, 0, 4, 0));
                foreach (int k in Enumerable.Range(0, 3).OrderBy(k => k == aim.First ? 0 : k == aim.Second ? 1 : 2))
                { int d = then[k] - now[k]; if (d == 0) continue; r.Txt(District.KindName(k), 12, KindFg[k], m: Redo.M(12, 0, 5, 0)); r.Txt(d.ToString("+#,0;−#,0"), 12.5, d > 0 ? "KokuFg" : "DirtyFg", true); }
            });
        }

        // ================= 卡片 =================
        Border MakeCard(District d)
        {
            var c = new Card { Kind = Kit.Pill("") };
            var top = new DockPanel { LastChildFill = false };
            top.Children.Add(Kit.Txt((d.Slot + 1).ToString(), 12.5, "Dim", true).Margin(0, 1, 7, 0));
            top.Children.Add(c.Kind);
            c.Pin = Kit.Pill("锚定", "Bg3", "Gold", "HeadLine"); c.Pin.Margin = new Thickness(5, 0, 0, 0);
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
            c.Apt = Kit.Txt("", 12, "Muted").Wrap().Margin(0, 7, 0, 0);
            st.Children.Add(c.Apt);
            c.Prog = new ContentControl { Focusable = false, Margin = new Thickness(0, 7, 0, 1) };
            st.Children.Add(c.Prog);
            st.Children.Add(Kit.Txt(d.Links.Count == 0 ? "不连其它区块" : "相连 " + string.Join(" · ", d.Links.Select(j => j + 1)), 12, "Dim").Wrap().Margin(0, 3, 0, 0));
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
            var v = _pickers.GetValue(host, _ => new Picker()); v.Of = this; v.Slot = slot; FillPicker(v, slot, win.ActualWidth, win.ActualHeight); PickerCard = v.Card;
            foreach (var (k, b) in v.Buttons) Buttons[k] = b;
            LastBuildMs = sw.Elapsed.TotalMilliseconds;
            host.Show(v.Shell, () =>
            {
                _sel = null;
                PickerCard = null;
                Tiles.Clear();
                if (_map != null) _map.Selected = null;
                Highlight();
            }, keep: true);
        }

        void ClosePicker() => ModalHost.Of(this)?.Close();

        /// <summary>
        /// 弹窗的控件：整个窗口就一套，关了藏着，换一格、换一座城只换内容。Of = 现在替哪个面板开着。
        /// </summary>
        sealed class Picker
        {
            public DistrictPanel Of; public int Slot;
            public readonly Grid Shell = new Grid(); public readonly Border Card; public readonly (string, Button)[] Buttons;
            public readonly StackPanel Title = Across(), Facts = Across(), Legend1 = Across(); public readonly WrapPanel Links = new WrapPanel(), Legend = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            public readonly StackPanel[] Head = new StackPanel[3], Tiles = new StackPanel[3]; public readonly TextView[] Count = new TextView[3]; public readonly WrapPanel[] Lack = new WrapPanel[3]; public readonly Button None, Back, Free; public readonly ScrollViewer Scroll;
            static StackPanel Across() => new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            public Picker()
            {
                // ---- 头部第一行：第几格 + 规划类型 + 特产 + 格数 / 适性；右边 上一块 / 下一块 / 关闭 ----
                void Step(int by) { var ds = Of._ds; int i = ds.FindIndex(x => x.Slot == Slot); Of.OpenPicker(ds[(i + by + ds.Count) % ds.Count].Slot); }
                Button Nav(string text, int by) { var b = Kit.Btn(text, () => Step(by), "Btn.Small"); b.Height = 26; b.MinWidth = 46; b.FontSize = 13; b.BorderThickness = new Thickness(0); b.Margin = new Thickness(by < 0 ? 0 : 2, 0, 0, 0); SegLook(b, false); return b; }
                Button prev = Nav("‹ 上一块", -1), next = Nav("下一块 ›", 1);
                var nav = new Border { Background = Kit.B("Bg3"), BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7), Padding = new Thickness(2), VerticalAlignment = VerticalAlignment.Center, Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { prev, next } } };
                var close = new Button { Width = 32, Height = 32, Margin = new Thickness(10, 0, 0, 0), Style = (Style)Application.Current.Resources["Btn.Top"] }; close.Click += (s, e) => Of.ClosePicker();
                close.Loaded += (s, e) => { if (close.Template.FindName("a", close) is Path p) p.Data = Geometry.Parse("M1,1 L11,11 M11,1 L1,11"); };
                var row1 = new Ends(Title); row1.Right.Children.Add(nav); row1.Right.Children.Add(close);
                // 第二行：规划 / 本块上限 / 游戏里，竖线，相连各格（一行放下，不够再折）
                Facts.VerticalAlignment = VerticalAlignment.Top; Facts.Margin = new Thickness(0, 2, 0, 0); var row2 = Kit.Cols(Kit.Auto, Kit.Auto, Kit.Star); row2.Margin = new Thickness(0, 12, 0, 0); row2.Children.Add(Facts.At(0, 0)); row2.Children.Add(Divider().At(0, 1)); row2.Children.Add(Links.At(0, 2));

                // ---- 主体：三栏，每栏一列设施块（每条升级线只列能建到的最高一级）----
                var cols = Kit.Cols(Kit.Star, Kit.Px(22), Kit.Star, Kit.Px(22), Kit.Star);
                for (int k = 0; k < 3; k++)
                {
                    var ch = new Ends(Head[k] = new StackPanel { Orientation = Orientation.Horizontal }, new Thickness(0, 0, 0, 6)); ch.Right.Children.Add(Count[k] = Kit.Txt("", 12, "Dim").Margin(0, 4, 0, 0)); Tiles[k] = new StackPanel(); Lack[k] = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
                    cols.Children.Add(new StackPanel { Children = { ch, new Border { Height = 2, Background = Kit.B(KindLine[k]), CornerRadius = new CornerRadius(1), Margin = new Thickness(0, 0, 0, 5) }, Tiles[k], Lack[k] } }.At(0, k * 2));
                }
                Scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(28, 10, 20, 4), Content = cols };

                // ---- 底部：怎么读 + 设为不开发 / 恢复此块 ----
                None = SmallBtn("设为不开发", () => Of.Choose(DevPlan.Pick.None), null); Back = SmallBtn("", () => Of.Choose(DevPlan.Current(Of._ds.First(x => x.Slot == Slot))), null); Back.Margin = new Thickness(8, 0, 0, 0);
                Free = SmallBtn("解除锚定", () => { Of.Anchors.Remove(Slot); Of._lastOutcome = null; Of.ClosePicker(); Of.Changed(); }, null); Free.Margin = new Thickness(8, 0, 0, 0);
                var foot = new Ends(Legend); foot.Right.Children.Add(None); foot.Right.Children.Add(Back); foot.Right.Children.Add(Free);

                var grid = Kit.Rows(Kit.Auto, Kit.Auto, Kit.Star, Kit.Auto, Kit.Auto);
                grid.Children.Add(new Border { Padding = new Thickness(28, 13, 20, 10), Child = new StackPanel { Children = { row1, row2 } } }.At(0)); grid.Children.Add(new Border { Height = 1, Background = Kit.B("Line") }.At(1)); grid.Children.Add(Scroll.At(2));
                grid.Children.Add(new Border { Height = 1, Background = Kit.B("Line") }.At(3)); grid.Children.Add(new Border { Padding = new Thickness(28, 10, 20, 11), Child = foot }.At(4));
                Card = new Border { Background = Kit.B("PopBg"), BorderBrush = Kit.B("BorderB"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Child = grid, ClipToBounds = false };
                // 阴影单独一层垫在卡片后面：卡片里悬停变色不会让整张卡的模糊阴影跟着重画
                Shell.Children.Add(new Border { Background = Kit.B("PopBg"), CornerRadius = new CornerRadius(14), IsHitTestVisible = false, Effect = new DropShadowEffect { BlurRadius = 40, ShadowDepth = 12, Opacity = 0.6, Color = Colors.Black, RenderingBias = RenderingBias.Performance } });
                Shell.Children.Add(Card);
                Buttons = new[] { ("‹ 上一块", prev), ("下一块 ›", next), ("上一块", prev), ("下一块", next), ("关闭", close), ("设为不开发", None), ("恢复此块", Back), ("解除锚定", Free) };
            }
        }
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ModalHost, Picker> _pickers = new System.Runtime.CompilerServices.ConditionalWeakTable<ModalHost, Picker>();

        void FillPicker(Picker v, int slot, double winW, double winH)
        {
            Tiles.Clear();
            var d = _ds.First(x => x.Slot == slot); var cur = _plan.Picks[slot]; var nowFac = _plan.Fac(cur.Fac);
            void Fact(Redo r, string label, string value, string fg, bool game, double left) => r.Row(Redo.M(left, 0, 0, 0), x => { x.Txt(label, 12.5, "Muted", m: Redo.M(0, 2, 7, 0)); x.Txt(value, 14, fg, true, game); });
            Redo.Fill(v.Title, r =>
            {
                r.Txt($"第 {d.Slot + 1} 块", 24, "Fg", true, true, Redo.M(0, 0, 14, 0)); bool on = cur.Kind >= 0 && cur.Kind < 3;
                r.Tag(District.KindName(cur.Kind), on ? KindBg[cur.Kind] : "Bg3", on ? KindFg[cur.Kind] : "Dim", on ? KindLine[cur.Kind] : "BorderB", Redo.M(0, 3, 6, 0));
                if (d.Resource.Length > 0) r.Tag("◆ " + d.Resource, "ResBg", "ResFg", "ResLine", Redo.M(0, 3, 6, 0));
                r.Bar(18, Redo.M(10, 3, 18, 0)); Fact(r, "格数", $"{d.Cells}", "Fg", false, 0); r.Txt("基础适性", 12.5, "Muted", m: Redo.M(18, 4, 8, 0));
                for (int k = 0; k < 3; k++) r.Pill($"{Short[k]} {d.Apt[k]}", null, KindFg[k], KindLine[k], 12.5, 4, Redo.M(6, 0, 6, 1), Redo.M(0, 2, 4, 0));
            });
            Redo.Fill(v.Facts, r =>
            {
                Fact(r, "规划", cur.Kind < 0 ? "不开发" : nowFac?.Name ?? "无设施", cur.Kind >= 0 && nowFac != null ? "Gold" : "Muted", true, 0);
                if (cur.Kind >= 0) Fact(r, "本块上限", _plan.Cap(slot).ToString("N0"), "Fg", false, 22);
                Fact(r, NotBuilt ? "完工时" : "游戏里", d.Kind < 0 ? "未开发" : (d.Facility.Length > 0 ? d.Facility : "无设施") + $" · {d.Cap:N0}", "Muted", true, 22);
            });
            // 相连的格各给这一格什么
            Redo.Fill(v.Links, r =>
            {
                r.Txt(d.Links.Count == 0 ? "不连其它区块" : "相连", 12.5, "Muted", m: Redo.M(0, 4, 10, 0)); var sum = new int[3];
                foreach (int j in d.Links)
                {
                    var pj = _plan.Picks.TryGetValue(j, out var q) ? q : DevPlan.Pick.None; var fj = _plan.Fac(pj.Fac);
                    r.Box("Bg3", "Line", 5, Redo.M(10, 2, 11, 3), Redo.M(0, 0, 6, 4), x =>
                    {
                        x.Txt($"{j + 1}", 11.5, "Dim", m: Redo.M(0, 1, 6, 0)); x.Txt(pj.Kind < 0 ? "不开发" : fj?.Name ?? "无设施", 12.5, fj != null ? "Fg" : "Dim", false, true); bool any = false;
                        for (int t = 0; t < 3; t++) if (fj != null && fj.Adj[t] > 0) { x.Txt($"{Short[t]}+{fj.Adj[t]}", 12, KindFg[t], true, m: Redo.M(7, 0, 0, 0)); sum[t] += fj.Adj[t]; any = true; }
                        if (!any) x.Txt("—", 12, "Dim", m: Redo.M(7, 0, 0, 0));
                    });
                }
                if (d.Links.Count > 0) r.Row(Redo.M(8, 3, 0, 0), x => { x.Txt("合计", 12.5, "Muted", m: Redo.M(0, 0, 4, 0)); for (int t = 0; t < 3; t++) x.Txt($"{Short[t]}+{sum[t]}", 12.5, sum[t] > 0 ? KindFg[t] : "Dim", true, m: Redo.M(6, 0, 0, 0)); });
            });

            v.Card.Width = Math.Min(1500, Math.Max(900, winW - 64)); v.Card.MaxHeight = Math.Max(500, winH - 40); v.Scroll.ScrollToTop(); AutomationProperties.SetName(v.Card, $"第 {d.Slot + 1} 块设施");
            int[] baseT = _plan.Totals(); int baseTotal = Useful(baseT).Sum();
            for (int k0 = 0; k0 < 3; k0++)
            {
                int k = k0; bool fixedKind = _plan.KindsFixed && k != d.Kind; var tops = fixedKind ? new List<RawFacility>() : Tops(d, k); int nb = d.Links.Sum(j => _plan.Fac(_plan.Picks.TryGetValue(j, out var q2) ? q2.Fac : -1)?.Adj[k] ?? 0);
                Redo.Fill(v.Head[k], r =>
                {
                    r.Next("点", () => new Ellipse { Width = 9, Height = 9, Fill = Kit.B(KindFg[k]), Margin = new Thickness(0, 1, 9, 0), VerticalAlignment = VerticalAlignment.Center });
                    r.Txt(District.KindName(k), 16, KindFg[k], true); r.Txt($"适性 {d.Apt[k]}", 12.5, "Muted", m: Redo.M(12, 3, 0, 0)); r.Txt(nb > 0 ? $"邻块 +{nb}" : "邻块 +0", 12.5, nb > 0 ? KindFg[k] : "Dim", m: Redo.M(10, 3, 0, 0));
                });
                v.Count[k].Text = fixedKind ? "只有三块，类型不能更改" : $"{tops.Count} 种";

                var opts = tops.Select(f => (f, sim: Simulate(slot, new DevPlan.Pick(k, f.Id))))
                    .OrderByDescending(x => x.f.Resource >= 0)   // 要特产的只有这一格能建：排最上面，好找
                    .ThenByDescending(x => Rank(x.sim.totals)).ThenBy(x => Blocked(x.f)).ThenByDescending(x => x.sim.cap).ToList();
                long best = opts.Where(x => !Blocked(x.f)).Select(x => Rank(x.sim.totals)).DefaultIfEmpty(long.MinValue).Max();
                Redo.Fill(v.Tiles[k], r =>
                {
                    bool bestTagged = false;
                    foreach (var (f, sim) in opts)
                    {
                        bool isBest = !bestTagged && !Blocked(f) && Rank(sim.totals) == best; if (isBest) bestTagged = true;
                        var t = r.Next("设施", () => new TileBox(p => v.Of.Choose(p))); FillTile(t, d, k, f, sim, baseT, baseTotal, isBest); Tiles.Add(t);
                    }
                });
                // 缺特产建不了的（只列各升级线最高一级），栏底一行
                var missing = _plan.AllFacilities.Where(f => !fixedKind && f.IsDistrictFacility && f.Fits(k) && f.Resource >= 0 && f.Resource != d.ResId && f.Id != d.FacId).ToList();
                missing = missing.Where(f => !missing.Any(g => g.Pre == f.Id)).ToList(); v.Lack[k].Visibility = missing.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                Redo.Fill(v.Lack[k], r => { r.Txt("缺特产", 11.5, "Dim", m: Redo.M(0, 2, 8, 0)); foreach (var f in missing) r.Pill($"{f.Name} 需{_plan.Fac(f.Resource)?.Name}", null, "Dim", "Line", 11.5, 5, Redo.M(8, 0, 8, 1), Redo.M(0, 0, 4, 4)); });
            }

            var back = "恢复此块" + (d.Kind < 0 ? "（未开发）" : d.Facility.Length > 0 ? $"（{d.Facility}）" : ""); if (!Equals(v.Back.Content, back)) v.Back.Content = back;
            v.None.IsEnabled = cur.Kind >= 0 || !Anchors.Contains(slot); v.Back.IsEnabled = _plan.Changed(slot) || !Anchors.Contains(slot); v.Free.IsEnabled = Anchors.Contains(slot);
            Redo.Fill(v.Legend, r =>
            {
                void Leg(string mark, string markFg, string text) => r.Row(default, x => { x.Txt(mark, 12, markFg, true, m: Redo.M(0, 0, 5, 0)); x.Txt(text, 12, "Dim", m: Redo.M(0, 0, 18, 0)); });   // 一条一条折行，不从中间断
                Leg("+369", "KokuFg", "更换后全城三项上限（各封顶 9999）合计的变化");
                Leg("最优", "Gold", Aim.First == DevAim.Sum ? "按合计" : $"按 {DevAim.Name(Aim.First)} → {DevAim.Name(Aim.Second)}");
                Leg("已选 = 锚定", "Gold", "自动规划予以保留，只补全其余的块");
                Leg("▼", "DirtyFg", "负面效果");
                Leg("›", "Muted", "逐级建造，亮色步骤需花费：扩张 / 改类型 3,000，每级 500 / 1,000 / 1,500，更换路线先退回一级");
            });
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

        /// <summary>一个设施块：三行，各行左边一串、右边几个数。</summary>
        sealed class TileBox : Border
        {
            public readonly Ends L1 = new Ends(new WrapPanel { VerticalAlignment = VerticalAlignment.Center }), L2 = new Ends(new WrapPanel(), new Thickness(0, 2, 0, 0)), L3 = new Ends(new WrapPanel(), new Thickness(0, 3, 0, 0));
            bool _chosen, _over;
            public TileBox(Action<DevPlan.Pick> choose)
            {
                Padding = new Thickness(12, 7, 12, 8); CornerRadius = new CornerRadius(8); Margin = new Thickness(0, 0, 0, 6); Cursor = Cursors.Hand; Child = new StackPanel { Children = { L1, L2, L3 } };
                L1.Right.VerticalAlignment = VerticalAlignment.Center; L2.Right.VerticalAlignment = VerticalAlignment.Top;
                MouseEnter += (s, e) => { _over = true; Look(); }; MouseLeave += (s, e) => { _over = false; Look(); }; MouseLeftButtonUp += (s, e) => choose((DevPlan.Pick)Tag);
            }
            public void Set(DevPlan.Pick p, string name, bool chosen) { if (!(Tag is DevPlan.Pick was && was.Equals(p))) Tag = p; AutomationProperties.SetName(this, name); _chosen = chosen; _over = IsMouseOver; Look(); }
            void Look()
            {
                Background = Kit.B(_chosen ? "Head" : _over ? "Bg3" : "Bg4"); BorderBrush = Kit.B(_chosen ? "Gold" : _over ? "HeadLine" : "Line"); BorderThickness = new Thickness(_chosen ? 1.5 : 1);
            }
        }

        /// <summary>
        /// 一个设施（一行，不靠悬停，信息都摆出来；一栏竖着排下来，1580×900 不用滚动就能看完一格的全部设施）：
        /// 第一行 名字（游戏字体）+ 现 / 升级 / 最优 + 加成胶囊（本块、邻块、特产、条件）+ 右边换上后全城合计的变化（大字）；
        /// 第二行 游戏里的效果（▼ 负面）+ 右边本块上限 · 从现状做到它总共花多少；
        /// 第三行（有才显示）升级线（现在建着的 / 已选的标出来）+ 右边各项上限的变化。
        /// </summary>
        void FillTile(TileBox box, District d, int kind, RawFacility f, (int cap, int total, int[] totals) sim, int[] baseT, int baseTotal, bool isBest)
        {
            var pick = new DevPlan.Pick(kind, f.Id); var curPick = _plan.Picks[d.Slot]; bool chosen = curPick.Equals(pick); var chain = _plan.Chain(f);
            bool upgradeOfChosen = !chosen && curPick.Kind == kind && chain.Any(x => x.Id == curPick.Fac && x.Id != f.Id); box.Set(pick, f.Name, chosen);

            // 第一行
            int diff = sim.total - baseTotal; var pad8 = Redo.M(8, 0, 8, 1); var gap = Redo.M(0, 0, 5, 3);
            Redo.Fill(box.L1.Right, r => { if (chosen) r.Txt("已选", 14, "Gold", true, m: Redo.M(10, 0, 0, 0)); else r.Txt(diff == 0 ? "±0" : diff.ToString("+#,0;−#,0"), 16, diff > 0 ? "KokuFg" : diff < 0 ? "DirtyFg" : "Dim", true, true, Redo.M(10, 0, 0, 0)); });
            Redo.Fill(box.L1.Left, r =>
            {
                r.Txt(f.Name, 15, chosen ? "Gold" : "Fg", true, true, Redo.M(0, 0, 2, 0));
                void Badge(string text, string bg, string fg, string line) => r.Pill(text, bg, fg, line, 10.5, 4, Redo.M(4, 0, 4, 1), Redo.M(7, 3, 0, 0));
                if (f.Id == d.FacId) Badge("现", "Bg3", "Muted", "BorderB"); if (upgradeOfChosen) Badge("升级", "Bg3", "Gold", "HeadLine"); if (isBest) Badge("最优", "HeadA", "Gold", "HeadLine");
                r.Row(Redo.M(10, 0, 0, 0), c =>
                {
                    bool any = false;
                    if (f.Self[kind] > 0) { c.Pill($"本块 +{f.Self[kind]}", KindBg[kind], KindFg[kind], KindLine[kind], 11.5, 5, pad8, gap); any = true; }
                    // 给相连各格的加成合成一个胶囊：「邻块 石+1 商+1」，每项用类型色
                    if (f.Adj.Any(x => x > 0)) { c.Box(null, "BorderB", 5, pad8, Redo.M(0, 0, 5, 0), x => { x.Txt("邻块", 11.5, "Muted"); for (int t = 0; t < 3; t++) if (f.Adj[t] > 0) x.Txt($"{Short[t]}+{f.Adj[t]}", 11.5, KindFg[t], true, m: Redo.M(5, 0, 0, 0)); }); any = true; }
                    if (f.Resource >= 0) { c.Pill("◆ " + (_plan.Fac(f.Resource)?.Name ?? ""), "ResBg", "ResFg", "ResLine", 11.5, 5, pad8, gap); any = true; }
                    if (Blocked(f)) { c.Pill(CondText(f.Cond), "DirtyBg", "DirtyFg", "DirtyLine", 11.5, 5, pad8, gap); any = true; }
                    if (!any) c.Txt("不加适性", 11.5, "Dim");
                });
            });

            // 第二行：效果 | 本块 · 费用
            Redo.Fill(box.L2.Right, r =>
            {
                r.Txt("本块", 11.5, "Dim", m: Redo.M(12, 1, 4, 0)); r.Txt(sim.cap.ToString("N0"), 12.5, "Fg", true); r.Txt("费用", 11.5, "Dim", m: Redo.M(10, 1, 4, 0)); r.Txt(_plan.CostOf(d, pick).ToString("N0"), 12.5, "Fg", true);
            });
            Redo.Fill(box.L2.Left, r =>
            {
                foreach (var e in f.Effects) { bool neg = RawFacility.IsNegative(RawFacility.EffectKey(e)); r.Row(Redo.M(0, 0, 12, 0), x => { x.Txt(neg ? "▼" : "•", 10.5, neg ? "DirtyFg" : "Muted", true, m: Redo.M(0, 1, 5, 0)); x.Txt(e.TrimEnd('。'), 12, neg ? "DirtyFg" : "Fg", whole: true); }); }
                if (f.Effects.Count == 0) r.Txt("无其他效果", 11.5, "Dim");
            });

            // 第三行：升级线 | 各项上限变化
            int[] useSim = Useful(sim.totals), useBase = Useful(baseT); var moves = chosen ? new List<int>() : Enumerable.Range(0, 3).Where(t => useSim[t] != useBase[t]).ToList();
            // 要花钱的步骤亮、已经有的灰：扩张 › 工匠館 › 教會 › 大聖堂
            int done = _plan.StepsDone(d, pick); bool same = pick.Equals(DevPlan.Current(d));
            string first = same || kind == d.Kind && (d.FacId < 0 || done > 0) ? "" : d.Kind < 0 ? "扩张" : kind != d.Kind ? "改类型" : "退回";
            bool third = chain.Count > 1 || first.Length > 0 || moves.Count > 1; box.L3.Visibility = third ? Visibility.Visible : Visibility.Collapsed; if (!third) return;
            Redo.Fill(box.L3.Right, r => { if (moves.Count > 1) foreach (int t in moves) { int dt = useSim[t] - useBase[t]; r.Txt($"{Short[t]} {dt:+#,0;−#,0}", 11.5, dt > 0 ? KindFg[t] : "DirtyFg", true, m: Redo.M(t == moves[0] ? 20 : 8, 0, 0, 0)); } });
            Redo.Fill(box.L3.Left, r =>
            {
                bool lead = true; void Step(string text, string fg) { if (!lead) r.Txt("›", 11.5, "Dim", m: Redo.M(5, 0, 5, 0)); lead = false; r.Txt(text, 11.5, fg); }
                if (first.Length > 0) Step(first, "DirtyFg");
                for (int i = 0; i < chain.Count; i++)
                {
                    var x = chain[i]; bool last = i == chain.Count - 1; string mark = x.Id == d.FacId && kind == d.Kind && !last ? "（现）" : x.Id == curPick.Fac && curPick.Kind == kind && !last ? "（已选）" : "";
                    Step(x.Name + mark, mark.Length > 0 ? "Gold" : same || i < done ? "Dim" : "Fg");
                }
            });
        }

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
            _saved.Picks = _plan.Picks.Where(p => _plan.Changed(p.Key)).ToDictionary(p => p.Key, p => p.Value);
            _st.SavePlotPlan(_me, _saved);
            Refresh();
        }

        void Refresh()
        {
            var fit = PlanMode || NotBuilt ? null : _st.FitOf(_me);
            foreach (var d in _ds)
            {
                var c = _cards[d.Slot];
                if (PlanMode)
                {
                    var p = _plan.Picks[d.Slot];
                    int cap = _plan.Cap(d.Slot), diff = cap - d.Cap;
                    LookKind(c.Kind, p.Kind);
                    c.Cap.Text = cap > 0 ? cap.ToString("N0") : "";
                    // 和现状比：同类型写增减（相邻块换设施也会变）；新开发 / 换类型 / 不开发了写一个字
                    c.Delta.Text = p.Kind < 0 ? (d.Kind >= 0 ? "撤" : "") : d.Kind < 0 ? "新" : p.Kind != d.Kind ? "改" : diff == 0 ? "" : diff.ToString("+#,0;−#,0");
                    c.Delta.Foreground = Kit.B(p.Kind == d.Kind && diff < 0 || p.Kind < 0 ? "DirtyFg" : "KokuFg");
                    var pf = _plan.Fac(p.Fac);
                    bool pin = Anchors.Contains(d.Slot);
                    c.Pin.Visibility = pin ? Visibility.Visible : Visibility.Collapsed;
                    c.Fac.Text = p.Kind < 0 ? (pin || d.Kind < 0 && !_plan.Changed(d.Slot) ? "不开发" : "未规划") : pf?.Name ?? "无设施";
                    c.Fac.Foreground = Kit.B(pf != null ? (_plan.Changed(d.Slot) ? "Gold" : "Fg") : "Dim");
                    c.Was.Text = _plan.Changed(d.Slot) ? "原 " + (d.Kind < 0 ? "未开发" : d.Facility.Length > 0 ? d.Facility : "无设施") + (_plan.KindsFixed && p.Kind >= 0 && p.Kind != d.Kind ? "，类型不能改" : "") : ""; c.Was.Foreground = Kit.B("Dim");
                    c.Fac.FontWeight = FontWeights.SemiBold;
                    c.Apt.Text = p.Kind < 0 ? BaseAptText(d) : $"{d.Cells} 格 · 适性 {d.Apt[p.Kind]}" + Plus(_plan.Bonus(d.Slot, p.Kind));
                }
                else
                {
                    LookKind(c.Kind, d.Kind);
                    c.Pin.Visibility = Visibility.Collapsed;
                    c.Cap.Text = d.Cap > 0 ? d.Cap.ToString("N0") : "";
                    c.Fac.Text = d.Facility.Length > 0 ? d.Facility : d.Kind == District.Undeveloped ? BestFit(d) : "无设施";
                    c.Fac.Foreground = Kit.B(d.Facility.Length > 0 ? "Fg" : "Dim");
                    // 看现状时也说一声这块和规划合不合：要改的标色，改不了的写原因
                    var off = fit?.Off.FirstOrDefault(x => x.D.Slot == d.Slot); c.Was.Text = off == null ? "" : off.Why == PlanFit.Kind.Held ? $"规划 {District.KindName(off.Want.Kind)}，不能改" : "规划 " + (off.Why == PlanFit.Kind.Build ? "" : District.KindName(off.Want.Kind) + " ") + (_plan.Fac(off.Want.Fac)?.Name ?? "");
                    c.Was.Foreground = Kit.B(off != null && off.Why != PlanFit.Kind.Held ? "Alert" : "Dim"); c.Was.ToolTip = off?.Why == PlanFit.Kind.Held ? fit.HeldText : null;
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
            var g = Kit.Cols(Kit.Star, Kit.Auto);
            g.Children.Add(Kit.Txt(u.Text, 12, u.Top ? "Dim" : u.Building ? "DirtyFg" : "Live", u.Left > 0 && !u.Building).Wrap().Margin(0, 0, 6, 0).At(0, 0));
            g.Children.Add(new TextView { Text = u.Percent + "%", FontFamily = Parts.NumFont, FontSize = 13, Foreground = Kit.B(u.Left > 0 ? "Fg" : "Dim"), HorizontalAlignment = HorizontalAlignment.Right }.At(0, 1));
            var bar = new Grid { Height = 5, Margin = new Thickness(0, 3, 0, 0) };
            bar.Children.Add(new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Background = Kit.B("BarTrack") });
            var fill = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Background = Kit.B(u.Left > 0 ? "Live" : "BorderB"), HorizontalAlignment = HorizontalAlignment.Left };
            bar.Children.Add(fill);
            var ticks = p == null || u.Left == 0 ? new Border[0] : new[] { p.Up2, p.Up3 }.Select(v => new Border { Width = 1.5, Background = Kit.B("Muted"), HorizontalAlignment = HorizontalAlignment.Left, Tag = v }).ToArray();
            foreach (var k in ticks) bar.Children.Add(k);
            bar.SizeChanged += (s, e) => { fill.Width = bar.ActualWidth * Math.Min(100, u.Percent) / 100; foreach (var k in ticks) k.Margin = new Thickness(bar.ActualWidth * (int)k.Tag / 100, 0, 0, 0); };
            var body = new StackPanel { Children = { g, bar } };
            if (u.Left > 0) body.Children.Add(Kit.Txt("可到 " + string.Join(" / ", u.Best.Select(f => f.Name)), 12, "Muted").Wrap().Margin(0, 3, 0, 0));
            return body;
        }

        static string Plus(int inc) => inc > 0 ? "+" + inc : "";

        /// <summary>未开发的格：基础适性最高的类型（并列都写），「适合 商业」。</summary>
        static string BestFit(District d)
        {
            if (d.Cells <= 0) return "";
            int m = d.Apt.Take(3).Max();
            return "适合 " + string.Join(" / ", Enumerable.Range(0, 3).Where(k => d.Apt[k] == m).Select(District.KindName));
        }
        static string BaseAptText(District d) => d.Cells <= 0 ? "" : $"{d.Cells} 格 · 适性 石{d.Apt[0]}\u00A0商{d.Apt[1]}\u00A0兵{d.Apt[2]}";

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
        static void LookKind(Border b, int kind) { bool on = kind >= 0 && kind < 3; b.Background = Kit.B(on ? KindBg[kind] : "Bg3"); b.BorderBrush = Kit.B(on ? KindLine[kind] : "BorderB"); var t = (TextView)b.Child; t.Text = District.KindName(kind); t.Foreground = Kit.B(on ? KindFg[kind] : "Dim"); }
        public static Border KindPill(int kind) => kind >= 0 && kind < 3
            ? Kit.Pill(District.KindName(kind), KindBg[kind], KindFg[kind], KindLine[kind])
            : Kit.Pill(District.KindName(kind), "Bg3", "Dim", "BorderB");
        public static Border ResPill(string res) => Kit.Pill(res, "ResBg", "ResFg", "ResLine");
    }
}
