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
    /// 总览：现在的局面 + 现在该做什么。
    /// 左边势力地图（真实位置，调动画成箭头）；右边待办，按「去哪座城、从哪叫谁」归好，照着在游戏里点就行。
    /// 悬停待办 = 地图上亮出那座城；点 = 地图移过去；点地图上的城 = 左下角出这座城的卡片，能直接改定位、去部署。
    /// </summary>
    public sealed class HomePage : PageBase
    {
        readonly Grid _root = Kit.Cols(Kit.Star, Kit.Px(14), Kit.Px(470));
        public readonly MapView Map = new MapView();
        readonly StackPanel _todo = new StackPanel(), _kpi = new StackPanel { Orientation = Orientation.Horizontal };
        readonly ContentControl _castle = new ContentControl { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(14), Focusable = false };
        readonly Parts.Seg _layer;
        Recon _r = new Recon();
        Castle _picked;
        /// <summary>待办卡片（测试用）：目的城 → 要来的人。</summary>
        public readonly Dictionary<int, List<ReconItem>> Cards = new Dictionary<int, List<ReconItem>>();

        public HomePage(IShell shell) : base(shell)
        {
            _layer = new Parts.Seg(k => { Map.Layer = k; _layer.Select(k); Map.InvalidateVisual(); }, ("force", "势力"), ("role", "前线 / 后方"), ("troops", "兵力"));
            _layer.Select("force");
            var over = Kit.Row(8, _layer, Tool("本家", () => Map.FitOwn()), Tool("全国", () => Map.FitAll()));
            over.HorizontalAlignment = HorizontalAlignment.Left; over.VerticalAlignment = VerticalAlignment.Top; over.Margin = new Thickness(14);
            var legend = Kit.Row(6, Dot("Alert"), Kit.Txt("有人没到位", 12, "Muted"), Dot("RearFg").Margin(12, 0, 0, 0), Kit.Txt("后方", 12, "Muted"), Dash("Alert").Margin(12, 0, 0, 0), Kit.Txt("要你去调", 12, "Muted"), Dash("RearFg").Margin(12, 0, 0, 0), Kit.Txt("在路上", 12, "Muted"), Kit.Txt("滚轮缩放 · 拖动平移 · 双击进城", 12, "Dim").Margin(16, 0, 0, 0));
            var key = new Border { Child = legend, Background = Kit.B("Bg2"), BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 6, 12, 7), Opacity = 0.92,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(14), IsHitTestVisible = false };
            var left = new Grid();
            left.Children.Add(Map); left.Children.Add(over); left.Children.Add(key);
            left.SizeChanged += (s, e) => key.Visibility = left.ActualWidth >= 880 ? Visibility.Visible : Visibility.Collapsed;   // 窄了会和左下角的城卡片叠在一起
             left.Children.Add(_castle);
            _root.Children.Add(left.At(0, 0));
            _root.Children.Add(new ScrollViewer { Content = _todo, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Margin = new Thickness(0, 0, -12, 0) }.At(0, 2));
            _todo.Margin = new Thickness(0, 0, 14, 0);
            Map.RoleOf = c => St.RoleOf(c);
            Map.Issue = c => _r.CastleIssues.ContainsKey(c.Idx);
            Map.Hover += c => ShowCastle(c ?? _picked);
            Map.Picked += c => { _picked = c; ShowCastle(c); };
            Map.Opened += c => Shell.ShowCastle(c);
        }

        static Button Tool(string text, Action act) { var b = Kit.Btn(text, act, "Btn.Small"); b.Height = 32; b.Background = Kit.B("Bg2"); b.BorderBrush = Kit.B("Line"); return b; }
        static FrameworkElement Dot(string brush) => new Border { Width = 8, Height = 8, Background = Kit.B(brush), VerticalAlignment = VerticalAlignment.Center };
        static FrameworkElement Dash(string brush) => new Border { Width = 18, Height = 3, CornerRadius = new CornerRadius(2), Background = Kit.B(brush), VerticalAlignment = VerticalAlignment.Center };

        public override FrameworkElement View => _root;
        public override FrameworkElement HeadBar => _kpi;
        /// <summary>右栏滚动区（截图用）。</summary>
        public ScrollViewer Side => (ScrollViewer)_todo.Parent;

        public override void Render(PageState s)
        {
            _r = St.Reconcile();
            Kpi();
            Map.Player = St.PlayerCid;
            Map.SetCastles(St.Castles);
            var moves = _r.Items.Where(i => (i.Kind == ReconKind.Off || i.Kind == ReconKind.Moving) && i.Plan != null && i.Actual != null && i.Plan != i.Actual).ToList();
            Map.Moves = moves.GroupBy(i => (i.Actual, i.Plan, go: i.Kind == ReconKind.Moving)).Select(g => new MapView.Move { From = g.Key.Actual, To = g.Key.Plan, Going = g.Key.go, N = g.Count() }).ToList();
            if (_picked != null) _picked = St.CastleById(_picked.Id);
            ShowCastle(_picked);
            Todo();
            Map.InvalidateVisual();
        }

        void Kpi()
        {
            _kpi.Children.Clear();
            void K(string label, string value, string brush = "Fg")
            {
                var p = Kit.Row(7, Kit.Txt(label, 12.5, "Dim"), Parts.Num(value, 16, brush, true));
                _kpi.Children.Add(p.Margin(_kpi.Children.Count == 0 ? 6 : 24, 0, 0, 0));
            }
            var mine = St.PlayerCid == null ? St.Castles : St.Castles.Where(c => c.Force == St.PlayerCid).ToList();
            var offs = St.Offs.Where(o => (St.PlayerCid == null || o.Force == St.PlayerCid) && o.DebutText == "是").ToList();
            var goals = offs.Select(St.GoalOf).Where(g => g != null).ToList();
            K("城", mine.Count.ToString()); K("前线", mine.Count(c => St.RoleOf(c) == "front").ToString()); K("兵力", mine.Sum(c => c.Troops).ToString("N0"));
            K("武将", offs.Count.ToString()); K("已标记", offs.Count(o => St.Marked.Contains(o.Idx)).ToString());
            if (goals.Count > 0) K("练成", $"{goals.Count(g => g.Ok)}/{goals.Count}", "Live");
        }

        // ================= 待办 =================
        void Head(string title, string right, string brush = "Fg", Action more = null, string moreText = null)
        {
            var g = Kit.Cols(Kit.Star, Kit.Auto);
            g.Children.Add(Kit.Row(10, Kit.Txt(title, 16, brush, true), Kit.Txt(right, 13, "Muted")).At(0, 0));
            if (more != null) { var b = Kit.Btn(moreText, more, "Btn.Ghost"); b.Height = 26; b.FontSize = 12.5; b.Padding = new Thickness(8, 0, 8, 0); g.Children.Add(b.At(0, 1)); }
            _todo.Children.Add(g.Margin(2, _todo.Children.Count == 0 ? 0 : 20, 0, 8));
        }
        Border Card(UIElement child, Action click, Castle hover = null)
        {
            var b = new Border { Background = Kit.B("Bg2"), BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 14, 11), Margin = new Thickness(0, 0, 0, 8), Child = child };
            if (click != null) b.Clickable(click, "Bg4");
            if (hover != null) { b.MouseEnter += (s, e) => { Map.Selected = hover.Idx; }; b.MouseLeave += (s, e) => { Map.Selected = _picked?.Idx; }; }
            return b;
        }
        TextBlock Name(Officer o, double size = 14)
        {
            var t = Kit.Txt(o?.Name ?? "？", size, "Fg", false, true);
            if (o == null) return t;
            t.Cursor = Cursors.Hand;
            t.MouseEnter += (s, e) => t.Foreground = Kit.B("Gold"); t.MouseLeave += (s, e) => t.Foreground = Kit.B("Fg");
            t.MouseLeftButtonUp += (s, e) => { e.Handled = true; Shell.ShowOfficer(o); };
            return t;
        }

        void Todo()
        {
            _todo.Children.Clear(); Cards.Clear();
            var off = _r.Items.Where(i => i.Kind == ReconKind.Off && i.Plan != null).ToList();
            foreach (var g in off.GroupBy(i => i.Plan.Idx)) Cards[g.Key] = g.ToList();
            Action all = () => Shell.Navigate(new PageState("dispatch", "dispatch"));
            if (off.Count > 0)
            {
                Head("要调动", $"{off.Count} 人 → {Cards.Count} 座城", "Alert", all, "完整对账 ›");
                foreach (var kv in Cards.OrderByDescending(x => St.RoleOf(St.CastleByIdx(x.Key)) == "front").ThenByDescending(x => x.Value.Count))
                {
                    var c = St.CastleByIdx(kv.Key); var st = new StackPanel();
                    var h = Kit.Cols(Kit.Star, Kit.Auto);
                    var squads = string.Join("、", kv.Value.Select(i => i.OwnerText).Distinct());
                    h.Children.Add(Kit.Row(9, Kit.Txt(c.Name, 17, "Fg", true, true), St.RoleOf(c) == "front" ? Kit.Pill("前线", "ComBg", "Gold", "ComLine") : St.RoleOf(c) == "rear" ? Kit.Pill("后方", "RearBg", "RearFg", "RearLine") : null, Kit.Txt(squads, 12.5, "Muted")).At(0, 0));
                    h.Children.Add(Kit.Row(3, Parts.Num(kv.Value.Count.ToString(), 17, "Alert", true), Kit.Txt("人要来", 12, "Muted")).At(0, 1));
                    st.Children.Add(h);
                    foreach (var from in kv.Value.GroupBy(i => i.Actual?.Name ?? "？").OrderByDescending(x => x.Count()))
                    {
                        var line = Kit.Cols(Kit.Px(96), Kit.Star);
                        var fc = from.First().Actual;
                        line.Children.Add(Kit.Txt("从 " + from.Key, 13, "Muted", false, true).At(0, 0));
                        ((FrameworkElement)line.Children[0]).VerticalAlignment = VerticalAlignment.Top;
                        var names = new WrapPanel();
                        foreach (var i in from) names.Children.Add(Kit.Row(4, Name(i.O), i.Dest != null ? Kit.Txt("正去" + i.Dest.Name, 11.5, "DirtyFg") : null).Margin(0, 0, 14, 2));
                        line.Children.Add(names.At(0, 1));
                        st.Children.Add(line.Margin(0, 6, 0, 0));
                    }
                    _todo.Children.Add(Card(st, () => { _picked = c; Map.Focus(c); ShowCastle(c); }, c));
                }
            }
            else
            {
                bool any = St.Plan.Values.Any(p => !p.IsEmpty);
                Head(any ? "都到位了" : "还没有部署", any ? "计划里的人都在该在的城" : "把配队部署到城，这里就会告诉你该叫谁去哪", any ? "Live" : "Fg", any ? all : () => Shell.Navigate(new PageState("deploy", "deploy")), any ? "完整对账 ›" : "去部署 ›");
            }

            var bad = _r.Items.Where(i => i.Kind == ReconKind.Missing || i.Kind == ReconKind.Conflict).ToList();
            if (bad.Count > 0)
            {
                Head("计划有问题", bad.Count + " 人", "Alert");
                var st = new StackPanel();
                foreach (var i in bad) st.Children.Add(Pair(i.O != null ? Name(i.O) : Kit.Txt(i.Name, 14), Kit.Txt(i.Note, 12.5, "Muted")));
                _todo.Children.Add(Card(st, null));
            }
            var going = _r.Items.Where(i => i.Kind == ReconKind.Moving).ToList();
            if (going.Count > 0)
            {
                Head("在路上", going.Count + " 人", "RearFg");
                var w = new WrapPanel();
                foreach (var i in going) w.Children.Add(Kit.Row(5, Name(i.O), Kit.Txt("→ " + i.Plan?.Name, 12.5, "RearFg", false, true)).Margin(0, 1, 18, 3));
                _todo.Children.Add(Card(w, null));
            }
            Training();
            Idle();
        }

        static FrameworkElement Pair(FrameworkElement a, FrameworkElement b)
        {
            var g = Kit.Cols(Kit.Px(96), Kit.Star);
            g.Children.Add(a.At(0, 0)); g.Children.Add(b.At(0, 1));
            g.Margin = new Thickness(0, 2, 0, 2);
            return g;
        }

        void Training()
        {
            var mine = St.Offs.Where(o => o.Force == St.PlayerCid && o.DebutText == "是").Select(o => (o, g: St.GoalOf(o))).Where(x => x.g != null && x.g.Reachable).ToList();
            // 练成了、在某个配队的目标里、还没进当前：可以换上了
            var ready = mine.Where(x => x.g.Ok).SelectMany(x => St.Squads.Where(q => q.Target.Contains(x.o.Idx) && !q.Current.Contains(x.o.Idx)).Select(q => (x.o, x.g, q))).ToList();
            if (ready.Count > 0)
            {
                Head("练成了，可以换上", ready.Count + " 人", "Live");
                var st = new StackPanel();
                foreach (var (o, g, q) in ready.Take(8))
                {
                    var row = Kit.Cols(Kit.Px(96), Kit.Star, Kit.Auto);
                    row.Children.Add(Name(o).At(0, 0));
                    row.Children.Add(Kit.Txt($"{St.S.SkillName(g.Skill)} · 「{q.Name}」的目标", 12.5, "Muted").At(0, 1));
                    var b = Kit.Btn("换进当前", () => Acts.Join(Shell, q, "current", o), "Btn.Small"); b.Height = 24; b.FontSize = 12; row.Children.Add(b.At(0, 2));
                    st.Children.Add(row.Margin(0, 2, 0, 2));
                }
                _todo.Children.Add(Card(st, null));
            }
            var near = mine.Where(x => !x.g.Ok).OrderBy(x => x.g.Exp).ToList();
            if (near.Count == 0) return;
            Head("快练成了", $"还在练 {near.Count} 人", "Fg", () => Shell.Navigate(new PageState("train", "train")), "全部培养 ›");
            var list = new StackPanel();
            foreach (var (o, g) in near.Take(6))
            {
                var row = Kit.Cols(Kit.Px(96), Kit.Px(84), Kit.Star, Kit.Auto);
                row.Children.Add(Name(o).At(0, 0));
                row.Children.Add(Kit.Txt(St.S.SkillName(g.Skill), 13, "Muted", false, true).At(0, 1));
                var bar = Parts.Bar(g.Frac, 150, "Gold"); bar.HorizontalAlignment = HorizontalAlignment.Left; row.Children.Add(bar.At(0, 2));
                row.Children.Add(Kit.Row(4, Kit.Txt("差", 12, "Dim"), Parts.Num(g.Exp.ToString("N0"), 13.5, "Fg", true)).At(0, 3));
                list.Children.Add(row.Margin(0, 3, 0, 3));
            }
            _todo.Children.Add(Card(list, null));
        }

        void Idle()
        {
            var busy = St.InAnySquad(); foreach (var p in St.Plan.Values) busy.UnionWith(p.Loose);
            var idle = St.Offs.Where(o => o.Force == St.PlayerCid && o.DebutText == "是" && !busy.Contains(o.Idx)).OrderByDescending(o => Math.Max(o.Now(0), Math.Max(o.Now(1), o.Now(2))) * 3 + o.Now(0) + o.Now(1) + o.Now(2) + o.Now(3)).ToList();
            if (idle.Count == 0) return;
            Head("没编队的强将", $"共 {idle.Count} 人没编队", "Fg", () => Shell.Navigate(new PageState("list", "list")), "全部武将 ›");
            var st = new StackPanel();
            foreach (var o in idle.Take(6))
            {
                var row = Kit.Cols(Kit.Px(96), Kit.Px(136), Kit.Star, Kit.Auto);
                row.Children.Add(Name(o).At(0, 0));
                var ns = new StackPanel { Orientation = Orientation.Horizontal };
                for (int k = 0; k < 4; k++) { int v = o.Shown(k); var n = Parts.Num(v.ToString(), 14, v >= 90 ? "Tier3" : v >= 80 ? "Tier2" : "Muted", v >= 80); n.Width = 32; ns.Children.Add(n); }
                row.Children.Add(ns.At(0, 1));
                row.Children.Add(Kit.Txt(o.TacticName + "　" + o.CastleText, 12.5, "Muted").At(0, 2));
                var b = Kit.Btn("编队…", () => Acts.PickSquadFor(Shell, o, "bench"), "Btn.Ghost"); b.Height = 24; b.FontSize = 12; b.Padding = new Thickness(8, 0, 8, 0); row.Children.Add(b.At(0, 3));
                st.Children.Add(row.Margin(0, 1, 0, 1));
            }
            _todo.Children.Add(Card(st, null));
        }

        // ================= 地图左下角：这座城 =================
        void ShowCastle(Castle c)
        {
            if (c == null) { _castle.Content = null; return; }
            var st = new StackPanel { MinWidth = 300 };
            bool own = c.Force == St.PlayerCid;
            var h = Kit.Cols(Kit.Star, Kit.Auto);
            h.Children.Add(Kit.Row(8, Kit.Txt(c.Name, 18, "Fg", true, true), Kit.Txt(c.Kind + (own ? "" : " · " + St.ForceLabel(c.Force)), 12.5, "Muted")).At(0, 0));
            st.Children.Add(h);
            var nums = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 0) };
            foreach (var (k, v) in new[] { ("兵力", c.Troops.ToString("N0")), ("人口", c.Population.ToString("N0")), ("武将", c.NOfficers.ToString()), ("民忠", c.Loyalty.ToString()) })
                nums.Children.Add(Kit.Row(5, Kit.Txt(k, 12, "Dim"), Parts.Num(v, 14, "Fg", true)).Margin(0, 0, 16, 0));
            st.Children.Add(nums);
            if (own)
            {
                St.Plan.TryGetValue(c.Idx, out var p);
                if (p != null && !p.IsEmpty)
                    st.Children.Add(Kit.Txt("部署　" + string.Join("、", p.Squads.Select(i => St.SquadById(i)?.Name).Where(x => x != null)) + (p.Loose.Count > 0 ? (p.Squads.Count > 0 ? " · " : "") + $"散将 {p.Loose.Count}" : ""), 12.5, "Muted").Margin(0, 5, 0, 0));
                if (c == _picked)
                {
                    var seg = new Parts.Seg(k => { var msg = St.SetRole(c, k == "none" ? null : k); if (msg == null) return; Shell.RolesChanged(); Render(null); Shell.Status(msg); }, ("front", "前线"), ("none", "未标"), ("rear", "后方"));
                    seg.Select(St.RoleOf(c) ?? "none");
                    var row = Kit.Row(8, seg, Tool("部署", () => Shell.ShowDeploy(c)), Tool("城池详情", () => Shell.ShowCastle(c)));
                    st.Children.Add(row.Margin(0, 9, 0, 0));
                }
            }
            _castle.Content = new Border { Background = Kit.B("PopBg"), BorderBrush = Kit.B("BorderB"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 11, 16, 13), Child = st, Opacity = 0.97 };
        }
    }
}
