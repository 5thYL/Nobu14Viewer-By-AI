using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 地面的形状：海岸和领地的边都是游戏自己的线（WorldMap.Borders），和谁的地、缩放多少都无关，算一次一直用。
    ///
    /// 每个格点记四样：离海岸多远（陆地为正）、是哪块领地、离领地的边多远、自己领地里最近的是哪一段路。画的时候在格点之间插值，放多大边都是光滑的。
    /// 一块领地里有几座城，地归领地里最近的那段路，两种颜色的分界就在两条路的正中；颜色出不了领地的边。
    /// 游戏没画边的几座小岛（佐渡、天草、小豆岛、能島）按岛上的路推：路两边一定宽度是陆地，窄缝补平，离真海岸太近的让开一道海峡。
    /// </summary>
    sealed class Terrain
    {
        public const float Cell = 512; const float Side = 3600, Heal = 6000, Strait = 1200, Trim = 120, Rough = 150; const int Reach = 20;
        public readonly int W, H; public readonly float X0, Y0;
        /// <summary>离海岸多远（世界单位，陆地为正）；离领地的边多远（同上，总是正的，远处封顶）。</summary>
        public readonly float[] Shore, Edge;
        /// <summary>哪块领地（海里的格点算离它最近的那块）；自己领地里最近的是哪一段路。</summary>
        public readonly int[] Area, Near;
        /// <summary>路拆成的短直线，和它是哪条路的哪一半（路的序号 × 2 + 0 / 1）；只通海路的城和小岛自成一段（路的条数 × 2 + 路口在列表里第几个）。</summary>
        public readonly float[] Ax, Ay, Bx, By; public readonly int[] Half;
        /// <summary>按路推出来的小岛上有几个路口；算这一次用了多久，毫秒（测试用）。</summary>
        internal int Lone; internal double Ms;

        internal static Terrain Last => _last;
        static Terrain _last; static long _key;
        /// <summary>街道和边都没变就用上次的（同一局里不会变）。</summary>
        public static Terrain Of(WorldMap map)
        {
            long a = map.Nodes.Count; foreach (var r in map.Roads) a = a * 1000003 + (r.Absent ? 0 : r.A * 4099L + r.B * 31 + r.X + r.Y + r.Way.P.Length); foreach (var n in map.Nodes) a = a * 31 + n.X + n.Y + n.Area + (n.Castle >= 0 ? 1 : 0); foreach (var b in map.Borders) a = a * 31 + b.A * 77 + b.B + b.P[0] + b.P.Length;
            if (_last == null || a != _key) { _last = new Terrain(map); _key = a; }
            return _last;
        }

        Terrain(WorldMap map)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew(); var nodes = map.Nodes; var node = nodes.ToDictionary(n => n.Id);
            if (nodes.Count == 0) { Shore = Edge = Ax = Ay = Bx = By = new float[0]; Area = Near = Half = new int[0]; return; }
            float pad = (Reach + 4) * Cell; IEnumerable<int> All(int k) => nodes.Select(n => k == 0 ? n.X : n.Y).Concat(map.Borders.SelectMany(b => b.P.Where((_, i) => i % 2 == k)));
            X0 = All(0).Min() - pad; Y0 = All(1).Min() - pad; W = (int)((All(0).Max() + pad - X0) / Cell) + 1; H = (int)((All(1).Max() + pad - Y0) / Cell) + 1;

            // 游戏的线：围住的是哪块领地，离海岸、离边多远
            var area = Area = Fill(W * H, -1); var shore = Shore = new float[W * H]; var edge = Edge = new float[W * H]; const float far = Reach * Cell; for (int i = 0; i < edge.Length; i++) shore[i] = edge[i] = far;
            foreach (var g in map.Borders.SelectMany(b => b.B < 0 ? new[] { (k: b.A, b) } : new[] { (k: b.A, b), (k: b.B, b) }).GroupBy(z => z.k, z => z.b.P)) Cover(g.ToList(), g.Key);
            foreach (var b in map.Borders) for (int i = 0; i + 3 < b.P.Length; i += 2) Stamp(b.B < 0 ? shore : edge, b.P[i], b.P[i + 1], b.P[i + 2], b.P[i + 3]);
            for (int i = 0; i < shore.Length; i++) if (area[i] < 0) shore[i] = -shore[i];

            // 边以外的陆上路口：游戏没画边的小岛
            var lone = new HashSet<int>(nodes.Where(n => !n.Sea && shore[At(n.X, n.Y)] < -1.5f * Cell).Select(n => n.Id)); Lone = lone.Count;

            // 路拆成短直线
            var ax = new List<float>(); var ay = new List<float>(); var bx = new List<float>(); var by = new List<float>(); var half = new List<int>(); var home = new List<int>(); var isle = new List<int>(); var used = new HashSet<int>();
            void Put(double x0, double y0, double x1, double y1, int h, MapNode n) { if (lone.Contains(n.Id)) isle.Add(ax.Count); ax.Add((float)x0); ay.Add((float)y0); bx.Add((float)x1); by.Add((float)y1); half.Add(h); home.Add(n.Area); }
            for (int i = 0; i < map.Roads.Count; i++)
            {
                var r = map.Roads[i]; if (r.Absent || r.Sea || !node.TryGetValue(r.A, out var a) || !node.TryGetValue(r.B, out var b)) continue; used.Add(r.A); used.Add(r.B);
                // 真实走向，略去偏不到 Rough 的弯；走到一半换成归 B 那头
                var p = r.Way.P; var on = Enumerable.Range(0, r.Way.Keep.Length).Where(k => r.Way.Keep[k] >= Rough).ToArray(); double Leg(int k) => Math.Sqrt(Math.Pow(p[2 * on[k]] - p[2 * on[k - 1]], 2) + Math.Pow(p[2 * on[k] + 1] - p[2 * on[k - 1] + 1], 2)); double mid = Enumerable.Range(1, on.Length - 1).Sum(Leg) / 2, gone = 0;
                for (int k = 1; k < on.Length; k++)
                {
                    double x0 = p[2 * on[k - 1]], y0 = p[2 * on[k - 1] + 1], x1 = p[2 * on[k]], y1 = p[2 * on[k] + 1], len = Leg(k); if (len < 1) continue; double cut = (mid - gone) / len; gone += len;
                    // 换手的地方两头各缩一点点：那里的地离两段一样远，缩了才分得出归谁
                    if (cut >= 1) Put(x0, y0, x1, y1, 2 * i, a); else if (cut <= 0) Put(x0, y0, x1, y1, 2 * i + 1, b);
                    else { double q = Math.Min(Trim / len, 0.2 * Math.Min(cut, 1 - cut)), u = cut - q, v = cut + q; Put(x0, y0, x0 + (x1 - x0) * u, y0 + (y1 - y0) * u, 2 * i, a); Put(x0 + (x1 - x0) * v, y0 + (y1 - y0) * v, x1, y1, 2 * i + 1, b); }
                }
            }
            for (int i = 0; i < nodes.Count; i++) { var n = nodes[i]; if ((n.Castle >= 0 || lone.Contains(n.Id)) && !used.Contains(n.Id)) Put(n.X, n.Y, n.X, n.Y, 2 * map.Roads.Count + i, n); }
            Ax = ax.ToArray(); Ay = ay.ToArray(); Bx = bx.ToArray(); By = by.ToArray(); Half = half.ToArray(); Near = new int[W * H];

            if (isle.Count > 0) Islands(isle, home);
            // 海里的格点算最近的那块领地的：海岸上的像素要在格点之间插值
            var from = Closest(i => shore[i] > 0 && area[i] >= 0); var was = (int[])area.Clone(); for (int i = 0; i < area.Length; i++) if (shore[i] <= 0) area[i] = was[from[i]];

            // 每个格点在自己领地里最近的路
            var own = Enumerable.Range(0, Half.Length).ToLookup(i => home[i]).ToDictionary(g => g.Key, g => g.ToArray()); var any = Enumerable.Range(0, Half.Length).ToArray(); var near = Near;
            Parallel.For(0, H, y =>
            {
                for (int x = 0, i = y * W; x < W; x++, i++)
                {
                    if (shore[i] < -3 * Cell) continue; if (!own.TryGetValue(area[i], out var l)) l = any;
                    float d = float.MaxValue; int best = 0; foreach (int k in l) { float e = Away(k, X(x), Y(y)); if (e < d) { d = e; best = k; } } near[i] = best;
                }
            });
            Ms = sw.Elapsed.TotalMilliseconds;
        }

        /// <summary>没有边的小岛：路边算陆地，往外长一圈再缩回来补平窄缝，抹匀，再和真海岸隔开。</summary>
        void Islands(List<int> isle, List<int> home)
        {
            var near = Fill(W * H, -1); var d2 = new float[W * H]; for (int i = 0; i < d2.Length; i++) d2[i] = float.MaxValue; int r = (int)((Side + Heal) / Cell) + 3;
            foreach (int k in isle)
            {
                int x0 = Math.Max(0, (int)((Math.Min(Ax[k], Bx[k]) - X0) / Cell) - r), x1 = Math.Min(W - 1, (int)((Math.Max(Ax[k], Bx[k]) - X0) / Cell) + r), y0 = Math.Max(0, (int)((Math.Min(Ay[k], By[k]) - Y0) / Cell) - r), y1 = Math.Min(H - 1, (int)((Math.Max(Ay[k], By[k]) - Y0) / Cell) + r);
                for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) { int i = y * W + x; float e = Away(k, X(x), Y(y)); if (e < d2[i]) { d2[i] = e; near[i] = k; } }
            }
            var grown = Closest(i => near[i] < 0 || d2[i] >= (Side + Heal) * (Side + Heal)); float h2 = Heal / Cell * (Heal / Cell); var land = new bool[W * H]; for (int i = 0; i < land.Length; i++) land[i] = near[i] >= 0 && Dist2(i, grown[i]) >= h2;
            var sea = Closest(i => !land[i]); var dry = Closest(i => land[i]); var h = new float[W * H]; for (int i = 0; i < h.Length; i++) h[i] = Math.Max(-Reach, Math.Min(Reach, land[i] ? (float)Math.Sqrt(Dist2(i, sea[i])) - 0.5f : 0.5f - (float)Math.Sqrt(Dist2(i, dry[i])))) * Cell;
            for (int n = 0; n < 3; n++) h = Soften(h);
            for (int i = 0; i < h.Length; i++) { float v = Math.Min(h[i], -Shore[i] - Strait); if (v <= Shore[i]) continue; Shore[i] = v; if (v > 0) Area[i] = home[near[i]]; }
        }

        static int[] Fill(int n, int v) { var a = new int[n]; for (int i = 0; i < n; i++) a[i] = v; return a; }
        float X(int x) => X0 + (x + 0.5f) * Cell; float Y(int y) => Y0 + (y + 0.5f) * Cell;
        int At(float x, float y) => Math.Max(0, Math.Min(H - 1, (int)((y - Y0) / Cell))) * W + Math.Max(0, Math.Min(W - 1, (int)((x - X0) / Cell)));
        float Dist2(int a, int b) { float dx = a % W - b % W, dy = a / W - b / W; return dx * dx + dy * dy; }
        static float Away(float ax, float ay, float bx, float by, float x, float y)
        {
            float dx = bx - ax, dy = by - ay, l2 = dx * dx + dy * dy, t = l2 > 0 ? ((x - ax) * dx + (y - ay) * dy) / l2 : 0; t = t < 0 ? 0 : t > 1 ? 1 : t; ax += t * dx - x; ay += t * dy - y; return ax * ax + ay * ay;
        }
        /// <summary>一点离第 i 段路多远，平方。</summary>
        float Away(int i, float x, float y) => Away(Ax[i], Ay[i], Bx[i], By[i], x, y);
        /// <summary>一点离第 i 段路多远，另给出从那段路指向这一点的方向（单位长）。</summary>
        public float Away(int i, float x, float y, out float ux, out float uy)
        {
            float ax = Ax[i], ay = Ay[i], dx = Bx[i] - ax, dy = By[i] - ay, l2 = dx * dx + dy * dy, t = l2 > 0 ? ((x - ax) * dx + (y - ay) * dy) / l2 : 0; t = t < 0 ? 0 : t > 1 ? 1 : t; ux = x - ax - t * dx; uy = y - ay - t * dy;
            float d = (float)Math.Sqrt(ux * ux + uy * uy); if (d > 0) { ux /= d; uy /= d; } return d;
        }
        /// <summary>几条线围住的格子记成领地 k（线首尾相接就行，次序、方向不论）。</summary>
        void Cover(List<int[]> lines, int k)
        {
            var cut = new List<float>[H];
            foreach (var p in lines) for (int i = 0; i + 3 < p.Length; i += 2)
            {
                float ax = p[i], ay = p[i + 1], bx = p[i + 2], by = p[i + 3]; if (ay > by) { float z = ax; ax = bx; bx = z; z = ay; ay = by; by = z; }
                for (int y = Math.Max(0, (int)Math.Ceiling((ay - Y0) / Cell - 0.5f)); y < H && Y(y) < by; y++) if (Y(y) >= ay) (cut[y] ?? (cut[y] = new List<float>())).Add(ax + (Y(y) - ay) / (by - ay) * (bx - ax));
            }
            for (int y = 0; y < H; y++) if (cut[y] is List<float> c) { c.Sort(); for (int i = 0; i + 1 < c.Count; i += 2) for (int x = Math.Max(0, (int)Math.Ceiling((c[i] - X0) / Cell - 0.5f)); x < W && X(x) < c[i + 1]; x++) Area[y * W + x] = k; }
        }
        /// <summary>一小段线：附近的格点记下离它多远。</summary>
        void Stamp(float[] to, float ax, float ay, float bx, float by)
        {
            int x0 = Math.Max(0, (int)((Math.Min(ax, bx) - X0) / Cell) - Reach), x1 = Math.Min(W - 1, (int)((Math.Max(ax, bx) - X0) / Cell) + Reach), y0 = Math.Max(0, (int)((Math.Min(ay, by) - Y0) / Cell) - Reach), y1 = Math.Min(H - 1, (int)((Math.Max(ay, by) - Y0) / Cell) + Reach);
            for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) { float d = Away(ax, ay, bx, by, X(x), Y(y)); int i = y * W + x; if (d < to[i] * to[i]) to[i] = (float)Math.Sqrt(d); }
        }
        /// <summary>每个格子最近的那个 on 格子是谁（准确的直线距离）：先在每一列里找最近的，再逐行取下包络。</summary>
        int[] Closest(Func<int, bool> on)
        {
            int w = W, hh = H; var row = new int[w * hh]; const int none = 1 << 14;
            Parallel.For(0, w, x =>
            {
                int last = -none; for (int y = 0, i = x; y < hh; y++, i += w) { if (on(i)) last = y; row[i] = last; }
                last = 2 * none; for (int y = hh - 1, i = x + (hh - 1) * w; y >= 0; y--, i -= w) { if (row[i] == y) last = y; else if (last - y < y - row[i]) row[i] = last; }
            });
            var o = new int[w * hh];
            Parallel.For(0, hh, () => (new int[w], new float[w + 1]), (y, _, pad) =>
            {
                var (v, z) = pad; int k = -1, b = y * w; float F(int x) { float d = row[b + x] - y; return d * d; }
                for (int x = 0; x < w; x++)
                {
                    if (row[b + x] < 0 || row[b + x] >= hh) continue; float s = float.NegativeInfinity;
                    while (k >= 0) { int u = v[k]; s = (F(x) + (float)x * x - F(u) - (float)u * u) / (2f * (x - u)); if (s > z[k]) break; k--; s = float.NegativeInfinity; }
                    k++; v[k] = x; z[k] = s; z[k + 1] = float.PositiveInfinity;
                }
                for (int x = 0, j = 0; x < w; x++) { while (j < k && z[j + 1] < x) j++; o[b + x] = k < 0 ? 0 : row[b + v[j]] * w + v[j]; }
                return pad;
            }, _ => { });
            return o;
        }
        /// <summary>这一点离海岸多远、在哪块领地（海里 = -1）（测试用）。</summary>
        internal float ShoreAt(float x, float y) => Shore[At(x, y)]; internal int AreaAt(float x, float y) { int i = At(x, y); return Shore[i] > 0 ? Area[i] : -1; }
        /// <summary>和上下左右按 1-2-1 匀一匀。</summary>
        float[] Soften(float[] a)
        {
            int w = W; var t = new float[a.Length]; var o = new float[a.Length];
            Parallel.For(0, H, y => { int b = y * w; for (int x = 0; x < w; x++) t[b + x] = (a[b + Math.Max(0, x - 1)] + 2 * a[b + x] + a[b + Math.Min(w - 1, x + 1)]) / 4; });
            Parallel.For(0, H, y => { int b = y * w, u = Math.Max(0, y - 1) * w, d = Math.Min(H - 1, y + 1) * w; for (int x = 0; x < w; x++) o[b + x] = (t[u + x] + 2 * t[b + x] + t[d + x]) / 4; });
            return o;
        }
    }

    /// <summary>哪块地归哪座城：只跟这次读到的数据有关，换图层、筛选都不变，算一次。</summary>
    sealed class Holding
    {
        public const int Size = 8;
        public readonly Terrain T; public readonly int[] Of; public readonly int Bw, Bh;
        /// <summary>每 8×8 格里碰到哪几座城的地；null = 全在海里，空 = 压着领地的边。</summary>
        public readonly int[][] Touch;
        static readonly int[] Edge = new int[0];
        /// <param name="half">每一半路归第几座城。</param>
        public Holding(Terrain t, int[] half)
        {
            T = t; Of = t.Half.Select(h => half[h]).ToArray(); Bw = (t.W + Size - 1) / Size; Bh = (t.H + Size - 1) / Size; Touch = new int[Bw * Bh][];
            Parallel.For(0, Bh, by =>
            {
                var few = new List<int>();
                for (int bx = 0; bx < Bw; bx++)
                {
                    few.Clear(); bool edge = false;
                    for (int y = Math.Max(0, by * Size - 1); y <= Math.Min(t.H - 1, by * Size + Size) && !edge; y++)
                        for (int x = Math.Max(0, bx * Size - 1); x <= Math.Min(t.W - 1, bx * Size + Size); x++)
                        {
                            int i = y * t.W + x; if (t.Shore[i] < -2 * Terrain.Cell) continue; if (t.Edge[i] < Terrain.Cell) { edge = true; break; }
                            int c = Of[t.Near[i]]; if (!few.Contains(c)) few.Add(c);
                        }
                    Touch[by * Bw + bx] = edge ? Edge : few.Count == 0 ? null : few.ToArray();
                }
            });
        }
    }

    /// <summary>
    /// 上好色的地面：每一段路周围是第几种颜色，再按 8×8 格一块块记下「这一块全是一种颜色」（−1 = 有分界或领地的边，−2 = 全在海里）。
    /// 大部分地方一块就是一种颜色，画的时候整块填。
    /// </summary>
    sealed class Soil
    {
        public const int Size = Holding.Size, Mixed = -1, Empty = -2;
        public readonly Terrain T; public readonly uint[] Paint; public readonly int[] Of; public readonly int Bw, Bh; public readonly int[] Block;
        /// <param name="tone">每座城的地是什么颜色。</param>
        public Soil(Holding h, uint[] tone)
        {
            var paint = new List<uint>(); var no = new Dictionary<uint, int>(); var pot = new int[tone.Length];
            for (int i = 0; i < tone.Length; i++) { if (!no.TryGetValue(tone[i], out int k)) { no[tone[i]] = k = paint.Count; paint.Add(tone[i] | 0xFF000000u); } pot[i] = k; }
            T = h.T; Paint = paint.ToArray(); Bw = h.Bw; Bh = h.Bh; Of = new int[h.Of.Length]; for (int i = 0; i < Of.Length; i++) Of[i] = pot[h.Of[i]];
            Block = new int[h.Touch.Length];
            for (int i = 0; i < Block.Length; i++)
            {
                var few = h.Touch[i]; if (few == null) { Block[i] = Empty; continue; } if (few.Length == 0) { Block[i] = Mixed; continue; }
                int one = pot[few[0]]; for (int j = 1; j < few.Length; j++) if (pot[few[j]] != one) { one = Mixed; break; } Block[i] = one;
            }
        }
    }
}
