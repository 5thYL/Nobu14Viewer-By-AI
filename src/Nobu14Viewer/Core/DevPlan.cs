using System;
using System.Collections.Generic;
using System.Linq;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Core
{
    /// <summary>
    /// 自动规划的目标：先保第一优先，再在不影响它的前提下让第二优先最多，最后是剩下的。每项到 9999 就算满。
    /// 所以第一优先能溢出时，会选「刚好够溢出、把多余的格让给第二优先」的方案，不会一直往上堆。
    /// </summary>
    public struct DevAim : IEquatable<DevAim>
    {
        /// <summary>First / Second = Sum：不分先后，按合计。</summary>
        public const int Sum = 3;
        /// <summary>0 石高 / 1 商业 / 2 兵舍 / 3 合计。Second = 3 时另外两项按合计比。</summary>
        public readonly int First, Second;
        /// <summary>0 = 第一优先绝对优先（一点都不让）；n = 可以让，但第一优先每少 1，第二优先至少要多 n。</summary>
        public readonly int Rate;
        /// <summary>兵舍超过石高的部分不算分：游戏里兵舍的值最高只能到石高的值（除非开了特殊政策）。</summary>
        public readonly bool Link;
        public DevAim(int first, int second = Sum, int rate = 0, bool link = false) { Link = link; First = first; Second = first == Sum || second == first ? Sum : second; Rate = first == Sum ? 0 : rate; }
        public static readonly DevAim Total = new DevAim(Sum);
        public DevAim WithRate(int rate) => new DevAim(First, Second, rate, Link);
        public DevAim WithLink(bool link) => new DevAim(First, Second, Rate, link);

        /// <summary>三项里真正算数的部分：各自最多 9999；Link 时兵舍还不超过石高。</summary>
        public int[] Useful(int[] totals)
        {
            var u = totals.Select(v => Math.Min(v, DevPlan.HardCap)).ToArray();
            if (Link) u[2] = Math.Min(u[2], u[0]);
            return u;
        }

        /// <summary>
        /// 三项每 1 点的分。各档差 10,000 倍，低一档加起来（最多 9999）也抵不过高一档的 1 点，等于按顺序比。
        /// </summary>
        public long[] Points()
        {
            const long low = 1_000_000L, mid = low * 10_000, high = mid * 10_000;
            var p = Second == Sum ? new[] { mid, mid, mid } : new[] { low, low, low };
            if (Second != Sum) p[Second] = mid;
            if (First != Sum) p[First] = Rate == 0 ? high : Rate * mid;
            return p;
        }

        public bool Equals(DevAim o) => First == o.First && Second == o.Second && Rate == o.Rate && Link == o.Link;
        public override bool Equals(object o) => o is DevAim a && Equals(a);
        public override int GetHashCode() => First * 100 + Second * 10 + Rate + (Link ? 1000 : 0);
        public static string Name(int k) => k == Sum ? "合计" : District.KindName(k);
        public override string ToString() => First == Sum ? "合计最大" : $"{Name(First)}优先，其次{Name(Second)}" + (Rate > 0 ? $"（1 换 {Rate}）" : "") + (Link ? "（兵舍不超过石高）" : "");
    }

    /// <summary>
    /// 城下区块开发规划：每格选一个设施（设施决定类型）或不开发，算出各格和全城的开发值上限。
    /// 公式（2026-12-21 用全部 961 个已开发区块验证，见 docs/02）：
    /// 上限 = 3 × 格数 × (基础适性 + 本块设施的本区画加成 + 相连各格设施的邻接区画加成之和 + 1)。
    /// 规划存在用户数据里（Store.SavePlotPlan），不写游戏。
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
            _condMet = new HashSet<int>(ds.Select(d => Fac(d.FacId)?.Cond ?? 0).Where(c => c != 0));
            foreach (var d in ds) Picks[d.Slot] = start != null && start.TryGetValue(d.Slot, out var p) && (p.Kind < 0 || Fac(p.Fac) != null) && !(KindsFixed && p.Kind >= 0 && p.Kind != d.Kind) ? p : Current(d);   // 类型改不了的城，旧规划里换过类型的不认
        }

        /// <summary>有设施数据（旧快照没有就不能规划）。</summary>
        public bool Usable => _fac.Any(f => f.IsDistrictFacility) && Districts.All(d => d.Cells > 0);

        /// <summary>
        /// 总共就三块、都开了的城：三类各一块，游戏不让任何一类变成 0 块，所以类型永远改不了，只能换设施。
        /// 「对调」看着每类仍有一块，但第一步就会让某一类变成 0，游戏里做不到。
        /// </summary>
        public bool KindsFixed => Districts.Count == 3 && Districts.All(d => d.Kind >= 0);

        public static Pick Current(District d) => new Pick(d.Kind, d.Kind < 0 ? -1 : d.FacId);
        public RawFacility Fac(int id) => id >= 0 && id < _fac.Count ? _fac[id] : null;
        public void Reset() { foreach (var d in Districts) Picks[d.Slot] = Current(d); }
        public bool Changed(int slot) => !Picks[slot].Equals(Current(_bySlot[slot]));
        public int ChangedCount => Districts.Count(d => Changed(d.Slot));

        /// <summary>这一格能建的设施（类型对、要求的特产这一格有；特殊条件的铁砲锻造 / 教会类要 allowCond 或城里已经建着同条件的）。现状的设施总算在内。</summary>
        public List<RawFacility> Options(District d, int kind, bool allowCond)
            => _fac.Where(f => f.IsDistrictFacility && f.Fits(kind)
                               && ((f.Resource < 0 || f.Resource == d.ResId) && (allowCond || f.Cond == 0 || _condMet.Contains(f.Cond)) || f.Id == d.FacId)).ToList();

        /// <summary>这座城已经建着的设施里有的特殊条件（建得出来 = 条件满足了，同条件的设施也能建）。</summary>
        readonly HashSet<int> _condMet;

        /// <summary>全部设施（界面列「缺特产建不了」用）。</summary>
        public IReadOnlyList<RawFacility> AllFacilities => _fac;

        /// <summary>第 slot 格在规划下的设施加成（本块 + 相连各格）。</summary>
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

        // ================= 设施效果（加成以外的） =================
        /// <summary>开发值上限的游戏硬上限：每项全城合计最多 9999，超出的部分不算。</summary>
        public const int HardCap = 9999;

        /// <summary>效果程度：大幅 = 3，更 / 更加 = 2，其它（較、不写）= 1。</summary>
        public static int Level(string line) => line.Contains("大幅") ? 3 : line.Contains("更") ? 2 : 1;

        /// <summary>这个设施的效果：键 → 程度。</summary>
        public static IEnumerable<(string key, int level)> EffectsOf(RawFacility f)
            => f == null ? Enumerable.Empty<(string, int)>() : f.Effects.Select(e => (RawFacility.EffectKey(e), Level(e)));

        /// <summary>现在的规划有的效果：键 → 最高程度。</summary>
        public Dictionary<string, int> Covered()
        {
            var r = new Dictionary<string, int>();
            foreach (var d in Districts)
                foreach (var (key, lv) in EffectsOf(Picks[d.Slot].Kind < 0 ? null : Fac(Picks[d.Slot].Fac)))
                    r[key] = Math.Max(lv, r.TryGetValue(key, out var o) ? o : 0);
            return r;
        }

        // ================= 自动规划 =================
        /// <summary>自动规划的结果说明。</summary>
        public sealed class Outcome
        {
            /// <summary>搜了多少步（结果总是精确最优，没有搜索上限）。</summary>
            public long Nodes;
            public double Ms;
            /// <summary>做不到而放弃的要求（如「每种至少一块」在不改类型时凑不齐）。</summary>
            public List<string> Dropped = new List<string>();
        }

        /// <summary>
        /// 这一格自动规划时可选的：锚定的格只有它现在的规划；其余的什么类型都可以，备选就是现状。
        /// </summary>
        List<Pick> Candidates(District d, bool allowCond, ICollection<int> anchored = null)
        {
            if (anchored != null && anchored.Contains(d.Slot)) return new List<Pick> { Picks[d.Slot] };
            var list = new[] { 0, 1, 2 }.Where(k => !KindsFixed || k == d.Kind).SelectMany(k => Options(d, k, allowCond).Select(f => new Pick(k, f.Id))).ToList();
            var cur = Current(d);
            if (!list.Contains(cur)) list.Add(cur);
            return list;
        }

        // 三项开发值之后再比的：负面效果 > 费用 > 改动格数（费用都是 500 的倍数，改动每格算 1）。
        // 费用最多 10 格 × 6,000，全加起来也不到最低一档开发值的 1 点（1,000,000）
        const long NegPoint = 250_000, ChangePoint = 1;

        /// <summary>扩张（未开发 → 开发）、更改类型的费用。连上游戏后换成游戏参数里的值。</summary>
        public static int ExtendCost = 3000, RezoneCost = 3000;

        /// <summary>f 的升级线，从第一级到 f（工匠館 → 教會 → 大聖堂）。</summary>
        public List<RawFacility> Chain(RawFacility f)
        {
            var list = new List<RawFacility>();
            for (var x = f; x != null && list.Count < 8; x = Fac(x.Pre)) list.Insert(0, x);
            return list;
        }

        /// <summary>升级线上已经有、不用再花钱的级数：同类型、现在的设施就在这条线上时 = 它的级数，否则 0（要从第一级建起）。</summary>
        public int StepsDone(District d, Pick p)
            => p.Kind >= 0 && p.Kind == d.Kind ? Chain(Fac(p.Fac)).FindIndex(x => x.Id == d.FacId) + 1 : 0;

        /// <summary>
        /// 从游戏里现在的样子做到 p 要花多少。扩张或改类型 3,000；设施只能一级一级建（500 → 1,000 → 1,500），每级都要付；
        /// 同类型换另一条线要先退回第一级，退回的价钱就是第一级的 500，所以等于从头建。
        /// 数据里正在建的 32 处全是「升一级」或「退回第一级」；3,000 和退回 500 由玩家在游戏里确认（2026-12-21）。
        /// </summary>
        public int CostOf(District d, Pick p)
        {
            if (p.Kind < 0 || p.Equals(Current(d))) return 0;
            return (p.Kind == d.Kind ? 0 : d.Kind < 0 ? ExtendCost : RezoneCost) + Chain(Fac(p.Fac)).Skip(StepsDone(d, p)).Sum(x => x.Cost);
        }

        /// <summary>整个规划要花多少。</summary>
        public int TotalCost() => Districts.Sum(d => CostOf(d, Picks[d.Slot]));

        /// <summary>
        /// 自动规划：没锚定的格自动补全，锚定的格（自己在弹窗里选的）不动。目标按顺序比：
        /// ① 第一优先（封顶 9999，溢出的不算）；② 第二优先；③ 剩下的（见 <see cref="DevAim"/>）；④ 负面效果少（降低創造性之类）；⑤ 费用低（<see cref="CostOf"/>）；⑥ 改动的格少。
        /// 设施的正面效果（马价、米价……游戏里全局有上限）不算分：要哪个特殊设施，自己在那一格选上（锚定），其余的交给算法。
        /// 必须满足：石高 / 商业 / 兵舍每种至少一块（锚定的也算）；做不到就放弃并写进结果。
        ///
        /// 解法见 <see cref="DevSolver"/>：类型定了以后各格选设施互不影响，所以只搜类型组合，结果是精确最优。
        /// </summary>
        public Outcome Optimize(DevAim aim, bool allowCond, ICollection<int> anchored = null)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var outc = new Outcome();
            bool needKinds = Districts.Count >= 3;
            bool ok = Search(aim, allowCond, anchored, needKinds, outc);
            if (!ok && needKinds) { outc.Dropped.Add("每种至少一块"); Search(aim, allowCond, anchored, false, outc); }
            outc.Ms = sw.Elapsed.TotalMilliseconds;
            return outc;
        }

        /// <summary>游戏里已经建了设施的格（「恢复现状」把这些锚定，自动规划只填其余的）。</summary>
        public IEnumerable<int> Built => Districts.Where(d => d.Kind >= 0 && d.FacId >= 0).Select(d => d.Slot);

        /// <summary>清空规划：每格都是「未规划」（不开发），自己锚定要的设施后再自动补全。</summary>
        public void Clear() { foreach (var d in Districts) Picks[d.Slot] = Pick.None; }

        /// <summary>
        /// 按自动规划的标准给现在的整个规划打分（逐格从头算，测试拿它对照）；不满足「每种至少一块」= null。
        /// </summary>
        public long? Evaluate(DevAim aim, bool needKinds)
        {
            var t = Totals();
            if (needKinds && Enumerable.Range(0, 3).Any(k => Districts.All(d => Picks[d.Slot].Kind != k))) return null;
            long neg = Covered().Where(kv => RawFacility.IsNegative(kv.Key)).Sum(kv => (long)kv.Value);
            var pt = aim.Points();
            return aim.Useful(t).Select((v, k) => pt[k] * v).Sum() - neg * NegPoint - ChangedCount * ChangePoint - TotalCost();
        }

        /// <summary>每格自动规划时的全部可选（测试穷举用）。</summary>
        public List<Pick> CandidatesOf(District d, bool allowCond, ICollection<int> anchored = null) => Candidates(d, allowCond, anchored);

        bool Search(DevAim aim, bool allowCond, ICollection<int> anchored, bool needKinds, Outcome outc)
        {
            // 搜索顺序：反复拿掉相连最少的格，倒过来就是「中间的格先定、边角的后定」，表能早点定全
            var link = Districts.ToDictionary(d => d.Slot, d => d.Links.Where(j => j != d.Slot && _bySlot.ContainsKey(j)).Distinct().ToArray());
            var left = new HashSet<int>(link.Keys);
            var ord = new List<District>();
            while (left.Count > 0)
            {
                int v = left.OrderBy(s => link[s].Count(left.Contains)).ThenBy(s => s).First();
                left.Remove(v);
                ord.Insert(0, _bySlot[v]);
            }
            var pos = ord.Select((d, i) => (d.Slot, i)).ToDictionary(x => x.Slot, x => x.i);

            var opts = ord.Select(d => OptionsOf(d, Candidates(d, allowCond, anchored))).ToArray();
            var solver = new DevSolver(ord.Select(d => 3 * d.Cells).ToArray(), ord.Select(d => link[d.Slot].Select(j => pos[j]).ToArray()).ToArray(),
                opts, aim.Points(), needKinds, HardCap, NegPoint, aim.Link);
            bool ok = solver.Run();
            outc.Nodes += solver.Nodes;
            if (ok) for (int i = 0; i < ord.Count; i++) Picks[ord[i].Slot] = solver.BestSel[i].P;
            return ok;
        }

        /// <summary>全部负面效果的键（编号 = 下标）。</summary>
        string[] NegKeys => _negKeys ?? (_negKeys = _fac.SelectMany(EffectsOf).Select(x => x.key).Where(RawFacility.IsNegative).Distinct().ToArray());
        string[] _negKeys;

        /// <summary>
        /// 求解器用的选项，去掉用不着的：同类型里有别的设施加成都不更小、负面不更重、也不更花钱（算上「没改动」），这个就不用试。
        /// </summary>
        DevSolver.Opt[] OptionsOf(District d, List<Pick> picks)
        {
            var cur = Current(d);
            var all = picks.Select(p =>
            {
                var f = p.Kind < 0 ? null : Fac(p.Fac);
                var eff = EffectsOf(f).ToList();
                return new DevSolver.Opt
                {
                    P = p, Kind = p.Kind, Own = p.Kind < 0 ? 0 : 3 * d.Cells * (d.Apt[p.Kind] + (f?.Self[p.Kind] ?? 0) + 1),
                    A0 = f?.Adj[0] ?? 0, A1 = f?.Adj[1] ?? 0, A2 = f?.Adj[2] ?? 0,
                    Pen = p.Equals(cur) ? 0 : ChangePoint + CostOf(d, p),
                    Neg = NegKeys.Select(k => eff.Where(x => x.key == k).Select(x => x.level).DefaultIfEmpty(0).Max()).ToArray(),
                };
            }).ToList();
            bool Covers(DevSolver.Opt b, DevSolver.Opt a) => b.Kind == a.Kind && b.Own >= a.Own && b.A0 >= a.A0 && b.A1 >= a.A1 && b.A2 >= a.A2
                && b.Pen <= a.Pen && b.Neg.Zip(a.Neg, (x, y) => x <= y).All(x => x);
            return all.Where((a, i) => !all.Where((b, j) => j != i && Covers(b, a) && (!Covers(a, b) || j < i)).Any()).ToArray();
        }
    }
}
