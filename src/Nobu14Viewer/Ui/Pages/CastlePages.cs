using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Ui.Pages
{
    // ============================== 城池列表 ==============================
    /// <summary>城池：兵数 / 石高 / 商业 / 兵舍都是「现在 / 上限」加进度条，一眼看出哪座还没养满。</summary>
    public sealed class CastleListPage : PageBase
    {
        readonly Grid _root = Kit.Rows(Kit.Auto, Kit.Star);
        readonly TextBlock _count;
        public readonly Table Table;
        readonly Parts.Seg _seg;
        readonly StackPanel _bar;
        string _role = "all", _q = "";
        public override FrameworkElement HeadBar => _count;
        public override FrameworkElement Actions => _bar;

        public CastleListPage(IShell shell) : base(shell)
        {
            Col G(string key, string title) => new Col(key, title, 154, CellKind.Gauge) { Filterable = false, SortKey = s => (object)(long.TryParse((s ?? "").Split('/')[0], out var v) ? v : -1) };
            Table = new Table(new List<Col>
            {
                Rows.C("name", "城池", 124, CellKind.Name, TextAlignment.Left),
                Rows.C("kind", "种类", 62),
                Rows.C("n", "武将", 62, num: true),
                Rows.C("marked", "已标记", 76, num: true),     // 城里已标记（要培养 / 要用）的武将数
                new Col("plan", "部署计划", 104, CellKind.Plan) { SortKey = DeployPage.PlanSortKey, Tip = "部署到这座城的配队数 / 散将数，有人没到位就标红", Fill = true },
                G("cur", "兵数"), G("koku", "石高"), G("com", "商业"), G("barrack", "兵舍"),
                Rows.C("pop", "人口", 92, num: true),
                Rows.C("loyal", "民忠", 66, num: true),
                Rows.C("role", "定位", 184, CellKind.Role),   // 操作类按钮列统一放最后
            }) { EmptyText = "没有符合的城池" };
            Table.Activated += r => { if (r.Tag is Castle c) Shell.ShowCastle(c); };
            _count = PageKit.Count(Table, "座");
            Table.RoleClicked += (r, role) =>
            {
                if (!(r.Tag is Castle c)) return;
                var msg = St.SetRole(c, role);
                if (msg == null) return;
                Shell.RolesChanged();
                Shell.Status(msg);
            };
            Table.Status += Shell.Status;
            _seg = new Parts.Seg(k => { _role = k; Render(null); }, ("all", "全部"), ("front", "前线"), ("none", "未标"), ("rear", "后方"));
            _bar = Kit.Row(10, _seg, Parts.Search("找城", 200, q => { _q = q; if (St.Source != null) Render(null); }));
            _root.Children.Add(Table.At(1));
        }

        public override FrameworkElement View => _root;
        public override IEnumerable<Table> Tables { get { yield return Table; } }
        public override void FocusMain() => Table.FocusSelectedOrList();

        static readonly string[] Kinds = { null, null, null, null, null, null, "koku", "com", "rear", null, null, null };
        public static Row CastleRow(Store st, Castle c, Recon rec)
        {
            var role = st.RoleOf(c);
            st.Plan.TryGetValue(c.Idx, out var p);
            var parts = new List<string>(); var bad = "";
            bool Bad(IEnumerable<int> ids) => ids.Any(i => rec.Planned.TryGetValue(i, out var it) && it.IsIssue);
            if (p != null && p.Squads.Count > 0) { if (p.Squads.Any(q => st.SquadById(q) is Squad sq && Bad(sq.Deployed()))) bad += parts.Count; parts.Add(p.Squads.Count + "队"); }
            if (p != null && p.Loose.Count > 0) { if (Bad(p.Loose)) bad += parts.Count; parts.Add(p.Loose.Count + "散"); }
            var k = (string[])Kinds.Clone();
            k[4] = bad;
            return new Row
            {
                Id = c.Id, Tag = c, Role = role, K = k,
                T = new[] { c.Name, c.Kind, c.NOfficers.ToString(), c.Officers.Count(i => st.Marked.Contains(i) && st.ByIdx.ContainsKey(i)).ToString(), string.Join(" ", parts),
                            c.CurrentSoldiers + "/" + c.Troops, c.Koku + "/" + c.KokuMax, c.Commercial + "/" + c.CommercialMax, c.Barrack + "/" + c.BarrackMax,
                            c.Population.ToString(), c.Loyalty.ToString(), Store.RoleText(role) },
            };
        }

        public override void Render(PageState s)
        {
            var all = St.CastlesInScope();
            foreach (var (k, text) in new[] { ("all", "全部"), ("front", "前线"), ("none", "未标"), ("rear", "后方") })
                _seg[k].Content = text + " " + all.Count(c => k == "all" || (St.RoleOf(c) ?? "none") == k);
            _seg.Select(_role);
            var rec = St.Reconcile();
            Table.SetRows(all.Where(c => (_role == "all" || (St.RoleOf(c) ?? "none") == _role) && PageKit.Hit(_q, c.Name)).Select(c => CastleRow(St, c, rec)));
        }

        /// <summary>定位变了（这页或别的页点的）：重画，保留选中与排序。</summary>
        public void SyncRoles() { if (Table.Rows.Count > 0) Render(null); }
    }

    // ============================== 城池详情 ==============================
    public sealed class CastleDetailPage : PageBase
    {
        readonly Grid _root = Kit.Rows(Kit.Auto, Kit.Auto, Kit.Auto, Kit.Auto);
        readonly PageKit.PageScroll _scroll;
        readonly TextBlock _title = Kit.H1("");
        readonly Border _kind = Kit.Pill("");
        readonly TextBlock _sub = Kit.Txt("", 13, "Muted");
        readonly TextBlock _offCount = PageKit.Count();
        readonly ContentControl _tiles = new ContentControl();
        /// <summary>城下区块（DistrictPanel：地图 + 卡片 + 规划；测试读这里）。</summary>
        public readonly ContentControl DistrictView = new ContentControl();
        readonly Button _bFront, _bNone, _bRear;
        public readonly Table Table;
        Castle _cur;

        public CastleDetailPage(IShell shell) : base(shell)
        {
            _title.FontFamily = Kit.GameFont; _title.FontSize = 24; 
            _bFront = Kit.Btn("前线", () => SetRole("front"), "Btn.Small", "设为前线（立即保存）");
            _bNone = Kit.Btn("未标", () => SetRole(null), "Btn.Small", "取消前线 / 后方");
            _bRear = Kit.Btn("后方", () => SetRole("rear"), "Btn.Small", "设为后方（立即保存）");
            var toPlan = Kit.Btn("部署计划 ›", () => { if (_cur != null) Shell.ShowDeploy(_cur); }, "Btn.Ghost");
            toPlan.FontSize = 13;
            var seg = Kit.Row(4, toPlan, _bFront, _bNone, _bRear);

            // 一张卡：第一行 城名 + 类型 + 武将人数，右边定位；分隔线；第二行六项数字一条（竖线隔开）
            var head = Kit.Cols(Kit.Star, Kit.Auto);
            _sub.Margin = new Thickness(6, 0, 0, 0);
            _sub.VerticalAlignment = VerticalAlignment.Center;
            _kind.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(Kit.Row(12, _title, _kind, _sub).At(0, 0));
            seg.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(seg.At(0, 1));
            var heroBody = new StackPanel();
            heroBody.Children.Add(head);
            heroBody.Children.Add(new Border { Height = 1, Background = Kit.B("Line"), Margin = new Thickness(0, 12, 0, 12) });
            heroBody.Children.Add(_tiles);
            var hero = new Border { Style = (Style)Application.Current.Resources["Card"], Background = Kit.B("HeroBg"), Padding = new Thickness(20, 14, 20, 14), Child = heroBody, Margin = new Thickness(0, 0, 0, 16) };

            // 城内武将：「所属城池」全是这座城，去掉；空出的宽度给「势力」
            var cols = Rows.ListCols(St);
            _castleCol = cols.FindIndex(x => x.Key == "castle");
            cols.RemoveAt(_castleCol);
            cols.First(x => x.Key == "corps").Fill = true;
            Table = new Table(cols) { EmptyText = "这座城里没有武将", FitAll = true };
            Table.Activated += r => { if (r.Tag is Officer o) Shell.ShowOfficer(o); };
            Table.MarkClicked += r => { if (r.Tag is Officer o) Shell.ToggleMark(o); };
            Table.Status += Shell.Status;
            _root.Children.Add(hero.At(0));
            DistrictView.Margin = new Thickness(0, 0, -10, 14);
            _root.Children.Add(DistrictView.At(1));
            _root.Children.Add(PageKit.SubHead("城内武将", _offCount, "双击看详情 · 最后一列标记").At(2));
            _root.Children.Add(Table.At(3));
            _scroll = new PageKit.PageScroll(_root);
        }

        public override FrameworkElement View => _scroll.Host;
        public override IEnumerable<Table> Tables { get { yield return Table; } }
        public override List<string> Crumbs(PageState s) => new List<string> { s.Castle?.Name ?? "" };
        public override void FocusMain() => Table.FocusSelectedOrList();

        void SetRole(string role)
        {
            if (_cur == null) return;
            var msg = St.SetRole(_cur, role);
            if (msg == null) return;
            Shell.Status(msg);
            Shell.RolesChanged();
        }

        public void SyncRole()
        {
            if (_cur == null) return;
            var role = St.RoleOf(_cur);
            void Look(Button b, bool on, string bg, string fg)
            {
                b.Background = on ? Kit.B(bg) : Kit.B("Bg3");
                b.Foreground = on ? Kit.B(fg) : Kit.B("Muted");
                b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
            Look(_bFront, role == "front", "HeadA", "Gold");
            Look(_bNone, role == null, "Bg4", "Fg");
            Look(_bRear, role == "rear", "RearBgA", "RearFg");
            _sub.Text = SubText(_cur);
            (DistrictView.Content as DistrictPanel)?.SetRole(role);   // 自动规划的默认优先跟着定位走
        }

        string SubText(Castle c)
        {
            int present = c.NOfficers, hidden = c.Officers.Count(i => St.ByIdx.ContainsKey(i)) - present;
            var t = $"已登场武将 {present} 人";
            if (hidden > 0) t += $"　·　未登场 {hidden} 人";
            return t;
        }

        public override void Render(PageState s)
        {
            var c = s.Castle;
            if (c == null) return;
            _cur = c;
            _scroll.TopIfNew(c.Idx);
            _title.Text = c.Name;
            ((TextBlock)_kind.Child).Text = c.Kind;
            _tiles.Content = PageKit.KpiStrip(
                ("兵数 / 兵力", $"{c.CurrentSoldiers:N0} / {c.Troops:N0}", "Fg"),
                ("石高", $"{c.Koku:N0} / {c.KokuMax:N0}", "KokuFg"),
                ("商业", $"{c.Commercial:N0} / {c.CommercialMax:N0}", "Gold"),
                ("兵舍", $"{c.Barrack:N0} / {c.BarrackMax:N0}", "RearFg"),
                ("人口", c.Population.ToString("N0"), "Fg"),
                ("最多 领民兵 / 常备兵", $"{c.MaxLevy:N0} / {c.MaxStanding:N0}", "Fg"),
                ("民忠", c.Loyalty.ToString(), "Fg"));
            DistrictView.Content = c.Districts.Count == 0 ? null : new DistrictPanel(c, St, St.RoleOf(c));
            SyncRole();
            var offs = c.Officers.Where(i => St.ByIdx.ContainsKey(i)).Select(i => St.ByIdx[i]).ToList();
            _offCount.Text = offs.Count + " 人";
            Table.SetRows(offs.Select(o =>
            {
                var r = Rows.Officer(St, o, "o" + o.Addr, true);
                r.T = r.T.Where((_, k) => k != _castleCol).ToArray();
                r.G = r.G.Where((_, k) => k != _castleCol).ToArray();
                return r;
            }));
        }

        readonly int _castleCol;
    }
}
