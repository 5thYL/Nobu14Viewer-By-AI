using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;
using Nobu14Viewer.Infra;
using Nobu14Viewer.Ui.Pages;

namespace Nobu14Viewer.Ui
{
    /// <summary>可以搜到 / 挑到的一项。</summary>
    public sealed class FindItem
    {
        public string Kind, Name, Sub = "", Color = "Muted";
        public int Weight;          // 同样匹配时谁在前（自己人、已标记的靠前）
        public Action Go;
        /// <summary>里面有谁（配队的成员）：打人名也找得到这一项，对上的人写在最前面。</summary>
        public string[] Who = new string[0];
        string _hans;
        public string Hans_ => _hans ?? (_hans = Hans.FromHant(Name));

        /// <summary>匹配得多好：0 不匹配；越大越好。原文 / 简体 / 全拼 / 首字母都行。</summary>
        public int Score(string q) => Score(q, Hans.FromHant(q));
        /// <summary>h = q 的简体。列表里挨个比的时候只换一次。</summary>
        public int Score(string q, string h)
        {
            if (q.Length == 0) return 1 + Weight;
            if (Name == q || Hans_ == h) return 1000 + Weight;
            if (Name.StartsWith(q, StringComparison.Ordinal) || Hans_.StartsWith(h, StringComparison.Ordinal)) return 700 + Weight;
            if (Name.Contains(q) || Hans_.Contains(h)) return 500 + Weight;
            switch (Pinyin.Rank(q, Name))   // 各档拉开，加分再多也不会越档
            {
                case 4: return 900 + Weight;
                case 3: return 650 + Weight - Math.Min(10, Name.Length);
                case 2: return 400 + Weight - Math.Min(10, Name.Length);
                case 1: return 200 + Weight - Math.Min(10, Name.Length);
            }
            return Sub.Contains(q) || Who.Any(x => Is(x, q, h)) ? 60 + Weight : 0;
        }
        static bool Is(string name, string q, string h) => name.Contains(q) || Hans.FromHant(name).Contains(h) || Pinyin.Rank(q, name) >= 3;
        /// <summary>后面的小字。人多时写前 5 个和总数。</summary>
        public string SubFor(string q)
        {
            if (Who.Length == 0) return Sub; var h = Hans.FromHant(q);
            var l = q.Length == 0 ? Who : Who.OrderByDescending(x => Is(x, q, h)).ToArray();
            return Sub + "　" + string.Join("、", l.Take(5)) + (l.Length > 5 ? $" 等 {l.Length} 人" : "");
        }
    }

    /// <summary>各类可搜的东西怎么列出来。</summary>
    public static class Find
    {
        public static IEnumerable<FindItem> Officers(Store st, IEnumerable<Officer> list, Action<Officer> go) => list.Where(o => o.Name.Trim().Length > 0).Select(o => new FindItem
        {
            Kind = "武将", Name = o.Name, Color = o.Force == st.PlayerCid ? "Gold" : "Muted", Weight = (o.Force == st.PlayerCid ? 60 : 0) + (st.Marked.Contains(o.Idx) ? 30 : 0) + (o.InPlay ? 10 : 0) + (o.Shown(0) + o.Shown(1) + o.Shown(2) + o.Shown(3)) / 20,
            Sub = $"{o.Shown(0)} {o.Shown(1)} {o.Shown(2)} {o.Shown(3)}　{o.TacticName}　{(o.Force == st.PlayerCid ? o.CastleText + (st.DeployOf(o) is var dp && dp.castle != null && !dp.there ? " → 部署 " + dp.castle.Name : "") : o.CorpsLabel)}" + (o.Held ? "　" + o.HeldText : ""), Go = () => go(o),
        });
        public static IEnumerable<FindItem> OwnCastles(Store st, Action<Castle> go) => st.Castles.Where(c => c.Force == st.PlayerCid)
            .OrderBy(c => st.RoleOf(c) == "front" ? 0 : st.RoleOf(c) == null ? 1 : 2).ThenByDescending(c => c.Troops).Select(c => { var x = Castle(st, c, go); x.Weight = 0; return x; });   // 和城池页同样的次序：前线在前，再按最大兵力
        public static FindItem Castle(Store st, Castle c, Action<Castle> go) => new FindItem
        {
            Kind = "城池", Name = c.Name, Color = "RearFg", Weight = (c.Force == st.PlayerCid ? 55 : 0) + (c.IsMain ? 8 : 0),
            Sub = $"{c.Kind}　最大兵力 {c.Troops:N0}　人口 {c.Population:N0}　" + (c.Force == st.PlayerCid ? Store.RoleText(st.RoleOf(c)) + (st.Plan.TryGetValue(c.Idx, out var p) && !p.IsEmpty ? "　" + string.Join("、", p.Squads.Select(i => st.SquadById(i)?.Name)) : "") : st.ForceLabel(c.Force)), Go = () => go(c),
        };
        public static IEnumerable<FindItem> Squads(Store st, Action<Squad> go) => st.Squads.Select((s, i) => new FindItem
        {
            Kind = "配队", Name = s.Name, Color = "KokuFg", Weight = 50,
            Sub = (st.SquadCastle(s) is int ci ? "部署于 " + st.CastleByIdx(ci)?.Name : "未部署") + (s.All().Any() ? "" : "　尚无成员"), Go = () => go(s),
            Who = s.Deployed().Concat(s.Target).Distinct().Select(x => st.ByIdx.TryGetValue(x, out var o) ? o.Name : "#" + x).ToArray(),
        });
        public static IEnumerable<FindItem> All(IShell sh)
        {
            var st = sh.Store;
            foreach (var x in Officers(st, st.Offs, sh.ShowOfficer)) yield return x;
            foreach (var c in st.Castles) yield return Castle(st, c, sh.ShowCastle);
            foreach (var x in Squads(st, sh.ShowSquad)) yield return x;
            foreach (var k in st.S.Skills) yield return new FindItem { Kind = "专长", Name = k.Name, Color = "ResFg", Weight = 20, Sub = k.EffectCell.Length > 0 ? k.EffectCell : k.Desc, Go = () => sh.ShowSkill(k.Id) };
            foreach (var t in st.S.TacticById.Where(t => st.S.TacticRow(t.Value).sys != "特性"))   // 特性战法就是同名专长的触发效果，不重复列
                yield return new FindItem { Kind = "战法", Name = t.Value, Color = "DirtyFg", Weight = 20, Sub = st.S.TacticDesc(t.Value), Go = () => sh.ShowTactic(t.Value) };
            foreach (var g in st.S.GrowthTypes) yield return new FindItem { Kind = "成长", Name = g.Name, Weight = 10, Sub = $"{g.Skills.Count} 种专长", Go = () => sh.ShowGrowthType(g.Id) };
        }
    }

    /// <summary>搜索 / 挑选窗：打字即筛，↑↓ 选，回车确定，Esc 关。放在主窗口的模态层里。</summary>
    public sealed class Palette : Border
    {
        /// <summary>一屏几行：按窗口高度，8 到 14 行。</summary>
        static int Max => Math.Max(8, Math.Min(14, (int)(((Application.Current?.MainWindow?.ActualHeight ?? 900) - 240) / RowH)));
        const double RowH = 36;
        const int PerKind = 2;
        readonly TextBox _box = new TextBox();
        readonly StackPanel _list = new StackPanel();
        readonly ScrollViewer _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        internal ScrollViewer Scroller => _scroll;
        readonly TextView _empty = Kit.Txt("没有找到结果", 13.5, "Muted");
        readonly List<FindItem> _all;
        readonly Action _close;
        List<FindItem> _hits = new List<FindItem>();
        Dictionary<string, int> _totals; string _only; Point _mouse; int _at, _filled;
        public IReadOnlyList<FindItem> Hits => _hits;
        public TextBox Box => _box;

        public Palette(string title, IEnumerable<FindItem> items, Action close)
        {
            _all = items.ToList(); _close = close;
            Width = 680; VerticalAlignment = VerticalAlignment.Top;
            Background = Kit.B("PopBg"); BorderBrush = Kit.B("BorderB"); BorderThickness = new Thickness(1); CornerRadius = new CornerRadius(14); Padding = new Thickness(10);
            Effect = new DropShadowEffect { BlurRadius = 40, ShadowDepth = 12, Opacity = 0.6, Color = Colors.Black };
            _box.Tag = title; _box.Height = 44; _box.FontSize = 17; _box.Background = Brushes.Transparent; _box.BorderThickness = new Thickness(0); _box.Padding = new Thickness(6, 0, 6, 0);
            _box.TextChanged += (s, e) => { _only = null; Filter(); };
            _scroll.Content = _list; _scroll.ScrollChanged += (s, e) => Fill((int)((e.VerticalOffset + e.ViewportHeight) / RowH) + 2);
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Down) { Mark(_at + 1); e.Handled = true; }
                else if (e.Key == Key.Up) { Mark(_at - 1); e.Handled = true; }
                else if (e.Key == Key.PageDown) { Mark(Math.Min(_hits.Count - 1, _at + Max - 1)); e.Handled = true; }
                else if (e.Key == Key.PageUp) { Mark(Math.Max(0, _at - Max + 1)); e.Handled = true; }
                else if (e.Key == Key.Enter) { Go(_at); e.Handled = true; }
            };
            Loaded += (s, e) => _box.Focus();
            _empty.Margin = new Thickness(12, 14, 0, 14);
            var foot = Kit.Txt("滚轮或 ↑ ↓ 选择　Enter 确定　Esc 关闭　可输入原文、简体、拼音或首字母", 11.5, "Dim").Margin(8, 8, 0, 0);
            var st = new StackPanel();
            st.Children.Add(_box);
            st.Children.Add(new Border { Height = 1, Background = Kit.B("Line"), Margin = new Thickness(0, 6, 0, 6) });
            st.Children.Add(_scroll); st.Children.Add(foot);
            Child = st;
            Filter();
        }

        void Filter()
        {
            var q = _box.Text.Trim();
            var qh = Hans.FromHant(q); var found = _all.Select((x, i) => (x, i, s: x.Score(q, qh))).Where(x => x.s > 0 && (_only == null || x.x.Kind == _only)).OrderByDescending(x => x.s).ThenBy(x => x.i).ToList();
            var total = found.GroupBy(x => x.x.Kind).ToDictionary(g => g.Key, g => g.Count());
            // 只有一类（挑配队、挑城，或点了「共 N 个」）：全列出来，往下滚。
            // 有好几类：每类先保两个位置，剩下的按匹配程度填，一屏看得完；同类放一起，匹配最好的类型在最上面
            bool one = total.Count == 1; int max = one ? found.Count : Max, keep = Math.Max(1, Math.Min(PerKind, max / Math.Max(1, total.Count)));
            var take = new HashSet<int>(found.GroupBy(x => x.x.Kind).SelectMany(g => g.Take(keep)).Select(x => x.i));
            foreach (var f in found) { if (take.Count >= max) break; take.Add(f.i); }
            _hits = found.Where(x => take.Contains(x.i)).GroupBy(x => x.x.Kind).SelectMany(g => g).Select(x => x.x).ToList();
            // 列不完时末行只露一半，看得出下面还有
            _scroll.MaxHeight = one ? (Max - 0.5) * RowH : double.PositiveInfinity; _scroll.ScrollToTop();
            _list.Children.Clear(); _filled = 0;
            if (_hits.Count == 0) { _list.Children.Add(_empty); return; }
            for (int i = 0; i < _hits.Count; i++)
            {
                int k = i; bool first = i == 0 || _hits[i - 1].Kind != _hits[i].Kind;
                var row = new Border { Height = RowH, Margin = new Thickness(0, first && i > 0 ? 5 : 0, 0, 0), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 0, 12, 0), Background = Brushes.Transparent, Cursor = Cursors.Hand };
                // 列表在鼠标底下滚过去也会发 MouseMove：鼠标真的动了才跟着选，免得抢走方向键选中的那行
                row.MouseMove += (s, e) => { var at = e.GetPosition(this); if (at == _mouse) return; _mouse = at; if (_at != k) Mark(k, false); };
                row.MouseLeftButtonUp += (s, e) => { e.Handled = true; Go(k); };
                _list.Children.Add(row);
            }
            _totals = total; Fill(Max + 1); _at = 0; Mark(0);
        }

        /// <summary>行里的字滚到了才做：挑武将时有几百行。</summary>
        void Fill(int upTo)
        {
            for (; _filled < _hits.Count && _filled <= upTo; _filled++)
            {
                int i = _filled; var h = _hits[i];
                var g = Kit.Cols(Kit.Px(46), Kit.Auto, Kit.Star, Kit.Auto);
                if (i == 0 || _hits[i - 1].Kind != h.Kind)
                {
                    g.Children.Add(Kit.Txt(h.Kind, 12, h.Color).At(0, 0)); int n = _totals[h.Kind];
                    if (_only != null) g.Children.Add(Kit.Txt($"共 {n} 个　‹ 全部类型", 11.5, "Muted").Margin(12, 1, 0, 0).To(() => Only(null)).At(0, 3));
                    else if (n > _hits.Count(x => x.Kind == h.Kind)) g.Children.Add(Kit.Txt($"共 {n} 个 ›", 11.5, "Muted").Margin(12, 1, 0, 0).To(() => Only(h.Kind)).At(0, 3));
                    else if (n > Max) g.Children.Add(Kit.Txt($"共 {n} 个", 11.5, "Dim").Margin(12, 1, 0, 0).At(0, 3));
                }
                g.Children.Add(Kit.Txt(h.Name, 15.5, "Fg", true, true).At(0, 1));
                g.Children.Add(Kit.Txt(h.SubFor(_box.Text.Trim()), 12.5, "Muted").Margin(16, 1, 0, 0).At(0, 2));
                ((Border)_list.Children[i]).Child = g;
            }
        }

        /// <summary>只看这一类，全部列出；null = 回到各类都带几个。</summary>
        internal void Only(string kind) { _only = kind; Filter(); _box.Focus(); }

        void Mark(int i, bool show = true)
        {
            if (_hits.Count == 0) return;
            ((Border)_list.Children[_at]).Background = Brushes.Transparent;
            _at = (i + _hits.Count) % _hits.Count; var row = (Border)_list.Children[_at]; row.Background = Kit.B("HeadA");
            if (!show || _scroll.ScrollableHeight <= 0) return;
            double y = _at * RowH, view = _scroll.ViewportHeight;   // 能滚的时候只有一类，行距一致
            if (y < _scroll.VerticalOffset) _scroll.ScrollToVerticalOffset(y); else if (y + RowH > _scroll.VerticalOffset + view) _scroll.ScrollToVerticalOffset(y + RowH - view);
        }

        public void Go(int i)
        {
            if (i < 0 || i >= _hits.Count) return;
            var h = _hits[i];
            _close();
            h.Go();
        }
    }
}
