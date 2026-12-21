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
            _condMet = new HashSet<int>(ds.Select(d => Fac(d.FacId)?.Cond ?? 0).Where(c => c != 0));
            foreach (var d in ds) Picks[d.Slot] = start != null && start.TryGetValue(d.Slot, out var p) ? p : Current(d);
        }

        /// <summary>有设施数据（旧快照没有就不能规划）。</summary>
        public bool Usable => _fac.Any(f => f.IsDistrictFacility) && Districts.All(d => d.Cells > 0);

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
            /// <summary>搜完了全部可能（结果就是最优）；false = 超过搜索上限，用的是找到的最好的。</summary>
            public bool Proven;
            public long Nodes;
            public double Ms;
            /// <summary>做不到而放弃的要求（如「每种至少一格」在不改类型时凑不齐）。</summary>
            public List<string> Dropped = new List<string>();
        }

        /// <summary>
        /// 这一格自动规划时可选的：锚定的格只有它现在的规划；不改类型时只在原类型里挑；没开发的格可以不开发（就是现状）。
        /// </summary>
        List<Pick> Candidates(District d, bool lockKinds, bool allowCond, ICollection<int> anchored = null)
        {
            if (anchored != null && anchored.Contains(d.Slot)) return new List<Pick> { Picks[d.Slot] };
            var kinds = lockKinds && d.Kind >= 0 ? new[] { d.Kind } : new[] { 0, 1, 2 };
            var list = kinds.SelectMany(k => Options(d, k, allowCond).Select(f => new Pick(k, f.Id))).ToList();
            var cur = Current(d);
            if (!list.Contains(cur)) list.Add(cur);
            return list;
        }

        /// <summary>一个可选项预先算好的数。</summary>
        sealed class Opt
        {
            public Pick P;
            public int Kind, Own;          // Own = 本格不算邻接时的上限 = 3 × 格数 × (适性 + 本格加成 + 1)
            public int[] Adj = new int[3]; // 给相连各格的加成（每点 × 对方 3 × 格数）
            public int Neg;                // 负面效果（降低創造性之类）的程度合计
            public (int key, int lv)[] NegEff;
            public int Cost;
            public bool IsCur;
        }

        /// <summary>
        /// 一张「表因子」：定义在几格的选择上（Vars 按搜索位置升序），T[Σ 选择 × Stride] = 值。
        /// Producer = 消去哪一格得到的（-1 = 原始的单格 / 相连两格项）。
        /// </summary>
        sealed class Factor
        {
            public int[] Vars, Strides;
            public long[] T;
            public int Producer = -1;
            public int MaxVar => Vars.Length == 0 ? -1 : Vars[Vars.Length - 1];
            public long At(int[] sel) { int ix = 0; for (int q = 0; q < Vars.Length; q++) ix += sel[Vars[q]] * Strides[q]; return T[ix]; }
        }

        const long W1 = 100_000_000_000_000L, W2 = 2_000_000_000L, W3 = 10_000_000L, W4 = 100_000L;

        /// <summary>
        /// 自动规划：没锚定的格自动补全，锚定的格（自己在弹窗里选的）不动。目标按顺序比：
        /// ① 选了单项时这项（封顶 9999）；② 三项各自封顶 9999 后的合计（溢出的不算）；③ 负面效果少（降低創造性之类）；④ 改动的格少；⑤ 费用低。
        /// 设施的正面效果（马价、米价……游戏里全局有上限）不算分：要哪个特殊设施，自己在那一格选上（锚定），其余的交给算法。
        /// 必须满足：石高 / 商业 / 兵舍每种至少一格（锚定的也算）；做不到就放弃并写进结果。
        ///
        /// 解法（从机制出发）：第 i 格是 k 类时上限 = 3 × 格数 × (适性 + 本格加成 + 相连各格设施给 k 的加成 + 1)，
        /// 所以不看封顶时三项都是「每格自己的 + 每对相连的格互相给的」之和——相连两格项只和这两格选了什么有关。
        /// 区块图很小（最多 10 格，树宽最多 3），这种图上的和可以用桶消去（一格一格对它的选法取最大）精确算出
        /// 「已定的格之外，剩下的格最多还能拿多少」。封顶 min(x, 9999) ≤ x 也 ≤ 9999，对「哪些项按封顶算」各建一套表，取最小当上界。
        /// 分支定界每一步都用这个精确上界，子分支按上界从大到小试，第一条路通常就是最优，其余一算上界就剪掉。
        /// 分两段：先只比 ①②③（同类型、加成都不更好的设施直接去掉，选项少），证明是最优；
        /// 再把便宜的低级设施、现状放回来，在 ①②③ 不变的前提下比 ④⑤。
        /// </summary>
        public Outcome Optimize(DevGoal goal, bool lockKinds, bool allowCond, ICollection<int> anchored = null)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var outc = new Outcome();
            bool needKinds = Districts.Count >= 3;
            bool ok = Search(goal, lockKinds, allowCond, anchored, needKinds, outc);
            if (!ok && needKinds) { outc.Dropped.Add("每种至少一格"); Search(goal, lockKinds, allowCond, anchored, false, outc); }
            outc.Ms = sw.Elapsed.TotalMilliseconds;
            return outc;
        }

        /// <summary>清空规划：每格都是「未规划」（不开发），自己锚定要的设施后再自动补全。</summary>
        public void Clear() { foreach (var d in Districts) Picks[d.Slot] = Pick.None; }

        /// <summary>
        /// 按自动规划的标准给现在的整个规划打分（逐格从头算，测试拿它对照）；不满足「每种至少一格」= null。
        /// </summary>
        public long? Evaluate(DevGoal goal, bool needKinds)
        {
            var t = Totals();
            if (needKinds && Enumerable.Range(0, 3).Any(k => Districts.All(d => Picks[d.Slot].Kind != k))) return null;
            long neg = Covered().Where(kv => RawFacility.IsNegative(kv.Key)).Sum(kv => (long)kv.Value);
            long capped = t.Sum(v => Math.Min(v, HardCap));
            long g = goal == DevGoal.Total ? 0 : Math.Min(t[(int)goal - 1], HardCap);
            long cost = Districts.Where(d => Changed(d.Slot)).Sum(d => (long)(Fac(Picks[d.Slot].Fac)?.Cost ?? 0));
            return g * W1 + capped * W2 - neg * W3 - ChangedCount * W4 - cost;
        }

        /// <summary>每格自动规划时的全部可选（测试穷举用）。</summary>
        public List<Pick> CandidatesOf(District d, bool lockKinds, bool allowCond, ICollection<int> anchored = null) => Candidates(d, lockKinds, allowCond, anchored);

        bool Search(DevGoal goal, bool lockKinds, bool allowCond, ICollection<int> anchored, bool needKinds, Outcome outc)
        {
            int n = Districts.Count;
            int gi = goal == DevGoal.Total ? -1 : (int)goal - 1;

            // 搜索顺序 = 消去顺序倒过来。消去顺序：每次消相连最少的那格，消掉后它的邻格两两连上。
            var link = Districts.ToDictionary(d => d.Slot, d => new HashSet<int>(d.Links.Where(_bySlot.ContainsKey).Where(j => j != d.Slot)));
            var elim = new List<int>();
            {
                var g2 = link.ToDictionary(kv => kv.Key, kv => new HashSet<int>(kv.Value));
                while (g2.Count > 0)
                {
                    int v = g2.OrderBy(kv => kv.Value.Count).ThenBy(kv => kv.Key).First().Key;
                    var ns = g2[v]; g2.Remove(v);
                    foreach (int a in ns) { g2[a].Remove(v); foreach (int b in ns) if (b != a) g2[a].Add(b); }
                    elim.Add(v);
                }
            }
            var ord = Enumerable.Reverse(elim).Select(s => _bySlot[s]).ToList();
            var pos = new Dictionary<int, int>();
            for (int i = 0; i < n; i++) pos[ord[i].Slot] = i;
            var cells3 = ord.Select(d => 3 * d.Cells).ToArray();
            var nbr = ord.Select(d => link[d.Slot].Select(j => pos[j]).ToArray()).ToArray();

            // 负面效果编号
            var negKeys = new Dictionary<string, int>();
            var raw = new List<Opt>[n];
            for (int i = 0; i < n; i++)
            {
                var d = ord[i];
                var cur = Current(d);
                raw[i] = Candidates(d, lockKinds, allowCond, anchored).Select(p =>
                {
                    var f = p.Kind < 0 ? null : Fac(p.Fac);
                    var o = new Opt { P = p, Kind = p.Kind, IsCur = p.Equals(cur), Cost = p.Equals(cur) ? 0 : f?.Cost ?? 0 };
                    if (p.Kind >= 0) o.Own = cells3[i] * (d.Apt[p.Kind] + (f?.Self[p.Kind] ?? 0) + 1);
                    if (f != null) for (int t = 0; t < 3; t++) o.Adj[t] = f.Adj[t];
                    o.NegEff = EffectsOf(f).Where(x => RawFacility.IsNegative(x.key))
                        .Select(x => { if (!negKeys.TryGetValue(x.key, out var id)) negKeys[x.key] = id = negKeys.Count; return (id, x.level); })
                        .GroupBy(x => x.Item1).Select(g => (g.Key, g.Max(x => x.Item2))).ToArray();
                    o.Neg = o.NegEff.Sum(x => x.Item2);
                    return o;
                }).ToList();
            }
            int nk = negKeys.Count;

            // b 压住 a：同类型，本格和给邻格的加成都不更小，负面效果不更多（main = 只看 ①②③；否则还要不更贵、a 是现状时 b 也得是现状）
            bool NegLe(Opt b, Opt a) => b.NegEff.All(y => a.NegEff.Any(x => x.key == y.key && x.lv >= y.lv));
            bool Dom(Opt b, Opt a, bool main) =>
                b.Kind == a.Kind && b.Own >= a.Own && b.Adj[0] >= a.Adj[0] && b.Adj[1] >= a.Adj[1] && b.Adj[2] >= a.Adj[2] && NegLe(b, a)
                && (main || b.Cost <= a.Cost && (b.IsCur || !a.IsCur));
            Opt[][] Reduce(bool main)
            {
                var res = new Opt[n][];
                for (int i = 0; i < n; i++)
                {
                    var all = raw[i];
                    var kept = new List<Opt>();
                    for (int a = 0; a < all.Count; a++)
                    {
                        bool dom = false;
                        for (int b = 0; b < all.Count && !dom; b++)
                        {
                            if (b == a || !Dom(all[b], all[a], main)) continue;
                            // 两个互相压住（一样好）：留「更省」的那个（现状 > 便宜 > 排前）
                            if (!Dom(all[a], all[b], main)) dom = true;
                            else
                            {
                                var A = all[a]; var B = all[b];
                                int ka = (A.IsCur ? 0 : 1), kb = (B.IsCur ? 0 : 1);
                                if (kb < ka || kb == ka && (B.Cost < A.Cost || B.Cost == A.Cost && b < a)) dom = true;
                            }
                        }
                        if (!dom) kept.Add(all[a]);
                    }
                    res[i] = kept.OrderByDescending(o => gi < 0 ? 0 : (o.Kind == gi ? o.Own : 0) + cells3[i] * o.Adj[gi])
                                 .ThenByDescending(o => o.Own + cells3[i] * (o.Adj[0] + o.Adj[1] + o.Adj[2])).ToArray();
                }
                return res;
            }
            var optsMain = Reduce(true);
            var optsFull = Reduce(false);

            // 每种至少一格做不做得到
            if (needKinds && Enumerable.Range(0, 3).Any(t => !optsMain.Any(oi => oi.Any(o => o.Kind == t)))) return false;

            int[] bestSel = null;
            long best = long.MinValue;
            Opt[][] opts = optsMain;

            // 打分（和 Evaluate 完全一样，按 opts 下标算）
            var negCnt = new int[Math.Max(nk, 1), 4];
            long Full(Opt[][] op, int[] s)
            {
                long a0 = 0, a1 = 0, a2 = 0; int c0 = 0, c1 = 0, c2 = 0; long ch = 0, co = 0;
                Array.Clear(negCnt, 0, negCnt.Length);
                for (int i = 0; i < n; i++)
                {
                    var o = op[i][s[i]];
                    if (o.Kind == 0) { a0 += o.Own; c0++; } else if (o.Kind == 1) { a1 += o.Own; c1++; } else if (o.Kind == 2) { a2 += o.Own; c2++; }
                    foreach (int j in nbr[i])
                    {
                        if (j >= i) continue;
                        var oj = op[j][s[j]];
                        if (o.Kind >= 0) { long v = (long)cells3[i] * oj.Adj[o.Kind]; if (o.Kind == 0) a0 += v; else if (o.Kind == 1) a1 += v; else a2 += v; }
                        if (oj.Kind >= 0) { long v = (long)cells3[j] * o.Adj[oj.Kind]; if (oj.Kind == 0) a0 += v; else if (oj.Kind == 1) a1 += v; else a2 += v; }
                    }
                    foreach (var (k, lv) in o.NegEff) negCnt[k, lv]++;
                    if (!o.IsCur) ch++;
                    co += o.Cost;
                }
                if (needKinds && (c0 == 0 || c1 == 0 || c2 == 0)) return long.MinValue;
                long neg = 0;
                for (int k = 0; k < nk; k++) neg += negCnt[k, 3] > 0 ? 3 : negCnt[k, 2] > 0 ? 2 : negCnt[k, 1] > 0 ? 1 : 0;
                long m0 = Math.Min(a0, HardCap), m1 = Math.Min(a1, HardCap), m2 = Math.Min(a2, HardCap);
                long gv = gi < 0 ? 0 : gi == 0 ? m0 : gi == 1 ? m1 : m2;
                return gv * W1 + (m0 + m1 + m2) * W2 - neg * W3 - ch * W4 - co;
            }

            // ---------- 桶消去表 ----------
            List<Factor> Build(Opt[][] op, Func<int, long> wKind, Func<Opt, long> unaryExtra)
            {
                var fs = new List<Factor>();
                for (int i = 0; i < n; i++)
                {
                    var f = new Factor { Vars = new[] { i }, Strides = new[] { 1 }, T = new long[op[i].Length] };
                    for (int x = 0; x < op[i].Length; x++) { var o = op[i][x]; f.T[x] = (o.Kind >= 0 ? wKind(o.Kind) * o.Own : 0) + unaryExtra(o); }
                    fs.Add(f);
                }
                for (int i = 0; i < n; i++)
                    foreach (int j in nbr[i])
                    {
                        if (j >= i) continue;
                        int mj = op[j].Length, mi = op[i].Length;
                        var f = new Factor { Vars = new[] { j, i }, Strides = new[] { 1, mj }, T = new long[mj * mi] };
                        for (int y = 0; y < mj; y++)
                            for (int x = 0; x < mi; x++)
                            {
                                Opt oi = op[i][x], oj = op[j][y];
                                long v = 0;
                                if (oi.Kind >= 0) v += wKind(oi.Kind) * cells3[i] * oj.Adj[oi.Kind];
                                if (oj.Kind >= 0) v += wKind(oj.Kind) * cells3[j] * oi.Adj[oj.Kind];
                                f.T[y + x * mj] = v;
                            }
                        fs.Add(f);
                    }
                var pool = new List<Factor>(fs);
                var tmp = new int[n];
                for (int e = n - 1; e >= 0; e--)
                {
                    var bucket = pool.Where(f => f.MaxVar == e).ToArray();
                    pool.RemoveAll(f => f.MaxVar == e);
                    var scope = bucket.SelectMany(f => f.Vars).Where(v => v != e).Distinct().OrderBy(v => v).ToArray();
                    var strides = new int[scope.Length];
                    int size = 1;
                    for (int q = 0; q < scope.Length; q++) { strides[q] = size; size *= op[scope[q]].Length; }
                    var msg = new Factor { Vars = scope, Strides = strides, T = new long[size], Producer = e };
                    int me = op[e].Length;
                    for (int ix = 0; ix < size; ix++)
                    {
                        int r = ix;
                        for (int q = 0; q < scope.Length; q++) { int m = op[scope[q]].Length; tmp[scope[q]] = r % m; r /= m; }
                        long bestV = long.MinValue;
                        for (int x = 0; x < me; x++)
                        {
                            tmp[e] = x;
                            long s = 0;
                            for (int q = 0; q < bucket.Length; q++) s += bucket[q].At(tmp);
                            if (s > bestV) bestV = s;
                        }
                        msg.T[ix] = bestV;
                    }
                    fs.Add(msg); pool.Add(msg);
                }
                return fs;
            }
            List<Factor>[] Layers(List<Factor> fs)
            {
                var L = new List<Factor>[n + 1];
                for (int p = 0; p <= n; p++)
                    L[p] = fs.Where(f => f.MaxVar < p && (f.Producer < 0 ? f.Vars.Length > 0 : f.Producer >= p)).ToList();
                return L;
            }

            // 分支定界（用 opts 的选项；budget 步数）。返回是否搜完。
            var curSel = new int[n];
            var negC = new int[Math.Max(nk, 1), 4];
            var kindCnt = new int[3];
            var sufKind = new bool[n + 1, 3];
            List<List<Factor>[]> combos = null;
            List<long> comboConst = null;
            bool Run(long budget)
            {
                // 每项不看封顶最多多少；只有可能超过 9999 的项才需要按封顶算（单项一套、单项 + 合计各一套）
                var xmax = new long[3];
                for (int t = 0; t < 3; t++)
                {
                    int tt = t;
                    xmax[t] = Build(opts, k => k == tt ? 1 : 0, o => 0).Where(f => f.Vars.Length == 0).Sum(f => f.T[0]);
                }
                var capKinds = Enumerable.Range(0, 3).Where(t => xmax[t] > HardCap).ToList();
                combos = new List<List<Factor>[]>(); comboConst = new List<long>();
                var sets = new List<bool[]> { new bool[3] };
                foreach (int t in capKinds) { var s1 = new bool[3]; s1[t] = true; sets.Add(s1); }
                if (capKinds.Count >= 2) { var sAll = new bool[3]; foreach (int t in capKinds) sAll[t] = true; sets.Add(sAll); }
                foreach (bool aCap in gi >= 0 && xmax[gi] > HardCap ? new[] { false, true } : new[] { false })
                    foreach (var S in sets)
                    {
                        bool ac = aCap;
                        long W(int k) => (S[k] ? 0 : W2) + (gi == k && !ac ? W1 : 0);
                        combos.Add(Layers(Build(opts, W, o => -(o.IsCur ? 0 : W4) - o.Cost)));   // 负面效果「每种取最高」不可加，上界里不扣（只会更高，仍是上界）
                        comboConst.Add((ac ? W1 * HardCap : 0) + W2 * HardCap * S.Count(b => b));
                    }
                for (int i = n - 1; i >= 0; i--)
                {
                    for (int t = 0; t < 3; t++) sufKind[i, t] = sufKind[i + 1, t];
                    foreach (var o in opts[i]) if (o.Kind >= 0) sufKind[i, o.Kind] = true;
                }
                long nodes = 0;
                bool aborted = false;
                long BoundAt(int p)
                {
                    long b = long.MaxValue;
                    for (int c = 0; c < combos.Count; c++)
                    {
                        long s = comboConst[c];
                        var L = combos[c][p];
                        for (int q = 0; q < L.Count; q++) s += L[q].At(curSel);
                        if (s < b) b = s;
                    }
                    return b;
                }
                bool Feasible(int p)
                {
                    if (!needKinds) return true;
                    int miss = 0;
                    for (int t = 0; t < 3; t++) if (kindCnt[t] == 0) { if (!sufKind[p, t]) return false; miss++; }
                    return miss <= n - p;
                }
                void Dfs(int p)
                {
                    if (aborted) return;
                    if (++nodes > budget) { aborted = true; return; }
                    if (p == n)
                    {
                        long sc = Full(opts, curSel);
                        if (sc > best) { best = sc; bestSel = (int[])curSel.Clone(); }
                        return;
                    }
                    var oi = opts[p];
                    var order = new (long ub, int x)[oi.Length];
                    int m = 0;
                    for (int x = 0; x < oi.Length; x++)
                    {
                        curSel[p] = x;
                        if (oi[x].Kind >= 0) kindCnt[oi[x].Kind]++;
                        if (Feasible(p + 1))
                        {
                            long ub = BoundAt(p + 1);
                            if (ub > best) order[m++] = (ub, x);
                        }
                        if (oi[x].Kind >= 0) kindCnt[oi[x].Kind]--;
                    }
                    Array.Sort(order, 0, m, Comparer<(long ub, int x)>.Create((a, b) => b.ub.CompareTo(a.ub)));
                    for (int q = 0; q < m && !aborted; q++)
                    {
                        if (order[q].ub <= best) break;
                        int x = order[q].x;
                        curSel[p] = x;
                        if (oi[x].Kind >= 0) kindCnt[oi[x].Kind]++;
                        Dfs(p + 1);
                        if (oi[x].Kind >= 0) kindCnt[oi[x].Kind]--;
                    }
                }
                Dfs(0);
                outc.Nodes += nodes;
                return !aborted;
            }

            // 第一段：只比 ①②③，证明最优
            bool proven = Run(1_000_000);
            if (bestSel == null) return false;   // 没有满足要求的组合
            outc.Proven = proven;

            // 第二段：放回便宜的低级设施和现状，比 ④⑤。先把第一段的解换成完整选项里的（同一个，或压住它的更省的那个）当起点
            var start = new int[n];
            for (int i = 0; i < n; i++)
            {
                var a = optsMain[i][bestSel[i]];
                int ix = Array.FindIndex(optsFull[i], o => o.P.Equals(a.P));
                if (ix < 0) ix = Array.FindIndex(optsFull[i], o => Dom(o, a, false));
                start[i] = Math.Max(0, ix);
            }
            opts = optsFull;
            best = Full(opts, start);
            bestSel = start;
            Run(300_000);
            for (int i = 0; i < n; i++) Picks[ord[i].Slot] = opts[i][bestSel[i]].P;
            return true;
        }
    }
}
