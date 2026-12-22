using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Ui.Pages
{
    // ============================== 配队 ==============================
    /// <summary>
    /// 配队：左 配队列表 · 中 本队的人（当前 / 目标 / 候补三段）+ 可编入的武将（已标记武将）· 右 武将面板。
    /// 点名字 = 看详情；下表双击 = 编入「双击编入」选的那一段，上表双击 = 移出；每行的「当前 / 目标 / 候补」也能直接放人、再点移出。
    /// 选了哪一段，下表就按那一段判断谁已经被占用（变暗沉底，见 Store.TeamStrike）。部署到哪座城也在这里定。改动立即保存，Ctrl+Z 撤销。
    /// </summary>
    public sealed class TeamPage : PageBase
    {
        readonly Grid _root = Kit.Cols(Kit.Px(260), Kit.Px(8), Kit.Star, Kit.Px(8), Kit.Px(OfficerPanel.W));
        public readonly Table SquadTable;
        /// <summary>本队三段（当前 / 目标 / 候补）。</summary>
        public readonly Table Lineups;
        /// <summary>其余已标记武将。</summary>
        public readonly Table Pool;
        public readonly OfficerPanel Panel;
        readonly TextBlock _poolCount = Kit.Txt("", 13, "Muted");
        readonly Button _title, _where, _unplace;
        /// <summary>双击下表的人编入哪一段：current / target / bench。</summary>
        readonly Parts.Seg _destSeg; string _dest = "bench";
        /// <summary>移除选中的人的标记。下表全是已标记的人，不值得为它占一列。</summary>
        public readonly Button UnmarkBtn;
        /// <summary>拖动换配队时右侧每帧刷新一次（按最新的配队），见 PageKit.FrameRefresh。</summary>
        readonly PageKit.FrameRefresh _frame;
        /// <summary>拖动换配队期间缓存的已标记武将行（键 = 武将序号），松手 / 任何别的刷新即作废。</summary>
        Dictionary<int, Row> _poolRows;
        readonly Grid _mid;
        public readonly SaveBar Saves;
        readonly HashSet<string> _collapsed = new HashSet<string>();
        public readonly Parts.Chip Free, Ready;
        string _q = "";
        int? _selIdx;
        Recon _r = new Recon();
        bool _shown;   // 第一次 Render 之前 Store 还没数据，不画

        const string SecCur = "sc", SecTgt = "st", SecBench = "sb", SecOpen = "po", SecUsed = "pu";

        public TeamPage(IShell shell) : base(shell)
        {
            // ---- 左：配队列表 ----
            var left = Kit.Rows(Kit.Star, Kit.Auto);
            SquadTable = new Table(new List<Col>
            {
                new Col("name", "配队", 76, CellKind.Name, TextAlignment.Left) { Sortable = false, Filterable = false, Fill = true },   // 4 字
                new Col("castle", "部署于", 97, CellKind.Text, TextAlignment.Left) { Sortable = false, Filterable = false },   // 5 字
                new Col("status", "状态", 69, CellKind.Status) { Sortable = false, Filterable = false },
            }) { DragSelect = true };
            _frame = new PageKit.FrameRefresh(RefreshRight);
            SquadTable.SelectionChanged += r =>
            {
                if (r == null || r.Id == St.ActiveSquadId) return;
                St.ActiveSquadId = r.Id;
                _selIdx = null;
                if (SquadTable.Dragging) _frame.Request();
                else RefreshRight();
            };
            SquadTable.DragEnded += () => _frame.Now();
            SquadTable.Activated += r => Rename(St.SquadById(r.Id));
            SquadTable.Status += Shell.Status;
            SquadTable.List.KeyDown += (s, e) => { if (e.Key == Key.F2) { Rename(St.ActiveSquad); e.Handled = true; } };
            left.Children.Add(SquadTable.At(0));
            left.Children.Add(Kit.Row(6, Small("＋ 新配队", Add), Small("上移", () => Move(-1)), Small("下移", () => Move(1)), Small("删除", Del)).Margin(0, 10, 0, 0).At(1));

            // ---- 中：本队 + 可编入的武将 ----
            _mid = Kit.Rows(Kit.Auto, Kit.Auto, Kit.Auto, Kit.Star, Kit.Auto);
            _title = Kit.Btn("", () => Rename(St.ActiveSquad), "Btn.Ghost", "改名（F2）");
            _title.FontSize = 20; _title.FontFamily = Kit.GameFont; _title.FontWeight = FontWeights.SemiBold; _title.Foreground = Kit.B("Fg");
            _title.Padding = new Thickness(6, 0, 6, 0); _title.Margin = new Thickness(-6, 0, 0, 0);
            _where = Small("", () => Acts.PickCastleFor(Shell, St.ActiveSquad));
            _unplace = Small("撤下", () => Acts.Unplace(Shell, St.ActiveSquad));
            OnPost = Small("查看部署", () => { if (St.SquadCastle(St.ActiveSquad) is int at) Shell.ShowDeploy(St.CastleByIdx(at)); });
            OnMap = Small("查看地图", () => { if (St.SquadCastle(St.ActiveSquad) is int at) Shell.ShowOnMap(St.CastleByIdx(at)); });
            var head = Kit.Cols(Kit.Auto, Kit.Star, Kit.Auto);
            head.Children.Add(Kit.Row(8, _title, _where, OnPost, OnMap, _unplace).At(0, 0));
            head.Children.Add(Kit.Row(12, Kit.Txt("点名字看详情 · 双击移出", 12.5, "Dim"), Small("当前 / 目标 专长对比", ShowTeamSkills)).At(0, 2));
            _mid.Children.Add(head.Margin(0, 0, 0, 10).At(0));

            Lineups = new Table(TeamCols(St)) { EmptyText = "本队尚无武将：在下方双击武将编入，或点行尾的「当前 / 目标 / 候补」" };
            Lineups.List.VerticalAlignment = VerticalAlignment.Top;
            Lineups.VerticalAlignment = VerticalAlignment.Top;
            Lineups.SectionClicked += r => ToggleSection(r.Id);
            Lineups.Activated += r => { if (r.Tag is Officer o) { _selIdx = null; Acts.Leave(Shell, St.ActiveSquad, r.Id[0] == 't' ? "target" : r.Id[0] == 'b' ? "bench" : "current", o); } };
            Lineups.EnterPressed += r => { if (r.Tag is Officer o) Shell.ShowOfficer(o); };
            Lineups.LineupClicked += ClickLineup;
            Lineups.SelectionChanged += r => Picked(Pool, r);
            Lineups.Applied += FitLineups;
            Lineups.Status += Shell.Status;
            _mid.Children.Add(Lineups.At(1));

            Free = Filter(new Parts.Chip("未编队", _ => RefreshRight()));
            Ready = Filter(new Parts.Chip("已练成", _ => RefreshRight())); OnReset(_collapsed.Clear);
            var poolHead = Kit.Cols(Kit.Star, Kit.Auto);
            _destSeg = new Parts.Seg(SetDest, ("current", "当前"), ("target", "目标"), ("bench", "候补")); _destSeg.Select(_dest);
            UnmarkBtn = Small("移除标记", () => Unmark(Pool.Selected ?? Lineups.Selected));
            poolHead.Children.Add(Kit.Row(10, Kit.H3("可编入的武将"), _poolCount, Kit.Txt("双击编入", 12.5, "Muted").Margin(6, 0, -4, 0), _destSeg).At(0, 0));
            poolHead.Children.Add(Kit.Row(8, UnmarkBtn, Free, Ready, Filter(Parts.Search("名字 / 战法 / 成长 / 城", 168, q => { _q = q; RefreshRight(); }))).At(0, 1));
            _mid.Children.Add(poolHead.Margin(0, 16, 0, 8).At(2));
            Pool = new Table(TeamCols(St)) { KeepScroll = true };
            Pool.HeaderHidden = true;
            Pool.Follow(Lineups);
            Pool.SectionClicked += r => ToggleSection(r.Id);
            Pool.Activated += r => { if (r.Tag is Officer o) JoinTo(_dest, o); };
            Pool.EnterPressed += r => { if (r.Tag is Officer o) Shell.ShowOfficer(o); };
            Pool.LineupClicked += ClickLineup;
            Pool.SelectionChanged += r => Picked(Lineups, r);
            Pool.Status += Shell.Status;
            _mid.Children.Add(Pool.At(3));
            _mid.SizeChanged += (s, e) => FitLineups();

            Panel = new OfficerPanel(shell);
            _root.Children.Add(left.At(0, 0));
            _root.Children.Add(_mid.At(0, 2));
            Saves = new SaveBar(shell); Saves.Dock(_root, Panel, _mid, 4, 1480);
        }

        /// <summary>到部署页 / 地图上看这队部署的城；没部署就没有。</summary>
        public readonly Button OnPost, OnMap;
        static Button Small(string text, Action act) { var b = Kit.Btn(text, act, "Btn.Small"); b.FontSize = 13; return b; }

        public override FrameworkElement View => _root;
        public override IEnumerable<Table> Tables { get { yield return SquadTable; yield return Lineups; yield return Pool; } }
        public override void FocusMain() => SquadTable.FocusSelectedOrList();
        public override void Render(PageState s) => RefreshAll();

        // ========================= 列 / 行 =========================
        static readonly string[] Keys = { "name", "lead", "valor", "intel", "politics", "growth", "tactic", "castle", "action" };

        /// <summary>武将页那套列去掉势力 / 登场，加「编制 / 状态」和三段按钮。命令要留着：人在不在手上、调不调得动，编队时就得看。点名字看详情。</summary>
        List<Col> TeamCols(Store st)
        {
            var l = Rows.OfficerCols(st).Where(x => Keys.Contains(x.Key)).ToList();
            foreach (var x in l)
                switch (x.Key)
                {
                    case "name": x.Width = 109; x.Link = r => r.Tag is Officer o ? () => Shell.ShowOfficer(o) : (Action)null; break;
                    case "action": x.Width = 105; break;   // 「去」+ 5 字城名
                    case "growth": x.Width = 126; x.Shed = 1; break;   // 窗口太窄先收它，面板和详情里都有
                    case "tactic": x.Width = 78; break;
                    case "castle": x.Width = 94; break;   // 城名最长 5 字
                    default: x.Width = 56; break;
                }
            l.Add(new Col("plan", "编制", 116, CellKind.Muted, TextAlignment.Left) { Fill = true });
            l.Add(new Col("lu", "编入", 116, CellKind.Lineup) { Sortable = false, Filterable = false });
            return l;
        }

        Row OfficerRow(Officer o, string id, string plan, string style)
        {
            var r = Rows.Officer(St, o, id, false);
            // 0 名 1-4 四维 5 成长 6 战法 7 登场 8 势力 9 城 10 部署到 11 命令
            var t = r.T.Where((_, k) => k <= 6 || k == 9 || k == 11).ToList();
            t.Add(plan ?? ""); t.Add("");
            var s = St.ActiveSquad;
            bool cu = s.Current.Contains(o.Idx), tg = s.Target.Contains(o.Idx), be = s.Bench.Contains(o.Idx);
            r.Role = be ? "lu-b" : cu && tg ? "lu-ct" : cu ? "lu-c" : tg ? "lu-t" : null;
            r.T = t.ToArray();
            r.G = Rows.Grows(o, t.Count, 1);
            r.Style = style;
            return r;
        }

        /// <summary>行样式：dim = 已在别处（在本队就不能再放），done = 培养目标已练成，可叠加。</summary>
        public static string PoolStyle(bool used, bool trained) => used ? (trained ? "dim-done" : "dim") : (trained ? "done" : null);

        // ========================= 刷新 =========================
        public void RefreshAll()
        {
            _shown = true;
            _poolRows = null;   // 数据变了（读档 / 实时刷新 / 标记）：拖动中的行缓存作废
            _r = St.Reconcile();
            RefreshSquads();
            RefreshRight();
            Panel.Prepare(St.Squads.Select(FirstOf));
            Saves.Refresh();
        }

        /// <summary>换到这个配队时右边先看谁。</summary>
        Officer FirstOf(Squad s) => s.Current.Concat(s.Bench).Concat(s.Target).Select(i => St.ByIdx.TryGetValue(i, out var o) ? o : null).FirstOrDefault(o => o != null);
        void RefreshSquads()
        {
            SquadTable.SetRows(St.Squads.Select(s =>
            {
                var ci = St.SquadCastle(s);
                return new Row { Id = s.Id, Tag = s, T = new[] { s.Name, ci.HasValue ? St.CastleByIdx(ci.Value)?.Name ?? "城#" + ci : "—", PlanKit.SquadStatus(St, s, _r) } };
            }));
            SquadTable.Select(St.ActiveSquad.Id);
        }

        /// <summary>标记变了（别的页点了标记）。</summary>
        public void RefreshMarks() { if (_shown) RefreshAll(); }

        public void RefreshRight()
        {
            if (!_shown) return;
            _frame?.Cancel();
            var s = St.ActiveSquad;
            var ci = St.SquadCastle(s);
            if (!Equals(_title.Content, s.Name)) _title.Content = s.Name;
            var where = ci.HasValue ? "部署于 " + (St.CastleByIdx(ci.Value)?.Name ?? "城#" + ci) + "  ▾" : "未部署，选一座城  ▾";
            if (!Equals(_where.Content, where)) _where.Content = where;
            OnPost.Visibility = OnMap.Visibility = _unplace.Visibility = ci.HasValue ? Visibility.Visible : Visibility.Collapsed;

            string Deploy(int i)
            {
                if (ci == null || !_r.Planned.TryGetValue(i, out var it)) return "";
                var n = PlanKit.TinyNote(it, "计划城"); if (it.Kind == ReconKind.Missing && n.Length > 0) return n;   // 写得出原因就只写原因
                return it.StatusText + (n.Length > 0 ? "，" + n : "");
            }
            string Trained(Officer o) => St.GoalOf(o)?.Ok == true ? "done" : null;
            var rows = new List<Row>();
            void Sec(string id, string title, List<int> members, string prefix, Func<int, string> status)
            {
                if (members.Count == 0) return;   // 空段连标题都不显示
                bool shut = _collapsed.Contains(id);
                rows.Add(Row.Sec(id, (shut ? "▸ " : "▾ ") + title));
                if (shut) return;
                foreach (var i in members)
                    if (St.ByIdx.TryGetValue(i, out var o)) rows.Add(OfficerRow(o, prefix + i, status(i), Trained(o)));
            }
            // 目标里已经在当前的人合并进当前段（不重复列一行），当前段标题注明合并了几个
            var tgtLeft = s.Target.Where(i => !s.Current.Contains(i)).ToList();
            int tgtIn = s.Target.Count - tgtLeft.Count;
            Sec(SecCur, $"当前　{s.Current.Count} 人" + (tgtIn > 0 ? $"　·　其中 {tgtIn} 人也是目标" : ""), s.Current, "c", Deploy);
            Sec(SecTgt, $"目标　{tgtLeft.Count} 人待编入", tgtLeft, "t", i => PendingText(St, St.ByIdx[i]));
            Sec(SecBench, $"候补　{s.Bench.Count} 人" + (ci.HasValue ? "　·　跟着配队一起部署" : ""), s.Bench, "b", Deploy);
            Lineups.SetRows(rows);

            var mine = new HashSet<int>(s.All());
            // 已标记武将的行和选中哪个配队无关（不在本队的人，三段按钮都不亮），拖动换配队期间只建一次，之后每帧只是挑人
            if (!SquadTable.Dragging) _poolRows = null;
            else if (_poolRows == null) _poolRows = new Dictionary<int, Row>();
            var used = St.TeamStrike(_dest);
            Row PoolRow(Officer o)
            {
                if (_poolRows != null && _poolRows.TryGetValue(o.Idx, out var hit)) return hit.Copy();   // 表格会借用行对象，缓存里留原件
                // 这里要看的是被哪一队占着；队去哪座城左边的配队表写着，再写一遍会把队名挤掉。只是散将的，才写去哪
                var r = OfficerRow(o, "p" + o.Idx, St.Squads.Any(q => q.All().Contains(o.Idx)) ? St.PlanText(o) : Rows.PlanCell(St, o), PoolStyle(used.Contains(o.Idx), St.GoalOf(o)?.Ok == true));
                if (_poolRows != null) { _poolRows[o.Idx] = r; return r.Copy(); }
                return r;
            }
            var pool = new List<Row>();
            int all = 0;
            foreach (var i in St.Marked.OrderBy(i => i))
                if (!mine.Contains(i) && St.ByIdx.TryGetValue(i, out var po))
                {
                    all++;
                    if (Free.On && used.Contains(i) || Ready.On && St.GoalOf(po)?.Ok != true || !PageKit.Match(St, po, _q)) continue;
                    pool.Add(PoolRow(po));
                }
            Pool.EmptyText = St.Marked.Count == 0 ? "尚未标记武将\n在「武将」页点标记，或按 Ctrl+K 搜索后标记" : all == 0 ? "已标记的武将均已在本配队中" : "没有符合的武将";
            // 能直接编入的和已经被占用的分两段写明，不只靠深浅去分
            int shownN = pool.Count; var open = pool.Where(r => !used.Contains(((Officer)r.Tag).Idx)).ToList(); var taken = pool.Where(r => used.Contains(((Officer)r.Tag).Idx)).ToList(); pool = new List<Row>();
            void Part(string id, string title, List<Row> l) { if (l.Count == 0) return; bool shut = _collapsed.Contains(id); pool.Add(new Row { Id = id, Section = (shut ? "▸ " : "▾ ") + title + $"　{l.Count} 人", T = new string[0], Style = "plain" }); if (!shut) pool.AddRange(l); }
            Part(SecOpen, "未被占用", open); Part(SecUsed, _dest == "target" ? "已在别队的目标 / 候补" : _dest == "current" ? "已在别队的当前 / 候补，或是散将" : "已在别队，或是散将", taken);
            Pool.SetRows(pool);
            _poolCount.Text = shownN == all ? $"已标记 {all} 人" : $"{shownN} / {all} 人";
            var sel = _selIdx ?? FirstOf(s)?.Idx;
            var who = sel.HasValue && St.ByIdx.TryGetValue(sel.Value, out var so) ? so : null;
            if (SquadTable.Dragging) Panel.ShowLive(who); else Panel.Show(who);
            CanUnmark();
        }
        void CanUnmark() => UnmarkBtn.IsEnabled = (Pool.Selected ?? Lineups.Selected)?.Tag is Officer o && St.Marked.Contains(o.Idx);
        /// <summary>选双击编入哪一段；下表谁变暗、谁算「未编队」跟着变。</summary>
        public void SetDest(string d) { _dest = d; _destSeg.Select(d); RefreshRight(); }

        /// <summary>名字下面的培养进度细条 + 悬停说明（各表共用）。没有目标 = 不画。</summary>
        public static void Train(Store st, Row r, Officer o)
        {
            var g = st.GoalOf(o);
            r.Prog = g == null || !g.Reachable ? -1 : g.Frac;
            r.ProgParts = null;
            if (r.Prog >= 0)
            {
                var need = StaticData.NeedOf(g.Cond);
                r.ProgParts = Enumerable.Range(0, 4).Where(k => need[k] > 0).Select(k => g.Ok ? 1 : StaticData.Fraction(o, need[k], k)).ToArray();
            }
            r.ProgTip = st.GoalTip(o);
        }

        /// <summary>
        /// 上面那张表按内容定高（最多占一半多，多了才表内滚），下面拿剩下的高度。
        /// 没撑到上限之前不出滚动条：先按 32 px 一行估，排版后如果还有没露全的行，按差额补高。
        /// </summary>
        void FitLineups()
        {
            if (Lineups == null) return;
            double want = 36 + 32 * Math.Max(1, Lineups.Shown.Count) + 4, cap = LineupCap(want);
            Lineups.List.Height = Math.Min(want, cap);
            ShowLineupBar(want >= cap);
            if (want < cap) Lineups.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => GrowLineups(0)));
        }

        double LineupCap(double want) => _mid.ActualHeight > 0 ? Math.Max(36 + 32 * 5, (_mid.ActualHeight - 120) * 0.55) : want;

        void ShowLineupBar(bool on)
        {
            if (Lineups.Scroller is ScrollViewer sv) sv.VerticalScrollBarVisibility = on ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
        }

        /// <summary>按像素滚动：ScrollableHeight 就是尚缺的像素。补到能全露出为止；到了上限才让滚动条出来。</summary>
        void GrowLineups(int pass)
        {
            if (!(Lineups.Scroller is ScrollViewer sv) || sv.ScrollableHeight <= 0.5) return;
            double cap = LineupCap(double.MaxValue), h = Lineups.List.Height;
            if (double.IsNaN(h) || h >= cap) { ShowLineupBar(true); return; }
            Lineups.List.Height = Math.Min(cap, h + Math.Ceiling(sv.ScrollableHeight));
            if (Lineups.List.Height >= cap) ShowLineupBar(true);
            else if (pass < 3) Lineups.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => GrowLineups(pass + 1)));
        }

        void ToggleSection(string id)
        {
            if (!_collapsed.Remove(id)) _collapsed.Add(id);
            RefreshRight();
        }

        /// <summary>目标阵容里还没换上的人：有培养目标就看练没练成。</summary>
        static string PendingText(Store st, Officer o)
        {
            var g = st.GoalOf(o);
            return g == null || !g.Reachable ? "待替换" : g.Ok ? "已练成，可编入当前" : $"{st.S.SkillName(g.Skill)} 差 {g.Points} 点";
        }

        /// <summary>移除标记。下表只列已标记的，取消后那行就没了：改选下一个，可以接着点。</summary>
        public void Unmark(Row r)
        {
            if (!(r?.Tag is Officer o) || !St.Marked.Contains(o.Idx)) return;
            var l = Pool.Shown.Where(x => !x.IsSection).ToList(); int at = l.FindIndex(x => ReferenceEquals(x.Tag, o));
            if (at >= 0) _selIdx = ((at + 1 < l.Count ? l[at + 1] : at > 0 ? l[at - 1] : null)?.Tag as Officer)?.Idx;
            Shell.ToggleMark(o);
            if (at >= 0 && _selIdx is int next) Pool.Select("p" + next, scroll: false);
        }

        void Picked(Table other, Row r)
        {
            if (!(r?.Tag is Officer o)) return;
            if (other.Selected != null) other.List.SelectedItem = null;
            _selIdx = o.Idx;
            Panel.Show(o); CanUnmark();
        }

        void ShowTeamSkills()
        {
            var dlg = new TeamSkillsDialog(Shell.Window, St, St.ActiveSquad);
            dlg.ShowDialog();
            if (dlg.OpenSkill.HasValue) Shell.ShowSkill(dlg.OpenSkill.Value);
        }

        // ========================= 编辑 =========================
        static string Prefix(string dest) => dest == "target" ? "t" : dest == "bench" ? "b" : "c";
        static string SecOf(string dest) => dest == "target" ? SecTgt : dest == "bench" ? SecBench : SecCur;

        /// <summary>行内「当前 / 目标 / 候补」：没在那段 = 加入；已经在（按钮亮着）= 从那段移出。</summary>
        public void ClickLineup(Row r, string dest)
        {
            if (!(r?.Tag is Officer o)) return;
            var s = St.ActiveSquad;
            _selIdx = o.Idx;
            if (s.Lineup(dest).Contains(o.Idx)) { Acts.Leave(Shell, s, dest, o); return; }
            JoinTo(dest, o);
        }
        /// <summary>编入选中的配队的某一段，并在上表里选中他。</summary>
        void JoinTo(string dest, Officer o)
        {
            _selIdx = o.Idx; _collapsed.Remove(SecOf(dest));
            if (Acts.Join(Shell, St.ActiveSquad, dest, o)) Lineups.Reveal(Prefix(dest) + o.Idx);
        }

        void Changed(string msg) { St.TeamDirty = true; Acts.Commit(Shell, msg); }

        void Add()
        {
            var s = Squad.New(St.NewSquadId(), "配队 " + (St.Squads.Count + 1));
            St.Squads.Add(s);
            St.ActiveSquadId = s.Id;
            _selIdx = null;
            Changed($"新建了「{s.Name}」");
            SquadTable.Reveal(s.Id);
        }

        void Del()
        {
            if (St.Squads.Count <= 1) { Shell.Status("至少保留一个配队"); return; }
            var s = St.ActiveSquad;
            int i = St.Squads.IndexOf(s);
            bool deployed = St.SquadCastle(s) != null;
            St.DeleteSquad(s);
            St.ActiveSquadId = St.Squads[Math.Max(0, i - 1)].Id;
            _selIdx = null;
            Changed($"已删除配队「{s.Name}」" + (deployed ? "，并从部署里撤下" : ""));
        }

        void Move(int delta)
        {
            var s = St.ActiveSquad;
            int i = St.Squads.IndexOf(s), j = i + delta;
            if (j < 0 || j >= St.Squads.Count) return;
            St.Squads[i] = St.Squads[j]; St.Squads[j] = s;
            Changed(null);
            SquadTable.Reveal(s.Id, focus: true);
        }

        void Rename(Squad s)
        {
            if (s == null) return;
            var dlg = new RenameDialog(Shell.Window, s.Name);
            if (dlg.ShowDialog() == true && dlg.Value.Length > 0 && dlg.Value != s.Name)
            {
                var was = s.Name; s.Name = dlg.Value;
                Changed($"「{was}」改名为「{s.Name}」");
            }
        }
    }

    /// <summary>配队专长：当前阵容 / 目标阵容两组的专长并排对比（「练成」= 已练成人数 / 成长类型带这个专长的人数）。</summary>
    public sealed class TeamSkillsDialog : DarkDialog
    {
        public int? OpenSkill;

        public TeamSkillsDialog(Window owner, Store st, Squad s) : base(owner, "配队专长 · " + s.Name, "关闭")
        {
            CancelBtn.Visibility = Visibility.Collapsed;
            CancelBtn.IsCancel = false;
            OkBtn.IsCancel = true;
            bool hasTarget = s.Target.Count > 0;
            var cur = st.SkillCounts(s.Current).Select(x => x.sid).ToList();
            var tgt = st.SkillCounts(s.Target).Select(x => x.sid).ToList();
            Body.Children.Add(Label(hasTarget
                ? $"当前 {cur.Count} 种 · 目标 {tgt.Count} 种　　金色「待新增」= 换为目标阵容后新增，红色「失去」= 更换后失去 · 双击查看专长详情"
                : $"当前 {cur.Count} 种 · 未设定目标阵容（在配队页将武将编入「目标」即可对比）"));

            Table Make(string title, List<int> members, List<int> mineSids, List<int> otherSids, string diffText)
            {
                var t = new Table(new List<Col>
                {
                    new Col("name", "专长", 104, CellKind.Name, TextAlignment.Left),
                    new Col("have", "练成", 64, CellKind.Need) { SortKey = x => (object)(long)(NeedConv.Frac(x) * 1000) },
                    new Col("rank", "等级", 56, CellKind.Rank) { SortKey = x => (object)(long)(4 - RankConv.Tone(x)) },
                    new Col("diff", "变化", 72, CellKind.Status),
                    new Col("eff", "效果", 220, CellKind.Cond, TextAlignment.Left) { Fill = true },
                }) { EmptyText = title + "尚无武将" };
                t.SetRows(mineSids.Select(sid =>
                {
                    st.S.SkillById.TryGetValue(sid, out var sk);
                    int have = 0, carry = 0;
                    foreach (var i in members)
                    {
                        if (!st.ByIdx.TryGetValue(i, out var o) || !st.S.GrowthById.TryGetValue(o.Growth, out var g)) continue;
                        var hit = g.Skills.Where(x => x.skill == sid).ToList();
                        if (hit.Count == 0) continue;
                        carry++;
                        if (StaticData.Progress(o, hit[0].val).ok) have++;
                    }
                    bool changed = hasTarget && !otherSids.Contains(sid);
                    return new Row
                    {
                        Id = "s" + sid, Tag = sid,
                        T = new[] { st.S.SkillName(sid), $"{have}/{carry}", sk?.Rank ?? "", changed ? diffText : "", sk?.EffectCell ?? "" },
                    };
                }).OrderBy(r => r.T[3] == "" ? 1 : 0).ThenBy(r => 4 - RankConv.Tone(r.T[2])));
                t.List.Height = 36 + 32 * Math.Min(14, Math.Max(3, mineSids.Count)) + 14;
                t.Width = 540;
                t.Activated += r => { OpenSkill = (int)r.Tag; Finish(true); };
                return t;
            }

            var grid = Kit.Cols(Kit.Auto, Kit.Px(16), Kit.Auto);
            var left = new StackPanel();
            left.Children.Add(Label($"当前阵容（{s.Current.Count} 人）", true));
            left.Children.Add(Make("当前阵容", s.Current, cur, tgt, "失去"));
            var right = new StackPanel();
            right.Children.Add(Label($"目标阵容（{s.Target.Count} 人）", true));
            right.Children.Add(Make("目标阵容", s.Target, tgt, cur, "待新增"));
            grid.Children.Add(left.At(0, 0));
            grid.Children.Add(right.At(0, 2));
            Body.Children.Add(grid);
        }
    }
}
