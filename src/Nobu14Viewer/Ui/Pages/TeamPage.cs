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
    // ============================== 配队 ==============================
    /// <summary>配队页：左 配队列表 · 中 候补 + 已标记（加入来源）· 右 当前阵容 / 目标阵容 + 专长对比。</summary>
    public sealed class TeamPage : PageBase
    {
        readonly Grid _root = Kit.Cols(Kit.Px(252), Kit.Px(14), Kit.Px(180), Kit.Px(14), Kit.Star);
        public readonly Table SquadTable;
        readonly TextBlock _squadCount = Kit.Txt("", 13, "Gold");
        public readonly MarkedPanel MarkPanel;
        readonly Table _bench, _cur, _tgt, _skills;
        readonly TextBlock _benchCount = Kit.Txt("", 13, "Gold"), _curCount = Kit.Txt("", 13, "Gold"), _tgtCount = Kit.Txt("", 13, "Gold"), _skillCount = Kit.Txt("", 13, "Gold");
        readonly TextBlock _title = Kit.Txt("", 19, "Gold", true, true);
        readonly Border _where = Kit.Pill(""), _dirty = Kit.DirtyPill();
        readonly Button _toCur, _toTgt, _toBench;
        string _dest = "bench";   // 默认进候补：目标 / 当前由你自己挑
        Recon _r = new Recon();

        public TeamPage(IShell shell) : base(shell)
        {
            // ---- 左：配队列表 ----
            var left = Kit.Rows(Kit.Auto, Kit.Star, Kit.Auto);
            left.Children.Add(PlanKit.Head(Kit.Row(8, Kit.H3("配队"), _squadCount),
                Kit.Row(6, Kit.IconBtn("－", Del, "删除当前配队"), Kit.IconBtn("＋", Add, "新建配队"))).At(0));
            SquadTable = new Table(new List<Col>
            {
                new Col("name", "配队", 90, CellKind.Name, TextAlignment.Left) { Sortable = false, Filterable = false, Fill = true },
                new Col("castle", "部署于", 78, CellKind.Text, TextAlignment.Left) { Sortable = false, Filterable = false },
                new Col("status", "状态", 76, CellKind.Status) { Sortable = false, Filterable = false },
            }) { DragSelect = true };
            SquadTable.SelectionChanged += r =>
            {
                if (r == null || r.Id == St.ActiveSquadId) return;
                St.ActiveSquadId = r.Id;
                RefreshRight();
            };
            SquadTable.Activated += r => Rename(St.SquadById(r.Id));
            SquadTable.Status += Shell.Status;
            SquadTable.List.KeyDown += (s, e) => { if (e.Key == Key.F2) { Rename(St.ActiveSquad); e.Handled = true; } };
            var order = Kit.Row(6, Kit.IconBtn("↑", () => Move(-1), "上移当前配队"), Kit.IconBtn("↓", () => Move(1), "下移当前配队"),
                Kit.Txt("双击名称或 F2 改名", 12, "Muted").Margin(8, 0, 0, 0));
            order.Margin = new Thickness(0, 8, 0, 0);
            left.Children.Add(SquadTable.At(1));
            left.Children.Add(order.At(2));

            // ---- 中：候补 + 已标记 ----
            var mid = Kit.Rows(Kit.Auto, Kit.Auto, Kit.Auto, Kit.Star);
            mid.Children.Add(PlanKit.Head(Kit.Row(8, Kit.H3("候补"), _benchCount),
                Kit.Row(4, PlanKit.Small("→当前", () => Transfer(_bench, "current"), "把选中的候补放进当前阵容"),
                           PlanKit.Small("→目标", () => Transfer(_bench, "target"), "把选中的候补放进目标阵容"))).At(0));
            _benchCount.ToolTip = "候补人数";   // 中间列窄（180），数字后不带「人」，给右边两个按钮让位
            _bench = new Table(new List<Col> { new Col("name", "武将", 150, CellKind.Text, TextAlignment.Left) { Fill = true } })
            { MaxRows = 5, EmptyText = "备选 / 轮换的人" };
            _bench.Activated += r => Remove("bench", r);
            _bench.EnterPressed += r => { if (r.Tag is Officer o) Shell.ShowOfficer(o); };
            _bench.Status += Shell.Status;
            mid.Children.Add(_bench.At(1));
            _toCur = PlanKit.Small("当前", () => SetDest("current"), "双击「已标记武将」时加入当前阵容");
            _toTgt = PlanKit.Small("目标", () => SetDest("target"), "双击「已标记武将」时加入目标阵容");
            _toBench = PlanKit.Small("候补", () => SetDest("bench"), "双击「已标记武将」时加入候补");
            var dest = Kit.Row(4, Kit.Txt("加入到", 12.5, "Muted"), _toCur.Margin(6, 0, 0, 0), _toTgt, _toBench);
            dest.Margin = new Thickness(0, 16, 0, 10);
            mid.Children.Add(dest.At(2));
            MarkPanel = new MarkedPanel(shell, () => St.TeamStrike(_dest), idx => AddTo(_dest, idx, reveal: true), null, null);
            mid.Children.Add(MarkPanel.View.At(3));
            SetDest("bench");

            // ---- 右：两套阵容 + 专长对比 ----
            var right = Kit.Rows(Kit.Auto, Kit.Auto, Kit.Auto, Kit.Star, Kit.Auto);
            var head = Kit.Row(10, _title, _where, _dirty);
            head.Margin = new Thickness(0, 0, 0, 10);
            head.MinHeight = 32;
            right.Children.Add(head.At(0));

            _cur = new Table(PlanKit.LineupCols()) { MaxRows = 3, EmptyText = "双击「已标记武将」加入" };
            _tgt = new Table(PlanKit.LineupCols()) { MaxRows = 3, EmptyText = "最优组合：还没设目标" };
            foreach (var (t, key) in new[] { (_cur, "current"), (_tgt, "target") })
            {
                var k = key;
                t.Activated += r => Remove(k, r);
                t.EnterPressed += r => { if (r.Tag is Officer o) Shell.ShowOfficer(o); };
                t.Status += Shell.Status;
            }
            var lineups = Kit.Cols(Kit.Star, Kit.Px(14), Kit.Star);
            var curBox = Kit.Rows(Kit.Auto, Kit.Auto);
            curBox.Children.Add(PlanKit.Head(Kit.Row(8, Kit.H3("当前阵容"), _curCount, Kit.Txt("现在实际出征", 12, "Muted")),
                Kit.Row(4, PlanKit.Small("→目标", () => Transfer(_cur, "target"), "把选中的人也放进目标阵容"),
                           PlanKit.Small("→候补", () => Transfer(_cur, "bench"), "移到候补"))).At(0));
            curBox.Children.Add(_cur.At(1));
            var tgtBox = Kit.Rows(Kit.Auto, Kit.Auto);
            tgtBox.Children.Add(PlanKit.Head(Kit.Row(8, Kit.H3("目标阵容"), _tgtCount, Kit.Txt("最优组合", 12, "Muted")),
                Kit.Row(4, PlanKit.Small("→当前", () => Transfer(_tgt, "current"), "把选中的人放进当前阵容（当前满 3 人时先移除一人）"),
                           PlanKit.Small("→候补", () => Transfer(_tgt, "bench"), "移到候补"))).At(0));
            tgtBox.Children.Add(_tgt.At(1));
            lineups.Children.Add(curBox.At(0, 0));
            lineups.Children.Add(tgtBox.At(0, 2));
            right.Children.Add(lineups.At(1));

            right.Children.Add(PlanKit.Head(Kit.Row(8, Kit.H3("专长对比"), _skillCount,
                Kit.Txt("金色 = 换成目标阵容后新增，红色 = 会失去", 12, "Muted")), null, 16).At(2));
            _skills = new Table(new List<Col>
            {
                new Col("name", "专长", 120, CellKind.Name, TextAlignment.Left),
                new Col("cur", "当前", 64, CellKind.Num) { Numeric = true },
                new Col("tgt", "目标", 64, CellKind.Num) { Numeric = true },
                new Col("diff", "变化", 76, CellKind.Status),
                new Col("rank", "等级", 72, CellKind.Rank) { SortKey = t => (object)(long)(4 - RankConv.Tone(t)) },
                new Col("eff", "效果", 190, CellKind.Cond, TextAlignment.Left),
                new Col("desc", "说明", 260, CellKind.Muted, TextAlignment.Left) { Fill = true },
            }) { EmptyText = "阵容里成员的专长会汇总在这里" };
            _skills.Activated += r => { if (r.Tag is Skill sk) Shell.ShowSkill(sk.Id); };
            _skills.Status += Shell.Status;
            right.Children.Add(_skills.At(3));
            right.Children.Add(PlanKit.Footer("配队只写本地存档（nobu14viewer_userdata.json），不改游戏", Save, Reset).At(4));

            _root.Children.Add(left.At(0, 0));
            _root.Children.Add(mid.At(0, 2));
            _root.Children.Add(right.At(0, 4));
        }

        public override FrameworkElement View => _root;
        public override string Hint => "双击已标记武将加入（上方选加入到哪，默认候补）· 双击成员移除 · 选中成员按 Enter 看详情 · Ctrl+S 保存";
        public override IEnumerable<Table> Tables { get { yield return MarkPanel.Table; yield return _cur; yield return _tgt; yield return _bench; yield return _skills; } }
        public override void FocusMain() => SquadTable.FocusSelectedOrList();

        public override void Render(PageState s) => RefreshAll();

        public void RefreshAll()
        {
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

        public void RefreshRight()
        {
            var s = St.ActiveSquad;
            _title.Text = s.Name;
            var ci = St.SquadCastle(s);
            ((TextBlock)_where.Child).Text = ci.HasValue ? "部署于 " + (St.CastleByIdx(ci.Value)?.Name ?? "城#" + ci) : "未部署（在「部署」页挂到城上）";
            SyncDirty();

            _cur.SetRows(s.Current.Where(St.ByIdx.ContainsKey).Select(i => PlanKit.Lineup(St, St.ByIdx[i], "c" + i,
                ci == null ? "未部署" : _r.Planned.TryGetValue(i, out var it) ? it.StatusText : "")));
            _tgt.SetRows(s.Target.Where(St.ByIdx.ContainsKey).Select(i => PlanKit.Lineup(St, St.ByIdx[i], "t" + i,
                s.Current.Contains(i) ? "已在当前" : PendingText(St, St.ByIdx[i]))));
            _bench.SetRows(s.Bench.Where(St.ByIdx.ContainsKey).Select(i => new Row { Id = "b" + i, Tag = St.ByIdx[i], T = new[] { St.ByIdx[i].Name } }));
            _curCount.Text = $"{s.Current.Count}/{Squad.MaxLineup}";
            _tgtCount.Text = $"{s.Target.Count}/{Squad.MaxLineup}";
            _benchCount.Text = s.Bench.Count.ToString();

            var cur = St.SkillCounts(s.Current).ToDictionary(x => x.sid, x => x.n);
            var tgt = St.SkillCounts(s.Target).ToDictionary(x => x.sid, x => x.n);
            bool hasTarget = s.Target.Count > 0;
            var order = St.SkillCounts(s.Current).Select(x => x.sid).Concat(St.SkillCounts(s.Target).Select(x => x.sid)).Distinct().ToList();
            _skills.SetRows(order.Select(sid =>
            {
                cur.TryGetValue(sid, out int a);
                tgt.TryGetValue(sid, out int b);
                string diff = !hasTarget ? "" : a == 0 && b > 0 ? "待新增" : a > 0 && b == 0 ? "失去" : "";
                return new Row
                {
                    Id = "s" + sid, Tag = St.S.SkillById.TryGetValue(sid, out var sk) ? sk : null,
                    T = new[] { St.S.SkillName(sid), a > 0 ? a.ToString() : "", hasTarget && b > 0 ? b.ToString() : "", diff, sk?.Rank ?? "", sk?.Effect ?? "", sk?.Desc ?? "" },
                };
            }));
            _skillCount.Text = hasTarget ? $"当前 {cur.Count} 种 · 目标 {tgt.Count} 种" : $"{cur.Count} 种";
            MarkPanel.Refresh();
        }

        public void SyncDirty() => _dirty.Visibility = St.TeamDirty ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>目标阵容里还没换上的人：有培养目标就看练没练成。</summary>
        static string PendingText(Store st, Officer o)
        {
            var g = st.GoalOf(o);
            return g == null || !g.Reachable ? "待替换" : g.Ok ? "练成可换" : $"差 {g.Points} 点";
        }

        void SetDest(string d)
        {
            _dest = d;
            PlanKit.Look(_toCur, d == "current");
            PlanKit.Look(_toTgt, d == "target");
            PlanKit.Look(_toBench, d == "bench");
            MarkPanel.Refresh();   // 划线随去向变：当前 / 候补影响全部，目标只影响目标 + 候补
        }

        void Changed()
        {
            St.TeamDirty = true;
            Shell.PlanChanged();
            RefreshAll();
        }

        Table TableOf(string key) => key == "target" ? _tgt : key == "bench" ? _bench : _cur;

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
            if (dest != "bench" && l.Count >= Squad.MaxLineup) { Shell.Status($"{Squad.LineupText(dest)}已满 {Squad.MaxLineup} 人：先双击移除一人"); return false; }
            if (dest == "bench") { s.Current.Remove(idx); s.Target.Remove(idx); }
            else s.Bench.Remove(idx);
            l.Add(idx);
            Changed();
            if (reveal) TableOf(dest).Reveal((dest == "target" ? "t" : dest == "bench" ? "b" : "c") + idx);
            Shell.Status($"已把 {o.Name} 加入{s.Name}的{Squad.LineupText(dest)}");
            return true;
        }

        void Transfer(Table from, string dest)
        {
            if (!(from.Selected?.Tag is Officer o)) { Shell.Status("先选中一名武将"); return; }
            AddTo(dest, o.Idx, reveal: true);
        }

        void Remove(string from, Row r)
        {
            if (!(r.Tag is Officer o)) return;
            var s = St.ActiveSquad;
            if (s.Lineup(from).Remove(o.Idx))
            {
                Changed();
                Shell.Status($"已从{Squad.LineupText(from)}移除 {o.Name}");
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
}
