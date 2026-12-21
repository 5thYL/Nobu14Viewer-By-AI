using System;
using System.Collections.Generic;
using System.Linq;

namespace Nobu14Viewer.Core
{
    /// <summary>
    /// 区块自动规划的求解器：在「每格选一个设施」里找分数最高的，结果是精确最优。
    ///
    /// 关键（来自游戏机制）：第 i 格选设施 f、是 k 类时，它给三项上限的贡献是
    ///   本格：3 × 格数 × (适性 + f 给本格的 + 1) → 第 k 项；
    ///   给邻格：f 给 t 类的加成 × 3 × (相连的 t 类格的格数之和) → 第 t 项。
    /// 只和「自己和相连各格是什么类型」有关，和邻格具体建了什么无关。所以类型一旦定下来，各格选设施互不影响，
    /// 每格各挑最好的就行：要搜的只是类型组合（10 格最多 3^10 = 59,049 种），不是设施组合（约 25^10）。
    ///
    /// 1. 查表：每格对「自己 + 相连各格的类型」的每种情况，预先算好最好的设施和分数。
    /// 2. 深搜类型：一格一格定。每张表再按搜索顺序做成前缀最大（还没定的邻格取最有利的），
    ///    加起来就是这条路最多能拿多少，不超过已有最好的就不往下走。
    /// 3. 封顶：每项超过 9999 不算，分数是凹的，所以对任意 0 ≤ w ≤ 斜率 都有 斜率 × min(x, C) ≤ w·x + (斜率 − w)·C。
    ///    取几组 w 各算一个上界，用最小的；都不会超过 9999 时只有一组，上界就是精确值。
    /// 4. 类型全定、但封顶让「各挑最好的」不一定最优时：先二分出让上界最紧的 w（<see cref="Tighten"/>），还剪不掉才在设施里精确搜。
    ///
    /// 2026-12-21 全部城 × 目标 × 开关 × 随机锚定共 6,408 次，和上一版（桶消去 + 分支定界）分数逐次相同；平均 0.5 ms、最慢约 7 ms（上一版 8.7 / 438 ms）。
    /// </summary>
    public sealed class DevSolver
    {
        /// <summary>一格的一个选项。Pen = 改动 + 费用的扣分；Neg = 各种负面效果的程度（下标 = 效果编号）。</summary>
        public sealed class Opt
        {
            public int Kind, Own, A0, A1, A2;
            public long Pen;
            public int[] Neg;
            public DevPlan.Pick P;
        }

        readonly int _n, _cap;
        readonly bool _needKinds;
        readonly int[] _cells3;
        readonly int[][] _nbr;
        readonly Opt[][] _opts;
        /// <summary>三项每 1 点的分（斜率）、负面效果每级的扣分。</summary>
        readonly long[] _slope;
        readonly long _neg;
        readonly int _nk;

        /// <summary>每格可选的类型（-1 = 不开发）和这一类的选项。</summary>
        readonly int[][] _dom;
        readonly Opt[][][] _byKind;

        // 上界用的权重组：_w[c, t] = 第 t 项的权重，_const[c] = 封顶部分的常数
        int _c;
        long[][] _w;
        long[] _const;

        /// <summary>第 i 格的表：Vars = 自己 + 相连各格（按搜索位置升序）；M[j][c][前 j 格的下标] = 后面的格取最有利时的最大值，M[Vars.Length] 就是原表。</summary>
        sealed class Table
        {
            public int Self;
            public int[] Vars;
            public long[][][] M;
            public Opt[][] Arg;     // Arg[c][下标] = 这种情况下最好的设施
        }
        Table[] _tab;
        /// <summary>第 p 格出现在哪些表的第几个位置。</summary>
        (int tab, int at)[][] _uses;

        public long Best { get; private set; } = long.MinValue;
        public Opt[] BestSel { get; private set; }
        public long Nodes { get; private set; }

        /// <param name="nbr">各格相连的格（下标，按搜索顺序编号）。</param>
        /// <param name="slope">石高 / 商业 / 兵舍每 1 点多少分。</param>
        public DevSolver(int[] cells3, int[][] nbr, Opt[][] opts, long[] slope, bool needKinds, int cap, long neg)
        {
            _n = opts.Length; _cells3 = cells3; _nbr = nbr; _opts = opts; _slope = slope; _needKinds = needKinds; _cap = cap;
            _neg = neg;
            _nk = opts.SelectMany(o => o).Select(o => o.Neg.Length).DefaultIfEmpty(0).Max();
            _dom = opts.Select(oi => oi.Select(o => o.Kind).Distinct().ToArray()).ToArray();
            _byKind = opts.Select((oi, i) => _dom[i].Select(k => oi.Where(o => o.Kind == k).ToArray()).ToArray()).ToArray();
        }

        long Slope(int t) => _slope[t];

        public bool Run()
        {
            if (_needKinds && Enumerable.Range(0, 3).Any(t => !_dom.Any(d => d.Contains(t)))) return false;
            // 每项最多能到多少（上界）：到不了 9999 的不用管封顶
            SetWeights(Enumerable.Range(0, 3).Select(t => Enumerable.Range(0, 3).Select(u => u == t ? 1L : 0L).ToArray()).ToList());
            BuildTables(pen: false);
            var reach = Enumerable.Range(0, 3).Select(t => _tab.Sum(x => x.M[0][t][0]) > _cap).ToArray();

            var full = Enumerable.Range(0, 3).Select(Slope).ToArray();
            var sets = new List<long[]> { full };
            void Add(params (int t, long w)[] ch)
            {
                var s = (long[])full.Clone();
                foreach (var (t, w) in ch) s[t] = w;
                sets.Add(s);
            }
            for (int t = 0; t < 3; t++)
            {
                if (!reach[t]) continue;
                // 这项满了以后，多给它 1 点不值钱，值不值得让出去要和别的项比：所以按别的项的分数档来取
                foreach (long w in full.SelectMany(s => new[] { s / 2, s, 2 * s }).Concat(new[] { 0L }).Where(w => w < full[t]).Distinct()) Add((t, w));
                for (int u = t + 1; u < 3; u++) if (reach[u]) Add((t, 0), (u, 0));
            }
            SetWeights(sets);
            BuildTables();
            _later = new bool[_n + 1, 3];
            for (int p = _n - 1; p >= 0; p--)
                for (int t = 0; t < 3; t++) _later[p, t] = _later[p + 1, t] || _dom[p].Contains(t);
            _idx = new int[_n][];
            for (int f = 0; f < _n; f++) _idx[f] = new int[_tab[f].Vars.Length + 1];
            _sum = new long[_n + 1][];
            for (int p = 0; p <= _n; p++) _sum[p] = new long[_c];
            for (int c = 0; c < _c; c++) _sum[0][c] = _const[c] + _tab.Sum(x => x.M[0][c][0]);
            _sel = new int[_n];
            Dfs(0, new int[3]);
            return BestSel != null;
        }

        void SetWeights(List<long[]> sets)
        {
            _c = sets.Count;
            _w = sets.ToArray();
            _const = sets.Select(s => Enumerable.Range(0, 3).Sum(t => (Slope(t) - s[t]) * _cap)).ToArray();
        }

        // ================= 建表 =================
        /// <param name="pen">false = 不扣改动 / 费用 / 负面（只想知道每项最多能到多少）。</param>
        void BuildTables(bool pen = true)
        {
            _tab = new Table[_n];
            var uses = Enumerable.Range(0, _n).Select(_ => new List<(int, int)>()).ToArray();
            for (int i = 0; i < _n; i++)
            {
                var vars = _nbr[i].Concat(new[] { i }).OrderBy(v => v).ToArray();
                int L = vars.Length, size = 1, self = Array.IndexOf(vars, i);
                foreach (int v in vars) size *= _dom[v].Length;
                var t = new Table { Self = i, Vars = vars, M = new long[L + 1][][], Arg = new Opt[_c][] };
                t.M[L] = new long[_c][];
                for (int c = 0; c < _c; c++) { t.M[L][c] = new long[size]; t.Arg[c] = new Opt[size]; }
                var dig = new int[L];
                for (int ix = 0; ix < size; ix++)
                {
                    long s0 = 0, s1 = 0, s2 = 0;
                    for (int q = 0; q < L; q++)
                    {
                        if (q == self) continue;
                        int k = _dom[vars[q]][dig[q]];
                        if (k == 0) s0 += _cells3[vars[q]]; else if (k == 1) s1 += _cells3[vars[q]]; else if (k == 2) s2 += _cells3[vars[q]];
                    }
                    var os = _byKind[i][dig[self]];
                    for (int c = 0; c < _c; c++)
                    {
                        var w = _w[c];
                        long best = long.MinValue; Opt arg = null;
                        foreach (var o in os)
                        {
                            long v = w[0] * o.A0 * s0 + w[1] * o.A1 * s1 + w[2] * o.A2 * s2;
                            if (o.Kind >= 0) v += w[o.Kind] * o.Own;
                            if (!pen) { if (v > best) best = v; continue; }
                            v -= o.Pen;
                            // 负面效果全城每种只算最重的一处：每格按 1/n 扣，加起来不超过真正要扣的，仍是上界
                            for (int e = 0; e < o.Neg.Length; e++) v -= _neg / _n * o.Neg[e];
                            if (v > best) { best = v; arg = o; }
                        }
                        t.M[L][c][ix] = best; t.Arg[c][ix] = arg;
                    }
                    for (int q = L - 1; q >= 0 && ++dig[q] == _dom[vars[q]].Length; q--) dig[q] = 0;
                }
                // 前缀最大：第一格是最高位，所以去掉最后一格 = 相邻 m 个取最大
                for (int j = L - 1; j >= 0; j--)
                {
                    int m = _dom[vars[j]].Length;
                    size /= m;
                    t.M[j] = new long[_c][];
                    for (int c = 0; c < _c; c++)
                    {
                        var src = t.M[j + 1][c]; var dst = new long[size];
                        for (int ix = 0; ix < size; ix++)
                        {
                            long b = long.MinValue;
                            for (int x = 0; x < m; x++) if (src[ix * m + x] > b) b = src[ix * m + x];
                            dst[ix] = b;
                        }
                        t.M[j][c] = dst;
                    }
                }
                _tab[i] = t;
                for (int q = 0; q < L; q++) uses[vars[q]].Add((i, q));
            }
            _uses = uses.Select(u => u.ToArray()).ToArray();
        }

        // ================= 搜类型 =================
        int[][] _idx;       // _idx[表][j] = 前 j 格定下来的下标
        long[][] _sum;      // _sum[p][c] = 前 p 格定下来后的上界
        int[] _sel;
        bool[,] _later;

        void Dfs(int p, int[] cnt)
        {
            Nodes++;
            if (p == _n) { Leaf(); return; }
            int m = _dom[p].Length;
            var ub = new long[m];
            var rows = new long[m][];
            var from = _sum[p];
            for (int x = 0; x < m; x++)
            {
                int k = _dom[p][x];
                if (k >= 0) cnt[k]++;
                bool ok = true;
                if (_needKinds)
                {
                    int miss = 0;
                    for (int t = 0; t < 3; t++) if (cnt[t] == 0) { miss++; if (!_later[p + 1, t]) ok = false; }
                    if (miss > _n - p - 1) ok = false;
                }
                if (k >= 0) cnt[k]--;
                if (!ok) { ub[x] = long.MinValue; continue; }
                var row = new long[_c];
                for (int c = 0; c < _c; c++) row[c] = from[c];
                foreach (var (f, at) in _uses[p])
                {
                    int i0 = _idx[f][at], i1 = i0 * m + x;
                    long[][] a = _tab[f].M[at], b = _tab[f].M[at + 1];
                    for (int c = 0; c < _c; c++) row[c] += b[c][i1] - a[c][i0];
                }
                long u = long.MaxValue;
                for (int c = 0; c < _c; c++) if (row[c] < u) u = row[c];
                ub[x] = u; rows[x] = row;
            }
            while (true)
            {
                int x = -1;
                for (int y = 0; y < m; y++) if (ub[y] > Best && (x < 0 || ub[y] > ub[x])) x = y;
                if (x < 0) return;
                ub[x] = long.MinValue;
                _sel[p] = x;
                _sum[p + 1] = rows[x];
                foreach (var (f, at) in _uses[p]) _idx[f][at + 1] = _idx[f][at] * m + x;
                int k = _dom[p][x];
                if (k >= 0) cnt[k]++;
                Dfs(p + 1, cnt);
                if (k >= 0) cnt[k]--;
            }
        }

        // ================= 类型全定：选设施 =================
        void Leaf()
        {
            long ub = _sum[_n].Min();
            // 每组权重各自挑最好的设施，都是现成的可行解；有一个正好等于上界就是这组类型的最优
            var sel = new Opt[_n];
            for (int c = 0; c < _c; c++)
            {
                for (int f = 0; f < _n; f++) sel[f] = _tab[f].Arg[c][_idx[f][_tab[f].Vars.Length]];
                Try(sel);
            }
            if (ub <= Best) return;

            // 封顶（或负面效果）让各格不再互不影响：在每格不被压住的设施里精确搜
            var cand = new Cand[_n][];
            for (int i = 0; i < _n; i++)
            {
                long s0 = 0, s1 = 0, s2 = 0;
                foreach (int j in _nbr[i])
                {
                    int k = _dom[j][_sel[j]];
                    if (k == 0) s0 += _cells3[j]; else if (k == 1) s1 += _cells3[j]; else if (k == 2) s2 += _cells3[j];
                }
                var all = _byKind[i][_sel[i]].Select(o => new Cand(o, o.A0 * s0 + (o.Kind == 0 ? o.Own : 0), o.A1 * s1 + (o.Kind == 1 ? o.Own : 0), o.A2 * s2 + (o.Kind == 2 ? o.Own : 0))).ToList();
                cand[i] = all.Where((a, ai) => !all.Where((b, bi) => bi != ai && b.Covers(a) && (!a.Covers(b) || bi < ai)).Any()).ToArray();
            }
            var (w, bound) = Tighten(cand);
            if (bound <= Best) return;

            // 选项多的格先定；后面各格的最大值之和当上界
            var ord = Enumerable.Range(0, _n).OrderByDescending(i => cand[i].Length).ToArray();
            foreach (int i in ord) Array.Sort(cand[i], (x, y) => Value(y, w).CompareTo(Value(x, w)));
            var suf = new long[_n + 1];
            suf[_n] = Const(w);
            for (int q = _n - 1; q >= 0; q--) suf[q] = suf[q + 1] + Value(cand[ord[q]][0], w);
            var pick = new Opt[_n];
            Pick(0, 0);

            void Pick(int q, long sum)
            {
                Nodes++;
                if (q == _n) { Try(pick); return; }
                foreach (var x in cand[ord[q]])
                {
                    long v = sum + Value(x, w);
                    if (v + suf[q + 1] <= Best) return;   // 从大到小排好的，后面的更不行
                    pick[ord[q]] = x.O;
                    Pick(q + 1, v);
                }
            }
        }

        void Try(Opt[] sel)
        {
            long v = Score(sel);
            if (v > Best) { Best = v; BestSel = (Opt[])sel.Clone(); }
        }

        long Const(long[] w) => (Slope(0) - w[0]) * _cap + (Slope(1) - w[1]) * _cap + (Slope(2) - w[2]) * _cap;

        /// <summary>
        /// 类型定了以后，找让上界最紧的一组权重：上界对每个 w 是凸的，斜率 = 这组权重下挑出来的第 t 项 − 9999，
        /// 所以超了就调低、不够就调高，二分（权重跨度从 1 到 10^14，按倍数二分）。途中挑出来的都是可行解，顺便更新最好的。
        /// </summary>
        (long[] w, long bound) Tighten(Cand[][] cand)
        {
            var w = new[] { Slope(0), Slope(1), Slope(2) };
            var pick = new Opt[_n];
            var x = new long[3];
            long Eval()
            {
                long s = Const(w);
                x[0] = x[1] = x[2] = 0;
                for (int i = 0; i < _n; i++)
                {
                    Cand arg = null; long top = long.MinValue;
                    foreach (var a in cand[i]) { long v = Value(a, w); if (v > top) { top = v; arg = a; } }
                    s += top; pick[i] = arg.O;
                    x[0] += arg.V0; x[1] += arg.V1; x[2] += arg.V2;
                }
                Try(pick);
                return s;
            }
            long best = Eval(); var bestW = (long[])w.Clone();
            for (int round = 0; round < 3; round++)
            {
                long before = best;
                for (int t = 0; t < 3; t++)
                {
                    if (cand.Sum(ci => ci.Max(a => t == 0 ? a.V0 : t == 1 ? a.V1 : a.V2)) <= _cap) continue;
                    long lo = 0, hi = Slope(t);
                    while (hi - lo > Math.Max(1, lo >> 8))
                    {
                        w[t] = lo < 16 ? (hi > 64 ? (long)Math.Sqrt((lo + 1) * (double)hi) : (lo + hi) / 2) : (long)Math.Sqrt(lo * (double)hi);
                        if (w[t] <= lo) w[t] = lo + 1;
                        if (w[t] >= hi) w[t] = hi - 1;
                        long v = Eval();
                        if (v < best) { best = v; bestW = (long[])w.Clone(); }
                        if (best <= Best) return (bestW, best);
                        if (x[t] > _cap) hi = w[t]; else lo = w[t];
                    }
                    w = (long[])bestW.Clone();
                }
                if (best == before) break;
            }
            return (bestW, best);
        }

        long Value(Cand a, long[] w)
        {
            long v = w[0] * a.V0 + w[1] * a.V1 + w[2] * a.V2 - a.O.Pen;
            for (int e = 0; e < a.O.Neg.Length; e++) v -= _neg / _n * a.O.Neg[e];
            return v;
        }

        /// <summary>类型定了以后的一个设施：它给三项的贡献都已经是定数。</summary>
        sealed class Cand
        {
            public readonly Opt O;
            public readonly long V0, V1, V2;
            public Cand(Opt o, long v0, long v1, long v2) { O = o; V0 = v0; V1 = v1; V2 = v2; }
            public bool Covers(Cand b)
            {
                if (V0 < b.V0 || V1 < b.V1 || V2 < b.V2 || O.Pen > b.O.Pen) return false;
                for (int e = 0; e < O.Neg.Length; e++) if (O.Neg[e] > b.O.Neg[e]) return false;
                return true;
            }
        }

        /// <summary>真正的分数（同 DevPlan.Evaluate）。</summary>
        long Score(Opt[] sel)
        {
            var x = new long[3];
            var neg = new int[_nk];
            long pen = 0;
            for (int i = 0; i < _n; i++)
            {
                var o = sel[i];
                if (o.Kind >= 0) x[o.Kind] += o.Own;
                foreach (int j in _nbr[i])
                {
                    int k = sel[j].Kind;
                    if (k >= 0) x[k] += (long)_cells3[j] * (k == 0 ? o.A0 : k == 1 ? o.A1 : o.A2);
                }
                pen += o.Pen;
                for (int e = 0; e < o.Neg.Length; e++) if (o.Neg[e] > neg[e]) neg[e] = o.Neg[e];
            }
            long s = -pen - _neg * neg.Sum();
            for (int t = 0; t < 3; t++) s += Slope(t) * Math.Min(x[t], _cap);
            return s;
        }
    }
}
