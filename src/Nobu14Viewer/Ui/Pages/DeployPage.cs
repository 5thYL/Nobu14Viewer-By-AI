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
    /// <summary>部署页：左 城池（带偏差数）· 中 配队 + 已标记（加入来源）· 右 这座城的计划对照游戏实际。</summary>
    public sealed class DeployPage : PageBase
    {
        readonly Grid _root = Kit.Cols(Kit.Px(Left), Kit.Px(12), Kit.Px(Mid), Kit.Px(12), Kit.Star);
        // 左两栏按游戏里最长的名字定宽（城名最长 5 字，武将名 5 字（国人众头领 6 字，省略号），配队名按 4 字留宽、更长的省略），把宽度让给右边的全规格武将表
        const double Left = 300, Mid = 180;
        public readonly Table CastleTable;
        readonly Table _src, _plan;
        readonly TextBlock _castleCount = Kit.Txt("", 13, "Gold"), _roleCount = Kit.Txt("", 12, "Muted"), _srcCount = Kit.Txt("", 13, "Gold");
        readonly TextBlock _title = Kit.Txt("", 19, "Gold", true, true), _summary = Kit.Txt("", 13, "Muted");
        readonly Border _role = Kit.Pill(""), _dirty = Kit.DirtyPill();
        /// <summary>拖动换城时右侧每帧刷新一次（按最新的城），见 PageKit.FrameRefresh。</summary>
        readonly PageKit.FrameRefresh _frame;
        public readonly MarkedPanel MarkPanel;
        Recon _r = new Recon();
        int? _active;

        public DeployPage(IShell shell) : base(shell)
        {
            // ---- 左：城池 ----
            var left = Kit.Rows(Kit.Auto, Kit.Star);
            left.Children.Add(PlanKit.Head(Kit.Row(8, Kit.H3("城池"), _castleCount, _roleCount), null).At(0));
            CastleTable = new Table(new List<Col>
            {
                new Col("name", "城池", 87, CellKind.Name, TextAlignment.Left) { Fill = true },
                new Col("pop", "人口", 57, CellKind.Text) { Numeric = true },
                new Col("troops", "兵力", 48, CellKind.Text) { Numeric = true },
                new Col("teams", "队", 33) { Numeric = true },
                new Col("loose", "散", 33) { Numeric = true },
                new Col("issue", "偏", 36, CellKind.Status) { Numeric = true },
            }) { DragSelect = true, EmptyText = "当前势力没有城池" };
            CastleTable.GroupKey = r => St.RoleOf(r.Tag as Castle) == "front" ? 0 : St.RoleOf(r.Tag as Castle) == "rear" ? 2 : 1;
            _frame = new PageKit.FrameRefresh(RefreshRight);
            CastleTable.SelectionChanged += r =>
            {
                if (!(r?.Tag is Castle c) || c.Idx == _active) return;
                _active = c.Idx;
                if (CastleTable.Dragging) _frame.Request();
                else RefreshRight();
            };
            CastleTable.DragEnded += () => _frame.Now();
            CastleTable.Activated += r => { if (r.Tag is Castle c) Shell.ShowCastle(c); };
            CastleTable.Status += Shell.Status;
            left.Children.Add(CastleTable.At(1));

            // ---- 中：配队 + 已标记 ----
            var mid = Kit.Rows(Kit.Auto, Kit.Star, Kit.Px(14), Kit.Star);
            var srcHead = Kit.Row(8, Kit.H3("配队"), _srcCount);
            srcHead.ToolTip = "双击配队 = 整队（当前 + 候补）部署到本城";
            mid.Children.Add(PlanKit.Head(srcHead, null).At(0));
            _src = new Table(new List<Col>
            {
                new Col("name", "配队", 72, CellKind.Name, TextAlignment.Left) { Fill = true },   // 4 字
                new Col("castle", "部署于", 86, CellKind.Text, TextAlignment.Left),
            }) { KeepScroll = true, EmptyText = "先在「配队」页建配队" };
            _src.Activated += r => PlaceSquad(St.SquadById(r.Id));
            _src.Status += Shell.Status;
            mid.Children.Add(_src.At(1));
            MarkPanel = new MarkedPanel(shell, () => St.InAnyPlan(), AddLoose, null, null);
            mid.Children.Add(MarkPanel.View.At(3));

            // ---- 右：计划 vs 实际 ----
            var right = Kit.Rows(Kit.Auto, Kit.Star, Kit.Auto);
            // 这页不整页滚动，高度留给表格：城名、标签和概况压成一行（概况放不下时末尾省略，悬停看全文）
            var info = Kit.Cols(Kit.Auto, Kit.Star);
            var head = Kit.Row(10, _title, _role, _dirty);
            head.VerticalAlignment = VerticalAlignment.Center;
            info.Children.Add(head.At(0, 0));
            _summary.VerticalAlignment = VerticalAlignment.Center;
            _summary.TextTrimming = TextTrimming.CharacterEllipsis;
            _summary.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding("Text") { Source = _summary });
            info.Children.Add(_summary.Margin(14, 1, 12, 0).At(0, 1));
            right.Children.Add(PlanKit.Head(info, Kit.Row(6,
                PlanKit.Small("撤下所选配队", UnplaceSelected, "把选中成员所在的配队从这座城撤下"),
                PlanKit.Small("移出所选散将", RemoveSelectedLoose, "把选中的散将移出计划"))).At(0));
            // 武将列和其它页同一套（四维分列 + 成长小字、成长类型、战法、所在、命令），后面接部署专用的所属 / 状态 / 说明
            var cols = Rows.OfficerCols(St).Where(x => PlanOfficerKeys.Contains(x.Key)).ToList();
            foreach (var x in cols)
                switch (x.Key)
                {
                    case "name": x.Width = 92; x.Kind = CellKind.Trainee; break;   // 名字下面一条培养进度
                    case "growth": x.Width = 112; break;
                    case "tactic": x.Width = 88; break;
                    case "castle": x.Width = 92; x.Title = "所在"; x.Fill = false; break;   // 城名最长 5 字；目的地看命令列
                    case "action": x.Width = 112; break;
                    default: x.Width = 64; break;   // 四维：「100 +10」放得下
                }
            cols.Add(new Col("owner", "所属", 64, CellKind.Text, TextAlignment.Left));   // 配队里：当前 / 候补（配队名在段标题）· 散将 · 计划外：他所在的配队
            cols.Add(new Col("status", "状态", 72, CellKind.Status));
            cols.Add(new Col("note", "说明", 110, CellKind.Muted, TextAlignment.Left) { Fill = true });
            _plan = new Table(cols) { EmptyText = "这座城还没有计划：双击中间的配队或已标记武将加进来" };
            _plan.Activated += OnPlanDouble;
            _plan.SectionActivated += r => { if (r.Id.StartsWith("q") && St.SquadById(r.Id.Substring(1)) is Squad sq) Unplace(sq); };
            _plan.EnterPressed += r => { if (r.Tag is Officer o) Shell.ShowOfficer(o); };
            _plan.Status += Shell.Status;
            right.Children.Add(_plan.At(1));
            right.Children.Add(PlanKit.Footer("计划外 = 实际在这座城、但不在计划里的人 · 部署只改本地存档，不改游戏", Save, Reset).At(2));

            _root.Children.Add(left.At(0, 0));
            _root.Children.Add(mid.At(0, 2));
            _root.Children.Add(right.At(0, 4));
        }

        static readonly string[] PlanOfficerKeys = { "name", "lead", "valor", "intel", "politics", "growth", "tactic", "castle", "action" };

        public override FrameworkElement View => _root;
        public override string Hint => "双击配队 = 整队部署到本城（当前 + 候补）· 双击配队标题行 = 撤下 · 双击已标记 = 散将 · 双击散将移出 · 双击计划外 = 补进计划 · Ctrl+S 保存";
        public override IEnumerable<Table> Tables { get { yield return MarkPanel.Table; yield return _plan; } }
        public override void FocusMain() => CastleTable.FocusSelectedOrList();

        Castle Active => _active.HasValue ? St.CastleByIdx(_active.Value) : null;

        public override void Render(PageState s) => RefreshCastles();

        public void RefreshCastles()
        {
            _r = St.Reconcile();
            var list = St.CastlesInScope();
            // 做过计划、但已不在当前范围（失守 / 换了势力视角）的城也列出来
            foreach (var kv in St.Plan)
                if (!kv.Value.IsEmpty && !list.Any(c => c.Idx == kv.Key) && St.CastleByIdx(kv.Key) is Castle extra) list.Add(extra);
            bool TeamHasIssue(CastlePlan p)
            {
                if (p == null) return false;
                foreach (var sid in p.Squads)
                {
                    var sq = St.SquadById(sid);
                    if (sq != null && sq.Deployed().Any(i => _r.Planned.TryGetValue(i, out var it) && it.IsIssue)) return true;
                }
                return false;
            }
            bool LooseHasIssue(CastlePlan p)
            {
                if (p == null) return false;
                foreach (var idx in p.Loose)
                    if (_r.Planned.TryGetValue(idx, out var it) && it.IsIssue) return true;
                return false;
            }
            CastleTable.SetRows(list.Select(c =>
            {
                St.Plan.TryGetValue(c.Idx, out var p);
                int teams = p?.Squads.Count ?? 0, loose = p?.Loose.Count ?? 0;
                bool teamBad = TeamHasIssue(p), looseBad = LooseHasIssue(p);
                var row = new Row
                {
                    Id = c.Id, Tag = c, Style = St.RoleOf(c),
                    T = new[] { c.Name, c.Population.ToString(), c.Troops.ToString(),
                        teams > 0 ? teams.ToString() : "", loose > 0 ? loose.ToString() : "",
                        _r.CastleIssues.TryGetValue(c.Idx, out var n) ? n.ToString() : "" },
                };
                if (teamBad || looseBad)
                {
                    row.K = new string[6];
                    if (teamBad) row.K[3] = "bad";
                    if (looseBad) row.K[4] = "bad";
                }
                return row;
            }));
            var shown = CastleTable.Shown;
            if (!shown.Any(r => ((Castle)r.Tag).Idx == _active)) _active = shown.Count > 0 ? ((Castle)shown[0].Tag).Idx : (int?)null;
            if (Active != null) CastleTable.Select(Active.Id);
            _castleCount.Text = list.Count + " 座";
            int issues = list.Count(c => _r.CastleIssues.ContainsKey(c.Idx));
            _roleCount.Text = $"前线 {list.Count(c => St.RoleOf(c) == "front")} · 后方 {list.Count(c => St.RoleOf(c) == "rear")}" + (issues > 0 ? $" · {issues} 座有偏差" : "");
            RefreshRight();
        }

        public void RefreshRight()
        {
            _frame?.Cancel();
            var c = Active;
            SyncDirty();
            _src.SetRows(St.Squads.Select(s =>
            {
                var ci = St.SquadCastle(s);
                return new Row
                {
                    Id = s.Id, Tag = s, Style = ci.HasValue ? "dim" : null,   // 已部署到别处的配队整行变暗沉底（同已标记武将）
                    T = new[] { s.Name, ci.HasValue ? St.CastleByIdx(ci.Value)?.Name ?? "城#" + ci : "—" },
                };
            }).OrderBy(r => r.Style == null ? 0 : 1));
            _srcCount.Text = St.Squads.Count + " 队";
            MarkPanel.Refresh();
            if (c == null) { _title.Text = "（请在左侧选择城池）"; _summary.Text = ""; _plan.SetRows(new Row[0]); return; }

            _title.Text = c.Name;
            ((TextBlock)_role.Child).Text = Store.RoleText(St.RoleOf(c)) + " · " + c.Kind;
            St.Plan.TryGetValue(c.Idx, out var p);
            var rows = new List<Row>();
            int plannedN = 0;
            Row R(string id, Officer o, int idx, string owner, string status, string note)
            {
                // OfficerCells：0 名 1-4 四维 5 成长 6 战法 7 登场 8 势力 9 所属城池 10 命令 → 取 0-6、9、10
                var t = o == null ? new[] { "#" + idx, "", "", "", "", "", "", "—", "—" }
                    : Rows.Officer(St, o, id, false).T.Where((_, k) => k <= 6 || k == 9 || k == 10).ToArray();
                if (o != null) t[7] = St.CastleOfOfficer(o)?.Name ?? o.CastleText;
                var cells = t.Concat(new[] { owner, status, note }).ToArray();
                var row = new Row { Id = id, Tag = (object)o ?? idx, T = cells, G = o == null ? null : Rows.Grows(o, cells.Length, 1) };
                if (o != null) TeamPage.Train(St, row, o);
                return row;
            }
            if (p != null)
            {
                foreach (var sid in p.Squads)
                {
                    var s = St.SquadById(sid);
                    if (s == null) continue;
                    rows.Add(Row.Sec("q" + sid, $"{s.Name}　·　当前 {s.Current.Count}" + (s.Bench.Count > 0 ? $" · 候补 {s.Bench.Count}" : "") + "　·　双击这一行撤下配队"));
                    foreach (var idx in s.Deployed())
                    {
                        _r.Planned.TryGetValue(idx, out var it);
                        St.ByIdx.TryGetValue(idx, out var o);
                        rows.Add(R($"q{sid}:{idx}", o, idx, s.Current.Contains(idx) ? "当前" : "候补", it?.StatusText ?? "", PlanKit.ShortNote(it)));
                        plannedN++;
                    }
                }
                if (p.Loose.Count > 0)
                {
                    rows.Add(Row.Sec("hl", $"散将（{p.Loose.Count}）"));
                    foreach (var idx in p.Loose)
                    {
                        _r.Planned.TryGetValue(idx, out var it);
                        St.ByIdx.TryGetValue(idx, out var o);
                        rows.Add(R("l" + idx, o, idx, "散将", it?.StatusText ?? "", PlanKit.ShortNote(it)));
                        plannedN++;
                    }
                }
            }
            if (p != null && !p.IsEmpty)
            {
                var extras = _r.Items.Where(i => i.Kind == ReconKind.Extra && i.Plan?.Idx == c.Idx).ToList();
                if (extras.Count > 0)
                {
                    rows.Add(Row.Sec("hx", $"计划外（{extras.Count}）　·　双击补进计划（作为散将）"));
                    rows.AddRange(extras.Select(i => R("x" + i.Idx, i.O, i.Idx, i.Squad?.Name ?? "—", i.StatusText, PlanKit.ShortNote(i))));
                }
            }
            else
            {
                var here = c.Officers.Where(i => St.ByIdx.TryGetValue(i, out var o) && o.DebutText == "是").Select(i => St.ByIdx[i]).ToList();
                if (here.Count > 0)
                {
                    rows.Add(Row.Sec("ha", $"实际在城（{here.Count}）　·　这座城还没有计划，双击把人加进计划"));
                    rows.AddRange(here.Select(o => R("a" + o.Idx, o, o.Idx, "—", "", "")));
                }
            }
            _plan.SetRows(rows);
            int issues = _r.CastleIssues.TryGetValue(c.Idx, out var n) ? n : 0;
            int extra = _r.Items.Count(i => i.Kind == ReconKind.Extra && i.Plan?.Idx == c.Idx);
            _summary.Text = $"计划 {plannedN} 人　·　实际在城 {c.NOfficers} 人" + (issues > 0 ? $"　·　需要处理 {issues} 条" : plannedN > 0 ? "　·　计划的人都对得上" : "")
                            + (extra > 0 ? $"　·　计划外 {extra} 人" : "");
        }

        public void SyncDirty() => _dirty.Visibility = St.DeployDirty ? Visibility.Visible : Visibility.Collapsed;

        void Changed()
        {
            St.DeployDirty = true;
            Shell.PlanChanged();
            RefreshCastles();
        }

        void PlaceSquad(Squad s)
        {
            var c = Active;
            if (s == null) return;
            if (c == null) { Shell.Status("请先在左侧选择一座城池"); return; }
            var from = St.SquadCastle(s);
            if (from == c.Idx) { Shell.Status($"「{s.Name}」已经部署在 {c.Name}"); return; }
            // 当前 + 候补会随配队一起部署：其中已经是散将的人会被计划在两处，先拦下
            var loose = s.Deployed().Where(i => St.LooseCastle(i).HasValue).ToList();
            if (loose.Count > 0)
            {
                Shell.Status($"不能部署「{s.Name}」：" + string.Join("、", loose.Take(3).Select(i => (St.ByIdx.TryGetValue(i, out var oo) ? oo.Name : "#" + i) + "（" + St.CastleByIdx(St.LooseCastle(i).Value)?.Name + " 的散将）"))
                             + (loose.Count > 3 ? $" 等 {loose.Count} 人" : "") + "，先把他们移出散将");
                return;
            }
            St.PlaceSquad(s, c.Idx);
            Changed();
            Shell.Status($"已把「{s.Name}」部署到 {c.Name}" + (from.HasValue ? $"（从 {St.CastleByIdx(from.Value)?.Name} 撤下）" : ""));
        }

        void AddLoose(int idx)
        {
            var c = Active;
            if (c == null) { Shell.Status("请先在左侧选择一座城池"); return; }
            if (!St.ByIdx.TryGetValue(idx, out var o)) return;
            if (St.Plan.TryGetValue(c.Idx, out var p0) && p0.Loose.Contains(idx)) { Shell.Status($"{o.Name} 已是 {c.Name} 的散将"); return; }
            var why = St.CheckLoose(idx, c.Idx);
            if (why != null) { Shell.Status($"不能把 {o.Name} 作为散将：{why}"); return; }
            var p = St.PlanOf(c.Idx);
            // 散将只能在一处：从别的城的散将里移过来
            string from = null;
            foreach (var kv in St.Plan)
                if (kv.Key != c.Idx && kv.Value.Loose.Remove(idx)) from = St.CastleByIdx(kv.Key)?.Name;
            p.Loose.Add(idx);
            Changed();
            Shell.Status($"已把 {o.Name} 作为散将加入 {c.Name}" + (from != null ? $"（从 {from} 移过来）" : ""));
        }

        void OnPlanDouble(Row r)
        {
            var c = Active;
            if (c == null || r.Id == null) return;
            int idx = r.Tag is Officer o ? o.Idx : r.Tag is int i ? i : -1;
            if (idx < 0) return;
            if (r.Id.StartsWith("l")) RemoveLoose(c, idx);
            else if (r.Id.StartsWith("x") || r.Id.StartsWith("a")) AddLoose(idx);
            else if (r.Id.StartsWith("q")) Shell.Status("配队成员在「配队」页调整；要把整个配队撤下，双击它的标题行");
        }

        void RemoveLoose(Castle c, int idx)
        {
            if (St.Plan.TryGetValue(c.Idx, out var p) && p.Loose.Remove(idx))
            {
                Changed();
                Shell.Status("已移出计划：" + (St.ByIdx.TryGetValue(idx, out var o) ? o.Name : "#" + idx));
            }
        }

        void RemoveSelectedLoose()
        {
            var r = _plan.Selected;
            if (r == null || !r.Id.StartsWith("l") || Active == null) { Shell.Status("先选中一名散将"); return; }
            RemoveLoose(Active, r.Tag is Officer o ? o.Idx : (int)r.Tag);
        }

        void UnplaceSelected()
        {
            var r = _plan.Selected;
            if (r == null || !r.Id.StartsWith("q")) { Shell.Status("先选中配队里的任意一名成员"); return; }
            var s = St.SquadById(r.Id.Substring(1, r.Id.IndexOf(':') - 1));
            if (s != null) Unplace(s);
        }

        void Unplace(Squad s)
        {
            var from = St.SquadCastle(s);
            St.UnplaceSquad(s);
            Changed();
            Shell.Status($"已把「{s.Name}」从 {(from.HasValue ? St.CastleByIdx(from.Value)?.Name : Active?.Name)} 撤下");
        }

        public void Save()
        {
            bool ok = St.PersistDeployPlan();
            Shell.DirtyChanged();
            Shell.Status(ok ? "部署已保存到 " + System.IO.Path.GetFileName(UserData.DataPath) : "保存失败：无法写入 " + UserData.DataPath);
        }

        void Reset()
        {
            St.ResetDeployPlanFromDisk();
            Shell.PlanChanged();
            Shell.RolesChanged();
            Shell.Status("已重置为上次保存的部署");
        }
    }
}
