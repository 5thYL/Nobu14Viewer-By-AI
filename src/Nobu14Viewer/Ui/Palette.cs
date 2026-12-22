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
        string _hans;
        public string Hans_ => _hans ?? (_hans = Hans.FromHant(Name));

        /// <summary>匹配得多好：0 不匹配；越大越好。原文 / 简体 / 全拼 / 首字母都行。</summary>
        public int Score(string q)
        {
            var h = Hans.FromHant(q);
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
            return Sub.Contains(q) ? 60 + Weight : 0;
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
        public static IEnumerable<FindItem> OwnCastles(Store st, Action<Castle> go) => st.Castles.Where(c => c.Force == st.PlayerCid).Select(c => Castle(st, c, go));
        public static FindItem Castle(Store st, Castle c, Action<Castle> go) => new FindItem
        {
            Kind = "城池", Name = c.Name, Color = "RearFg", Weight = (c.Force == st.PlayerCid ? 55 : 0) + (c.IsMain ? 8 : 0),
            Sub = $"{c.Kind}　最大兵力 {c.Troops:N0}　人口 {c.Population:N0}　" + (c.Force == st.PlayerCid ? Store.RoleText(st.RoleOf(c)) + (st.Plan.TryGetValue(c.Idx, out var p) && !p.IsEmpty ? "　" + string.Join("、", p.Squads.Select(i => st.SquadById(i)?.Name)) : "") : st.ForceLabel(c.Force)), Go = () => go(c),
        };
        public static IEnumerable<FindItem> Squads(Store st, Action<Squad> go) => st.Squads.Select((s, i) => new FindItem
        {
            Kind = "配队", Name = s.Name, Color = "KokuFg", Weight = 50,
            Sub = (st.SquadCastle(s) is int ci ? "部署于 " + st.CastleByIdx(ci)?.Name : "未部署") + "　" + string.Join("、", s.Deployed().Take(4).Select(x => st.ByIdx.TryGetValue(x, out var o) ? o.Name : "#" + x)), Go = () => go(s),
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
        /// <summary>最多列几行：按窗口高度，8 到 14 行。</summary>
        static int Max => Math.Max(8, Math.Min(14, (int)(((Application.Current?.MainWindow?.ActualHeight ?? 900) - 240) / RowH)));
        const double RowH = 36;
        const int PerKind = 2;
        readonly TextBox _box = new TextBox();
        readonly StackPanel _list = new StackPanel();
        readonly TextBlock _empty = Kit.Txt("没有找到结果", 13.5, "Muted");
        readonly List<FindItem> _all;
        readonly Action _close;
        List<FindItem> _hits = new List<FindItem>();
        int _at;
        public IReadOnlyList<FindItem> Hits => _hits;
        public TextBox Box => _box;

        public Palette(string title, IEnumerable<FindItem> items, Action close)
        {
            _all = items.ToList(); _close = close;
            Width = 680; VerticalAlignment = VerticalAlignment.Top;
            Background = Kit.B("PopBg"); BorderBrush = Kit.B("BorderB"); BorderThickness = new Thickness(1); CornerRadius = new CornerRadius(14); Padding = new Thickness(10);
            Effect = new DropShadowEffect { BlurRadius = 40, ShadowDepth = 12, Opacity = 0.6, Color = Colors.Black };
            _box.Tag = title; _box.Height = 44; _box.FontSize = 17; _box.Background = Brushes.Transparent; _box.BorderThickness = new Thickness(0); _box.Padding = new Thickness(6, 0, 6, 0);
            _box.TextChanged += (s, e) => Filter();
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Down) { Mark(_at + 1); e.Handled = true; }
                else if (e.Key == Key.Up) { Mark(_at - 1); e.Handled = true; }
                else if (e.Key == Key.Enter) { Go(_at); e.Handled = true; }
            };
            Loaded += (s, e) => _box.Focus();
            _empty.Margin = new Thickness(12, 14, 0, 14);
            var foot = Kit.Txt("↑ ↓ 选择　Enter 确定　Esc 关闭　可以打原文、简体、拼音或首字母", 11.5, "Dim").Margin(8, 8, 0, 0);
            var st = new StackPanel();
            st.Children.Add(_box);
            st.Children.Add(new Border { Height = 1, Background = Kit.B("Line"), Margin = new Thickness(0, 6, 0, 6) });
            st.Children.Add(_list); st.Children.Add(foot);
            Child = st;
            Filter();
        }

        void Filter()
        {
            var q = _box.Text.Trim();
            var found = _all.Select((x, i) => (x, i, s: x.Score(q))).Where(x => x.s > 0).OrderByDescending(x => x.s).ThenBy(x => x.i).ToList();
            var total = found.GroupBy(x => x.x.Kind).ToDictionary(g => g.Key, g => g.Count());
            // 每个类型先保两个位置，剩下的按匹配程度填；显示时同类放一起，匹配最好的类型在最上面
            int max = Max, keep = Math.Max(1, Math.Min(PerKind, max / Math.Max(1, total.Count)));
            var take = new HashSet<int>(found.GroupBy(x => x.x.Kind).SelectMany(g => g.Take(keep)).Select(x => x.i));
            foreach (var f in found) { if (take.Count >= max) break; take.Add(f.i); }
            _hits = found.Where(x => take.Contains(x.i)).GroupBy(x => x.x.Kind).SelectMany(g => g).Select(x => x.x).ToList();
            _list.Children.Clear();
            if (_hits.Count == 0) { _list.Children.Add(_empty); return; }
            for (int i = 0; i < _hits.Count; i++)
            {
                var h = _hits[i]; int k = i;
                bool first = i == 0 || _hits[i - 1].Kind != h.Kind;
                var g = Kit.Cols(Kit.Px(46), Kit.Auto, Kit.Star, Kit.Auto);
                if (first) g.Children.Add(Kit.Txt(h.Kind, 12, h.Color).At(0, 0));
                int more = total[h.Kind] - _hits.Count(x => x.Kind == h.Kind);
                if (first && more > 0) g.Children.Add(Kit.Txt($"共 {total[h.Kind]} 个", 11.5, "Dim").Margin(12, 1, 0, 0).At(0, 3));
                g.Children.Add(Kit.Txt(h.Name, 15.5, "Fg", true, true).At(0, 1));
                g.Children.Add(Kit.Txt(h.Sub, 12.5, "Muted").Margin(16, 1, 0, 0).At(0, 2));
                var row = new Border { Height = RowH, Margin = new Thickness(0, first && i > 0 ? 5 : 0, 0, 0), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 0, 12, 0), Child = g, Cursor = Cursors.Hand };
                row.MouseMove += (s, e) => { if (_at != k) Mark(k); };
                row.MouseLeftButtonUp += (s, e) => { e.Handled = true; Go(k); };
                _list.Children.Add(row);
            }
            Mark(0);
        }

        void Mark(int i)
        {
            if (_hits.Count == 0) return;
            _at = (i + _hits.Count) % _hits.Count;
            for (int k = 0; k < _hits.Count; k++) ((Border)_list.Children[k]).Background = k == _at ? Kit.B("HeadA") : Brushes.Transparent;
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
