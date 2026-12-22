using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;
using Nobu14Viewer.Ui.Pages;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 武将面板：列表旁边常驻，点谁看谁，不用离开列表。
    /// 从上往下：是谁、在哪、在干什么 → 四维和成长 → 战法 → 编制（在哪些配队 / 城，直接加入、移出）→ 专长进度（直接设培养目标）。
    /// </summary>
    public sealed class OfficerPanel : Border
    {
        readonly IShell _sh;
        readonly ScrollViewer _scroll;
        Officer _cur;
        Store St => _sh.Store;
        public Officer Current => _cur;
        /// <summary>面板里的按钮（测试按名字找）。</summary>
        public Dictionary<string, Button> Buttons { get; private set; } = new Dictionary<string, Button>();

        public OfficerPanel(IShell sh)
        {
            _sh = sh;
            Style = (Style)Application.Current.Resources["Card"];
            _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
            Child = _scroll;
            Show(null);
        }

        // 按住拖动连着换人：面板要跟着每一帧变。现做一个要近 10 毫秒，所以列表上每行会先看到的那个人，空下来就先做好，拖到时直接换上
        readonly Dictionary<int, (FrameworkElement view, Dictionary<string, Button> buttons)> _made = new Dictionary<int, (FrameworkElement, Dictionary<string, Button>)>();
        readonly Queue<Officer> _todo = new Queue<Officer>(); bool _busy;
        /// <summary>数据变了：备好的全作废，再按这份名单重新备。</summary>
        public void Prepare(IEnumerable<Officer> who)
        {
            _made.Clear(); _todo.Clear(); foreach (var o in who.Where(x => x != null).Distinct().Take(80)) _todo.Enqueue(o); if (!_busy) Later();
        }
        void Later() { if (_busy = _todo.Count > 0) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() => { if (_todo.Count > 0 && IsVisible) { var o = _todo.Dequeue(); if (!_made.ContainsKey(o.Idx)) Make(o); } else if (!IsVisible) _todo.Clear(); Later(); })); }
        internal int Prepared => _made.Count;
        (FrameworkElement view, Dictionary<string, Button> buttons) Make(Officer o)
        {
            var was = Buttons; Buttons = new Dictionary<string, Button>(); var v = Build(o); var r = (v, Buttons); Buttons = was;
            if (_scroll.ViewportWidth > 0) v.Measure(new Size(_scroll.ViewportWidth, double.PositiveInfinity)); return _made[o.Idx] = r;
        }
        /// <summary>拖动途中：备好了就直接换上。</summary>
        public void ShowLive(Officer o)
        {
            if (o == null) { Show(null); return; } if (o.Idx == _cur?.Idx) return;
            if (!_made.TryGetValue(o.Idx, out var m)) m = Make(o);
            _cur = o; Buttons = m.buttons; _scroll.Content = m.view; _scroll.ScrollToTop();
        }

        public void Refresh() => Show(_cur != null && St.ByIdx.TryGetValue(_cur.Idx, out var o) ? o : null);

        Button Btn(string key, string text, Action act, string style = "Btn.Small")
        {
            var b = Kit.Btn(text, act, style);
            b.Height = 26; b.FontSize = 13; b.Padding = new Thickness(10, 0, 10, 0);
            Buttons[key] = b;
            return b;
        }

        public void Show(Officer o)
        {
            bool other = o?.Idx != _cur?.Idx;
            _cur = o;
            Buttons = new Dictionary<string, Button>();
            if (o == null)
            {
                _scroll.Content = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(30, 120, 30, 0),
                    Children = { Kit.Txt("选择一名武将", 16, "Muted").Center(), Kit.Txt("此处显示四维、战法、专长进度和编制", 12.5, "Dim").Center().Margin(0, 8, 0, 0) },
                };
                return;
            }
            _made.Remove(o.Idx); _scroll.Content = Build(o);
            if (other) _scroll.ScrollToTop();
        }

        FrameworkElement Build(Officer o)
        {
            var st = new StackPanel { Margin = new Thickness(18, 14, 18, 18) };
            st.Children.Add(Head(o));
            st.Children.Add(Stats(o));
            if (o.TacticName != "—") st.Children.Add(Tactic(o));
            if (o.Force == St.PlayerCid) st.Children.Add(Places(o));
            st.Children.Add(Skills(o));
            return st;
        }

        static TextBlock Label(string t) => Kit.Txt(t, 12, "Dim", true);
        static Border Rule() => new Border { Height = 1, Background = Kit.B("Line"), Margin = new Thickness(0, 14, 0, 12) };

        UIElement Head(Officer o)
        {
            var g = Kit.Cols(Kit.Star, Kit.Auto);
            var left = new StackPanel();
            var nm = Kit.Txt(o.Name, 23, "Fg", true, true);
            left.Children.Add(nm);
            var chip = Btn("成长类型", o.GrowthName + " ›", () => _sh.ShowGrowthOfOfficer(o), "Btn.Ghost");
            chip.HorizontalAlignment = HorizontalAlignment.Left; chip.Padding = new Thickness(0); chip.Height = 22; chip.FontFamily = Kit.GameFont; chip.FontSize = 13.5;
            left.Children.Add(chip);
            g.Children.Add(left.At(0, 0));
            bool m = St.Marked.Contains(o.Idx);
            var act = Kit.Row(6, Btn("标记", m ? "★ 已标记" : "☆ 标记", () => { _sh.ToggleMark(o); Refresh(); }), Btn("详情", "完整详情", () => _sh.ShowOfficer(o)));
            if (m) Buttons["标记"].Foreground = Kit.B("Gold");
            act.VerticalAlignment = VerticalAlignment.Top; act.Margin = new Thickness(0, 4, 0, 0);
            g.Children.Add(act.At(0, 1));
            var st = new StackPanel(); st.Children.Add(g);
            var line = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            void Fact(string k, string v, string fg = "Fg") { if (string.IsNullOrEmpty(v) || v == "—") return; line.Children.Add(Kit.Row(6, Kit.Txt(k, 12.5, "Dim"), Kit.Txt(v, 13.5, fg, false, true)).Margin(0, 0, 18, 2)); }
            if (o.Force != St.PlayerCid) Fact("势力", o.CorpsLabel);
            Fact("在", o.CastleText);
            if (St.CastleOfOfficer(o) is Castle at)
            {
                var go = Btn("地图", "查看地图 ›", () => _sh.ShowOnMap(at), "Btn.Ghost"); go.Height = 22; go.Padding = new Thickness(0); go.Margin = new Thickness(-8, 0, 18, 2);
                line.Children.Add(go);
            }
            if (St.DeployOf(o) is var dp && dp.castle != null) Fact("部署到", dp.castle.Name + (dp.there ? "" : "（未到位）"), dp.there ? "Live" : "Alert");
            if (!o.Held) Fact("命令", o.ActionText, "RearFg");
            if (!o.InPlay && !o.Held) Fact("登场", o.DebutText, "DirtyFg");
            int b = St.MetaYear(o, true), d = St.MetaYear(o, false);
            if (b != 0) Fact("生卒", $"{b}–{(d != 0 ? d.ToString() : "?")}");
            st.Children.Add(line);
            if (o.Held) st.Children.Add(Kit.Txt(St.HeldNote(o), 13.5, "Alert").Wrap().Margin(0, 2, 0, 0));
            return st;
        }

        /// <summary>四维：基准实心、成长亮一截，满格 = 120；右边写成长和离下一点差多少。</summary>
        UIElement Stats(Officer o)
        {
            var st = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            for (int k = 0; k < 4; k++)
            {
                int bs = o.Base(k), gr = o.Grow(k), v = o.Shown(k);
                var g = Kit.Cols(Kit.Px(38), Kit.Px(40), Kit.Star, Kit.Px(104));
                g.Height = 27;
                g.Children.Add(Kit.Txt(SkillBoard.StatNames[k], 13, "Muted").At(0, 0));
                g.Children.Add(Parts.Num(v.ToString(), 18, v >= 90 ? "Tier3" : v >= 80 ? "Tier2" : v < 60 ? "Muted" : "Fg", v >= 80).At(0, 1));
                var track = new Grid { Height = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 12, 0) };
                track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(bs, GridUnitType.Star) });
                track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gr, GridUnitType.Star) });
                track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, 120 - bs - gr), GridUnitType.Star) });
                var bg = new Border { Background = Kit.B("BarTrack"), CornerRadius = new CornerRadius(3) }; Grid.SetColumnSpan(bg, 3); track.Children.Add(bg);
                track.Children.Add(new Border { Background = Kit.B(v >= 80 ? "BarFill" : "HeadLine"), CornerRadius = new CornerRadius(3) }.At(0, 0));
                if (gr > 0) track.Children.Add(new Border { Background = Kit.B("Live"), CornerRadius = new CornerRadius(3), Margin = new Thickness(1, 0, 0, 0) }.At(0, 1));
                g.Children.Add(track.At(0, 2));
                var gt = Kit.Row(6, gr > 0 ? Parts.Num("+" + gr, 13.5, "Live", true) : null, o.Exp[k] > 0 ? Kit.Txt(gr >= Officer.MaxGrow ? "已满" : $"再 {o.ToNext(k)} 升", 11.5, "Dim") : null);
                gt.HorizontalAlignment = HorizontalAlignment.Right;
                g.Children.Add(gt.At(0, 3));
                st.Children.Add(g);
            }
            return st;
        }

        UIElement Tactic(Officer o)
        {
            var text = St.S.TacticFullText(o.TacticName); int nl = text.IndexOf('\n');
            var st = new StackPanel();
            st.Children.Add(Rule());
            var nm = Kit.Txt(o.TacticName + " ›", 15.5, "Fg", true, true); nm.Cursor = Cursors.Hand; nm.MouseLeftButtonUp += (s, e) => _sh.ShowTactic(o.TacticName);
            st.Children.Add(Kit.Row(10, Label("战法"), nm));
            st.Children.Add(Kit.Txt(nl < 0 ? text : text.Substring(0, nl), 13).Wrap().Margin(0, 5, 0, 0));
            if (nl >= 0) st.Children.Add(Kit.Txt(text.Substring(nl + 1), 12, "Muted").Wrap().Margin(0, 3, 0, 0));
            return st;
        }

        UIElement Places(Officer o)
        {
            var st = new StackPanel();
            st.Children.Add(Rule());
            var head = Kit.Cols(Kit.Star, Kit.Auto);
            head.Children.Add(Label("编制").At(0, 0));
            head.Children.Add(Kit.Row(6, Btn("加入配队", "加入配队…", () => Acts.PickSquadFor(_sh, o, "bench")), Btn("部署到城", "部署到城…", () => Acts.PickCastleFor(_sh, o))).At(0, 1));
            st.Children.Add(head);
            var rows = OfficerDetailPage.PlanRows(St, o);
            if (rows.Count == 0) st.Children.Add(Kit.Txt("未编队，未部署", 13, "Muted").Margin(0, 6, 0, 0));
            foreach (var r in rows)
            {
                var p = (OfficerDetailPage.PlanRef)r.Tag;
                var g = Kit.Cols(Kit.Star, Kit.Auto);
                var what = p.Squad != null
                    ? Kit.Row(8, Kit.Txt(p.Squad.Name, 14, p.Which == "current" ? "Gold" : p.Which == "bench" ? "RearFg" : "Muted", true), Kit.Txt(r.T[1], 12.5, "Muted"), r.T[2] != "—" ? Kit.Txt(r.T[2], 13, "Fg", false, true) : null)
                    : Kit.Row(8, Kit.Txt("散将", 14, "Fg", true), Kit.Txt(r.T[2], 13, "Fg", false, true));
                var link = new Border { Child = what, Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(-8, 0, 0, 0), CornerRadius = new CornerRadius(6) }
                    .Clickable(() => { if (p.Squad != null) _sh.ShowSquad(p.Squad); else _sh.ShowDeploy(St.CastleByIdx(p.Castle)); });
                g.Children.Add(link.At(0, 0));
                var b = Btn("移出:" + r.Id, "移出", () => { if (p.Squad != null) Acts.Leave(_sh, p.Squad, p.Which, o); else Acts.RemoveLoose(_sh, p.Castle, o.Idx); }, "Btn.Ghost");
                g.Children.Add(b.At(0, 1));
                st.Children.Add(g.Margin(0, 3, 0, 0));
            }
            return st;
        }

        UIElement Skills(Officer o)
        {
            var st = new StackPanel();
            if (!St.S.GrowthById.TryGetValue(o.Growth, out var gt)) return st;
            var goal = St.GoalOf(o);
            var tiles = gt.Skills.Select(x => SkillBoard.ForOfficer(St.S, o, x.skill, x.val, x.skill == goal?.Skill)).ToList();
            PlanKit.FillOfficerPicks(St, o, tiles);
            st.Children.Add(Rule());
            var head = Kit.Cols(Kit.Star, Kit.Auto);
            head.Children.Add(Label($"专长　已练成 {tiles.Count(t => t.Tone == 0)} / {tiles.Count}").At(0, 0));
            if (goal != null && !goal.Ok && goal.Reachable) head.Children.Add(Kit.Txt($"目标差 {goal.Points} 点 · {goal.Exp:N0} 经验", 12, "Gold").At(0, 1));
            st.Children.Add(head);
            // 目标排最前，然后是尚缺得少的，已练成的在后
            foreach (var t in tiles.OrderBy(t => t.PickLit ? 0 : t.Tone == 0 ? 2 : 1).ThenBy(t => t.Tone == 0 ? 0 : t.Exp))
            {
                bool ok = t.Tone == 0;
                var g = Kit.Cols(Kit.Px(30), Kit.Star, Kit.Auto); g.RowDefinitions.Add(new RowDefinition()); g.RowDefinitions.Add(new RowDefinition());
                var rank = new Border { Width = 22, Height = 19, CornerRadius = new CornerRadius(4), Background = (Brush)new RankConv(true).Convert(t.Rank, null, null, null), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
                var rt = Kit.Txt(t.Rank, 12, "Fg", true); rt.Foreground = (Brush)new RankConv(false).Convert(t.Rank, null, null, null); rt.HorizontalAlignment = HorizontalAlignment.Center; rank.Child = rt;
                if (t.Rank.Length > 0) g.Children.Add(rank.At(0, 0));
                var below = new StackPanel(); var needs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
                var line = Kit.Row(8, Kit.Txt(t.Name, 14.5, ok ? "Live" : "Fg", true, true));
                if (ok) line.Children.Add(Kit.Txt("✓", 12.5, "Live").Margin(6, 0, 0, 0));
                else if (t.Need != null)
                    for (int k = 0, many = t.Need.Count(x => x > 0); k < 4; k++)
                        if (t.Need[k] > 0 && many > 2)   // 三项以上名字后面放不下，另起一行只写数字
                            needs.Children.Add(Kit.Row(4, Kit.Txt("统武智政".Substring(k, 1), 11.5, "Dim"), Parts.Num(t.Have[k] + "/" + t.Need[k], 12.5, t.Have[k] >= t.Need[k] ? "Live" : "Tier2")).Margin(0, 0, 8, 0));
                        else if (t.Need[k] > 0) line.Children.Add(Kit.Row(4, Kit.Txt("统武智政".Substring(k, 1), 11.5, "Dim"), Parts.Num(t.Have[k] + "/" + t.Need[k], 12.5, t.Have[k] >= t.Need[k] ? "Live" : "Tier2"), Parts.Bar(t.StatFrac[k], 26, t.Have[k] >= t.Need[k] ? "Live" : "Gold", 3)).Margin(10, 1, 0, 0));
                if (needs.Children.Count > 0) below.Children.Add(needs);
                var eff = t.Effect.Length > 0 ? t.Effect : t.Desc;
                if (eff.Length > 0) below.Children.Add(Kit.Txt(eff, 12, "Muted").Margin(0, 1, 0, 0));
                // 第二行起占满整宽：四维要求和效果不被右边的按钮挤掉
                Border Hit(UIElement x) { var h = new Border { Child = x, Cursor = Cursors.Hand, Background = Brushes.Transparent }; h.MouseLeftButtonUp += (s, e) => _sh.ShowSkill(t.Sid); return h; }
                g.Children.Add(Hit(line).At(0, 1)); var low = Hit(below).At(1, 1); Grid.SetColumnSpan(low, 2); g.Children.Add(low);
                if (o.Force == St.PlayerCid)
                {
                    var pb = Btn("目标:" + t.Sid, t.PickLit ? t.Pick : "设为目标", () => { var msg = PlanKit.PickForOfficer(_sh, o, t); _sh.Redraw(); Refresh(); _sh.Status(msg); }, "Btn.Ghost");
                    if (t.PickLit) { pb.Foreground = Kit.B("Gold"); pb.Background = Kit.B("HeadA"); }
                    pb.Padding = new Thickness(8, 0, 8, 0); pb.Height = 24; pb.FontSize = 13; pb.VerticalAlignment = VerticalAlignment.Center;
                    if (!ok || t.PickLit) g.Children.Add(pb.At(0, 2));
                }
                st.Children.Add(new Border { Child = g, Padding = new Thickness(0, 6, 0, 6), BorderBrush = Kit.B("RowLine"), BorderThickness = new Thickness(0, 0, 0, 1) });
            }
            return st;
        }
    }

    static class TextExt { public static TextBlock Center(this TextBlock t) { t.HorizontalAlignment = HorizontalAlignment.Center; t.TextAlignment = TextAlignment.Center; t.TextWrapping = TextWrapping.Wrap; return t; } }
}
