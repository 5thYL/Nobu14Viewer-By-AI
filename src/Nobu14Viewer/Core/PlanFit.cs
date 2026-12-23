using System.Collections.Generic;
using System.Linq;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Core
{
    /// <summary>
    /// 已开发的区块和规划合不合。未开发的块不管：那是还没做到，不是做错了。
    ///
    /// 能不能改，按游戏的规则（威力加强版说明书「變更」：農業 / 商業 / 兵舍 各需要至少 1 个，不能让任何一项变成 0）：
    /// 某一类只剩一块时，这块的类型改不了。只开了三块的城正好三类各一块（全国 200 座无一例外），所以哪块都改不了；
    /// 总共就三块地的（77 座）永远改不了。这些只说明原因，不算要处理的。设施不受这条限制，什么时候都能改建。
    /// </summary>
    public sealed class PlanFit
    {
        public enum Kind { Build, Type, Held }
        public sealed class Item { public District D; public DevPlan.Pick Want; public Kind Why; public string Text; }

        /// <summary>不合的块，要改的在前。</summary>
        public readonly List<Item> Off = new List<Item>();
        public int Bad => Off.Count(x => x.Why != Kind.Held);
        public int Held => Off.Count(x => x.Why == Kind.Held);
        /// <summary>类型为什么暂时改不了；没有这种块 = 空。</summary>
        public string HeldText = "";

        /// <summary>没做过规划 = null。</summary>
        public static PlanFit Of(Castle c, PlotPlan p, List<RawFacility> facs)
        {
            if (c == null || p == null || p.Picks.Count == 0 && p.Pins.Count == 0) return null;
            var r = new PlanFit(); var plan = new DevPlan(c.Districts, facs); var open = c.Districts.Where(d => d.Kind >= 0).ToList(); int Same(int k) => open.Count(d => d.Kind == k);
            foreach (var d in open)
            {
                // 没记下来的块 = 规划就是现状；已开发的块退不回未开发，规划写「不开发」也不算不合
                if (!p.Picks.TryGetValue(d.Slot, out var want) || want.Kind < 0) continue;
                var goal = plan.Fac(want.Fac); string at = $"第 {d.Slot + 1} 块 ";
                if (want.Kind != d.Kind) { r.Off.Add(new Item { D = d, Want = want, Why = Same(d.Kind) > 1 ? Kind.Type : Kind.Held, Text = at + d.KindText + " → " + District.KindName(want.Kind) }); continue; }
                if (goal == null || d.FacId < 0) continue;   // 还没建，谈不上建错
                var line = plan.Chain(goal); var now = plan.Fac(d.FacId);
                bool onWay = line.Any(f => f.Id == d.FacId) || d.Building.Length > 0 && line.Any(f => f.Name == d.Building) || plan.Chain(now).Any(f => f.Id == goal.Id);   // 同一条升级线：还没升到、或已经超过
                if (!onWay) r.Off.Add(new Item { D = d, Want = want, Why = Kind.Build, Text = at + now?.Name + " → " + goal.Name });
            }
            r.Off.Sort((a, b) => a.Why == Kind.Held != (b.Why == Kind.Held) ? a.Why == Kind.Held ? 1 : -1 : a.D.Slot.CompareTo(b.D.Slot));
            if (r.Held > 0) r.HeldText = plan.KindsFixed ? "只有三块，类型不能更改" : open.GroupBy(d => d.Kind).All(g => g.Count() == 1) ? "每类只有一块，扩张后才能更改类型" : "是这一类仅有的一块，先把别的块改成这一类才能动";
            return r;
        }
    }

    public sealed partial class Store
    {
        /// <summary>这座城已开发的区块和规划合不合；没做过规划 = null。</summary>
        public PlanFit FitOf(Castle c) => PlanFit.Of(c, PlotPlanOf(c), Tables.Facilities);
    }
}
