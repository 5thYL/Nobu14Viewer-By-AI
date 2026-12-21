using System;
using System.Collections.Generic;
using System.Linq;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Core
{
    /// <summary>自动规划的目标：总和最大，或某一项最多（其次总和）。</summary>
    public enum DevGoal { Total, Koku, Commerce, Barrack }

    /// <summary>
    /// 城下区块开发规划：每格选一个设施（设施决定类型）或不开发，算出各格和全城的开发值上限。
    /// 公式（2026-12-21 用全部 961 个已开发区块验证，见 docs/02）：
    /// 上限 = 3 × 格数 × (基础适性 + 本格设施的本区画加成 + 相连各格设施的邻接区画加成之和 + 1)。
    /// 规划只在界面里用、不保存；不写游戏。
    /// </summary>
    public sealed class DevPlan
    {
        /// <summary>一格的规划：Kind = -1 不开发；Fac = 设施序号（-1 = 开发了但没有设施，只有现状会这样）。</summary>
        public struct Pick : IEquatable<Pick>
        {
            public int Kind, Fac;
            public Pick(int kind, int fac) { Kind = kind; Fac = fac; }
            public bool Equals(Pick o) => Kind == o.Kind && Fac == o.Fac;
            public override bool Equals(object o) => o is Pick p && Equals(p);
            public override int GetHashCode() => Kind * 1000 + Fac;
            public static readonly Pick None = new Pick(District.Undeveloped, -1);
        }

        public readonly List<District> Districts;
        readonly List<RawFacility> _fac;
        readonly Dictionary<int, District> _bySlot;
        public readonly Dictionary<int, Pick> Picks = new Dictionary<int, Pick>();

        public DevPlan(List<District> ds, List<RawFacility> facilities, IDictionary<int, Pick> start = null)
        {
            Districts = ds;
            _fac = facilities ?? new List<RawFacility>();
            _bySlot = ds.ToDictionary(d => d.Slot);
            foreach (var d in ds) Picks[d.Slot] = start != null && start.TryGetValue(d.Slot, out var p) ? p : Current(d);
        }

        /// <summary>有设施数据（旧快照没有就不能规划）。</summary>
        public bool Usable => _fac.Any(f => f.IsDistrictFacility) && Districts.All(d => d.Cells > 0);

        public static Pick Current(District d) => new Pick(d.Kind, d.Kind < 0 ? -1 : d.FacId);
        public RawFacility Fac(int id) => id >= 0 && id < _fac.Count ? _fac[id] : null;
        public void Reset() { foreach (var d in Districts) Picks[d.Slot] = Current(d); }
        public bool Changed(int slot) => !Picks[slot].Equals(Current(_bySlot[slot]));
        public int ChangedCount => Districts.Count(d => Changed(d.Slot));

        /// <summary>这一格能建的设施（类型对、要求的特产这一格有；allowCond = 含铁砲锻造 / 教会类）。现状的设施总算在内。</summary>
        public List<RawFacility> Options(District d, int kind, bool allowCond)
            => _fac.Where(f => f.IsDistrictFacility && f.Fits(kind)
                               && ((f.Resource < 0 || f.Resource == d.ResId) && (allowCond || f.Cond == 0) || f.Id == d.FacId)).ToList();

        /// <summary>第 slot 格在规划下的设施加成（本格 + 相连各格）。</summary>
        public int Bonus(int slot, int kind)
        {
            if (kind < 0) return 0;
            int inc = Fac(Picks[slot].Fac)?.Self[kind] ?? 0;
            foreach (int j in _bySlot[slot].Links)
                if (Picks.TryGetValue(j, out var q)) inc += Fac(q.Fac)?.Adj[kind] ?? 0;
            return inc;
        }

        public int Cap(int slot)
        {
            var p = Picks[slot];
            return p.Kind < 0 ? 0 : 3 * _bySlot[slot].Cells * (_bySlot[slot].Apt[p.Kind] + Bonus(slot, p.Kind) + 1);
        }

        /// <summary>石高 / 商业 / 兵舍上限合计。</summary>
        public int[] Totals()
        {
            var t = new int[3];
            foreach (var d in Districts) { int k = Picks[d.Slot].Kind; if (k >= 0) t[k] += Cap(d.Slot); }
            return t;
        }

        public static int[] CurrentTotals(IEnumerable<District> ds)
        {
            var t = new int[3];
            foreach (var d in ds) if (d.Kind >= 0) t[d.Kind] += d.Cap;
            return t;
        }

        /// <summary>
        /// 自动规划：每格从能建的设施里挑，使目标最大（同分时少改、费用低）。
        /// lockKinds = 已开发的格不改类型（换类型要先撤掉设施）。格子最多 10 个、每格几十种选择：逐格换最优直到不再变好，多起点重复取最好。
        /// </summary>
        public void Optimize(DevGoal goal, bool lockKinds, bool allowCond)
        {
            var cand = new Dictionary<int, List<Pick>>();
            foreach (var d in Districts)
            {
                var kinds = lockKinds && d.Kind >= 0 ? new[] { d.Kind } : new[] { 0, 1, 2 };
                var list = kinds.SelectMany(k => Options(d, k, allowCond).Select(f => new Pick(k, f.Id))).Distinct().ToList();
                if (list.Count == 0) list.Add(Current(d));
                cand[d.Slot] = list;
            }
            var rnd = new Random(1);   // 固定种子：同样的城同样的结果
            Dictionary<int, Pick> best = null;
            double bestScore = double.MinValue;
            for (int round = 0; round < 40; round++)
            {
                foreach (var d in Districts)
                {
                    var c = cand[d.Slot];
                    Picks[d.Slot] = round == 0 ? c.OrderByDescending(p => SelfGain(d, p)).First() : c[rnd.Next(c.Count)];
                }
                double score = Score(goal);
                for (bool improved = true; improved;)
                {
                    improved = false;
                    foreach (var d in Districts)
                    {
                        var keep = Picks[d.Slot];
                        foreach (var p in cand[d.Slot])
                        {
                            if (p.Equals(keep)) continue;
                            Picks[d.Slot] = p;
                            double s = Score(goal);
                            if (s > score + 1e-6) { score = s; keep = p; improved = true; }
                        }
                        Picks[d.Slot] = keep;
                    }
                }
                if (score > bestScore) { bestScore = score; best = new Dictionary<int, Pick>(Picks); }
            }
            foreach (var kv in best) Picks[kv.Key] = kv.Value;
        }

        double SelfGain(District d, Pick p) => p.Kind < 0 ? 0 : d.Cells * (d.Apt[p.Kind] + (Fac(p.Fac)?.Self[p.Kind] ?? 0) + 1);

        double Score(DevGoal goal)
        {
            var t = Totals();
            int total = t[0] + t[1] + t[2];
            int primary = goal == DevGoal.Total ? total : t[(int)goal - 1];
            int cost = Districts.Sum(d => Changed(d.Slot) ? Fac(Picks[d.Slot].Fac)?.Cost ?? 0 : 0);
            return primary * 1e12 + total * 1e6 - ChangedCount * 1e4 - cost / 2.0;
        }
    }
}
