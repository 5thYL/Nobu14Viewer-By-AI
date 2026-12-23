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
        public Dictionary<string, Button> Buttons { get; } = new Dictionary<string, Button>();

        /// <summary>配队、部署页里面板多宽，省下来的都给表格。</summary>
        public const double W = 240;

        public OfficerPanel(IShell sh)
        {
            _sh = sh;
            Style = (Style)Application.Current.Resources["Card"];
            _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
            Child = _scroll;
            _none = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(30, 120, 30, 0),
                Children = { Kit.Txt("选择一名武将", 16, "Muted").Center(), Kit.Txt("此处显示四维、战法、专长进度和编制", 12.5, "Dim").Center().Margin(0, 8, 0, 0) },
            };
            _body = new StackPanel { Margin = new Thickness(14, 14, 14, 18), Children = { Head(), Stats(), Tactic(), Places(), Skills() } };
            _scroll.Content = new Grid { Children = { _none, _body } };
            Show(null);
        }

        // 控件只建一次，换人只换里面的字和颜色：没变的不动，多出来的行藏着留给下一个人用。
        readonly StackPanel _none, _body;

        public void Refresh() => Show(_cur != null && St.ByIdx.TryGetValue(_cur.Idx, out var o) ? o : null);

        public void Show(Officer o)
        {
            bool other = o?.Idx != _cur?.Idx; _cur = o; Buttons.Clear();
            _none.Visibility = o == null ? Visibility.Visible : Visibility.Collapsed; _body.Visibility = o == null ? Visibility.Collapsed : Visibility.Visible;
            if (o == null) return;
            ShowHead(o); ShowStats(o); ShowTactic(o); ShowPlaces(o); ShowSkills(o);
            if (other) _scroll.ScrollToTop();
        }

        static Button Btn(string text, Action act, string style = "Btn.Small")
        {
            var b = Kit.Btn(text, act, style); b.Height = 26; b.FontSize = 13; b.Padding = new Thickness(10, 0, 10, 0); return b;
        }
        static void Put(TextView t, string text, string fg) { t.Text = text; t.Foreground = Kit.B(fg); }
        static void Say(Button b, string text) { if (!Equals(b.Content, text)) { b.Content = text; System.Windows.Automation.AutomationProperties.SetName(b, text); } }
        static void On(UIElement x, bool on) => x.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        static TextView Label(string t) => Kit.Txt(t, 12, "Dim", true);
        static Border Rule() => new Border { Height = 1, Background = Kit.B("Line"), Margin = new Thickness(0, 14, 0, 12) };

        /// <summary>一组同样的行：要几行有几行，不够才新建，多的藏起来。</summary>
        sealed class Pool<T> where T : FrameworkElement
        {
            readonly Panel _host; readonly Func<T> _make; readonly List<T> _all = new List<T>(); int _n;
            public Pool(Panel host, Func<T> make) { _host = host; _make = make; }
            public void Begin() => _n = 0;
            public T Next() { if (_n == _all.Count) { var x = _make(); _all.Add(x); _host.Children.Add(x); } On(_all[_n], true); return _all[_n++]; }
            public void End() { for (int i = _n; i < _all.Count; i++) On(_all[i], false); }
        }

        // ---------------- 是谁、在哪、在干什么 ----------------
        TextView _name; Button _growth, _mark; Pool<FactLine> _facts; WrapPanel _line; TextView _held;
        sealed class FactLine : StackPanel
        {
            readonly TextView _label = Kit.Txt("", 12.5, "Dim"), _value = Kit.Txt("", 13.5, "Fg", false, true); public readonly Button Go;
            public FactLine(Action map)
            {
                Orientation = Orientation.Horizontal; Children.Add(Kit.Row(6, _label, _value).Margin(0, 0, 18, 2));
                Go = Btn("查看地图 ›", map, "Btn.Ghost"); Go.Height = 22; Go.Padding = new Thickness(0); Go.Margin = new Thickness(-8, 0, 18, 2); Children.Add(Go);
            }
            public void Set(Links.Fact f, bool map) { _label.Text = f.Label; Put(_value, f.Text, f.Fg); _value.To(f.Go); On(Go, map); }
        }
        UIElement Head()
        {
            var g = Kit.Cols(Kit.Star, Kit.Auto); var left = new StackPanel();
            left.Children.Add(_name = Kit.Txt("", 23, "Fg", true, true).To(() => _sh.ShowOfficer(_cur)));
            _growth = Btn("", () => _sh.ShowGrowthOfOfficer(_cur), "Btn.Ghost");
            _growth.HorizontalAlignment = HorizontalAlignment.Left; _growth.Padding = new Thickness(0); _growth.Height = 22; _growth.FontFamily = Kit.GameFont; _growth.FontSize = 13.5;
            left.Children.Add(_growth); g.Children.Add(left.At(0, 0));
            _mark = Btn("", () => { _sh.ToggleMark(_cur); Refresh(); }); _mark.VerticalAlignment = VerticalAlignment.Top; _mark.Margin = new Thickness(0, 4, 0, 0); g.Children.Add(_mark.At(0, 1));
            _line = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) }; _facts = new Pool<FactLine>(_line, () => new FactLine(() => { if (St.CastleOfOfficer(_cur) is Castle at) _sh.ShowOnMap(at); }));
            _held = Kit.Txt("", 13.5, "Alert", false, true).Wrap(); _held.Margin = new Thickness(0, 0, 0, 2);
            var st = new StackPanel(); st.Children.Add(g); st.Children.Add(_line); st.Children.Add(_held); return st;
        }
        void ShowHead(Officer o)
        {
            _name.FontSize = o.Name.Length > 5 ? 20 : 23; _name.Text = o.Name + " ›"; Say(_growth, o.GrowthName + " ›"); Buttons["成长类型"] = _growth;
            bool m = St.Marked.Contains(o.Idx); Say(_mark, m ? "★ 已标记" : "☆ 标记"); if (m) _mark.Foreground = Kit.B("Gold"); else _mark.ClearValue(Control.ForegroundProperty); Buttons["标记"] = _mark;
            _facts.Begin(); On(_held, false);
            foreach (var f in Links.FactsOf(_sh, o))
            {
                if (f.Long) { _held.Text = f.Text; On(_held, true); continue; }   // 整句话（被俘）自己占一行，会折行
                bool map = f.Label == "所属" && St.CastleOfOfficer(o) != null; var x = _facts.Next(); x.Set(f, map); if (map) Buttons["地图"] = x.Go;
            }
            _facts.End();
        }

        // ---------------- 四维：数值、成长、离下一点还差多少。不画条：长短就是前面那个数，白占宽度 ----------------
        readonly TextView[] _val = new TextView[4], _grow = new TextView[4], _next = new TextView[4];
        UIElement Stats()
        {
            var st = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            for (int k = 0; k < 4; k++)
            {
                var g = Kit.Cols(Kit.Px(38), Kit.Auto, Kit.Px(34), Kit.Star); g.Height = 25; g.Children.Add(Kit.Txt(SkillBoard.StatNames[k], 13, "Muted").At(0, 0));
                g.Children.Add((_val[k] = Parts.Num("", 18)).At(0, 1)); g.Children.Add((_grow[k] = Parts.Num("", 12.5, "Live", true)).At(0, 2)); _grow[k].VerticalAlignment = VerticalAlignment.Top; _grow[k].Margin = new Thickness(2, 2, 0, 0);
                _next[k] = Kit.Txt("", 11.5, "Dim"); _next[k].HorizontalAlignment = HorizontalAlignment.Right; g.Children.Add(_next[k].At(0, 3)); st.Children.Add(g);
            }
            return st;
        }
        void ShowStats(Officer o)
        {
            for (int k = 0; k < 4; k++)
            {
                int gr = o.Grow(k), v = o.Shown(k); Put(_val[k], v.ToString(), v >= 90 ? "Tier3" : v >= 80 ? "Tier2" : v < 60 ? "Muted" : "Fg"); _val[k].FontWeight = v >= 80 ? FontWeights.SemiBold : FontWeights.Normal;
                _grow[k].Text = gr > 0 ? "+" + gr : ""; _grow[k].Foreground = GrowFgConv.Of(gr); _next[k].Text = o.Exp[k] <= 0 ? "" : gr >= Officer.MaxGrow ? "已满" : $"再 {o.ToNext(k)} 升";
            }
        }

        // ---------------- 战法 ----------------
        StackPanel _tactic; TextView _tacName, _tacMain, _tacMore;
        UIElement Tactic()
        {
            _tacName = Kit.Txt("", 15.5, "Fg", true, true).To(() => _sh.ShowTactic(_cur.TacticName)); _tacMain = Kit.Txt("", 13).Wrap(); _tacMore = Kit.Txt("", 12, "Muted").Wrap();
            return _tactic = new StackPanel { Children = { Rule(), Kit.Row(10, Label("战法"), _tacName), _tacMain.Margin(0, 5, 0, 0), _tacMore.Margin(0, 3, 0, 0) } };
        }
        void ShowTactic(Officer o)
        {
            bool has = o.TacticName != "—"; On(_tactic, has); if (!has) return;
            var text = St.S.TacticFullText(o.TacticName); int nl = text.IndexOf('\n');
            _tacName.Text = o.TacticName + " ›"; _tacMain.Text = nl < 0 ? text : text.Substring(0, nl); _tacMore.Text = nl < 0 ? "" : text.Substring(nl + 1); On(_tacMore, nl >= 0);
        }

        // ---------------- 编制：在哪些配队、哪座城，直接加入、移出 ----------------
        StackPanel _places; TextView _free; Pool<PlaceLine> _seats; Button _join, _post;
        sealed class PlaceLine : Grid
        {
            readonly TextView _team = Kit.Txt("", 14, "Fg", true), _role = Kit.Txt("", 12.5, "Muted"), _where = Kit.Txt("", 13, "Fg", false, true); public readonly Button Out; OfficerDetailPage.PlanRef _at;
            public PlaceLine(Action<OfficerDetailPage.PlanRef> drop)
            {
                ColumnDefinitions.Add(new ColumnDefinition { Width = Kit.Star }); ColumnDefinitions.Add(new ColumnDefinition { Width = Kit.Auto }); Margin = new Thickness(0, 3, 0, 0);
                Children.Add(Kit.Row(8, _team, _role, _where).Margin(0, 5, 8, 5).At(0, 0)); Out = Btn("移出", () => drop(_at), "Btn.Ghost"); Out.Padding = new Thickness(4, 0, 0, 0); Children.Add(Out.At(0, 1));
            }
            public void Set(IShell sh, Row r)
            {
                var p = _at = (OfficerDetailPage.PlanRef)r.Tag;
                // 队名去配队页，城名去部署页
                if (p.Squad == null) { Put(_team, "散将", "Fg"); _team.To(null); On(_role, false); }
                else { Put(_team, p.Squad.Name, p.Which == "current" ? "Gold" : p.Which == "bench" ? "RearFg" : "Muted"); _team.To(() => sh.ShowSquad(p.Squad)); _role.Text = r.T[1]; On(_role, true); }
                On(_where, p.At != null || r.T[2] != "—"); Put(_where, p.At != null ? p.At.Name : r.T[2], p.At != null ? "Fg" : "Muted"); _where.FontFamily = p.At != null ? Kit.GameFont : Kit.UiFont; if (p.At != null) _where.To(() => sh.ShowDeploy(p.At)); else _where.To(null);
            }
        }
        UIElement Places()
        {
            var head = Kit.Cols(Kit.Star, Kit.Auto); head.Children.Add(Label("编制").At(0, 0));
            head.Children.Add(Kit.Row(6, _join = Btn("加入配队…", () => Acts.PickSquadFor(_sh, _cur, "bench")), _post = Btn("部署到城…", () => Acts.PickCastleFor(_sh, _cur))).At(0, 1));
            _free = Kit.Txt("未编队，未部署", 13, "Muted").Margin(0, 6, 0, 0); var rows = new StackPanel(); _seats = new Pool<PlaceLine>(rows, () => new PlaceLine(p => Acts.Drop(_sh, p, _cur)));
            return _places = new StackPanel { Children = { Rule(), head, _free, rows } };
        }
        void ShowPlaces(Officer o)
        {
            bool own = o.Force == St.PlayerCid; On(_places, own); if (!own) return;
            Buttons["加入配队"] = _join; Buttons["部署到城"] = _post; var rows = OfficerDetailPage.PlanRows(St, o); On(_free, rows.Count == 0);
            _seats.Begin(); foreach (var r in rows) { var x = _seats.Next(); x.Set(_sh, r); Buttons["移出:" + r.Id] = x.Out; } _seats.End();
        }

        // ---------------- 专长进度，直接设培养目标 ----------------
        StackPanel _skills; TextView _skillHead, _goal; Pool<SkillLine> _lines;
        sealed class SkillLine : Border
        {
            readonly Border _box; readonly TextView _rank = Kit.Txt("", 12, "Fg", true), _name = Kit.Txt("", 14.5, "Fg", true, true), _tick = Kit.Txt("✓", 12.5, "Live").Margin(6, 0, 0, 0), _eff = Kit.Txt("", 12, "Muted").Wrap().Margin(0, 1, 0, 0);
            readonly WrapPanel _needs = new WrapPanel { Margin = new Thickness(0, 1, 0, 1) }; readonly FrameworkElement[] _need = new FrameworkElement[4]; readonly TextView[] _have = new TextView[4]; public readonly Button Pick; SkillTile _t;
            public SkillLine(Action<SkillTile> open, Action<SkillTile> pick)
            {
                Padding = new Thickness(0, 6, 0, 6); BorderBrush = Kit.B("RowLine"); BorderThickness = new Thickness(0, 0, 0, 1);
                var g = Kit.Cols(Kit.Px(30), Kit.Star, Kit.Auto); g.RowDefinitions.Add(new RowDefinition()); g.RowDefinitions.Add(new RowDefinition()); _rank.HorizontalAlignment = HorizontalAlignment.Center;
                g.Children.Add((_box = new Border { Width = 22, Height = 19, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Child = _rank }).At(0, 0));
                for (int k = 0; k < 4; k++) _needs.Children.Add(_need[k] = Kit.Row(4, Kit.Txt("统武智政".Substring(k, 1), 11.5, "Dim"), _have[k] = Parts.Num("", 12.5)).Margin(0, 0, 8, 0));
                // 第二行起占满整宽：四维要求和效果不被右边的按钮挤掉
                Border Hit(UIElement x) { var h = new Border { Child = x, Cursor = Cursors.Hand, Background = Brushes.Transparent }; h.MouseLeftButtonUp += (s, e) => open(_t); return h; }
                g.Children.Add(Hit(Kit.Row(8, _name, _tick)).At(0, 1)); var low = Hit(new StackPanel { Children = { _needs, _eff } }).At(1, 1); Grid.SetColumnSpan(low, 2); g.Children.Add(low);
                Pick = Btn("", () => pick(_t), "Btn.Ghost"); Pick.Padding = new Thickness(8, 0, 8, 0); Pick.Height = 24; Pick.VerticalAlignment = VerticalAlignment.Center; g.Children.Add(Pick.At(0, 2)); Child = g;
            }
            public void Set(SkillTile t, bool own)
            {
                _t = t; bool ok = t.Tone == 0; On(_box, t.Rank.Length > 0); _box.Background = (Brush)Bg.Convert(t.Rank, null, null, null); _rank.Text = t.Rank; _rank.Foreground = (Brush)Fg.Convert(t.Rank, null, null, null);
                Put(_name, t.Name, ok ? "Live" : "Fg"); On(_tick, ok); bool any = false;
                for (int k = 0; k < 4; k++) { bool want = !ok && t.Need != null && t.Need[k] > 0; On(_need[k], want); if (want) { any = true; Put(_have[k], t.Have[k] + "/" + t.Need[k], t.Have[k] >= t.Need[k] ? "Live" : "Tier2"); } }
                On(_needs, any); _eff.Text = t.Effect.Length > 0 ? t.Effect : t.Desc; On(_eff, _eff.Text.Length > 0);
                On(Pick, own && (!ok || t.PickLit)); Say(Pick, t.PickLit ? t.Pick : "设为目标");
                if (t.PickLit) { Pick.Foreground = Kit.B("Gold"); Pick.Background = Kit.B("HeadA"); } else { Pick.ClearValue(Control.ForegroundProperty); Pick.ClearValue(Control.BackgroundProperty); }
            }
            static readonly RankConv Bg = new RankConv(true), Fg = new RankConv(false);
        }
        UIElement Skills()
        {
            _skillHead = Label(""); _goal = Kit.Txt("", 12, "Gold").Margin(0, 3, 0, 0); var rows = new StackPanel();
            _lines = new Pool<SkillLine>(rows, () => new SkillLine(t => _sh.ShowSkill(t.Sid), t => { var msg = PlanKit.PickForOfficer(_sh, _cur, t); _sh.Redraw(); Refresh(); _sh.Status(msg); }));
            return _skills = new StackPanel { Children = { Rule(), _skillHead, _goal, rows } };
        }
        void ShowSkills(Officer o)
        {
            bool has = St.S.GrowthById.TryGetValue(o.Growth, out var gt); On(_skills, has); if (!has) return;
            var goal = St.GoalOf(o); var tiles = gt.Skills.Select(x => SkillBoard.ForOfficer(St.S, o, x.skill, x.val, x.skill == goal?.Skill)).ToList(); PlanKit.FillOfficerPicks(St, o, tiles);
            _skillHead.Text = $"专长　已练成 {tiles.Count(t => t.Tone == 0)} / {tiles.Count}"; bool far = goal != null && !goal.Ok && goal.Reachable; On(_goal, far); if (far) _goal.Text = $"目标差 {goal.Points} 点 · {goal.Exp:N0} 经验";
            // 目标排最前，然后是尚缺得少的，已练成的在后
            bool own = o.Force == St.PlayerCid; _lines.Begin();
            foreach (var t in tiles.OrderBy(t => t.PickLit ? 0 : t.Tone == 0 ? 2 : 1).ThenBy(t => t.Tone == 0 ? 0 : t.Exp)) { var x = _lines.Next(); x.Set(t, own); if (own) Buttons["目标:" + t.Sid] = x.Pick; }
            _lines.End();
        }
    }

    static class TextExt { public static TextView Center(this TextView t) { t.HorizontalAlignment = HorizontalAlignment.Center; t.TextAlignment = TextAlignment.Center; t.TextWrapping = TextWrapping.Wrap; return t; } }
}
