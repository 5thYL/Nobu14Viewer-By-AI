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
    /// <summary>
    /// 城池：先看是本城还是分城、最大兵力（回兵快，当前兵数不列）、人口、能长到几块区块、还能升级几格，其余往后排。
    /// 「可筑城」打开后，能筑城的地点也作为「未建成」的城排在同一张表里，和现有的城直接比区块数。
    /// </summary>
    public sealed class CastleListPage : PageBase
    {
        readonly Grid _root = Kit.Rows(Kit.Auto, Kit.Star);
        readonly TextView _count;
        public readonly Table Table;
        readonly Parts.Seg _seg;
        readonly StackPanel _left;
        string _role = "all";
        public readonly Parts.Chip Up, Plot, Find, Build;
        public override FrameworkElement HeadBar => _left;

        public CastleListPage(IShell shell) : base(shell)
        {
            Table = new Table(new List<Col>
            {
                new Col("name", "城池", 120, CellKind.Name, TextAlignment.Left) { Fill = true },
                Rows.C("kind", "种类", 58),
                Rows.C("troops", "最大兵力", 88, num: true),
                // 人口：决定能不能扩张，也决定领民兵，和最大兵力放一起
                new Col("pop", "人口", 78) { Numeric = true, Tip = "决定可扩张的区块数和领民兵人数" },
                new Col("size", "区块", 98, CellKind.Gauge) { SortKey = SizeKey, Tip = "已开发 / 最多几块；一段 = 一块；无 = 没有区块，不能发展。排序先比最多几块" },
                CellsCol(60),
                UpCol(),
                new Col("plot", "扩张", 82, CellKind.Text) { SortKey = PlotKey, Tip = "可扩 N = 人口已足，现在可扩张 N 块；差 N = 距扩张下一块所缺的人口；空 = 已全部扩张" },
                CapCol("koku", "石高上限"), CapCol("com", "商业上限"), CapCol("barrack", "兵舍上限"),
                new Col("plan", "部署计划", 94, CellKind.Plan) { SortKey = DeployPage.PlanSortKey, Tip = "部署到这座城的配队数 / 散将数，有人未到位则标红" },
                new Col("n", "在城武将", 76) { Numeric = true, Shed = 3 },
                new Col("marked", "已标记", 66) { Numeric = true, Shed = 2 },     // 城里已标记（要培养 / 要用）的武将数
                new Col("loyal", "民忠", 60) { Numeric = true, Shed = 1, Tip = "领民兵 = 人口 × 民忠 …，民忠低则招募不满" },
                Rows.C("role", "定位", 184, CellKind.Role),   // 操作类按钮列统一放最后
            }) { EmptyText = "没有符合的城池" };
            Table.Activated += r => { if (r.Tag is Castle c) Shell.ShowCastle(c); else if (r.Tag is MapNode n) Shell.ShowCastle(St.SiteCastle(n)); };
            _count = PageKit.Count();
            Table.Applied += () =>
            {
                int castles = Table.Shown.Count(r => r.Tag is Castle), sites = Table.Shown.Count(r => r.Tag is MapNode);
                // 「全部 121」已经写在旁边了，筛出来的和它不一样时才写
                bool part = Table.Rows.Count != Table.Shown.Count || Up.On || Plot.On || Find.On || Build.On; _count.Text = part ? $"{castles} 座" + (Build.On ? $"　未建 {sites}" : "") : "";
            };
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
            Up = Filter(new Parts.Chip("可升级", _ => Render(null))); Plot = Filter(new Parts.Chip("可扩张", _ => Render(null))); Find = Filter(new Parts.Chip("巡察可发现", _ => Render(null)));
            Build = Filter(new Parts.Chip("可筑城", _ => Render(null)) { ToolTip = "把可筑城的地点也列进表里（种类 = 未建），区块一栏是筑好后最多有几块。没有区块的地点不列：筑好也不能发展，只有几百民兵。双击在地图上查看位置" });
            OnReset(() => _role = "all");
            _left = Kit.Row(14, _seg, Kit.Row(10, Up, Plot, Find, Build), _count);
            _root.Children.Add(Table.At(1));
        }

        public override FrameworkElement View => _root;
        public override IEnumerable<Table> Tables { get { yield return Table; } }
        public override void FocusMain() => Table.FocusSelectedOrList();

        /// <summary>格数：和区块数一起说明城能长多强。</summary>
        public const string CellsTip = "全部区块的格数合计，含未开发的。每块的上限 = 3 × 格数 × (适性 + 设施 + 1)，所以格数越多，石高、商业、兵舍合计上限越高";
        static Col CellsCol(double w) => new Col("cells", "格数", w) { Numeric = true, Tip = CellsTip };
        static Col UpCol() => new Col("up", "可升级", 76, CellKind.Text) { SortKey = CountKey, Tip = "设施尚未满级的区块数，继续开发即可升级；「已满级」= 现有区块全部满级" };
        static Col CapCol(string key, string title) => new Col(key, title, 102, CellKind.Text) { Numeric = true, Tip = "绿色 +N = 现有区块全部满级后可增加的上限（不改类型、不扩张）" + (key == "barrack" ? "；橙色 = 兵舍上限以石高上限为限，超出部分无效，需先提高石高" : "") };
        /// <summary>「3/8」：先比最多几块，再比已开发几块。</summary>
        public static object SizeKey(string s) { var p = (s ?? "").Split('/'); return p.Length == 2 && long.TryParse(p[0], out var a) && long.TryParse(p[1], out var b) ? b * 100 + a : -1L; }
        /// <summary>本城金色，分城灰，未建成蓝。</summary>
        public static string KindTone(Castle c) => c.IsMain ? "main" : "dim";
        public const string Unbuilt = "未建";
        static object CountKey(string s) => long.TryParse((s ?? "").Split(' ')[0], out var v) ? v : 0L;
        /// <summary>可开的在前（多的先），再按差的人口从少到多。</summary>
        public static object PlotKey(string s) => string.IsNullOrEmpty(s) ? 9999999L : s.StartsWith("可开") ? -long.Parse(s.Substring(3)) : long.Parse(s.Substring(2).Replace(",", ""));

        static string Plus(int n) => n > 0 ? "+" + n.ToString("N0") : null;
        /// <summary>「1队 2散」和要标红的段号；自己的城没有部署 = 「无」，其他势力的城空着。</summary>
        public static (string text, string bad) PlanCell(Store st, Castle c, Recon rec, bool names = false)
        {
            st.Plan.TryGetValue(c.Idx, out var p);
            var parts = new List<string>(); var bad = "";
            bool Bad(IEnumerable<int> ids) => ids.Any(i => rec.Planned.TryGetValue(i, out var it) && it.IsIssue);
            if (p != null && p.Squads.Count > 0) { if (p.Squads.Any(q => st.SquadById(q) is Squad sq && Bad(sq.Deployed()))) bad += parts.Count; parts.Add(names ? st.SquadById(p.Squads[0])?.Name + (p.Squads.Count > 1 ? "+" + (p.Squads.Count - 1) : "") : p.Squads.Count + "队"); }
            if (p != null && p.Loose.Count > 0) { if (Bad(p.Loose)) bad += parts.Count; parts.Add(p.Loose.Count + "散"); }
            return (parts.Count == 0 && c.Force == st.PlayerCid ? Store.NoPlan : string.Join(" ", parts), bad);
        }

        public static Row CastleRow(Store st, Castle c, Recon rec)
        {
            var role = st.RoleOf(c);
            var (plan, bad) = PlanCell(st, c, rec);
            var room = st.RoomOf(c);
            return new Row
            {
                Id = c.Id, Tag = c, Role = role,
                T = new[] { c.Name, c.Kind, c.Troops.ToString(), c.Population.ToString(), c.Districts.Count - room.Empty + "/" + c.Districts.Count, c.Cells > 0 ? c.Cells.ToString() : "", room.Open.Count > 0 ? room.Open.Count + " 块" : c.Districts.Count > 0 ? "已满级" : "",
                            room.PlotText, c.KokuMax.ToString(), c.CommercialMax.ToString(), c.BarrackMax.ToString(), plan, c.NOfficers.ToString(),
                            c.Officers.Count(i => st.Marked.Contains(i) && st.ByIdx.ContainsKey(i)).ToString(), c.Loyalty.ToString(), Store.RoleText(role) },
                K = new[] { null, KindTone(c), null, null, "plot", null, room.Open.Count > 0 ? "good" : null, room.OpenNow > 0 ? "good" : null, null, null, c.BarrackMax > c.KokuMax ? "over" : null, bad, null, null, null, null },
                G = new[] { null, null, null, null, null, null, null, null, Plus(room.Gain[0]), Plus(room.Gain[1]), Plus(room.Gain[2]), null, null, null, null, null },
            };
        }

        /// <summary>可筑城的地点：和城排在一起的一行，只有区块数和格数，其余要建好才有。</summary>
        public static Row SiteRow(Store st, MapNode n)
        {
            var near = st.Geo.Nearest.TryGetValue(n.Id, out int ci) ? st.CastleByIdx(ci)?.Name : null;
            var r = new Row { Id = "site:" + n.Id, Tag = n, T = Enumerable.Repeat("", 16).ToArray(), K = new string[16], G = new string[16] };
            r.T[0] = n.Name; r.G[0] = near == null ? null : "近 " + near;
            r.T[1] = Unbuilt; r.K[1] = "new";
            r.T[4] = "0/" + (n.Plots?.Length ?? 0); r.K[4] = "plot"; r.T[5] = n.Cells.ToString();
            return r;
        }

        public override void Render(PageState s)
        {
            var all = St.CastlesInScope(); var sites = St.SitesInScope();
            Build.Visibility = sites.Count > 0 ? Visibility.Visible : Visibility.Collapsed; Build.Count(sites.Count);
            // 未建成的当一座还没标定位的城，和现有的城同样筛、同样排
            if (!Build.On || Up.On || Plot.On || Find.On) sites.Clear();
            foreach (var (k, text) in new[] { ("all", "全部"), ("front", "前线"), ("none", "未标"), ("rear", "后方") })
                _seg[k].Content = text + " " + (all.Count(c => k == "all" || (St.RoleOf(c) ?? "none") == k) + (k == "all" || k == "none" ? sites.Count : 0));
            _seg.Select(_role);
            var rec = St.Reconcile();
            var rows = all.Where(c => (_role == "all" || (St.RoleOf(c) ?? "none") == _role) && (!Up.On || St.RoomOf(c).Open.Count > 0) && (!Plot.On || St.RoomOf(c).OpenNow > 0) && (!Find.On || St.FindsOf(c).Count > 0))
                .Select(c => (row: CastleRow(St, c, rec), role: St.RoleOf(c), troops: c.Troops, cells: 0))
                .Concat(sites.Where(n => (_role == "all" || _role == "none")).Select(n => (row: SiteRow(St, n), role: (string)null, troops: 0L, cells: n.Cells)));
            // 默认：前线在前，再按最大兵力（未建成的没有兵力，按地块总面积）
            Table.SetRows(rows.OrderBy(x => x.role == "front" ? 0 : x.role == null ? 1 : 2).ThenByDescending(x => x.troops).ThenByDescending(x => x.cells).Select(x => x.row));
        }

        /// <summary>定位变了（这页或别的页点的）：重画，保留选中与排序。</summary>
        public void SyncRoles() { if (Table.Rows.Count > 0) Render(null); }
    }

    // ============================== 城池详情 ==============================
    public sealed class CastleDetailPage : PageBase
    {
        readonly Grid _root = Kit.Rows(Kit.Auto, Kit.Auto, Kit.Auto, Kit.Auto);
        readonly PageKit.PageScroll _scroll;
        readonly TextView _title = Kit.H1("");
        readonly Border _kind = Kit.Pill("");
        readonly TextBlock _sub = Kit.Rich("", 13, "Muted");
        readonly ContentControl _tiles = new ContentControl();
        /// <summary>城下区块（DistrictPanel：地图 + 卡片 + 规划；测试读这里）。</summary>
        public readonly ContentControl DistrictView = new ContentControl();
        readonly Button _bFront, _bNone, _bRear;
        /// <summary>「查看地图」（测试也点这里）。</summary>
        public readonly Button OnMap;
        readonly StackPanel _seg;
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
            var seg = _seg = Kit.Row(4, toPlan, _bFront, _bNone, _bRear);
            OnMap = Kit.Btn("查看地图", () => Shell.ShowOnMap(_cur), "Btn.Small"); OnMap.VerticalAlignment = VerticalAlignment.Center;

            // 一张卡：第一行 城名 + 类型 + 武将人数，右边定位；分隔线；第二行六项数字一条（竖线隔开）
            var head = Kit.Cols(Kit.Star, Kit.Auto);
            _sub.Margin = new Thickness(6, 0, 0, 0);
            _sub.VerticalAlignment = VerticalAlignment.Center;
            _kind.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(Kit.Row(12, _title, _kind, _sub).At(0, 0));
            seg.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(Kit.Row(8, OnMap, seg).At(0, 1));
            var heroBody = new StackPanel();
            heroBody.Children.Add(head);
            heroBody.Children.Add(new Border { Height = 1, Background = Kit.B("Line"), Margin = new Thickness(0, 12, 0, 12) });
            heroBody.Children.Add(_tiles);
            var hero = new Border { Style = (Style)Application.Current.Resources["Card"], Background = Kit.B("HeroBg"), Padding = new Thickness(20, 14, 20, 14), Child = heroBody, Margin = new Thickness(0, 0, 0, 16) };

            // 武将：部署到这里的和所属此城的放在一张表，按「该在这 / 要走 / 没计划」分段
            var cols = Rows.ListCols(St).Where(x => x.Key != "service" && x.Key != "corps").ToList();
            foreach (var x in cols) if (x.Kind == CellKind.Stat) x.Width = 70;
            cols.Insert(cols.FindIndex(x => x.Key == "mark"), new Col("status", "状态", 84, CellKind.Status));
            cols.Add(new Col("op", "操作", 64, CellKind.Pick) { Sortable = false, Filterable = false, Tip = "和部署页一样：加入、移出散将，撤下配队，从别的城调来" });
            Table = new Table(cols) { EmptyText = "此城没有武将，也没有部署计划", FitAll = true };
            Table.Activated += r => { if (r.Tag is Officer o) Shell.ShowOfficer(o); };
            Table.MarkClicked += r => { if (r.Tag is Officer o) Shell.ToggleMark(o); };
            Table.PickClicked += OnOp;
            Table.Status += Shell.Status;
            _root.Children.Add(hero.At(0));
            DistrictView.Margin = new Thickness(0, 0, -10, 14);
            _root.Children.Add(DistrictView.At(1));
            
            _root.Children.Add(Table.At(3));
            _scroll = new PageKit.PageScroll(_root);
        }

        public override FrameworkElement View => _scroll.Host;
        public override IEnumerable<Table> Tables { get { yield return Table; } }
        public override void FocusMain() => Table.FocusSelectedOrList();
        /// <summary>行尾按钮，和部署页同一套。</summary>
        public void OnOp(Row r) { if (r.Tag is Officer o) Acts.DoOp(Shell, _cur, o); }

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
            if (_cur == null || _cur.Site != null) return;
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
            SubText(_cur);
            (DistrictView.Content as DistrictPanel)?.SetRole(role);   // 自动规划的默认优先跟着定位走
        }

        void SubText(Castle c)
        {
            int present = c.NOfficers, held = St.HeldAt(c).Count, ronin = St.RoninAt(c).Count, hidden = c.Officers.Count(i => St.ByIdx[i].Status <= OfficerStatus.Child);
            var t = c.Force != St.PlayerCid ? St.ForceLabel(c.Force) + "　·　" : "";
            t += $"武将 {present} 人";
            if (ronin > 0) t += $"　·　浪人 {ronin} 人";
            if (held > 0) t += $"　·　俘虏 {held} 人";
            if (hidden > 0) t += $"　·　未登场 {hidden} 人";
            if (c.Force == St.PlayerCid)
            {
                St.Plan.TryGetValue(c.Idx, out var p);
                int miss = _rec.CastleIssues.TryGetValue(c.Idx, out var m) ? m : 0;
                if (p == null || p.IsEmpty) t += "　·　尚无部署计划";
                else
                {
                    // 队名可点，去配队页
                    _sub.Inlines.Clear(); _sub.Inlines.Add(t + "　·　部署 "); var squads = p.Squads.Select(St.SquadById).Where(x => x != null).ToList();
                    foreach (var q in squads) { if (q != squads[0]) _sub.Inlines.Add("、"); _sub.Inlines.Add(Links.Word(q.Name, () => Shell.ShowSquad(q))); }
                    _sub.Inlines.Add((p.Loose.Count > 0 ? (squads.Count > 0 ? "、" : "") + "散将 " + p.Loose.Count : "") + (miss > 0 ? $"，{miss} 人未到位" : "，全部到位"));
                    return;
                }
            }
            _sub.Text = t;
        }

        string Gain(Castle c, int k) => St.RoomOf(c).Gain[k] is int g && g > 0 ? "  → " + ((k == 0 ? c.KokuMax : k == 1 ? c.CommercialMax : c.BarrackMax) + g).ToString("N0") : "";

        public override void Render(PageState s)
        {
            var c = s.Castle;
            if (c == null) return;
            _cur = c;
            _scroll.TopIfNew(c.Idx);
            _title.Text = c.Name;
            ((TextView)_kind.Child).Text = c.Kind;
            bool site = c.Site != null; _seg.Visibility = Table.Visibility = site ? Visibility.Collapsed : Visibility.Visible;
            if (site)
            {
                // 未建成：没有兵、没有人，只看能长多大；完工时的三项上限在下面的规划里
                var pr = St.Tables.Params; var rivals = St.RivalsOf(c.Site);
                _sub.Text = St.SiteText(c.Site) + (rivals.Count > 0 ? "　·　筑此城后不可再筑 " + string.Join("、", rivals.Take(4).Select(m => m.Name)) + (rivals.Count > 4 ? $" 等 {rivals.Count} 处" : "") : "");
                _tiles.Content = PageKit.KpiStrip(("最多区块", c.Districts.Count.ToString(), "Gold"), ("格数", c.Cells.ToString(), "Gold"),
                    ("全部扩张需人口", (pr?.PopFor(c.Districts.Count) ?? 0) is int full && full > 0 ? full.ToString("N0") : "—", "Fg"), ("完工时人口", c.Population.ToString("N0"), "Fg"),
                    ("兵商最大（兵舍 + 商业）", St.PeakNow(c.Site) is SitePeak pk ? $"{pk.Front[2]:N0} + {pk.Front[1]:N0}" : "—", "RearFg"), ("商农最大（商业 + 石高）", St.PeakNow(c.Site) is SitePeak pr2 ? $"{pr2.Rear[1]:N0} + {pr2.Rear[0]:N0}" : "—", "Gold"));
                DistrictView.Content = new DistrictPanel(c, St, null); return;
            }
            _tiles.Content = PageKit.KpiStrip(
                ("最大兵力", c.Troops.ToString("N0"), "Gold"),
                ("领民兵 + 常备兵", $"{c.MaxLevy:N0} + {c.MaxStanding:N0}", "Fg"),
                ("人口", c.Population.ToString("N0"), "Gold"),
                ("民忠", c.Loyalty.ToString(), "Fg"),
                ("石高上限", c.KokuMax.ToString("N0") + (Gain(c, 0)), "KokuFg"),
                ("商业上限", c.CommercialMax.ToString("N0") + (Gain(c, 1)), "Fg"),
                ("兵舍上限", c.BarrackMax.ToString("N0") + (Gain(c, 2)), "RearFg"));
            DistrictView.Content = c.Districts.Count == 0 ? (object)Kit.Txt("没有区块：石高、商业、兵舍都是 0，不能发展；兵力只有人口带来的民兵", 13, "Muted") : new DistrictPanel(c, St, St.RoleOf(c));
            _rec = St.Reconcile();
            SyncRole();
            bool own = c.Force == St.PlayerCid;
            Table.ShowCol("status", own); Table.ShowCol("op", own);
            Table.ShowCol("plan", own || St.HeldAt(c).Count > 0);   // 其他势力的城：俘虏原来是哪家的写在这一列
            var rows = Members(c);
            int here = c.NOfficers, plan = PlannedHere(c).Count;
            Table.SetRows(rows);
        }

        Recon _rec = new Recon();

        /// <summary>计划部署在这座城的人（配队的当前 + 候补、散将），按计划里的顺序。</summary>
        List<int> PlannedHere(Castle c)
            => St.Plan.TryGetValue(c.Idx, out var p) ? p.Squads.Select(St.SquadById).Where(s => s != null).SelectMany(s => s.Deployed()).Concat(p.Loose).Distinct().ToList() : new List<int>();

        List<Row> Members(Castle c)
        {
            var rows = new List<Row>();
            Row One(Officer o)
            {
                var r = Rows.Officer(St, o, "o" + o.Idx, true);
                _rec.Planned.TryGetValue(o.Idx, out var it);
                // 名字 四维 成长 战法 所属城 编制 命令 状态 标记；俘虏、别家的人在编制前写是哪家的，去不了的写原因
                string who = o.Held || o.Force != c.Force ? o.CorpsLabel + "　" : "", why = it != null && (it.Kind == ReconKind.Missing && who.Length == 0 || it.Kind == ReconKind.Conflict) ? "（" + PlanKit.TinyNote(it) + "）" : ""; var plan = Rows.PlanCell(St, o); int to = plan.LastIndexOf(Rows.Arrow, System.StringComparison.Ordinal);
                plan = who + (to < 0 ? plan + why : plan.Substring(0, to) + why + plan.Substring(to));
                r.T = r.T.Take(7).Concat(new[] { o.CastleText, plan, o.ActionText, it?.StatusText ?? "", r.T[r.T.Length - 1], Acts.OpOf(St, c, o) is string op && (op == "撤队" || op == "移出" || o.Force == c.Force && !o.Held) ? op : "" }).ToArray();   // 浪人、俘虏、别家的人加不进来；已经在计划里的，照样能撤
                r.G = Rows.Grows(o, r.T.Length, 1);
                return r;
            }
            void Sec(string id, string title, IEnumerable<Officer> who)
            {
                var l = who.ToList();
                if (l.Count == 0) return;
                rows.Add(Row.Sec(id, $"{title}　{l.Count} 人"));
                rows.AddRange(l.Select(One));
            }
            var here = c.Officers.Where(St.ByIdx.ContainsKey).Select(i => St.ByIdx[i]).OrderByDescending(o => o.Shown(0) + o.Shown(1) + o.Shown(2) + o.Shown(3)).ToList();
            var held = St.HeldAt(c); var ronin = here.Where(o => o.Status == OfficerStatus.Ronin).ToList(); here = here.Except(held).Except(ronin).ToList();
            void Others() { Sec("hw", "城内浪人", ronin); Sec("hj", "俘虏、人质（含本城部队押送的）", held); }
            if (c.Force != St.PlayerCid) { Others(); if (held.Count + ronin.Count > 0) Sec("hr", "此城武将", here); else rows.AddRange(here.Select(One)); return rows; }
            var planned = new HashSet<int>(PlannedHere(c));
            var mine = PlannedHere(c).Where(St.ByIdx.ContainsKey).Select(i => St.ByIdx[i]).ToList();
            bool Late(Officer o) => _rec.Planned.TryGetValue(o.Idx, out var it) && it.Kind != ReconKind.Ok;
            Sec("hp", "部署在此，未到位", mine.Where(Late));
            Sec("ho", "部署在此，已到位", mine.Where(o => !Late(o)));
            var rest = here.Where(o => !planned.Contains(o.Idx)).ToList();
            Sec("hg", "现属此城，部署在他城", rest.Where(o => o.InPlay && _rec.Planned.ContainsKey(o.Idx) && St.DeployOf(o).castle != null));
            Sec("hc", "正调动至此，不在本城计划内", St.Offs.Where(o => o.Force == St.PlayerCid && !planned.Contains(o.Idx) && !c.Officers.Contains(o.Idx) && St.DestOf(o)?.Idx == c.Idx));
            Sec("hn", "现属此城，未部署", rest.Where(o => o.InPlay && St.DeployOf(o).castle == null));
            Others();
            Sec("hu", "未登场（未元服、公主）", rest.Where(o => !o.InPlay));
            return rows;
        }
    }
}
