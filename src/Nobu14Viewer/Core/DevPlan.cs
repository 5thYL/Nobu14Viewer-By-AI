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

        /// <summary>这座城规划时能有的一种效果（同一种按程度归在一起）。</summary>
        public sealed class Effect
        {
            public string Key, Label;
            /// <summary>城里能达到的最高程度。</summary>
            public int Level;
            /// <summary>只有要特产的设施才有（马、铁、温泉、木材、矿脉……）：默认要保留。</summary>
            public bool Special;
            public bool Negative;
            public List<string> Providers = new List<string>();
        }

        /// <summary>这个设施的效果：键 → 程度。</summary>
        public static IEnumerable<(string key, int level)> EffectsOf(RawFacility f)
            => f == null ? Enumerable.Empty<(string, int)>() : f.Effects.Select(e => (RawFacility.EffectKey(e), Level(e)));

        /// <summary>这座城（按两个开关）能建出来的全部效果，特产效果在前。</summary>
        public List<Effect> Effects(bool lockKinds, bool allowCond)
        {
            var map = new Dictionary<string, Effect>();
            var nonRes = new HashSet<string>();
            foreach (var d in Districts)
                foreach (var p in Candidates(d, lockKinds, allowCond))
                {
                    var f = Fac(p.Fac);
                    foreach (var (key, lv) in EffectsOf(f))
                    {
                        if (!map.TryGetValue(key, out var e))
                            map[key] = e = new Effect { Key = key, Label = RawFacility.EffectLabel(key), Negative = RawFacility.IsNegative(key) };
                        e.Level = Math.Max(e.Level, lv);
                        if (!e.Providers.Contains(f.Name)) e.Providers.Add(f.Name);
                        if (f.Resource < 0) nonRes.Add(key);
                    }
                }
            foreach (var e in map.Values) e.Special = !e.Negative && !nonRes.Contains(e.Key);
            return map.Values.OrderByDescending(e => e.Special).ThenBy(e => e.Negative).ThenBy(e => e.Key, StringComparer.Ordinal).ToList();
        }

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

        /// <summary>这一格自动规划时可选的：不改类型时只在原类型里挑；没开发的格可以不开发（就是现状）。</summary>
        List<Pick> Candidates(District d, bool lockKinds, bool allowCond)
        {
            var kinds = lockKinds && d.Kind >= 0 ? new[] { d.Kind } : new[] { 0, 1, 2 };
            var list = kinds.SelectMany(k => Options(d, k, allowCond).Select(f => new Pick(k, f.Id))).ToList();
            var cur = Current(d);
            if (!list.Contains(cur)) list.Add(cur);
            return list;
        }

        /// <summary>一个可选项预先算好的数（分支定界用）。</summary>
        sealed class Opt
        {
            public Pick P;
            public int Kind, Own;          // Own = 本格不算邻接时的上限 = 3 × 格数 × (适性 + 本格加成 + 1)
            public int[] Adj = new int[3]; // 给相连各格的加成（每点 × 对方 3 × 格数）
            public (int key, int lv)[] Eff;
            public int Cost;
            public bool IsCur;
        }

        /// <summary>
        /// 自动规划。目标按顺序比：
        /// ① 选了单项时这项（封顶 9999）；② 三项各自封顶 9999 后的合计（溢出的不算，所以够了就不再往这项堆）；
        /// ③ 设施效果（马价、铁炮价、兵数恢复……每种按程度计分，负面的扣分）；④ 改动的格少；⑤ 费用低。
        /// 必须满足：石高 / 商业 / 兵舍每种至少一格；keep 里的效果要有（按城里能达到的最高程度）。做不到的要求放弃并写进结果。
        /// 解法：每格先去掉被别的选项完全压住的（同类型、加成和效果都不更好、也不更便宜）；先搜一个满足要求的解当起点
        /// （找不到 = 要求做不到，才放弃），再分支定界把所有组合搜一遍（每步用「剩下的格都拿到最好」做上界剪枝），
        /// 全部 267 座城都能搜完、最慢一百多毫秒；超过上限就用找到的最好的（Proven = false）。
        /// </summary>
        public Outcome Optimize(DevGoal goal, bool lockKinds, bool allowCond, ICollection<string> keep = null)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var outc = new Outcome();
            var effs = Effects(lockKinds, allowCond);
            var need = effs.Where(e => keep != null && keep.Contains(e.Key) && !e.Negative).ToDictionary(e => e.Key, e => e.Level);
            bool needKinds = Districts.Count >= 3;
            int[] sel = null;
            for (int attempt = 0; attempt < 3 && sel == null; attempt++)
            {
                if (attempt == 1 && need.Count > 0) { outc.Dropped.Add("保留效果"); need.Clear(); }
                else if (attempt == 1) attempt = 2;
                if (attempt == 2) { if (!needKinds) break; outc.Dropped.Add("每种至少一格"); needKinds = false; }
                sel = Search(goal, lockKinds, allowCond, effs, need, needKinds, outc);
            }
            outc.Ms = sw.Elapsed.TotalMilliseconds;
            return outc;
        }

        /// <summary>
        /// 按自动规划的标准给现在的整个规划打分（逐格从头算，测试拿它对照分支定界）；不满足要求 = null。
        /// need = 要保留的效果和程度；needKinds = 每种至少一格。
        /// </summary>
        public long? Evaluate(DevGoal goal, IDictionary<string, int> need, bool needKinds)
        {
            var t = Totals();
            if (needKinds && Enumerable.Range(0, 3).Any(k => Districts.All(d => Picks[d.Slot].Kind != k))) return null;
            var cov = Covered();
            if (need != null && need.Any(kv => !cov.TryGetValue(kv.Key, out var lv) || lv < kv.Value)) return null;
            long eff = cov.Sum(kv => RawFacility.IsNegative(kv.Key) ? -kv.Value : kv.Value);
            long capped = t.Sum(v => Math.Min(v, HardCap));
            long g = goal == DevGoal.Total ? 0 : Math.Min(t[(int)goal - 1], HardCap);
            long cost = Districts.Where(d => Changed(d.Slot)).Sum(d => (long)(Fac(Picks[d.Slot].Fac)?.Cost ?? 0));
            return g * 100_000_000_000_000L + capped * 2_000_000_000L + eff * 10_000_000L - ChangedCount * 100_000L - cost;
        }

        /// <summary>每格自动规划时的全部可选（测试穷举用）。</summary>
        public List<Pick> CandidatesOf(District d, bool lockKinds, bool allowCond) => Candidates(d, lockKinds, allowCond);

        int[] Search(DevGoal goal, bool lockKinds, bool allowCond, List<Effect> effs, Dictionary<string, int> need, bool needKinds, Outcome outc)
        {
            var keyIdx = effs.Select((e, i) => (e.Key, i)).ToDictionary(x => x.Key, x => x.i);
            int nk = effs.Count;
            var neg = effs.Select(e => e.Negative).ToArray();
            var needLv = effs.Select(e => need.TryGetValue(e.Key, out var v) ? v : 0).ToArray();

            // 搜索顺序：相连多的格先定（剪枝早）
            var ord = Districts.OrderByDescending(d => d.Links.Count(j => _bySlot.ContainsKey(j))).ThenBy(d => d.Slot).ToList();
            int n = ord.Count;
            var pos = new Dictionary<int, int>();
            for (int i = 0; i < n; i++) pos[ord[i].Slot] = i;
            var cells3 = ord.Select(d => 3 * d.Cells).ToArray();
            var nbr = ord.Select(d => d.Links.Where(pos.ContainsKey).Select(j => pos[j]).Distinct().ToArray()).ToArray();

            // 可选项（去掉被完全压住的）
            var opts = new Opt[n][];
            for (int i = 0; i < n; i++)
            {
                var d = ord[i];
                var cur = Current(d);
                var all = Candidates(d, lockKinds, allowCond).Select(p =>
                {
                    var f = p.Kind < 0 ? null : Fac(p.Fac);
                    var o = new Opt { P = p, Kind = p.Kind, IsCur = p.Equals(cur), Cost = p.Equals(cur) ? 0 : f?.Cost ?? 0 };
                    if (p.Kind >= 0) o.Own = cells3[i] * (d.Apt[p.Kind] + (f?.Self[p.Kind] ?? 0) + 1);
                    if (f != null) for (int t = 0; t < 3; t++) o.Adj[t] = f.Adj[t];
                    o.Eff = EffectsOf(f).Where(x => keyIdx.ContainsKey(x.key)).GroupBy(x => keyIdx[x.key]).Select(g => (g.Key, g.Max(x => x.level))).ToArray();
                    return o;
                }).ToList();
                bool Dominates(Opt b, Opt a) =>
                    b.Kind == a.Kind && b.Own >= a.Own && b.Adj[0] >= a.Adj[0] && b.Adj[1] >= a.Adj[1] && b.Adj[2] >= a.Adj[2]
                    && b.Cost <= a.Cost && (b.IsCur || !a.IsCur)
                    && a.Eff.All(x => neg[x.key] || b.Eff.Any(y => y.key == x.key && y.lv >= x.lv))
                    && b.Eff.All(y => !neg[y.key] || a.Eff.Any(x => x.key == y.key && x.lv >= y.lv));
                var kept = new List<Opt>();
                for (int a = 0; a < all.Count; a++)
                {
                    bool dom = false;
                    for (int b = 0; b < all.Count && !dom; b++)
                        if (b != a && Dominates(all[b], all[a]) && (!Dominates(all[a], all[b]) || b < a)) dom = true;
                    if (!dom) kept.Add(all[a]);
                }
                // 先试「本格 + 给邻格」大的，好的解早出现
                opts[i] = kept.OrderByDescending(o => o.Own + cells3[i] * (o.Adj[0] + o.Adj[1] + o.Adj[2])).ToArray();
            }

            // 上界用的静态量：按搜索顺序，每对相连的格的互相加成都算在后定的那格头上（后定的没定时，这对一定还没算进已定部分）
            var maxAdj = new int[n, 3];
            for (int i = 0; i < n; i++) foreach (var o in opts[i]) for (int t = 0; t < 3; t++) maxAdj[i, t] = Math.Max(maxAdj[i, t], o.Adj[t]);
            var ub = new long[n];
            for (int i = 0; i < n; i++)
                foreach (var o in opts[i])
                {
                    long v = 0;
                    if (o.Kind >= 0) { v = o.Own; foreach (int j in nbr[i]) if (j < i) v += (long)cells3[i] * maxAdj[j, o.Kind]; }
                    foreach (int j in nbr[i]) if (j < i) v += (long)cells3[j] * Math.Max(o.Adj[0], Math.Max(o.Adj[1], o.Adj[2]));
                    ub[i] = Math.Max(ub[i], v);
                }
            var sufUb = new long[n + 1];
            for (int i = n - 1; i >= 0; i--) sufUb[i] = sufUb[i + 1] + ub[i];
            var sufLv = new int[n + 1, Math.Max(nk, 1)];
            var sufKind = new bool[n + 1, 3];
            for (int i = n - 1; i >= 0; i--)
            {
                for (int k = 0; k < nk; k++) sufLv[i, k] = sufLv[i + 1, k];
                for (int t = 0; t < 3; t++) sufKind[i, t] = sufKind[i + 1, t];
                foreach (var o in opts[i])
                {
                    foreach (var (k, lv) in o.Eff) sufLv[i, k] = Math.Max(sufLv[i, k], lv);
                    if (o.Kind >= 0) sufKind[i, o.Kind] = true;
                }
            }

            // 先找一个满足全部要求的解：既判断要求做不做得到，也当分支定界的起点（搜索超上限时至少有它）
            var reqs = new List<(bool kind, int idx, int lv)>();
            if (needKinds) for (int t = 0; t < 3; t++) reqs.Add((true, t, 0));
            for (int k = 0; k < nk; k++) if (needLv[k] > 0) reqs.Add((false, k, needLv[k]));
            var seed = Enumerable.Repeat(-1, n).ToArray();
            long seedNodes = 0;
            bool Sat(Opt o, (bool kind, int idx, int lv) r) => r.kind ? o.Kind == r.idx : o.Eff.Any(e => e.key == r.idx && e.lv >= r.lv);
            bool Find()
            {
                if (++seedNodes > 200_000) return false;
                List<(int i, int x)> pickC = null;
                foreach (var r in reqs)
                {
                    bool met = false;
                    for (int i = 0; i < n && !met; i++) met = seed[i] >= 0 && Sat(opts[i][seed[i]], r);
                    if (met) continue;
                    var c = new List<(int, int)>();
                    for (int i = 0; i < n; i++) if (seed[i] < 0) for (int x = 0; x < opts[i].Length; x++) if (Sat(opts[i][x], r)) c.Add((i, x));
                    if (c.Count == 0) return false;
                    if (pickC == null || c.Count < pickC.Count) pickC = c;
                }
                if (pickC == null) return true;
                foreach (var (i, x) in pickC) { seed[i] = x; if (Find()) return true; seed[i] = -1; }
                return false;
            }
            if (!Find()) return null;
            for (int i = 0; i < n; i++) if (seed[i] < 0) seed[i] = 0;
            for (int i = 0; i < n; i++) Picks[ord[i].Slot] = opts[i][seed[i]].P;

            int g = goal == DevGoal.Total ? -1 : (int)goal - 1;
            var chosen = new Opt[n];
            var A = new long[3];
            var kindCnt = new int[3];
            var cnt = new int[Math.Max(nk, 1), 4];
            long changes = 0, cost = 0;
            long best = Evaluate(goal, need, needKinds) ?? long.MinValue;
            int[] bestSel = seed;
            var curSel = new int[n];
            long nodes = 0;
            const long Budget = 3_000_000;
            bool aborted = false;

            int CurLv(int k) => cnt[k, 3] > 0 ? 3 : cnt[k, 2] > 0 ? 2 : cnt[k, 1] > 0 ? 1 : 0;
            long Score(long goalV, long capped, long eff) => goalV * 100_000_000_000_000L + capped * 2_000_000_000L + eff * 10_000_000L - changes * 100_000L - cost;

            void Dfs(int p)
            {
                if (aborted) return;
                if (++nodes > Budget) { aborted = true; return; }
                long cappedNow = 0, room = 0;
                for (int t = 0; t < 3; t++) { long c = Math.Min(A[t], HardCap); cappedNow += c; room += HardCap - c; }
                if (p == n)
                {
                    if (needKinds && (kindCnt[0] == 0 || kindCnt[1] == 0 || kindCnt[2] == 0)) return;
                    long eff = 0;
                    for (int k = 0; k < nk; k++) { int lv = CurLv(k); if (lv < needLv[k]) return; eff += neg[k] ? -lv : lv; }
                    long sc = Score(g < 0 ? 0 : Math.Min(A[g], HardCap), cappedNow, eff);
                    if (sc > best) { best = sc; bestSel = (int[])curSel.Clone(); }
                    return;
                }
                // 可行性：缺的类型 / 效果剩下的格还给得出
                if (needKinds)
                {
                    int miss = 0;
                    for (int t = 0; t < 3; t++) if (kindCnt[t] == 0) { if (!sufKind[p, t]) return; miss++; }
                    if (miss > n - p) return;
                }
                long effUb = 0;
                for (int k = 0; k < nk; k++)
                {
                    int lv = CurLv(k);
                    if (Math.Max(lv, sufLv[p, k]) < needLv[k]) return;
                    effUb += neg[k] ? -lv : Math.Max(lv, sufLv[p, k]);
                }
                // 剩下各格最多还能加多少：已定的邻格按实际设施算，没定的按最大
                long U = 0;
                for (int i = p; i < n; i++)
                {
                    long bi = 0;
                    var nb = nbr[i];
                    foreach (var o in opts[i])
                    {
                        long v = 0;
                        int give = Math.Max(o.Adj[0], Math.Max(o.Adj[1], o.Adj[2]));
                        for (int q = 0; q < nb.Length; q++)
                        {
                            int j = nb[q];
                            if (j >= i) continue;
                            var cj = chosen[j];
                            if (cj != null)
                            {
                                if (o.Kind >= 0) v += (long)cells3[i] * cj.Adj[o.Kind];
                                if (cj.Kind >= 0) v += (long)cells3[j] * o.Adj[cj.Kind];
                            }
                            else
                            {
                                if (o.Kind >= 0) v += (long)cells3[i] * maxAdj[j, o.Kind];
                                v += (long)cells3[j] * give;
                            }
                        }
                        if (o.Kind >= 0) v += o.Own;
                        if (v > bi) bi = v;
                    }
                    U += bi;
                    if (U >= sufUb[p]) { U = sufUb[p]; break; }
                }
                long bound = Score(g < 0 ? 0 : Math.Min(A[g] + U, HardCap), cappedNow + Math.Min(U, room), effUb);
                if (bound <= best) return;

                var oi = opts[p];
                for (int x = 0; x < oi.Length; x++)
                {
                    var o = oi[x];
                    // 放上 o：本格（含已定邻格给的）+ 给已定邻格的
                    long d0 = 0, d1 = 0, d2 = 0;
                    void Add(int t, long v) { if (t == 0) d0 += v; else if (t == 1) d1 += v; else d2 += v; }
                    if (o.Kind >= 0)
                    {
                        long v = o.Own;
                        foreach (int j in nbr[p]) if (chosen[j] != null) v += (long)cells3[p] * chosen[j].Adj[o.Kind];
                        Add(o.Kind, v);
                        kindCnt[o.Kind]++;
                    }
                    foreach (int j in nbr[p]) if (chosen[j] != null && chosen[j].Kind >= 0) Add(chosen[j].Kind, (long)cells3[j] * o.Adj[chosen[j].Kind]);
                    A[0] += d0; A[1] += d1; A[2] += d2;
                    foreach (var (k, lv) in o.Eff) cnt[k, lv]++;
                    if (!o.IsCur) changes++;
                    cost += o.Cost;
                    chosen[p] = o; curSel[p] = x;

                    Dfs(p + 1);

                    chosen[p] = null;
                    cost -= o.Cost;
                    if (!o.IsCur) changes--;
                    foreach (var (k, lv) in o.Eff) cnt[k, lv]--;
                    A[0] -= d0; A[1] -= d1; A[2] -= d2;
                    if (o.Kind >= 0) kindCnt[o.Kind]--;
                    if (aborted) return;
                }
            }
            Dfs(0);
            outc.Nodes += nodes;
            outc.Proven = !aborted;
            for (int i = 0; i < n; i++) Picks[ord[i].Slot] = opts[i][bestSel[i]].P;
            return bestSel;
        }
    }
}
