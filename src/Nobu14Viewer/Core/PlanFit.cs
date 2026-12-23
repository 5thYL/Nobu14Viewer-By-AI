using System.Collections.Generic;
using System.Linq;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Core
{
    /// <summary>
    /// 已开发的区块和规划合不合。未开发的块不管：那是还没做到，不是做错了。
    ///
    /// 设施：在规划那条升级线上、开发度还不够升下一级 = 符合；够升却没动工 = 不符；正在建、正在升（不论升到第几级）= 符合；在别的线上 = 不符。
    ///
    /// 类型：游戏规定 農業 / 商業 / 兵舍 各至少留一块（2026-12-23 在「變更」画面核对过：某一类仅有的那块、每类只有一块的城，都是暗的选不了）。
    /// 所以先把能直接更改的一步步推演下去（改掉一块可能让另一块也变得能改），推到动不了为止：
    ///   推得到的 = 不符；
    ///   推不到的（例如 C 商业、D 兵舍，规划正好对调）要先绕路改别的块。还有空地就等扩张出一块再对调，省得多，暂按符合；没有空地了，绕路是唯一的办法，算不符。
    /// 总共只有三块的城，类型永远改不了，规划里也不会有别的类型（<see cref="DevPlan.KindsFixed"/>）。
    /// </summary>
    public sealed class PlanFit
    {
        public enum Kind { Build, Upgrade, Type }
        public sealed class Item { public District D; public DevPlan.Pick Want; public Kind Why; public string Text; }

        /// <summary>不符的块，按块号。</summary>
        public readonly List<Item> Off = new List<Item>();
        /// <summary>类型和规划不同，但等扩张后再更改更省，暂按符合的块。</summary>
        public readonly List<District> Later = new List<District>();

        /// <summary>没做过规划 = null。</summary>
        public static PlanFit Of(Castle c, PlotPlan p, List<RawFacility> facs, GameParams par)
        {
            if (c == null || p == null || p.Picks.Count == 0 && p.Pins.Count == 0) return null;
            var r = new PlanFit(); var plan = new DevPlan(c.Districts, facs, p.Picks); var open = c.Districts.Where(d => d.Kind >= 0).ToList();
            // 正在更改类型的，按改完算
            int Now(District d) => d.Next >= 0 ? d.Next : d.Kind;
            // 已开发的块退不回未开发，规划写「不开发」不算不符
            var kinds = open.Where(d => plan.Picks[d.Slot].Kind >= 0 && plan.Picks[d.Slot].Kind != Now(d)).ToList();
            var reach = Reach(open.Select(Now).ToList(), kinds.Select(d => (open.IndexOf(d), plan.Picks[d.Slot].Kind)).ToList()); bool room = c.Districts.Any(d => d.Kind < 0);
            foreach (var d in open)
            {
                var want = plan.Picks[d.Slot]; if (want.Kind < 0) continue; string at = $"第 {d.Slot + 1} 块 ";
                if (want.Kind != Now(d))
                {
                    if (!reach.Contains(open.IndexOf(d)) && room) r.Later.Add(d);
                    else r.Off.Add(new Item { D = d, Want = want, Why = Kind.Type, Text = at + District.KindName(Now(d)) + " → " + District.KindName(want.Kind) });
                    continue;
                }
                var goal = plan.Fac(want.Fac); if (goal == null || d.Next >= 0) continue;
                var line = plan.Chain(goal); bool On(RawFacility f) => line.Any(x => x.Id == f.Id) || plan.Chain(f).Any(x => x.Id == goal.Id);   // 同一条线：还没升到，或已经超过
                var going = d.Building.Length > 0 ? facs.FirstOrDefault(f => f.IsDistrictFacility && f.Name == d.Building) : null; var now = plan.Fac(d.FacId);
                if (going != null) { if (!On(going)) r.Off.Add(new Item { D = d, Want = want, Why = Kind.Build, Text = at + "正在建 " + going.Name + "，规划 " + goal.Name }); continue; }
                if (now == null) continue;   // 还没有设施：开发到一定程度游戏自动建，没有可做的
                if (!On(now)) { r.Off.Add(new Item { D = d, Want = want, Why = Kind.Build, Text = at + now.Name + " → " + goal.Name }); continue; }
                int step = line.FindIndex(x => x.Id == now.Id); if (step < 0 || step == line.Count - 1) continue;
                var next = line[step + 1]; bool can = par != null && d.Cap > 0 && 100L * d.Cur >= (long)par.NeedFor(next.Tier) * d.Cap && (next.Resource < 0 || next.Resource == d.ResId);   // 规划要的那一级现在真的建得了
                if (can) r.Off.Add(new Item { D = d, Want = want, Why = Kind.Upgrade, Text = at + now.Name + " 可升级为 " + next.Name });
            }
            return r;
        }

        /// <summary>
        /// 不绕路能更改到的块（下标）。kinds = 各块现在的类型；todo = 要改的块和目标。每次只能动「这一类还有别的块」的，改完目标类就多一块。
        /// 先后会影响能改到哪几块，所以取能改最多的那种顺序；最多十块，全部试一遍也就千种。
        /// </summary>
        internal static HashSet<int> Reach(List<int> kinds, List<(int at, int to)> todo)
        {
            int best = 0, most = 0; var seen = new HashSet<int>();
            void Go(int done, int n)
            {
                if (!seen.Add(done)) return; if (n > most) { most = n; best = done; }
                var cnt = new int[3]; for (int i = 0; i < kinds.Count; i++) { int j = todo.FindIndex(x => x.at == i); cnt[j >= 0 && (done >> j & 1) != 0 ? todo[j].to : kinds[i]]++; }
                for (int j = 0; j < todo.Count; j++) if ((done >> j & 1) == 0 && cnt[kinds[todo[j].at]] > 1) Go(done | 1 << j, n + 1);
            }
            Go(0, 0); return new HashSet<int>(todo.Where((_, j) => (best >> j & 1) != 0).Select(x => x.at));
        }
    }

    public sealed partial class Store
    {
        /// <summary>这座城已开发的区块和规划合不合；没做过规划 = null。</summary>
        public PlanFit FitOf(Castle c) => PlanFit.Of(c, PlotPlanOf(c), Tables.Facilities, Tables.Params);
    }
}
