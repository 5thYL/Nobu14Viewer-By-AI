using System.Collections.Generic;
using System.Linq;
using Nobu14Viewer.Data;
using Nobu14Viewer.Infra;

namespace Nobu14Viewer.Core
{
    /// <summary>一座城（或一处可筑城的地点）的区块规划：改了哪几块、锚定了哪几块、自己选的优先顺序（没选过 = null，按定位给默认）。</summary>
    public sealed class PlotPlan
    {
        /// <summary>只有和游戏现状不同的块；其余的跟着游戏走。</summary>
        public Dictionary<int, DevPlan.Pick> Picks = new Dictionary<int, DevPlan.Pick>();
        public HashSet<int> Pins = new HashSet<int>();
        public DevAim? Aim;
        public bool Empty => Picks.Count == 0 && Pins.Count == 0 && Aim == null;
    }

    /// <summary>
    /// 区块规划存档，改了立即保存。键 "district_plans": {"路口编号": {"aim": [第一优先, 第二优先, 让步], "plots": {"块": [类型, 设施]}, "pins": [块…]}}，没有内容的部分不写。
    /// 按路口记而不按城记：可筑城的地点还没有城的编号；城筑好以后还在同一个路口，规划自然接着用。
    /// </summary>
    public sealed partial class Store
    {
        readonly Dictionary<int, PlotPlan> _plotPlans = new Dictionary<int, PlotPlan>();

        int PlotKey(Castle c) => c.Site?.Id ?? Geo.Map.Nodes.FirstOrDefault(n => n.Castle == c.Idx)?.Id ?? -1 - c.Idx;

        /// <summary>这座城的规划；没有 = 一份空的（改了、存了才记住）。</summary>
        public PlotPlan PlotPlanOf(Castle c) => _plotPlans.TryGetValue(PlotKey(c), out var p) ? p : new PlotPlan();

        public bool SavePlotPlan(Castle c, PlotPlan p)
        {
            int key = PlotKey(c);
            if (p.Empty) _plotPlans.Remove(key); else _plotPlans[key] = p;
            return Persist(d =>
            {
                // 只动这一座城的那一份，别的城原样留着
                var all = d.Obj("district_plans") ?? new JObj();
                if (p.Empty) all.Remove(key.ToString()); else all[key.ToString()] = ToJson(p);
                if (all.Keys.Any()) d["district_plans"] = all; else d.Remove("district_plans");
            });
        }

        static JObj ToJson(PlotPlan p)
        {
            List<object> L(params int[] v) => v.Select(x => (object)(long)x).ToList();
            var o = new JObj();
            if (p.Aim is DevAim a) o["aim"] = L(a.First, a.Second, a.Rate);
            if (p.Picks.Count > 0)
            {
                var plots = new JObj();
                foreach (var kv in p.Picks.OrderBy(x => x.Key)) plots[kv.Key.ToString()] = L(kv.Value.Kind, kv.Value.Fac);
                o["plots"] = plots;
            }
            if (p.Pins.Count > 0) o["pins"] = SortedLongs(p.Pins);
            return o;
        }

        void LoadPlotPlans(JObj d)
        {
            _plotPlans.Clear();
            var all = d.Obj("district_plans");
            if (all == null) return;
            foreach (var k in all.Keys)
            {
                if (!int.TryParse(k, out int key) || !(all[k] is JObj o)) continue;
                int[] Ints(JObj from, string name) => (from.Arr(name) ?? new List<object>()).Select(v => (int)Json.ToLong(v, -9)).ToArray();
                var p = new PlotPlan { Pins = new HashSet<int>(Ints(o, "pins").Where(v => v >= 0)) };
                var aim = Ints(o, "aim");
                if (aim.Length == 3 && aim[0] >= 0 && aim[0] <= DevAim.Sum && aim[1] >= 0 && aim[1] <= DevAim.Sum && aim[2] >= 0) p.Aim = new DevAim(aim[0], aim[1], aim[2]);
                if (o.Obj("plots") is JObj plots)
                    foreach (var s in plots.Keys)
                    {
                        var v = Ints(plots, s);
                        if (int.TryParse(s, out int slot) && v.Length == 2 && v[0] >= -1 && v[0] <= 2) p.Picks[slot] = v[0] < 0 ? DevPlan.Pick.None : new DevPlan.Pick(v[0], v[1]);
                    }
                if (!p.Empty) _plotPlans[key] = p;
            }
        }
    }
}
