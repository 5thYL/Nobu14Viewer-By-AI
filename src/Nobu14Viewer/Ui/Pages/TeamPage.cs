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
    /// 配队页（以武将数据为主）：左 配队列表 · 右 一张武将表。
    /// 右边上半是本队的「当前 / 目标 / 候补」三段（可折叠，固定在上方），下半是其余已标记武将（加入来源），
    /// 两张表同一套列（武将页那套，去掉势力 / 标记，加「配队 / 状态」），列宽、排序、筛选联动：点上面的表头两张一起排。
    /// 专长不常驻：选中一个人，底栏列出他的专长；「配队专长」弹窗并排对比当前 / 目标两组。
    /// </summary>
    public sealed class TeamPage : PageBase
    {
        readonly Grid _root = Kit.Cols(Kit.Px(252), Kit.Px(14), Kit.Star);
        public readonly Table SquadTable;
        /// <summary>本队三段（当前 / 目标 / 候补）。</summary>
        public readonly Table Lineups;
        /// <summary>其余已标记武将（双击加入「加入到」选的那段）。</summary>
        public readonly Table Pool;
        readonly int _luIdx;
        readonly TextBlock _squadCount = Kit.Txt("", 13, "Gold"), _poolCount = Kit.Txt("", 13, "Gold");
        readonly TextBlock _title = Kit.Txt("", 19, "Gold", true, true);
        readonly Border _where = Kit.Pill(""), _dirty = Kit.DirtyPill();
        /// <summary>拖动换配队时右侧每帧刷新一次（按最新的配队），见 PageKit.FrameRefresh。</summary>
        readonly PageKit.FrameRefresh _frame;
        /// <summary>拖动换配队期间缓存的已标记武将行（键 = 武将序号），松手 / 任何别的刷新即作废。</summary>
        Dictionary<int, Row> _poolRows;
        readonly Button _toCur, _toTgt, _toBench;
        readonly Grid _right;
        readonly WrapPanel _skillStrip = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        readonly HashSet<string> _collapsed = new HashSet<string>();
        string _dest = "bench";   // 默认进候补：目标 / 当前由你自己挑
        int? _selIdx;
        Recon _r = new Recon();
        bool _ready;   // 第一次 Render 之前 Store 还没数据，不画

        const string SecCur = "sc", SecTgt = "st", SecBench = "sb";

        public TeamPage(IShell shell) : base(shell)
        {
            // ---- 左：配队列表 ----
            var left = Kit.Rows(Kit.Auto, Kit.Star, Kit.Auto);
            left.Children.Add(PlanKit.Head(Kit.Row(8, Kit.H3("配队"), _squadCount),
                Kit.Row(6, Kit.IconBtn("－", Del, "删除当前配队"), Kit.IconBtn("＋", Add, "新建配队"))).At(0));
            SquadTable = new Table(new List<Col>
            {
                new Col("name", "配队", 78, CellKind.Name, TextAlignment.Left) { Sortable = false, Filterable = false, Fill = true },   // 4 字
                new Col("castle", "部署于", 90, CellKind.Text, TextAlignment.Left) { Sortable = false, Filterable = false },   // 5 字
                new Col("status", "状态", 76, CellKind.Status) { Sortable = false, Filterable = false },
            }) { DragSelect = true };
            _frame = new PageKit.FrameRefresh(RefreshRight);
            SquadTable.SelectionChanged += r =>
            {
                if (r == null || r.Id == St.ActiveSquadId) return;
                St.ActiveSquadId = r.Id;
                if (SquadTable.Dragging) _frame.Request();
                else RefreshRight();
            };
            SquadTable.DragEnded += () => _frame.Now();
            SquadTable.Activated += r => Rename(St.SquadById(r.Id));
            SquadTable.Status += Shell.Status;
            SquadTable.List.KeyDown += (s, e) => { if (e.Key == Key.F2) { Rename(St.ActiveSquad); e.Handled = true; } };
            var order = Kit.Row(6, Kit.IconBtn("↑", () => Move(-1), "上移当前配队"), Kit.IconBtn("↓", () => Move(1), "下移当前配队"),
                Kit.Txt("双击名称或 F2 改名", 12, "Muted").Margin(8, 0, 0, 0));
            order.Margin = new Thickness(0, 8, 0, 0);
            left.Children.Add(SquadTable.At(1));
            left.Children.Add(order.At(2));

            // ---- 右：工具条 · 本队三段 · 已标记武将 · 底栏（选中人的专长 + 保存） ----
            _right = Kit.Rows(Kit.Auto, Kit.Auto, Kit.Auto, Kit.Star, Kit.Auto);
            var head = Kit.Cols(Kit.Auto, Kit.Star, Kit.Auto);
            var title = Kit.Row(10, _title, _where, _dirty);
            title.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(title.At(0, 0));
            _toCur = PlanKit.Small("当前", () => SetDest("current"), "双击下方已标记武将时加入当前阵容");
            _toTgt = PlanKit.Small("目标", () => SetDest("target"), "双击下方已标记武将时加入目标阵容");
            _toBench = PlanKit.Small("候补", () => SetDest("bench"), "双击下方已标记武将时加入候补");
            var tools = Kit.Row(4,
                Kit.Txt("双击加入到", 12.5, "Muted").Margin(0, 0, 2, 0), _toCur, _toTgt, _toBench,
                PlanKit.Small("配队专长", ShowTeamSkills, "并排对比当前 / 目标两组的专长：目标新增的、换后失去的").Margin(14, 0, 0, 0));
            tools.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(tools.At(0, 2));
            head.Margin = new Thickness(0, 0, 0, 10);
            head.MinHeight = 32;
            _right.Children.Add(head.At(0));

            var cols = TeamCols(St);
            _luIdx = cols.FindIndex(c => c.Key == "lu");
            Lineups = new Table(cols) { EmptyText = "本队还没有人：在下面已标记武将的行内点「当前 / 目标 / 候补」，或双击加入" };
            Lineups.List.VerticalAlignment = VerticalAlignment.Top;
            Lineups.VerticalAlignment = VerticalAlignment.Top;
            Lineups.SectionClicked += r => ToggleSection(r.Id);
            Lineups.Activated += r => Remove(LineupOfRow(r), r);
            Lineups.LineupClicked += ClickLineup;
            Lineups.EnterPressed += r => { if (r.Tag is Officer o) Shell.ShowOfficer(o); };
            Lineups.SelectionChanged += r => Picked(Lineups, Pool, r);
            Lineups.Applied += FitLineups;
            Lineups.Status += Shell.Status;
            _right.Children.Add(Lineups.At(1));

            var poolHead = Kit.Row(8, Kit.H3("已标记武将"), _poolCount, Kit.Txt("不在本队的 · 变暗沉底 = 已在当前 / 候补（加入目标时看目标 / 候补）· 绿色 = 培养目标已练成", 12, "Muted"));
            poolHead.Margin = new Thickness(2, 12, 0, 6);
            _right.Children.Add(poolHead.At(2));
            Pool = new Table(TeamCols(St)) { KeepScroll = true, EmptyText = "还没有标记武将\n在武将列表点「标记」" };
            Pool.HeaderHidden = true;
            Pool.Follow(Lineups);
            Pool.GroupKey = r => r.Style != null && r.Style.StartsWith("dim") ? 1 : 0;
            Pool.Activated += r => { if (r.Tag is Officer o) AddTo(_dest, o.Idx, reveal: true); };
            Pool.LineupClicked += ClickLineup;
            Pool.EnterPressed += r => { if (r.Tag is Officer o) Shell.ShowOfficer(o); };
            Pool.SelectionChanged += r => Picked(Pool, Lineups, r);
            Pool.Status += Shell.Status;
            _right.Children.Add(Pool.At(3));

            // 底栏：左 选中人的专长（不常驻专长表，省高度），右 重置 / 保存
            var foot = Kit.Cols(Kit.Star, Kit.Auto, Kit.Auto);
            foot.Margin = new Thickness(0, 10, 0, 0);
            _skillStrip.MaxHeight = 58;
            foot.Children.Add(_skillStrip.At(0, 0));
            var bReset = Kit.Btn("重置", Reset, null, "放弃未保存的修改，读回上次保存的内容");
            var bSave = Kit.Btn("保存", Save, "Btn.Primary", "写入 nobu14viewer_userdata.json（Ctrl+S）· 配队只写本地存档，不改游戏");
            bSave.MinWidth = 88; bReset.MinWidth = 76; bReset.Margin = new Thickness(12, 0, 8, 0);
            bReset.VerticalAlignment = bSave.VerticalAlignment = VerticalAlignment.Bottom;
            foot.Children.Add(bReset.At(0, 1));
            foot.Children.Add(bSave.At(0, 2));
            _right.Children.Add(foot.At(4));
            _right.SizeChanged += (s, e) => FitLineups();

            _root.Children.Add(left.At(0, 0));
            _root.Children.Add(_right.At(0, 2));
            SetDest("bench");
        }

        public override FrameworkElement View => _root;
        public override string Hint => "行内「当前 / 目标 / 候补」直接放人（亮的再点 = 移出）· 双击已标记武将加入（右上选加入到哪）· 双击本队成员移出 · 点段标题折叠 · Ctrl+S 保存";
        public override IEnumerable<Table> Tables { get { yield return Lineups; yield return Pool; } }
        public override void FocusMain() => SquadTable.FocusSelectedOrList();

        public override void Render(PageState s) => RefreshAll();

        // ========================= 列 / 行 =========================
        /// <summary>武将页那套列，去掉「势力」（都是本家）和「标记」，加「配队 / 状态」；宽度收紧一点，配队页右边只有 ~1150 px。</summary>
        static List<Col> TeamCols(Store st)
        {
            var l = Rows.OfficerCols(st).Where(c => c.Key != "corps").ToList();
            foreach (var c in l)
                switch (c.Key)
                {
                    case "name": c.Width = 104; c.Kind = CellKind.Trainee; break;   // 名字下面一条培养进度
                    case "lead": case "valor": case "intel": case "politics": c.Width = 68; break;
                    case "growth": c.Width = 120; break;
                    case "tactic": c.Width = 92; break;
                    case "service": c.Width = 60; break;
                    case "castle": c.Width = 96; c.Fill = false; break;   // 城名最长 5 字
                    case "action": c.Width = 108; break;
                }
            l.Add(new Col("plan", "配队 / 状态", 130, CellKind.Muted, TextAlignment.Left) { Fill = true });
            // 行内「当前 / 目标 / 候补」放在最后（操作列）
            l.Add(new Col("lu", "操作", 134, CellKind.Lineup) { Sortable = false, Filterable = false });
            return l;
        }

        Row OfficerRow(Officer o, string id, string plan, string style)
        {
            var r = Rows.Officer(St, o, id, false);
            var t = r.T.ToList();
            t.RemoveAt(8);              // 势力（OfficerCells 第 9 格）
            t.Add(plan ?? "");
            t.Insert(_luIdx, "");       // 行内三段按钮那一格没有文字
            var s = St.ActiveSquad;
            bool c = s.Current.Contains(o.Idx), tg = s.Target.Contains(o.Idx), b = s.Bench.Contains(o.Idx);
            r.Role = b ? "lu-b" : c && tg ? "lu-ct" : c ? "lu-c" : tg ? "lu-t" : null;
            r.T = t.ToArray();
            r.G = Rows.Grows(o, t.Count, 1);
            r.Style = style;
            Train(St, r, o);
            return r;
        }

        /// <summary>已标记武将的行样式：dim = 已占用（随「加入到」变，见 Store.TeamStrike），done = 培养目标已练成，可叠加。</summary>
        public static string PoolStyle(bool used, bool trained) => used ? (trained ? "dim-done" : "dim") : (trained ? "done" : null);

        // ========================= 刷新 =========================
        public void RefreshAll()
        {
            _ready = true;
            _poolRows = null;   // 数据变了（读档 / 实时刷新 / 标记）：拖动中的行缓存作废
            _r = St.Reconcile();
            RefreshSquads();
            RefreshRight();
        }

        void RefreshSquads()
        {
            SquadTable.SetRows(St.Squads.Select(s =>
            {
                var ci = St.SquadCastle(s);
                return new Row { Id = s.Id, Tag = s, T = new[] { s.Name, ci.HasValue ? St.CastleByIdx(ci.Value)?.Name ?? "城#" + ci : "—", PlanKit.SquadStatus(St, s, _r) } };
            }));
            SquadTable.Select(St.ActiveSquad.Id);
            _squadCount.Text = St.Squads.Count + " 队";
        }

        /// <summary>标记变了（武将页点了标记 / 剔除）：只重画右边。</summary>
        public void RefreshMarks() => RefreshAll();   // 只在数据读完后才会有人点标记

        /// <summary>右上角标题和「部署于」。</summary>
        void RefreshHead()
        {
            var s = St.ActiveSquad;
            _title.Text = s.Name;
            var ci = St.SquadCastle(s);
            ((TextBlock)_where.Child).Text = ci.HasValue ? "部署于 " + (St.CastleByIdx(ci.Value)?.Name ?? "城#" + ci) : "未部署（在「部署」页挂到城上）";
        }

        public void RefreshRight()
        {
            _frame?.Cancel();
            RefreshHead();
            var s = St.ActiveSquad;
            var ci = St.SquadCastle(s);
            SyncDirty();

            string Deploy(int i) => ci == null ? "未部署" : _r.Planned.TryGetValue(i, out var it) ? it.StatusText : "";
            string Trained(Officer o) => St.GoalOf(o)?.Ok == true ? "done" : null;
            var rows = new List<Row>();
            void Sec(string id, string title, List<int> members, string prefix, Func<int, string> status)
            {
                if (members.Count == 0) return;   // 空段连标题都不显示：放人用行内按钮或双击下面的已标记武将
                bool shut = _collapsed.Contains(id);
                rows.Add(Row.Sec(id, (shut ? "▸ " : "▾ ") + title));
                if (shut) return;
                foreach (var i in members)
                    if (St.ByIdx.TryGetValue(i, out var o)) rows.Add(OfficerRow(o, prefix + i, status(i), Trained(o)));
            }
            // 目标里已经在当前的人合并进当前段（不重复列一行），当前段标题注明合并了几个；目标全在当前时目标段连标题都不出
            var tgtLeft = s.Target.Where(i => !s.Current.Contains(i)).ToList();
            int tgtIn = s.Target.Count - tgtLeft.Count;
            Sec(SecCur, $"当前阵容　{s.Current.Count}　·　现在实际出征" + (s.Current.Count == 0 ? "　·　空" : "") + (tgtIn > 0 ? $"　·　已合并目标 {tgtIn} 人" : ""),
                s.Current, "c", Deploy);
            Sec(SecTgt, $"目标阵容　{s.Target.Count}" + (tgtIn > 0 ? $"　·　{tgtIn} 人已并入当前" : "")
                + "　·　最优组合，只是规划（不进部署 / 调度）", tgtLeft, "t", i => PendingText(St, St.ByIdx[i]));
            Sec(SecBench, $"候补　{s.Bench.Count}" + (ci.HasValue ? "　·　随配队部署" : "") + (s.Bench.Count == 0 ? "　·　空" : ""), s.Bench, "b",
                i => ci == null ? "" : Deploy(i));
            Lineups.SetRows(rows);

            var mine = new HashSet<int>(s.All());
            // 已标记武将的行和选中哪个配队无关（不在本队的人，行内三段按钮都不亮），拖动换配队期间只建一次，之后每帧只是挑人
            if (!SquadTable.Dragging) _poolRows = null;
            else if (_poolRows == null) _poolRows = new Dictionary<int, Row>();
            HashSet<int> used = null;
            Row PoolRow(Officer o)
            {
                if (_poolRows != null && _poolRows.TryGetValue(o.Idx, out var hit)) return hit.Copy();   // 表格会借用行对象，缓存里留原件
                used = used ?? St.TeamStrike(_dest);
                var r = OfficerRow(o, "p" + o.Idx, St.PlanText(o), PoolStyle(used.Contains(o.Idx), St.GoalOf(o)?.Ok == true));
                if (_poolRows != null) { _poolRows[o.Idx] = r; return r.Copy(); }
                return r;
            }
            var pool = new List<Row>();
            foreach (var i in St.Marked.OrderBy(i => i))
                if (!mine.Contains(i) && St.ByIdx.TryGetValue(i, out var po)) pool.Add(PoolRow(po));
            Pool.EmptyText = St.Marked.Count == 0 ? "还没有标记武将\n在武将列表点「标记」" : "已标记的武将都在这个配队里了";
            Pool.SetRows(pool);
            _poolCount.Text = pool.Count + " 人";
            ShowSkills(_selIdx.HasValue && St.ByIdx.TryGetValue(_selIdx.Value, out var so) ? so : null);
            FitLineups();
        }

        /// <summary>名字下面的培养进度细条 + 悬停说明（配队 / 部署共用）。没有目标 = 不画。</summary>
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
        /// 上面那张表按内容定高（最多占右边约一半，多了才表内滚），下面的已标记武将拿剩下的高度。
        /// 没撑到上限之前不出滚动条：先按 32 px 一行估，排版后如果还有没露全的行（表头 / 边框比估的高几像素），按差额补高。
        /// </summary>
        void FitLineups()
        {
            if (Lineups == null) return;
            double want = 36 + 32 * Math.Max(1, Lineups.Shown.Count) + 4, cap = LineupCap(want);
            Lineups.List.Height = Math.Min(want, cap);
            ShowLineupBar(want >= cap);
            if (want < cap) Lineups.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => GrowLineups(0)));
        }

        double LineupCap(double want) => _right.ActualHeight > 0 ? Math.Max(36 + 32 * 5, (_right.ActualHeight - 120) * 0.55) : want;

        void ShowLineupBar(bool on)
        {
            if (Lineups.Scroller is ScrollViewer sv) sv.VerticalScrollBarVisibility = on ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
        }

        /// <summary>按像素滚动：ScrollableHeight 就是还差的像素。补到能全露出为止；到了上限才让滚动条出来。</summary>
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

        public void SyncDirty() => _dirty.Visibility = St.TeamDirty ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>目标阵容里还没换上的人：有培养目标就看练没练成。</summary>
        static string PendingText(Store st, Officer o)
        {
            var g = st.GoalOf(o);
            return g == null || !g.Reachable ? "待替换" : g.Ok ? "练成可换" : $"差 {g.Points} 点";
        }

        // ========================= 选中 → 专长底栏 =========================
        void Picked(Table t, Table other, Row r)
        {
            if (r?.Tag is Officer o)
            {
                if (other.Selected != null) other.List.SelectedItem = null;
                _selIdx = o.Idx;
                ShowSkills(o);
            }
            else if (other.Selected == null) { _selIdx = null; ShowSkills(null); }
        }


        void ShowSkills(Officer o)
        {
            _skillStrip.Children.Clear();
            if (o == null || !St.S.GrowthById.TryGetValue(o.Growth, out var g))
            {
                _skillStrip.Children.Add(Kit.Txt("选中一名武将，这里列出他的专长 · 「配队专长」对比当前 / 目标两组", 12.5, "Muted"));
                return;
            }
            var head = Kit.Row(6, Kit.Txt(o.Name, 13.5, "Gold", true), Kit.Txt(o.GrowthName, 12.5, "Muted"));
            head.Margin = new Thickness(0, 0, 10, 4);
            head.VerticalAlignment = VerticalAlignment.Center;
            _skillStrip.Children.Add(head);
            int goal = St.GoalOf(o)?.Skill ?? -1;
            var seen = new HashSet<int>();
            foreach (var (sid, val) in g.Skills)
            {
                if (!seen.Add(sid)) continue;
                St.S.SkillById.TryGetValue(sid, out var sk);
                var (ok, pts, exp) = StaticData.Progress(o, val);
                var name = St.S.SkillName(sid);
                var chip = new Border
                {
                    CornerRadius = new CornerRadius(5), Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(0, 0, 6, 4),
                    Background = Kit.B("Bg3"), BorderBrush = Kit.B(sid == goal ? "Gold" : "Line"), BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    Child = Kit.Txt(ok ? "✓ " + name : name + "　差 " + pts, 12.5, ok ? "Live" : "Muted"),
                    ToolTip = $"{name}（{sk?.Rank}）" + (sid == goal ? "　◎ 培养目标" : "") + $"\n条件：{St.S.ConditionOf(val)}" +
                              (ok ? "\n已练成" : $"\n还差 {pts} 点 / {exp} 经验") +
                              (string.IsNullOrEmpty(sk?.Effect) ? "" : "\n效果：" + sk.Effect) + (StaticData.TriggerLine(sk) is var tl && tl.Length > 0 ? "\n" + tl : "") + (string.IsNullOrEmpty(sk?.Desc) ? "" : "\n" + sk.Desc) +
                              "\n点一下看专长详情",
                };
                int id = sid;
                chip.MouseLeftButtonUp += (s, e) => Shell.ShowSkill(id);
                _skillStrip.Children.Add(chip);
            }
        }

        void ShowTeamSkills()
        {
            var s = St.ActiveSquad;
            var dlg = new TeamSkillsDialog(Shell.Window, St, s);
            dlg.ShowDialog();
            if (dlg.OpenSkill.HasValue) Shell.ShowSkill(dlg.OpenSkill.Value);
        }

        // ========================= 编辑 =========================
        void SetDest(string d)
        {
            _dest = d;
            PlanKit.Look(_toCur, d == "current");
            PlanKit.Look(_toTgt, d == "target");
            PlanKit.Look(_toBench, d == "bench");
            if (_ready) RefreshRight();   // 变暗随去向变：加入当前看当前 / 候补，加入目标看目标 / 候补（Store.TeamStrike）
        }

        void Changed()
        {
            St.TeamDirty = true;
            Shell.PlanChanged();
            RefreshAll();
        }

        static string LineupOfRow(Row r) => r.Id.StartsWith("t") ? "target" : r.Id.StartsWith("b") ? "bench" : "current";
        static string Prefix(string dest) => dest == "target" ? "t" : dest == "bench" ? "b" : "c";
        static string SecOf(string dest) => dest == "target" ? SecTgt : dest == "bench" ? SecBench : SecCur;

        /// <summary>
        /// 加入某阵容。候补与两套阵容互斥：进阵容就离开候补，进候补就离开两套阵容。
        /// 校验（Store.CheckJoin）：一个人只能在一个当前里；在当前里就不能是散将。
        /// </summary>
        bool AddTo(string dest, int idx, bool reveal = false)
        {
            var s = St.ActiveSquad;
            if (!St.ByIdx.TryGetValue(idx, out var o)) return false;
            var l = s.Lineup(dest);
            if (l.Contains(idx)) { Shell.Status($"{o.Name} 已在{Squad.LineupText(dest)}"); return false; }
            var why = St.CheckJoin(s, dest, idx);
            if (why != null) { Shell.Status($"不能把 {o.Name} 加入{Squad.LineupText(dest)}：{why}"); return false; }
            if (dest == "bench") { s.Current.Remove(idx); s.Target.Remove(idx); }
            else s.Bench.Remove(idx);
            l.Add(idx);
            _collapsed.Remove(SecOf(dest));
            Changed();
            if (reveal) Lineups.Reveal(Prefix(dest) + idx);
            Shell.Status($"已把 {o.Name} 加入{s.Name}的{Squad.LineupText(dest)}");
            return true;
        }

        /// <summary>行内「当前 / 目标 / 候补」：没在那段 = 加入；已经在（按钮亮着）= 从那段移出。</summary>
        public void ClickLineup(Row r, string dest)
        {
            if (!(r?.Tag is Officer o)) return;
            var s = St.ActiveSquad;
            if (s.Lineup(dest).Remove(o.Idx))
            {
                Changed();
                Shell.Status($"已从{Squad.LineupText(dest)}移出 {o.Name}");
                return;
            }
            AddTo(dest, o.Idx, reveal: true);
        }

        void Remove(string from, Row r)
        {
            if (!(r.Tag is Officer o)) return;
            var s = St.ActiveSquad;
            if (s.Lineup(from).Remove(o.Idx))
            {
                Changed();
                Shell.Status($"已从{Squad.LineupText(from)}移出 {o.Name}");
            }
        }

        void Add()
        {
            var s = Squad.New(St.NewSquadId(), "配队 " + (St.Squads.Count + 1));
            St.Squads.Add(s);
            St.ActiveSquadId = s.Id;
            Changed();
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
            Changed();
            Shell.Status($"已删除配队「{s.Name}」" + (deployed ? "，并从部署计划里撤下（两边都要保存）" : ""));
        }

        void Move(int delta)
        {
            var s = St.ActiveSquad;
            int i = St.Squads.IndexOf(s), j = i + delta;
            if (j < 0 || j >= St.Squads.Count) return;
            St.Squads[i] = St.Squads[j]; St.Squads[j] = s;
            Changed();
            SquadTable.Reveal(s.Id, focus: true);
        }

        void Rename(Squad s)
        {
            if (s == null) return;
            var dlg = new RenameDialog(Shell.Window, s.Name);
            if (dlg.ShowDialog() == true && dlg.Value.Length > 0 && dlg.Value != s.Name)
            {
                s.Name = dlg.Value;
                Changed();
            }
        }

        public void Save()
        {
            bool ok = St.PersistSquads();
            Shell.DirtyChanged();
            Shell.Status(ok ? "配队已保存到 " + System.IO.Path.GetFileName(UserData.DataPath) : "保存失败：无法写入 " + UserData.DataPath);
        }

        void Reset()
        {
            St.ResetSquadsFromDisk();
            Shell.MarksChanged();
            Shell.PlanChanged();
            RefreshAll();
            Shell.Status("已重置为文件内容");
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
                ? $"当前 {cur.Count} 种 · 目标 {tgt.Count} 种　　金色「待新增」= 换成目标后新增，红色「失去」= 换后会失去 · 双击看专长详情"
                : $"当前 {cur.Count} 种 · 还没设目标阵容（在配队页把人加进「目标」就能对比）"));

            Table Make(string title, List<int> members, List<int> mineSids, List<int> otherSids, string diffText)
            {
                var t = new Table(new List<Col>
                {
                    new Col("name", "专长", 104, CellKind.Name, TextAlignment.Left),
                    new Col("have", "练成", 64, CellKind.Need) { SortKey = x => (object)(long)(NeedConv.Frac(x) * 1000) },
                    new Col("rank", "等级", 56, CellKind.Rank) { SortKey = x => (object)(long)(4 - RankConv.Tone(x)) },
                    new Col("diff", "变化", 72, CellKind.Status),
                    new Col("eff", "效果", 220, CellKind.Cond, TextAlignment.Left) { Fill = true },
                }) { EmptyText = title + "还没有人" };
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
