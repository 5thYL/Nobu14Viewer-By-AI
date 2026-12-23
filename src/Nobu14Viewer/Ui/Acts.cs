using System.Collections.Generic;
using System.Linq;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;
using Nobu14Viewer.Ui.Pages;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 编制类操作：进出配队、配队上城、散将上城。各页面、武将面板、搜索都走这里，规则和提示只有一份。
    /// 每次改动立即存档（一步撤销），然后让当前页重画。
    /// </summary>
    public static class Acts
    {
        static Store St(IShell sh) => sh.Store;

        /// <summary>存档 + 重画 + 提示。</summary>
        public static void Commit(IShell sh, string msg)
        {
            St(sh).PersistPlan();
            sh.PlanChanged();
            sh.Redraw();
            sh.Status(msg);
        }

        /// <summary>「保存」（Ctrl+S）：核对文件，记下这一点。</summary>
        public static bool Save(IShell sh)
        {
            var bad = St(sh).SavePoint();
            sh.Redraw();
            sh.Status(bad == null ? $"配队和部署已保存（{St(sh).PointAt:HH:mm}）" : "保存失败：无法写入 " + bad);
            return bad == null;
        }

        /// <summary>「重置」：配队和部署回到上次保存。能撤销，所以不另外弹窗确认。</summary>
        public static bool Reset(IShell sh)
        {
            var st = St(sh); var (q, c) = st.SincePoint();
            if (!st.ResetToPoint()) { sh.Status("重置失败：无法写入 " + UserData.DataPath); return false; }
            sh.PlanChanged(); sh.Redraw();
            sh.Status($"已回到{SaveBar.PointText(st)}的样子（{SaveBar.DiffText(q, c)}）");
            return true;
        }

        /// <summary>加入某配队的某一段。候补与两套阵容互斥：进阵容就离开候补，进候补就离开两套阵容。</summary>
        public static bool Join(IShell sh, Squad s, string dest, Officer o)
        {
            var st = St(sh);
            if (s == null || o == null) return false;
            var l = s.Lineup(dest);
            if (l.Contains(o.Idx)) { sh.Status($"{o.Name} 已在「{s.Name}」的{Squad.LineupText(dest)}"); return false; }
            var why = st.CheckJoin(s, dest, o.Idx);
            if (why != null) { sh.Status($"不能把 {o.Name} 加入{Squad.LineupText(dest)}：{why}"); return false; }
            if (dest == "bench") { s.Current.Remove(o.Idx); s.Target.Remove(o.Idx); } else s.Bench.Remove(o.Idx);
            l.Add(o.Idx);
            st.TeamDirty = true;
            string extra = "";
            if (!st.Marked.Contains(o.Idx)) { sh.ToggleMark(o); extra = "，并已标记"; }
            Commit(sh, $"已把 {o.Name} 加入「{s.Name}」的{Squad.LineupText(dest)}{extra}");
            return true;
        }

        public static bool Leave(IShell sh, Squad s, string from, Officer o)
        {
            if (s == null || o == null || !s.Lineup(from).Remove(o.Idx)) return false;
            St(sh).TeamDirty = true;
            Commit(sh, $"已把 {o.Name} 从「{s.Name}」的{Squad.LineupText(from)}移出");
            return true;
        }

        /// <summary>整队（当前 + 候补）部署到城；一个配队只能在一座城，会从原城撤下。</summary>
        public static bool Place(IShell sh, Squad s, Castle c)
        {
            var st = St(sh);
            if (s == null || c == null) return false;
            var from = st.SquadCastle(s);
            if (from == c.Idx) { sh.Status($"「{s.Name}」已经部署在 {c.Name}"); return false; }
            // 随队的人里已经是散将的，会被计划在两处，先拦下
            var loose = s.Deployed().Where(i => st.LooseCastle(i).HasValue).ToList();
            if (loose.Count > 0)
            {
                sh.Status($"不能部署「{s.Name}」：" + string.Join("、", loose.Take(3).Select(i => (st.ByIdx.TryGetValue(i, out var x) ? x.Name : "#" + i) + "（" + st.CastleByIdx(st.LooseCastle(i).Value)?.Name + " 的散将）"))
                          + (loose.Count > 3 ? $" 等 {loose.Count} 人" : "") + "，请先将其移出散将");
                return false;
            }
            st.PlaceSquad(s, c.Idx);
            Commit(sh, $"已把「{s.Name}」部署到 {c.Name}" + (from.HasValue ? $"（从 {st.CastleByIdx(from.Value)?.Name} 撤下）" : ""));
            return true;
        }

        public static void Unplace(IShell sh, Squad s)
        {
            var st = St(sh);
            var from = st.SquadCastle(s);
            if (from == null) return;
            st.UnplaceSquad(s);
            Commit(sh, $"已把「{s.Name}」从 {st.CastleByIdx(from.Value)?.Name} 撤下");
        }

        /// <summary>作为散将部署到城；散将只能在一处，会从别的城移过来。</summary>
        public static bool AddLoose(IShell sh, Castle c, Officer o)
        {
            var st = St(sh);
            if (c == null || o == null) return false;
            if (st.Plan.TryGetValue(c.Idx, out var p0) && p0.Loose.Contains(o.Idx)) { sh.Status($"{o.Name} 已是 {c.Name} 的散将"); return false; }
            var why = st.CheckLoose(o.Idx, c.Idx);
            if (why != null) { sh.Status($"不能把 {o.Name} 作为散将：{why}"); return false; }
            string from = null;
            foreach (var kv in st.Plan) if (kv.Key != c.Idx && kv.Value.Loose.Remove(o.Idx)) from = st.CastleByIdx(kv.Key)?.Name;
            st.PlanOf(c.Idx).Loose.Add(o.Idx);
            st.DeployDirty = true;
            Commit(sh, $"已把 {o.Name} 作为散将部署到 {c.Name}" + (from != null ? $"（由 {from} 移入）" : ""));
            return true;
        }

        public static void RemoveLoose(IShell sh, int castle, int idx)
        {
            var st = St(sh);
            if (!st.Plan.TryGetValue(castle, out var p) || !p.Loose.Remove(idx)) return;
            st.DeployDirty = true;
            Commit(sh, $"已把 {(st.ByIdx.TryGetValue(idx, out var o) ? o.Name : "#" + idx)} 从 {st.CastleByIdx(castle)?.Name} 的散将移出");
        }

        // ---------------- 每行最后的「操作」（部署页、城池详情共用） ----------------
        /// <summary>对这座城来说，这个人能做什么：撤队（随配队部署在这）、移出（在这当散将）、调来（在别处当散将）、加入；都不行 = 空。</summary>
        public static string OpOf(Store st, Castle c, Officer o)
        {
            if (c == null || o == null) return "";
            if (SquadHere(st, c, o) != null) return "撤队";
            int? loose = st.LooseCastle(o.Idx); if (loose != null) return loose == c.Idx ? "移出" : "调来";
            return st.CheckLoose(o.Idx, c.Idx) == null ? "加入" : "";
        }
        static Squad SquadHere(Store st, Castle c, Officer o) => st.Plan.TryGetValue(c.Idx, out var p) ? p.Squads.Select(st.SquadById).FirstOrDefault(s => s != null && s.Deployed().Contains(o.Idx)) : null;
        /// <summary>做这一行的操作。不能做的，说明为什么。</summary>
        public static void DoOp(IShell sh, Castle c, Officer o)
        {
            if (c == null || o == null) return;
            switch (OpOf(St(sh), c, o)) { case "撤队": Unplace(sh, SquadHere(St(sh), c, o)); break; case "移出": RemoveLoose(sh, c.Idx, o.Idx); break; default: AddLoose(sh, c, o); break; }
        }

        /// <summary>从编制里拿掉一处：配队的某一段，或某城的散将。</summary>
        public static void Drop(IShell sh, OfficerDetailPage.PlanRef p, Officer o)
        {
            if (p.Squad != null) Leave(sh, p.Squad, p.Which, o); else RemoveLoose(sh, p.Castle, o.Idx);
        }

        // ---------------- 先挑再做 ----------------
        public static void PickSquadFor(IShell sh, Officer o, string dest) =>
            sh.Pick($"选择配队，把 {o.Name} 加入{Squad.LineupText(dest)}", Find.Squads(St(sh), s => Join(sh, s, dest, o)));
        public static void PickCastleFor(IShell sh, Officer o) =>
            sh.Pick($"选择城池，把 {o.Name} 作为散将部署", Find.OwnCastles(St(sh), c => AddLoose(sh, c, o)));
        public static void PickCastleFor(IShell sh, Squad s) =>
            sh.Pick($"选择城池，部署「{s.Name}」", Find.OwnCastles(St(sh), c => Place(sh, s, c)));
        public static void PickSquadTo(IShell sh, Castle c) =>
            sh.Pick($"选择配队，部署到 {c.Name}", Find.Squads(St(sh), s => Place(sh, s, c)));
        public static void PickLooseTo(IShell sh, Castle c) =>
            sh.Pick($"选择武将，作为散将部署到 {c.Name}", Find.Officers(St(sh), St(sh).Offs.Where(o => o.Force == St(sh).PlayerCid && o.InPlay).OrderByDescending(o => St(sh).Marked.Contains(o.Idx)), o => AddLoose(sh, c, o)));
    }
}
