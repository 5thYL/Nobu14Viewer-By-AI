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
    public sealed class CastleListPage : PageBase
    {
        readonly Grid _root = Kit.Rows(Kit.Auto, Kit.Star);
        readonly TextBlock _count = PageKit.Count();
        readonly Border _scope = Kit.Pill(""), _src = Kit.Pill("");
        public readonly Table Table;

        readonly StackPanel _bar;
        public override FrameworkElement HeadBar => _bar;

        public CastleListPage(IShell shell) : base(shell)
        {
            Table = new Table(new List<Col>
            {
                Rows.C("name", "城池", 150, CellKind.Name, TextAlignment.Left),
                Rows.C("kind", "种类", 84),
                Rows.C("n", "武将", 84, num: true),
                Rows.C("pop", "人口", 104, num: true),
                Rows.C("troops", "兵力", 96, num: true),
                Rows.C("levy", "最大领民兵", 120, num: true),
                Rows.C("standing", "最大常备兵", 120, num: true),
                Rows.C("cur", "当前兵数", 104, num: true),
                Rows.C("loyal", "民忠", 80, num: true),
                Rows.C("marked", "已标记", 84, num: true),     // 城里已标记（要培养 / 要用）的武将数
                Rows.C("plan", "部署计划", 104),               // 部署页给这座城排的配队 / 散将：「1队2散」
                Rows.C("role", "定位", 190, CellKind.Role),   // 操作类按钮列统一放最后
            }) { EmptyText = "当前势力没有城池" };
            Table.Activated += r => { if (r.Tag is Castle c) Shell.ShowCastle(c); };
            PageKit.Follow(_count, Table, "座");
            Table.RoleClicked += (r, role) =>
            {
                if (!(r.Tag is Castle c)) return;
                var msg = St.SetRole(c, role);
                if (msg == null) return;
                Shell.Status(msg);
                Shell.RolesChanged();
            };
            Table.Status += Shell.Status;
            _bar = PageKit.Bar(_count, _scope, _src);
            _root.Children.Add(Table.At(1));
        }

        public override FrameworkElement View => _root;
        public override string Hint => "双击看城内武将 · 点「定位」直接设前线 / 后方（立即保存）· 武将数量只算已登场";
        public override IEnumerable<Table> Tables { get { yield return Table; } }
        public override void FocusMain() => Table.FocusSelectedOrList();

        public static Row CastleRow(Store st, Castle c)
        {
            var role = st.RoleOf(c);
            return new Row
            {
                Id = c.Id, Tag = c, Role = role, Style = role,
                T = new[] { c.Name, c.Kind, c.NOfficers.ToString(), c.Population.ToString(), c.Troops.ToString(),
                            c.MaxLevy.ToString(), c.MaxStanding.ToString(), c.CurrentSoldiers.ToString(), c.Loyalty.ToString(),
                            c.Officers.Count(i => st.Marked.Contains(i) && st.ByIdx.ContainsKey(i)).ToString(), PlanText(st, c), Store.RoleText(role) },
            };
        }

        /// <summary>部署计划的简写「1队2散」；没排 = 空。</summary>
        public static string PlanText(Store st, Castle c)
        {
            if (!st.Plan.TryGetValue(c.Idx, out var p) || p == null || p.IsEmpty) return "";
            return (p.Squads.Count > 0 ? p.Squads.Count + "队" : "") + (p.Loose.Count > 0 ? p.Loose.Count + "散" : "");
        }

        public override void Render(PageState s)
        {
            var list = St.CastlesInScope();
            Table.SetRows(list.Select(c => CastleRow(St, c)));
            ((TextBlock)_scope.Child).Text = "当前势力：" + St.ScopeLabel;
            bool snap = St.Source?.IsSnapshot ?? false;
            ((TextBlock)_src.Child).Text = snap ? "游戏快照" : "实时内存数据";
            _src.Background = snap ? Kit.B("Bg3") : new SolidColorBrush(Color.FromRgb(0x1D, 0x2A, 0x1A));
            ((TextBlock)_src.Child).Foreground = snap ? Kit.B("Muted") : new SolidColorBrush(Color.FromRgb(0xA7, 0xCF, 0x93));
        }

        /// <summary>角色变了：原地更新行（保留选中与排序）。</summary>
        public void SyncRoles()
        {
            foreach (var r in Table.Rows)
                if (r.Tag is Castle c)
                {
                    var role = St.RoleOf(c);
                    r.Role = role; r.Style = role;
                    r.T[r.T.Length - 1] = Store.RoleText(role);   // 定位在最后一列
                }
        }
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
            _title.FontFamily = Kit.GameFont; _title.FontSize = 24; _title.Foreground = Kit.B("Gold");
            _bFront = Kit.Btn("前线", () => SetRole("front"), "Btn.Small", "设为前线（立即保存）");
            _bNone = Kit.Btn("未标", () => SetRole(null), "Btn.Small", "取消前线 / 后方");
            _bRear = Kit.Btn("后方", () => SetRole("rear"), "Btn.Small", "设为后方（立即保存）");
            var seg = Kit.Row(4, _bFront, _bNone, _bRear);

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
        public override string Hint => "双击武将看详情 · 右上角可直接改定位 · 鼠标停在区块上 = 高亮和它相连的区块 · 区块右上「规划」= 选设施算建完后的上限";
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
                ("人口", c.Population.ToString("N0"), "Fg"),
                ("兵力", c.Troops.ToString("N0"), "Gold"),
                ("当前兵数", c.CurrentSoldiers.ToString("N0"), "Fg"),
                ("最大领民兵", c.MaxLevy.ToString("N0"), "Fg"),
                ("最大常备兵", c.MaxStanding.ToString("N0"), "Fg"),
                ("民忠", c.Loyalty.ToString(), "Fg"));
            DistrictView.Content = c.Districts.Count == 0 ? null : new DistrictPanel(c, St.Tables, St.RoleOf(c));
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
