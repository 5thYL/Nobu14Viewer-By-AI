using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Threading;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;
using Nobu14Viewer.Infra;
using Nobu14Viewer.Ui;
using Nobu14Viewer.Ui.Pages;
using System.Collections;

namespace Nobu14Viewer
{
    /// <summary>--selftest：开发用逻辑自检（存档格式 / 排序 / 筛选 / 标记 / 导航 / 城池角色 / 配队 / 部署对账 / 保存 / 成长经验与条件码 / 培养目标 / 拼音）。
    /// 必须配合 --userdata 副本运行：会改写并恢复存档里的标记、配队等字段。</summary>
    static class SelfTest
    {
        /// <summary>deep = 自动规划的穷举验证跑全部城和全部选项（改了规划算法时用）；平时每样抽一部分，几秒跑完。</summary>
        public static async Task Run(MainWindow w, string report, bool deep = false)
        {
            var sb = new StringBuilder();
            int pass = 0, fail = 0; var clock = System.Diagnostics.Stopwatch.StartNew(); var spent = new List<(double ms, string name)>(); double last = 0;
            void Check(string name, bool ok, string detail = "")
            {
                if (ok) pass++; else fail++;
                double now = clock.Elapsed.TotalMilliseconds; spent.Add((now - last, name)); last = now;
                sb.AppendLine((ok ? "PASS  " : "FAIL  ") + name + (detail.Length > 0 ? "　" + detail : ""));
            }
            async Task Idle() => await w.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            // 等到某件事发生为止，最多 10 秒。不写死等多少毫秒：电脑忙的时候会不够，报出假的失败
            async Task<bool> Until(Func<bool> done) { var c0 = System.Diagnostics.Stopwatch.StartNew(); while (!done()) { if (c0.ElapsedMilliseconds > 10000) return false; await Task.Delay(10); } return true; }
            async Task Still(Func<double> at) { double was = double.NaN; await Until(() => { double now = at(); bool same = Math.Abs(now - was) < 0.01; was = now; return same; }); await Idle(); }
            var st = w.Store;
            var path = UserData.DataPath;
            string Disk() => File.ReadAllText(path, new UTF8Encoding(false));
            JObj DiskObj() => (JObj)Json.Parse(Disk());
            string J(object v) => Json.Write(v);

            try
            {
                var original = Disk();
                // ---------- 存档格式 ----------
                Check("存档：解析后原样写回与原文件逐字节一致", J(Json.Parse(original)).Replace("\n", "\r\n") == original);

                // ---------- 排序 ----------
                Check("启动：第一页是地图", w.Current.Page == "map");
                w.OnTab("list"); await Idle();
                var list = ((OfficerListPage)w.Page("list")).Table;
                {
                    var lp0 = (OfficerListPage)w.Page("list");
                    Check("武将页：默认只列已登场的，登场 / 势力两列收起；勾上「含未登场」才出登场列",
                        list.Rows.All(r => ((Officer)r.Tag).InPlay) && !list.VisibleCols.Contains("service") && list.VisibleCols.Contains("corps") == (st.CurCorps == null) && lp0.Panel.Current == list.Shown[0].Tag,
                        $"{list.Rows.Count} 人，右侧 {lp0.Panel.Current?.Name}");
                    void Chip(Parts.Chip ch) => ch.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Chip(lp0.Marked); await Idle();
                    bool mk = list.Rows.All(r => st.Marked.Contains(((Officer)r.Tag).Idx)); int nMk = list.Rows.Count;
                    Chip(lp0.Marked); Chip(lp0.Free); await Idle();
                    bool fr = list.Rows.All(r => !st.InAnySquad().Contains(((Officer)r.Tag).Idx) && st.LooseCastle(((Officer)r.Tag).Idx) == null);
                    Chip(lp0.Free); Chip(lp0.Absent); await Idle();
                    Check("武将页：已标记 / 未编队 / 含未登场", mk && fr && list.VisibleCols.Contains("service") && list.Rows.Count == st.CorpsMembers().Count(), $"已标记 {nMk}，全部 {list.Rows.Count}");
                }
                int Lead(Row r) => int.Parse(r.T[1]);
                var origOrder = list.Shown.Select(r => r.Id).ToList();
                list.ToggleSort("lead");
                Check("排序：第一次点 = 降序", Pairs(list.Shown).All(p => Lead(p.a) >= Lead(p.b)));
                list.ToggleSort("lead");
                Check("排序：第二次点 = 升序", Pairs(list.Shown).All(p => Lead(p.a) <= Lead(p.b)));
                list.ToggleSort("lead");
                Check("排序：第三次点 = 取消（恢复原顺序）", list.Shown.Select(r => r.Id).SequenceEqual(origOrder));
                list.ToggleSort("growth");
                list.ToggleSort("lead");
                Check("多列排序：最新点的列优先级 1", list.SortStack.Count == 2 && list.SortStack[0].col == "lead" && Pairs(list.Shown).All(p => Lead(p.a) >= Lead(p.b)));
                var inLead = list.Shown.Where(r => r.T[1] == list.Shown[0].T[1]).ToList();
                Check("多列排序：同统率内按成长类型降序", Pairs(inLead).All(p => Table.Compare(StaticData.GrowthOrder(p.a.T[5]), StaticData.GrowthOrder(p.b.T[5])) >= 0));
                list.Reset();
                Check("清空排序筛选后恢复原顺序", list.Shown.Select(r => r.Id).SequenceEqual(origOrder));

                // ---------- 滚动条 / 回到顶部 ----------
                {
                    var sv = list.Scroller;
                    var bar = sv?.Template.FindName("PART_VerticalScrollBar", sv) as System.Windows.Controls.Primitives.ScrollBar;
                    var thumb = bar?.Track?.Thumb;
                    Check("滚动条：几百行的长表，滑块也不短于 36 px（够鼠标点住拖）", thumb != null && thumb.ActualHeight >= ThumbViewport.Min - 0.5,
                        thumb == null ? "没找到滑块" : $"滑块 {thumb.ActualHeight:0} px / 轨道 {bar.Track.ActualHeight:0} px，{list.Shown.Count} 行");
                    sv.ScrollToVerticalOffset(0); await Idle();   // 前面选中的那行可能在中段
                    bool hidAtTop = list.TopButton.Visibility != System.Windows.Visibility.Visible;
                    sv.ScrollToVerticalOffset(sv.ViewportHeight * 2); await Idle();
                    bool shown = list.TopButton.Visibility == System.Windows.Visibility.Visible;
                    double thumbY = thumb.TranslatePoint(new System.Windows.Point(0, 0), bar).Y;
                    list.TopButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Idle();
                    { sv.ScrollToEnd(); await Idle(); var tb = list.TopButton; var pt = tb.TranslatePoint(new System.Windows.Point(tb.ActualWidth, tb.ActualHeight), list); Check("回到顶部：在列表右下角；滚到底时让开最后两行，操作列点得到", list.ActualWidth - pt.X < 30 && list.ActualHeight - pt.Y > 2 * list.RowHeight, $"距右 {list.ActualWidth - pt.X:0} 距底 {list.ActualHeight - pt.Y:0}"); sv.ScrollToTop(); await Idle(); }
                    Check("回到顶部：长列表在顶部不显示，往下滚出现，点了回到顶部又隐藏", hidAtTop && shown && sv.VerticalOffset == 0 && list.TopButton.Visibility != System.Windows.Visibility.Visible,
                        $"{hidAtTop} / {shown} / {sv.VerticalOffset:0}");
                    Check("滚动条：滑块位置跟着滚动走（放大滑块后位置换算没乱）", thumbY > 0 && thumbY + thumb.ActualHeight <= bar.ActualHeight + 0.5, $"滑块顶 {thumbY:0}");
                }

                // ---------- 筛选 ----------
                var g = list.Rows.GroupBy(r => r.T[5]).OrderByDescending(x => x.Count()).First();
                list.Filters["growth"] = new HashSet<string> { g.Key };
                list.Apply();
                Check($"筛选：成长类型 = {g.Key}", list.Shown.Count == g.Count() && list.Shown.All(r => r.T[5] == g.Key), $"{list.Shown.Count} 行");
                {
                    var cnt = list.HeadNote("name").Trim();
                    Check("筛选：表头计数写「筛出 / 全部」", cnt == $"{g.Count()} / {list.Rows.Count}", cnt);
                }
                {
                    // 筛选候选 = 当前列表里真有的值；别的列筛过后跟着收窄（像 Excel），自己这列不收窄自己
                    int iTac = list.ColIndex("tactic");
                    var tacIn = list.Shown.Select(r => r.T[iTac]).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
                    var tacChoices = list.FilterChoices("tactic").OrderBy(x => x, StringComparer.Ordinal).ToList();
                    var growthChoices = list.FilterChoices("growth");
                    var allTac = list.Rows.Select(r => r.T[iTac]).Distinct().ToList();
                    var traitTac = st.S.TacticById.Values.Where(v => !allTac.Contains(v)).ToList();
                    Check("筛选候选：只列当前列表里有的值，随别的列的筛选收窄（不再列从特性借来的战法等全部可能值）",
                        tacChoices.SequenceEqual(tacIn) && tacChoices.Count < allTac.Count && !traitTac.Any(tacChoices.Contains)
                        && list.Rows.Select(r => r.T[5]).Distinct().All(growthChoices.Contains) && growthChoices.Count == list.Rows.Select(r => r.T[5]).Distinct().Count(),
                        $"战法候选 {tacChoices.Count}（这类人的战法 {tacIn.Count}，全列表 {allTac.Count}，从没人带的 {traitTac.Count}）；成长类型候选 {growthChoices.Count}");
                }
                list.Reset();

                // ---------- 标记 ----------
                var o = st.CorpsMembers().First(x => !st.Marked.Contains(x.Idx));
                var before = DiskObj();
                w.ToggleMark(o); await Idle();
                var after = DiskObj();
                Check("标记：立即写入 marked", after.Arr("marked").Select(x => Json.ToLong(x)).Contains(o.Idx));
                Check("标记：只写 marked，其它字段不动", after.Keys.Where(k => k != "marked").All(k => J(after[k]) == J(before[k])) && after.Keys.SequenceEqual(before.Keys));
                var row = list.Rows.First(r => r.Tag == o);
                Check("标记：列表行勾选同步", row.Marked && row.T[list.ColIndex("mark")] == Marks.On);
                var tpg = (TeamPage)w.Page("team");
                w.OnTab("team"); await Idle();
                Check("标记：配队页已标记武将同步", tpg.Pool.Rows.Concat(tpg.Lineups.Rows).Any(r => r.Tag == o));
                w.OnTab("list"); await Idle();
                w.ToggleMark(o); await Idle();
                Check("标记：取消后文件与原来逐字节一致", Disk() == original);

                Check("文件位置：用户数据默认就在 exe 旁边", Path.GetDirectoryName(Path.GetFullPath(AppFiles.PathOf(UserData.FileName))).TrimEnd('\\') == Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).TrimEnd('\\'));

                // ---------- 合战触发效果（同名特性战法） ----------
                {
                    var trig = st.S.Skills.Where(k => k.Trigger.Length > 0).ToList();
                    var gs = st.S.Skills.FirstOrDefault(k => k.Id == 84);
                    Check("专长：22 个合战专长带合战触发效果，军神 = 混战/射击 +50%、混战致混乱 20%",
                          trig.Count == 22 && gs != null && gs.Trigger.Contains("混战攻击 +50%") && gs.Trigger.Contains("混战致混乱 20%")
                          && gs.EffectCell.StartsWith("〔触发〕") && SkillBoard.Describe(gs).Contains("合战触发（发动率 10%）："));
                    Check("效果持续值照原数写「持续 N」，不换算成秒",
                          gs != null && gs.Trigger.EndsWith("（持续 1000）") && !st.S.Skills.Any(k => k.Trigger.Contains("秒"))
                          && st.S.TacticFullText("雷神").Contains("敌军速度 -50%（持续 2000）；敌军防御力 -50%（持续 1000）"));
                    Check("战法：效果类型都有名字（没有「特殊效果(N)」）",
                          st.S.Skills.All(k => !k.Trigger.Contains("特殊效果")) && !st.S.TacticFullText("谋神").Contains("特殊效果") && st.S.TacticFullText("谋神").Contains("攻击友军"));
                }

                // ---------- 导航 ----------
                w.ShowOfficer(o); await Idle();
                Check("导航：双击武将 → 武将详情", w.Current.Page == "officer" && w.Current.Officer == o);
                var odp = (OfficerDetailPage)w.Page("officer");
                {
                    var file0 = Disk(); bool m0 = st.Marked.Contains(o.Idx); bool OnDisk() => new Store().Marked.Contains(o.Idx);
                    odp.Mark.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Idle(); bool flipped = st.Marked.Contains(o.Idx) != m0 && OnDisk() != m0 && Equals(odp.Mark.Content, m0 ? "☆ 标记" : "★ 已标记") && w.ToastBar.OffersUndo;
                    w.UndoLast(); await Idle(); Check("武将详情：能标记 / 取消标记，立即存档，能撤销", flipped && st.Marked.Contains(o.Idx) == m0 && Equals(odp.Mark.Content, m0 ? "★ 已标记" : "☆ 标记") && Disk() == file0, o.Name);
                }
                st.S.GrowthById.TryGetValue(o.Growth, out var gt);
                Check("武将详情：专长行数 = 成长类型专长数", odp.Board.Count == (gt?.Skills.Count ?? 0));
                {
                    // 专长表：条件拆成四维「已有/需要」，没满足的那几维之和 = 差的点数
                    bool okRows = odp.Board.Table.Rows.All(r =>
                    {
                        var t = (SkillTile)r.Tag;
                        if (t.Need == null) return true;
                        int sum = 0;
                        for (int k = 0; k < 4; k++)
                        {
                            var cell = r.T[4 + k];
                            if (t.Need[k] == 0) { if (cell != "") return false; continue; }
                            if (cell != o.Grow(k) + "/" + t.Need[k]) return false;
                            sum += Math.Max(0, t.Need[k] - o.Grow(k));
                        }
                        return sum == t.Points && (r.T[3] == "已练成") == (sum == 0);
                    });
                    Check("武将详情：专长表四维「已有/需要」与差的点数一致", odp.Board.Count > 0 && okRows);
                }
                if (odp.Board.Count > 0)
                {
                    // 选中一行 → 信息条显示这行（鼠标离开表格时也回到它，不回提示）
                    SkillTile shown = null; Action<SkillTile> spy = x => shown = x;
                    odp.Board.Hover += spy;
                    var pickRow = odp.Board.Table.Shown[Math.Min(1, odp.Board.Table.Shown.Count - 1)];
                    odp.Board.Table.List.SelectedItem = pickRow; await Idle();
                    odp.Board.Hover -= spy;
                    Check("武将详情：选中专长行 → 信息条显示它（鼠标移出表格也停在选中行）", ReferenceEquals(shown, pickRow.Tag), shown?.Name ?? "（没显示）");
                    odp.Board.Table.List.SelectedItem = null; await Idle();
                }
                if (odp.Board.Count > 0)
                {
                    // 专长表「培养」列：点 = 单独设为目标（没标记会顺便标记）、按钮亮；再点 = 恢复类型默认。测完还原
                    var fileBefore = File.ReadAllBytes(path);
                    int? before0 = st.OfficerGoal.TryGetValue(o.Idx, out var ov0) ? ov0 : (int?)null;
                    bool wasMarked = st.Marked.Contains(o.Idx);
                    var tile = (SkillTile)odp.Board.Table.Rows[0].Tag;
                    odp.Board.Press(tile); await Idle();
                    var row0 = odp.Board.Table.Rows.First(r => ((SkillTile)r.Tag).Sid == tile.Sid);
                    bool set = st.GoalOf(o)?.Skill == tile.Sid && st.GoalOf(o).Own && row0.Role == "pick-on" && st.Marked.Contains(o.Idx);
                    odp.Board.Press((SkillTile)row0.Tag); await Idle();
                    bool undone = !st.OfficerGoal.ContainsKey(o.Idx) && !odp.Board.Table.Rows.Any(r => r.Role == "pick-on" && ((SkillTile)r.Tag).Pick == "◎ 目标");
                    Check("武将详情：「培养」列 点 = 设为目标并标记，再点 = 恢复类型默认", set && undone);
                    st.SetOfficerGoal(o.Idx, before0);
                    if (!wasMarked && st.Marked.Contains(o.Idx)) w.ToggleMark(o);
                    File.WriteAllBytes(path, fileBefore);   // 存档里原本没有 training 键：还原字节，后面的「逐字节一致」检查不受影响
                    st.ResetTrainingFromDisk();
                    await Idle();
                }
                Check("武将详情：同类型武将 = 当前势力同成长类型人数", odp.Table.Rows.Count == st.CorpsMembers().Count(x => x.Growth == o.Growth));
                {
                    // 详情页整表展开：表格高度 = 全部行，页面本身可滚动（不再是表内小窗口滚动）
                    var big = st.S.Skills.Select(k => k.Id).OrderByDescending(id => st.CorpsMembers().Count(x => st.S.GrowthById.TryGetValue(x.Growth, out var gg) && gg.Skills.Any(v => v.skill == id))).First();
                    w.ShowSkill(big); await Idle();
                    var sdp = (SkillDetailPage)w.Page("skill");
                    int shown = sdp.Members.Shown.Count;
                    Check("详情页：表格整表展开（高度 = 全部行）、整页滚动",
                        shown > 20 && sdp.Members.List.ActualHeight >= 36 + 32 * shown && sdp.View is System.Windows.Controls.Grid hg && hg.Children[0] is PageKit.PageScroll
                        && sdp.Members.List.Template.FindName("sv", sdp.Members.List) is System.Windows.Controls.ScrollViewer isv && isv.ScrollableHeight == 0 && isv.VerticalScrollBarVisibility == System.Windows.Controls.ScrollBarVisibility.Disabled,
                        $"{shown} 行");
                    var ps = (PageKit.PageScroll)((System.Windows.Controls.Grid)sdp.View).Children[0];
                    bool topHidden = ps.Top.Visibility != System.Windows.Visibility.Visible;
                    ps.ScrollToVerticalOffset(ps.ViewportHeight * 2); await Idle();
                    bool topShown = ps.Top.Visibility == System.Windows.Visibility.Visible;
                    ps.Top.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Idle();
                    Check("回到顶部：整页滚动的详情页也有（长页往下滚出现，点了回顶）", topHidden && topShown && ps.VerticalOffset == 0, $"{topHidden} / {topShown}");
                    var keys = sdp.Members.Cols.Select(c => c.Key).ToList();
                    int iSv = keys.IndexOf("service"), iCo = keys.IndexOf("corps");
                    var r0 = sdp.Members.Shown.FirstOrDefault();
                    Check("专长详情：武将表有「登场」「势力」列（同其他武将列表，在所属城池前）",
                        iSv > 0 && iCo == iSv + 1 && keys.IndexOf("castle") == iCo + 1 && r0?.Tag is Officer ro && r0.T[iSv] == ro.DebutText && r0.T[iCo] == ro.CorpsLabel);
                    { double y0 = sdp.Members.TranslatePoint(new System.Windows.Point(), ps).Y; ps.ScrollToVerticalOffset(y0 + 300); await Idle(); double hy = sdp.Members.Slid + sdp.Members.TranslatePoint(new System.Windows.Point(), ps).Y; bool stick = sdp.Members.Slid > 100 && Math.Abs(hy) < 2; ps.ScrollToTop(); await Idle(); Check("详情页：整表展开的长表，往下滚时表头停在页面顶上", stick && sdp.Members.Slid == 0, $"{y0:0} → {hy:0.0}"); }
                    w.GoBack(); await Idle();
                }
                w.ShowGrowthOfOfficer(o); await Idle();
                Check("导航：成长类型（带武将）", w.Current.Page == "growth" && w.Current.Tab == "allgrowth" && w.Current.Officer == o);
                w.GoBack(); await Idle();
                Check("导航：返回 → 武将详情", w.Current.Page == "officer");
                w.GoBack(); await Idle();
                Check("导航：再返回 → 武将列表", w.Current.Page == "list");
                {
                    // 前进：原路回去，到头不动；后退再去别处，前进就没有了；弹窗开着时后退只关弹窗
                    void Side(System.Windows.Input.MouseButton b) => w.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, b) { RoutedEvent = System.Windows.UIElement.MouseUpEvent });
                    var fwd = System.Windows.Input.MouseButton.XButton2; var bak = System.Windows.Input.MouseButton.XButton1;
                    Side(fwd); await Idle(); bool f1 = w.Current.Page == "officer" && w.Current.Officer == o;
                    await w.RefreshAsync(true); await Idle();
                    Side(fwd); await Idle(); bool f2 = w.Current.Page == "growth" && w.Current.Officer?.Idx == o.Idx;
                    Side(fwd); await Idle(); bool f3 = w.Current.Page == "growth";
                    Side(bak); await Idle(); bool f4 = w.Current.Page == "officer";
                    w.ShowSkill(st.S.Skills[0].Id); await Idle(); Side(fwd); await Idle(); bool f5 = w.Current.Page == "skill";
                    w.OpenSearch(); await Idle(); Side(bak); await Idle(); bool f6 = !w.Modal.IsOpen && w.Current.Page == "skill";
                    Check("导航：鼠标前进键原路回去（刷新后也行）；去了别处就不再前进；弹窗开着时后退只关弹窗", f1 && f2 && f3 && f4 && f5 && f6, $"{f1} {f2} {f3} {f4} {f5} {f6}");
                    // 直接从页签进的详情页后退到列表、调动明细后退到地图，也能前进回来
                    w.OnTab("list"); w.ShowOfficer(st.ByIdx[o.Idx]); await Idle(); w.OnTab("castles"); w.OnTab("list"); await Idle(); w.GoBack(); await Idle(); bool g1 = w.Current.Page == "list"; w.GoForward(); await Idle(); g1 &= w.Current.Page == "officer";
                    w.OnTab("dispatch"); await Idle(); w.GoBack(); await Idle(); bool g2 = w.Current.Page == "map"; w.GoForward(); await Idle(); g2 &= w.Current.Page == "dispatch"; w.GoBack(); await Idle(); g2 &= w.Current.Page == "map";
                    Check("导航：没有记录、靠上一级后退的页也能前进回来", g1 && g2, $"{g1} {g2}");
                    w.OnTab("list"); await Idle(); w.OnTab("list"); await Idle(); st.ByIdx.TryGetValue(o.Idx, out o);
                }
                w.ShowOfficer(o); await Idle();
                w.OnTab("castles"); await Idle();
                w.OnTab("list"); await Idle();
                Check("页签：切回后恢复该页签上次的页面", w.Current.Page == "officer");
                w.OnTab("list"); await Idle();
                Check("页签：再点当前页签 → 回到根页面", w.Current.Page == "list");

                // ---------- 城池角色 ----------
                var c = st.CastlesInScope().First();
                var role0 = st.RoleOf(c);
                before = DiskObj();
                st.SetRole(c, "rear"); w.RolesChanged(); await Idle();
                after = DiskObj();
                Check("城池：设为后方立即保存", after.Arr("rear_castles").Select(x => Json.ToLong(x)).Contains(c.Idx) && !after.Arr("frontline_castles").Select(x => Json.ToLong(x)).Contains(c.Idx));
                Check("城池：只写前线/后方字段", after.Keys.Where(k => k != "rear_castles" && k != "frontline_castles").All(k => J(after[k]) == J(before[k])));
                st.SetRole(c, "front"); w.RolesChanged(); await Idle();
                Check("城池：前线与后方互斥", st.FrontIds.Contains(c.Idx) && !st.RearIds.Contains(c.Idx));
                var dep = ((DeployPage)w.Page("deploy")).CastleTable;
                var ranks = dep.Shown.Where(r => !r.IsSection).Select(r => st.RoleOf((Castle)r.Tag) == "front" ? 0 : st.RoleOf((Castle)r.Tag) == "rear" ? 2 : 1).ToList();
                var secs = dep.Shown.Where(r => r.IsSection).Select(r => r.Id).ToList();
                Check("部署：城池按 前线 → 未标 → 后方 分段（有城的段才有标题）", Pairs(ranks).All(p => p.a <= p.b)
                    && secs.SequenceEqual(new[] { (0, DeployPage.SecFront), (1, DeployPage.SecNone), (2, DeployPage.SecRear) }.Where(x => ranks.Contains(x.Item1)).Select(x => x.Item2)),
                    string.Join(" ", secs));
                st.SetRole(c, role0); w.RolesChanged(); await Idle();
                Check("城池：恢复原角色后文件与原来逐字节一致", Disk() == original);

                // ---------- 存档安全：读不出来 / 内容坏了，都不能把别的数据冲掉 ----------
                {
                    int failed = 0;
                    void OnFail() => failed++;
                    st.SaveFailed += OnFail;
                    bool okLocked;
                    using (new FileStream(UserData.DataPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) okLocked = st.PersistMarks();
                    Check("存档：文件被别的程序占着 = 保存失败并提示，文件一个字节不变", !okLocked && failed == 1 && Disk() == original);
                    File.WriteAllText(UserData.DataPath, original.Substring(0, original.Length / 2), new UTF8Encoding(false));   // 写了一半的坏文件
                    bool okBroken = st.PersistMarks();
                    var aside = UserData.SetAsidePath;
                    Check("存档：文件内容坏了 = 坏的另存一份，用最后一份好的内容写回，配队 / 部署都在", okBroken && Disk() == original
                        && aside != null && File.ReadAllText(aside) == original.Substring(0, original.Length / 2), aside == null ? "" : Path.GetFileName(aside));
                    if (aside != null) File.Delete(aside);
                    UserData.SetAsidePath = null;
                    st.SaveFailed -= OnFail;
                }

                // ---------- 城下区块 ----------
                {
                    int Sum(Castle k, int kind) => k.Districts.Where(x => x.Kind == kind).Sum(x => x.Cap);
                    var bad = st.Castles.Where(k => Sum(k, District.Koku) != k.KokuMax || Sum(k, District.Commerce) != k.CommercialMax || Sum(k, District.Barrack) != k.BarrackMax).Select(k => k.Name).ToList();
                    Check("区块：每座城都有区块，各格上限合计 = 城池石高 / 商业 / 兵舍上限", st.Castles.All(k => k.Districts.Count > 0) && bad.Count == 0, string.Join(" ", bad.Take(5)));
                    var asym = st.Castles.SelectMany(k => k.Districts.SelectMany(x => x.Links.Where(j => !k.Districts.Any(y => y.Slot == j && y.Links.Contains(x.Slot))))).Count();
                    Check("区块：相连关系左右对称、只连本城存在的格", asym == 0, $"不对称 {asym}");
                    var resSet = new[] { "水源", "特产", "马", "铁", "温泉", "木材", "海产", "名胜", "矿脉" };
                    var all = st.Castles.SelectMany(k => k.Districts).ToList();
                    var dev = all.Where(x => x.Kind != District.Undeveloped).ToList();
                    Check("区块：特产只出现游戏的 9 种；设施名读到（已开发的格大多有设施，未开发的格一律没有）",
                        all.All(x => x.Resource.Length == 0 || resSet.Contains(x.Resource)) && dev.Count(x => x.Facility.Length > 0) * 10 >= dev.Count * 8
                        && all.Where(x => x.Kind == District.Undeveloped).All(x => x.Facility.Length == 0 && x.Cap == 0),
                        $"已开发有设施 {dev.Count(x => x.Facility.Length > 0)} / {dev.Count}");
                    var fac = st.Tables.Facilities;
                    int capOk = dev.Count(x => x.Cells > 0 && 3 * x.Cells * (x.Apt[x.Kind] + x.Inc[x.Kind] + 1) == x.Cap);
                    int planOk = st.Castles.Sum(k => { var p = new DevPlan(k.Districts, fac); return k.Districts.Count(x => x.Kind >= 0 && p.Cap(x.Slot) == x.Cap); });
                    Check("区块：上限 = 3 × 格数 × (适性 + 加成 + 1)，按设施表重算的加成也全对", capOk == dev.Count && planOk == dev.Count, $"{capOk} / {planOk} / {dev.Count}");
                    // 自动规划：≤ 4 格的城穷举所有组合（逐格从头打分），求解器的结果必须同分；目标 / 开关轮着换
                    int brute = 0, worse = 0;
                    // 合计；三项各当第一优先 × 第二优先（另外两项 / 合计）；两种取舍比例
                    var goals = new List<DevAim> { DevAim.Total };
                    for (int a = 0; a < 3; a++) for (int s2 = 0; s2 < 4; s2++) if (s2 != a) goals.Add(new DevAim(a, s2));
                    goals.Add(new DevAim(2, 1, 2)); goals.Add(new DevAim(1, 0, 1)); goals.Add(new DevAim(2, 1, 0, true)); goals.Add(new DevAim(2, 1, 4, true)); goals.Add(new DevAim(3, 3, 0, true));
                    foreach (var (k, ki) in st.Castles.Where(k => k.Districts.Count >= 2 && k.Districts.Count <= 4).Select((k, i) => (k, i)).Take(deep ? 40 : 14))
                    {
                        var p = new DevPlan(k.Districts, fac);
                        var goal = goals[ki % goals.Count];
                        bool cond = ki % 5 == 0;
                        var anchored = ki % 2 == 0 ? new HashSet<int> { k.Districts[0].Slot } : null;   // 一半的城锚定第一格（= 现状）
                        bool needKinds = k.Districts.Count >= 3;
                        var opts = k.Districts.Select(x => p.CandidatesOf(x, cond, anchored)).ToList();
                        long? best = null;
                        void Walk(int i)
                        {
                            if (i == opts.Count) { var v = p.Evaluate(goal, needKinds); if (v != null && (best == null || v > best)) best = v; return; }
                            foreach (var o in opts[i]) { p.Picks[k.Districts[i].Slot] = o; Walk(i + 1); }
                        }
                        Walk(0);
                        p.Reset();
                        var r = p.Optimize(goal, cond, anchored);
                        if (best == null) continue;   // 每种至少一块凑不齐的城（会放弃要求）不在这里比
                        brute++;
                        if (p.Evaluate(goal, needKinds) != best) worse++;
                    }
                    Check("区块规划：自动规划在 ≤ 4 格的城上和穷举同分（封顶 9999、每种至少一块、锚定不动、负面少、少改、省钱）", brute >= (deep ? 20 : 7) && worse == 0, $"{brute} 座城，不一致 {worse}");
                    // 全部城 × 全部优先顺序 × 留不留现状 × 含不含铁炮·教会 都跑一遍：满足要求、快
                    {
                        int nAll = 0, okKinds = 0, turn = 0; double maxMs = 0, sumMs = 0; long maxNodes = 0; string slow = "";
                        var big = new List<(Castle k, DevAim gl, bool keep, bool cd)>();
                        foreach (var cfg in from qG in goals from qL in new[] { true, false } from qC in new[] { false, true } select (gl: qG, keep: qL, cd: qC))
                        {
                        turn++;   // 抽查时每种选项换一批城
                        foreach (var k in st.Castles.Where((k, i) => k.Districts.Count > 0 && (deep || (i + turn) % 16 == 0)))
                        {
                            var p = new DevPlan(k.Districts, fac);
                            var r = p.Optimize(cfg.gl, cfg.cd, cfg.keep ? p.Built.ToList() : null);
                            sumMs += r.Ms;
                            if (k.Districts.Count >= 9 && big.Count < 400) big.Add((k, cfg.gl, cfg.keep, cfg.cd));
                            nAll++;
                            if (r.Ms > maxMs) slow = $"{k.Name}·{cfg.gl}{(cfg.keep ? "·留现状" : "")}{(cfg.cd ? "·含铁炮" : "")}";
                            if (k.Districts.Count < 3 || r.Dropped.Contains("每种至少一块") || Enumerable.Range(0, 3).All(t => k.Districts.Any(x => p.Picks[x.Slot].Kind == t))) okKinds++;
                            maxMs = Math.Max(maxMs, r.Ms); maxNodes = Math.Max(maxNodes, r.Nodes);
                        }
                        }
                        Check((deep ? "区块规划：全部城" : "区块规划：抽查的城") + " × 全部优先顺序 × 留不留现状 × 含不含铁炮，都够快（≤ 4 万步，约 40 ms），每种至少一块",
                            maxNodes <= 40000 &&   /* 数步数，不掐表：结果和电脑快慢、忙不忙无关 */ okKinds == nAll,
                            $"{nAll} 次，类型齐 {okKinds}，平均 {sumMs / Math.Max(1, nAll):0.00} ms，最慢 {maxMs:0.0} ms（{slow}）/ 最多 {maxNodes:N0} 步");
                        // 大城（9、10 格）抽 30 次另外验：从结果出发改任意一格、或同时改任意相连的两格，用 Evaluate 逐格从头打分，都不能更好
                        int better = 0, tried = 0; string betterAt = "";
                        foreach (var (bk, bg, bl, bc) in big.Where((x, i) => i % 13 == 0).Take(deep ? 30 : 6))
                        {
                            var p = new DevPlan(bk.Districts, fac);
                            var kept = bl ? p.Built.ToList() : null;
                            p.Optimize(bg, bc, kept);
                            long s0 = p.Evaluate(bg, true) ?? long.MinValue;
                            var cand = bk.Districts.ToDictionary(x => x.Slot, x => p.CandidatesOf(x, bc, kept));
                            bool found = false;
                            foreach (var x in bk.Districts)
                            {
                                var keepX = p.Picks[x.Slot];
                                foreach (var oa in cand[x.Slot])
                                {
                                    p.Picks[x.Slot] = oa;
                                    if ((p.Evaluate(bg, true) ?? long.MinValue) > s0) found = true;
                                    foreach (int j in x.Links.Where(j => j > x.Slot && cand.ContainsKey(j)))
                                    {
                                        var keepJ = p.Picks[j];
                                        foreach (var o2 in cand[j]) { p.Picks[j] = o2; if ((p.Evaluate(bg, true) ?? long.MinValue) > s0) found = true; }
                                        p.Picks[j] = keepJ;
                                    }
                                }
                                p.Picks[x.Slot] = keepX;
                            }
                            tried++;
                            if (found) { better++; if (betterAt.Length == 0) betterAt = $"{bk.Name}·{bg}{(bl ? "·留现状" : "")}"; }
                        }
                        Check("区块规划：大城的自动规划结果，改任意一格或任意相连两格都不会更好（逐格从头打分验证）", tried >= (deep ? 20 : 4) && better == 0, $"{tried} 次，能更好 {better} {betterAt}");
                    }
                    var ish = st.Castles.FirstOrDefault(k => k.Name == "石山御坊");
                    var d8 = ish?.Districts.FirstOrDefault(x => x.Slot == 8);
                    // 9、10 格的城另用一种完全不同的办法验「单项最多」：每格的类型一旦定了，对这一项的贡献各格互不影响
                    // （本块自己的 + 给相连的同项格的），每格各挑最大的就行，所以枚举全部 3^n 种类型组合就是精确的最大值
                    {
                        int same = 0, diff = 0; string where = "", himeji = "";
                        foreach (var (hk, hi) in st.Castles.Where(k => k.Districts.Count >= 9).Select((k, i) => (k, i)).Where(x => x.i % (deep ? 6 : 40) == 0 || x.k.Name == "姬路城"))
                            for (int t = 0; t < 3; t++)
                            {
                                var hp = new DevPlan(hk.Districts, fac);
                                var hd = hk.Districts; int hn = hd.Count;
                                var ho = hd.Select(x => Enumerable.Range(0, 3).Select(kd => hp.CandidatesOf(x, false).Where(q => q.Kind == kd).Select(q => hp.Fac(q.Fac)).ToList()).ToArray()).ToArray();
                                var hl = hd.Select(x => x.Links.Select(j => hd.FindIndex(y => y.Slot == j)).Where(j => j >= 0).ToArray()).ToArray();
                                long top = 0;
                                var ks = new int[hn];
                                int combosN = (int)Math.Pow(3, hn);
                                // 先算好 [格][类型][相连的这项格的格数之和] 用到时再取最大：格数之和现算
                                for (int code = 0; code < combosN; code++)
                                {
                                    int r0 = code, seen = 0;
                                    for (int i = 0; i < hn; i++) { ks[i] = r0 % 3; r0 /= 3; seen |= 1 << ks[i]; }
                                    if (seen != 7) continue;
                                    long sum = 0;
                                    for (int i = 0; i < hn; i++)
                                    {
                                        int nbCells = 0;
                                        foreach (int j in hl[i]) if (ks[j] == t) nbCells += hd[j].Cells;
                                        long bi = 0;
                                        foreach (var f in ho[i][ks[i]])
                                        {
                                            long v = 3L * nbCells * (f?.Adj[t] ?? 0) + (ks[i] == t ? 3L * hd[i].Cells * (hd[i].Apt[t] + (f?.Self[t] ?? 0) + 1) : 0);
                                            if (v > bi) bi = v;
                                        }
                                        sum += bi;
                                    }
                                    if (sum > top) top = sum;
                                }
                                hp.Optimize(new DevAim(t), false);
                                var got = hp.Totals();
                                if (Math.Min(got[t], DevPlan.HardCap) == Math.Min(top, DevPlan.HardCap)) same++;
                                else { diff++; if (where.Length == 0) where = $"{hk.Name} {District.KindName(t)} {got[t]} / {top}"; }
                                if (hk.Name == "姬路城" && t == 2)
                                    himeji = $"；姬路城兵舍最多 {got[0]:N0} / {got[1]:N0} / {got[2]:N0}：" + string.Join(" ", hd.Select(x => $"{x.Slot + 1}{District.KindName(hp.Picks[x.Slot].Kind)}·{hp.Fac(hp.Picks[x.Slot].Fac)?.Name}"));
                            }
                        Check("区块规划：大城「单项最多」= 枚举全部类型组合得到的最大值（和自动规划完全不同的算法）", same > 0 && diff == 0 && himeji.Length > 0, $"一致 {same}，不一致 {diff} {where}{himeji}");
                    }
                    Check("区块：石山御坊第 9 格 = 商业 1032 · 锻造场 · 铁 · 相连 1/2/8/10（游戏画面对过）",
                        ish != null && ish.Districts.Count == 10 && d8 != null && d8.Kind == District.Commerce && d8.Cap == 1032 && d8.Facility == "锻造场" && d8.Resource == "铁"
                        && d8.Links.SequenceEqual(new[] { 0, 1, 7, 9 }));
                    if (ish != null)
                    {
                        w.ShowCastle(ish); await Idle();
                        var cp = (CastleDetailPage)w.Page("castle");
                        var cards = Descendants<System.Windows.Controls.Border>(cp.DistrictView).Where(b => b.Tag is District).ToList();
                        double pageW = cp.View.ActualWidth;
                        var map = Descendants<DistrictMap>(cp.DistrictView).FirstOrDefault();
                        Check("区块：左边地图 + 右边 10 张卡片（5 列两排），等宽、不超出页面", map != null && map.ActualWidth >= 200 && cards.Count == 10
                            && cards.Select(b => Math.Round(b.ActualWidth)).Distinct().Count() == 1
                            && cards.All(b => b.ActualWidth >= 150 && b.TranslatePoint(new System.Windows.Point(b.ActualWidth, 0), cp.View).X <= pageW + 0.5
                                && b.TranslatePoint(new System.Windows.Point(0, 0), cp.View).X >= map.TranslatePoint(new System.Windows.Point(map.ActualWidth, 0), cp.View).X)
                            && cards.Select(b => Math.Round(b.TranslatePoint(new System.Windows.Point(0, 0), cp.View).Y)).Distinct().Count() == 2,
                            cards.Count == 0 || map == null ? "" : $"地图 {map.ActualWidth:0}×{map.ActualHeight:0}，卡宽 {cards[0].ActualWidth:0}");
                        var miss = ish.Districts.Where(x => map == null || map.HitSlot(map.LabelAt(x.Slot)) != x.Slot).Select(x => x.Slot + 1).ToList();
                        Check("区块：地图上每格的标注点都落在这一格的形状里（连线从这里画）", map != null && miss.Count == 0, string.Join(",", miss));
                        var c9 = cards.First(b => ((District)b.Tag).Slot == 8);
                        c9.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = System.Windows.Input.Mouse.MouseEnterEvent });
                        var gold = cards.Where(b => b.BorderBrush == Kit.B("Gold")).Select(b => ((District)b.Tag).Slot).OrderBy(x => x).ToList();
                        var hotOnMap = map?.Hot;
                        c9.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = System.Windows.Input.Mouse.MouseLeaveEvent });
                        Check("区块：鼠标停在卡片上 = 它和相连的卡片描金边、地图同一格加亮，移开恢复", gold.SequenceEqual(new[] { 0, 1, 7, 8, 9 }) && cards.All(b => b.BorderBrush != Kit.B("Gold"))
                            && hotOnMap == 8 && map.Hot == null, string.Join(",", gold) + $"　地图 {hotOnMap}");

                        // 规划模式
                        var panel = Descendants<DistrictPanel>(cp.DistrictView).First();
                        void Press(string name) => panel.Buttons[name].RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        Press("规划"); await Idle();
                        bool sameAsGame = ish.Districts.All(x => panel.CapOf(x.Slot).Text == (x.Cap > 0 ? x.Cap.ToString("N0") : ""));
                        Check("区块规划：切到规划 = 上限和游戏一样、没有改动、没有弹窗", panel.PlanMode && sameAsGame && panel.Plan.ChangedCount == 0 && !w.Modal.IsOpen && panel.PickerCard == null);
                        var tools = panel.Buttons["恢复现状"];
                        double toolsRight = tools.TranslatePoint(new System.Windows.Point(tools.ActualWidth, 0), cp.View).X;
                        var cardsNow = panel.Cards.ToList();
                        Check("区块规划：汇总卡和卡片都在页面里（1580×900 不出横向滚动）", toolsRight <= pageW + 0.5
                            && cardsNow.All(b => b.TranslatePoint(new System.Windows.Point(b.ActualWidth, 0), cp.View).X <= pageW + 0.5), $"汇总卡右边 {toolsRight:0} / 页宽 {pageW:0}");
                        // 点第 9 格的卡片 → 弹出这一格的设施选择（窗口内模态），金边「已选」的就是现状
                        void ClickUp(System.Windows.UIElement el) => el.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = System.Windows.UIElement.MouseLeftButtonUpEvent });
                        var card9 = panel.Cards.First(b => ((District)b.Tag).Slot == 8);
                        ClickUp(card9); await Idle();
                        System.Windows.Media.Brush Edge(System.Windows.Controls.Border t) => t.BorderBrush;
                        var chosen0 = panel.Tiles.Where(t => Edge(t) == Kit.B("Gold")).ToList();
                        var pc = panel.PickerCard;
                        bool inWindow = pc != null && pc.IsVisible && pc.ActualWidth > 900 && pc.TranslatePoint(new System.Windows.Point(0, 0), w).X >= 0
                            && pc.TranslatePoint(new System.Windows.Point(pc.ActualWidth, pc.ActualHeight), w).X <= w.ActualWidth && pc.TranslatePoint(new System.Windows.Point(0, pc.ActualHeight), w).Y <= w.ActualHeight;
                        // 现状的设施是升级线中间的一级（这一格是锻造场，上面还能建工房）时没有自己的块：没有金边，它的上一级标「升级」
                        var cur8 = DevPlan.Current(d8);
                        var curFac8 = panel.Plan.Fac(cur8.Fac);
                        bool curIsTop = cur8.Kind >= 0 && curFac8 != null && panel.Tops(d8, cur8.Kind).Any(f => f.Id == curFac8.Id);
                        Check("区块规划：点卡片 = 弹出这一格的设施选择（窗口里居中、放得下），卡片和地图同一格标金；现状是最高一级才有金边「已选」",
                            w.Modal.IsOpen && inWindow && panel.EditingSlot == 8 && panel.Map.Selected == 8 && card9.Background == Kit.B("HeadA")
                            && panel.Tiles.Count >= 6 && (curIsTop ? chosen0.Count == 1 && chosen0[0].Tag is DevPlan.Pick pk0 && pk0.Equals(cur8) : chosen0.Count == 0),
                            pc == null ? "没弹出" : $"弹窗 {pc.ActualWidth:0}×{pc.ActualHeight:0}（搭 {panel.LastBuildMs:0} ms + 排版 {w.Modal.LastLayoutMs:0} ms），{panel.Tiles.Count} 个设施，金边 {chosen0.Count}，现状 {curFac8?.Name}{(curIsTop ? "" : "（不是最高级）")}");
                        // 只列每条升级线能建到的最高一级：块里没有「下一级能直接建」的设施；弹窗里没有悬停提示
                        var tilePicks = panel.Tiles.Select(t => (DevPlan.Pick)t.Tag).ToList();
                        var opts8 = Enumerable.Range(0, 3).SelectMany(k => panel.Plan.Options(d8, k, true).Select(f => (k, f))).ToList();
                        bool Hides(RawFacility up, RawFacility f) => up.Pre == f.Id && (up.Cond == 0 || up.Cond == f.Cond);
                        int notTop = tilePicks.Count(p => opts8.Any(x => x.k == p.Kind && Hides(x.f, panel.Plan.Fac(p.Fac))));
                        int missingTop = opts8.Count(x => !opts8.Any(y => y.k == x.k && Hides(y.f, x.f)) && !tilePicks.Any(p => p.Kind == x.k && p.Fac == x.f.Id));
                        int tips = Descendants<System.Windows.FrameworkElement>(pc).Count(e => e.ToolTip != null);
                        var names8 = tilePicks.Select(p => panel.Plan.Fac(p.Fac)?.Name).ToList();
                        Check("区块规划：弹窗只列每条升级线能建到的最高一级（市、入会地、工匠馆、教会之类有下一级的不列；下一级要特产 / 别的条件才留），不弹悬停提示",
                            notTop == 0 && missingTop == 0 && tips == 0 && !names8.Contains("市") && !names8.Contains("工匠馆") && !names8.Contains("入会地")
                            && names8.Contains("铁炮锻造") && names8.Contains("工房") && !names8.Contains("教会"),
                            $"{panel.Tiles.Count} 块（全部能建 {opts8.Count}）：{string.Join(" ", names8)}；不是最高级 {notTop}，漏掉 {missingTop}，有提示的元素 {tips}");
                        // 费用：一级一级算（第 9 格现在是商业 · 锻造场）；要特产的排在每栏最上面
                        {
                            int Cost(string name, int kind, District at) => panel.Plan.CostOf(at, new DevPlan.Pick(kind, fac.First(f => f.IsDistrictFacility && f.Name == name).Id));
                            var blank = new District { Kind = District.Undeveloped, Cells = 40 };
                            var got = new[] { Cost("大圣堂", 2, blank), Cost("大圣堂", 2, d8), Cost("工房", 1, d8), Cost("兑币屋", 1, d8), Cost("市", 1, d8), Cost("锻造场", 1, d8), Cost("工匠馆", 2, d8) };
                            Check("区块费用：扩张 / 改类型 3,000 + 每级都付；升一级只付那级；同类型换线从第一级重来；现状不花钱",
                                got.SequenceEqual(new[] { 6000, 6000, 1500, 3000, 500, 0, 3500 }), string.Join(" / ", got));
                            bool top = Enumerable.Range(0, 3).All(k => { var col = tilePicks.Where(p => p.Kind == k).Select(p => panel.Plan.Fac(p.Fac).Resource >= 0).ToList(); return col.SequenceEqual(col.OrderByDescending(x => x)); });
                            Check("区块规划：弹窗里要特产的设施排在每栏最上面", top && tilePicks.Any(p => panel.Plan.Fac(p.Fac).Resource >= 0), string.Join(" ", names8));
                        }
                        // 下一块 / 上一块：换格不改规划
                        panel.Buttons["下一块"].RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Idle();
                        bool nextOk = panel.EditingSlot == 9 && w.Modal.IsOpen;
                        panel.Buttons["上一块"].RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Idle();
                        Check("区块规划：弹窗里 下一块 / 上一块 换格、不改规划", nextOk && panel.EditingSlot == 8 && panel.Plan.ChangedCount == 0);
                        // 点「工房」（商业 +4，原来锻造场 +2）：上限多 3 × 格数 × 2，弹窗关掉
                        var kobo = fac.First(f => f.Name == "工房");
                        var tile = panel.Tiles.FirstOrDefault(t => t.Tag is DevPlan.Pick q && q.Fac == kobo.Id);
                        if (tile != null) ClickUp(tile);
                        await Idle();
                        int want = d8.Cap + 3 * d8.Cells * (kobo.Self[1] - fac[d8.FacId].Self[1]);
                        Check("区块规划：点工房 = 换上并关弹窗，上限按公式变（+3 × 格数 × 2），卡片和合计更新", !w.Modal.IsOpen && panel.EditingSlot == null && panel.CapOf(8).Text == want.ToString("N0")
                            && panel.Plan.Totals()[1] == ish.CommercialMax + want - d8.Cap && panel.Plan.ChangedCount == 1, $"{panel.CapOf(8).Text} / 应为 {want:N0}");
                        // 地图上点第 9 格也弹出；Esc 关
                        panel.OpenPicker(8); await Idle();
                        bool koboChosen = panel.Tiles.Single(t => Edge(t) == Kit.B("Gold")).Tag is DevPlan.Pick ck && ck.Fac == kobo.Id;
                        w.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, System.Windows.PresentationSource.FromVisual(w), 0, System.Windows.Input.Key.Escape) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
                        await Idle();
                        Check("区块规划：再打开 = 换上的工房是金边「已选」；Esc 关弹窗", koboChosen && !w.Modal.IsOpen && panel.Map.Selected == null);
                        Check("区块规划：没选过优先顺序时按定位给默认（前线 = 兵舍 → 商业，后方 = 商业 → 石高，没标 = 合计）",
                            new DistrictPanel(ish, st, "front").Aim.Equals(new DevAim(2, 1)) && new DistrictPanel(ish, st, "rear").Aim.Equals(new DevAim(1, 0))
                            && new DistrictPanel(ish, st, null).Aim.Equals(DevAim.Total));
                        Check("区块选项：默认 = 铁炮·教会已传入，不限兵舍", st.PlanGated && !st.PlanLink);
                        Press("铁炮·教会已传入"); await Idle();
                        Press("一:合计"); Press("自动规划"); await Idle();
                        var tot = panel.Plan.Totals();
                        var condMet = ish.Districts.Select(x => x.FacId >= 0 ? fac[x.FacId].Cond : 0).Where(v => v != 0).ToList();
                        bool legal = ish.Districts.All(x => { var pk = panel.Plan.Picks[x.Slot]; var f = panel.Plan.Fac(pk.Fac); return f == null || f.Fits(pk.Kind) && (f.Resource < 0 || f.Resource == x.ResId) && (f.Cond == 0 || condMet.Contains(f.Cond)); });
                        bool allKinds = Enumerable.Range(0, 3).All(t => ish.Districts.Any(x => panel.Plan.Picks[x.Slot].Kind == t));
                        bool pinKept = panel.Anchors.SetEquals(new[] { 8 }) && panel.Plan.Picks[8].Fac == kobo.Id;
                        Check("区块规划：手选的工房锚定；自动「合计」= 搜遍、比现状大、每种至少一块、锚定的格不动、设施都合规",
                            panel.LastOutcome != null && tot.Sum() > ish.KokuMax + ish.CommercialMax + ish.BarrackMax && allKinds && legal && pinKept,
                            $"{tot[0]:N0} / {tot[1]:N0} / {tot[2]:N0}，锚定 {string.Join(",", panel.Anchors.Select(x => x + 1))}，{panel.LastOutcome?.Ms:0} ms");
                        // 锚定的不动，其余全由算法填：恢复现状 = 已建的设施全锚定，只填剩下的；全部解除 = 哪格都能改
                        Press("一:兵舍"); Press("自动规划"); await Idle();
                        Press("恢复现状"); await Idle();
                        var built = ish.Districts.Where(x => x.Kind >= 0 && x.FacId >= 0).Select(x => x.Slot).ToList();
                        bool restored = panel.Plan.ChangedCount == 0 && panel.Anchors.SetEquals(built);
                        Press("自动规划"); await Idle();
                        int kept8 = panel.Plan.Totals()[2];
                        bool stay = built.All(s => !panel.Plan.Changed(s)), filled = ish.Districts.Where(x => !built.Contains(x.Slot)).All(x => panel.Plan.Picks[x.Slot].Fac >= 0);
                        Press("全部解除"); Press("自动规划"); await Idle();
                        Check("区块规划：恢复现状再自动 = 已建的设施不动、只填剩下的格；全部解除再自动 = 哪格都能改",
                            restored && stay && filled && built.Count < ish.Districts.Count && panel.Plan.Totals()[2] > kept8, $"已建 {built.Count} 格，兵舍 {kept8:N0} → {panel.Plan.Totals()[2]:N0}");
                        // 换优先顺序、换选项都不动规划，点「自动规划」才排；「只留锚定」= 算法填的格变空白，锚定的还在
                        {
                            string Now() => string.Join(",", ish.Districts.Select(x => $"{panel.Plan.Picks[x.Slot].Kind}/{panel.Plan.Picks[x.Slot].Fac}"));
                            panel.OpenPicker(8); await Idle(); ClickUp(panel.Tiles.First(t => t.Tag is DevPlan.Pick q && q.Fac == kobo.Id)); await Idle();
                            Press("一:兵舍"); Press("自动规划"); await Idle();
                            var planned = Now();
                            Press("一:商业"); Press("二:兵舍"); Press("铁炮·教会已传入"); await Idle();
                            bool still = Now() == planned && panel.Aim.Equals(new DevAim(1, 2)) && !panel.Buttons.ContainsKey("其他方案");
                            Press("自动规划"); await Idle();
                            bool replanned = Now() != planned && panel.Plan.Picks[8].Fac == kobo.Id;
                            Press("只留锚定"); await Idle();
                            bool only = panel.Anchors.SetEquals(new[] { 8 }) && ish.Districts.All(x => x.Slot == 8 ? panel.Plan.Picks[8].Fac == kobo.Id : panel.Plan.Picks[x.Slot].Kind < 0) && !panel.Buttons["只留锚定"].IsEnabled;
                            Check("区块规划：换优先顺序 / 选项不动规划，点「自动规划」才排；「只留锚定」撤掉算法填的格、锚定的还在", still && replanned && only, $"{still} {replanned} {only}");
                            Press("铁炮·教会已传入"); Press("一:兵舍"); await Idle();
                        }
                        // 弹窗的排序跟着优先顺序：兵舍优先时，石高栏里给邻块兵舍加成的马借排在果树园前面（第 4 格连着三格兵舍）
                        Press("恢复现状"); await Idle();
                        panel.OpenPicker(3); await Idle();
                        var koku4 = panel.Tiles.Select(x => (DevPlan.Pick)x.Tag).Where(q => q.Kind == 0).Select(q => fac[q.Fac].Name).ToList();
                        w.Modal.Close(); await Idle();
                        Check("区块规划：弹窗按优先顺序排（兵舍优先时马借在果树园前面）", panel.Aim.First == 2 && koku4.IndexOf("马借") >= 0 && koku4.IndexOf("马借") < koku4.IndexOf("果树园"), string.Join(" ", koku4));
                        Press("清空规划"); await Idle();
                        bool cleared = panel.Anchors.Count == 0 && panel.Plan.Totals().All(v => v == 0) && ish.Districts.All(x => panel.Plan.Picks[x.Slot].Kind < 0)
                            && panel.CapOf(0).Text == "" ;
                        Press("一:兵舍"); Press("自动规划"); await Idle();
                        var totB = panel.Plan.Totals();
                        bool aimB = panel.Aim.Equals(new DevAim(2, 1));
                        // 换成商业 → 石高：商业满、多的格都给石高；第二优先再换成兵舍，商业还是满的、兵舍变多
                        Press("一:商业"); Press("自动规划"); await Idle();
                        var totC = panel.Plan.Totals();
                        bool aimC = panel.Aim.Equals(new DevAim(1, 0));
                        Press("二:兵舍"); Press("自动规划"); await Idle();
                        var totC2 = panel.Plan.Totals();
                        Check("区块规划：第一 / 第二优先：兵舍 → 商业、商业 → 石高、商业 → 兵舍，第一优先都到 9999、只溢出一点，多的格给第二优先",
                            aimB && aimC && new[] { totB[2], totC[1], totC2[1] }.All(v => v >= DevPlan.HardCap && v < DevPlan.HardCap + 600) && totC[0] > totC2[0] && totC2[2] > totC[2],
                            $"兵→商 {string.Join("/", totB)}；商→石 {string.Join("/", totC)}；商→兵 {string.Join("/", totC2)}");
                        Press("一:商业"); Press("自动规划"); await Idle();   // 第一优先没变：第二优先保持
                        if (panel.Buttons.ContainsKey("其他方案"))
                        {
                            var t0 = panel.Plan.Totals(); Press("其他方案"); await Idle();
                            var t1 = panel.Plan.Totals(); Press("其他方案"); await Idle();
                            int C(int v) => Math.Min(v, DevPlan.HardCap);
                            Check("区块规划：「备选」= 第一优先让一点、第二优先至少多两倍；再点换回来", C(t1[1]) < C(t0[1]) && C(t1[2]) - C(t0[2]) >= 2 * (C(t0[1]) - C(t1[1])) && panel.Plan.Totals().SequenceEqual(t0),
                                $"{string.Join("/", t0)} → {string.Join("/", t1)}");
                        }
                        // 兵舍不超过石高：超出石高的兵舍不算数，所以两项要一起上去；选项所有城共用、存进存档
                        Press("一:兵舍"); Press("自动规划"); await Idle();
                        Press("兵舍不超过石高"); Press("自动规划"); await Idle();
                        var tl = panel.Plan.Totals();
                        var elsewhere = st.Castles.First(k => k != ish && k.Districts.Count > 0);
                        var reopened = new Store();
                        Check("区块选项：开「兵舍不超过石高」再规划，石高和兵舍一起上去、几乎齐平；别的城、重开程序都沿用",
                            Math.Min(tl[0], tl[2]) > 5000 && Math.Abs(tl[0] - tl[2]) < 300 && new DistrictPanel(elsewhere, st, null).Aim.Link && reopened.PlanLink && !reopened.PlanGated,
                            string.Join("/", tl));
                        Press("兵舍不超过石高"); Press("铁炮·教会已传入"); await Idle();
                        var noPlans = DiskObj(); noPlans.Remove("district_plans"); Check("区块选项：改回默认后，除了区块规划，存档和原来一致", Json.Write(noPlans) == Json.Write((JObj)Json.Parse(original)));
                        Check("区块规划：清空规划 = 每格未规划、没有锚定；再自动「兵舍优先」从空白补全（搜遍、兵舍到 9999）",
                            cleared && panel.LastOutcome != null && totB[2] >= DevPlan.HardCap,
                            $"{totB[0]:N0} / {totB[1]:N0} / {totB[2]:N0}，{panel.LastOutcome?.Ms:0} ms");
                        Press("恢复现状"); await Idle();
                        Check("区块规划：恢复现状 = 没有改动的格、已建的锚定、合计回到游戏的上限", panel.Plan.ChangedCount == 0 && panel.Anchors.SetEquals(built) && panel.Plan.Totals().SequenceEqual(new[] { ish.KokuMax, ish.CommercialMax, ish.BarrackMax }));
                        // 恢复现状以后游戏里又改建了：重新打开这座城，规划跟着游戏走，不会把旧样子当成「改动」
                        int was8 = d8.FacId;
                        d8.FacId = kobo.Id;
                        var again = new DistrictPanel(ish, st, null);
                        bool follows = again.Plan.ChangedCount == 0 && again.Plan.Picks[8].Fac == kobo.Id;
                        d8.FacId = was8; st.ForgetRooms();
                        Check("区块规划：没动过的格跟着游戏走（游戏里改建后不算成改动）", follows);
                        Press("现状"); await Idle();
                        Check("区块规划：切回现状 = 没有设施面板", !panel.PlanMode && panel.Tiles.Count == 0);
                        w.GoBack(); await Idle();

                        // 地图标注（格号 + 类型、设施、特产）：全部城都不互相压住、不出地图
                        {
                            var hit = new List<string>(); int maps = 0;
                            foreach (var k in st.Castles.Where(k => k.Districts.Count(x => x.Poly.Count >= 3) > 0))
                            {
                                // 设施名按最长的三个字算（規劃後每格都有設施）
                                var m = new DistrictMap(k.Districts, DistrictPanel.MapHeight) { FacOf = x => "铁炮锻造" };
                                m.Measure(new System.Windows.Size(1500, 1000)); m.Arrange(new System.Windows.Rect(m.DesiredSize));
                                var bx = m.LabelBoxes(); maps++;
                                foreach (var p in bx) foreach (var q in bx)
                                    if (p.Key < q.Key) { var x = System.Windows.Rect.Intersect(p.Value, q.Value); if (!x.IsEmpty && x.Width > 1 && x.Height > 1) hit.Add($"{k.Name} {p.Key + 1}/{q.Key + 1} {x.Width:0}×{x.Height:0}"); }
                                foreach (var p in bx) if (p.Value.Left < 0 || p.Value.Top < 0 || p.Value.Right > m.DesiredSize.Width || p.Value.Bottom > m.DesiredSize.Height) hit.Add($"{k.Name} {p.Key + 1} 出界");
                            }
                            Check("区块地图：每格写设施名，全部城的标注不互相压住、不出地图（按四个字的设施名算）", hit.Count == 0, $"{maps} 座城，压住 {hit.Count}：{string.Join("；", hit.Take(12))}");
                        }

                        // 全部城里最挤的格（某一类能建的最多、效果说明最长）弹窗也不用滚动就看完全部设施
                        var facs = st.Tables.Facilities;
                        int Load(Castle k, District x)
                        {
                            var pl = new DevPlan(k.Districts, facs, null);
                            int worstCol = 0;
                            for (int t = 0; t < 3; t++)
                            {
                                var o = pl.Options(x, t, true);
                                var tops = o.Where(f => !o.Any(g => g.Pre == f.Id && (g.Cond == 0 || g.Cond == f.Cond))).ToList();
                                worstCol = Math.Max(worstCol, tops.Count * 10 + tops.Sum(f => f.Effects.Sum(e => e.Length)) / 20);
                            }
                            return worstCol;
                        }
                        // 特产会多解锁设施（特产：商业多六齋市、交易所，石高多特产市、機織所），所以每种特产（含没有特产）各挑最挤的一格都开一遍
                        var worst = st.Castles.Where(k => k.Districts.Count > 0 && k.Districts.All(x => x.Cells > 0))
                            .SelectMany(k => k.Districts.Select(x => (k, x)))
                            .GroupBy(p => p.x.Resource)
                            .Select(g => g.OrderByDescending(p => Load(p.k, p.x)).First())
                            .OrderByDescending(p => Load(p.k, p.x)).ToList();
                        var resAll = facs.Where(f => f.IsDistrictFacility && f.Resource >= 0).Select(f => facs[f.Resource].Name).Distinct().ToList();
                        var resMissing = resAll.Where(r => !worst.Any(p => p.x.Resource == r)).ToList();
                        var fit = new List<string>();
                        bool allFit = worst.Count > 0;
                        foreach (var (k, x) in worst.Take(deep ? 99 : 3))
                        {
                            w.ShowCastle(k); await Idle();
                            var cpk = (CastleDetailPage)w.Page("castle");
                            var pk = Descendants<DistrictPanel>(cpk.DistrictView).First();
                            if (!pk.PlanMode) { pk.Buttons["规划"].RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Idle(); pk = Descendants<DistrictPanel>(cpk.DistrictView).First(); }
                            pk.OpenPicker(x.Slot); await Idle();
                            var sv = pk.PickerCard == null ? null : Descendants<System.Windows.Controls.ScrollViewer>(pk.PickerCard).FirstOrDefault();
                            double over = sv == null ? -1 : sv.ScrollableHeight;
                            int maxCol = Enumerable.Range(0, 3).Max(t => pk.Tops(x, t).Count);
                            fit.Add($"{(x.Resource.Length > 0 ? x.Resource : "无特产")}：{k.Name} 第 {x.Slot + 1} 块 {pk.Tiles.Count} 种（一栏最多 {maxCol}）多出 {over:0} px，还空 {(pk.PickerCard.MaxHeight - pk.PickerCard.ActualHeight):0} px");
                            if (over != 0) allFit = false;
                            w.Modal.Close(); await Idle();
                            pk.Buttons["现状"].RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Idle();
                            w.GoBack(); await Idle();
                        }
                        Check("区块规划：每种特产最挤的格，弹窗都不用滚动就看完全部设施（1580×900）", allFit && resMissing.Count == 0,
                            string.Join("；", fit) + (resMissing.Count > 0 ? "；本局没有：" + string.Join("、", resMissing) : ""));
                    }
                }

                // ---------- 配队：读入 ----------
                Check("配队：读入存档里的全部配队", st.Squads.Count == Math.Max(1, (DiskObj().Arr("squads") ?? new List<object>()).Count), $"{st.Squads.Count} 队");
                Check("配队：每个配队都有唯一 id", st.Squads.Select(q => q.Id).Distinct().Count() == st.Squads.Count && st.Squads.All(q => !string.IsNullOrEmpty(q.Id)));

                // ---------- 部署 + 对账 ----------
                w.OnTab("deploy"); await Idle();
                Check("部署页：城池表列为 城池/人口/兵力/计划，总宽不超过 292",
                    string.Join("/", dep.Cols.Select(c => c.Title)) == "城池/人口/兵力/计划" && dep.Cols.Sum(c => c.Width) <= 292,
                    string.Join("/", dep.Cols.Select(c => c.Title)) + " = " + dep.Cols.Sum(c => c.Width));
                Check("部署页：城池表没有横向滚动", dep.Scroller != null && dep.Scroller.ScrollableWidth <= 0.5,
                    dep.Scroller == null ? "no scroller" : "scrollableWidth=" + dep.Scroller.ScrollableWidth);
                var planTable = ((DeployPage)w.Page("deploy")).PlanTable;
                Check("部署页：计划表没有横向滚动，最后一列是操作", planTable.Scroller != null && planTable.Scroller.ScrollableWidth <= 0.5 && planTable.Cols.Last().Key == "op");
                bool MineOf(Officer x) => st.PlayerCid == null || x.Force == st.PlayerCid;
                List<Officer> Here(Castle cc) => cc.Officers.Where(i => st.ByIdx.ContainsKey(i)).Select(i => st.ByIdx[i]).Where(x => x.InPlay && MineOf(x)).ToList();
                // 清空计划，从零搭一个
                st.Plan.Clear();
                var home = st.CastlesInScope().Where(cc => Here(cc).Count >= 5).OrderBy(cc => Here(cc).Count).First();
                var homeOffs = Here(home);
                var sq = Squad.New(st.NewSquadId(), "测试队");
                sq.Current.AddRange(homeOffs.Take(3).Select(x => x.Idx));
                st.Squads.Add(sq);
                st.PlaceSquad(sq, home.Idx);
                var rec = st.Reconcile();
                Check("对账：整队都在计划城 → 已到位", sq.Current.All(i => rec.Planned[i].Kind == ReconKind.Ok));
                // 计划外按目的地算：正在离开的不算，正在赶来的算
                int expExtra = homeOffs.Count(x => st.DestOf(x) == null || st.DestOf(x) == home) - 3
                             + st.Offs.Count(x => MineOf(x) && x.InPlay && st.DestOf(x) == home && st.CastleOfOfficer(x) != home);
                Check("对账：计划过的城里其他人 → 计划外（按目的地）", rec.Items.Count(i => i.Kind == ReconKind.Extra && i.Plan.Idx == home.Idx) == expExtra, $"{expExtra} 人");

                var other = st.CastlesInScope().First(cc => cc.Idx != home.Idx && Here(cc).Any(x => !x.OnRoad));
                var stray = Here(other).First(x => !x.OnRoad);
                st.PlanOf(home.Idx).Loose.Add(stray.Idx);
                rec = st.Reconcile();
                Check("对账：人在别的城 → 需调动（说明里写从哪调到哪）", rec.Planned[stray.Idx].Kind == ReconKind.Off && rec.Planned[stray.Idx].Note.Contains(other.Name) && rec.Planned[stray.Idx].Note.Contains(home.Name));

                var mover = st.Offs.FirstOrDefault(x => MineOf(x) && x.InPlay && x.Action.StartsWith("去") && st.Castles.Any(cc => "去" + cc.Name == x.Action));
                if (mover != null)
                {
                    var dest = st.Castles.First(cc => "去" + cc.Name == mover.Action);
                    st.PlanOf(dest.Idx).Loose.Add(mover.Idx);
                    rec = st.Reconcile();
                    Check("对账：命令是「去计划城」 → 调动中", rec.Planned[mover.Idx].Kind == ReconKind.Moving, mover.Name + " " + mover.Action);
                }
                else Check("对账：调动中（快照里没有正在调动的武将，跳过）", true);
                // 目的地优先：人还在计划城、但命令是去别处 → 在途（会离开）
                var leaver = st.Offs.FirstOrDefault(x => MineOf(x) && x.InPlay && st.DestOf(x) != null && st.CastleOfOfficer(x) != null && st.DestOf(x) != st.CastleOfOfficer(x) && !st.PlacesOf(x.Idx).Any());
                if (leaver != null)
                {
                    var at = st.CastleOfOfficer(leaver);
                    st.PlanOf(at.Idx).Loose.Add(leaver.Idx);
                    rec = st.Reconcile();
                    Check("对账：在计划城但正前往别处 → 在途（按目的地判断）", rec.Planned[leaver.Idx].Kind == ReconKind.Away && rec.Planned[leaver.Idx].Note.Contains(st.DestOf(leaver).Name), leaver.Name + " " + leaver.Action);
                    st.PlanOf(at.Idx).Loose.Remove(leaver.Idx);
                    Check("显示：移动中的人「实际所在」写成 所在→目的地", PlanKit.Where(st, leaver) == at.Name + "→" + st.DestOf(leaver).Name);
                }
                else Check("对账：目的地优先（快照里没有正在离开的武将，跳过）", true);

                {
                    // 移动、返回、出阵的人现在调不动：计划在别处 = 在途，写着往哪座城去，不进待办数；返回的就是回计划城 = 已到位
                    var backR = st.Offs.First(x => MineOf(x) && x.Action == "返回" && x.UnitLead < 0 && st.CastleOfOfficer(x) is Castle k && k != home && !st.PlacesOf(x.Idx).Any()); var ownR = st.CastleOfOfficer(backR);
                    var warR = st.Offs.First(x => MineOf(x) && x.UnitLead >= 0 && !x.Returning && x.InPlay && st.CastleOfOfficer(x) != home && !st.PlacesOf(x.Idx).Any());
                    int todoR = st.Reconcile().Issues; st.PlanOf(home.Idx).Loose.Add(backR.Idx); st.PlanOf(home.Idx).Loose.Add(warR.Idx); var recR = st.Reconcile(); var backI = recR.Planned[backR.Idx]; var warI = recR.Planned[warR.Idx];
                    Check("对账：正在返回、出阵的人计划在别处 → 在途，写明前往所属城 / 出阵去哪；算未到位，不算进待办数", backI.Kind == ReconKind.Away && backI.RoadText == "前往" + ownR.Name && PlanKit.ShortNote(backI) == backI.RoadText
                        && warI.Kind == ReconKind.Away && warI.RoadText == warR.UnitText && warI.RoadText.Length > 0 && recR.Issues == todoR && backI.IsIssue && recR.Items.All(i => i.Kind != ReconKind.Off || !i.O.OnRoad), $"{backI.Note}；{warI.Note}；待办 {todoR} → {recR.Issues}");
                    st.PlanOf(home.Idx).Loose.Remove(backR.Idx); st.PlanOf(home.Idx).Loose.Remove(warR.Idx); st.PlanOf(ownR.Idx).Loose.Add(backR.Idx);
                    Check("对账：正在返回计划城的人 → 已到位（所属就是那座城）", st.Reconcile().Planned[backR.Idx].Kind == ReconKind.Ok); st.PlanOf(ownR.Idx).Loose.Remove(backR.Idx);
                }
                var foreign = st.Offs.First(x => st.PlayerCid != null && x.Force >= 0 && x.Force != st.PlayerCid && x.InPlay);
                st.PlanOf(home.Idx).Loose.Add(foreign.Idx);
                rec = st.Reconcile();
                Check("对账：别的势力的人 → 不可用", rec.Planned[foreign.Idx].Kind == ReconKind.Missing && rec.Planned[foreign.Idx].Note.Contains("现属"));

                st.PlanOf(other.Idx).Loose.Add(sq.Current[0]);
                rec = st.Reconcile();
                Check("对账：同一人计划在两座城 → 冲突", rec.Planned[sq.Current[0]].Kind == ReconKind.Conflict);
                st.PlanOf(other.Idx).Loose.Remove(sq.Current[0]);

                // 目标阵容不进待办：人可能还在别处练级
                var far = st.CastlesInScope().Where(cc => cc.Idx != home.Idx && cc.Idx != other.Idx && Here(cc).Count > 0).SelectMany(cc => Here(cc)).First(x => !x.OnRoad && !st.PlacesOf(x.Idx).Any() && !st.InAnySquad().Contains(x.Idx));
                sq.Target.AddRange(sq.Current.Take(2));
                sq.Target.Add(far.Idx);
                rec = st.Reconcile();
                Check("对账：只在目标阵容里的人不进待办", !rec.Items.Any(i => i.Idx == far.Idx));
                // 候补随配队部署：在别的城 → 需调动
                sq.Bench.Add(far.Idx); sq.Target.Remove(far.Idx);
                rec = st.Reconcile();
                Check("对账：已部署配队的候补也要到位（在别处 → 需调动）", rec.Planned.TryGetValue(far.Idx, out var fb) && fb.Kind == ReconKind.Off && fb.Squad == sq);
                sq.Bench.Remove(far.Idx);
                rec = st.Reconcile();
                Check("对账：城的偏差计数 = 需调动 + 不可用（计划外不算）", rec.CastleIssues[home.Idx] == 2 && rec.Issues == rec.Items.Count(i => i.Kind == ReconKind.Off || i.Kind == ReconKind.Missing || i.Kind == ReconKind.Conflict));
                {
                    // 城池表「计划」= 「n队 m散」，哪组有人未到位那段标红；行首色条 红 = 有偏差，绿 = 全部到位，没计划不画
                    var dpg = (DeployPage)w.Page("deploy");
                    dpg.SetFilter("all"); await Idle();
                    Row HomeRow() => dep.Rows.FirstOrDefault(r => !r.IsSection && ((Castle)r.Tag).Idx == home.Idx);
                    var hr = HomeRow();
                    var hp = st.Plan[home.Idx];
                    // 本城此时：配队整队到位（「队」不红），散将里有调错城的和其他势力的人（「散」那段红，段号 1）
                    Check("部署页：城池表「计划」写 n队 m散，只标红有人未到位的那组；行首色条按偏差",
                        hr != null && hr.T[3] == hp.Squads.Count + "队 " + hp.Loose.Count + "散" && hr.K != null && hr.K[3] == "1" && hr.Stripe == "bad"
                        && dep.Rows.Where(r => !r.IsSection).All(r => (r.T[3] == Store.NoPlan) == (r.Stripe == null)
                                                                       && (r.Stripe == "bad") == rec.CastleIssues.ContainsKey(((Castle)r.Tag).Idx)),
                        hr == null ? "本城不在表里" : $"{hr.T[0]} 计划={hr.T[3]} K={hr.K?[3]} 条={hr.Stripe}");
                    dpg.SetFilter("issue"); await Idle();
                    var issueRows = dep.Rows.Where(r => !r.IsSection).ToList();
                    bool issueOk = issueRows.Count == rec.CastleIssues.Keys.Count(k => issueRows.Any(r => ((Castle)r.Tag).Idx == k)) && issueRows.All(r => r.Stripe == "bad") && HomeRow() != null;
                    dpg.SetFilter("plan"); await Idle();
                    bool planOk = dep.Rows.Where(r => !r.IsSection).All(r => r.T[3] != Store.NoPlan) && HomeRow() != null;
                    var homeSec = st.RoleOf(home) == "front" ? DeployPage.SecFront : st.RoleOf(home) == "rear" ? DeployPage.SecRear : DeployPage.SecNone;
                    dpg.ToggleSection(homeSec); await Idle();
                    bool shut = HomeRow() == null && dep.Rows.Any(r => r.IsSection && r.Id == homeSec && r.Section.StartsWith("▸"));
                    dpg.ToggleSection(homeSec); await Idle();
                    bool reopen = HomeRow() != null;
                    dpg.SetFilter("all"); await Idle();
                    // 吸顶段标题：滚到中间，顶上那行所在段的标题贴在表头下面；滚回最顶上不显示（真的标题行就在那）
                    var sv = dep.Scroller;
                    var shownNow = dep.Shown.ToList();
                    int lastSec = shownNow.FindLastIndex(r => r.IsSection);
                    bool stickyOk = true; string stickyInfo = "";
                    if (sv != null && shownNow.Count(r => r.IsSection) >= 2 && lastSec > 4)
                    {
                        double h = dep.RowHeight;
                        sv.ScrollToVerticalOffset(3 * h + 5); await Idle();
                        var first = dep.StickyRow;
                        sv.ScrollToVerticalOffset((lastSec + 2) * h); await Idle();
                        var second = dep.StickyRow;
                        sv.ScrollToVerticalOffset(0); await Idle();
                        var atTop = dep.StickyRow;
                        stickyOk = first != null && first.Id == shownNow.First(r => r.IsSection).Id
                                   && second != null && second.Id == shownNow[lastSec].Id && atTop == null
                                   && shownNow.Where(r => r.IsSection).All(r => r.Style == (r.Id == DeployPage.SecFront ? "front" : r.Id == DeployPage.SecRear ? "rear" : "plain"))
                                   && dep.Rows.Where(r => !r.IsSection).All(r => r.Style == null);
                        stickyInfo = $"行高 {h:0.##}：{first?.Id} → {second?.Id} → 顶 {atTop?.Id ?? "无"}";
                    }
                    Check("部署页：城池行不再按定位染色，段标题前线金 / 后方蓝；滚动时当前段标题吸顶", stickyOk, stickyInfo);
                    {
                        // 未标段：临时把一座前线城取消定位（只改内存里的集合，不经 SetRole，不写存档），三段配色各不相同
                        var fx = st.CastlesInScope().FirstOrDefault(cc => st.RoleOf(cc) == "front");
                        bool fileSame0 = true; string secInfo = "没有前线城，跳过";
                        bool threeOk = true;
                        if (fx != null)
                        {
                            var disk0 = Disk();
                            st.FrontIds.Remove(fx.Idx);
                            dpg.RefreshCastles(); await Idle();
                            // 先抄下来：表格会把行对象借给下次刷新的内容，还原后再读就不是这一刻的段标题了
                            var heads = dep.Shown.Where(r => r.IsSection).Select(r => (r.Id, r.Style, r.Section)).ToList();
                            st.FrontIds.Add(fx.Idx);
                            dpg.RefreshCastles(); await Idle();
                            fileSame0 = Disk() == disk0;
                            threeOk = heads.Select(r => r.Style).SequenceEqual(new[] { "front", "plain", "rear" }.Where(x => x != "rear" || heads.Any(r => r.Id == DeployPage.SecRear)))
                                      && heads.Any(r => r.Id == DeployPage.SecNone && r.Section.Contains("未标"));
                            // 三种样式的文字色也各不相同（同一套 SectionFg）
                            threeOk &= new[] { RowView.SectionFg("front"), RowView.SectionFg("plain"), RowView.SectionFg("rear") }.Select(x => ((System.Windows.Media.SolidColorBrush)x).Color).Distinct().Count() == 3;
                            secInfo = string.Join(" / ", heads.Select(r => r.Id + "=" + r.Style));
                        }
                        Check("部署页：未标段灰色，和前线金、后方蓝各不相同（临时取消定位，不写存档）", threeOk && fileSame0, secInfo);
                    }
                    Check("部署页：城池表筛选 有偏差 / 有计划，点段标题折叠 / 展开", issueOk && planOk && shut && reopen,
                        $"偏差 {issueRows.Count} 座 · 有计划 {planOk} · 折叠 {shut} · 展开 {reopen}");
                }

                st.PlaceSquad(sq, other.Idx);
                Check("部署：一个配队只能在一座城（挂到新城会从原城撤下）", !st.Plan[home.Idx].Squads.Contains(sq.Id) && st.Plan[other.Idx].Squads.Contains(sq.Id));
                st.PlaceSquad(sq, home.Idx);

                // 校验：一个人只能在一个当前；在当前里不能当散将；反之散将不能进当前
                var sq2 = Squad.New(st.NewSquadId(), "测试队2");
                st.Squads.Add(sq2);
                int c0 = sq.Current[0];
                Check("校验：已在别的当前阵容 → 不能再进当前（目标 / 未部署的候补可以）",
                    st.CheckJoin(sq2, "current", c0) != null && st.CheckJoin(sq2, "target", c0) == null && st.CheckJoin(sq2, "bench", c0) == null);
                Check("校验：在当前阵容里 → 不能作为散将", st.CheckLoose(c0, other.Idx) != null && st.CheckLoose(far.Idx, other.Idx) == null);
                Check("校验：已是散将 → 不能进当前", st.CheckJoin(sq2, "current", stray.Idx) != null);
                // 变暗规则：sq 已部署、sq2 没部署；far 只在目标，c1 只在没部署配队的当前，b0 = 没部署配队的候补，b1 = 已部署配队的候补
                sq2.Target.Add(far.Idx);
                var fresh = st.CorpsMembers().Select(x => x.Idx).Where(i => !st.InAnySquad().Contains(i) && st.LooseCastle(i) == null).Take(3).ToList();
                int c1 = fresh[0], b0 = fresh[1], b1 = fresh[2];
                sq2.Current.Add(c1); sq2.Bench.Add(b0); sq.Bench.Add(b1);
                var sCur = st.TeamStrike("current"); var sTgt = st.TeamStrike("target"); var sPlan = st.InAnyPlan();
                Check("变暗（加入当前）：任何配队的当前 / 候补 + 散将变暗，只在目标里的不变暗",
                    sCur.Contains(c0) && sCur.Contains(c1) && sCur.Contains(b0) && sCur.Contains(b1) && sCur.Contains(stray.Idx) && !sCur.Contains(far.Idx));
                Check("变暗（加入目标）：任何配队的目标 / 候补变暗，只在当前里的不变暗",
                    sTgt.Contains(far.Idx) && sTgt.Contains(b0) && sTgt.Contains(b1) && !sTgt.Contains(c1));
                Check("变暗（部署页）：所有配队的当前（含没部署的）+ 已部署配队的候补 + 散将；没部署配队的候补、只在目标的不算",
                    sPlan.Contains(c0) && sPlan.Contains(c1) && sPlan.Contains(b1) && sPlan.Contains(stray.Idx) && !sPlan.Contains(b0) && !sPlan.Contains(far.Idx));

                // 武将详情「所属配队 / 部署」：每个阵容一行，可移出
                sq2.Target.Add(c1);
                var c1o = st.ByIdx[c1];
                var plr = OfficerDetailPage.PlanRows(st, c1o);
                Check("武将详情：所属配队 / 部署 每个阵容一行（当前 + 目标 = 两行，没部署写「未部署」，目标写「—」）",
                    plr.Count == 2 && plr[0].T[1] == "当前" && plr[0].T[2] == "未部署" && plr[1].T[1] == "目标" && plr[1].T[2] == "—" && plr.All(r => r.T.Last() == "移出" && r.T[4].Length > 0),
                    string.Join(" | ", plr.Select(r => string.Join(",", r.T))));
                var spr = OfficerDetailPage.PlanRows(st, stray);
                Check("武将详情：散将一行写部署的城", spr.Any(r => r.T[1] == "散将" && r.T[2] == home.Name));
                bool td0 = st.TeamDirty, dd0 = st.DeployDirty;
                st.TeamDirty = st.DeployDirty = false;
                w.ShowOfficer(c1o); await Idle();
                var odp2 = (OfficerDetailPage)w.Page("officer");
                bool plShown = odp2.Plans.Rows.Count == 2 && odp2.Plans.Visibility == System.Windows.Visibility.Visible;
                odp2.RemovePlan(odp2.Plans.Rows.First(r => r.T[1] == "目标")); await Idle();
                Check("武将详情：点「移出」只拿掉那个阵容，立即存档",
                    plShown && !sq2.Target.Contains(c1) && sq2.Current.Contains(c1) && odp2.Plans.Rows.Count == 1 && !st.TeamDirty
                    && !((JObj)DiskObj().Arr("squads").Last()).Arr("target").Select(x => (int)Json.ToLong(x)).Contains(c1));
                w.ShowOfficer(stray); await Idle();
                odp2.RemovePlan(odp2.Plans.Rows.First(r => r.T[1] == "散将")); await Idle();
                Check("武将详情：移出散将 = 撤出部署", !st.PlanOf(home.Idx).Loose.Contains(stray.Idx) && !st.DeployDirty && !odp2.Plans.Rows.Any(r => r.T[1] == "散将"),
                    $"loose={st.PlanOf(home.Idx).Loose.Contains(stray.Idx)} dirty={st.DeployDirty} rows=[{string.Join(" | ", odp2.Plans.Rows.Select(r => string.Join(",", r.T)))}] cur={w.Current.Officer?.Name}/{stray.Name}");
                st.PlanOf(home.Idx).Loose.Add(stray.Idx);
                w.Navigate(new PageState("list", "list")); await Idle();   // 「武将」页签回到列表（页签会记住上次的详情页）
                st.TeamDirty = td0; st.DeployDirty = dd0;
                sq.Bench.Remove(b1);
                st.Squads.Remove(sq2);

                // 页面能画出来
                st.TeamDirty = st.DeployDirty = true;
                ((DeployPage)w.Page("deploy")).RefreshCastles(); await Idle();
                w.OnTab("dispatch"); await Idle();
                var disp = ((DispatchPage)w.Page("dispatch")).Table;
                Check("调动明细：按类型分段列出待办", disp.Rows.Any(r => r.Id == "h" + (int)ReconKind.Off) && disp.Rows.Any(r => r.Id == "h" + (int)ReconKind.Extra) && disp.Rows.Count(r => !r.IsSection) == rec.Items.Count);
                w.OnTab("team"); await Idle();
                var squadList = ((TeamPage)w.Page("team")).SquadTable;
                st.ActiveSquadId = sq.Id; ((TeamPage)w.Page("team")).RefreshAll(); await Idle();
                var squadView = squadList.List.View as System.Windows.Controls.GridView;
                Check("配队页：配队列留 4 字、部署于留 5 字（部署于更宽）",
                    squadList.Cols[0].Width < squadList.Cols[1].Width && squadView != null && squadView.Columns[0].Width < squadView.Columns[1].Width,
                    $"{squadView?.Columns[0].Width:0.#} / {squadView?.Columns[1].Width:0.#}");

                {
                    // 输入框提示文字（Tag）不和光标重叠：空框里光标在文字起点，提示文字要在它右边留出空（筛选弹窗的搜索框就是这种）
                    var tb = new System.Windows.Controls.TextBox { Tag = "搜索：原文 / 拼音 / 首字母", Width = 240 };
                    var holder = new System.Windows.Controls.StackPanel();
                    holder.Children.Add(tb);
                    holder.Measure(new System.Windows.Size(300, 60)); holder.Arrange(new System.Windows.Rect(0, 0, 300, 60)); holder.UpdateLayout();
                    var ph = tb.Template?.FindName("ph", tb) as System.Windows.FrameworkElement;
                    double phX = ph != null ? ph.TranslatePoint(new System.Windows.Point(0, 0), tb).X : double.NaN;
                    double caretX = tb.GetRectFromCharacterIndex(0).X;
                    Check("输入框：Padding 只算一次，提示文字在光标右边 3–8px，不压在第一个字上", ph != null && ph.Visibility == System.Windows.Visibility.Visible && phX - caretX >= 3 && phX - caretX <= 8 && caretX <= tb.Padding.Left + 6,
                        $"光标 x={caretX:0.#}，提示文字 x={phX:0.#}");
                }

                // ---------- 保存 ----------
                before = DiskObj();
                st.PersistSquads();
                after = DiskObj();
                Check("保存配队：写入新配队，只动 squads / active_squad", !st.TeamDirty && ((JObj)after.Arr("squads").Last()).Str("id") == sq.Id
                    && after.Keys.Where(k => k != "squads" && k != "active_squad").All(k => before.Has(k) && J(after[k]) == J(before[k])));
                before = DiskObj();
                st.PersistDeployPlan();
                after = DiskObj();
                Check("保存部署：写入 deploy_plan", after.Obj("deploy_plan") != null && !st.DeployDirty);
                Check("保存部署：只写 deploy_plan，其它字段不动", after.Keys.Where(k => k != "deploy_plan").All(k => before.Has(k) && J(after[k]) == J(before[k])));
                var planJson = J(after["deploy_plan"]);
                st.ResetDeployPlanFromDisk();
                st.ResetSquadsFromDisk();
                Check("读回：配队与部署和保存前一致", J(DiskObj()["deploy_plan"]) == planJson && st.SquadById(sq.Id)?.Current.SequenceEqual(sq.Current) == true && st.Plan[home.Idx].Loose.Contains(stray.Idx));
                sq = st.SquadById(sq.Id);
                sq.Bench.Add(homeOffs[3].Idx); st.TeamDirty = true;
                before = DiskObj();
                st.PersistSquads();
                after = DiskObj();
                Check("保存配队：只写 squads / active_squad", after.Keys.Where(k => k != "squads" && k != "active_squad").All(k => J(after[k]) == J(before[k])) && ((JObj)after.Arr("squads").Last()).Arr("bench").Count == 1);

                // ---------- 成长经验 / 条件码 ----------
                bool Eq(int[] x, params int[] y) => x != null && x.SequenceEqual(y);
                {
                    // 数字等宽：「1」窄、粗体宽都不影响上下对齐；同一列的个位对齐
                    double Wide8(string s, System.Windows.FontWeight w8) => Glyphs.Of(s, Parts.NumFont, 15.5, w8, System.Windows.Media.Brushes.White, 1, even: true).Width; var two8 = new[] { "81", "89", "11", "70" }.SelectMany(s => new[] { Wide8(s, System.Windows.FontWeights.Normal), Wide8(s, System.Windows.FontWeights.SemiBold) }).Distinct().ToList();
                    var ends8 = new List<string>(); w.OnTab("deploy"); await Idle();
                    foreach (var (t8, k8) in new[] { (((DeployPage)w.Page("deploy")).CastleTable, "pop"), (((DeployPage)w.Page("deploy")).CastleTable, "troops") })
                    {
                        int c8 = t8.ColIndex(k8); var len8 = t8.Rows.Where(r => !r.IsSection).Max(r => r.T[c8].Length); if (((HeaderVm)((System.Windows.Controls.GridView)t8.List.View).Columns[c8].Header).Digits != len8) ends8.Add(k8);
                    }
                    Check("表格数字：每个数字一样宽，数字列按最长的那个数对齐个位", two8.Count == 1 && ends8.Count == 0, string.Join("/", two8) + " " + string.Join("、", ends8));
                }
                {
                    var tones = Enumerable.Range(1, 20).Select(g => ((System.Windows.Media.SolidColorBrush)GrowFgConv.Of(g)).Color).ToList(); int Rich(System.Windows.Media.Color c) => Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B));
                    Check("成长值颜色：1 到 19 越高金色越浓，每一级都不同；练满（+20）是绿的", Enumerable.Range(1, 18).All(i => Rich(tones[i]) > Rich(tones[i - 1])) && tones.Take(19).All(c => c.R > c.G) && tones[19].G > tones[19].R);
                }
                Check("条件码：初期 / 智略+20 / 统武+16 / 四维+15 / 女性版 / 无效",
                    Eq(StaticData.NeedOf(0), 0, 0, 0, 0) && Eq(StaticData.NeedOf(9), 0, 0, 20, 0) && Eq(StaticData.NeedOf(15), 16, 16, 0, 0)
                    && Eq(StaticData.NeedOf(18), 0, 0, 16, 16) && Eq(StaticData.NeedOf(21), 15, 15, 15, 15) && Eq(StaticData.NeedOf(43), 15, 15, 15, 15)
                    && StaticData.NeedOf(0xFF) == null);
                Check("条件码：读自游戏的条件表（44 条，四维中档 +9，22 起女性）",
                    st.Tables.Conditions.Count == 44 && Eq(StaticData.NeedOf(20), 9, 9, 9, 9) && Eq(StaticData.NeedOf(42), 9, 9, 9, 9)
                    && StaticData.NeedOf(44) == null && st.S.ConditionShort(20) == "四维+9" && st.S.ConditionShort(42) == "四维+9　女"
                    && st.Tables.Conditions.Take(22).All(x => !x.Female) && st.Tables.Conditions.Skip(22).All(x => x.Female),
                    $"{st.Tables.Conditions.Count} 条，20 = {st.S.ConditionShort(20)}");
                var mats = st.Offs.FirstOrDefault(x => x.Name == "松永久秀");
                if (mats != null && mats.Exp[0] > 0)
                {
                    Check("成长：松永久秀 1308/1673/1594/1050 → +13/+16/+15/+10，当前 95/83/108/100",
                        mats.Exp.SequenceEqual(new[] { 1308, 1673, 1594, 1050 }) && mats.Grow(0) == 13 && mats.Grow(3) == 10 && mats.Now(0) == 95 && mats.Now(2) == 108 && mats.ToNext(0) == 92);
                    var pr = StaticData.Progress(mats, 21);   // 四维 +15：统 13→差2，政 10→差5
                    Check("进度：四维+15 尚缺 7 点 / 642 经验", !pr.ok && pr.points == 7 && pr.exp == (1500 - 1308) + (1500 - 1050), $"{pr.points} 点 {pr.exp} 经验");
                    w.OnTab("list"); await Idle();
                    var lt = ((OfficerListPage)w.Page("list")).Table;
                    var mrow = lt.Rows.First(r => r.Tag == mats);
                    Check("属性基准：格子显示 82，小字 +13", mrow.T[1] == "82" && mrow.G[1] == "+13");
                    lt.Filters["lead"] = new HashSet<string> { "82" };
                    w.SetStatMode(true); await Idle();
                    mrow = lt.Rows.First(r => r.Tag == mats);
                    Check("属性当前：格子显示 95、不再带 +13 小字，四维筛选被清掉", mrow.T[1] == "95" && string.IsNullOrEmpty(mrow.G[1]) && !lt.Filters.ContainsKey("lead"),
                        $"{mrow.T[1]} [{mrow.G[1]}] filt={lt.Filters.ContainsKey("lead")} page={w.Current.Page}");
                    w.SetStatMode(false); await Idle();
                }
                else Check("成长：快照没有成长经验（旧快照），跳过", true);

                // ---------- 培养目标 ----------
                var trainee = st.CorpsMembers().First(x => x.InPlay && st.Marked.Contains(x.Idx) && st.S.GrowthById.TryGetValue(x.Growth, out var gg) && gg.Skills.Count > 1);
                var tgt = st.S.GrowthById[trainee.Growth].Skills.OrderByDescending(x => x.val % 22).First();
                before = DiskObj();
                st.SetGrowthGoal(trainee.Growth, tgt.skill);
                after = DiskObj();
                var gl = st.GoalOf(trainee);
                Check("培养：类型默认目标立即保存，只写 training", after.Obj("training")?.Obj("growth") != null && after.Keys.Where(k => k != "training").All(k => J(after[k]) == J(before[k])));
                Check("培养：武将沿用类型默认，进度与条件一致", gl != null && !gl.Own && gl.Skill == tgt.skill && gl.Ok == StaticData.Progress(trainee, tgt.val).ok);
                var own = st.S.GrowthById[trainee.Growth].Skills.First(x => x.skill != tgt.skill);
                st.SetOfficerGoal(trainee.Idx, own.skill);
                Check("培养：武将单独目标优先", st.GoalOf(trainee)?.Skill == own.skill && st.GoalOf(trainee).Own);
                st.SetOfficerGoal(trainee.Idx, Store.NoGoal);
                Check("培养：不培养 = 没有目标", st.GoalOf(trainee) == null && st.GoalText(trainee) == "不培养");
                st.SetOfficerGoal(trainee.Idx, null);
                st.GrowthGoal.Clear(); st.OfficerGoal.Clear();
                st.ResetTrainingFromDisk();
                Check("培养：读回与保存一致", st.GrowthGoal.TryGetValue(trainee.Growth, out var back) && back == tgt.skill && !st.OfficerGoal.ContainsKey(trainee.Idx));
                w.OnTab("train"); await Idle();
                var tp = (TrainPage)w.Page("train");
                tp.Types.Select("g" + trainee.Growth); await Idle();
                Check("培养页：成员表只列该类型本势力已标记武将", tp.Members.Rows.Count(r => !r.IsSection) == st.CorpsMembers().Count(x => x.Growth == trainee.Growth && x.InPlay && st.Marked.Contains(x.Idx)));
                {
                    // 四维列 = 目标专长的「已有成长点/需要」，不要求的维留空，和 Goal 的差点数对得上
                    var bad = tp.Members.Rows.Where(r => !r.IsSection && r.Tag is Officer).Where(r =>
                    {
                        var oo = (Officer)r.Tag; var gg = st.GoalOf(oo);
                        var need = gg != null && gg.Reachable ? StaticData.NeedOf(gg.Cond) : null;
                        int gap = 0;
                        for (int k = 0; k < 4; k++)
                        {
                            string want = need == null || need[k] == 0 ? "" : oo.Grow(k) + "/" + need[k];
                            if (r.T[2 + k] != want) return true;
                            if (need != null) gap += Math.Max(0, need[k] - oo.Grow(k));
                        }
                        return gg != null && gg.Reachable && gap != gg.Points;
                    }).Count();
                    Check("培养页：四维列 = 目标专长的已有/需要，差值之和 = 差的点数", bad == 0, bad + " 行不符");

                    var fracBad = 0; bool hasPartialExp = false;
                    foreach (var r in tp.Members.Rows)
                    {
                        if (r.IsSection || !(r.Tag is Officer oo) || r.Frac == null || r.Frac.Length <= 5) continue;
                        var need = st.GoalOf(oo) is Goal gg && gg.Reachable ? StaticData.NeedOf(gg.Cond) : null;
                        for (int k = 0; k < 4; k++)
                        {
                            double want = need == null ? 0 : StaticData.Fraction(oo, need[k], k);
                            if (Math.Abs(r.Frac[2 + k] - want) > 1e-9) fracBad++;
                            if (need != null && need[k] > 0 && oo.Exp[k] % 100 != 0 && r.Frac[2 + k] > 0) hasPartialExp = true;
                        }
                    }
                    Check("培养页：四维进度条按经验值给小数进度（未满 100 经验也计）", fracBad == 0 && hasPartialExp, "不符 " + fracBad);
                }
                {
                    // 名字下的培养细条按属性分段：段数 = 目标要求的属性数，每段 = 那一项的进度
                    int segBad = 0, multi = 0;
                    foreach (var oo in st.CorpsMembers())
                    {
                        var gg = st.GoalOf(oo);
                        if (gg == null || !gg.Reachable) continue;
                        var rr = new Row(); TeamPage.Train(st, rr, oo);
                        var need = StaticData.NeedOf(gg.Cond);
                        var ks = Enumerable.Range(0, 4).Where(k => need[k] > 0).ToList();
                        if (ks.Count > 1) multi++;
                        if (rr.ProgParts == null || rr.ProgParts.Length != ks.Count
                            || ks.Select((k, j) => Math.Abs(rr.ProgParts[j] - (gg.Ok ? 1 : StaticData.Fraction(oo, need[k], k)))).Any(d => d > 1e-9)) segBad++;
                    }
                    Check("培养细条：按要求的属性分段（每段一项）", segBad == 0 && multi > 0, $"多属性 {multi} 人，不符 {segBad}");
                }
                var unmarked = st.CorpsMembers().FirstOrDefault(x => !st.Marked.Contains(x.Idx) && st.GrowthGoal.ContainsKey(x.Growth));
                Check("培养：没标记的武将不参与（类型有默认目标也不算）", unmarked == null || st.GoalOf(unmarked) == null);
                w.OnTab("team"); await Idle();
                var team = (TeamPage)w.Page("team");
                team.RefreshAll(); await Idle();
                var used = st.TeamStrike("bench");
                var mine = new HashSet<int>(st.ActiveSquad.All());
                Check("配队页：已标记武将不含本队成员，练成标绿、已入别队 / 已部署变暗，两者叠加", team.Pool.Rows.Count > 0 &&
                    team.Pool.Rows.Where(r => !r.IsSection).All(r => !mine.Contains(((Officer)r.Tag).Idx) && r.Style == TeamPage.PoolStyle(used.Contains(((Officer)r.Tag).Idx), st.GoalOf((Officer)r.Tag)?.Ok == true)) &&
                    TeamPage.PoolStyle(true, true) == "dim-done" && TeamPage.PoolStyle(false, true) == "done");
                Check("配队页：变暗的沉底", team.Pool.Shown.Where(r => !r.IsSection).SkipWhile(r => r.Style == null || !r.Style.StartsWith("dim")).All(r => r.Style != null && r.Style.StartsWith("dim")));
                var asq = st.ActiveSquad;
                var tgtLeft = asq.Target.Where(i => !asq.Current.Contains(i)).ToList();
                int tgtIn = asq.Target.Count - tgtLeft.Count;
                Check("配队页：本队三段 = 当前 / 目标 / 候补（空段不显示标题），目标里已在当前的人并入当前段、不重复列",
                    team.Lineups.Rows.Count(r => r.IsSection) == new[] { asq.Current, tgtLeft, asq.Bench }.Count(l => l.Count > 0) &&
                    team.Lineups.Rows.Count(r => !r.IsSection) == asq.Current.Concat(asq.Target.Where(i => !asq.Current.Contains(i))).Concat(asq.Bench).Count(st.ByIdx.ContainsKey) &&
                    !team.Lineups.Rows.Any(r => r.Id.StartsWith("t") && asq.Current.Contains(((Officer)r.Tag).Idx)));
                {
                    var curHead = team.Lineups.Rows.FirstOrDefault(r => r.IsSection && r.Id == "sc");
                    Check("配队页：目标并入当前时，当前段标题写明合并了几个（目标全在当前时不出目标标题）",
                        tgtIn == 0 || (curHead != null && curHead.Section.Contains($"其中 {tgtIn} 人也是目标")
                                       && (tgtLeft.Count > 0 || !team.Lineups.Rows.Any(r => r.IsSection && r.Id == "st"))),
                        curHead?.Section);
                    var sv = team.Lineups.Scroller;
                    Check("配队页：上表放得下时不出滚动条（按实际内容补高）",
                        sv != null && sv.ScrollableHeight <= 0.5 && sv.ComputedVerticalScrollBarVisibility != System.Windows.Visibility.Visible,
                        $"行 {team.Lineups.Shown.Count}，表高 {team.Lineups.List.ActualHeight:0}，还能滚 {sv?.ScrollableHeight:0.#}");
                }
                {
                    // 人数不限：当前阵容能加到 4 人以上（测完还原）
                    var extra = st.Marked.Where(i => !asq.All().Contains(i) && st.CheckJoin(asq, "current", i) == null).Take(Math.Max(0, 4 - asq.Current.Count)).ToList();
                    var cur0 = asq.Current.ToList();
                    foreach (var i in extra) team.ClickLineup(new Row { Tag = st.ByIdx[i] }, "current");
                    bool over3 = extra.Count == 0 || asq.Current.Count >= 4;
                    asq.Current.Clear(); asq.Current.AddRange(cur0);
                    st.PersistSquads(); team.RefreshAll(); await Idle();
                    Check("配队页：当前 / 目标人数不限（能加到 4 人以上）", over3, $"加了 {extra.Count} 人");
                }
                team.Lineups.ToggleSort("lead"); await Idle();
                Check("配队页：点上面表头，下面的已标记武将一起排序、列宽一致", team.Pool.SortStack == team.Lineups.SortStack && team.Pool.SortStack.Count > 0 &&
                    team.Pool.Shown.Where(r => r.Style == null).Select(r => ((Officer)r.Tag).Shown(0)).SequenceEqual(team.Pool.Shown.Where(r => r.Style == null).Select(r => ((Officer)r.Tag).Shown(0)).OrderByDescending(x => x)) &&
                    Math.Abs(team.Pool.List.View is System.Windows.Controls.GridView pv && team.Lineups.List.View is System.Windows.Controls.GridView lv ? pv.Columns[0].Width - lv.Columns[0].Width : 99) < 0.5);
                team.Lineups.Reset(); await Idle();
                {
                    // 行内「当前 / 目标 / 候补」：点 = 加入并亮起，亮着再点 = 移出，每次都立即存档
                    var pr = team.Pool.Rows.Where(r => !r.IsSection).FirstOrDefault(r => r.Style == null || r.Style == "done");
                    if (pr != null)
                    {
                        var po = (Officer)pr.Tag;
                        team.ClickLineup(pr, "target"); await Idle();
                        var lr = team.Lineups.Rows.FirstOrDefault(r => r.Tag == po);
                        bool added = st.ActiveSquad.Target.Contains(po.Idx) && lr != null && lr.Role == "lu-t";
                        if (lr != null) team.ClickLineup(lr, "target");
                        await Idle();
                        Check("配队页：行内按钮 点 = 加入并亮起，亮着再点 = 移出", added && !st.ActiveSquad.Target.Contains(po.Idx) && team.Pool.Rows.Any(r => r.Tag == po));
                    }
                }
                {
                    // 撤销：加入目标 → 提示条带「撤销」→ 撤销后存档逐字节回到之前；再点一次不会乱退别的键
                    var ur = team.Pool.Rows.Where(r => !r.IsSection).FirstOrDefault(r => r.Style == null || r.Style == "done");
                    if (ur != null)
                    {
                        var uo = (Officer)ur.Tag;
                        await Idle();
                        var disk0 = Disk();
                        team.ClickLineup(ur, "target"); await Idle();
                        bool offered = w.ToastBar.OffersUndo && Disk() != disk0 && st.ActiveSquad.Target.Contains(uo.Idx);
                        // 撤销只还原这一步动过的键：中途别的键被改了也留着
                        var ext = DiskObj(); ext["zz_external"] = "x"; File.WriteAllText(path, J(ext).Replace("\n", "\r\n"), new UTF8Encoding(false));
                        w.UndoLast(); await Idle();
                        bool kept = DiskObj().Has("zz_external");
                        var back2 = DiskObj(); back2.Remove("zz_external");
                        File.WriteAllText(path, J(back2).Replace("\n", "\r\n"), new UTF8Encoding(false));
                        Check("撤销：改动立即存档，提示条给「撤销」；撤销只还原那一步动过的内容", offered && kept && Disk() == disk0 && !st.ActiveSquad.Target.Contains(uo.Idx) && !w.ToastBar.OffersUndo,
                            $"给了撤销 {offered}，别的键留着 {kept}，还原 {Disk() == disk0}");
                    }
                }
                {
                    // 切「基准 / 当前」不写存档：提示条不该给「撤销」（以前会带上更早那步的撤销）
                    st.PersistField("zz_probe", 1L); await Task.Delay(650);
                    w.SetStatMode(true); await Idle(); bool wrong = w.ToastBar.OffersUndo;
                    w.SetStatMode(false); await Idle();
                    w.UndoLast(); await Idle();
                    Check("撤销：没写存档的操作不给「撤销」", !wrong && !DiskObj().Has("zz_probe"));
                {
                    w.OnTab("team"); await Idle();
                    { double hTeam = w.ToolBarHeight; bool backA = w.CanBack; w.ShowOfficer((Officer)((TeamPage)w.Page("team")).Pool.Shown.First(r => r.Tag is Officer).Tag); await Idle(); double hOff = w.ToolBarHeight; bool backB = w.CanBack; w.GoBack(); w.Navigate(new PageState("castles", "allcastles")); await Idle(); double hList = w.ToolBarHeight; w.OnTab("team"); await Idle();
                      Check("页面：没有筛选可放的页不留空行，返回按钮在顶栏、能退时才亮", hTeam < 15 && hOff < 15 && hList > 30 && !backA && backB, $"{hTeam} {hOff} {hList}"); }
                    // 「移除标记」：下表那行消失，选中下一个；本队的人移除标记后还在队里。不为它占一列
                    var teamP = (TeamPage)w.Page("team"); var file1 = Disk(); var pool = teamP.Pool.Shown.Where(r => !r.IsSection).ToList();
                    void Press() => teamP.UnmarkBtn.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    var gone = (Officer)pool[1].Tag; var nextId = pool[2].Id; teamP.Pool.Select(pool[1].Id); Press(); await Idle(); bool dropped = !st.Marked.Contains(gone.Idx) && !new Store().Marked.Contains(gone.Idx) && teamP.Pool.Shown.Count(r => !r.IsSection) == pool.Count - 1 && teamP.Pool.Selected?.Id == nextId;
                    w.UndoLast(); await Idle(); bool undone = teamP.Pool.Shown.Count(r => !r.IsSection) == pool.Count && Disk() == file1;
                    var mate = teamP.Lineups.Shown.First(r => r.Tag is Officer x && st.Marked.Contains(x.Idx)); var who = (Officer)mate.Tag; teamP.Lineups.Select(mate.Id); Press(); await Idle();
                    bool stays = st.ActiveSquad.All().Contains(who.Idx) && !st.Marked.Contains(who.Idx) && !teamP.UnmarkBtn.IsEnabled; w.UndoLast(); await Idle();
                    Check("配队页：「移除标记」按钮，那行消失、接着选中下一个；本队的人不会因此离队；能撤销；不占一列", teamP.Pool.ColIndex("mark") < 0 && dropped && undone && stays && Disk() == file1, $"{gone.Name} / {who.Name}");
                    {
                        // 按住拖动换配队：右边面板每换一个就跟着变，不等停手；空下来先备好的和现做的一样
                        var kept0 = ((System.Windows.Controls.ScrollViewer)teamP.Panel.Child).Content; bool inStep = true; var walk = teamP.SquadTable.Rows.Where(r => ((Squad)r.Tag).All().Any(st.ByIdx.ContainsKey)).Take(8).ToList();
                        var backTo = teamP.SquadTable.Rows.First(r => r.Id == st.ActiveSquadId); foreach (var r in walk.Concat(Enumerable.Reverse(walk)).Append(backTo)) { teamP.SquadTable.DragTo(r); PageKit.FrameRefresh.FlushAll(); var tq = (Squad)r.Tag; inStep &= teamP.Panel.Current?.Idx == tq.Current.Concat(tq.Bench).Concat(tq.Target).First(st.ByIdx.ContainsKey) && teamP.Panel.Buttons.ContainsKey("标记"); }
                        teamP.SquadTable.EndDragForTest(); await Idle(); Check("配队页：拖动换配队时右侧面板跟着每一步变，不等停手；控件不重建", inStep && ReferenceEquals(kept0, ((System.Windows.Controls.ScrollViewer)teamP.Panel.Child).Content), $"走了 {walk.Count * 2} 步"); file1 = Disk();
                    }
                    {
                        // 右下角：保存 = 核对并记下这一点，重置 = 回到那一点；不点也已经存盘
                        void Click(System.Windows.Controls.Button b) => b.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        string Plans() { var d = DiskObj(); return Json.Write(d["squads"]) + (d.Has("deploy_plan") ? Json.Write(d["deploy_plan"]) : ""); }
                        var bar = teamP.Saves; Click(bar.Save); await Idle(); bool same0 = Disk() == file1 && !bar.Reset.IsEnabled && bar.StateText.StartsWith("已保存"); var at0 = Plans();
                        var victim = st.Squads.First(q => st.SquadCastle(q) != null && q.Deployed().Any()); var vc = st.CastleByIdx(st.SquadCastle(victim).Value); string vid = victim.Id;
                        Acts.Unplace(w, victim); await Idle(); st.Squads.Remove(st.SquadById(vid)); st.TeamDirty = true; Acts.Commit(w, "删除"); await Idle();
                        bool auto = Plans() != at0 && !DiskObj().Arr("squads").OfType<JObj>().Any(x => x.Str("id") == vid) && bar.Reset.IsEnabled; var gone0 = Plans(); string says = bar.StateText + " / " + bar.Reset.ToolTip;
                        // 关掉再打开（重新从文件读）：保存点还在，照样能重置
                        var reopen = new Store(); bool later = reopen.PointSaved && reopen.PointAt == st.PointAt && reopen.SincePoint().Equals(st.SincePoint()) && reopen.ResetToPoint() && Plans() == at0 && reopen.Undo() && Plans() == gone0;
                        var pf = UserData.SavePointPath; var pt = System.IO.File.ReadAllText(pf); System.IO.File.WriteAllText(pf, "{坏"); var torn = new Store(); bool safe = !torn.PointSaved && torn.SincePoint() == (0, 0) && System.IO.File.ReadAllText(pf) == "{坏"; System.IO.File.WriteAllText(pf, pt);
                        Check("右下角「重置」：关掉再打开，还能回到上次保存；保存点文件坏了当作没点过，不碰存档", later && safe && Plans() == gone0, $"{later} {safe}　{System.IO.Path.GetFileName(pf)}");
                        // 关窗口：有改动先问；三个选项；撤销记录留到下次；存档之后变过就不用它
                        {
                            int left = 0; var leaving = w.Leaving; w.AskOnClose = true; w.Leaving = () => left++; CloseCard Ask() { w.Close(); return w.Modal.Card as CloseCard; }
                            var a1 = Ask(); await Idle(); bool asks = a1 != null && w.IsVisible && w.Modal.IsOpen; w.Modal.Close(); await Idle(); bool stays1 = left == 0 && w.IsVisible;
                            var a2 = Ask(); Click(a2.Later); await Idle(); var whole = System.IO.File.ReadAllText(UserData.DataPath); st.Leave(); var next = new Store(); bool later1 = left == 1 && Plans() == gone0 && next.CanUndo && next.SincePoint().Equals(st.SincePoint()) && next.Undo() && Plans() != gone0;
                            System.IO.File.WriteAllText(UserData.DataPath, whole); bool stale; { var f9 = Json.Parse(System.IO.File.ReadAllText(UserData.UndoPath)) as JObj; f9["for"] = "别的内容"; var keep9 = System.IO.File.ReadAllText(UserData.UndoPath); System.IO.File.WriteAllText(UserData.UndoPath, Json.Write(f9)); stale = !new Store().CanUndo; System.IO.File.WriteAllText(UserData.UndoPath, keep9); }
                            w.NotLeaving(); var a3 = Ask(); Click(a3.Reset); await Idle(); bool reset1 = left == 2 && Plans() == at0; w.UndoLast(); await Idle();
                            w.NotLeaving(); var a4 = Ask(); Click(a4.Save); await Idle(); bool save1 = left == 3 && Plans() == gone0 && st.SincePoint() == (0, 0); System.IO.File.WriteAllText(pf, pt); st.ReloadPoint(); w.Modal.Close(); w.NotLeaving(); w.AskOnClose = false; w.Leaving = leaving; await Idle();
                            Check("关闭窗口：有改动先问「保存 / 重置 / 下次继续」，Esc 不关；撤销记录留到下次，存档换过就作废", asks && stays1 && later1 && stale && reset1 && save1 && Plans() == gone0, $"{asks} {stays1} {later1} {stale} {reset1} {save1}");
                        }
                        Click(bar.Reset); await Idle(); bool back0 = Plans() == at0 && st.SquadCastle(st.SquadById(vid)) == vc.Idx && !bar.Reset.IsEnabled && Json.Write(new Store().UserDataObj["squads"]) == Json.Write(st.UserDataObj["squads"]);
                        w.UndoLast(); await Idle(); bool undo0 = Plans() == gone0 && bar.Reset.IsEnabled; Click(bar.Save); await Idle(); bool kept = !bar.Reset.IsEnabled && Plans() == gone0;
                        for (int i = 0; i < 2 && Plans() != at0; i++) { w.UndoLast(); await Idle(); } Click(bar.Save); await Idle();
                        Check("右下角「保存」「重置」：改动照样自动存盘；重置回到上次保存，配队和部署都回来，还能撤销；没改动时「重置」点不了", same0 && auto && back0 && undo0 && kept && Plans() == at0, $"{same0} {auto} {back0} {undo0} {kept} {Plans() == at0}　{says}");
                        file1 = Disk();
                        // 窗口窄到右侧面板收起时，两个按钮挪到中间那栏底下，仍在页面右下角
                        double wide0 = w.Width; var spots = new List<string>(); bool corner = true;
                        foreach (var width in new[] { 1300.0, wide0 })
                        {
                            w.Width = width; await Idle();
                            foreach (var key in new[] { "deploy", "team" })
                            {
                                w.OnTab(key); await Idle(); var saveBar = key == "team" ? teamP.Saves : ((DeployPage)w.Page(key)).Saves; var pg = (System.Windows.FrameworkElement)w.Page(key).View;
                                if (!saveBar.IsVisible) { corner = false; spots.Add($"{width:0} {key} 看不见"); continue; }
                                var p1 = saveBar.Save.TranslatePoint(new System.Windows.Point(saveBar.Save.ActualWidth, saveBar.Save.ActualHeight), pg); double dx = pg.ActualWidth - p1.X, dy = pg.ActualHeight - p1.Y;
                                corner &= dx >= -0.5 && dx < 24 && dy >= -0.5 && dy < 24; spots.Add($"{width:0} {key} 距右 {dx:0} 距底 {dy:0}");
                            }
                        }
                        Check("右下角「保存」「重置」：窗口宽窄都在页面右下角", corner && Math.Abs(w.Width - wide0) < 1, string.Join("，", spots));
                    }
                    // 旧版的习惯：下表双击 = 编入选定的那段，上表双击 = 移出，回车 = 详情；选哪段，下表就按哪段变暗沉底
                    bool ways = true; string seen = "";
                    foreach (var dest in new[] { "current", "target", "bench" })
                    {
                        teamP.SetDest(dest); await Idle(); var strike = st.TeamStrike(dest); var shown = teamP.Pool.Shown.Where(r => !r.IsSection).ToList();
                        bool dims = shown.All(r => (r.Style ?? "").StartsWith("dim") == strike.Contains(((Officer)r.Tag).Idx)) && shown.SkipWhile(r => !(r.Style ?? "").StartsWith("dim")).All(r => r.Style.StartsWith("dim")); seen += $" {dest} 变暗 {shown.Count(r => (r.Style ?? "").StartsWith("dim"))}";
                        var one = shown.First(r => !(r.Style ?? "").StartsWith("dim")); var oo2 = (Officer)one.Tag; teamP.Pool.DoubleClick(one); await Idle(); bool joined = st.ActiveSquad.Lineup(dest).Contains(oo2.Idx) && new Store().ActiveSquad.Lineup(dest).Contains(oo2.Idx);
                        var lr2 = teamP.Lineups.Shown.First(r => r.Tag == oo2); bool stay2 = w.Current.Page == "team"; teamP.Lineups.DoubleClick(lr2); await Idle(); bool left2 = !st.ActiveSquad.All().Contains(oo2.Idx), back2 = teamP.Pool.Shown.Any(r => r.Tag == oo2); ways &= dims && joined && stay2 && left2 && back2 && w.Current.Page == "team"; if (!(dims && joined && stay2 && left2 && back2)) seen += $"（{st.ActiveSquad.Name} {oo2.Name} 变暗对 {dims} 编入 {joined} 留在页 {stay2} 移出 {left2} 回下表 {back2}）";
                    }
                    var ent = teamP.Pool.Shown.First(r => !r.IsSection); teamP.Pool.PressEnter(ent); await Idle(); bool det = w.Current.Page == "officer" && w.Current.Officer == ent.Tag; w.GoBack(); await Idle();
                    Check("配队页：双击编入选定的一段 / 移出，回车看详情；下表按选定的一段变暗沉底", ways && det && Disk() == file1, $"{seen.Trim()}　回车 {det} 存档还原 {Disk() == file1}");
                }
                }
                {
                    // 部署页：行尾按钮 + 武将面板 + 从别处直接打开某座城
                    var dpp = (DeployPage)w.Page("deploy");
                    {
                        // 双击：不在计划内的加入，散将移出，配队标题 = 撤下整队；回车看详情
                        var dc = st.Castles.First(k => k.Force == st.PlayerCid && k.Officers.Any(i => st.ByIdx[i].InPlay && st.ByIdx[i].Force == k.Force && st.LooseCastle(i) == null && st.CheckLoose(i, k.Idx) == null)); var f2 = Disk(); w.OnTab("deploy"); await Idle(); dpp.Activate(dc); dpp.Render(null); await Idle();
                        var rowA = dpp.PlanTable.Shown.FirstOrDefault(r => (r.Id[0] == 'a' || r.Id[0] == 'x') && st.CheckLoose(((Officer)r.Tag).Idx, dc.Idx) == null); bool d1 = false, d2 = false, d3 = true, d4 = false; string how = dc.Name;
                        if (rowA != null) { var offA = (Officer)rowA.Tag; dpp.PlanTable.DoubleClick(rowA); await Idle(); d1 = st.LooseCastle(offA.Idx) == dc.Idx; var lr3 = dpp.PlanTable.Shown.First(r => r.Id == "l" + offA.Idx); dpp.PlanTable.PressEnter(lr3); await Idle(); d4 = w.Current.Page == "officer"; w.GoBack(); await Idle(); dpp.PlanTable.DoubleClick(dpp.PlanTable.Shown.First(r => r.Id == "l" + offA.Idx)); await Idle(); d2 = st.LooseCastle(offA.Idx) == null; how += " " + offA.Name; }
                        var ds = st.Squads.FirstOrDefault(q => st.SquadCastle(q) != null); if (ds != null) { dpp.Activate(st.CastleByIdx(st.SquadCastle(ds).Value)); dpp.Render(null); await Idle(); dpp.PlanTable.DoubleClickSection(dpp.PlanTable.Shown.First(r => r.Id == "q" + ds.Id)); await Idle(); d3 = st.SquadCastle(ds) == null; w.UndoLast(); await Idle(); d3 &= st.SquadCastle(st.SquadById(ds.Id)) != null; how += " " + ds.Name; }
                        Check("部署页：双击加入 / 移出 / 撤下整队，回车看详情", d1 && d2 && d3 && d4, $"{how} {d1} {d2} {d3} {d4}");
                    }
                    {
                        w.OnTab("deploy"); await Idle(); bool same = true; var was = dpp.Active; var f3 = Disk();
                        var trip = dpp.CastleTable.Shown.Where(r => !r.IsSection).Take(12).ToList();
                        foreach (var r in trip.Append(trip.First(x => ((Castle)x.Tag).Idx == was.Idx || x == trip[0]))) { dpp.CastleTable.DragTo(r); PageKit.FrameRefresh.FlushAll(); var top = dpp.PlanTable.Rows.Select(x => x.Tag).OfType<Officer>().FirstOrDefault(); same &= dpp.Panel.Current?.Idx == top?.Idx; }
                        dpp.CastleTable.EndDragForTest(); await Idle(); Check("部署页：拖动换城时右侧面板跟着每一步变，是右表第一个人", same && Disk() == f3, $"走了 {trip.Count} 步");
                    }
                    {
                        // 「选一座城，放一支队，换下一座」：放好立刻归到「已部署」，队数、人数跟着变；计划表的高度、滚到哪都不动
                        w.OnTab("deploy"); await Idle(); var file7 = Disk(); var bad7 = new List<string>(); dpp.Choose(null, false); await Idle();
                        var free7 = st.Squads.Where(q => st.SquadCastle(q) == null && q.Deployed().Any() && !q.Deployed().Any(i => st.LooseCastle(i) != null)).Take(2).Select(q => q.Id).ToList();
                        var empty7 = st.Castles.Where(k => k.Force == st.PlayerCid && (!st.Plan.TryGetValue(k.Idx, out var kp7) || kp7.IsEmpty)).Take(3).ToList();
                        double Low7() { w.UpdateLayout(); return dpp.Pool.TranslatePoint(new System.Windows.Point(0, 0), w).Y; }
                        void To7(Castle k) { dpp.CastleTable.Select(k.Id); w.UpdateLayout(); }
                        To7(empty7[0]); await Idle(); double y7 = Low7(); string Part7(Table t, string id) { string at = null; foreach (var r in t.Shown) { if (r.IsSection) at = r.Section; else if (r.Id == id) return at; } return null; }
                        int open7 = st.Squads.Count(q => st.SquadCastle(q) == null); double off7 = dpp.SquadTable.Scroller.VerticalOffset;
                        dpp.SquadTable.DoubleClick(dpp.SquadTable.Shown.First(r => r.Id == free7[0])); await Idle();
                        if (st.SquadCastle(st.SquadById(free7[0])) != empty7[0].Idx) bad7.Add("双击没放进选中的城"); if (Part7(dpp.SquadTable, free7[0])?.Contains("已部署") != true || !dpp.SquadTable.Shown[0].Section.Contains($"未部署　{open7 - 1} 队")) bad7.Add("放好后没有马上归到已部署"); if (Math.Abs(dpp.SquadTable.Scroller.VerticalOffset - off7) > 0.5) bad7.Add("放好后列表自己滚了"); if (Math.Abs(Low7() - y7) > 0.5) bad7.Add("放好后下面的名单跳了");
                        var row7 = dpp.SquadTable.Shown.First(r => r.Id == free7[0]); if (row7.Style != "dim" || row7.T[1] != empty7[0].Name) bad7.Add("放好的那行没变暗、没写城名");
                        To7(empty7[1]); await Idle();
                        // 选一支队：下面只列它的人；按钮写清是部署还是从别处调来
                        dpp.SquadTable.Select(free7[1]); await Idle(); var sq7 = st.SquadById(free7[1]); if (!dpp.Pool.Shown.Select(r => ((Officer)r.Tag).Idx).OrderBy(i => i).SequenceEqual(sq7.Deployed().Concat(sq7.Target).Distinct().Where(st.ByIdx.ContainsKey).OrderBy(i => i))) bad7.Add("名单不是这支队的人");
                        if (dpp.PlaceBtn.Content as string != "部署到 " + empty7[1].Name) bad7.Add("按钮：" + dpp.PlaceBtn.Content); dpp.SquadTable.Select(free7[0]); await Idle(); if (dpp.PlaceBtn.Content as string != "从 " + empty7[0].Name + " 调来") bad7.Add("按钮：" + dpp.PlaceBtn.Content);
                        dpp.PlaceBtn.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Idle(); if (st.SquadCastle(st.SquadById(free7[0])) != empty7[1].Idx || dpp.PlaceBtn.IsVisible) bad7.Add("没调过来");
                        // 两张表同一套列；编制写队名或散将，没到位的跟着「→ 城」
                        if (!dpp.PlanTable.Cols.Select(k => k.Title).SequenceEqual(dpp.Pool.Cols.Select(k => k.Title))) bad7.Add("两张表的列不一样"); int pc7 = dpp.PlanTable.ColIndex("plan");
                        foreach (var r in dpp.PlanTable.Shown.Where(r => !r.IsSection && r.Tag is Officer)) { var (to7, in7) = st.DeployOf((Officer)r.Tag); if (r.T[pc7].Contains(Rows.Arrow) != (to7 != null && !in7)) bad7.Add("编制没写清到没到位：" + r.T[0] + " " + r.T[pc7]); }
                        // 散将：双击加入就归到已部署，再双击移出
                        dpp.Choose(null, false); To7(empty7[2]); await Idle(); var man7 = dpp.Pool.Shown.First(r => !r.IsSection && r.T.Last() == "加入"); string id7 = man7.Id; int who7 = ((Officer)man7.Tag).Idx;
                        dpp.Pool.DoubleClick(man7); await Idle(); if (st.LooseCastle(who7) != empty7[2].Idx || Part7(dpp.Pool, id7)?.Contains("已部署") != true || dpp.Pool.Shown.First(r => r.Id == id7).T.Last() != "移出") bad7.Add("散将没加进来，或者没归到已部署");
                        To7(empty7[0]); await Idle(); if (dpp.Pool.Shown.First(r => r.Id == id7).T.Last() != "调来") bad7.Add("在别的城当散将的，按钮应是「调来」"); To7(empty7[2]); await Idle();
                        dpp.Pool.DoubleClick(dpp.Pool.Shown.First(r => r.Id == id7)); await Idle(); if (st.LooseCastle(who7) != null) bad7.Add("散将没移出");
                        w.UndoLast(); w.UndoLast(); w.UndoLast(); w.UndoLast(); await Idle(); if (free7.Any(i => st.SquadCastle(st.SquadById(i)) != null) || st.LooseCastle(who7) != null) bad7.Add("撤销没回到原样");
                        // 配队搜索：队名、成员名、城名都行；回车选中第一支；清空就回来
                        var find7 = Descendants<System.Windows.Controls.TextBox>((System.Windows.FrameworkElement)dpp.View).First(b => (b.Tag as string)?.StartsWith("配队 /") == true); int whole7 = dpp.SquadTable.Shown.Count(r => !r.IsSection);
                        async Task<List<string>> Ask7(string q) { find7.Text = q; await Idle(); return dpp.SquadTable.Shown.Where(r => !r.IsSection).Select(r => r.Id).ToList(); }
                        var deep7 = st.Squads.First(q => q.Deployed().Count() > 5); var mate7 = st.ByIdx[deep7.Deployed().Last()]; var there7 = st.Squads.First(q => st.SquadCastle(q) != null);
                        if (whole7 != st.Squads.Count || !(await Ask7(deep7.Name)).Contains(deep7.Id) || !(await Ask7(mate7.Name)).Contains(deep7.Id) || !(await Ask7(st.CastleByIdx(st.SquadCastle(there7).Value).Name)).Contains(there7.Id) || (await Ask7("没有这支队")).Count != 0) bad7.Add("配队搜索不对"); await Ask7("");
                        if (dpp.SquadTable.ActualWidth > 180) bad7.Add($"配队列占了 {dpp.SquadTable.ActualWidth:0}，宽度该留给主表");
                        double Col7(Table t, string k) => ((System.Windows.Controls.GridView)t.List.View).Columns[t.ColIndex(k)].Width; if (Col7(dpp.SquadTable, "name") < 78) bad7.Add("四个字的队名写不全");
                        foreach (var k in new[] { "name", "lead", "valor", "intel", "politics", "growth", "tactic", "plan" }) if (Math.Abs(Col7(dpp.PlanTable, k) - Col7(dpp.Pool, k)) > 0.5) bad7.Add($"上下两张表没对齐：{k} {Col7(dpp.PlanTable, k)} / {Col7(dpp.Pool, k)}");
                        // 现在用不了的人不混在「未部署」里
                        dpp.Choose(null, false); await Idle(); string part7 = null; foreach (var r in dpp.Pool.Shown) { if (r.IsSection) { part7 = r.Id; continue; } var o7 = (Officer)r.Tag; bool can7 = o7.InPlay && !o7.Held && o7.Force == st.PlayerCid; if (part7 == "po" && !can7 || part7 == "pa" && can7) bad7.Add($"{o7.Name} 分错段"); }
                        // 两张武将表的列上下对齐，窗口窄到面板刚好还在时也不挤
                        double w7 = w.Width; foreach (double x7 in new[] { w7, 1456 }) { w.Width = x7; await Idle(); foreach (var k7 in new[] { dpp.PlanTable, dpp.Pool }) bad7.AddRange(k7.CutWords().Where(x => !x.StartsWith("编制")).Select(x => $"{x7:0} 宽：{x}")); if (!dpp.Panel.IsVisible) bad7.Add($"{x7:0} 宽时面板不该收起"); }
                        w.Width = w7; await Idle();
                        Check("部署页：常驻的配队和武将名单，双击就放进选中的城；放好立刻归到已部署；选一支队只看它的人", bad7.Count == 0, string.Join("；", bad7));
                    }
                    var tc = st.CastlesInScope().First(k => (!st.Plan.TryGetValue(k.Idx, out var kp) || kp.IsEmpty) && k.Officers.Any(i => st.ByIdx.TryGetValue(i, out var ko) && ko.InPlay && st.CheckLoose(i, k.Idx) == null));
                    w.ShowDeploy(tc); await Idle();
                    bool opened = w.Current.Page == "deploy" && dpp.Active?.Idx == tc.Idx;
                    var ar = dpp.PlanTable.Rows.First(r => !r.IsSection && st.CheckLoose(((Officer)r.Tag).Idx, tc.Idx) == null);
                    var ao = (Officer)ar.Tag;
                    bool word = ar.T.Last() == "加入";
                    await Idle();
                    dpp.OnOp(ar); await Idle();
                    bool inPlan = st.PlanOf(tc.Idx).Loose.Contains(ao.Idx) && DiskObj().Obj("deploy_plan").Has(tc.Idx.ToString());
                    var lr2 = dpp.PlanTable.Rows.First(r => r.Id == "l" + ao.Idx);
                    var op2 = lr2.T.Last();   // 表格会借用行对象，先抄下来
                    dpp.OnOp(lr2); await Idle();
                    Check("部署页：打开指定的城；行尾「加入」/「移出」立即生效并存档，右侧面板跟着", opened && word && inPlan && op2 == "移出" && !st.PlanOf(tc.Idx).Loose.Contains(ao.Idx) && dpp.Panel.Current != null,
                        $"{tc.Name} · {ao.Name} · {opened} {word} {inPlan}");
                }
                {
                    // 总览：地图上每座城都有位置，卡片 = 需调动的人按目的城归组
                    w.OnTab("map"); await Idle();
                    var hm = (HomePage)w.Page("map"); hm.ShowSide("todo"); var hr2 = st.Reconcile();
                    var offs2 = hr2.Items.Where(i => i.Kind == ReconKind.Off && i.Plan != null).ToList();
                    Check("总览：待办卡片 = 需调动的人，按目的城归组；在途的单独一段", hm.Cards.Sum(k => k.Value.Count) == offs2.Count && hm.Cards.All(k => k.Value.All(i => i.Plan.Idx == k.Key && !i.O.OnRoad)) && hm.OnWay.Count == hr2.Items.Count(i => i.Kind == ReconKind.Away), $"{offs2.Count} 人 / {hm.Cards.Count} 城");
                    var on = st.Castles.Where(k => k.Districts.Count > 0).ToList();
                    hm.Map.FitAll(); w.UpdateLayout();
                    var miss2 = on.Where(k => hm.Map.HitCastle(hm.Map.PointOf(k))?.Idx != k.Idx).ToList();
                    Check("总览：地图画出全部城，点哪座是哪座", hm.Map.Count == on.Count && miss2.Count == 0, $"{hm.Map.Count} 座，点错 {miss2.Count}");
                    // 调动线是开关：打开画出和对账一致的人数，关上就没有
                    void Tap() => hm.MoveChip.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    int line0 = hm.Map.Moves.Count; Tap(); int line1 = hm.Map.Moves.Sum(m => m.N), want1 = hr2.Items.Count(i => (i.Kind == ReconKind.Off || i.Kind == ReconKind.Moving) && i.Plan != null && i.Actual != null && i.Plan != i.Actual); Tap();
                    Check("地图：「调动线」点了才画，再点收起，人数和对账一致", line0 == 0 && line1 == want1 && want1 > 0 && hm.Map.Moves.Count == 0, $"{line1} 人");
                    var squadAt = st.Plan.First(p => p.Value.Squads.Count > 0); var tagC = st.CastleByIdx(squadAt.Key); var tag0 = st.DeployTag(tagC, hr2, false); var tagAll = st.DeployTag(tagC, hr2, true);
                    Check("地图：城名旁边写部署到这里的配队和散将人数，「部署」图层配队写全", tag0.text.StartsWith(st.SquadById(squadAt.Value.Squads[0]).Name) && squadAt.Value.Squads.All(i => tagAll.text.Contains(st.SquadById(i).Name)) && st.Plan.Where(p => p.Value.Loose.Count > 0).All(p => st.DeployTag(st.CastleByIdx(p.Key), hr2, true).text.EndsWith(p.Value.Loose.Count + "散"))
                        && st.Castles.Where(k => !st.Plan.ContainsKey(k.Idx)).All(k => st.DeployTag(k, hr2, true).text == ""), tag0.text + " / " + tagAll.text);
                    {
                        // 筛选：本城 / 分城、前线 / 后方、部署情况；同组只亮一个，几组叠加；图、右边的表、开关上的数是同一批城
                        void Tick(string k8) => hm.Tick(k8); HoverMenu Of8(string k8) => hm.Sieve[k8 == "main" || k8 == "sub" ? "种类" : k8 == "front" || k8 == "rear" ? "定位" : "部署"];
                        bool Sq(Castle c) => st.Plan.TryGetValue(c.Idx, out var p8) && p8.Squads.Count > 0; bool Lo(Castle c) => st.Plan.TryGetValue(c.Idx, out var p8) && p8.Loose.Count > 0; var own8 = st.Castles.Where(c => c.Force == st.PlayerCid).ToList(); var bad8 = new List<string>();
                        w.OnTab("map"); hm.SetLayer("role"); hm.ShowSide("castles"); await Idle(); hm.Map.FitOwn(); int all8 = hm.Map.Said().Count; long face0 = hm.Map.Shot(true).px.Aggregate(17L, (h8, v8) => h8 * 31 + v8);
                        foreach (var (keys, want8) in new (string[], Func<Castle, bool>)[] { (new[] { "main" }, c => c.IsMain), (new[] { "sub" }, c => !c.IsMain), (new[] { "squad" }, Sq), (new[] { "loose" }, c => Lo(c) && !Sq(c)), (new[] { "bare" }, c => !Lo(c) && !Sq(c)), (new[] { "main", "front", "bare" }, c => c.IsMain && st.RoleOf(c) == "front" && !Lo(c) && !Sq(c)) })
                        {
                            foreach (var k8 in keys) Tick(k8); await Idle(); var set8 = own8.Where(want8).ToList(); var listed = hm.List.Rows.Where(r => !r.IsSection).Select(r => ((Castle)r.Tag).Idx).ToList();
                            if (!listed.OrderBy(x => x).SequenceEqual(set8.Select(c => c.Idx).OrderBy(x => x))) bad8.Add($"{string.Join("+", keys)} 表 {listed.Count} / {set8.Count}");
                            if (Of8(keys.Last()).CountOf(keys.Last()) != set8.Count) bad8.Add($"{keys.Last()} 写着 {Of8(keys.Last()).CountOf(keys.Last())}，应是 {set8.Count}");
                            foreach (var layer8 in new[] { "role", "plan" }) { hm.SetLayer(layer8); var said8 = hm.Map.Said().Select(x => x.text.Replace(" " + Store.NoPlan, "")).ToList(); var not8 = st.Castles.Where(c => !set8.Contains(c)).Select(c => c.Name).Except(set8.Select(c => c.Name)).ToList(); var leak = said8.Where(not8.Contains).ToList(); if (leak.Count > 0) bad8.Add($"{string.Join("+", keys)} {layer8} 还写着 {leak[0]}"); }
                            hm.SetLayer("role"); foreach (var k8 in keys) Tick(k8);
                        }
                        {
                            // 顶上只有一行、不超出地图；菜单整张都在地图里；选了什么写在按钮上，按钮不变宽。窗口最窄时也是
                            double w8 = w.Width; double Right(System.Windows.FrameworkElement e8) => e8.TranslatePoint(new System.Windows.Point(e8.ActualWidth, 0), hm.Map).X;
                            foreach (var (width8, what8) in new[] { (w8, "平时"), (w.MinWidth, "最窄") })
                            {
                                w.Width = width8; await Idle(); double mapW = hm.Map.ActualWidth, idle8 = hm.Sieve["部署"].Face.ActualWidth; Tick("bare"); await Idle(); var strip = (System.Windows.FrameworkElement)((System.Windows.Controls.Border)hm.SieveBox).Child;
                                if (hm.SieveBox.ActualHeight > 34 || Right(strip) > mapW - 12) bad8.Add($"{what8}：顶上那行超出地图 {Right(strip) - mapW + 12:0}"); if (hm.Sieve["部署"].FaceText != "未部署" || Math.Abs(hm.Sieve["部署"].Face.ActualWidth - idle8) > 0.5) bad8.Add($"{what8}：按钮 {hm.Sieve["部署"].FaceText} {idle8:0} → {hm.Sieve["部署"].Face.ActualWidth:0}");
                                foreach (var m8 in hm.Sieve.Values.Prepend(hm.Layer)) { m8.Open(true); await Idle(); double x8 = m8.Card.TranslatePoint(new System.Windows.Point(0, 0), hm.Map).X, gap8 = m8.Drop.TranslatePoint(new System.Windows.Point(0, 0), hm.Map).Y - m8.Face.TranslatePoint(new System.Windows.Point(0, m8.Face.ActualHeight), hm.Map).Y; if (x8 < 0 || Right(m8.Card) > mapW || Math.Abs(gap8) > 0.5) bad8.Add($"{what8}：{m8.FaceText} 的菜单 {x8:0}–{Right(m8.Card):0} / {mapW:0} 缝 {gap8:0.#}"); }
                                Tick("bare"); if (hm.Sieve.Values.Count(m8 => m8.IsOpen) != 1) bad8.Add("同时开着几个菜单"); HoverMenu.CloseLive();
                            }
                            w.Width = w8; await Idle(); hm.Map.FitOwn();
                            // 悬停：路过不弹，停住就开，移到旁边立刻换，离开就收；点一项不收，再点同一项 = 全部
                            void Mouse8(System.Windows.UIElement e8, System.Windows.RoutedEvent ev) => e8.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = ev }); var into = System.Windows.Input.Mouse.MouseEnterEvent; var outOf = System.Windows.Input.Mouse.MouseLeaveEvent; var ma = hm.Layer; var mb = hm.Sieve["种类"];
                            Mouse8(ma.Face, into); bool pass8 = ma.Pending; Mouse8(ma.Face, outOf); pass8 &= !ma.Pending && !ma.IsOpen; Mouse8(ma.Face, into); bool up8 = !ma.IsOpen && await Until(() => ma.IsOpen); Mouse8(ma.Face, outOf); Mouse8(mb.Face, into); bool swap8 = mb.IsOpen && !ma.IsOpen;
                            Mouse8(mb.Face, outOf); bool stay8 = mb.Pending; Mouse8(mb.Drop, into); mb.Pick("main"); stay8 &= !mb.Pending && mb.IsOpen && mb.Selected == "main"; mb.Pick("main"); bool off8 = mb.Selected == null; Mouse8(mb.Drop, outOf); bool gone8 = await Until(() => !mb.IsOpen);
                            mb.Pick("sub"); w.UpdateLayout(); mb.Off.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = System.Windows.UIElement.PreviewMouseLeftButtonDownEvent }); if (mb.Selected != null || mb.IsOpen) bad8.Add("按钮上的 ✕ 没取消");
                            if (!pass8 || !up8 || !swap8 || !stay8 || !off8 || !gone8) bad8.Add($"悬停 {pass8} {up8} {swap8} {stay8} {off8} {gone8}");
                            ma.Pick("plan"); if (hm.Map.Layer != "plan") bad8.Add("图层菜单没换图层"); hm.SetLayer("role"); if (ma.Selected != "role") bad8.Add("图层菜单没跟上");
                        }
                        Tick("squad"); Tick("bare"); bool single = hm.Sieve["部署"].Selected == "bare"; hm.GoCastle(own8.First(Sq)); bool gave = hm.Sieve.Values.All(x => x.Selected == null) && hm.Map.Selected != null; Tick("main"); hm.Reset(); hm.Render(null); hm.Map.Selected = null; hm.Map.FitOwn(); await Idle();
                        bool same8 = hm.Map.Said().Count == all8 && hm.Map.Shot(true).px.Aggregate(17L, (h8, v8) => h8 * 31 + v8) == face0;
                        Check("地图筛选：本城 / 分城、前线 / 后方、部署情况能叠加，图和表是同一批城，数对得上；要看的城被筛掉时自动取消；重置后和原来一样", bad8.Count == 0 && single && gave && same8, $"{string.Join("；", bad8)} {single} {gave} {same8}");
                    }
                    {
                        // 「规划」图层：已开发的块和规划比（规则见 PlanFit）
                        var badF = new List<string>(); var facF = st.Tables.Facilities; var parF = st.Tables.Params; var ownF = st.Castles.Where(c => c.Force == st.PlayerCid && c.Districts.Count > 0 && c.Districts.All(d => d.Cells > 0)).ToList(); var fileF = Disk(); int nF = 0;
                        if (st.Castles.Where(c => c.Districts.Count(d => d.Kind >= 0) == 3).Any(c => c.Districts.Where(d => d.Kind >= 0).Select(d => d.Kind).Distinct().Count() != 3)) badF.Add("有三块的城不是三类各一块，规则要重看");
                        PlotPlan PlanF(params (int slot, int kind, int fac)[] l) { var p = new PlotPlan(); foreach (var x in l) p.Picks[x.slot] = new DevPlan.Pick(x.kind, x.fac); return p; }
                        int FirstF(int kind) => facF.First(f => f.IsDistrictFacility && f.Tier == 1 && f.Resource < 0 && f.Cond == 0 && f.Fits(kind)).Id;
                        District MkF(int slot, int kind, int fac = -1, int percent = 0) => new District { Slot = slot, Kind = kind, Cells = 40, Apt = new[] { 2, 2, 2 }, Cap = kind < 0 ? 0 : 1000, Cur = kind < 0 ? 0 : percent * 10, FacId = fac, Facility = fac < 0 ? "" : facF[fac].Name };
                        Castle CityF(params District[] ds) => new Castle { Name = "试", Districts = ds.ToList() };
                        void SeeF(string what, Castle c, PlotPlan p, int off, int later) { nF++; var r = PlanFit.Of(c, p, facF, parF); if (r.Off.Count != off || r.Later.Count != later) badF.Add($"{what}：不符 {r.Off.Count}（应 {off}），待扩张 {r.Later.Count}（应 {later}）"); }
                        // A、B 石高，C 商业，D 兵舍；规划 C、D 对调。还有空地 = 等扩张，暂按符合；没有空地 = 只能绕路，不符
                        var swapF = PlanF((2, 2, FirstF(2)), (3, 1, FirstF(1)));
                        SeeF("对调、还有空地", CityF(MkF(0, 0), MkF(1, 0), MkF(2, 1), MkF(3, 2), MkF(4, -1)), swapF, 0, 2); SeeF("对调、没有空地", CityF(MkF(0, 0), MkF(1, 0), MkF(2, 1), MkF(3, 2)), swapF, 2, 0);
                        // 同类还有别的块：直接能改，有没有空地都是不符；改完一块让另一块也能改的，一起算
                        SeeF("直接能改", CityF(MkF(0, 0), MkF(1, 0), MkF(2, 1), MkF(3, 2), MkF(4, -1)), PlanF((0, 1, FirstF(1))), 1, 0); SeeF("接连能改", CityF(MkF(0, 0), MkF(1, 0), MkF(2, 1), MkF(3, 2), MkF(4, -1)), PlanF((0, 1, FirstF(1)), (2, 0, FirstF(0))), 2, 0);
                        SeeF("两块石高都要改、只能先改一块", CityF(MkF(0, 0), MkF(1, 0), MkF(2, 1), MkF(3, 2), MkF(4, -1)), PlanF((0, 1, FirstF(1)), (1, 2, FirstF(2))), 1, 1);
                        // 只开了三块、还能扩张：等扩张。总共三块：规划里不会有别的类型，旧规划也不认
                        SeeF("开了三块", CityF(MkF(0, 0), MkF(1, 1), MkF(2, 2), MkF(3, -1)), PlanF((1, 2, FirstF(2)), (2, 1, FirstF(1))), 0, 2); SeeF("总共三块", CityF(MkF(0, 0), MkF(1, 1), MkF(2, 2)), PlanF((1, 2, FirstF(2)), (2, 1, FirstF(1))), 0, 0);
                        // 正在更改成规划的类型 = 符合；规划写「不开发」不算
                        { var goF = MkF(3, 2); goF.Next = 1; SeeF("正在更改", CityF(MkF(0, 0), MkF(1, 0), MkF(2, 1), goF), PlanF((3, 1, FirstF(1))), 0, 0); } SeeF("规划写不开发", CityF(MkF(0, 0), MkF(1, 0), MkF(2, 1), MkF(3, 2)), PlanF((0, -1, -1)), 0, 0);
                        // 设施：每一条能升到三级的线，各种进度都试
                        foreach (var topF in facF.Where(f => f.IsDistrictFacility && f.Tier == 3))
                        {
                            var probeF = new DevPlan(new List<District> { MkF(0, 0) }, facF); var lineF = probeF.Chain(topF); if (lineF.Count != 3) continue; int kF = Enumerable.Range(0, 3).First(k => topF.Fits(k)); var wantF = PlanF((0, kF, topF.Id)); Castle OneF(District d) => CityF(d, MkF(1, 0), MkF(2, 1), MkF(3, 2), MkF(4, -1));
                            District GoF(int fac, int percent, string building) { var d = MkF(0, kF, fac, percent); d.Building = building; d.ResId = lineF.Select(x => x.Resource).Where(x => x >= 0).DefaultIfEmpty(-1).First(); return d; }
                            SeeF(topF.Name + " 还没建", OneF(GoF(-1, 20, "")), wantF, 0, 0); SeeF(topF.Name + " 一级，不够升", OneF(GoF(lineF[0].Id, parF.NeedFor(2) - 1, "")), wantF, 0, 0); SeeF(topF.Name + " 一级，够升没升", OneF(GoF(lineF[0].Id, parF.NeedFor(2), "")), wantF, 1, 0);
                            SeeF(topF.Name + " 正在升二级，其实够三级", OneF(GoF(lineF[0].Id, 100, lineF[1].Name)), wantF, 0, 0); SeeF(topF.Name + " 二级，不够升", OneF(GoF(lineF[1].Id, parF.NeedFor(3) - 1, "")), wantF, 0, 0); SeeF(topF.Name + " 二级，够升没升", OneF(GoF(lineF[1].Id, parF.NeedFor(3), "")), wantF, 1, 0);
                            SeeF(topF.Name + " 正在升三级", OneF(GoF(lineF[1].Id, 100, lineF[2].Name)), wantF, 0, 0); SeeF(topF.Name + " 已建成", OneF(GoF(topF.Id, 100, "")), wantF, 0, 0);
                            var otherF = facF.FirstOrDefault(f => f.IsDistrictFacility && f.Tier == 2 && f.Fits(kF) && lineF.All(x => x.Id != f.Id) && probeF.Chain(topF).All(x => x.Id != f.Id)); if (otherF == null) continue;
                            SeeF(topF.Name + " 建了别的线", OneF(GoF(otherF.Id, 10, "")), wantF, 1, 0); SeeF(topF.Name + " 正在往别的线建", OneF(GoF(lineF[0].Id, 100, otherF.Name)), wantF, 1, 0); SeeF(topF.Name + " 正在从别的线改回来", OneF(GoF(otherF.Id, 100, lineF[0].Name)), wantF, 0, 0);
                        }
                        if (PlanFit.Of(ownF[0], new PlotPlan(), facF, parF) != null) badF.Add("没有规划的也判了");
                        // 自动规划：总共三块的城不改类型，排出来的规划游戏里都做得到
                        foreach (var cF in st.Castles.Where(c => c.Districts.Count == 3 && c.Districts.All(d => d.Kind >= 0 && d.Cells > 0))) foreach (var aim in new[] { new DevAim(2, 1), new DevAim(1, 0), new DevAim(0, 2) }) { var p = new DevPlan(cF.Districts, facF); p.Optimize(aim, true); nF++; if (cF.Districts.Any(d => p.Picks[d.Slot].Kind != d.Kind)) badF.Add(cF.Name + " 自动规划改了类型"); }
                        // 图上、右边的表、卡片说的是同一件事；换回别的图层，列也换回来
                        var manyF = ownF.First(c => c.Districts.Where(d => d.Kind >= 0).GroupBy(d => d.Kind).Any(g => g.Count() > 1)); var twoF = manyF.Districts.Where(d => d.Kind >= 0).GroupBy(d => d.Kind).First(g => g.Count() > 1).First(); int toF = (twoF.Kind + 1) % 3;
                        var okF = ownF.First(c => c != manyF && c.Districts.Count(d => d.Kind >= 0) == 3 && c.Districts.Count > 3); var h0F = okF.Districts.First(d => d.Kind == 0);
                        st.SavePlotPlan(manyF, PlanF((twoF.Slot, toF, FirstF(toF)))); st.SavePlotPlan(okF, PlanF((h0F.Slot, 2, FirstF(2))));
                        hm.Reset(); hm.ShowSide("castles"); hm.SetLayer("fit"); hm.Render(null); hm.Map.FitOwn(); await Idle(); string CellF(Castle c) => hm.List.Shown.First(r => r.Id == c.Id).T[hm.List.ColIndex("fit")];
                        if (CellF(manyF) != "不符 1" || CellF(okF) != "符合" || !hm.List.VisibleCols.Contains("fit") || hm.List.VisibleCols.Contains("up")) badF.Add($"表里写的不对 {CellF(manyF)} {CellF(okF)}");
                        hm.Map.Focus(manyF, 5); await Idle(); if (hm.Map.Said().Count(x => x.text == "不符 1 块") != 1 || hm.Map.Said().Count(x => x.text.StartsWith("不符")) != 1) badF.Add("图上写的不对：" + string.Join("、", hm.Map.Said().Where(x => x.text.StartsWith("不符")).Select(x => x.text)));
                        st.SavePlotPlan(manyF, new PlotPlan()); st.SavePlotPlan(okF, new PlotPlan()); hm.SetLayer("role"); hm.Map.Selected = null; hm.Render(null); hm.Map.FitOwn(); await Idle(); if (hm.List.VisibleCols.Contains("fit") || !hm.List.VisibleCols.Contains("up")) badF.Add("换回别的图层，列没换回来"); if (Disk() != fileF) badF.Add("存档没还原");
                        Check("地图「规划」图层：够升没升、建错线、能直接更改的类型算不符；在建的、等扩张的、三块的城算符合；自动规划不给三块的城改类型", badF.Count == 0, $"比了 {nF} 次 " + string.Join("；", badF.Take(10)));
                    }
                    {
                        // 取消选中以后，筛选、排序、刷新都只是重列一遍，不能自己又选中一座城、把图挪走。列表里选的、图上选的、别家的城都试
                        hm.Reset(); hm.SetLayer("role"); hm.ShowSide("castles"); await Idle(); var ghost = new List<string>(); int tried = 0;
                        var mine10 = hm.List.Shown.Where(x => x.Tag is Castle).Select(x => (Castle)x.Tag).ToList(); var foe10 = st.Castles.First(c => c.Force >= 0 && c.Force != st.PlayerCid);
                        void Close10() => Descendants<System.Windows.Controls.Button>(hm.Pin).First(k => (k.Content as string) == "×").RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        foreach (var (how10, c10) in new[] { ("列表", mine10[1]), ("列表", mine10[mine10.Count / 2]), ("列表", mine10.Last()), ("图上", mine10[mine10.Count / 3]), ("别家", foe10) })
                        {
                            if (how10 == "列表") hm.List.List.SelectedItem = hm.List.Shown.First(x => x.Id == c10.Id); else { hm.List.List.SelectedItem = hm.List.Shown.First(x => x.Id == mine10[2].Id); hm.Map.Pick(c10); }
                            w.UpdateLayout(); if (hm.Map.Selected != c10.Idx) ghost.Add($"{how10} {c10.Name} 没选上"); if (how10 == "别家" && hm.List.Selected != null) ghost.Add("图上选了别家的城，列表还选着自家的");
                            Close10(); w.UpdateLayout(); if (hm.List.Selected != null) ghost.Add($"{how10} {c10.Name} 取消后列表还选着"); var spot10 = hm.Map.PointOf(mine10[0]);
                            void Quiet10(string what10) { tried++; w.UpdateLayout(); if (hm.Map.Selected != null || hm.Pin.Content != null) { ghost.Add($"{how10} {c10.Name}：{what10}后选中了 {st.CastleByIdx(hm.Map.Selected ?? -1)?.Name}"); Close10(); } if ((hm.Map.PointOf(mine10[0]) - spot10).Length > 0.5) { ghost.Add($"{what10}后图挪了"); spot10 = hm.Map.PointOf(mine10[0]); } }
                            foreach (var m10 in hm.Sieve) foreach (var k10 in HomePage.SieveKeys(m10.Key)) { m10.Value.Pick(k10); Quiet10("筛「" + k10 + "」"); m10.Value.Pick(k10); Quiet10("取消「" + k10 + "」"); }
                            hm.List.Apply(); Quiet10("重排"); hm.Render(null); Quiet10("刷新");
                        }
                        // 最容易出错的一种：刚取消，就点一个「这座城还在里面、但排到别的行」的筛选
                        foreach (var m10 in hm.Sieve) foreach (var k10 in HomePage.SieveKeys(m10.Key))
                        {
                            m10.Value.Pick(k10); var last10 = hm.List.Shown.LastOrDefault(x => x.Tag is Castle)?.Tag as Castle; m10.Value.Pick(k10); if (last10 == null) continue;
                            hm.List.List.SelectedItem = hm.List.Shown.First(x => x.Id == last10.Id); w.UpdateLayout(); Close10(); var spot10 = hm.Map.PointOf(mine10[0]);
                            foreach (var on10 in new[] { true, false }) { tried++; m10.Value.Pick(k10); w.UpdateLayout(); if (hm.Map.Selected != null || hm.Pin.Content != null) { ghost.Add($"取消 {last10.Name}，{(on10 ? "筛" : "取消")}「{k10}」又选中 {st.CastleByIdx(hm.Map.Selected ?? -1)?.Name}"); Close10(); } if ((hm.Map.PointOf(mine10[0]) - spot10).Length > 0.5) { ghost.Add("图挪了"); spot10 = hm.Map.PointOf(mine10[0]); } }
                        }
                        // 选着的城没被筛掉：一直选着它，不换；被筛掉了：取消，之后也不回来
                        var keep10 = mine10.First(c => st.RoleOf(c) == "front"); hm.List.List.SelectedItem = hm.List.Shown.First(x => x.Id == keep10.Id); hm.Sieve["定位"].Pick("front"); if (hm.Map.Selected != keep10.Idx || hm.List.Selected?.Id != keep10.Id) ghost.Add("留在筛选里的城没有继续选着");
                        hm.Sieve["定位"].Pick("rear"); if (hm.Map.Selected != null) ghost.Add("被筛掉的城没取消"); hm.Sieve["定位"].Pick(null); if (hm.Map.Selected != null || hm.List.Selected != null) ghost.Add("被筛掉的城又选回来了");
                        hm.Reset(); hm.Map.Selected = null; hm.Map.FitOwn(); await Idle();
                        Check("地图：取消选中后，筛选、排序、刷新都不会自己选中城，图也不挪", ghost.Count == 0 && tried > 60, $"试了 {tried} 次，{ghost.Count} 处：" + string.Join("；", ghost.Take(12)));
                    }
                    {
                        // 「势力」图层：各家写着名字、城数、兵力，相邻的不同色，没有部署、未探明这些不相干的；放大才写城名
                        hm.SetLayer("force"); hm.Map.FitAll(); await Idle(); var realms = hm.Map.RealmsNow; var says = hm.Map.Said(); var big6 = st.Castles.Where(c => c.Force >= 0).GroupBy(c => c.Force).Where(g => g.Count() >= 3).ToList(); var bad9 = new List<string>();
                        foreach (var g6 in big6) if (!says.Any(x => x.text == st.ForceLabel(g6.Key)) || !says.Any(x => x.text == $"{g6.Count()} 城 · {g6.Sum(c => c.Troops):N0}")) bad9.Add("没写 " + st.ForceLabel(g6.Key));
                        if (says.Any(a => says.Any(b => a.at != b.at && System.Windows.Rect.Intersect(a.at, b.at) is var ov && !ov.IsEmpty && ov.Width > 1 && ov.Height > 1))) bad9.Add("字压着字"); if (says.Any(x => st.Castles.Any(c => c.Name == x.text) || x.text.Contains("巡察") || x.text.EndsWith("散"))) bad9.Add("写着不相干的");
                        System.Windows.Point P6(Castle c) { var n6 = st.Geo.Map.Nodes.First(n => n.Castle == c.Idx); return new System.Windows.Point(n6.X, n6.Y); } var spot6 = st.Castles.Where(c => c.Force >= 0 && st.Geo.Map.Nodes.Any(n => n.Castle == c.Idx)).Select(c => (c, p: P6(c))).ToList(); var tone6 = realms.ToDictionary(x => x.F, x => x.Tone);
                        foreach (var (c6, p6) in spot6) { var o6 = spot6.Where(x => x.c != c6).OrderBy(x => (x.p - p6).LengthSquared).Take(3).Where(x => x.c.Force != c6.Force && tone6[x.c.Force] == tone6[c6.Force]).ToList(); if (o6.Count > 0) bad9.Add($"{st.ForceLabel(c6.Force)} 和 {st.ForceLabel(o6[0].c.Force)} 挨着同色"); }
                        hm.Map.Focus(st.Castles.First(c => c.Name == "山形城"), 4.5); hm.Map.Selected = null; if (!hm.Map.Said().Any(x => x.text == "山形城")) bad9.Add("放大了没写城名");
                        // 未探明的标记指上去说得出是什么、怎么找到；点它选中要巡察的那座城
                        hm.SetLayer("role"); foreach (var f6 in new[] { st.Finds.First(f => f.Mine != null && f.Castle.Force != st.PlayerCid), st.Finds.First(f => f.Road != null && f.Castle.Force == st.PlayerCid) }) { hm.Map.Focus(f6.Castle, 9); hm.Map.Selected = null; hm.Map.HoverAt(hm.Map.PointOf(f6)); if (hm.Tip.Now == null) bad9.Add($"{f6.Text} 指上去没有说明"); hm.Map.HoverAt(new System.Windows.Point(-900, -900)); if (hm.Tip.Now != null) bad9.Add("移开了说明还在"); }
                        hm.Map.FitOwn(); await Idle();
                        Check("「势力」图层：写着各家名字、城数、兵力，相邻不同色，没有不相干的标记；未探明的标记指上去有说明", bad9.Count == 0, string.Join("；", bad9.Distinct().Take(8)));
                    }
                    {
                        // 三十座城都有部署，挤在一起也要写得下
                        var keepPlan = st.Plan; st.Plan = st.Castles.Where(c => c.Force == st.PlayerCid).OrderByDescending(c => c.Troops).Take(30).Select((c, i) => (c, i)).ToDictionary(x => x.c.Idx, x => { var cp0 = new CastlePlan(); if (x.i < st.Squads.Count) cp0.Squads.Add(st.Squads[x.i].Id); if (x.i >= st.Squads.Count || x.i % 4 == 0) cp0.Loose.Add(-5 - x.i); return cp0; });
                        hm.Render(null); hm.SetLayer("role"); hm.Map.FitOwn(); await Idle(); var said0 = hm.Map.Said().Select(x => x.text).ToList(); int lost = st.Plan.Keys.Count(i => !said0.Contains(st.DeployTag(st.CastleByIdx(i), hr2, false).text));
                        Check("地图：默认图层挤的地方先舍兵力和城名，部署尽量都在", lost <= 3, $"30 城里 {lost} 城没写出来");
                        // 凡是讲某座城、某个人在哪的页面都能去地图上看，去了选中的就是那座，返回还在原来的页
                        {
                            void Hit(System.Windows.Controls.Button b) => b.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            var foeC = st.Castles.First(c => c.Force != st.PlayerCid && c.Force >= 0); var ownC = st.Castles.First(c => c.Force == st.PlayerCid); var someO = st.ByIdx.Values.First(o => o.Force == st.PlayerCid && st.CastleOfOfficer(o) != null); var bad5 = new List<string>();
                            async Task Try(string name, Action open, Func<System.Windows.Controls.Button> b, Castle want)
                            {
                                open(); await Idle(); var from = w.Current; var bt = b(); if (bt == null || bt.Visibility != System.Windows.Visibility.Visible) { bad5.Add(name + "：没有按钮"); return; }
                                Hit(bt); await Idle(); bool there = w.Current.Page == "map" && hm.Map.Selected == want.Idx && hm.Pin.Content != null; w.GoBack(); await Idle(); if (!there || !w.Current.Same(from)) bad5.Add($"{name}：到了 {hm.Map.Selected}，返回 {w.Current.Page}");
                            }
                            var cdp = (CastleDetailPage)w.Page("castle"); var offp = (OfficerDetailPage)w.Page("officer"); var dpp = (DeployPage)w.Page("deploy"); var tpp = (TeamPage)w.Page("team"); var sq5 = st.Squads.FirstOrDefault(x => st.SquadCastle(x) != null); var act5 = st.ActiveSquad;
                            await Try("城池详情（自己）", () => w.ShowCastle(ownC), () => cdp.OnMap, ownC); await Try("城池详情（其他势力）", () => w.ShowCastle(foeC), () => cdp.OnMap, foeC);
                            await Try("部署", () => w.ShowDeploy(ownC), () => dpp.OnMap, ownC); await Try("武将详情", () => w.ShowOfficer(someO), () => offp.OnMap, st.CastleOfOfficer(someO));
                            if (sq5 != null) await Try("配队", () => w.ShowSquad(sq5), () => tpp.OnMap, st.CastleByIdx(st.SquadCastle(sq5).Value));
                            await Try("武将侧栏", () => { w.ShowDeploy(ownC); dpp.Panel.Show(someO); }, () => dpp.Panel.Buttons.TryGetValue("地图", out var pb) ? pb : null, st.CastleOfOfficer(someO));
                            if (act5 != null) st.ActiveSquadId = act5.Id;
                            Check("查看地图：城池（含其他势力）、部署、武将、武将侧栏、配队都能去，选中的是那座城，返回回到原来的页", bad5.Count == 0 && sq5 != null, string.Join("；", bad5)); w.OnTab("map"); await Idle();
                        }
                        hm.SetLayer("plan"); hm.Map.FitOwn(); await Idle(); var said = hm.Map.Said(); var due = st.Plan.Where(p => !p.Value.IsEmpty).Select(p => st.CastleByIdx(p.Key)).Where(c => c != null).ToList();
                        {
                            var bare0 = st.Castles.Where(c => c.Force == st.PlayerCid && !due.Contains(c)).ToList(); var want0 = due.Select(c => st.DeployTag(c, hr2, true).text).Concat(bare0.Select(_ => Store.NoPlan)).OrderBy(x => x, StringComparer.Ordinal).ToList();
                            Check("地图：「部署」图层只写部署，全缩放下每座有部署的城都写得出来、没有的写「无」，互不相压，没有城名和兵力", bare0.Count > 50 && said.Select(x => x.text).OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(want0) && !said.Any(a => said.Any(b => a.at != b.at && Overlap(a.at, b.at))), $"{said.Count} / {want0.Count} 城，压住 {said.Count(a => said.Any(b => a.at != b.at && Overlap(a.at, b.at)))}");
                            // 各张表的部署列也写「无」，排在有部署的后面
                            var no0 = bare0[0]; var dpT = (DeployPage)w.Page("deploy"); var clT = (CastleListPage)w.Page("allcastles"); w.OnTab("deploy"); await Idle(); w.OnTab("castles"); clT.Render(null); await Idle(); string Cell0(Table t0) { int i0 = t0.Cols.FindIndex(x => x.Key == "plan"); return t0.Rows.FirstOrDefault(r => r.Id == no0.Id)?.T[i0]; } w.OnTab("map"); await Idle();
                            var cells0 = new[] { Cell0(hm.List), Cell0(dpT.CastleTable), Cell0(clT.Table) }; Check("没有部署的城：地图旁的表、部署页、城池页的部署列都写「无」，排序排在最后", cells0.All(x => x == Store.NoPlan) && new[] { "1散", "三好", "2队 1散" }.All(x => (long)DeployPage.PlanSortKey(x) > (long)DeployPage.PlanSortKey(Store.NoPlan)), string.Join(" / ", cells0.Select(x => x ?? "没有这行")));
                        }
                        bool Overlap(System.Windows.Rect a, System.Windows.Rect b) { var i = System.Windows.Rect.Intersect(a, b); return !i.IsEmpty && i.Width > 1 && i.Height > 1; }
                        {
                            // 部署图层只有部署：没探明的东西一律不画；要看「未探明」就换到画它的图层；全国 = 整片陆地都在；卡片不盖按钮
                            var near9 = st.Castles.First(c => c.Name == "三刀屋城"); hm.Map.Focus(near9, 9); hm.Map.Selected = null; int Pink(string layer) { hm.SetLayer(layer); int want = MapView.HideC.R << 16 | MapView.HideC.G << 8 | MapView.HideC.B; return hm.Map.Shot(true).px.Count(v => ((int)v & 0xFFFFFF) == want); } int pinkR = Pink("role"), pinkP = Pink("plan"); bool bare = pinkR > 20 && pinkP == 0;
                            Descendants<System.Windows.Controls.Button>(hm.View).First(x => (x.Content as string)?.StartsWith("未探明") == true).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Idle(); string went = hm.Map.Layer;
                            hm.Map.FitAll(); var land9 = hm.Map.Land0(); bool whole = new System.Windows.Rect(0, 0, hm.Map.ActualWidth, hm.Map.ActualHeight).Contains(land9);
                            double h9 = w.Height, mh9 = w.MinHeight; w.MinHeight = 0; w.Height = 600; await Idle(); hm.Map.FitOwn(); var high = new List<string>(); foreach (var k7 in st.Castles.Where(x => x.Force == st.PlayerCid).Take(40)) { hm.GoCastle(k7); hm.Map.FitOwn(); w.UpdateLayout(); if (hm.Pin.IsVisible && hm.Map.PinAt.Y < 50) high.Add(k7.Name); } hm.Map.Selected = null; w.MinHeight = mh9; w.Height = h9; await Idle();
                            Check("地图：部署图层不画未探明；点「未探明」换到画它的图层；「全国」整片陆地都在；窗口矮时卡片也不盖按钮", bare && went == "role" && whole && high.Count == 0, $"粉色 {pinkR}/{pinkP} {went} {land9} 盖住 {string.Join("、", high)}");
                        }
                        st.Plan = keepPlan; hm.Render(null); hm.SetLayer("role"); await Idle();
                    }
                    {
                        // 未标前线 / 后方的城：顶上写几座、待办里能直接标，标完就不再提
                        var some = st.Castles.Where(k => k.Force == st.PlayerCid && st.RoleOf(k) == "front").Take(2).ToList(); bool Says(System.Windows.DependencyObject at, string s) => Descendants<TextView>(at).Any(t => t.Text.Contains(s));
                        hm.ShowSide("todo"); await Idle(); bool quiet = !Says(hm.Key, "未标前线") && !Says(hm.Side, "未标前线");
                        hm.Mark(some, null); await Idle(); bool told = Says(hm.Key, "未标前线") && Says(hm.Side, "未标前线") && some.All(k => Says(hm.Side, k.Name));
                        hm.Mark(some, "front"); await Idle(); Check("地图：未标前线 / 后方的城会提醒，标完就收起", quiet && told && !Says(hm.Key, "未标前线") && some.All(k => st.RoleOf(k) == "front"), string.Join("、", some.Select(k => k.Name)));
                    }
                    hm.ShowSide("castles");
                    {
                        // 右侧抽屉：收起后地图占满整页，每座城都在原位、比例不变；再展开回到原样。没拖过地图时也不许跳
                        bool Same(System.Windows.Point[] a, System.Windows.Point[] b2) => a.Zip(b2, (p, q) => (p - q).Length).All(x => x < 1.1);
                        System.Windows.Point[] All() => st.Castles.Select(k => hm.Map.PointOf(k)).ToArray();
                        void Click() => hm.Drawer.Edge.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        double w0 = hm.Map.ActualWidth; bool held = true;
                        foreach (var set in new Action[] { hm.Map.FitOwn, hm.Map.FitAll, () => hm.Map.Focus(st.Castles.First(k => k.Force == st.PlayerCid)) })
                        {
                            set(); await Idle(); var a0 = All(); double z0 = hm.Map.ZoomNow; Click(); await Idle();
                            held &= !hm.Drawer.Open && Math.Abs(hm.Map.ActualWidth - w0 - 484) < 1.1 && Same(a0, All()) && hm.Map.ZoomNow == z0 && !hm.List.IsVisible;
                            Click(); await Idle(); held &= hm.Drawer.Open && Math.Abs(hm.Map.ActualWidth - w0) < 1.1 && Same(a0, All()) && hm.List.IsVisible;
                        }
                        Check("地图：右侧收起 / 展开时每座城都在原位，不缩放", held, $"{w0:0} → {w0 + 484:0}");
                        // 整条边都是把手：展开时占满缝，收起后伸到窗口右边
                        System.Windows.Rect At(System.Windows.FrameworkElement x) => x.TransformToAncestor((System.Windows.Media.Visual)w.Content).TransformBounds(new System.Windows.Rect(x.RenderSize));
                        var e1 = At(hm.Drawer.Edge); var m1 = At(hm.Map); bool edge = Math.Abs(e1.Left - m1.Right) < 1.1 && Math.Abs(e1.Height - m1.Height) < 1.1; Click(); await Idle();
                        var e2 = At(hm.Drawer.Edge); var m2 = At(hm.Map); double right2 = ((System.Windows.FrameworkElement)w.Content).ActualWidth; edge &= Math.Abs(e2.Left - m2.Right) < 1.1 && Math.Abs(e2.Right - right2) < 1.1;
                        Check("地图：分界的整条边都能点，收起后一直到窗口右边", edge, $"{e1:0} / {e2:0}，窗口宽 {right2:0}");
                        {
                            // 后台备字的线程一直卡着，界面照样画得出来：以前两边共用一把锁，电脑忙时界面跟着停好几秒
                            var held7 = new System.Threading.ManualResetEventSlim(); var free7 = new System.Threading.ManualResetEventSlim(); var stuck7 = new System.Threading.Thread(() => { lock (MapView.Turn) { held7.Set(); free7.Wait(5000); } }) { IsBackground = true }; stuck7.Start(); held7.Wait();
                            var c7 = System.Diagnostics.Stopwatch.StartNew(); hm.Tick("front"); hm.SetLayer("plan"); hm.Map.Shot(); hm.Tick("front"); hm.SetLayer("role"); hm.Map.Shot(); long took = c7.ElapsedMilliseconds; bool alive = stuck7.IsAlive; free7.Set(); stuck7.Join();   // 界面要是等它，会等到它 5 秒后自己放手
                            Check("地图：筛选、换图层不等后台线程", alive, $"{took} ms");
                        }
                        {
                            // 一次操作里两次写盘隔了很久（电脑忙、硬盘慢），仍然算一步，撤销一次全退回去
                            await Idle(); var d7 = Disk(); st.PersistField("zz_a", 1L); System.Threading.Thread.Sleep(120); st.PersistField("zz_b", 2L); await Idle(); st.PersistField("zz_c", 3L); await Idle();
                            w.UndoLast(); bool one7 = !DiskObj().Has("zz_c") && DiskObj().Has("zz_a") && DiskObj().Has("zz_b"); w.UndoLast(); await Idle(); Check("撤销：按一次操作算一步，不看两次写盘隔多久", one7 && Disk() == d7, $"{one7}");
                        }
                        hm.ShowSide("todo"); await Idle(); bool open = hm.Drawer.Open && hm.Side.IsVisible;
                        // 带动画：连点几下、拖一半松手，最后都停在该停的那头，不留半截
                        SideDrawer.Still = false; Click(); bool sliding = hm.Drawer.Sliding; Click(); Click(); await Until(() => !hm.Drawer.Sliding); await Idle();
                        bool ended = sliding && !hm.Drawer.Open && !hm.Drawer.Sliding && Math.Abs(hm.Map.ActualWidth - w0 - 484) < 1.1; Click(); await Until(() => !hm.Drawer.Sliding); await Idle(); ended &= hm.Drawer.Open && !hm.Drawer.Sliding && Math.Abs(hm.Map.ActualWidth - w0) < 1.1;
                        SideDrawer.Still = true;
                        {
                            // 拖：跟着鼠标走；停住松手看过没过半，甩一下看方向；抖一两个像素不算拖
                            var grip = hm.Drawer.Edge; bool pull = true; double X() => grip.TransformToAncestor((System.Windows.Media.Visual)w.Content).Transform(new System.Windows.Point()).X; double x0 = X();
                            grip.Press(1000, 0); grip.Move(1002, 10); pull &= !hm.Drawer.Sliding; grip.Release(20);
                            grip.Press(1000, 0); grip.Move(1100, 100); pull &= hm.Drawer.Sliding && Math.Abs(X() - x0 - 100) < 1.1; grip.Move(900, 200); pull &= Math.Abs(X() - x0) < 1.1; grip.Move(1200, 300); grip.Release(600); await Idle(); pull &= hm.Drawer.Open && !hm.Drawer.Sliding;
                            grip.Press(1000, 0); grip.Move(1300, 300); grip.Release(600); await Idle(); pull &= !hm.Drawer.Open && WindowPlacement.MapFolded;
                            grip.Press(1000, 0); grip.Move(980, 20); grip.Move(950, 40); grip.Release(45); await Idle(); pull &= hm.Drawer.Open && !WindowPlacement.MapFolded && Math.Abs(X() - x0) < 1.1;
                            Check("地图：分界能拖着推拉，松手停到该停的那头", pull);
                        }
                        Check("地图：滑动途中连点也停得准，开着时点哪个页签看哪个", open && ended, $"{open} {sliding} {ended}");
                        hm.ShowSide("castles");
                    }
                    hm.Map.FitOwn();
                    double hm0 = w.Height; w.Height = 700; await Idle();
                    var cut = st.Castles.Where(k => k.Force == st.PlayerCid && k.Districts.Count > 0).Count(k => { var q = hm.Map.PointOf(k); return q.X < 0 || q.Y < 0 || q.X > hm.Map.ActualWidth || q.Y > hm.Map.ActualHeight; });
                    w.Height = hm0; await Idle();
                    Check("总览：窗口变大小后地图重新对准，自己的城都在画面里", cut == 0, $"{cut} 座在画面外");
                }
                {
                    // 地图数据：路口、街道、领地、筑城。301 是 2026-12-21 在游戏「築城」画面里逐个对过的可选路口数，跟着测试快照走
                    var wm = st.Geo.Map;
                    Check("地图：每座城都在路口上；每块领地正好一座本城", st.Castles.All(k => wm.Nodes.Any(n => n.Castle == k.Idx)) && wm.Nodes.Where(n => n.Castle >= 0).GroupBy(n => n.Area).All(g2 => g2.Count(n => st.CastleByIdx(n.Castle)?.IsMain == true) == 1), $"路口 {wm.Nodes.Count}　街道 {wm.Roads.Count}");
                    Check("筑城：能筑的路口和游戏的「築城」画面一致（301 个），招揽国人众后可筑的另列", st.Sites.Count == 301 && st.LaterSites.Count == 51 && st.Sites.All(i => st.Geo.Node[i].Kind == MapNode.Empty) && st.LaterSites.All(i => st.Geo.Node[i].Kind == MapNode.Village), $"{st.Sites.Count} / {st.LaterSites.Count}");
                    // 筑了新城：把一个能筑的路口改成城，它自己和用地重叠的路口都不再能筑
                    int site = st.Sites.First(); var nd = st.Geo.Node[site]; var clone = WorldMap.FromJson(wm.ToJson()); var cn = clone.Nodes.First(n => n.Id == site);
                    cn.Kind = MapNode.CastleAt; cn.Castle = 599;
                    var g3 = new Geo(clone); var (after3, _) = g3.BuildSites(i => i == 599 || st.CastleByIdx(i)?.Force == st.PlayerCid, a => st.AreaForce.TryGetValue(a, out var ff) && ff == st.PlayerCid);
                    Check("筑城：新城筑好后地图跟着变（那个路口变成城、不再能筑，最近的城换成它）", !after3.Contains(site) && g3.Nearest[site] == 599, nd.Name);
                    // 正在筑：城池表里还没有它，但用地已经占住，挡住的路口和筑好以后一样
                    int Lost(int id, int kind)
                    {
                        var c2 = WorldMap.FromJson(wm.ToJson()); c2.Nodes.First(n => n.Id == id).Kind = kind;
                        var (a2, _) = new Geo(c2).BuildSites(i => st.CastleByIdx(i)?.Force == st.PlayerCid, a => st.AreaForce.TryGetValue(a, out var ff) && ff == st.PlayerCid);
                        return st.Sites.Count - a2.Count;
                    }
                    int most = st.Sites.First(i => Lost(i, MapNode.CastleAt) > 1);
                    Check("筑城：正在筑的城也占地，旁边重叠的路口不再标可筑", Lost(most, MapNode.Building) == Lost(most, MapNode.CastleAt) && Lost(most, MapNode.Building) > 1, $"{st.Geo.Node[most].Name} 挡住 {Lost(most, MapNode.Building) - 1} 个");
                    // 预先画好的地块 = 筑好以后的区块；城池页「可筑城」把这些地点当未建成的城列在一起
                    {
                        var byCastle = wm.Nodes.Where(n => n.Castle >= 0).ToDictionary(n => n.Castle);
                        var off = st.Castles.Where(k => !(byCastle[k.Idx].Plots ?? new int[0]).SequenceEqual(k.Districts.OrderBy(x => x.Slot).Select(x => x.Cells))).Select(k => k.Name).ToList();
                        var free = st.SitesInScope();
                        Check("筑城：每个路口预先画好的地块和现有的城一致；可筑城且有区块的 128 处都读到最多几块", off.Count == 0 && free.Count == 128 && free.All(n => n.Plots.Length >= 3 && n.Plots.Length <= 10), $"不一致 {off.Count}；最多 " + string.Join(" ", free.GroupBy(n => n.Plots.Length).OrderByDescending(x => x.Key).Select(x => $"{x.Key} 块×{x.Count()}")));
                        w.OnTab("castles"); w.OnTab("castles"); await Idle();
                        var cp = (CastleListPage)w.Page("allcastles"); int castles = cp.Table.Rows.Count;
                        void Press(System.Windows.Controls.Button x) => x.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        Check("城池页：列序 = 城池 种类 最大兵力 人口 区块 格数 可升级，其余在后", cp.Table.Cols.Take(7).Select(x => x.Title).SequenceEqual(new[] { "城池", "种类", "最大兵力", "人口", "区块", "格数", "可升级" }) && cp.Table.Rows.All(r => r.T[1] == ((Castle)r.Tag).Kind));
                        {
                            // 没有区块的城（在路口筑出来的）：区块写「无」，不能写成已满级，详情页说明原因
                            var bare = st.Castles.First(k => k.Force == st.PlayerCid); var keep = bare.Districts; bare.Districts = new List<District>(); st.ForgetRooms();
                            var br = CastleListPage.CastleRow(st, bare, st.Reconcile()); w.ShowCastle(bare); await Idle();
                            bool said = ((CastleDetailPage)w.Page("castle")).DistrictView.Content is TextView;
                            bare.Districts = keep; st.ForgetRooms(); w.OnTab("castles"); w.OnTab("castles"); await Idle();
                            Check("城池：没有区块的城写「无」，不说成已满级", br.T[4] == "0/0" && br.T[5] == "" && br.T[6] == "" && br.T[7] == "" && said, bare.Name);
                        }
                        Press(cp.Build); await Idle();
                        var srow = cp.Table.Rows.Where(r => r.Tag is MapNode).ToList(); int iz = cp.Table.ColIndex("size"); bool shape = srow.All(r => r.T.Length == cp.Table.Cols.Count && r.T[1] == CastleListPage.Unbuilt && r.T[iz].StartsWith("0/"));   // 排序以后行对象会换内容，先看好
                        cp.Table.ToggleSort("size"); await Idle();
                        var big = cp.Table.Shown.Select(r => int.Parse(r.T[iz].Split('/')[1])).ToList(); var seq = cp.Table.Shown.ToList(); bool mixed = seq.FindIndex(r => r.Tag is MapNode) < seq.FindLastIndex(r => r.Tag is Castle);
                        Check("城池页：「可筑城」把未建成的和现有的城排在同一张表，按区块排能直接比", srow.Count == free.Count && cp.Table.Rows.Count == castles + srow.Count && shape && big.SequenceEqual(big.OrderByDescending(x => x)) && mixed, $"{castles} + {srow.Count}");
                        cp.Table.Reset(); w.ShowSite((MapNode)srow[0].Tag); await Idle();
                        var hs = (HomePage)w.Page("map"); Check("城池页：双击未建成的 → 地图换到「筑城」，选中那个地点，右边的表也选中它", w.Current.Page == "map" && hs.Map.Layer == "site" && hs.Map.Site == srow[0].Tag && hs.SiteList.Selected?.Id == srow[0].Id && hs.Pin.Content != null);
                        // 筑城图层：表和图是同一批地点；互斥的 = 真筑了以后不能再筑的；能在图上点中；没有区块的说清楚
                        var at0 = st.Geo; bool same = free.OrderByDescending(n => at0.Rivals(n, st.Sites).Count).Take(10).All(n => { var c4 = WorldMap.FromJson(wm.ToJson()); c4.Nodes.First(z => z.Id == n.Id).Kind = MapNode.CastleAt; var (a4, _) = new Geo(c4).BuildSites(i => st.CastleByIdx(i)?.Force == st.PlayerCid, a => st.AreaForce.TryGetValue(a, out var ff) && ff == st.PlayerCid); return st.Sites.Where(i => i != n.Id && !a4.Contains(i)).OrderBy(i => i).SequenceEqual(at0.Rivals(n, st.Sites).Select(m => m.Id).OrderBy(i => i)); });
                        Check("筑城图层：「互斥」列出的正是筑了以后不能再筑的地点", same, $"最多 {free.Max(n => at0.Rivals(n, st.Sites).Count)} 处");
                        await st.PeakTask; await Idle(); int FrontOf(MapNode n) => st.PeakOf(n)?.FrontSum ?? -1;
                        Check("筑城图层：右边列出全部有区块的地点，兵商能开发得高的在前", free.All(n => FrontOf(n) > 0) && hs.SiteList.Rows.Select(r => r.Tag).OfType<MapNode>().Take(free.Count).Select(FrontOf).SequenceEqual(free.Select(FrontOf).OrderByDescending(x => x)) && hs.SiteList.Rows.Count(r => r.Tag is MapNode) == free.Count + st.LaterSites.Count(i => st.Geo.Node[i].Size > 0) + st.HeldSites.Count + st.FoeSites.Count);
                        {
                            // 敌方领地：拿下那块领地（本城归自己）以后，那些地点确实变成能筑；点标题收起，地图上也收起
                            bool foeOk = st.FoeSites.Count > 0 && !st.FoeSites.Overlaps(st.Sites) && !st.FoeSites.Overlaps(st.LaterSites);
                            foreach (var ga in st.FoeSites.Select(i => st.Geo.Node[i]).GroupBy(n => n.Area).Take(8))
                            {
                                var (areaNow, areaLater) = st.Geo.BuildSites(i => st.CastleByIdx(i)?.Force == st.PlayerCid, a => a == ga.Key || st.AreaForce.TryGetValue(a, out var ff) && ff == st.PlayerCid);
                                foeOk &= ga.All(n => areaNow.Contains(n.Id) || areaLater.Contains(n.Id));
                            }
                            Check("筑城图层：敌方领地里列出的，攻下那块领地后都能筑", foeOk, st.FoeSites.Count + " 处");
                            {
                                // 被分城占着的：现在不能筑，把要撤的城撤掉就能筑；反过来，随便撤一座自己的分城，多出来能筑的都在这一类里
                                HashSet<int> Without(IEnumerable<int> gone) { var c5 = WorldMap.FromJson(wm.ToJson()); foreach (var z in c5.Nodes.Where(z => gone.Contains(z.Castle)).ToList()) { z.Kind = MapNode.Empty; z.Castle = -1; } var (a5, b5) = new Geo(c5).BuildSites(i => st.CastleByIdx(i)?.Force == st.PlayerCid, a => st.AreaForce.TryGetValue(a, out var ff) && ff == st.PlayerCid); a5.UnionWith(b5); return a5; }
                                var now = Without(new int[0]); bool heldOk = st.HeldSites.Count > 20 && st.HeldSites.Keys.All(i => !now.Contains(i)) && st.HeldSites.Values.All(l => l.All(c => !c.IsMain)) && st.HeldSites.Take(12).All(x => Without(x.Value.Select(c => c.Idx)).Contains(x.Key));
                                foreach (var bc in st.Castles.Where(k => k.Force == st.PlayerCid && !k.IsMain).Take(10)) { int at5 = wm.Nodes.First(z => z.Castle == bc.Idx).Id; heldOk &= Without(new[] { bc.Idx }).Where(i => i != at5 && !now.Contains(i) && st.Geo.Node[i].Size > 0).All(i => st.HeldSites.TryGetValue(i, out var l) && l.Count == 1 && l[0] == bc); }
                                Check("筑城图层：「撤除分城后可筑」列出的，撤掉写着的那座城就能筑；没有漏的", heldOk, st.HeldSites.Count + " 处");
                                var hr5 = hs.SiteList.Rows.Where(r => r.Tag is MapNode m5 && st.HeldSites.ContainsKey(m5.Id)).ToList(); var g5 = hr5.Select(r => st.GainOf((MapNode)r.Tag)).ToList();
                                Check("筑城图层：撤城换筑的写出比原来那座多多少，多的在前；选中一处，要撤的城打叉", g5.All(x => x != null) && g5.Select(x => x.Value.front).SequenceEqual(g5.Select(x => x.Value.front).OrderByDescending(x => x)) && hr5.All(r => r.T[5].StartsWith(st.HeldSites[((MapNode)r.Tag).Id][0].Name)), $"最多 {g5[0]?.front:+0;-0}：{hr5[0].T[0]} ← {hr5[0].T[5]}");
                            }
                            {
                                // 分类标题吸顶：一开始藏着的表也要有；点它收起，画面停在这个标题上。「待办」各段的标题一样
                                var sl = hs.SiteList; double rh = sl.RowHeight; int iFoe = sl.Shown.ToList().FindIndex(r => r.Id == "sec:foe"); sl.Scroller.ScrollToVerticalOffset((iFoe + 40) * rh); await Idle(); var s1 = sl.StickyRow?.Id; bool btn = sl.TopButton.ShouldShow; sl.PressSticky(); await Idle(); await Idle();
                                bool stay = sl.Shown.Count > 0 && !sl.Shown.Any(r => r.Tag is MapNode m6 && st.FoeSites.Contains(m6.Id)) && sl.Scroller.VerticalOffset > (iFoe - 40) * rh; hs.Fold("sec:foe"); await Idle(); sl.Scroller.ScrollToVerticalOffset(0); await Idle();
                                Check("筑城表：分类标题滚动时吸顶，点它收起、画面不跳；「回到顶部」也有", s1 == "sec:foe" && btn && stay && sl.StickyRow == null, $"{s1} {btn} {stay}");
                                hs.ShowSide("todo"); await Idle(); var panel = (System.Windows.Controls.StackPanel)hs.Side.Content; var heads = panel.Children.OfType<System.Windows.Controls.Border>().Where(x => x.Tag != null && x.RenderTransform is System.Windows.Media.TranslateTransform).ToList();
                                hs.Side.ScrollToVerticalOffset(260); await Idle(); int stuck = heads.Count(x => Math.Abs(x.TranslatePoint(new System.Windows.Point(), hs.Side).Y) < 1); hs.Side.ScrollToVerticalOffset(0); await Idle();
                                Check("待办：滚到哪一段，那段的标题停在最上面", heads.Count > 1 && stuck == 1 && heads.All(x => ((System.Windows.Media.TranslateTransform)x.RenderTransform).Y == 0), $"{heads.Count} 段");
                                hs.ShowSide("castles"); hs.ShowSide("site"); await Idle();
                            }
                            int rowsAll = hs.SiteList.Rows.Count; hs.Fold("sec:foe"); bool folded = hs.Map.FoeSites.Count == 0 && hs.SiteList.Rows.Count == rowsAll - st.FoeSites.Count; hs.Fold("sec:foe");
                            Check("筑城图层：点标题收起一类，地图上也收起；再点恢复", folded && hs.Map.FoeSites.Count == st.FoeSites.Count && hs.SiteList.Rows.Count == rowsAll);
                        }
                        var bigN = hs.SiteList.Rows.Select(r => r.Tag).OfType<MapNode>().First(); hs.Map.FocusSite(bigN); hs.SetLayer("role"); hs.SetLayer("site"); hs.Map.HoverAt(hs.Map.PointOf(bigN)); bool tip = hs.Tip.Now != null; hs.Map.Pick(bigN);
                        Check("筑城图层：鼠标停上去有信息，点了出卡片", tip && hs.Map.Site == bigN && hs.Pin.Content != null && hs.Tip.Now == null, bigN.Name);
                        Check("筑城图层：卡片不压住选中地点的用地", !hs.Map.FootprintOf(bigN).IntersectsWith(new System.Windows.Rect(hs.Map.PinAt, new System.Windows.Size(hs.Pin.ActualWidth, hs.Pin.ActualHeight))));
                        {
                            // 未建成的地点能当成一座城来规划：完工时的样子按规则算，自动规划、刷新、筑好以后都接得上
                            var sc = st.SiteCastle(bigN); var ds5 = sc.Districts; int[] cap3 = DevPlan.CurrentTotals(ds5);
                            Check("未建成规划：完工时前三块是商业、兵舍、石高，上限 = 3 × 格数 × 3，相连左右对称、都连着", ds5.Count == bigN.Size && ds5.Take(3).Select(d => d.Kind).SequenceEqual(new[] { 1, 2, 0 }) && ds5.Skip(3).All(d => d.Kind < 0) && cap3[1] == 9 * bigN.Plots[0] && cap3[2] == 9 * bigN.Plots[1] && cap3[0] == 9 * bigN.Plots[2]
                                && st.AllSites.Select(i => st.SiteCastle(st.Geo.Node[i])).Where(k => k != null).All(k => k.Districts.All(d => d.Links.All(j => j != d.Slot && k.Districts[j].Links.Contains(d.Slot)))) && ds5.Any(d => d.Links.Count > 0), $"{bigN.Name} {string.Join(" / ", cap3)}");
                            hs.Map.Pick(bigN); var go = Descendants<System.Windows.Controls.Button>(hs.Pin.Content as System.Windows.DependencyObject).First(b => Equals(b.Content, "区块规划")); Press(go); await Idle();
                            var cd5 = (CastleDetailPage)w.Page("castle"); var dp5 = cd5.DistrictView.Content as DistrictPanel; bool opened = w.Current.Page == "castle" && w.Current.Castle == sc && dp5 != null && dp5.PlanMode && cd5.Table.Visibility != System.Windows.Visibility.Visible;
                            // 列表里的「兵商 / 商农」= 在详情页按那个顺序点自动规划；格数更多的不一定更高
                            var pk5 = st.PeakOf(bigN); bool peakOk = true;
                            foreach (var (one, want) in new[] { ("兵舍", pk5.Front), ("商业", pk5.Rear) }) { Press(dp5.Buttons["一:" + one]); Press(dp5.Buttons["自动规划"]); peakOk &= dp5.Aim.Useful(dp5.Plan.Totals()).SequenceEqual(want); }
                            int swaps = free.SelectMany(a => free, (a, b) => (a, b)).Count(x => x.a.Cells > x.b.Cells && FrontOf(x.a) < FrontOf(x.b));
                            Check("筑城列表：「兵商 / 商农」和详情页自动规划的结果一样", peakOk && swaps > 0, $"{bigN.Name} {string.Join("/", pk5.Front)}　{string.Join("/", pk5.Rear)}；格数多却更低的 {swaps} 对");
                            Press(dp5.Buttons["恢复现状"]); Press(dp5.Buttons["一:合计"]);
                            Press(dp5.Buttons["自动规划"]); var made = dp5.Plan.Totals(); int moved5 = dp5.Plan.ChangedCount;
                            Check("未建成规划：地图卡片「区块规划」进详情页，直接就能自动规划", opened && moved5 > 0 && made.Sum() > cap3.Sum() * 3, $"{string.Join(" / ", cap3)} → {string.Join(" / ", made)}");
                            await w.RefreshAsync(true); await Idle(); var after5 = cd5.DistrictView.Content as DistrictPanel;
                            Check("未建成规划：刷新后还在这一页，规划不丢", w.Current.Page == "castle" && w.Current.Castle?.Id == sc.Id && after5.Plan.Totals().SequenceEqual(made));
                            // 筑好了：原来的地点指向新城，规划接着用
                            var spot5 = st.Geo.Node[bigN.Id]; int was5 = spot5.Castle; var real5 = new Castle { Id = "x", Idx = 9999, Name = "x", Force = st.PlayerCid ?? 0, Districts = ds5 };
                            spot5.Castle = 9999; var newDp = new DistrictPanel(real5, st, null); spot5.Castle = was5; Check("未建成规划：城筑好以后，地点上做的规划转到新城", newDp.Plan.Totals().SequenceEqual(made));
                            // 存档：另开一个 Store（等于重启程序）读得回来；撤销退回上一步；别的键不动；清空后不留空壳
                            var pk = bigN.Id.ToString(); JObj Kept() => DiskObj().Obj("district_plans")?.Obj(pk); string Rest() { var o = DiskObj(); o.Remove("district_plans"); return Json.Write(o); }
                            var rest5 = Rest(); var reread = new Store().PlotPlanOf(sc); var was6 = st.PlotPlanOf(sc);
                            Check("区块规划存档：重启后规划、锚定、优先顺序都在", Kept() != null && reread.Picks.Count == moved5 && reread.Picks.All(p => was6.Picks[p.Key].Equals(p.Value)) && reread.Pins.SetEquals(was6.Pins) && Equals(reread.Aim, was6.Aim));
                            Press(after5.Buttons["一:兵舍"]); await Idle(); bool aimKept = new Store().PlotPlanOf(sc).Aim?.First == 2;
                            Press(((DistrictPanel)cd5.DistrictView.Content).Buttons["清空规划"]); await Idle(); bool emptied = new Store().PlotPlanOf(sc).Picks.Values.All(p => p.Kind < 0);
                            w.UndoLast(); await Idle(); var back5 = (DistrictPanel)cd5.DistrictView.Content;
                            Check("区块规划存档：选优先顺序、清空都立即存；撤销后界面和文件都退回去；别的键不动", aimKept && emptied && back5.Plan.Totals().SequenceEqual(made) && new Store().PlotPlanOf(sc).Picks.Count == moved5 && Rest() == rest5);
                            st.SavePlotPlan(sc, new PlotPlan()); Check("区块规划存档：没有内容的城不留空壳", Kept() == null);
                            hs.SiteList.Scroller?.ScrollToBottom(); await Idle();
                            Press(cd5.OnMap); await Idle(); await Idle(); int at5 = hs.SiteList.Shown.ToList().FindIndex(r => r.Id == "site:" + bigN.Id); double off5 = hs.SiteList.Scroller?.VerticalOffset ?? 0;
                            Check("表格：滚到某一行时不被吸顶的段标题盖住", at5 > 0 && off5 <= (at5 - 1) * hs.SiteList.RowHeight + 1, $"第 {at5} 行，偏移 {off5:0}");
                            Check("未建成规划：「查看地图」回到地图并选中它", w.Current.Page == "map" && hs.Map.Site?.Id == bigN.Id); bigN = hs.Map.Site;
                        }
                        hs.SetLayer("role"); Check("筑城图层：换回别的图层，选中和卡片都收起，右边回到原来那一页", hs.Map.Site == null && hs.Pin.Content == null && hs.List.Visibility == System.Windows.Visibility.Visible);
                        w.OnTab("castles"); await Idle(); Press(cp.Build); await Idle();
                        Check("城池页：再点「可筑城」收起，只剩城", cp.Table.Rows.Count == castles && hs.Map.Site == null);
                        w.OnTab("map"); await Idle();
                    }
                    // 收拢国人众：村庄变成空路口
                    int vil = st.LaterSites.First(); clone = WorldMap.FromJson(wm.ToJson()); clone.Nodes.First(n => n.Id == vil).Kind = MapNode.Empty;
                    var (after4, _) = new Geo(clone).BuildSites(i => st.CastleByIdx(i)?.Force == st.PlayerCid, a => st.AreaForce.TryGetValue(a, out var ff) && ff == st.PlayerCid);
                    Check("筑城：收拢国人众后，村庄那个路口变成能筑", after4.Contains(vil), st.Geo.Node[vil].Name);
                    var mineC = st.Castles.Where(k => k.Force == st.PlayerCid).ToList();
                    {
                        // 前线 / 后方 / 其他势力：底色两两拉得开（色相差 ≥ 40 度），后方不能再和其他势力撞色
                        w.OnTab("map"); await Idle();
                        var mv = ((HomePage)w.Page("map")).Map;
                        // 没有底图，每次都从头画：各线程分着画和一条线程画完逐点相同；拖动前后重叠的地方逐点相同（名字、虚线都不挪不闪）；缩放完当场就是新画面
                        {
                            bool Same((uint[] px, int w, int h, int x, int y) a, (uint[] px, int w, int h, int x, int y) z, out long seen)
                            {
                                seen = 0; for (int y = Math.Max(a.y, z.y); y < Math.Min(a.y + a.h, z.y + z.h); y++) for (int x = Math.Max(a.x, z.x); x < Math.Min(a.x + a.w, z.x + z.w); x++) { seen++; if (a.px[(y - a.y) * a.w + x - a.x] != z.px[(y - z.y) * z.w + x - z.x]) return false; }
                                return true;
                            }
                            var ish0 = mineC.First(k => k.Name == "石山御坊"); bool split = true, drag = true; long pts = 0; int looks = 0;
                            foreach (var go in new Action[] { mv.FitAll, mv.FitOwn, () => mv.Focus(ish0, 4), () => mv.Focus(ish0, 7), () => mv.Focus(ish0, 15) })
                            {
                                go(); var a = mv.Shot(); split &= Same(a, mv.Shot(true), out _); looks++;
                                foreach (var v in new[] { new System.Windows.Vector(-211.4, 97.7), new System.Windows.Vector(3.3, -1.6) }) { mv.DragFrom(new System.Windows.Point(400, 300)); mv.DragTo(new System.Windows.Point(400, 300) + v); mv.DragEnd(); drag &= Same(a, mv.Shot(), out long n0); pts += n0; }
                            }
                            Check("地图：分给几个线程画和一个线程画完逐点相同", split, $"{looks} 处"); Check("地图：拖动前后重叠的地方逐点相同（名字不换地方）", drag && pts > 1000000, $"比了 {pts} 点");
                            {
                                // 拖动绝不改变文字排版：在几个缩放下拖遍全图，每个名字离城的位置都不动；小块拼出来的和一条线程从头画的逐点相同；后台备好以后拖过去，界面一块都不用画
                                var wrongT = new List<string>(); int drawn = 0, sea = 0, walked = 0; var mid7 = new System.Windows.Point(400, 300); var seed = new Random(5);
                                foreach (int notch in new[] { 0, 4, 9 })
                                {
                                    mv.Focus(ish0, 1); mv.FitAll(); for (int i = 0; i < notch; i++) mv.ZoomAt(mv.PointOf(ish0), 120); var say0 = mv.Said(); var first = mv.Shot(); mv.DragFrom(mid7);
                                    for (int i = 0; i < 24; i++)
                                    {
                                        var to = mid7 + new System.Windows.Vector(900 * Math.Sin(i / 3.8) + seed.Next(-9, 9), 520 * Math.Sin(i / 5.0) + seed.Next(-9, 9)); mv.DragTo(to); walked++; if (i % 6 != 5) continue;
                                        var say1 = mv.Said(); if (say1.Count != say0.Count || say1.Where((x, j) => x.text != say0[j].text || (x.at.TopLeft - say0[j].at.TopLeft).Length > 0.001).Any()) wrongT.Add($"{notch} 格：拖了 {i} 下，字的位置变了"); if (!Same(first, mv.Shot(), out _)) wrongT.Add($"{notch} 格：重叠的地方不一样"); if (!Same(mv.Shot(), mv.Shot(true), out _)) wrongT.Add($"{notch} 格：拼出来的和从头画的不一样");
                                    }
                                    await Until(() => mv.TilesNow.Idle); mv.DragTo(mid7 + new System.Windows.Vector(33, 21)); await Until(() => mv.TilesNow.Idle); mv.DragTo(mid7 + new System.Windows.Vector(33, 21) + new System.Windows.Vector(200, 150)); drawn += mv.Drew; sea = Math.Max(sea, mv.TilesNow.Kept.sea); mv.DragEnd();
                                }
                                Check("地图：拖动绝不改变文字排版，小块拼出来的和从头画的逐点相同", wrongT.Count == 0, $"拖了 {walked} 下 {string.Join("；", wrongT.Take(4))}"); Check("地图：屏幕外一圈后台先画好，拖过去界面不用画；整块是海的不存", drawn == 0 && sea > 0, $"现画 {drawn} 块，空块 {sea}");
                            }
                            mv.FitAll(); mv.ZoomAt(new System.Windows.Point(300, 300), 360); var z1 = mv.Shot(); int fine = z1.px.Distinct().Count(); Check("地图：缩放完当场就是按新缩放画的", mineC.Max(k => (mv.Drawn(k) - mv.PointOf(k)).Length) < 0.01 && fine > 500, $"{fine} 种颜色"); mv.Selected = null;
                        }
                        // 拖动、缩放时画面和城的真实位置对得上
                        var ish2 = mineC.First(k => k.Name == "石山御坊"); mv.FitAll();
                        double Off() => mineC.Max(k => (mv.Drawn(k) - mv.PointOf(k)).Length);
                        mv.DragFrom(new System.Windows.Point(300, 300)); mv.DragTo(new System.Windows.Point(377, 251)); double m_o1 = Off(); mv.DragEnd(); mv.ZoomAt(new System.Windows.Point(200, 400), 240); double m_o2 = Off();
                        Check("地图：拖动、滚轮缩放时，图和城的真实位置对得上（差不到 1 像素）", m_o1 < 1 && m_o2 < 1, $"{m_o1:0.00} / {m_o2:0.00}");
                        // 悬停信息跟着鼠标，不盖住鼠标、不出界；点城固定在城边；点空地收起
                        var hp = (HomePage)w.Page("map"); mv.Focus(ish2, 5); w.UpdateLayout(); hp.Tip.Show(null); mv.Selected = null;
                        var m_q0 = mv.PointOf(ish2); mv.HoverAt(m_q0); var m_b1 = hp.Tip.Box; mv.HoverAt(m_q0 + new System.Windows.Vector(5, 3)); var m_b2 = hp.Tip.Box;
                        var area = new System.Windows.Rect(0, 0, mv.ActualWidth, mv.ActualHeight);
                        bool stay = true; foreach (var edge in new[] { new System.Windows.Point(4, 4), new System.Windows.Point(mv.ActualWidth - 4, 4), new System.Windows.Point(4, mv.ActualHeight - 4), new System.Windows.Point(mv.ActualWidth - 4, mv.ActualHeight - 4) }) { hp.Tip.Follow(edge); stay &= area.Contains(hp.Tip.Box) && !hp.Tip.Box.Contains(edge); }
                        mv.HoverAt(new System.Windows.Point(-500, -500));
                        Check("地图：城的信息跟着鼠标走，到边上会换边，不挡鼠标；移开就没了", !m_b1.IsEmpty && Math.Abs(m_b2.X - m_b1.X - 5) <= 1 && Math.Abs(m_b2.Y - m_b1.Y - 3) <= 1 && stay && hp.Tip.Now == null, $"{m_b1} → {m_b2} {stay}");
                        mv.Pick(ish2); w.UpdateLayout(); System.Windows.Point PinAt() => hp.Pin.TranslatePoint(new System.Windows.Point(0, 0), mv);
                        var m_p1 = PinAt(); var m_c1 = mv.PointOf(ish2); mv.HoverAt(m_c1); bool quiet = hp.Tip.Now == null; mv.DragFrom(new System.Windows.Point(100, 100)); mv.DragTo(new System.Windows.Point(140, 80)); mv.DragEnd(); mv.Land(); w.UpdateLayout(); var m_p2 = PinAt(); bool shown = hp.Pin.IsVisible;
                        Check("地图：点了城，卡片固定在城旁边，跟着地图一起挪", shown && quiet && (m_p1 - m_c1).Length < 60 && Math.Abs(m_p2.X - m_p1.X - 40) <= 1 && Math.Abs(m_p2.Y - m_p1.Y + 20) <= 1, $"{m_p1} → {m_p2}");
                        foreach (var z in new[] { hp.Pin }) { var close = Descendants<System.Windows.Controls.Button>(z).First(k => (k.Content as string) == "×"); close.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
                        mv.HoverAt(mv.PointOf(ish2)); bool had = hp.Tip.Now != null; mv.FitAll(); Check("地图：跳到别处，旧的悬停信息不会留在屏幕上", had && hp.Tip.Now == null); mv.Focus(ish2, 5); mv.Selected = null;
                        Check("地图：卡片能收起", !hp.Pin.IsVisible && mv.Selected == null);
                        // 直接送屏的画面和停手后 WPF 画的是同一幅：拖一下、悬停一座城，两边逐点比
                        if (DirectBlit.On)
                        {
                           
                            mv.DragFrom(new System.Windows.Point(300, 300)); mv.DragTo(new System.Windows.Point(333, 281)); mv.DragEnd(); mv.HoverAt(mv.PointOf(mineC.First(k => k.Name == "岸和田城"))); var m_live = mv.LiveFrame(); var tipBox = hp.Tip.Box; hp.Tip.Show(null); mv.Land(); w.UpdateLayout(); var wpf = mv.WpfFrame();
                            int skip = 0, off = 0; for (int i = 0; i < m_live.Length; i++) { if (hidden(i)) { skip++; continue; } int a = (int)m_live[i], z = (int)wpf[i]; if (Math.Abs((a >> 16 & 255) - (z >> 16 & 255)) + Math.Abs((a >> 8 & 255) - (z >> 8 & 255)) + Math.Abs((a & 255) - (z & 255)) > 40) off++; }
                            bool hidden(int i) { int x = i % (int)mv.ActualWidth, y = i / (int)mv.ActualWidth; return tipBox.Contains(x, y) || Math.Min(x, mv.ActualWidth - 1 - x) + Math.Min(y, mv.ActualHeight - 1 - y) < 16; }
                            Check("地图：拖动时直接送屏的画面和停手后的画面一致", m_live.Length == wpf.Length && off < m_live.Length / 1000 && m_live.Distinct().Count() > 500, $"差 {off} / {m_live.Length} 点");
                        }
                        double Hue(Castle k) { var q = mv.LandOf(k); return System.Drawing.Color.FromArgb(q.R, q.G, q.B).GetHue(); }
                        double Gap(double x, double y) { double d = Math.Abs(x - y) % 360; return Math.Min(d, 360 - d); }
                        double hf = Hue(mineC.First(k => st.RoleOf(k) == "front")), hr3 = Hue(mineC.First(k => st.RoleOf(k) == "rear"));
                        var foes = st.Castles.Where(k => k.Force != st.PlayerCid).Select(Hue).Distinct().ToList();
                        {
                            // 地面就是游戏的领地：每块首尾相接；陆上路口（除了游戏没画边的小岛）落在自己的领地里，压着边的不超过几格
                            var t = Terrain.Last; var m0 = st.Geo.Map; var ends = m0.Borders.SelectMany(q => new[] { (q.A, q.P[0], q.P[1]), (q.A, q.P[q.P.Length - 2], q.P[q.P.Length - 1]), (q.B, q.P[0], q.P[1]), (q.B, q.P[q.P.Length - 2], q.P[q.P.Length - 1]) }).GroupBy(z => z);
                            var dry = m0.Nodes.Where(n => !n.Sea).ToList(); int inOwn = dry.Count(n => t.AreaAt(n.X, n.Y) == n.Area), wet = dry.Count(n => t.ShoreAt(n.X, n.Y) < -1.5 * Terrain.Cell);
                            Check("地图：领地的边首尾相接，陆上路口都在陆地上、九成五在自己的领地里", ends.All(z => z.Count() % 2 == 0) && m0.Borders.SelectMany(q => new[] { q.A, q.B }).Distinct().Count() == 77 && inOwn > dry.Count * 0.95 && wet == 0 && t.Lone > 5 && t.Lone < 20, $"{m0.Borders.Count} 条边，{inOwn} / {dry.Count} 在自己领地，小岛上 {t.Lone} 个，落在海里 {wet}，接不上的端点 {ends.Count(z => z.Count() % 2 != 0)}，{t.W}×{t.H} 格，算一次 {t.Ms:0} ms");
                            var again = WorldMap.FromJson(m0.ToJson()); Check("地图：每条街道都有真实走向，同一个路口的路接在一点上，存快照不走样", m0.Roads.Zip(again.Roads, (a, b) => a.Way.P.SequenceEqual(b.Way.P)).All(x => x) && m0.Roads.Count(r => r.Way.P.Length > 6) > 1900
                                && m0.Roads.SelectMany(r => new[] { (r.A, r.Way.P[0], r.Way.P[1]), (r.B, r.Way.P[r.Way.P.Length - 2], r.Way.P[r.Way.P.Length - 1]) }).Distinct().GroupBy(z => z.Item1).Count(g => g.Count() > 1) < 20, $"{m0.Roads.Sum(r => r.Way.Keep.Length)} 个点，同一路口接不拢的 {m0.Roads.SelectMany(r => new[] { (r.A, r.Way.P[0], r.Way.P[1]), (r.B, r.Way.P[r.Way.P.Length - 2], r.Way.P[r.Way.P.Length - 1]) }).Distinct().GroupBy(z => z.Item1).Count(g => g.Count() > 1)} 处");
                            Check("地图：领地里的地只归本领地的城", st.Geo.Holder(n => true).All(z => st.Geo.Node[z.Key].Area == m0.Nodes.First(n => n.Castle == z.Value).Area) && ReferenceEquals(Terrain.Of(m0), Terrain.Of(WorldMap.FromJson(m0.ToJson()))));
                        }
                        Check("地图：前线、后方、其他势力是三个分得开的色系", Gap(hf, hr3) >= 40 && foes.All(h => Gap(h, hr3) >= 90 && Gap(h, hf) >= 25), $"前线 {hf:0}° 后方 {hr3:0}° 其他势力 {string.Join("/", foes.Select(h => h.ToString("0")))}°");
                    }
                    Check("未探明：只有捷径和金山、银山；没发现的特产当没有", st.Finds.All(f => (f.Road != null) != (f.Mine != null)) && st.Finds.All(f => f.Kind == "捷径" || f.Kind == "矿山"));
                    // 身份只看游戏记的：到了元服年未元服的、死了的、这局没有的、被俘的都不算登场；被俘的留在名单里
                    var tag = st.Offs.ToLookup(o => o.Status);
                    Check("登场：按游戏记的身份，不拿元服年和今年比", tag[OfficerStatus.Serving].Count() > 300 && st.Offs.All(o => o.InPlay == (o.DebutText == "是" || o.DebutText == "浪人"))
                        && tag[OfficerStatus.Child].Any(o => o.Debut <= st.CurrentYear && !o.InPlay) && tag[OfficerStatus.Absent].Any(o => o.Debut <= st.CurrentYear && o.DebutText == "已故") && st.Offs.Where(o => o.DebutText == "已故").All(o => o.Death < st.CurrentYear),
                        string.Join("　", st.Offs.GroupBy(o => o.Status).OrderBy(g => g.Key).Select(g => g.Key + " " + g.Count())));
                    var jail = tag[OfficerStatus.Captive].ToList(); var odawara = st.Castles.First(k => k.Name == "小田原城");
                    Check("俘虏：写出被谁抓、部队属哪座城、去哪；自己不算在移动，也不算在城人数", jail.Count == 5 && jail.All(o => o.DebutText == "俘虏" && o.ActionText == "被俘 · 北条氏綱" && st.HeldNote(o) == "被北条家的北条氏綱俘虏，部队属小田原城，出阵在富士吉田城"
                        && st.DestOf(o) == null && st.CastleOfOfficer(o) == odawara) && st.HeldAt(odawara).Count == 5, string.Join("；", jail.Select(st.HeldNote).Distinct()));
                    var shiki = st.Offs.First(o => o.Name == "敷地藤安");
                    Check("出阵：不算搬家（所属不变，不当成正在前往），手上还有别的命令时两样都写", st.DestOf(shiki) == null && shiki.ActionText == "密谈 · 出阵→石山御坊" && !shiki.Free
                        && st.Offs.Where(o => o.UnitLead >= 0).All(o => st.DestOf(o) == null && !o.Free) && st.Offs.Any(o => o.UnitText == "出阵返回") && st.Offs.Any(o => o.UnitText.StartsWith("攻打")));
                    Check("城池：武将数只算这家在任的；浪人、俘虏另算，这一局不在的不挂在城下", st.Castles.All(k => k.NOfficers == k.Officers.Count(i => st.ByIdx[i].Force == k.Force && st.ByIdx[i].Status == OfficerStatus.Serving))
                        && st.Castles.All(k => k.Officers.All(i => st.ByIdx[i].Status != OfficerStatus.Absent)) && st.Castles.Sum(k => st.RoninAt(k).Count) == 3);
                    var saito = st.Castles.First(k => k.Name == "稻葉山城");
                    Check("势力：0 号势力（齋藤家）是真的势力，不当成没有势力", saito.Force == 0 && st.ForceLabel(0) == "齋藤家" && st.ForceLabel(-1) == "—" && st.CorpsList.Any(x => x.Key == 0) && st.Offs.Any(o => o.Force == 0 && o.Name == "齋藤道三"));
                    // 捷径三种：已探明的当路走，未探明的和本局没有的都不算；未探明的归直线最近的城，巡察那座城能找到
                    var hid = st.Geo.Map.Roads.Where(r => r.Hidden).ToList();
                    Check("捷径：已探明 / 未探明 / 本局没有 分得开，未探明的每条都写得出巡察哪座城", st.Geo.Map.Roads.Count(r => r.Shortcut && !r.Hidden && !r.Absent) > 50 && hid.Count > 10 && st.Geo.Map.Roads.Count(r => r.Absent) > 10
                        && st.Finds.Count(f => f.Road != null) == hid.Count && st.Finds.All(f => f.Castle != null && f.Text.Length > 0), $"未探明 {hid.Count}");
                    var usuki = st.Geo.Map.Nodes.First(n => n.Name == "朝日嶽"); var matsuo = st.Geo.Map.Nodes.First(n => n.Name == "豐後松尾");
                    Check("捷径：朝日嶽–豐後松尾（游戏里已探明）按能走的路算", st.Geo.Map.Roads.Any(r => r.Shortcut && !r.Hidden && !r.Absent && new[] { r.A, r.B }.Contains(usuki.Id) && new[] { r.A, r.B }.Contains(matsuo.Id)));
                    var cut = WorldMap.FromJson(wm.ToJson()); foreach (var r in cut.Roads.Where(r => r.Flag == 1)) r.Flag = 3;
                    { var cutN = new Geo(cut).Nearest; Check("捷径：探明了才接得上（全改成未探明，有的路口就归别的城或谁也走不到）", st.Geo.Nearest.Any(k => !cutN.TryGetValue(k.Key, out int v) || v != k.Value)); }
                    Check("矿山：金山、银山和没发现的都在，快照读回一致", st.Geo.Map.Mines.Any(m => m.Silver) && st.Geo.Map.Mines.Any(m => !m.Silver) && st.Finds.Count(f => f.Mine != null) == st.Geo.Map.Mines.Count(m => !m.Found)
                        && WorldMap.FromJson(wm.ToJson()).Mines.Select(m => (m.X, m.Y, m.Silver, m.Found)).SequenceEqual(wm.Mines.Select(m => (m.X, m.Y, m.Silver, m.Found))), $"{wm.Mines.Count} 处");
                    // 城池页：部署到这里的人（到没到都算）和在城里的人都列出来
                    var pc = st.Castles.Where(k => k.Force == st.PlayerCid && st.Plan.TryGetValue(k.Idx, out var pp) && !pp.IsEmpty).OrderByDescending(k => k.NOfficers).FirstOrDefault();
                    {
                        // 配队页上面那张表的「编制」：本队以外还在哪支队、是不是散将；都没有写「—」，不写本队自己
                        var tpE = (TeamPage)w.Page("team"); var badE = new List<string>(); var meE = st.Squads.First(q => st.SquadCastle(q) == null && q.Bench.Count >= 2); var otherE = st.Squads.First(q => q.Id != meE.Id && !q.All().Contains(meE.Bench[0])); int whoE = meE.Bench[0];
                        otherE.Target.Add(whoE); w.ShowSquad(st.Squads.First(q => q.Id != meE.Id)); await Idle(); w.ShowSquad(meE); await Idle(); int peE = tpE.Lineups.ColIndex("plan"); string CellE(int i) => tpE.Lineups.Rows.First(r => r.Tag is Officer oe && oe.Idx == i).T[peE];
                        if (!CellE(whoE).Contains(otherE.Name + " 目标")) badE.Add("没写另一支队：" + CellE(whoE));
                        foreach (var r in tpE.Lineups.Rows.Where(r => r.Tag is Officer)) { var oe = (Officer)r.Tag; var want = st.PlanText(oe, meE); if (want.Length > 0 ? !r.T[peE].Contains(want) : r.T[peE] != "—") badE.Add($"{oe.Name}：{r.T[peE]}，应有 {want}"); if (r.T[peE].Contains(meE.Name + " ")) badE.Add(oe.Name + " 写了本队自己"); }
                        otherE.Target.Remove(whoE); w.ShowSquad(otherE); await Idle();
                        var goneE = st.Squads.FirstOrDefault(q => st.SquadCastle(q) != null && q.Deployed().Any()); if (goneE != null) { w.ShowSquad(goneE); await Idle(); foreach (var r in tpE.Lineups.Rows.Where(r => r.Tag is Officer)) if (st.Reconcile().Planned.TryGetValue(((Officer)r.Tag).Idx, out var ie) && ie.Kind == ReconKind.Ok && !r.T[peE].StartsWith(ie.StatusText)) badE.Add("部署了的队没写到位情况：" + r.T[peE]); }
                        Check("配队页：本队武将的「编制」写着此外还在哪支队、是不是散将，部署了的前面写到位没有", badE.Count == 0, string.Join("；", badE.Take(6)));
                    }
                    {
                        // 宽裕的武将表多写的几列：每格对得上表头，和面板、详情说的一样；窗口窄了先收它们
                        var badW = new List<string>(); int nW = 0; var whoW = st.CorpsMembers().First(o => st.GoalOf(o) is Goal g && g.Reachable && st.CastleOfOfficer(o) is Castle k && k.Force == st.PlayerCid); var homeW = st.CastleOfOfficer(whoW);
                        void SeeW(string page, Table t)
                        {
                            foreach (var r in t.Rows.Where(r => !r.IsSection && r.Tag is Officer))
                            {
                                var o = (Officer)r.Tag; string At(string k) => r.T[t.ColIndex(k)]; nW++;
                                if (r.T.Length != t.Cols.Count) { badW.Add($"{page} {o.Name} 格子 {r.T.Length} 列 {t.Cols.Count}"); break; }
                                var tiles = st.S.GrowthById.TryGetValue(o.Growth, out var gt) ? gt.Skills.Select(x => SkillBoard.ForOfficer(st.S, o, x.skill, x.val, false)).ToList() : new List<SkillTile>(); var goal = st.GoalOf(o);
                                if (At("skills") != (tiles.Count == 0 ? "—" : $"{tiles.Count(x => x.Tone == 0)} / {tiles.Count}") || At("service") != o.DebutText || At("goal") != (goal == null ? "" : st.S.SkillName(goal.Skill) + " " + goal.StateText) || At("castle") != o.CastleText || At("action") != o.ActionText) badW.Add($"{page} {o.Name}：{string.Join("|", r.T)}");
                            }
                        }
                        w.ShowCastle(homeW); await Idle(); var cW = ((CastleDetailPage)w.Page("castle")).Table; SeeW("城池详情", cW); foreach (var k in new[] { "service", "skills", "goal" }) if (!cW.VisibleCols.Contains(k)) badW.Add("城池详情没有 " + k);
                        w.ShowOfficer(whoW); await Idle(); var sW = ((OfficerDetailPage)w.Page("officer")).Table; SeeW("同类型武将", sW); w.ShowGrowthType(whoW.Growth); await Idle(); var gW = w.Page(w.Current.Page).Tables.Last(); SeeW("成长类型", gW); if (!sW.VisibleCols.Contains("skills") || !gW.VisibleCols.Contains("skills")) badW.Add("同类型 / 成长类型没有专长列");
                        w.OnTab("dispatch"); await Idle(); var dW = ((DispatchPage)w.Page("dispatch")).Table; foreach (var r in dW.Rows.Where(r => !r.IsSection)) { nW++; if (r.T.Length != dW.Cols.Count || r.Tag is ReconItem it && it.O != null && (r.T[dW.ColIndex("lead")] != it.O.Shown(0).ToString() || r.T[dW.ColIndex("status")] != it.StatusText)) { badW.Add("调动明细 " + string.Join("|", r.T)); break; } }
                        Check("宽裕的武将表：登场、专长、培养目标每格对得上，和面板一致；调动明细有四维", badW.Count == 0 && nW > 10, $"查了 {nW} 行 " + string.Join("；", badW.Take(6)));
                    }
                    {
                        // 城池详情的「操作」：和部署页同一套，点了马上生效；别家的城没有这一列
                        var cdO = (CastleDetailPage)w.Page("castle"); var badO = new List<string>(); int opO = cdO.Table.ColIndex("op"); if (cdO.Table.Cols.Last().Key != "op") badO.Add("操作不在最后一列");
                        var homeO = st.Castles.First(k => k.Force == st.PlayerCid && st.Plan.TryGetValue(k.Idx, out var po) && po.Squads.Any(q => st.SquadById(q)?.Deployed().Any() == true) && k.Officers.Any(i => st.ByIdx.TryGetValue(i, out var oo) && oo.Force == k.Force && oo.InPlay && !oo.Held && Acts.OpOf(st, k, oo) == "加入"));
                        w.ShowCastle(homeO); await Idle(); Row AtO(int i) => cdO.Table.Rows.First(r => r.Tag is Officer oo && oo.Idx == i);
                        var joinO = (Officer)cdO.Table.Rows.First(r => r.Tag is Officer && r.T[opO] == "加入").Tag; cdO.OnOp(AtO(joinO.Idx)); await Idle(); if (st.LooseCastle(joinO.Idx) != homeO.Idx || AtO(joinO.Idx).T[opO] != "移出") badO.Add("加入没生效");
                        cdO.OnOp(AtO(joinO.Idx)); await Idle(); if (st.LooseCastle(joinO.Idx) != null || AtO(joinO.Idx).T[opO] != "加入") badO.Add("移出没生效");
                        var outO = (Officer)cdO.Table.Rows.First(r => r.Tag is Officer && r.T[opO] == "撤队").Tag; var teamO = st.Squads.First(q => q.Deployed().Contains(outO.Idx) && st.SquadCastle(q) == homeO.Idx); cdO.OnOp(AtO(outO.Idx)); await Idle(); if (st.SquadCastle(teamO) != null) badO.Add("撤队没生效");
                        w.UndoLast(); await Idle(); if (st.SquadCastle(st.SquadById(teamO.Id)) != homeO.Idx) badO.Add("撤销没回来");
                        w.ShowDeploy(homeO); await Idle(); var dpO = (DeployPage)w.Page("deploy"); foreach (var r in dpO.PlanTable.Rows.Where(r => r.Tag is Officer)) if (cdO.Table.Rows.FirstOrDefault(x => x.Tag is Officer oo && oo.Idx == ((Officer)r.Tag).Idx) is Row mate && mate.T[opO] != r.T.Last()) badO.Add($"{r.T[0]} 两页写的不一样");
                        w.ShowCastle(st.Castles.First(k => k.Force >= 0 && k.Force != st.PlayerCid)); await Idle(); if (cdO.Table.VisibleCols.Contains("op")) badO.Add("别家的城也有操作列");
                        Check("城池详情：操作列和部署页同一套，加入、移出、撤队点了就生效，能撤销", badO.Count == 0, homeO.Name + " " + string.Join("；", badO));
                    }
                    if (pc != null)
                    {
                        w.ShowCastle(pc); await Idle();
                        var tb = ((CastleDetailPage)w.Page("castle")).Table; var ids = new HashSet<int>(tb.Rows.Where(r => r.Tag is Officer).Select(r => ((Officer)r.Tag).Idx));
                        var pl = st.Plan[pc.Idx]; var want = pl.Loose.Concat(pl.Squads.SelectMany(q => st.SquadById(q).Deployed())).Where(st.ByIdx.ContainsKey).ToList();
                        int di = tb.Cols.FindIndex(x => x.Key == "plan"), ai = tb.Cols.FindIndex(x => x.Key == "action"), mi = tb.Cols.FindIndex(x => x.Key == "mark");
                        Check("城池页：部署到这里的和在城里的武将都在表里，没到位的写「→ 城」，没有重复", want.Count > 0 && want.All(ids.Contains) && pc.Officers.Where(st.ByIdx.ContainsKey).All(ids.Contains) && tb.Rows.Count(r => r.Tag is Officer) == ids.Count
                            && tb.Rows.Where(r => r.Tag is Officer).All(r => r.T.Length == tb.Cols.Count && (st.DeployOf((Officer)r.Tag) is var dq && dq.castle != null && !dq.there ? r.T[di].EndsWith(Rows.Arrow + dq.castle.Name) : !r.T[di].Contains(Rows.Arrow)) && r.T[ai] == ((Officer)r.Tag).ActionText),
                            $"{pc.Name}：部署 {want.Count}，在城 {pc.Officers.Count(st.ByIdx.ContainsKey)}，共 {ids.Count}");
                    }
                }
                {
                    // 开发度和升级：各格开发值合计 = 城池当前值；能升级 = 到了游戏参数里的门槛
                    var pr = st.Tables.Params;
                    Check("参数：升级门槛读自游戏（35 / 60 / 85）", pr != null && pr.Auto == 35 && pr.Up2 == 60 && pr.Up3 == 85 && Core.DevPlan.ExtendCost == pr.Extend && Core.DevPlan.RezoneCost == pr.Rezone);
                    Check("区块：各格开发值合计 = 城池当前值", st.Castles.All(k => k.Districts.Where(d => d.Kind == 0).Sum(d => d.Cur) == k.Koku && k.Districts.Where(d => d.Kind == 1).Sum(d => d.Cur) == k.Commercial && k.Districts.Where(d => d.Kind == 2).Sum(d => d.Cur) == k.Barrack));
                    var ups = st.Castles.SelectMany(k => k.Districts.Select(d => (d, u: st.UpOf(k, d)))).Where(x => x.d.Kind >= 0).ToList();
                    Check("升级：开发度够的 = 到了门槛、没在建、有下一级", ups.All(x => x.u.Ready == (x.d.Building == "" && x.u.Next.Count > 0 && x.u.Level > 0 && 100L * x.d.Cur >= (long)pr.NeedFor(x.u.Level + 1) * x.d.Cap)) && ups.Any(x => x.u.Ready) && ups.Any(x => x.u.Top),
                        $"能升 {ups.Count(x => x.u.Ready)}　在建 {ups.Count(x => x.u.Building)}　到顶 {ups.Count(x => x.u.Top)}");
                    // 可升级几级：没到三级且有下一级的都算，差的开发度和门槛对得上；到顶的再开发也没有下一级
                    Check("升级余地：到顶 = 没有下一级；差的开发度补上正好到门槛", ups.All(x => x.u.Building || x.u.Top == (x.u.Next.Count == 0) && (x.u.Left > 0) == (x.u.Next.Count > 0) && x.u.Level + x.u.Left <= 3
                        && (x.u.Next.Count == 0 || 100L * (x.d.Cur + x.u.Gap) >= (long)x.u.Need * x.d.Cap && (x.u.Gap == 0 || 100L * (x.d.Cur + x.u.Gap - 1) < (long)x.u.Need * x.d.Cap))),
                        $"没到顶 {ups.Count(x => x.u.Left > 0)}　到顶 {ups.Count(x => x.u.Top)}");
                    // 升完能涨多少：把每格选的设施放进规划里重算，三项上限对得上
                    int gainBad = 0; int gainSum = 0; string gainWhy = "";
                    foreach (var k in st.Castles.Where(k => k.Districts.Count > 0))
                    {
                        var rm = st.RoomOf(k); var pl = new Core.DevPlan(k.Districts, st.Tables.Facilities);
                        foreach (var d in k.Districts.Where(d => d.Kind >= 0)) pl.Picks[d.Slot] = new Core.DevPlan.Pick(d.Kind, rm.Picks[d.Slot]);
                        var tot = pl.Totals(); var cap0 = new[] { k.KokuMax, k.CommercialMax, k.BarrackMax };
                        for (int z = 0; z < 3; z++) if (Math.Min(9999, tot[z]) - cap0[z] != rm.Gain[z]) { gainBad++; gainWhy += $"　{k.Name} {z}：规划 {tot[z]} 现 {cap0[z]} 余地 {rm.Gain[z]}"; }
                        gainSum += rm.Gain.Sum();
                    }
                    Check("升级余地：升到顶能涨多少，和区块规划重算的一致", gainBad == 0 && gainSum > 0, $"合计 +{gainSum}，不符 {gainBad}{gainWhy}");
                    // 扩张：每座城已开的块数都不超过人口允许的；差的人口补上正好多一块
                    var full = st.Castles.Where(k => k.Districts.Count > 0).Select(k => (k, r: st.RoomOf(k), n: k.Districts.Count(d => d.Kind >= 0))).ToList();
                    Check("扩张：全部城已开的块数都在人口允许以内（门槛读自游戏参数）", pr.PlotPop.SequenceEqual(new[] { 20000, 25000, 30000, 35000, 40000, 45000, 50000 }) && full.All(x => x.n <= pr.PlotsFor(x.k.Population)),
                        $"现在能开 {full.Where(x => x.k.Force == st.PlayerCid).Sum(x => x.r.OpenNow)} 块");
                    Check("扩张：差的人口补上正好多开一块", full.All(x => x.r.PopGap == 0 || pr.PlotsFor(x.k.Population + x.r.PopGap) == x.n + x.r.OpenNow + 1 && pr.PlotsFor(x.k.Population + x.r.PopGap - 1) == x.n + x.r.OpenNow) && full.Any(x => x.r.PopGap > 0));
                    // 门槛跟着参数走：改了 param 判断就变
                    var strict = new GameParams { Auto = 35, Up2 = 100, Up3 = 100, Extend = 3000, Rezone = 3000, PlotPop = pr.PlotPop };
                    Check("升级：门槛跟着游戏参数变", st.Castles.SelectMany(k => k.Districts).Count(d => Core.UpState.Of(d, st.Tables.Facilities, strict, true).Ready) < ups.Count(x => x.u.Ready));
                    // 正在往上建的格，开发度都过了门槛（反过来验证 60 / 85）
                    var fc = st.Tables.Facilities;
                    var doing = st.Castles.SelectMany(k => k.Districts).Where(d => d.Building != "" && d.FacId >= 0).Select(d => (d, to: fc.FirstOrDefault(f => f.Name == d.Building))).Where(x => x.to != null && x.to.Pre == x.d.FacId).ToList();
                    Check("升级：游戏里正在升级的格都过了门槛", doing.Count > 0 && doing.All(x => 100L * x.d.Cur >= (long)pr.NeedFor(x.to.Tier) * x.d.Cap), $"{doing.Count} 格");
                }
                {
                    // 全局搜索：原文 / 拼音首字母都找得到，回车就到
                    var all = Find.All(w).ToList();
                    FindItem Best(string q) => all.OrderByDescending(x => x.Score(q)).First();
                    var who = st.CorpsMembers().First(x => x.InPlay && st.Offs.Count(y => y.Name == x.Name) == 1);
                    bool f1 = Best(who.Name).Name == who.Name, f2 = Best("石山").Name.StartsWith("石山") && Best("石山御坊").Kind == "城池";
                    bool f3 = all.Where(x => x.Score("ssyf") > 0).Any(x => x.Name == "石山御坊");
                    {
                        // 首字母正好对上的排最前；同时匹配多类时每类都带几个
                        w.Pick("测试", all); await Task.Delay(260); await Idle();
                        var ps = (Palette)w.Modal.Card;
                        ps.Box.Text = "ss"; await Idle();
                        var hs = ps.Hits.ToList(); var kinds = hs.Select(x => x.Kind).Distinct().ToList();
                        var should = all.Where(x => x.Score("ss") > 0).Select(x => x.Kind).Distinct().ToList();
                        bool grouped = kinds.Count == hs.Where((x, i) => i == 0 || hs[i - 1].Kind != x.Kind).Count();
                        Check("搜索：ss 先出「神速」（战法和专长），每个有匹配的类型都带几个", hs[0].Name == "神速" && hs.Any(x => x.Kind == "战法" && x.Name == "神速") && hs.Any(x => x.Kind == "专长" && x.Name == "神速")
                            && should.All(kinds.Contains) && kinds.All(k => hs.Count(x => x.Kind == k) >= Math.Min(2, all.Count(x => x.Kind == k && x.Score("ss") > 0))) && grouped && hs.Count <= 14, string.Join(" ", hs.Select(x => x.Kind + "·" + x.Name)));
                        ps.Box.Text = "syjx"; await Idle();
                        Check("搜索：人名首字母完整对上的排第一", ps.Hits.Count > 0 && ps.Hits[0].Name == "松永久秀", string.Join(" ", ps.Hits.Take(3).Select(x => x.Name)));
                        w.Modal.Close(); await Idle();
                    }
                    {
                        // 挑配队 / 挑城：全列出来能滚，方向键走到的那行总在画面里；打成员的名字也找得到那一队；「共 N 个」点开只看这一类
                        var manned = st.Squads.First(x => x.Deployed().Count() > 0); var mate = st.ByIdx[manned.Deployed().Last()];
                        Acts.PickSquadFor(w, who, "bench"); await Idle(); var pq = (Palette)w.Modal.Card; int nq = pq.Hits.Count; double roll = pq.Scroller.ScrollableHeight;
                        void Key6(System.Windows.Input.Key k6) => pq.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, System.Windows.PresentationSource.FromVisual(w), 0, k6) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
                        Key6(System.Windows.Input.Key.Up); await Idle(); bool atEnd = Math.Abs(pq.Scroller.VerticalOffset - roll) < 1; Key6(System.Windows.Input.Key.Down); await Idle(); bool atTop6 = pq.Scroller.VerticalOffset < 1;
                        pq.Box.Text = mate.Name; await Idle(); bool byMate = pq.Hits.Any(x => x.Name == manned.Name) && pq.Hits.First(x => x.Name == manned.Name).SubFor(mate.Name).Contains(mate.Name); w.Modal.Close();
                        w.Pick("测试", all); await Idle(); pq = (Palette)w.Modal.Card; pq.Box.Text = "ss"; await Idle(); int some = pq.Hits.Count(x => x.Kind == "武将"); pq.Only("武将"); await Idle();
                        bool allOf = pq.Hits.All(x => x.Kind == "武将") && pq.Hits.Count == all.Count(x => x.Kind == "武将" && x.Score("ss") > 0) && pq.Hits.Count > some; pq.Box.Text = "s"; await Idle(); bool mixed = pq.Hits.Select(x => x.Kind).Distinct().Count() > 1; w.Modal.Close(); await Idle();
                        Check("挑选列表：全部列出、能滚动，方向键选到的总在画面里；打成员名找得到配队；「共 N 个」能展开这一类", nq == st.Squads.Count && roll > 0 && atEnd && atTop6 && byMate && allOf && mixed, $"{nq} 队 滚 {roll:0} {atEnd} {atTop6} {byMate} {allOf} {mixed}");
                    }
                    string went = null;
                    w.Pick("测试", all.Where(x => x.Kind == "城池").Select(x => new FindItem { Kind = x.Kind, Name = x.Name, Sub = x.Sub, Weight = x.Weight, Go = () => went = x.Name })); await Idle();
                    var pal = w.Modal.Card as Palette;
                    if (pal != null)
                    {
                        bool typed = System.Windows.Input.FocusManager.GetFocusedElement(w) == pal.Box;
                        await Task.Delay(260); await Still(() => pal.Box.TranslatePoint(new System.Windows.Point(0, 0), w).Y);   // 等进场动画放完
                        double y0 = pal.Box.TranslatePoint(new System.Windows.Point(0, 0), w).Y;
                        pal.Box.Text = "石山御坊"; await Idle();
                        double y1 = pal.Box.TranslatePoint(new System.Windows.Point(0, 0), w).Y;
                        Check("搜索：打开就能打字；结果变少时输入框不跳", typed && Math.Abs(y1 - y0) < 0.5, $"{typed} {y0:0} → {y1:0}");
                        // 用鼠标点那一行（走真正的鼠标事件）
                        var line = Descendants<System.Windows.Controls.Border>(pal).First(x => x.Cursor == System.Windows.Input.Cursors.Hand);
                        line.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = System.Windows.UIElement.MouseLeftButtonUpEvent });
                    }
                    await Idle();
                    Check("搜索：原文 / 首字母都找得到，选中就执行并关窗", f1 && f2 && f3 && pal != null && went == "石山御坊" && !w.Modal.IsOpen, $"{f1} {f2} {f3} → {went}");
                    w.ShowTactic("赤备"); await Idle();
                    var tl = (TacticListPage)w.Page("alltactic");
                    Check("战法页：从别处点过来选中它，右边列出本势力会的人", w.Current.Page == "alltactic" && tl.Table.Selected?.T[0] == "赤备" && tl.Members.Rows.All(r => ((Officer)r.Tag).TacticName == "赤备")
                        && tl.Members.Rows.Count == st.CorpsMembers().Count(x => x.TacticName == "赤备"), $"{tl.Members.Rows.Count} 人");
                }
                if (w.IsVisible)
                {
                    // 弹窗轻模态：点主窗口任意处 = 取消并关闭，点击不落到主窗口
                    var dlg = new TeamSkillsDialog(w, st, st.ActiveSquad);
                    bool reached = false;
                    System.Windows.Input.MouseButtonEventHandler probe = (s2, e2) => reached = true;
                    w.AddHandler(System.Windows.Input.Mouse.MouseDownEvent, probe, false);
                    _ = w.Dispatcher.BeginInvoke(new Action(() => w.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                        System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseDownEvent })),
                        DispatcherPriority.ApplicationIdle);
                    var res = dlg.ShowDialog();
                    w.RemoveHandler(System.Windows.Input.Mouse.MouseDownEvent, probe);
                    Check("弹窗：点主窗口 = 取消并关闭（点击不落到主窗口）", res == false && !dlg.IsVisible && !reached);

                    // 点右上角 ×：系统直接关窗；关窗过程中主窗口被激活，不能再触发一次 Close（以前会抛异常）
                    var dlg2 = new TeamSkillsDialog(w, st, st.ActiveSquad);
                    Exception closeErr = null;
                    dlg2.Closing += (s2, e2) => { try { w.Activate(); } catch (Exception ex) { closeErr = ex; } };
                    _ = w.Dispatcher.BeginInvoke(new Action(() => { try { dlg2.Close(); } catch (Exception ex) { closeErr = ex; } }), DispatcherPriority.ApplicationIdle);
                    var res2 = dlg2.ShowDialog();
                    Check("弹窗：点右上角 × 关闭不报错（关窗时主窗口被激活也不再关第二次）", closeErr == null && res2 == false && !dlg2.IsVisible, closeErr?.Message ?? "");
                }

                // ---------- 全部表格：1580×900 下列不出界，顺便报每张表还剩多宽（加列前看这里） ----------
                {
                    var widths = new List<string>();
                    var bad = new List<string>(); var cut = new List<string>();
                    // 滚动条浮在内容上：悬停变宽时内容一个像素也不能动
                    var pushed = new List<string>(); int barsSeen = 0;
                    void Bars(string where, System.Windows.DependencyObject root)
                    {
                        foreach (var sv in Descendants<System.Windows.Controls.ScrollViewer>(root).Where(x => x.IsVisible))
                            foreach (var name in new[] { "PART_VerticalScrollBar", "PART_HorizontalScrollBar" })
                            {
                                if (!(sv.Template?.FindName(name, sv) is System.Windows.Controls.Primitives.ScrollBar b7) || !b7.IsVisible || !(sv.Template.FindName("PART_ScrollContentPresenter", sv) is System.Windows.FrameworkElement body)) continue;
                                barsSeen++; bool tall = name == "PART_VerticalScrollBar"; var size = tall ? System.Windows.FrameworkElement.WidthProperty : System.Windows.FrameworkElement.HeightProperty;
                                double thin = tall ? body.ActualWidth : body.ActualHeight; b7.SetValue(size, 12.0); w.UpdateLayout(); double wide = tall ? body.ActualWidth : body.ActualHeight; b7.ClearValue(size); w.UpdateLayout();
                                if (Math.Abs(thin - wide) > 0.1 || (tall ? sv.ActualWidth - sv.Padding.Left - sv.Padding.Right - thin : 0) > 1) pushed.Add($"{where} {sv.GetType().Name} {thin:0} → {wide:0} / {sv.ActualWidth:0}");
                            }
                    }
                    var probe = st.CorpsMembers().First();
                    var nav = new List<(string key, Action go)>
                    {
                        ("list", () => w.OnTab("list")), ("allgrowth", () => w.OnTab("allgrowth")), ("allskill", () => w.OnTab("allskill")), ("allcastles", () => w.OnTab("castles")),
                        ("alltactic", () => w.OnTab("alltactic")), ("map", () => w.OnTab("map")), ("train", () => w.OnTab("train")), ("team", () => w.OnTab("team")), ("deploy", () => w.OnTab("deploy")), ("dispatch", () => w.OnTab("dispatch")),
                        ("officer", () => w.ShowOfficer(probe)), ("growth", () => w.ShowGrowthType(probe.Growth)),
                        ("skill", () => w.ShowSkill(st.S.Skills.OrderByDescending(k => st.CorpsMembers().Count(x => st.S.GrowthById.TryGetValue(x.Growth, out var gg) && gg.Skills.Any(v => v.skill == k.Id))).First().Id)),
                        ("castle", () => w.ShowCastle(st.Castles.OrderByDescending(c => c.Officers.Count).First())),
                    };
                    ((OfficerListPage)w.Page("list")).Absent.Set(false);
                    foreach (var (key, go) in nav)
                    {
                        go(); await Idle(); Bars(key, w);
                        int ti = 0;
                        if (w.Page(key) is TeamPage tpc) cut.AddRange(tpc.SquadTable.CutNames().Select(x => "配队列表 " + x)); if (w.Page(key) is DeployPage dpc) cut.AddRange(dpc.CastleTable.CutNames().Select(x => "部署城池 " + x)); if (w.Page(key) is HomePage hpc) { hpc.ShowSide("site"); await Idle(); cut.AddRange(hpc.SiteList.CutNames().Select(x => "筑城表 " + x)); hpc.ShowSide("castles"); hpc.SetLayer("role"); await Idle(); }
                        foreach (var t in w.Page(key).Tables)
                        {
                            ti++;
                            if (t.List.ActualWidth <= 0 || !(t.List.View is System.Windows.Controls.GridView gv)) continue;
                            double need = 0;
                            for (int i = 0; i < gv.Columns.Count && i < t.Cols.Count; i++) need += t.Cols[i].Fill ? t.Cols[i].Width : gv.Columns[i].Width;
                            double slack = t.List.ActualWidth - need - 6;
                            cut.AddRange(t.CutNames().Select(x => $"{key}#{ti} {x}"));
                            widths.Add($"{key}#{ti}{(t.Cols.Any(c => c.Key == "tactic") ? "(战法)" : "")} {slack:0}");
                            if (slack < -0.5) bad.Add($"{key}#{ti} 超出 {-slack:0}");
                        }
                    }
                    Acts.PickSquadFor(w, probe, "bench"); await Idle(); Bars("选择列表", w.Modal); w.Modal.Close(); await Idle();
                    Check("滚动条：每一页的滚动条都浮在内容上，悬停变宽不挤内容", pushed.Count == 0 && barsSeen >= 10, $"{barsSeen} 条　" + string.Join("；", pushed));
                    var noTactic = widths.Where(x => x.StartsWith("skill#2") || x.StartsWith("dispatch#1") || x.StartsWith("train#3")).Where(x => !x.Contains("(战法)")).ToList();
                    Check("战法列：有空间的武将表都带（专长详情能练成的武将、调动明细、培养进度也加上）", noTactic.Count == 0, string.Join("，", noTactic));
                    Check("全部表格：名称都写得全，不缩字", cut.Count == 0, string.Join("；", cut));
                    Check("全部表格：列总宽都在表宽以内（1580×900 不出横向滚动）", bad.Count == 0, (bad.Count > 0 ? string.Join("，", bad) + "；" : "") + "余宽 " + string.Join(" · ", widths));
                    {
                        // 种类、状态、人名、城名这些短词省掉一个字就认不出来：正常和最小的窗口下都要写全，连屏幕外的行一起查
                        var lost9 = new List<string>(); var lean9 = new HashSet<string>(); int boxes9 = 0; double w9 = w.Width, m9 = w.MinWidth; w.MinWidth = m9 - 16;   // 真窗口的边框要占 16
                        var cp9 = (CastleListPage)w.Page("allcastles"); void Flip() => cp9.Build.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        foreach (double wide in new[] { w9 - 16, m9 - 16 })
                        {
                            w.Width = wide; w.OnTab("castles"); Flip();
                            void Note(string where, IEnumerable<Table> ts) { int ti = 0; foreach (var t in ts) { ti++; if (t.List.ActualWidth > 0) { lost9.AddRange(t.CutWords().Select(x => $"{wide:0} {where}#{ti} {x}")); foreach (var rv in Descendants<RowView>(t.List)) boxes9 += Leaning(rv, x => lean9.Add($"{where}#{ti} {x}")); } } }
                            foreach (var (key, go) in nav) { go(); await Idle(); Note(key, w.Page(key).Tables); if (w.Page(key) is DeployPage d9) Note("部署城池", new[] { d9.CastleTable }); if (w.Page(key) is TeamPage t9) Note("配队列表", new[] { t9.SquadTable }); }
                            foreach (var c9 in st.Plan.Where(x => !x.Value.IsEmpty).Select(x => st.CastleByIdx(x.Key)).Where(x => x != null).ToList()) { w.ShowDeploy(c9); await Idle(); Note("部署 " + c9.Name, w.Page("deploy").Tables); }
                            foreach (var s9 in st.Squads.Take(12).ToList()) { w.ShowSquad(s9); await Idle(); Note("配队 " + s9.Name, w.Page("team").Tables); }
                            {
                                // 测试数据里人全在候补：借一队在内存里编进当前和目标，三个按钮都亮给它查一遍，再放回去
                                var lit9 = st.Squads.First(x => x.Bench.Count >= 3); var was9 = (lit9.Current.ToList(), lit9.Target.ToList(), lit9.Bench.ToList());
                                lit9.Current.AddRange(was9.Item3.Take(2)); lit9.Target.AddRange(was9.Item3.Take(1)); lit9.Bench.RemoveRange(0, 2); w.ShowSquad(st.Squads.First(x => x != lit9)); await Idle(); w.ShowSquad(lit9); await Idle();
                                var on9 = Descendants<RowView>(((TeamPage)w.Page("team")).Lineups.List).Select(x => (x.DataContext as Row)?.Role).ToList(); if (!on9.Contains("lu-ct") || !on9.Contains("lu-c")) lean9.Add("当前 / 目标没有亮起来，没查到");
                                Note("亮着的配队", w.Page("team").Tables);
                                lit9.Current.Clear(); lit9.Current.AddRange(was9.Item1); lit9.Target.Clear(); lit9.Target.AddRange(was9.Item2); lit9.Bench.Clear(); lit9.Bench.AddRange(was9.Item3); w.ShowSquad(st.Squads.First(x => x != lit9)); await Idle();
                            }
                            foreach (var k9 in st.S.Skills.Where((x, i) => i % 9 == 0).ToList()) { w.ShowSkill(k9.Id); await Idle(); Note("专长 " + st.S.SkillName(k9.Id), w.Page("skill").Tables); }
                            foreach (var c9 in new[] { "石山御坊", "岸和田城", "吉田郡山城" }.Select(x => st.Castles.FirstOrDefault(c => c.Name == x)).Where(x => x != null)) { w.ShowCastle(c9); await Idle(); Note("城池 " + c9.Name, w.Page("castle").Tables); }
                            // 规划的操作按钮不能被切在外面
                            {
                                var home9 = st.Castles.First(c => c.Name == "岸和田城"); w.ShowCastle(home9); await Idle(); var pan9 = Descendants<DistrictPanel>(w).First(x => x.IsVisible || x.ActualWidth > 0); pan9.Buttons["规划"].RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Idle();
                                foreach (var b9 in new[] { "自动规划", "恢复现状", "清空规划" }) { var btn = pan9.Buttons[b9]; double right = btn.TranslatePoint(new System.Windows.Point(btn.ActualWidth, 0), pan9).X; if (right > pan9.ActualWidth + 0.5) lost9.Add($"{wide:0} 规划「{b9}」在右边界外 {right - pan9.ActualWidth:0}"); }
                                pan9.Buttons["现状"].RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            }
                            w.OnTab("castles"); Flip();
                        }
                        w.MinWidth = m9; w.Width = w9; await Idle();
                        Check("全部表格：按钮、状态、评级这些带底色的格子，字都在正中（左右相差不到一个像素）", lean9.Count == 0 && boxes9 > 500, $"查了 {boxes9} 个，偏 {lean9.Count} 种：" + string.Join("；", lean9.Take(25)));
                        Check("全部表格：种类、状态、人名这类短词，正常和最小窗口下都写得全；规划的按钮都在", lost9.Count == 0, lost9.Count + " 处：" + string.Join("；", lost9.Take(40)));
                    }
                    // 每张表 × 看自己 / 看全部势力 × 带不带没登场的：都不许出横向滚动条（出了就会把最右边的操作列挤出去）
                    var corps0 = st.CurCorps; var over = new List<string>(); var tight = new List<string>(); int looked = 0; var lp = (OfficerListPage)w.Page("list");
                    foreach (var (who, all, absent) in new[] { ("自己", false, false), ("自己+没登场", false, true), ("全部势力", true, false), ("全部势力+没登场", true, true) })
                    {
                        st.CurCorps = all ? null : corps0; lp.Absent.Set(absent);
                        foreach (var (key, go) in nav)
                        {
                            if (absent && key != "list") continue;
                            go(); await Idle();
                            int ti = 0;
                            foreach (var t in w.Page(key).Tables) { ti++; if (t.List.ActualWidth <= 0 || t.Scroller == null) continue; looked++; if (t.Squeezed) tight.Add($"{key}#{ti} {who}"); if (t.Scroller.ScrollableWidth > 0.5) over.Add($"{key}#{ti} {who} 多出 {t.Scroller.ScrollableWidth:0}"); }
                        }
                    }
                    lp.Absent.Set(true); st.CurCorps = corps0; w.OnTab("list"); w.Reload(); await Idle();
                    Check("全部表格：看自己 / 全部势力、带不带没登场的，都没有横向滚动条", over.Count == 0 && looked > 25, $"量了 {looked} 次，其中字有省略的 {tight.Count} 次：" + string.Join("，", tight.Distinct().Take(20)) + "；" + string.Join("，", over.Take(12)));
                    Check("武将表带上没登场的：列收一收就放下了，字没有被省略", !lp.Table.Squeezed && lp.Table.VisibleCols.Contains("service"));
                    lp.Absent.Set(false);
                    w.OnTab("list"); w.Reload(); await Idle();
                }

                {
                    // 带分段标题的表：第一段的标题在最顶上、滚下去一点吸在顶上时，点一下都能收起、再点展开；连着快点两下不吞掉一下；滚动条从标题下面开始
                    var badHead = new List<string>(); int headTables = 0;
                    async Task Heads(string name, Func<Table> get)
                    {
                        await Idle(); var t = get(); if (t.Shown.Count == 0 || !t.Shown[0].IsSection) { badHead.Add(name + "：第一行不是标题"); return; }
                        headTables++; string id = t.Shown[0].Id;
                        foreach (var off in new[] { 0.0, 9.0, 0.0 })
                        {
                            var sv = t.Scroller; if (off > 0 && (sv == null || sv.ScrollableHeight < off)) continue;
                            sv?.ScrollToVerticalOffset(off); await Idle(); int full = get().Shown.Count; double was = sv?.VerticalOffset ?? -1;
                            bool Press(bool twice = false) { for (double y = 2; y < 130; y += 6) if (get().PressAt(new System.Windows.Point(80, y), twice)) return true; return false; }
                            bool hit = Press(); await Idle(); int shut = get().Shown.Count; bool still = get().Shown[0].Id == id; Press(true); await Idle(); int open = get().Shown.Count;
                            if (!hit || !still || shut >= full || open != full) badHead.Add($"{name} 滚 {off}（实 {was}，吸 {t.StickyRow?.Id}，段 {string.Join("/", get().Shown.Where(r => r.IsSection).Select(r => r.Id))}）：{hit} {full} → {shut} → {open}");
                        }
                        t.Scroller?.ScrollToVerticalOffset(0); var bar = Descendants<System.Windows.Controls.Primitives.ScrollBar>(t.List).FirstOrDefault(b => b.Orientation == System.Windows.Controls.Orientation.Vertical && b.IsVisible);
                        if (bar != null && bar.Margin.Top < 30) badHead.Add(name + "：滚动条压着标题");
                    }
                    var tpH = (TeamPage)w.Page("team"); var dpH = (DeployPage)w.Page("deploy"); var hpH = (HomePage)w.Page("map");
                    w.OnTab("team"); st.ActiveSquadId = st.Squads.First(q => q.Current.Count > 0).Id; w.Reload(); await Heads("配队 本队", () => tpH.Lineups); await Heads("配队 可编入", () => tpH.Pool);
                    w.OnTab("deploy"); await Heads("部署 城池", () => dpH.CastleTable); await Heads("部署 配队", () => dpH.SquadTable); await Heads("部署 武将", () => dpH.Pool); w.OnTab("map"); hpH.ShowSide("site"); await Heads("地图 筑城", () => hpH.SiteList); hpH.ShowSide("castles");
                    Check("带分段标题的表：贴在顶上的第一条标题也能收起、展开，快点两下算两下，滚动条不压标题", badHead.Count == 0 && headTables == 6, string.Join("；", badHead));

                    // 名字可点：配队、部署两页点武将名那一格；武将详情的编制、所属、部署到
                    var badLink = new List<string>();
                    void Go(string name, Table t, string key, Func<bool> there)
                    {
                        var row = t.Shown.FirstOrDefault(r => !r.IsSection && t.Cols[t.ColIndex(key)].Link?.Invoke(r) != null); if (row == null) { badLink.Add(name + "：不能点"); return; }
                        t.Cols[t.ColIndex(key)].Link(row)(); w.UpdateLayout(); if (!there()) badLink.Add(name + " → " + w.Current.Page);
                    }
                    w.OnTab("team"); await Idle(); Go("配队 本队 名字", tpH.Lineups, "name", () => w.Current.Page == "officer"); w.OnTab("team"); await Idle(); w.Navigate(new PageState("team", "team")); await Idle(); Go("配队 可编入 名字", tpH.Pool, "name", () => w.Current.Page == "officer");
                    var hasPlan = st.CastleByIdx(st.Plan.First(p => !p.Value.IsEmpty && st.CastleByIdx(p.Key) != null).Key); w.ShowDeploy(hasPlan); await Idle(); Go("部署 名字", dpH.PlanTable, "name", () => w.Current.Page == "officer");
                    var odL = (OfficerDetailPage)w.Page("officer"); var sqL = st.Squads.First(q => st.SquadCastle(q) != null && q.Current.Count > 0); var ofL = st.ByIdx[sqL.Current[0]];
                    w.ShowOfficer(ofL); await Idle(); Go("武将详情 所属配队", odL.Plans, "squad", () => w.Current.Page == "team"); w.ShowOfficer(ofL); await Idle(); Go("武将详情 部署", odL.Plans, "castle", () => w.Current.Page == "deploy");
                    w.ShowOfficer(ofL); await Idle(); bool ownBtns = odL.Join.IsVisible && odL.Post.IsVisible;
                    void Up2(System.Windows.UIElement el) => el.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = System.Windows.UIElement.MouseLeftButtonUpEvent });
                    var seat = Links.Facts(w, ofL, 14).First(f => f.label == "所属").value; Up2(seat); await Idle(); if (w.Current.Page != "castle") badLink.Add("所属 → " + w.Current.Page);
                    var dest5 = Links.Facts(w, ofL, 14).First(f => f.label == "部署到").value; Up2(dest5); await Idle(); if (w.Current.Page != "deploy") badLink.Add("部署到 → " + w.Current.Page);
                    odL.Join.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); bool asks = w.Modal.IsOpen; w.Modal.Close();
                    w.ShowOfficer(st.Offs.First(x => x.Force != st.PlayerCid && x.InPlay)); await Idle(); bool foe = odL.Join.IsVisible || odL.Post.IsVisible;
                    Check("互联：配队、部署点名字进武将详情；武将详情的所属、部署、配队都能点；自己的人有「加入配队」「部署到城」", badLink.Count == 0 && ownBtns && asks && !foe, $"{string.Join("；", badLink)}　{ownBtns} {asks} {foe}");

                    // 除人名、城名、势力名外都是简体；快照里存的仍是游戏原文
                    bool Trad(string x) => x != null && Infra.Hans.FromHant(x) != x;
                    var left5 = st.S.Skills.SelectMany(k => new[] { k.Name, k.Desc, k.Effect, k.Sys }).Concat(st.S.GrowthTypes.Select(k => k.Name)).Concat(st.S.TacticById.Values).Concat(st.S.TacticById.Values.Select(x => st.S.TacticFullText(x)))
                        .Concat(st.Tables.Facilities.SelectMany(f => new[] { f.Name, f.Desc })).Concat(st.Castles.SelectMany(c => c.Districts).SelectMany(d => new[] { d.Facility, d.Building, d.Resource })).Where(Trad).Distinct().ToList();
                    Check("简体：专长、战法、成长类型、设施、特产和说明都是简体，快照里仍存游戏原文", left5.Count == 0 && st.Source.Tables().Growths.Any(x => Trad(x.Name)) && st.Offs.Any(x => Trad(x.Name)), string.Join(" ", left5.Take(12)));
                    Check("搜索：打繁体也搜得到换成简体的名字", PageKit.Hit("軍神", "军神") && PageKit.Hit("瀧川", "泷川一益型") && PageKit.Hit("泷川", "瀧川一益"));

                    // 手动刷新 = 重新读取 + 筛选、排序、搜索、折叠还原；存档不变
                    w.OnTab("list"); await Idle(); var lpR = (OfficerListPage)w.Page("list"); var clR = (CastleListPage)w.Page("allcastles"); var disk5 = Disk();
                    int plain = lpR.Table.Shown.Count; lpR.Free.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); lpR.Table.ToggleSort("lead"); clR.Plot.Set(true); w.ShowDeploy(hasPlan); await Idle(); dpH.SetFilter("plan"); dpH.ToggleSection(DeployPage.SecFront);
                    w.Navigate(new PageState("allskill", "allskill")); await Idle(); var skR = (SkillListPage)w.Page("allskill"); var boxR = Descendants<System.Windows.Controls.TextBox>(skR.Table).First(); boxR.Text = "zzz"; await Idle(); bool none5 = skR.Table.Shown.Count == 0;
                    bool live5 = w.Brand.IsEnabled;   // 直接发点击事件不管按钮是不是禁用的，要另外看
                    w.Brand.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); for (int i = 0; i < 300 && (!w.Brand.IsEnabled || i < 3); i++) await Task.Delay(10); await Idle();
                    live5 &= w.Brand.IsEnabled; bool back5 = live5 && boxR.Text == "" && skR.Table.Shown.Count > 0 && w.Current.Page == "allskill" && !clR.Plot.On; w.ShowDeploy(hasPlan); await Idle(); bool dep5 = dpH.CastleTable.Rows.Any(r => !r.IsSection && r.T[3] == Store.NoPlan) && dpH.CastleTable.Rows.Where(r => r.IsSection).All(r => r.Section.StartsWith("▾"));
                    w.OnTab("list"); await Idle(); bool list5 = !lpR.Free.On && lpR.Table.SortStack.Count == 0 && lpR.Table.Shown.Count == plain;
                    Check("刷新：左上角图标也能刷新；筛选、排序、搜索、折叠都还原，留在原来那页，不碰存档", none5 && back5 && dep5 && list5 && Disk() == disk5, $"{none5} {back5} {dep5} {list5} {Disk() == disk5}");
                }

                {
                    // 成长类型、专长按游戏里的显示顺序列（不是内存下标）
                    var go = st.Tables.Growths; var so = st.Tables.Skills;
                    w.Navigate(new PageState("allgrowth", "allgrowth")); await Idle();
                    var gn = ((GrowthListPage)w.Page("allgrowth")).Table.Shown.Select(r => r.T[0]).ToList();
                    w.Navigate(new PageState("allskill", "allskill")); await Idle();
                    var sn = ((SkillListPage)w.Page("allskill")).Table.Shown.Select(r => r.T[0]).ToList();
                    Check("顺序：成长类型和专长都按游戏里的顺序（中庸 → 统率 → 武勇 …；人名按日文读音）",
                        go.Select(g2 => g2.Order).OrderBy(x => x).SequenceEqual(Enumerable.Range(0, go.Count)) && so.Select(g2 => g2.Order).OrderBy(x => x).SequenceEqual(Enumerable.Range(0, so.Count))
                        && gn.Take(6).SequenceEqual(new[] { "中庸型", "统率型", "武勇型", "智略型", "政治型", "万能型" }) && gn.Last() == "立花誾千代型" && sn.Take(3).SequenceEqual(new[] { "疾行", "电光石火", "神速" }),
                        string.Join(" ", gn.Take(8)));
                }

                // ---------- 自造字：名字里不能出现标准 Big5 解码出的制表符（应按 koei_chars.json 换成自造字） ----------
                {
                    var big5 = Encoding.GetEncoding(950);
                    var glyphs = new HashSet<char>();
                    if (StaticData.LoadResource("koei_chars.json") is JObj kc && kc.Obj("chars") is JObj chars)
                        foreach (var k in chars.Keys)
                            glyphs.UnionWith(big5.GetString(new[] { Convert.ToByte(k.Substring(0, 2), 16), Convert.ToByte(k.Substring(2, 2), 16) }));
                    var texts = st.S.GrowthTypes.Select(g => g.Name).Concat(st.S.Skills.Select(k => k.Name + k.Desc)).Concat(st.S.TacticById.Values)
                        .Concat(st.Offs.Select(x => x.Name)).Concat(st.Castles.Select(c => c.Name)).Concat(st.ForceNames.Values);
                    var bad = texts.Where(t => t != null && t.Any(glyphs.Contains)).Distinct().ToList();
                    Check("自造字：成长类型 / 专长 / 战法 / 武将 / 城池 / 势力名字里没有制表符乱码", glyphs.Count > 0 && bad.Count == 0, string.Join("、", bad.Take(5)));
                    Check("自造字：北条氏康型 / 高坂昌信型 / 榊原康政型", st.S.GrowthName(39) == "北条氏康型" && st.S.GrowthName(53) == "高坂昌信型" && st.S.GrowthName(65) == "榊原康政型");
                }

                // ---------- 专长 / 成长类型 / 战法：从数据源读，不再内置 ----------
                Check("静态表：从快照读到专长 / 成长类型 / 战法，exe 里不再内置",
                    st.S.Skills.Count >= 200 && st.S.GrowthTypes.Count >= 100 && st.S.TacticById.Count >= 100
                    && new[] { "game_data.json", "tactic_effects.json", "tactic_by_id.json", "tactics.json", "skill_effects.json" }.All(f => StaticData.LoadResource(f) == null),
                    $"专长 {st.S.Skills.Count}　成长类型 {st.S.GrowthTypes.Count}　战法 {st.S.TacticById.Count}");
                {
                    string R(int id) => st.S.SkillById.TryGetValue(id, out var k) ? k.Rate : "?";
                    bool wikiNoRate = StaticData.LoadResource("skill_wiki.json") is JObj wj && (wj.Arr("skills") ?? new List<object>()).Cast<JObj>().All(x => x["rate"] == null);
                    Check("专长：发动率从游戏读（+0xAF；0xFF = 常时 100%，0 = 没有），atwiki 资料不再带发动率",
                        R(3) == "20%" && R(0) == "100%" && R(18) == "" && R(84) == "10%" && R(42) == "5%" && wikiNoRate,
                        $"冲锋 {R(3)}　疾行 {R(0)}　干练 {R(18)}　军神 {R(84)}　姬武者 {R(42)}");
                    string G(int id) => st.S.SkillById.TryGetValue(id, out var k) ? k.Rank : "?";
                    Check("专长：分级从游戏读（+0xA8 = E D C B A S），atwiki 资料不再带等级",
                        G(49) == "A" && G(84) == "S" && G(0) == "D" && G(26) == "A" && G(200).Length == 1
                        && StaticData.LoadResource("skill_wiki.json") is JObj wj2 && (wj2.Arr("skills") ?? new List<object>()).Cast<JObj>().All(x => x["rank"] == null),
                        $"鬼 {G(49)}　军神 {G(84)}　疾行 {G(0)}　筑城名手 {G(26)}　右马头 {G(200)}");
                    // 效果数值、系统、官阶都读自游戏（条目 +0xA9 / +0xB2 / +0xB4 起）；atwiki 只给「参数」位的名字
                    string F(int id) => st.S.SkillById.TryGetValue(id, out var k) ? k.Effect : "?";
                    string Sy(int id) => st.S.SkillById.TryGetValue(id, out var k) ? k.Sys : "?";
                    Check("专长：效果数值读自游戏（跋涉长途 / 善用辎重 = 每 N 天免一天、倾奇者、识破、右大臣、筑城名手）",
                        F(79) == "口粮消耗↓6.7%（每 15 天免一天）" && F(80) == "口粮消耗↓10%（每 10 天免一天）" && F(81) == "常时攻击↑20、常时守备↑20"
                        && F(39) == "常时守备↓10、移动↑5、形态↑20" && F(95) == "官阶 12、礼物期间↑4" && F(26).StartsWith("筑城↑")
                        && Sy(0) == "统率" && Sy(31) == "合战" && Sy(26) == "内政" && Sy(93) == "役职" && Sy(95) == "官位",
                        $"{F(79)} | {F(80)} | {F(81)} | {F(39)} | {F(95)} | {F(26)} | {Sy(0)} {Sy(31)} {Sy(26)} {Sy(93)} {Sy(95)}");
                }
                Check("战法：采配只给可下令的战法（特性战法那个数是关联专长）",
                    st.S.TacticFullText("叫阵").Contains("采配 1000") && !st.S.TacticFullText("冲锋").Contains("采配") && !st.S.TacticFullText("虎").Contains("采配"));
                Check("战法：说明和名字转成简体（於 → 于）", st.S.TacticDesc("赤备").Length > 0 && st.S.TacticById.Values.Contains("挑衅")
                    && !st.S.TacticById.Values.Concat(st.S.Skills.Select(k => k.Desc)).Any(x => x.Contains("於") || x.Contains("戰")));
                {
                    var miss = st.S.Skills.Select(k => k.Name).Concat(st.S.GrowthTypes.Select(g => g.Name)).Concat(st.S.TacticById.Values)
                        .SelectMany(x => x).Where(c => !Pinyin.Knows(c)).Distinct().ToList();
                    Check("拼音：专长 / 成长类型 / 战法名字的每个字都能拼", miss.Count == 0, string.Concat(miss));
                }

                {
                    // 整表展开的长表只建看得见的行：滚到哪，画面里的行都在、位置都对，没建的不露白；选中、排序照常
                    int busyQ = st.S.Skills.OrderByDescending(k => st.CorpsMembers().Count(x => st.S.GrowthById.TryGetValue(x.Growth, out var gg) && gg.Skills.Any(v => v.skill == k.Id))).First().Id;
                    w.ShowSkill(busyQ); await Idle(); var skQ = (SkillDetailPage)w.Page("skill"); var longQ = skQ.Tables.OrderByDescending(t => t.Shown.Count).First(); var hostQ = (RowsPanel)longQ.RowHost; var pageQ = hostQ == null ? null : Descendants<System.Windows.Controls.ScrollViewer>(w).First(v => v.IsVisible && v.IsAncestorOf(longQ)); var gapsQ = new List<string>(); int mostQ = 0;
                    foreach (double f in new[] { 0.0, 0.13, 0.5, 0.51, 0.9, 1.0, 0.3, 0.0 })
                    {
                        pageQ.ScrollToVerticalOffset(pageQ.ScrollableHeight * f); await Idle(); mostQ = Math.Max(mostQ, hostQ.Built); double top = hostQ.TranslatePoint(new System.Windows.Point(), pageQ).Y;
                        for (int i = 0; i < longQ.Shown.Count; i++) { double y = top + i * longQ.RowHeight; if (y + longQ.RowHeight <= 0 || y >= pageQ.ViewportHeight) continue; var itQ = longQ.List.ItemContainerGenerator.ContainerFromIndex(i) as System.Windows.Controls.ListViewItem; double atQ = itQ == null || !itQ.IsVisible ? double.NaN : itQ.TranslatePoint(new System.Windows.Point(), pageQ).Y;
                            if (!(Math.Abs(atQ - y) <= 1) || !ReferenceEquals(itQ.DataContext, longQ.Shown[i])) { gapsQ.Add($"{f} 第 {i} 行 {(itQ == null ? "没建" : $"应在 {y:0.0} 实在 {atQ:0.0} {itQ.DataContext?.GetType().Name} {ReferenceEquals(itQ.DataContext, longQ.Shown[i])}")}"); break; } }
                    }
                    longQ.ToggleSort("lead"); await Idle(); bool sortedQ = longQ.Shown.Count > 0 && hostQ.Built > 0; longQ.Reset(); await Idle(); w.GoBack(); await Idle();
                    Check("详情页：长表只建看得见的行，滚到哪都不露白、位置都对", longQ.Shown.Count > 80 && mostQ < 70 && gapsQ.Count == 0 && sortedQ, $"{longQ.Shown.Count} 行，最多同时建 {mostQ} 行 {string.Join("；", gapsQ)}");
                }
                {
                    // 切回没变的页直接显示，不重画；数据变了再打开就是新的
                    w.OnTab("allskill"); await Idle(); w.OnTab("list"); await Idle(); var plQ = w.Page("list"); int dQ = plQ.Draws; w.OnTab("allskill"); await Idle(); w.OnTab("list"); await Idle(); bool keptQ = plQ.Draws == dQ; w.OnTab("allskill"); await Idle();
                    var oneQ = st.CorpsMembers().First(x => x.InPlay); w.ToggleMark(oneQ); w.OnTab("list"); await Idle(); var rowQ = ((OfficerListPage)plQ).Table.Rows.First(r => r.Id == oneQ.Idx.ToString()); bool newQ = plQ.Draws == dQ + 1 && rowQ.Marked == st.Marked.Contains(oneQ.Idx); w.UndoLast(); await Idle();
                    Check("切页：数据没变不重画，变了再打开就是新的", keptQ && newQ, $"{keptQ} {newQ}");
                }
                {
                    // 文字控件和 WPF 自带的 TextBlock 量出来一样大：一行、折行、省略
                    var oddQ = new List<string>();
                    foreach (var (sQ, wideQ, wrapQ) in new[] { ("毛利元就", 1e9, false), ("部队攻击力偶尔会因敌我统率差距而上升。常时攻击↑20", 150.0, true), ("123,456 · 下一点差 7", 1e9, false), ("敌军混战攻击 -25%、敌军射击攻击 -25%", 120.0, false) })
                        foreach (double z in new[] { 12.0, 13, 14.5, 23 })
                        {
                            var aQ = Kit.Txt(sQ, z); var bQ = Kit.Rich(sQ, z); if (wrapQ) { aQ.Wrap(); bQ.TextWrapping = System.Windows.TextWrapping.Wrap; bQ.TextTrimming = System.Windows.TextTrimming.None; } foreach (var xQ in new System.Windows.FrameworkElement[] { aQ, bQ }) { System.Windows.Media.TextOptions.SetTextFormattingMode(xQ, System.Windows.Media.TextFormattingMode.Display); xQ.UseLayoutRounding = true; xQ.Measure(new System.Windows.Size(wideQ > 1e8 ? double.PositiveInfinity : wideQ, double.PositiveInfinity)); }
                            if (Math.Abs(aQ.DesiredSize.Width - bQ.DesiredSize.Width) > 2 || Math.Abs(aQ.DesiredSize.Height - bQ.DesiredSize.Height) > 2) oddQ.Add($"「{sQ}」{z}：{aQ.DesiredSize} / {bQ.DesiredSize}");
                        }
                    Check("文字控件：一行、折行、省略，量出来和 TextBlock 一样大", oddQ.Count == 0, string.Join("；", oddQ.Take(4)));
                }

                // ---------- 拼音 ----------
                Check("拼音：全拼 / 首字母 / 原文", Pinyin.Matches("zhilue", "智略型") && Pinyin.Matches("zlx", "智略型") && Pinyin.Matches("略型", "智略型") && !Pinyin.Matches("wuyong", "智略型"));
            }
            catch (Exception ex)
            {
                fail++;
                sb.AppendLine("EXCEPTION " + ex);
            }
            sb.AppendLine($"PASS  共 {clock.Elapsed.TotalSeconds:0.0} 秒；最慢的几项：" + string.Join("　", spent.OrderByDescending(x => x.ms).Take(25).Select(x => $"{x.ms:0} ms {x.name.Substring(0, Math.Min(24, x.name.Length))}")));
            sb.Insert(0, $"通过 {pass}　失败 {fail}\r\n\r\n");
            File.WriteAllText(report, sb.ToString(), new UTF8Encoding(true));
            st.TeamDirty = st.DeployDirty = false;
            w.Close();
        }

        /// <summary>这一行里带底色的小格子（按钮、状态、评级）：字的笔画离框左右两边差多少。偏过一个像素的报出来，返回查了几个框。</summary>
        static int Leaning(RowView row, Action<string> say)
        {
            var seen = new List<(System.Windows.Rect at, string text)>(); int n = 0;   // text = null 是框
            void Walk(System.Windows.Media.Drawing d, System.Windows.Media.Matrix m)
            {
                if (d is System.Windows.Media.DrawingGroup g) { var k = g.Transform?.Value ?? System.Windows.Media.Matrix.Identity; k.Append(m); foreach (var c in g.Children) Walk(c, k); }
                else if (d is System.Windows.Media.GeometryDrawing b && b.Geometry is System.Windows.Media.RectangleGeometry r && r.RadiusX >= 4 && r.RadiusX <= 5) seen.Add((System.Windows.Rect.Transform(r.Rect, m), null));
                else if (d is System.Windows.Media.GlyphRunDrawing t && !t.Bounds.IsEmpty) seen.Add((System.Windows.Rect.Transform(t.Bounds, m), new string((t.GlyphRun.Characters ?? new char[0]).ToArray())));
            }
            var all = System.Windows.Media.VisualTreeHelper.GetDrawing(row); if (all == null) return 0; Walk(all, System.Windows.Media.Matrix.Identity);
            for (int i = 0; i < seen.Count; i++)
            {
                if (seen[i].text != null) continue; var box = seen[i].at; var ink = System.Windows.Rect.Empty; string s = "";
                for (int j = i + 1; j < seen.Count && seen[j].text != null; j++) if (box.Contains(new System.Windows.Point(seen[j].at.X + seen[j].at.Width / 2, seen[j].at.Y + seen[j].at.Height / 2))) { ink.Union(seen[j].at); s += seen[j].text; }
                if (ink.IsEmpty) continue; n++;
                double left = ink.Left - box.Left, right = box.Right - ink.Right; if (Math.Abs(left - right) > 1.05) say($"「{s}」左 {left:0.0} 右 {right:0.0}");
            }
            return n;
        }
        static IEnumerable<T> Descendants<T>(System.Windows.DependencyObject root) where T : System.Windows.DependencyObject
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var ch = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (ch is T t) yield return t;
                foreach (var x in Descendants<T>(ch)) yield return x;
            }
        }

        static IEnumerable<(T a, T b)> Pairs<T>(IEnumerable<T> s)
        {
            var l = s.ToList();
            for (int i = 0; i + 1 < l.Count; i++) yield return (l[i], l[i + 1]);
        }
    }
}
