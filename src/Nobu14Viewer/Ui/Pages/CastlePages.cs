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
        readonly ContentControl _tiles = new ContentControl();
        /// <summary>城下区块：标题行 + 一行最多 10 张卡片（测试读这里）。</summary>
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

            var head = Kit.Cols(Kit.Star, Kit.Auto);
            var left = new StackPanel();
            left.Children.Add(Kit.Row(12, _title, _kind));
            _sub.Margin = new Thickness(0, 6, 0, 0);
            _sub.TextWrapping = TextWrapping.Wrap;
            left.Children.Add(_sub);
            head.Children.Add(left.At(0, 0));
            head.Children.Add(seg.At(0, 1));
            head.Margin = new Thickness(0, 0, 0, 12);
            _tiles.Margin = new Thickness(0, 0, -10, 14);

            // 城内武将：「所属城池」全是这座城，去掉；空出的宽度给「势力」
            var cols = Rows.ListCols(St);
            _castleCol = cols.FindIndex(x => x.Key == "castle");
            cols.RemoveAt(_castleCol);
            cols.First(x => x.Key == "corps").Fill = true;
            Table = new Table(cols) { Universe = St.FilterUniverse, EmptyText = "这座城里没有武将", FitAll = true };
            Table.Activated += r => { if (r.Tag is Officer o) Shell.ShowOfficer(o); };
            Table.MarkClicked += r => { if (r.Tag is Officer o) Shell.ToggleMark(o); };
            Table.Status += Shell.Status;
            _root.Children.Add(head.At(0));
            _root.Children.Add(_tiles.At(1));
            DistrictView.Margin = new Thickness(0, 0, -10, 14);
            _root.Children.Add(DistrictView.At(2));
            _root.Children.Add(Table.At(3));
            _scroll = new PageKit.PageScroll(_root);
        }

        public override FrameworkElement View => _scroll;
        public override string Hint => "双击武将看详情 · 右上角可直接改定位 · 鼠标停在区块上 = 高亮和它相连的区块";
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
        }

        string SubText(Castle c)
        {
            int present = c.NOfficers, hidden = c.Officers.Count(i => St.ByIdx.ContainsKey(i)) - present;
            var t = $"已登场武将 {present} 人";
            if (hidden > 0) t += $"　·　未登场 {hidden} 人";
            return t + $"　·　{Store.RoleText(St.RoleOf(c))}";
        }

        public override void Render(PageState s)
        {
            var c = s.Castle;
            if (c == null) return;
            _cur = c;
            _scroll.TopIfNew(c.Idx);
            _title.Text = c.Name;
            ((TextBlock)_kind.Child).Text = c.Kind;
            _tiles.Content = PageKit.Tiles(6,
                PageKit.NumTile("人口", c.Population.ToString("N0")),
                PageKit.NumTile("兵力", c.Troops.ToString("N0"), "Gold"),
                PageKit.NumTile("最大领民兵", c.MaxLevy.ToString("N0")),
                PageKit.NumTile("最大常备兵", c.MaxStanding.ToString("N0")),
                PageKit.NumTile("民忠", c.Loyalty.ToString()),
                PageKit.NumTile("当前兵数", c.CurrentSoldiers.ToString("N0")));
            DistrictView.Content = c.Districts.Count == 0 ? null : DistrictStrip(c.Districts);
            SyncRole();
            var offs = c.Officers.Where(i => St.ByIdx.ContainsKey(i)).Select(i => St.ByIdx[i]).ToList();
            Table.SetRows(offs.Select(o =>
            {
                var r = Rows.Officer(St, o, "o" + o.Addr, true);
                r.T = r.T.Where((_, k) => k != _castleCol).ToArray();
                r.G = r.G.Where((_, k) => k != _castleCol).ToArray();
                return r;
            }));
        }

        readonly int _castleCol;

        // ---------- 城下区块 ----------
        static readonly string[] KindBg = { "KokuBg", "Head", "RearBg" }, KindFg = { "KokuFg", "Gold", "RearFg" }, KindLine = { "KokuLine", "HeadLine", "RearLine" };
        public static Border KindPill(int kind) => kind >= 0 && kind < 3
            ? Kit.Pill(District.KindName(kind), KindBg[kind], KindFg[kind], KindLine[kind])
            : Kit.Pill(District.KindName(kind), "Bg3", "Dim", "BorderB");
        public static Border ResPill(string res) => Kit.Pill(res, "ResBg", "ResFg", "ResLine");

        /// <summary>
        /// 标题行（各类型几格、特产）+ 左边区块地图（DistrictMap，按游戏坐标画形状和连线）+ 右边每格一张卡片（5 列）：
        /// 格号、类型、上限 / 设施（建设中）/ 特产 / 相连。鼠标停在地图或卡片上，两边同时高亮这一格和相连的格。
        /// </summary>
        static UIElement DistrictStrip(List<District> ds)
        {
            var panel = new StackPanel();
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            head.Children.Add(Kit.Txt($"城下区块　{ds.Count}", 14, "Gold", true));
            var parts = new List<string>();
            foreach (int k in new[] { District.Koku, District.Commerce, District.Barrack, District.Undeveloped })
            { int n = ds.Count(x => x.Kind == k); if (n > 0) parts.Add($"{District.KindName(k)} {n}"); }
            head.Children.Add(Kit.Txt("　·　" + string.Join("　", parts), 13, "Muted").Margin(0, 1, 0, 0));
            var res = ds.Where(x => x.Resource.Length > 0).Select(x => x.Resource).ToList();
            if (res.Count > 0)
            {
                head.Children.Add(Kit.Txt("　·　特产", 13, "Muted").Margin(0, 1, 6, 0));
                foreach (var r in res.Distinct()) { var p = ResPill(r + (res.Count(x => x == r) > 1 ? " ×" + res.Count(x => x == r) : "")); p.Margin = new Thickness(0, 0, 4, 0); head.Children.Add(p); }
            }
            panel.Children.Add(head);

            var map = new DistrictMap(ds, MapHeight) { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 10, 0) };
            var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 5, VerticalAlignment = VerticalAlignment.Top };
            var cards = new Dictionary<int, Border>();
            var idle = new SolidColorBrush(Color.FromArgb(0x38, 0, 0, 0));
            void Highlight(int? slot)
            {
                var hot = slot is int s0 ? ds.FirstOrDefault(x => x.Slot == s0) : null;
                foreach (var kv in cards)
                {
                    bool on = hot != null && (kv.Key == hot.Slot || hot.Links.Contains(kv.Key));
                    kv.Value.BorderBrush = Kit.B(on ? "Gold" : "Line");
                    kv.Value.Background = hot != null && kv.Key == hot.Slot ? Kit.B("Head") : idle;
                }
                map.Hot = slot;
            }
            map.HotChanged += Highlight;
            foreach (var d in ds)
            {
                var top = new DockPanel { LastChildFill = false };
                var num = Kit.Txt((d.Slot + 1).ToString(), 12, "Dim").Margin(0, 0, 6, 0);
                num.VerticalAlignment = VerticalAlignment.Center;
                top.Children.Add(num);
                top.Children.Add(KindPill(d.Kind));
                if (d.Cap > 0)
                {
                    var cap = Kit.Txt(d.Cap.ToString("N0"), 15, "Fg", true);
                    DockPanel.SetDock(cap, Dock.Right); top.Children.Add(cap);
                }
                var st = new StackPanel();
                st.Children.Add(top);
                // 设施行：未开发的格本来就不能有设施，留空（类型胶囊已写「未开发」）
                var fac = Kit.Txt(d.Facility.Length > 0 ? d.Facility : d.Kind == District.Undeveloped ? "" : "无设施", 13, d.Facility.Length > 0 ? "Fg" : "Dim", false, true).Margin(0, 6, 0, 0);
                fac.MinHeight = 18;
                fac.TextTrimming = TextTrimming.CharacterEllipsis;
                st.Children.Add(fac);
                var mid = new WrapPanel { Margin = new Thickness(0, 4, 0, 0), MinHeight = 20 };
                if (d.Resource.Length > 0) mid.Children.Add(ResPill(d.Resource).Margin(0, 0, 4, 0));
                if (d.Building.Length > 0) mid.Children.Add(Kit.Pill("建 " + d.Building, "DirtyBg", "DirtyFg", "DirtyLine"));
                st.Children.Add(mid);
                st.Children.Add(Kit.Txt(d.Links.Count == 0 ? "不连其它区块" : "相连 " + string.Join("·", d.Links.Select(j => j + 1)), 12, "Muted").Margin(0, 5, 0, 0));
                var card = new Border
                {
                    Padding = new Thickness(10, 7, 10, 8), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 10, 10),
                    Background = idle, BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(1),
                    Child = st, Tag = d, ToolTip = DistrictMap.Describe(d),
                };
                System.Windows.Automation.AutomationProperties.SetName(card, $"区块 {d.Slot + 1}");
                int slot = d.Slot;
                card.MouseEnter += (s, e) => Highlight(slot);
                card.MouseLeave += (s, e) => Highlight(null);
                cards[d.Slot] = card;
                grid.Children.Add(card);
            }
            var body = Kit.Cols(Kit.Auto, Kit.Star);
            body.Children.Add(map.At(0, 0));
            body.Children.Add(grid.At(0, 1));
            panel.Children.Add(body);
            return panel;
        }

        /// <summary>区块地图高度：10 格的城每格约 70 px 宽，标注放得下；右边卡片两排比它矮。</summary>
        const double MapHeight = 360;
    }
}
