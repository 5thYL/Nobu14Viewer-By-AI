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
    /// 部署：左 城池（按前线 / 未标 / 后方分段，行首色条看偏差）· 中 这座城的计划对照游戏实际 · 右 武将面板。
    /// 加人用上面的「＋ 配队」「＋ 散将」（弹出挑选窗，打字就能找），撤人用每行最后的按钮。改动立即保存，Ctrl+Z 撤销。
    /// </summary>
    public sealed class DeployPage : PageBase
    {
        readonly Grid _root = Kit.Cols(Kit.Px(322), Kit.Px(12), Kit.Star, Kit.Px(12), Kit.Px(OfficerPanel.W));
        public readonly Table CastleTable, PlanTable;
        public readonly OfficerPanel Panel;
        public readonly SaveBar Saves;
        /// <summary>城池表筛选：all 全部 / plan 有计划 / issue 未到位。</summary>
        string _filter = "all", _q = "";
        readonly Parts.Seg _seg, _role;
        /// <summary>折叠了的分段（front / none / rear）。</summary>
        readonly HashSet<string> _collapsed = new HashSet<string>();
        readonly TextBlock _title = Kit.Txt("", 20, "Fg", true, true), _summary = Kit.Txt("", 13, "Muted");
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
            foreach (var k in new[] { "all", "plan", "issue" }) _seg[k].Padding = new Thickness(8, 0, 8, 0);
            _find = Filter(Parts.Search("搜索", 86, q => { _q = q; if (St.Source != null) RefreshCastles(); })); OnReset(() => { _filter = "all"; _collapsed.Clear(); }); System.Windows.Automation.AutomationProperties.SetName(_find, "搜索城池"); _find.HorizontalAlignment = HorizontalAlignment.Right;
            var bar = new Grid(); bar.Children.Add(_seg); bar.Children.Add(_find); left.Children.Add(bar.Margin(0, 0, 0, 10).At(0));
            CastleTable = new Table(new List<Col>
            {
                new Col("name", "城池", 104, CellKind.Name, TextAlignment.Left) { Fill = true, Indent = 6, Tip = "行首色条：红 = 有人未到位，绿 = 全部到位，无色条 = 无计划" },
                new Col("kind", "种类", 47, CellKind.Text),
                new Col("troops", "兵力", 60, CellKind.Text) { Numeric = true, Tip = "最大兵力" },
                new Col("plan", "计划", 78, CellKind.Plan) { Tip = "部署到这座城的配队数 / 散将数（有人未到位的组，该组标红）", SortKey = PlanSortKey },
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

            // ---- 中：计划 vs 实际 ----
            var mid = Kit.Rows(Kit.Auto, Kit.Auto, Kit.Star, Kit.Auto);
            _role = new Parts.Seg(SetRole, ("front", "前线"), ("none", "未标"), ("rear", "后方"));
            var add1 = Kit.Btn("＋ 配队", () => { if (Active != null) Acts.PickSquadTo(Shell, Active); }, "Btn.Primary");
            var add2 = Kit.Btn("＋ 散将", () => { if (Active != null) Acts.PickLooseTo(Shell, Active); }, "Btn.Small");
            var open = Kit.Btn("城池详情 ›", () => Shell.ShowCastle(Active), "Btn.Ghost");
            OnMap = Kit.Btn("查看地图", () => Shell.ShowOnMap(Active), "Btn.Small");
            add1.Height = add2.Height = open.Height = OnMap.Height = 30; add1.FontSize = 13; open.FontSize = 13;
            _tools = Kit.Row(8, open, OnMap, add2, add1);
            var head = Kit.Cols(Kit.Auto, Kit.Star, Kit.Auto);
            head.Children.Add(Kit.Row(14, _title, _role).At(0, 0));
            head.Children.Add(_tools.At(0, 2));
            mid.Children.Add(head.At(0));
            var sub = Kit.Cols(Kit.Star, Kit.Auto); sub.Children.Add(_summary.At(0, 0)); sub.Children.Add(Kit.Txt("点名字看详情 · 双击移出 / 加入", 12.5, "Dim").At(0, 1));
            mid.Children.Add(sub.Margin(0, 6, 0, 10).At(1));
            var cols = Rows.OfficerCols(St).Where(x => PlanOfficerKeys.Contains(x.Key)).ToList();
            foreach (var x in cols)
                switch (x.Key)
                {
                    case "name": x.Width = 96; x.Link = r => r.Tag is Officer o ? () => Shell.ShowOfficer(o) : (Action)null; break;
                    case "tactic": x.Width = 82; break;
                    case "castle": x.Width = 96; break;
                    case "action": x.Width = 90; break;
                    default: x.Width = 60; break;
                }
            cols.Insert(cols.FindIndex(x => x.Key == "action"), new Col("note", "编制", 70, CellKind.Muted, TextAlignment.Left) { Fill = true });
            cols.Add(new Col("status", "状态", 74, CellKind.Status));
            cols.Add(new Col("op", "操作", 64, CellKind.Pick) { Sortable = false, Filterable = false });
            PlanTable = new Table(cols) { EmptyText = "此城尚无计划\n用右上的「＋ 配队」「＋ 散将」加人" };
            PlanTable.PickClicked += OnOp;
            // 双击 = 行尾按钮那件事（散将移出、不在计划内的加入）；撤整个配队牵涉一队人，要双击它的标题
            PlanTable.Activated += r => { if (r.Id[0] == 'q') Shell.Status("撤下整个配队：双击配队标题，或点行尾的「撤配队」"); else OnOp(r); };
            PlanTable.SectionActivated += r => { if (r.Id[0] == 'q' && St.SquadById(r.Id.Substring(1)) is Squad s) Acts.Unplace(Shell, s); };
            PlanTable.EnterPressed += r => { if (r.Tag is Officer o) Shell.ShowOfficer(o); };
            PlanTable.SelectionChanged += r => { if (r?.Tag is Officer o) { _selIdx = o.Idx; Panel.Show(o); } };
            PlanTable.Status += Shell.Status;
            mid.Children.Add(PlanTable.At(2));

            Panel = new OfficerPanel(shell);
            _root.Children.Add(left.At(0, 0));
            _root.Children.Add(mid.At(0, 2));
            Saves = new SaveBar(shell); Saves.Dock(_root, Panel, mid, 3, 1470);
        }

        static readonly string[] PlanOfficerKeys = { "name", "lead", "valor", "intel", "politics", "tactic", "castle", "action" };

        public override FrameworkElement View => _root;
        public override IEnumerable<Table> Tables { get { yield return CastleTable; yield return PlanTable; } }
        public override void FocusMain() => CastleTable.FocusSelectedOrList();

        public readonly Button OnMap;
        public Castle Active => _active.HasValue ? St.CastleByIdx(_active.Value) : null;

        public override void Render(PageState s) => RefreshCastles();

        /// <summary>从别的页过来：选中这座城（被筛掉 / 折叠了就先放开）。</summary>
        public void Activate(Castle c)
        {
            _active = c.Idx; _selIdx = null; _filter = "all"; _q = "";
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
                    T = new[] { c.Name, c.Kind, c.Troops.ToString(), parts.Count == 0 && c.Force == St.PlayerCid ? Store.NoPlan : string.Join(" ", parts) },
                    K = new[] { null, CastleListPage.KindTone(c), null, bad == "" ? null : bad },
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
            Panel.Prepare(shown.Select(r => FirstOf((Castle)r.Tag)));
            Saves.Refresh();
        }

        /// <summary>换到这座城时右边先看谁：计划里的第一个，没有就现属此城的第一个（和右表的顺序一致）。</summary>
        internal Officer FirstOf(Castle c)
        {
            Officer O(int i) => St.ByIdx.TryGetValue(i, out var o) ? o : null;
            St.Plan.TryGetValue(c.Idx, out var p);
            var plan = p == null ? null : p.Squads.Select(St.SquadById).Where(s => s != null).SelectMany(s => s.Deployed()).Concat(p.Loose).Select(O).FirstOrDefault(o => o != null);
            if (plan != null) return plan;
            return p != null && !p.IsEmpty ? _r.Items.Where(i => i.Kind == ReconKind.Extra && i.Plan?.Idx == c.Idx).Select(i => i.O).FirstOrDefault(o => o != null)
                                           : c.Officers.Select(O).FirstOrDefault(o => o != null && o.InPlay && o.Force == c.Force);
        }

        public void RefreshRight()
        {
            _frame?.Cancel();
            var c = Active;
            _tools.IsEnabled = c != null;
            if (c == null) { _title.Text = "没有城池"; _title.To(null); _summary.Text = ""; PlanTable.SetRows(new Row[0]); Panel.Show(null); return; }
            _title.Text = c.Name; _title.To(() => Shell.ShowCastle(c));
            _role.Select(St.RoleOf(c) ?? "none");
            St.Plan.TryGetValue(c.Idx, out var p);
            var rows = new List<Row>();
            int plannedN = 0;
            Row R(string id, Officer o, int idx, string status, string note, string op)
            {
                // OfficerCells：0 名 1-4 四维 5 成长 6 战法 7 登场 8 势力 9 所属城池 10 部署到 11 命令 → 取 0-4、6、9、11
                var t = o == null ? new[] { "#" + idx, "", "", "", "", "", "—", "—" }
                    : Rows.Officer(St, o, id, false).T.Where((_, k) => k <= 4 || k == 6 || k == 9 || k == 11).ToArray();
                if (o != null) t[6] = St.CastleOfOfficer(o)?.Name ?? o.CastleText;
                var cells = t.Take(7).Concat(new[] { note, t[7], status, op }).ToArray();
                var row = new Row { Id = id, Tag = (object)o ?? idx, T = cells, G = o == null ? null : Rows.Grows(o, cells.Length, 1) };
                if (o != null) TeamPage.Train(St, row, o);
                return row;
            }
            Officer O(int i) => St.ByIdx.TryGetValue(i, out var o) ? o : null;
            if (p != null)
            {
                foreach (var sid in p.Squads)
                {
                    var s = St.SquadById(sid);
                    if (s == null) continue;
                    rows.Add(Row.Sec("q" + sid, $"{s.Name}　{s.Deployed().Count()} 人"));
                    foreach (var idx in s.Deployed())
                    {
                        _r.Planned.TryGetValue(idx, out var it);
                        var note = PlanKit.TinyNote(it);
                        rows.Add(R($"q{sid}:{idx}", O(idx), idx, it?.StatusText ?? "", it?.Kind == ReconKind.Missing && note.Length > 0 ? note : (s.Current.Contains(idx) ? "当前" : "候补") + (note.Length > 0 ? "　" + note : "")   /* 来不了的只写原因 */, "撤配队"));
                        plannedN++;
                    }
                }
                if (p.Loose.Count > 0)
                {
                    rows.Add(Row.Sec("hl", $"散将　{p.Loose.Count} 人"));
                    foreach (var idx in p.Loose)
                    {
                        _r.Planned.TryGetValue(idx, out var it);
                        rows.Add(R("l" + idx, O(idx), idx, it?.StatusText ?? "", PlanKit.TinyNote(it), "移出"));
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
                    rows.AddRange(extras.Select(i => R("x" + i.Idx, i.O, i.Idx, i.StatusText, PlanKit.TinyNote(i), "加入")));
                }
            }
            else
            {
                var here = c.Officers.Select(O).Where(o => o != null && o.InPlay && o.Force == c.Force).ToList();
                if (here.Count > 0)
                {
                    rows.Add(Row.Sec("ha", $"现属此城　{here.Count} 人"));
                    rows.AddRange(here.Select(o => R("a" + o.Idx, o, o.Idx, "", "", "加入")));
                }
            }
            PlanTable.SetRows(rows);
            var first = _selIdx ?? rows.Select(x => x.Tag).OfType<Officer>().Select(x => (int?)x.Idx).FirstOrDefault();
            var who = first.HasValue ? O(first.Value) : null;
            if (CastleTable.Dragging) Panel.ShowLive(who); else Panel.Show(who);
            int issues = _r.CastleIssues.TryGetValue(c.Idx, out var n) ? n : 0;
            int extra = _r.Items.Count(i => i.Kind == ReconKind.Extra && i.Plan?.Idx == c.Idx);
            _summary.Text = $"最大兵力 {c.Troops:N0}　·　在城武将 {c.NOfficers} 人　·　计划 {plannedN} 人" + (issues > 0 ? $"，{issues} 人未到位" : plannedN > 0 ? "，全部到位" : "")
                            + (extra > 0 ? $"　·　计划外 {extra} 人" : "");
        }

        /// <summary>行尾按钮：撤配队 / 移出散将 / 加入计划。</summary>
        public void OnOp(Row r)
        {
            var c = Active;
            if (c == null || r.Id == null) return;
            int idx = r.Tag is Officer o ? o.Idx : r.Tag is int i ? i : -1;
            if (r.Id[0] == 'q') { if (St.SquadById(r.Id.Substring(1, r.Id.IndexOf(':') - 1)) is Squad s) Acts.Unplace(Shell, s); }
            else if (r.Id[0] == 'l') Acts.RemoveLoose(Shell, c.Idx, idx);
            else if (St.ByIdx.TryGetValue(idx, out var x)) Acts.AddLoose(Shell, c, x);
        }
    }
}
