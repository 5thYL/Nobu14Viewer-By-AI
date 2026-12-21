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
    /// 点地图上的格或卡片 = 弹出这一格的设施选择（窗口内模态：三栏设施块，加成、效果、换上后本格上限和全城增减，点一块就换上）。
    /// 规划只在这次运行里按城记住，不保存、不写游戏。
    /// </summary>
    public sealed class DistrictPanel : StackPanel
    {
        // 这次运行里记住的：每座城的规划、要保留的效果；是否规划模式、自动规划的两个开关
        static readonly Dictionary<int, Dictionary<int, DevPlan.Pick>> Saved = new Dictionary<int, Dictionary<int, DevPlan.Pick>>();
        static readonly Dictionary<int, HashSet<string>> SavedKeep = new Dictionary<int, HashSet<string>>();
        static bool _planMode, _lock = true, _cond;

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
        DevGoal? _lastGoal;
        DevPlan.Outcome _lastOutcome;
        int? _hot;

        /// <summary>测试用：是不是规划模式、规划本身、地图、弹窗正在编辑的格、各格卡片、弹窗里的设施块（Tag = DevPlan.Pick）、要保留的效果。</summary>
        public bool PlanMode => _planMode && _plan.Usable;
        public DevPlan Plan => _plan;
        public DistrictMap Map => _map;
        public int? EditingSlot => _sel;
        public IEnumerable<Border> Cards => _ds.Select(d => _cards[d.Slot].Box);
        public TextBlock CapOf(int slot) => _cards[slot].Cap;
        public readonly List<Border> Tiles = new List<Border>();
        public HashSet<string> Keep => SavedKeep[_castle];
        public DevPlan.Outcome LastOutcome => _lastOutcome;
        /// <summary>弹窗卡片（开着时）。</summary>
        public Border PickerCard { get; private set; }
        /// <summary>按钮（测试按名字找）：现状、规划、四个自动目标、两个开关、效果开关（「效果:键」）、恢复现状；弹窗里 设为不开发、恢复这格、上一格、下一格、关闭。</summary>
        public readonly Dictionary<string, Button> Buttons = new Dictionary<string, Button>();

        sealed class Card
        {
            public Border Box;
            public ContentControl Kind;
            public TextBlock Cap, Delta, Fac, Was, Apt;
        }

        public DistrictPanel(Castle c, GameTables tables)
        {
            _castle = c.Idx;
            _ds = c.Districts;
            Saved.TryGetValue(_castle, out var start);
            _plan = new DevPlan(_ds, tables?.Facilities, start);
            // 默认保留「只有特产设施才有」的效果（马价、铁炮价、兵数恢复、建设加速、矿山收入……）
            if (!SavedKeep.ContainsKey(_castle))
                SavedKeep[_castle] = new HashSet<string>(_plan.Usable ? _plan.Effects(false, true).Where(e => e.Special).Select(e => e.Key) : Enumerable.Empty<string>());
            Build();
        }

        void Build()
        {
            Children.Clear();
            _cards.Clear();
            Buttons.Clear();
            Tiles.Clear();
            Children.Add(Header());
            if (PlanMode) Children.Add(_summary = new Border { Margin = new Thickness(0, 0, 10, 12) });

            _map = new DistrictMap(_ds, MapHeight) { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 10, 0) };
            if (PlanMode)
            {
                _map.KindOf = d => _plan.Picks[d.Slot].Kind;
                _map.TipOf = PlanTip;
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
                var seg = Segment(("现状", "看游戏里现在的区块", () => SetMode(false)), ("规划", "给每格选设施，算建完后的开发值上限（不保存、不写游戏）", () => SetMode(true)));
                SegLook(Buttons["现状"], !_planMode); SegLook(Buttons["规划"], _planMode);
                DockPanel.SetDock(seg, Dock.Right);
                dock.Children.Add(seg);
                if (_planMode)
                {
                    var hint = Kit.Txt("点地图上的格或右边的卡片 = 选设施", 12, "Dim").Margin(0, 5, 12, 0);
                    DockPanel.SetDock(hint, Dock.Right);
                    dock.Children.Add(hint);
                }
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

        void SetMode(bool plan)
        {
            if (_planMode == plan) return;
            _planMode = plan;
            Build();
        }

        /// <summary>分段按钮组（和顶栏「基准 / 当前」同一个样子）：一个深色圆角底，里面几个小按钮。</summary>
        Border Segment(params (string text, string tip, Action click)[] items)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var (text, tip, click) in items)
            {
                var b = Kit.Btn(text, click, "Btn.Small", tip);
                b.Height = 26; b.MinWidth = 46; b.FontSize = 12.5; b.BorderThickness = new Thickness(0);
                b.Margin = new Thickness(row.Children.Count == 0 ? 0 : 2, 0, 0, 0);
                SegLook(b, false);
                Buttons[text] = b;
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

        /// <summary>开关胶囊：开 = 金边金字带 ✓，关 = 灰边灰字。内容是「圆点 + 字」时只改字。</summary>
        Button Toggle(string key, string text, Func<bool> get, Action flip, string tip)
        {
            var b = Kit.Btn(text, () => { }, "Btn.Small", tip);
            b.Height = 24; b.FontSize = 12; b.Padding = new Thickness(9, 0, 10, 0);
            void Look()
            {
                bool on = get();
                var label = (on ? "✓ " : "") + text;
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
            int[] now = DevPlan.CurrentTotals(_ds), plan = _plan.Totals();
            var g = Kit.Cols(Kit.Auto, Kit.Auto, Kit.Auto, Kit.Auto, Kit.Star, Kit.Auto);
            for (int k = 0; k < 3; k++) g.Children.Add(Kpi(k, plan[k], now[k]).At(0, k));

            int n = _plan.ChangedCount;
            int cost = _ds.Where(d => _plan.Changed(d.Slot)).Sum(d => _plan.Fac(_plan.Picks[d.Slot].Fac)?.Cost ?? 0);
            var ch = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MinWidth = 110 };
            ch.Children.Add(Kit.Txt("改动", 12, "Muted"));
            var big = new StackPanel { Orientation = Orientation.Horizontal };
            big.Children.Add(Kit.Txt(n.ToString(), 22, n > 0 ? "DirtyFg" : "Dim", true, true));
            big.Children.Add(Kit.Txt(" 格", 13, "Muted").Margin(2, 6, 0, 0));
            ch.Children.Add(big);
            ch.Children.Add(Kit.Txt(n == 0 ? "和游戏现在一样" : $"新建费用 {cost:N0}", 11.5, "Dim"));
            ch.ToolTip = "费用只算每格最终那个设施本身的价钱（升级路上的前置设施不算）";
            g.Children.Add(Sep(ch).At(0, 3));

            // 自动规划：分段按钮（上次用的目标亮着，手动改过就灭）+ 两个开关 + 恢复现状
            var auto = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            var t1 = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0, 6) };
            t1.Children.Add(Kit.Txt("自动规划", 12, "Muted").Margin(0, 5, 10, 0));
            var goals = new[] { ("总和最大", DevGoal.Total, "三项上限（各自封顶 9999）加起来最大"), ("石高最多", DevGoal.Koku, "石高上限最大（封顶 9999），其次三项总和"),
                                ("商业最多", DevGoal.Commerce, "商业上限最大（封顶 9999），其次三项总和"), ("兵舍最多", DevGoal.Barrack, "兵舍上限最大（封顶 9999），其次三项总和") };
            t1.Children.Add(Segment(goals.Select(x => (x.Item1, x.Item3 + "\n每种至少留一格；下面勾着的效果要保留；同分时效果多、改得少、费用低", (Action)(() => Auto(x.Item2)))).ToArray()));
            foreach (var (text, goal, _) in goals) SegLook(Buttons[text], _lastGoal == goal);
            auto.Children.Add(t1);
            var t2 = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            t2.Children.Add(Toggle("不改已开发类型", "不改已开发类型", () => _lock, () => _lock = !_lock, "自动规划时已开发的格保持现在的类型（换类型要先撤掉设施）"));
            t2.Children.Add(Toggle("含铁砲·教会", "含铁砲·教会", () => _cond, () => { _cond = !_cond; FillSummary(); }, "自动规划时也考虑铁砲锻造、教会、大圣堂（游戏里要满足特殊条件才能建；城里已经建着的不用勾）").Margin(6, 0, 0, 0));
            var reset = SmallBtn("恢复现状", () => { _plan.Reset(); _lastGoal = null; _lastOutcome = null; Changed(); }, "整座城的规划改回游戏里现在的样子");
            reset.Height = 24; reset.FontSize = 12; reset.Padding = new Thickness(10, 0, 10, 0); reset.Margin = new Thickness(8, 0, 0, 0);
            reset.IsEnabled = n > 0;
            Buttons["恢复现状"] = reset;
            t2.Children.Add(reset);
            auto.Children.Add(t2);
            g.Children.Add(auto.At(0, 5));

            // 第二行：要保留的效果（勾着的自动规划一定留；圆点 = 现在的规划有没有）
            var cov = _plan.Covered();
            var effs = _plan.Effects(false, true).Where(e => !e.Negative && (_cond || e.Providers.Any(p => _plan.AllFacilities.Any(f => f.Name == p && f.Cond == 0)) || cov.ContainsKey(e.Key))).ToList();
            var row2 = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 12, 0, 0) };
            row2.Children.Add(Kit.Txt("保留效果", 12, "Muted").Margin(0, 3, 12, 0));
            var status = Kit.Txt(OutcomeText(), 11.5, "Dim").Margin(12, 4, 0, 0);
            DockPanel.SetDock(status, Dock.Right);
            row2.Children.Add(status);
            var wrap = new WrapPanel();
            foreach (var e in effs)
            {
                var key = e.Key;
                var keep = Keep;
                bool has = cov.TryGetValue(key, out var lv) && lv >= e.Level;
                var tb = Toggle("效果:" + key, e.Label + LevelMark(e.Level), () => keep.Contains(key), () => { if (!keep.Remove(key)) keep.Add(key); },
                    $"{string.Join("、", e.Providers)}{(e.Special ? "（要特产，默认保留）" : "")}\n现在的规划：{(has ? "有" : cov.ContainsKey(key) ? "有，但程度不到最高" : "没有")}\n勾上 = 自动规划一定留下（城里能达到的最高程度）");
                tb.Margin = new Thickness(0, 0, 6, 4);
                var dot = new Ellipse { Width = 6, Height = 6, Fill = Kit.B(has ? "KokuFg" : "BorderB"), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                content.Children.Add(dot);
                content.Children.Add(new TextBlock { Text = (string)tb.Content, VerticalAlignment = VerticalAlignment.Center });
                tb.Content = content;
                wrap.Children.Add(tb);
            }
            if (effs.Count == 0) wrap.Children.Add(Kit.Txt("这座城没有特殊效果的设施可建", 12, "Dim").Margin(0, 3, 0, 0));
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

        static string LevelMark(int lv) => lv >= 3 ? "（大幅）" : lv == 2 ? "（更）" : "";

        string OutcomeText()
        {
            var o = _lastOutcome;
            if (o == null) return "";
            var s = o.Proven ? $"已搜遍全部组合 · {o.Ms:0} ms" : $"搜索超过上限，用的是找到的最好的 · {o.Ms:0} ms";
            if (o.Dropped.Count > 0) s += " · 做不到：" + string.Join("、", o.Dropped);
            return s;
        }

        /// <summary>一项上限：类型小字、建完后的大数字和增减、现在的值；超过 9999 的写溢出多少（不算数）。</summary>
        UIElement Kpi(int k, int plan, int now)
        {
            var st = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MinWidth = 150 };
            st.Children.Add(Kit.Txt(District.KindName(k) + "上限", 12, KindFg[k]));
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            int shown = Math.Min(plan, DevPlan.HardCap);
            row.Children.Add(Kit.Txt(shown.ToString("N0"), 22, "Fg", true, true));
            int diff = shown - Math.Min(now, DevPlan.HardCap);
            if (diff != 0) row.Children.Add(Kit.Txt(diff.ToString("+#,0;−#,0"), 13, diff > 0 ? "KokuFg" : "DirtyFg", true).Margin(8, 6, 0, 0));
            st.Children.Add(row);
            st.Children.Add(plan > DevPlan.HardCap
                ? Kit.Txt($"封顶 9,999 · 溢出 {plan - DevPlan.HardCap:N0} 不算", 11.5, "DirtyFg")
                : Kit.Txt($"现在 {now:N0}", 11.5, "Dim"));
            return k == 0 ? (UIElement)st : Sep(st);
        }

        /// <summary>左边一条竖线隔开的块。</summary>
        static Border Sep(FrameworkElement inner)
        {
            inner.Margin = new Thickness(22, 0, 4, 0);
            return new Border { BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(1, 0, 0, 0), Margin = new Thickness(0, 2, 0, 2), Child = inner };
        }

        void Auto(DevGoal g)
        {
            _lastOutcome = _plan.Optimize(g, _lock, _cond, Keep);
            _lastGoal = g;
            Changed();
        }

        // ================= 卡片 =================
        Border MakeCard(District d)
        {
            var c = new Card { Kind = new ContentControl { VerticalAlignment = VerticalAlignment.Center } };
            var top = new DockPanel { LastChildFill = false };
            top.Children.Add(Kit.Txt((d.Slot + 1).ToString(), 12, "Dim").Margin(0, 0, 6, 0));
            top.Children.Add(c.Kind);
            c.Delta = Kit.Txt("", 11.5, "Muted").Margin(4, 2, 0, 0);
            DockPanel.SetDock(c.Delta, Dock.Right); top.Children.Add(c.Delta);
            c.Cap = Kit.Txt("", 15, "Fg", true);
            DockPanel.SetDock(c.Cap, Dock.Right); top.Children.Add(c.Cap);
            var st = new StackPanel();
            st.Children.Add(top);
            // 设施行：规划模式写规划的设施，换了的话第二行小字写原来的
            c.Fac = Kit.Txt("", 13, "Fg", false, true).Margin(0, 6, 0, 0);
            st.Children.Add(c.Fac);
            c.Was = Kit.Txt("", 11.5, "Dim").Margin(0, 1, 0, 0);
            st.Children.Add(c.Was);
            var mid = new WrapPanel { Margin = new Thickness(0, 3, 0, 0), MinHeight = 20 };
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
            PickerCard = BuildPicker(slot, win.ActualWidth, win.ActualHeight);
            host.Show(PickerCard, () =>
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

            // ---- 头部：第几格 + 规划类型 + 特产；事实行；邻格给这格的加成；右边 上一格 / 下一格 / 关闭 ----
            var head = new DockPanel { LastChildFill = true };
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            var nav = Segment(("‹ 上一格", "上一格（不改这格）", () => OpenPicker(_ds[(idx + _ds.Count - 1) % _ds.Count].Slot)),
                              ("下一格 ›", "下一格（不改这格）", () => OpenPicker(_ds[(idx + 1) % _ds.Count].Slot)));
            Buttons["上一格"] = Buttons["‹ 上一格"]; Buttons["下一格"] = Buttons["下一格 ›"];
            right.Children.Add(nav);
            var close = new Button
            {
                Width = 32, Height = 32, Margin = new Thickness(10, 0, 0, 0), Style = (Style)Application.Current.Resources["Btn.Top"], ToolTip = "关闭（Esc）",
            };
            close.Click += (s, e) => ClosePicker();
            close.Loaded += (s, e) =>
            {
                // 圆按钮的箭头换成 ×
                if (close.Template.FindName("a", close) is Path p) { p.Data = Geometry.Parse("M1,1 L11,11 M11,1 L1,11"); }
            };
            Buttons["关闭"] = close;
            right.Children.Add(close);
            DockPanel.SetDock(right, Dock.Right);
            head.Children.Add(right);

            var left = new StackPanel();
            var title = new StackPanel { Orientation = Orientation.Horizontal };
            title.Children.Add(Kit.Txt($"第 {d.Slot + 1} 格", 22, "Gold", true, true).Margin(0, 0, 12, 0));
            title.Children.Add(KindPill(cur.Kind).Margin(0, 4, 8, 0));
            if (d.Resource.Length > 0) title.Children.Add(ResPill("◆ " + d.Resource).Margin(0, 4, 8, 0));
            var nowFac = _plan.Fac(cur.Fac);
            title.Children.Add(Kit.Txt(cur.Kind < 0 ? "规划：不开发" : $"规划：{nowFac?.Name ?? "无设施"} · 本格 {_plan.Cap(slot):N0}", 13, "Muted").Margin(6, 6, 0, 0));
            if (_plan.Changed(slot))
                title.Children.Add(Kit.Txt($"（游戏里：{(d.Kind < 0 ? "未开发" : d.Facility.Length > 0 ? d.Facility : "无设施")}）", 13, "Dim").Margin(6, 6, 0, 0));
            left.Children.Add(title);

            var facts = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            facts.Children.Add(Kit.Txt($"{d.Cells} 格", 13, "Fg", true).Margin(0, 1, 14, 0));
            facts.Children.Add(Kit.Txt("基础适性", 12.5, "Muted").Margin(0, 2, 6, 0));
            for (int k = 0; k < 3; k++) facts.Children.Add(AptChip(k, d.Apt[k]).Margin(0, 0, 4, 0));
            facts.Children.Add(Kit.Txt("上限 = 3 × 格数 × (适性 + 本格设施 + 邻格设施 + 1)", 12, "Dim").Margin(12, 2, 0, 0));
            left.Children.Add(facts);

            // 邻格：每个相连的格现在规划了什么、给这格哪类加成
            var links = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            links.Children.Add(Kit.Txt(d.Links.Count == 0 ? "不连其它区块" : "相连的格给这一格", 12.5, "Muted").Margin(0, 3, 10, 0));
            var sum = new int[3];
            foreach (int j in d.Links)
            {
                var dj = _ds.FirstOrDefault(x => x.Slot == j);
                if (dj == null) continue;
                var pj = _plan.Picks[j];
                var fj = _plan.Fac(pj.Fac);
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(Kit.Txt($"{j + 1}", 12, "Dim").Margin(0, 0, 6, 0));
                row.Children.Add(Kit.Txt(pj.Kind < 0 ? "不开发" : fj?.Name ?? "无设施", 12.5, "Fg", false, true));
                bool any = false;
                for (int t = 0; t < 3; t++)
                    if (fj != null && fj.Adj[t] > 0) { row.Children.Add(Kit.Txt($" {Short[t]}+{fj.Adj[t]}", 12, KindFg[t], true).Margin(4, 0, 0, 0)); sum[t] += fj.Adj[t]; any = true; }
                if (!any) row.Children.Add(Kit.Txt(" 不给", 12, "Dim").Margin(4, 0, 0, 0));
                links.Children.Add(new Border
                {
                    Background = Kit.B("Bg3"), BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 2, 9, 3), Margin = new Thickness(0, 0, 6, 4), Child = row,
                    ToolTip = $"第 {j + 1} 格 · 规划 {District.KindName(pj.Kind)}" + (fj != null ? "\n" + fj.Name + "：相连各格 " + string.Join("　", Enumerable.Range(0, 3).Where(t => fj.Adj[t] > 0).Select(t => $"{District.KindName(t)} +{fj.Adj[t]}")) : ""),
                });
            }
            if (d.Links.Count > 0)
                links.Children.Add(Kit.Txt("合计 " + string.Join("　", Enumerable.Range(0, 3).Select(t => $"{Short[t]}+{sum[t]}")), 12.5, "Muted", true).Margin(6, 3, 0, 0));
            left.Children.Add(links);
            head.Children.Add(left);

            // ---- 主体：三栏设施块 ----
            double cardW = Math.Min(1500, Math.Max(900, winW - 64));
            int baseTotal = Capped(_plan.Totals());
            var cols = Kit.Cols(Kit.Star, Kit.Px(18), Kit.Star, Kit.Px(18), Kit.Star);
            for (int k = 0; k < 3; k++)
            {
                var col = new StackPanel();
                var ch = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 10) };
                var chl = new StackPanel { Orientation = Orientation.Horizontal };
                chl.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = Kit.B(KindFg[k]), Margin = new Thickness(0, 1, 8, 0), VerticalAlignment = VerticalAlignment.Center });
                chl.Children.Add(Kit.Txt(District.KindName(k), 15, KindFg[k], true));
                int nb = d.Links.Sum(j => _plan.Fac(_plan.Picks.TryGetValue(j, out var q) ? q.Fac : -1)?.Adj[k] ?? 0);
                chl.Children.Add(Kit.Txt($"适性 {d.Apt[k]}" + (nb > 0 ? $" + 邻格 {nb}" : ""), 12.5, "Muted").Margin(10, 2, 0, 0));
                ch.Children.Add(chl);
                var hint = Kit.Txt("按全城合计排序", 11.5, "Dim").Margin(0, 3, 0, 0);
                DockPanel.SetDock(hint, Dock.Right); ch.Children.Add(hint);
                col.Children.Add(ch);
                col.Children.Add(new Border { Height = 2, Background = Kit.B(KindLine[k]), CornerRadius = new CornerRadius(1), Margin = new Thickness(0, 0, 0, 12) });

                var opts = _plan.Options(d, k, true).Select(f => (f, sim: Simulate(slot, new DevPlan.Pick(k, f.Id))))
                    .OrderByDescending(x => x.sim.total).ThenBy(x => x.f.Cond).ThenByDescending(x => x.f.Tier).ToList();
                int best = opts.Where(x => x.f.Cond == 0).Select(x => x.sim.total).DefaultIfEmpty(int.MinValue).Max();
                var ug = new UniformGrid { Columns = 2 };
                bool bestTagged = false;
                foreach (var (f, sim) in opts)
                {
                    bool isBest = !bestTagged && f.Cond == 0 && sim.total == best;
                    if (isBest) bestTagged = true;
                    ug.Children.Add(Tile(d, k, f, sim, baseTotal, isBest));
                }
                col.Children.Add(ug);
                // 这格缺特产建不了的，列在栏底
                var missing = _plan.AllFacilities.Where(f => f.IsDistrictFacility && f.Fits(k) && f.Resource >= 0 && f.Resource != d.ResId && f.Id != d.FacId).ToList();
                if (missing.Count > 0)
                {
                    var mw = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
                    mw.Children.Add(Kit.Txt("缺特产建不了", 11.5, "Dim").Margin(0, 2, 8, 0));
                    foreach (var f in missing)
                        mw.Children.Add(new Border
                        {
                            BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(99), Padding = new Thickness(8, 0, 8, 1), Margin = new Thickness(0, 0, 4, 4),
                            Child = Kit.Txt($"{f.Name} · 要{_plan.Fac(f.Resource)?.Name}", 11.5, "Dim"),
                            ToolTip = f.Desc.Replace("\n", "") + $"\n要这一格有特产「{_plan.Fac(f.Resource)?.Name}」",
                        });
                    col.Children.Add(mw);
                }
                cols.Children.Add(col.At(0, k * 2));
            }
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(26, 18, 18, 10), Content = cols,
            };

            // ---- 底部：图例 + 设为不开发 / 恢复这格 ----
            var foot = new DockPanel { LastChildFill = true };
            var fr = new StackPanel { Orientation = Orientation.Horizontal };
            var none = SmallBtn("设为不开发", () => Choose(DevPlan.Pick.None), "这一格规划成不开发（上限 0）");
            var back = SmallBtn("恢复这格" + (d.Kind < 0 ? "（未开发）" : d.Facility.Length > 0 ? $"（{d.Facility}）" : ""), () => Choose(DevPlan.Current(d)), "这一格改回游戏里现在的样子");
            back.Margin = new Thickness(8, 0, 0, 0);
            none.IsEnabled = cur.Kind >= 0;
            back.IsEnabled = _plan.Changed(slot);
            Buttons["设为不开发"] = none; Buttons["恢复这格"] = back;
            fr.Children.Add(none); fr.Children.Add(back);
            DockPanel.SetDock(fr, Dock.Right);
            foot.Children.Add(fr);
            var legend = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            void Leg(string mark, string markFg, string text) { legend.Children.Add(Kit.Txt(mark, 12, markFg, true).Margin(0, 0, 4, 0)); legend.Children.Add(Kit.Txt(text, 12, "Dim").Margin(0, 0, 16, 0)); }
            Leg("◆", "Gold", "保留中的效果");
            Leg("•", "Muted", "其它效果");
            Leg("▼", "DirtyFg", "负面效果");
            Leg("最优", "Gold", "换上后全城（每项封顶 9999）合计最高");
            Leg("●", "Muted", "档次");
            legend.Children.Add(Kit.Txt("点一块 = 换上", 12, "Muted"));
            foot.Children.Add(legend);

            var grid = Kit.Rows(Kit.Auto, Kit.Auto, Kit.Star, Kit.Auto, Kit.Auto);
            grid.Children.Add(new Border { Padding = new Thickness(26, 20, 18, 16), Child = head }.At(0));
            grid.Children.Add(new Border { Height = 1, Background = Kit.B("Line") }.At(1));
            grid.Children.Add(scroll.At(2));
            grid.Children.Add(new Border { Height = 1, Background = Kit.B("Line") }.At(3));
            grid.Children.Add(new Border { Padding = new Thickness(26, 12, 18, 14), Child = foot }.At(4));

            var card = new Border
            {
                Width = cardW, MaxHeight = Math.Max(500, winH - 60),
                Background = Kit.B("PopBg"), BorderBrush = Kit.B("BorderB"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
                Child = grid, ClipToBounds = false,
                Effect = new DropShadowEffect { BlurRadius = 40, ShadowDepth = 12, Opacity = 0.6, Color = Colors.Black },
            };
            AutomationProperties.SetName(card, $"第 {d.Slot + 1} 格设施");
            return card;
        }

        static int Capped(int[] t) => t.Sum(v => Math.Min(v, DevPlan.HardCap));

        (int cap, int total, int[] totals) Simulate(int slot, DevPlan.Pick p)
        {
            var keep = _plan.Picks[slot];
            _plan.Picks[slot] = p;
            var t = _plan.Totals();
            var r = (_plan.Cap(slot), Capped(t), t);
            _plan.Picks[slot] = keep;
            return r;
        }

        /// <summary>
        /// 一个设施块：名字（游戏字体）+ 档次点 + 现 / 最优标记；本格加成徽章、邻格加成小胶囊、要的特产 / 特殊条件；
        /// 游戏里的效果说明（加成以外的；◆ = 保留中的效果，▼ = 负面）；底行 换上后这格的上限、全城增减（就是现在的规划写「已选」）。
        /// </summary>
        Border Tile(District d, int kind, RawFacility f, (int cap, int total, int[] totals) sim, int baseTotal, bool isBest)
        {
            var pick = new DevPlan.Pick(kind, f.Id);
            bool chosen = _plan.Picks[d.Slot].Equals(pick);

            var top = new DockPanel { LastChildFill = true };
            var dots = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, ToolTip = $"{f.Tier} 档" };
            for (int i = 1; i <= 3; i++)
                dots.Children.Add(new Ellipse { Width = 5, Height = 5, Margin = new Thickness(2, 0, 0, 0), Fill = i <= f.Tier ? Kit.B(KindFg[kind]) : Kit.B("BorderB") });
            DockPanel.SetDock(dots, Dock.Right); top.Children.Add(dots);
            var name = new WrapPanel();
            name.Children.Add(Kit.Txt(f.Name, 15, chosen ? "Gold" : "Fg", true, true));
            if (chosen) name.Children.Add(Tag("已选", "HeadA", "Gold", "Gold"));
            if (f.Id == d.FacId) name.Children.Add(Tag("现", "Bg3", "Muted", "BorderB"));
            if (isBest) name.Children.Add(Tag("最优", "HeadA", "Gold", "HeadLine"));
            top.Children.Add(name);

            var chips = new WrapPanel { Margin = new Thickness(0, 7, 0, 0) };
            if (f.Self[kind] > 0) chips.Children.Add(Chip($"本格 +{f.Self[kind]}", KindBg[kind], KindFg[kind], KindLine[kind]));
            for (int t = 0; t < 3; t++)
                if (f.Adj[t] > 0) chips.Children.Add(Chip($"邻 {Short[t]}+{f.Adj[t]}", null, KindFg[t], KindLine[t]));
            if (f.Self[kind] == 0 && f.Adj.All(v => v == 0)) chips.Children.Add(Chip("无加成", null, "Dim", "Line"));
            if (f.Resource >= 0) chips.Children.Add(Chip("◆ " + (_plan.Fac(f.Resource)?.Name ?? ""), "ResBg", "ResFg", "ResLine"));
            if (f.Cond != 0) chips.Children.Add(Chip("条件", "DirtyBg", "DirtyFg", "DirtyLine"));

            var st = new StackPanel();
            st.Children.Add(top); st.Children.Add(chips);
            var effs = new StackPanel { Margin = new Thickness(0, 3, 0, 0) };
            foreach (var e in f.Effects)
            {
                var key = RawFacility.EffectKey(e);
                bool neg = RawFacility.IsNegative(key), kept = Keep.Contains(key);
                var line = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 2, 0, 0) };
                var mark = Kit.Txt(neg ? "▼" : kept ? "◆" : "•", 11, neg ? "DirtyFg" : kept ? "Gold" : "Muted", true).Margin(0, 1, 6, 0);
                line.Children.Add(mark);
                var et = Kit.Txt(e.TrimEnd('。'), 12, neg ? "DirtyFg" : kept ? "Fg" : "Muted");
                et.TextWrapping = TextWrapping.Wrap; et.TextTrimming = TextTrimming.None;
                line.Children.Add(et);
                effs.Children.Add(line);
            }
            st.Children.Add(effs);

            var bottom = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 8, 0, 0) };
            bottom.Children.Add(Kit.Txt("本格", 11.5, "Dim").Margin(0, 2, 4, 0));
            bottom.Children.Add(Kit.Txt(sim.cap.ToString("N0"), 13, "Fg", true));
            int diff = sim.total - baseTotal;
            var dt = chosen ? Kit.Txt("现在的规划", 12, "Gold") : Kit.Txt(diff == 0 ? "全城 ±0" : "全城 " + diff.ToString("+#,0;−#,0"), 13, diff > 0 ? "KokuFg" : diff < 0 ? "DirtyFg" : "Dim", diff != 0);
            DockPanel.SetDock(dt, Dock.Right); bottom.Children.Add(dt);
            st.Children.Add(bottom);

            var box = new Border
            {
                Padding = new Thickness(12, 10, 12, 10), CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 10, 10),
                Background = chosen ? Kit.B("Head") : Kit.B("Bg4"), BorderBrush = chosen ? Kit.B("Gold") : Kit.B("Line"), BorderThickness = new Thickness(chosen ? 1.5 : 1),
                Child = st, Tag = pick, Cursor = Cursors.Hand, ToolTip = FacTip(f, sim.totals),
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

        static Border Tag(string text, string bg, string fg, string line) => new Border
        {
            Background = Kit.B(bg), BorderBrush = Kit.B(line), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
            Padding = new Thickness(4, 0, 4, 1), Margin = new Thickness(6, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = Kit.Txt(text, 10.5, fg),
        };

        static Border Chip(string text, string bg, string fg, string line) => new Border
        {
            Background = bg == null ? Brushes.Transparent : Kit.B(bg), BorderBrush = Kit.B(line), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(99), Padding = new Thickness(7, 0, 7, 1), Margin = new Thickness(0, 0, 4, 3),
            Child = Kit.Txt(text, 11.5, fg),
        };

        static Border AptChip(int k, int v) => new Border
        {
            BorderBrush = Kit.B(KindLine[k]), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 0, 5, 1),
            Child = Kit.Txt($"{Short[k]} {v}", 12, KindFg[k]), VerticalAlignment = VerticalAlignment.Center,
        };

        /// <summary>弹窗里点了一个设施 / 设为不开发 / 恢复这格：这一格换上它，关掉弹窗。</summary>
        public void Choose(DevPlan.Pick p)
        {
            if (_sel is int slot && !_plan.Picks[slot].Equals(p))
            {
                _plan.Picks[slot] = p;
                _lastGoal = null;
                _lastOutcome = null;
                ClosePicker();
                Changed();
            }
            else ClosePicker();
        }

        static readonly string[] Short = { "石", "商", "兵" };

        string FacTip(RawFacility f, int[] totals)
        {
            var lines = new List<string> { f.Name + $"（{f.Tier} 档）" };
            for (int t = 0; t < 3; t++) if (f.Self[t] > 0) lines.Add($"本格{District.KindName(t)}适性 +{f.Self[t]}");
            var adj = Enumerable.Range(0, 3).Where(t => f.Adj[t] > 0).Select(t => $"{District.KindName(t)} +{f.Adj[t]}").ToList();
            if (adj.Count > 0) lines.Add("相连各格适性 " + string.Join("　", adj));
            if (f.Desc.Length > 0) lines.Add("游戏说明：" + f.Desc.Replace("\n", ""));
            if (f.Pre >= 0) lines.Add("由「" + (_plan.Fac(f.Pre)?.Name ?? "") + "」升级");
            if (f.Resource >= 0) lines.Add("要这一格有特产「" + (_plan.Fac(f.Resource)?.Name ?? "") + "」");
            if (f.Creat != 0) lines.Add($"创造性 {f.Creat:+0;-0}");
            if (f.Cond != 0) lines.Add("要满足特殊条件（铁砲锻造：铁炮传来；教会类：基督教，推测）");
            lines.Add($"费用 {f.Cost:N0}");
            var now = _plan.Totals();
            lines.Add("换上后全城：" + string.Join("　", Enumerable.Range(0, 3).Select(t => $"{District.KindName(t)} {totals[t]:N0}" + (totals[t] != now[t] ? $"（{totals[t] - now[t]:+#,0;−#,0}）" : ""))));
            return string.Join("\n", lines);
        }

        // ================= 刷新 =================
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
                    c.Delta.Text = p.Kind < 0 ? (d.Kind >= 0 ? "撤" : "") : d.Kind < 0 ? "新" : p.Kind != d.Kind ? "改" : diff == 0 ? "" : diff.ToString("+#,0;−#,0");
                    c.Delta.Foreground = Kit.B(p.Kind == d.Kind && diff < 0 || p.Kind < 0 ? "DirtyFg" : "KokuFg");
                    var pf = _plan.Fac(p.Fac);
                    c.Fac.Text = p.Kind < 0 ? "不开发" : pf?.Name ?? "无设施";
                    c.Fac.Foreground = Kit.B(pf != null ? (_plan.Changed(d.Slot) ? "Gold" : "Fg") : "Dim");
                    c.Was.Text = _plan.Changed(d.Slot) ? "原 " + (d.Kind < 0 ? "未开发" : d.Facility.Length > 0 ? d.Facility : "无设施") : "";
                    c.Apt.Text = p.Kind < 0 ? BaseAptText(d) : $"{d.Cells} 格 · 适性 {d.Apt[p.Kind]}" + Plus(_plan.Bonus(d.Slot, p.Kind));
                    c.Box.ToolTip = PlanTip(d);
                }
                else
                {
                    c.Kind.Content = KindPill(d.Kind);
                    c.Cap.Text = d.Cap > 0 ? d.Cap.ToString("N0") : "";
                    c.Fac.Text = d.Facility.Length > 0 ? d.Facility : d.Kind == District.Undeveloped ? "" : "无设施";
                    c.Fac.Foreground = Kit.B(d.Facility.Length > 0 ? "Fg" : "Dim");
                    c.Was.Text = "";
                    c.Apt.Text = d.Cells <= 0 ? "" : d.Kind < 0 ? BaseAptText(d) : $"{d.Cells} 格 · 适性 {d.Apt[d.Kind]}" + Plus(d.Inc[d.Kind]);
                    c.Box.ToolTip = DistrictMap.Describe(d);
                }
                c.Was.Visibility = c.Was.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            if (PlanMode) { FillSummary(); _map.InvalidateVisual(); }
            Highlight();
        }

        static string Plus(int inc) => inc > 0 ? " + " + inc : "";
        static string BaseAptText(District d) => d.Cells <= 0 ? "" : $"{d.Cells} 格 · 适性 石{d.Apt[0]} 商{d.Apt[1]} 兵{d.Apt[2]}";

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
            return PlanMode ? s + "\n点一下 = 选设施" : s;
        }

        /// <summary>卡片边框：悬停的格和它相连的 = 金；弹窗正在编辑的 = 金边深金底；改过的 = 橙边。</summary>
        void Highlight()
        {
            var hot = _hot is int s0 ? _ds.FirstOrDefault(x => x.Slot == s0) : null;
            foreach (var kv in _cards)
            {
                bool sel = PlanMode && kv.Key == _sel;
                bool on = hot != null && (kv.Key == hot.Slot || hot.Links.Contains(kv.Key));
                bool changed = PlanMode && _plan.Changed(kv.Key);
                kv.Value.Box.BorderBrush = Kit.B(on || sel ? "Gold" : changed ? "DirtyLine" : "Line");
                kv.Value.Box.Background = sel ? Kit.B("HeadA") : hot != null && kv.Key == hot.Slot ? Kit.B("Head") : _idle;
            }
            if (_map != null) _map.Hot = _hot;
        }

        static readonly string[] KindBg = { "KokuBg", "Head", "RearBg" }, KindFg = { "KokuFg", "Gold", "RearFg" }, KindLine = { "KokuLine", "HeadLine", "RearLine" };
        public static Border KindPill(int kind) => kind >= 0 && kind < 3
            ? Kit.Pill(District.KindName(kind), KindBg[kind], KindFg[kind], KindLine[kind])
            : Kit.Pill(District.KindName(kind), "Bg3", "Dim", "BorderB");
        public static Border ResPill(string res) => Kit.Pill(res, "ResBg", "ResFg", "ResLine");
    }
}
