using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Ui.Pages
{
    // ============================== 部署 ==============================
    /// <summary>
    /// 部署：城池（按前线 / 未标 / 后方分段，行首色条看偏差）· 配队 · 这座城的计划对照游戏实际，下面是能放进来的武将 · 武将面板。
    /// 实际的做法是「选一座城，放一支队，换下一座」，所以配队和武将一直列在旁边，双击就放进选中的城。改动立即保存，Ctrl+Z 撤销。
    /// 放好就归到「已部署」，标题上的队数、人数马上是对的；计划表高度固定，下面的名单不会跟着跳。
    /// </summary>
    public sealed class DeployPage : PageBase
    {
        readonly Grid _root = Kit.Cols(Kit.Px(296), Kit.Px(12), Kit.Px(180), Kit.Px(12), Kit.Star, Kit.Px(12), Kit.Px(OfficerPanel.W));
        public readonly Table CastleTable, PlanTable;
        /// <summary>全部配队（未部署在前）；选一支，下面的名单就只列它的人。</summary>
        public readonly Table SquadTable;
        /// <summary>能放进来的武将：已标记的，或选中那支配队的人。</summary>
        public readonly Table Pool;
        /// <summary>把选中的配队部署到选中的城。</summary>
        public readonly Button PlaceBtn;
        readonly TextView _poolTitle = Kit.Txt("", 15, "Fg", true, true), _poolCount = Kit.Txt("", 13, "Muted");
        readonly Button _all; string _squad, _who = "";
        readonly TextBox _findSquad; string _sq = "";
        const string SecOpen = "so", SecUsed = "su", PoolOpen = "po", PoolUsed = "pu", PoolAway = "pa";
        (int, string, string, string, bool, string) _drawn;
        public readonly OfficerPanel Panel;
        public readonly SaveBar Saves;
        /// <summary>城池表筛选：all 全部 / plan 有计划 / issue 未到位。</summary>
        string _filter = "all", _q = "";
        readonly Parts.Seg _seg, _role;
        /// <summary>折叠了的分段（front / none / rear）。</summary>
        readonly HashSet<string> _collapsed = new HashSet<string>();
        readonly TextView _title = Kit.Txt("", 20, "Fg", true, true), _summary = Kit.Txt("", 13, "Muted");
        /// <summary>拖动换城时右侧每帧刷新一次（按最新的城），见 PageKit.FrameRefresh。</summary>
        readonly PageKit.FrameRefresh _frame;
        readonly StackPanel _tools;
        readonly TextBox _find;
        Recon _r = new Recon();
        int? _active, _selIdx;

        public DeployPage(IShell shell) : base(shell)
        {
            // ---- 左：城池 ----
            var left = Kit.Rows(Kit.Auto, Kit.Star);
            _seg = new Parts.Seg(SetFilter, ("all", "全部"), ("plan", "有计划"), ("issue", "未到位")) { HorizontalAlignment = HorizontalAlignment.Left };
            foreach (var k in new[] { "all", "plan", "issue" }) _seg[k].Padding = new Thickness(6, 0, 6, 0);
            _find = Filter(Parts.Search("搜索", 72, q => { _q = q; if (St.Source != null) RefreshCastles(); })); OnReset(() => { _filter = "all"; _collapsed.Clear(); _squad = null; }); System.Windows.Automation.AutomationProperties.SetName(_find, "搜索城池"); _find.HorizontalAlignment = HorizontalAlignment.Right;
            var bar = new Grid(); bar.Children.Add(_seg); bar.Children.Add(_find); left.Children.Add(bar.Margin(0, 0, 0, 10).At(0));
            CastleTable = new Table(new List<Col>
            {
                new Col("name", "城池", 98, CellKind.Name, TextAlignment.Left) { Fill = true, Indent = 6, Tip = "行首色条：红 = 有人未到位，绿 = 全部到位，无色条 = 无计划" },
                new Col("pop", "人口", 62, CellKind.Text) { Numeric = true, Tip = "决定可扩张的区块数和领民兵人数" },
                new Col("troops", "兵力", 54, CellKind.Text) { Numeric = true, Tip = "最大兵力" },
                new Col("plan", "计划", 76, CellKind.Plan) { Tip = "部署到这座城的配队数 / 散将数（有人未到位的组，该组标红）", SortKey = PlanSortKey },
            }) { DragSelect = true };
            CastleTable.SectionClicked += r => ToggleSection(r.Id);
            _frame = new PageKit.FrameRefresh(RefreshRight);
            CastleTable.SelectionChanged += r =>
            {
                if (!(r?.Tag is Castle c) || c.Idx == _active) return;
                _active = c.Idx; _selIdx = null;
                if (CastleTable.Dragging) _frame.Request();
                else RefreshRight();
            };
            CastleTable.DragEnded += () => _frame.Now();
            CastleTable.Activated += r => { if (r.Tag is Castle c) Shell.ShowCastle(c); };
            CastleTable.Status += Shell.Status;
            left.Children.Add(CastleTable.At(1));

            // ---- 配队 ----
            var teams = Kit.Rows(Kit.Auto, Kit.Star);
            // 搜队名、队里的人、部署的城：想不起某人在哪队，打他的名字就行。回车 = 选中第一支
            _findSquad = Filter(Parts.Search("配队 / 成员 / 城", 180, q => { _sq = q; if (St.Source != null) RefreshRight(); })); teams.Children.Add(_findSquad.Margin(0, 1, 0, 11).At(0));
            _findSquad.KeyDown += (s, e) => { if (e.Key == Key.Enter && SquadTable.Shown.FirstOrDefault(r => !r.IsSection) is Row first) { Choose(first.Id, false); e.Handled = true; } };
            SquadTable = new Table(new List<Col>
            {
                new Col("name", "配队", 78, CellKind.Name, TextAlignment.Left) { Fixed = true,   /* 刚好四个字，再长的截断，停上去看全名 */ Tip = "单击看这支队的人，双击整队部署到选中的城" },
                new Col("at", "部署于", 94, CellKind.Text, TextAlignment.Left) { Fill = true, Sortable = false, Filterable = false, Tip = "还没部署的，写着现在缺几人（没登场、被俘、不在自家）" },   // 放好一支这格就变，按它排的话行会挪
            }) { DragSelect = true, KeepScroll = true };
            SquadTable.SectionClicked += r => ToggleSection(r.Id);
            SquadTable.SelectionChanged += r => { if (r != null && r.Id != _squad) Choose(r.Id, SquadTable.Dragging); };
            SquadTable.DragEnded += () => _frame.Now();
            SquadTable.Activated += r => { if (St.SquadById(r.Id) is Squad s) Place(s); };
            SquadTable.EnterPressed += r => { if (St.SquadById(r.Id) is Squad s) Shell.ShowSquad(s); };
            SquadTable.Status += Shell.Status;
            teams.Children.Add(SquadTable.At(1));

            // ---- 中：计划 vs 实际，下面是名单 ----
            var mid = Kit.Rows(Kit.Auto, Kit.Auto, Kit.Auto, Kit.Auto, Kit.Star, Kit.Auto);
            _role = new Parts.Seg(SetRole, ("front", "前线"), ("none", "未标"), ("rear", "后方"));
            var add1 = Kit.Btn("＋ 配队", () => { if (Active != null) Acts.PickSquadTo(Shell, Active); }, "Btn.Small", "按名字找一支配队");
            var add2 = Kit.Btn("＋ 散将", () => { if (Active != null) Acts.PickLooseTo(Shell, Active); }, "Btn.Small", "按名字找一个武将，没标记的也能选");
            var open = Kit.Btn("城池详情 ›", () => Shell.ShowCastle(Active), "Btn.Ghost");
            OnMap = Kit.Btn("查看地图", () => Shell.ShowOnMap(Active), "Btn.Small");
            add1.Height = add2.Height = open.Height = OnMap.Height = 30; add1.FontSize = 13; open.FontSize = 13;
            _tools = Kit.Row(8, open, OnMap, add2, add1);
            var head = Kit.Cols(Kit.Auto, Kit.Star, Kit.Auto);
            head.Children.Add(Kit.Row(14, _title, _role).At(0, 0));
            head.Children.Add(_tools.At(0, 2));
            mid.Children.Add(head.At(0));
            var sub = Kit.Cols(Kit.Auto, Kit.Star); sub.Children.Add(_summary.At(0, 0)); var hint = Kit.Txt("点名字看详情 · 双击移出 / 加入", 12.5, "Dim"); hint.TextTrimming = TextTrimming.CharacterEllipsis; hint.HorizontalAlignment = HorizontalAlignment.Right; hint.Margin = new Thickness(16, 0, 0, 0); sub.Children.Add(hint.At(0, 1));
            mid.Children.Add(sub.Margin(0, 6, 0, 10).At(1));
            var cols = Rows.OfficerCols(St).Where(x => PlanOfficerKeys.Contains(x.Key)).ToList();
            foreach (var x in cols)
                switch (x.Key)
                {
                    case "name": x.Width = 98; x.Link = r => r.Tag is Officer o ? () => Shell.ShowOfficer(o) : (Action)null; break;
                    case "tactic": x.Width = 80; x.Shed = 1; break;   // 窗口窄先收它，面板里有
                    case "growth": x.Width = 93; x.Fixed = true; break;   // 五个字：写得下就写全，再长的第五格是「…」，停上去看全名
                    case "action": x.Width = 84; x.Least = 84; break;
                    default: x.Width = 52; break;   // 窄列：成长写成小一号的「+10」贴着数值
                }
            // 两张表同一套列、同一种写法：编制后面跟着红色「→ 城」= 计划去那里、人还没到
            cols.Insert(cols.FindIndex(x => x.Key == "action"), new Col("plan", "编制", 100, CellKind.Muted, TextAlignment.Left) { Fill = true, Least = 110, Tip = "散将，或在哪支配队；红色「→ 城」= 计划去那座城，人没到位也没动身" });
            cols.Add(new Col("op", "操作", 54, CellKind.Pick) { Sortable = false, Filterable = false });
            var pool = cols.Select(x => new Col(x.Key, x.Title, x.Width, x.Kind, x.Align) { Numeric = x.Numeric, Link = x.Link, Shed = x.Shed, Tip = x.Tip, Fill = x.Fill, Least = x.Least, Fixed = x.Fixed, Sortable = x.Sortable, Filterable = x.Filterable }).ToList();
            PlanTable = new Table(cols) { EmptyText = "此城尚无计划\n双击左边的配队，或下面的武将，就放进来" };
            PlanTable.PickClicked += OnOp;
            // 双击 = 行尾按钮那件事（散将移出、不在计划内的加入）；撤整个配队牵涉一队人，要双击它的标题
            PlanTable.Activated += r => { if (r.Id[0] == 'q') Shell.Status("撤下整个配队：双击配队标题，或点行尾的「撤队」"); else OnOp(r); };
            PlanTable.SectionActivated += r => { if (r.Id[0] == 'q' && St.SquadById(r.Id.Substring(1)) is Squad s) Acts.Unplace(Shell, s); };
            PlanTable.EnterPressed += r => { if (r.Tag is Officer o) Shell.ShowOfficer(o); };
            PlanTable.SelectionChanged += r => Picked(Pool, r);
            PlanTable.Status += Shell.Status;
            mid.Children.Add(PlanTable.At(2));

            PlaceBtn = Kit.Btn("", () => { if (St.SquadById(_squad) is Squad s) Place(s); }, "Btn.Primary"); PlaceBtn.Height = 28; PlaceBtn.FontSize = 13;
            _all = Kit.Btn("看全部武将", () => Choose(null, false), "Btn.Small"); _all.Height = 28; _all.FontSize = 13;
            var poolHead = Kit.Cols(Kit.Auto, Kit.Star, Kit.Auto); poolHead.Children.Add(Kit.Row(10, _poolTitle, _poolCount, PlaceBtn, _all).At(0, 0));
            poolHead.Children.Add(Filter(Parts.Search("名字 / 战法 / 成长 / 城", 168, q => { _who = q; if (St.Source != null) RefreshRight(); })).At(0, 2));
            mid.Children.Add(poolHead.Margin(0, 12, 0, 8).At(3));
            Pool = new Table(pool) { KeepScroll = true }; Pool.Follow(PlanTable, widths: true);
            Pool.SectionClicked += r => ToggleSection(r.Id);
            Pool.PickClicked += OnOp; Pool.Activated += OnOp;
            Pool.EnterPressed += r => { if (r.Tag is Officer o) Shell.ShowOfficer(o); };
            Pool.SelectionChanged += r => Picked(PlanTable, r);
            Pool.Status += Shell.Status;
            mid.Children.Add(Pool.At(4));
            // 计划表固定高：多数城三个人，加上计划外的也就七八行，再多在表里滚。跟着人数变高的话，下面的名单会往下跳，下一次双击就点错了
            mid.SizeChanged += (s, e) => PlanTable.Height = 40 + 33 * Math.Max(3, Math.Min(8, Math.Floor((mid.ActualHeight - 150) * 0.48 / 33 - 1)));

            Panel = new OfficerPanel(shell);
            _root.Children.Add(left.At(0, 0));
            _root.Children.Add(teams.At(0, 2));
            _root.Children.Add(mid.At(0, 4));
            Saves = new SaveBar(shell); Saves.Dock(_root, Panel, mid, 5, 1400, 6);
        }

        static readonly string[] PlanOfficerKeys = { "name", "lead", "valor", "intel", "politics", "growth", "tactic", "action" };

        public override FrameworkElement View => _root;
        public override IEnumerable<Table> Tables { get { yield return CastleTable; yield return SquadTable; yield return PlanTable; yield return Pool; } }
        public override void FocusMain() => CastleTable.FocusSelectedOrList();

        public readonly Button OnMap;
        public Castle Active => _active.HasValue ? St.CastleByIdx(_active.Value) : null;

        public override void Render(PageState s) => RefreshCastles();

        /// <summary>从别的页过来：选中这座城（被筛掉 / 折叠了就先放开）。</summary>
        public void Activate(Castle c)
        {
            _active = c.Idx; _selIdx = null; _filter = "all"; _q = ""; Stale();
            if (_find.Text.Length > 0) _find.Text = "";
            _collapsed.Remove(St.RoleOf(c) == "front" ? SecFront : St.RoleOf(c) == "rear" ? SecRear : SecNone);
        }

        void SetRole(string k)
        {
            if (Active == null) return;
            var msg = St.SetRole(Active, k == "none" ? null : k);
            if (msg == null) return;
            Shell.RolesChanged();
            Shell.Status(msg);
        }

        public const string SecFront = "sec:front", SecNone = "sec:none", SecRear = "sec:rear";

        /// <summary>计划列排序：先按配队数、再按散将数（「1队 2散」）。</summary>
        public static object PlanSortKey(string s)
        {
            long q = 0, l = 0; if (s == Store.NoPlan) return 0L;
            foreach (var part in (s ?? "").Split(' '))
            {
                if (part.EndsWith("队") && long.TryParse(part.TrimEnd('队'), out var n)) q = n;
                else if (part.EndsWith("散") && long.TryParse(part.TrimEnd('散'), out var m)) l = m;
                else if (part.Length > 0) q = 1 + (part.LastIndexOf('+') is int at && at > 0 && long.TryParse(part.Substring(at + 1), out var more) ? more : 0);   // 写的是队名：「三好」「三好+1」
            }
            return q * 1000 + l;
        }

        /// <summary>城池表筛选：all / plan / issue。</summary>
        public void SetFilter(string f) { _filter = f; RefreshCastles(); }

        /// <summary>下面的名单看谁：一支配队的人，或（null）全部已标记的。</summary>
        public void Choose(string squad, bool dragging)
        {
            _squad = squad; _selIdx = St.SquadById(squad) is Squad s ? s.Deployed().Concat(s.Target).Where(St.ByIdx.ContainsKey).Select(x => (int?)x).FirstOrDefault() : null;
            if (dragging) _frame.Request(); else RefreshRight();
        }
        void Place(Squad s) { if (Active == null) Shell.Status("请先选一座城"); else Acts.Place(Shell, s, Active); }
        /// <summary>两张武将表只有一个选中，面板跟着它。</summary>
        void Picked(Table other, Row r)
        {
            if (!(r?.Tag is Officer o)) return;
            if (other.Selected != null) other.List.SelectedItem = null;
            _selIdx = o.Idx; Panel.Show(o);
        }

        /// <summary>折叠 / 展开一个分段（点段标题）。</summary>
        public void ToggleSection(string id) { if (!_collapsed.Remove(id)) _collapsed.Add(id); RefreshCastles(); }

        public void RefreshCastles()
        {
            _r = St.Reconcile();
            var list = St.CastlesInScope();
            // 做过计划、但已不在当前范围（失守 / 换了势力视角）的城也列出来
            foreach (var kv in St.Plan)
                if (!kv.Value.IsEmpty && !list.Any(c => c.Idx == kv.Key) && St.CastleByIdx(kv.Key) is Castle extra) list.Add(extra);
            bool Bad(IEnumerable<int> ids) => ids.Any(i => _r.Planned.TryGetValue(i, out var it) && it.IsIssue);
            int nPlan = list.Count(c => St.Plan.TryGetValue(c.Idx, out var p0) && !p0.IsEmpty);
            int nIssue = list.Count(c => _r.CastleIssues.ContainsKey(c.Idx));
            _seg["all"].Content = "全部 " + list.Count; _seg["plan"].Content = "有计划 " + nPlan; _seg["issue"].Content = "未到位 " + nIssue;
            _seg.Select(_filter);

            Row CastleRow(Castle c)
            {
                St.Plan.TryGetValue(c.Idx, out var p);
                int teams = p?.Squads.Count ?? 0, loose = p?.Loose.Count ?? 0;
                var parts = new List<string>(); var bad = "";
                if (teams > 0) { if (p.Squads.Any(q => St.SquadById(q) is Squad sq && Bad(sq.Deployed()))) bad += parts.Count; parts.Add(teams + "队"); }
                if (loose > 0) { if (Bad(p.Loose)) bad += parts.Count; parts.Add(loose + "散"); }
                return new Row
                {
                    Id = c.Id, Tag = c,
                    Stripe = parts.Count == 0 ? null : _r.CastleIssues.ContainsKey(c.Idx) ? "bad" : "ok",
                    T = new[] { c.Name, c.Population.ToString(), c.Troops.ToString(), parts.Count == 0 && c.Force == St.PlayerCid ? Store.NoPlan : string.Join(" ", parts) },
                    K = new[] { null, null, null, bad == "" ? null : bad },
                };
            }
            bool Pass(Castle c) => PageKit.Hit(_q, c.Name) && (_filter == "plan" ? St.Plan.TryGetValue(c.Idx, out var p1) && !p1.IsEmpty
                                 : _filter != "issue" || _r.CastleIssues.ContainsKey(c.Idx));
            // 按 前线 / 未标 / 后方 分段（段内顺序随表头排序），点标题折叠；筛选后没城的段不出
            var rows = new List<Row>();
            foreach (var (role, sec) in new[] { ("front", SecFront), ((string)null, SecNone), ("rear", SecRear) })
            {
                var cs = list.Where(c => St.RoleOf(c) == role && Pass(c)).OrderByDescending(c => c.Troops).ToList();
                if (cs.Count == 0) continue;
                int bad = cs.Count(c => _r.CastleIssues.ContainsKey(c.Idx));
                bool shut = _collapsed.Contains(sec);
                var head = Row.Sec(sec, (shut ? "▸ " : "▾ ") + Store.RoleText(role) + "　" + cs.Count + (bad > 0 ? $"　·　{bad} 座未到位" : ""));
                head.Style = role ?? "plain";
                rows.Add(head);
                if (!shut) rows.AddRange(cs.Select(CastleRow));
            }
            CastleTable.EmptyText = list.Count == 0 ? "当前势力没有城池" : _q.Length > 0 ? "没有符合的城池" : _filter == "issue" ? "计划中的武将全部到位" : "暂无未做计划的城";
            CastleTable.SetRows(rows);
            var shown = CastleTable.Shown.Where(r => !r.IsSection).ToList();
            if (!shown.Any(r => ((Castle)r.Tag).Idx == _active)) { _active = shown.Count > 0 ? ((Castle)shown[0].Tag).Idx : (int?)null; _selIdx = null; }
            if (Active != null) CastleTable.Select(Active.Id);
            RefreshRight();
            Saves.Refresh();
        }

        public void RefreshRight() { using (St.Reading()) DrawRight(); }
        void DrawRight()
        {
            _frame?.Cancel();
            var c = Active;
            _tools.IsEnabled = c != null; DrawLists(c);
            if (c == null) { _title.Text = "没有城池"; _title.To(null); _summary.Text = ""; PlanTable.SetRows(new Row[0]); Panel.Show(null); return; }
            _title.Text = c.Name; _title.To(() => Shell.ShowCastle(c));
            _role.Select(St.RoleOf(c) ?? "none");
            St.Plan.TryGetValue(c.Idx, out var p);
            var rows = new List<Row>();
            int plannedN = 0;
            Officer O(int i) => St.ByIdx.TryGetValue(i, out var o) ? o : null;
            if (p != null)
            {
                foreach (var sid in p.Squads)
                {
                    var s = St.SquadById(sid);
                    if (s == null) continue;
                    rows.Add(Row.Sec("q" + sid, $"{s.Name}　" + (s.Current.Count > 0 ? $"当前 {s.Current.Count} 人" + (s.Bench.Count > 0 ? $"　·　候补 {s.Bench.Count} 人" : "") : $"{s.Bench.Count} 人")));
                    foreach (var idx in s.Deployed())
                    {
                        _r.Planned.TryGetValue(idx, out var it);
                        rows.Add(Line($"q{sid}:{idx}", O(idx), idx, s, it, "撤队"));
                        plannedN++;
                    }
                }
                if (p.Loose.Count > 0)
                {
                    rows.Add(Row.Sec("hl", $"散将　{p.Loose.Count} 人"));
                    foreach (var idx in p.Loose)
                    {
                        _r.Planned.TryGetValue(idx, out var it);
                        rows.Add(Line("l" + idx, O(idx), idx, null, it, "移出"));
                        plannedN++;
                    }
                }
            }
            if (p != null && !p.IsEmpty)
            {
                var extras = _r.Items.Where(i => i.Kind == ReconKind.Extra && i.Plan?.Idx == c.Idx).ToList();
                if (extras.Count > 0)
                {
                    rows.Add(Row.Sec("hx", $"现属此城，不在计划内　{extras.Count} 人"));
                    rows.AddRange(extras.Select(i => Line("x" + i.Idx, i.O, i.Idx, null, i, Acts.OpOf(St, c, i.O))));
                }
            }
            else
            {
                var here = c.Officers.Select(O).Where(o => o != null && o.InPlay && o.Force == c.Force).ToList();
                if (here.Count > 0)
                {
                    rows.Add(Row.Sec("ha", $"现属此城　{here.Count} 人"));
                    rows.AddRange(here.Select(o => Line("a" + o.Idx, o, o.Idx, null, null, Acts.OpOf(St, c, o))));
                }
            }
            PlanTable.SetRows(rows);
            var first = _selIdx ?? rows.Select(x => x.Tag).OfType<Officer>().Select(x => (int?)x.Idx).FirstOrDefault();
            var who = first.HasValue ? O(first.Value) : null;
            Panel.Show(who); if (_selIdx == null && Pool.Selected != null) Pool.List.SelectedItem = null;
            int issues = _r.CastleIssues.TryGetValue(c.Idx, out var n) ? n : 0;
            int extra = _r.Items.Count(i => i.Kind == ReconKind.Extra && i.Plan?.Idx == c.Idx);
            _summary.Text = $"最大兵力 {c.Troops:N0}　·　在城武将 {c.NOfficers} 人　·　计划 {plannedN} 人" + (issues > 0 ? $"，{issues} 人未到位" : plannedN > 0 ? "，全部到位" : "")
                            + (extra > 0 ? $"　·　计划外 {extra} 人" : "");
        }

        /// <summary>
        /// 编制怎么写。inside = 这张表（这一段）本来就是这支队的人，不重复写队名，只写当前 / 候补 / 目标；否则写队名。
        /// 计划去哪座城、人没到位也没动身的，后面跟「→ 城」（RowView 画成红的）。
        /// </summary>
        string Post(Officer o, Squad inside)
        {
            string Kind(Squad q) => q.Current.Contains(o.Idx) ? "当前" : q.Bench.Contains(o.Idx) ? "候补" : "目标";
            // 在几支队里的，写最要紧的一支（这一段的、随队部署的、已部署的在前），其余 +N
            var teams = St.TeamsOf(o.Idx).Where(q => q.All().Contains(o.Idx)).OrderBy(q => q.Id == inside?.Id ? 0 : Kind(q) != "目标" && St.SquadCastle(q) != null ? 1 : Kind(q) != "目标" ? 2 : 3).ToList(); string post = "";
            if (St.LooseCastle(o.Idx) != null) post = "散将";   // 已经作为散将部署了，在哪支队里不影响
            else if (teams.Count > 0) { var q = teams[0]; string kind = Kind(q); post = (q.Id == inside?.Id ? kind : kind == "目标" ? q.Name + " 目标" : q.Name) + (teams.Count > 1 ? " +" + (teams.Count - 1) : ""); }
            var (to, there) = St.DeployOf(o); return post + (to != null && !there ? Rows.Arrow + to.Name : "");
        }
        /// <summary>命令只写在忙什么：「去八上城」写「移动」，「出阵→山形城」写「出阵」。去哪右边面板里有，宽度留给编制。</summary>
        static string Busy(string s) => s.StartsWith("去") ? "移动" : s.Split(' ', '→')[0] is string head && head.Length > 0 ? head : s;
        /// <summary>两张武将表的一行。用不了的，命令那格写原因。</summary>
        Row Line(string id, Officer o, int idx, Squad inside, ReconItem it, string op, string style = null)
        {
            if (o == null) return new Row { Id = id, Tag = idx, T = new[] { "#" + idx, "", "", "", "", "", "—", "找不到这名武将", "—", op } };
            // 0 名 1-4 四维 5 成长 6 战法 7 登场 8 势力 9 所属城 10 编制 11 命令
            var t = Rows.Officer(St, o, id, false).T;
            var cells = new[] { t[0], t[1], t[2], t[3], t[4], t[5], t[6], (it?.Kind == ReconKind.Conflict ? "冲突：" : "") + Post(o, inside), Away(o) ?? Busy(t[11]), op };
            var row = new Row { Id = id, Tag = o, T = cells, G = Rows.Grows(o, cells.Length, 1), Style = style }; TeamPage.Train(St, row, o); return row;
        }

        /// <summary>现在就能放进来：没当散将，也没有别的编制拦着。</summary>
        bool Free(int i) => St.LooseCastle(i) == null && St.CheckLoose(i, -1) == null;

        /// <summary>现在用不了的原因：没登场、被俘、不在自家。能用 = null。</summary>
        string Away(Officer o) => o.Status == OfficerStatus.Unborn || o.Status == OfficerStatus.Child ? o.DebutText + "登场" : o.Held ? o.HeldText : !o.InPlay ? "不在场" : St.PlayerCid != null && o.Force != St.PlayerCid ? (o.Force < 0 ? "无所属" : "属" + o.CorpsLabel) : null;

        void DrawLists(Castle c)
        {
            if (_squad != null && St.SquadById(_squad) == null) _squad = null;
            var chosen = St.SquadById(_squad); int? at = chosen == null ? null : St.SquadCastle(chosen);
            _poolTitle.Text = chosen?.Name ?? "已标记武将"; _poolTitle.To(chosen == null ? (Action)null : () => Shell.ShowSquad(chosen));
            PlaceBtn.Visibility = chosen != null && c != null && at != c.Idx ? Visibility.Visible : Visibility.Collapsed; _all.Visibility = chosen != null ? Visibility.Visible : Visibility.Collapsed;
            if (chosen != null && c != null) { var text = at == null ? "部署到 " + c.Name : "从 " + St.CastleByIdx(at.Value)?.Name + " 调来"; if (!Equals(PlaceBtn.Content, text)) PlaceBtn.Content = text; }

            // 换城时多半什么都没变，名单不用重列；这座城有散将时，他们的按钮是「移出」
            var here = c != null && St.Plan.TryGetValue(c.Idx, out var p) ? p.Loose : new List<int>();
            var key = (St.Rev, _squad, _sq, _who, Officer.ShowCurrent, string.Join(",", here) + "|" + string.Join(",", _collapsed)); if (_drawn.Equals(key)) return; _drawn = key;

            var rows = new List<Row>(); SquadTable.EmptyText = St.Squads.Count == 0 ? "尚无配队，在「配队」页新建" : "没有符合的配队";
            void Teams(string id, string title, List<Squad> l)
            {
                if (l.Count == 0) return; bool shut = _collapsed.Contains(id); rows.Add(new Row { Id = id, Section = (shut ? "▸ " : "▾ ") + title + $"　{l.Count} 队", T = new string[0], Style = "plain" }); if (shut) return;
                foreach (var s in l)
                {
                    var ci = St.SquadCastle(s); var men = s.Deployed().ToList(); int gone = ci.HasValue ? 0 : men.Count(i => !St.ByIdx.TryGetValue(i, out var o) || Away(o) != null);
                    rows.Add(new Row { Id = s.Id, Tag = s, Style = ci.HasValue ? "dim" : null, T = new[] { s.Name, ci.HasValue ? St.CastleByIdx(ci.Value)?.Name ?? "城#" + ci : gone > 0 ? $"缺 {gone} 人" : "" }, K = gone > 0 ? new[] { null, "bad" } : null });
                }
            }
            bool Open(Squad s) => St.SquadCastle(s) == null;
            bool Asked(Squad s) => _sq.Length == 0 || PageKit.Hit(_sq, s.Name, St.SquadCastle(s) is int sc ? St.CastleByIdx(sc)?.Name ?? "" : "") || s.All().Any(i => St.ByIdx.TryGetValue(i, out var o) && PageKit.Hit(_sq, o.Name));
            Teams(SecOpen, "未部署", St.Squads.Where(s => Open(s) && Asked(s)).ToList()); Teams(SecUsed, "已部署", St.Squads.Where(s => !Open(s) && Asked(s)).ToList());
            SquadTable.SetRows(rows); SquadTable.Select(_squad, false);

            Row Man(Officer o)
            {
                string op = Acts.OpOf(St, c, o); if (op == "撤队") op = "";   // 名单里双击就做，撤一整队要到上面那张表
                return Line("m" + o.Idx, o, o.Idx, chosen, null, op, TeamPage.PoolStyle(!Free(o.Idx), St.GoalOf(o)?.Ok == true));
            }
            List<Officer> Men(IEnumerable<int> l) => l.Distinct().Select(i => St.ByIdx.TryGetValue(i, out var o) ? o : null).Where(o => o != null && PageKit.Match(St, o, _who)).ToList();
            int Sum(Officer o) => o.Shown(0) + o.Shown(1) + o.Shown(2) + o.Shown(3);
            var pool = new List<Row>(); int all, shown;
            if (chosen != null) { var ids = chosen.Deployed().Concat(chosen.Target).Distinct().ToList(); var l = Men(ids); all = ids.Count; shown = l.Count; pool.AddRange(l.Select(Man)); Pool.EmptyText = all == 0 ? "本队尚无武将，点上面的队名去编入" : "没有符合的武将"; }
            else
            {
                var l = Men(St.Marked).OrderByDescending(Sum).ToList(); all = St.Marked.Count; shown = l.Count; Pool.EmptyText = all == 0 ? "尚未标记武将\n用右上的「＋ 散将」可以选任何人" : "没有符合的武将";
                void Part(string id, string title, List<Officer> m) { if (m.Count == 0) return; bool shut = _collapsed.Contains(id); pool.Add(new Row { Id = id, Section = (shut ? "▸ " : "▾ ") + title + $"　{m.Count} 人", T = new string[0], Style = "plain" }); if (!shut) pool.AddRange(m.Select(Man)); }
                Part(PoolOpen, "未部署", l.Where(o => Free(o.Idx) && Away(o) == null).ToList()); Part(PoolUsed, "已部署，或在当前阵容", l.Where(o => !Free(o.Idx)).ToList());
                Part(PoolAway, "现在不可用", l.Where(o => Free(o.Idx) && Away(o) != null).ToList());
            }
            Pool.SetRows(pool); _poolCount.Text = (shown == all ? $"{all} 人" : $"{shown} / {all} 人") + (chosen == null ? "　双击作为散将加入" : at != null && at == c?.Idx ? "　已在此城" : "");
        }

        /// <summary>行尾按钮：撤配队 / 移出散将 / 加入计划。</summary>
        public void OnOp(Row r)
        {
            var c = Active;
            if (c == null || r.Id == null) return;
            int idx = r.Tag is Officer o ? o.Idx : r.Tag is int i ? i : -1;
            if (r.Id[0] == 'q') { if (St.SquadById(r.Id.Substring(1, r.Id.IndexOf(':') - 1)) is Squad s) Acts.Unplace(Shell, s); }
            else if (r.Id[0] == 'l') Acts.RemoveLoose(Shell, c.Idx, idx);
            else if (St.ByIdx.TryGetValue(idx, out var x)) { if (r.Id[0] == 'm' && Acts.OpOf(St, c, x) == "撤队") Shell.Status("撤下整个配队：双击上面的配队标题，或点行尾的「撤队」"); else Acts.DoOp(Shell, c, x); }
        }
    }
}
