using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 地面的形状：只跟街道和城下的用地有关，和谁的地、缩放多少都无关，算一次一直用。
    ///
    /// 路两边一定宽度以内、城下的用地都是陆地；同一片陆地上的窄缝补平，被它整个围住的空当也填上（山、湖，走不到但不是海）。
    /// 走陆路到不了的两片不会因此连起来，挨得再近中间也留一道海峡。结果存成「离海岸多远」（里面为正），画的时候在格点之间插值，放多大边都是光滑的。
    /// 每个格点还记着最近的是哪一段路：地归最近的路，两种颜色的分界就在两条路的正中。
    /// </summary>
    sealed class Terrain
    {
        public const float Cell = 512; const float Side = 4750, Heal = 7000, Town = 900, Strait = 2.2f, Trim = 120;
        public readonly int W, H; public readonly float X0, Y0;
        /// <summary>离海岸多远（世界单位，陆地为正）；最近的是哪一段路。</summary>
        public readonly float[] Shore; public readonly int[] Near;
        /// <summary>路拆成的短直线，和它是哪条路的哪一半（路的序号 × 2 + 0 / 1）；只通海路的城自成一座小岛（路的条数 × 2 + 路口在列表里第几个）。</summary>
        public readonly float[] Ax, Ay, Bx, By; public readonly int[] Half;
        /// <summary>填掉的空当有几处、最大的有多少格（测试用）。</summary>
        internal int Holes, Biggest;
        /// <summary>算这一次用了多久，毫秒。</summary>
        internal double Ms;

        internal static Terrain Last => _last;
        static Terrain _last; static long _roads, _towns, _doing;
        /// <summary>
        /// 街道和用地没变就用上次的。只是城下多了几块地，先用旧的，后台算好了再叫 renew 重画，不让界面等；街道换了（换了一局）旧的对不上号，只能当场算。
        /// </summary>
        public static Terrain Of(WorldMap map, List<float[]> towns, Action renew)
        {
            long a = map.Nodes.Count, b = towns.Count; foreach (var r in map.Roads) a = a * 1000003 + (r.Absent ? 0 : r.A * 4099L + r.B * 31 + r.X + r.Y); foreach (var n in map.Nodes) a = a * 31 + n.X + n.Y + (n.Castle >= 0 ? 1 : 0); foreach (var t in towns) b += (long)(t[0] * 31 + t[1] * 7) * 1000003 + t.Length;
            if (_last != null && a == _roads && b == _towns) return _last;
            if (_last == null || a != _roads || renew == null) { _last = new Terrain(map, towns); _roads = a; _towns = b; return _last; }
            if (_doing != b)
            {
                _doing = b; var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                Task.Run(() => { var t = new Terrain(map, towns); ui.BeginInvoke(new Action(() => { if (_doing != b || _roads != a) return; _doing = 0; _last = t; _towns = b; renew(); })); });
            }
            return _last;
        }

        Terrain(WorldMap map, List<float[]> towns)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew(); var node = map.Nodes.ToDictionary(n => n.Id); var roads = Enumerable.Range(0, map.Roads.Count).Where(i => { var r = map.Roads[i]; return !r.Absent && !r.Sea && node.ContainsKey(r.A) && node.ContainsKey(r.B); }).ToList();
            // 走陆路连得到的算一片
            var up = map.Nodes.ToDictionary(n => n.Id, n => n.Id); int Root(int a) { while (up[a] != a) a = up[a] = up[up[a]]; return a; } foreach (var r in map.Roads) if (!r.Sea && node.ContainsKey(r.A) && node.ContainsKey(r.B)) up[Root(r.A)] = Root(r.B);   // 这局没有的捷径也说明是连着的陆地
            var ax = new List<float>(); var ay = new List<float>(); var bx = new List<float>(); var by = new List<float>(); var half = new List<int>(); var isle = new List<int>();
            var meet = new Dictionary<(double, double), List<int>>(); void Meet(double x, double y, int i) { if (!meet.TryGetValue((x, y), out var l)) meet[(x, y)] = l = new List<int>(); l.Add(i); }
            foreach (int i in roads)
            {
                var r = map.Roads[i]; MapNode a = node[r.A], b = node[r.B]; double kx = 2.0 * r.X - (a.X + b.X) / 2.0, ky = 2.0 * r.Y - (a.Y + b.Y) / 2.0; int n = 2 * Math.Max(1, (int)Math.Ceiling(r.Len / 2400.0)); double px = a.X, py = a.Y;
                for (int s = 1; s <= n; s++)
                {
                    double u = (double)s / n, w = 1 - u, x = s == n ? b.X : w * w * a.X + 2 * u * w * kx + u * u * b.X, y = s == n ? b.Y : w * w * a.Y + 2 * u * w * ky + u * u * b.Y;
                    // 两头各缩一点点：拐弯外侧的地离两段路一样远，缩了才分得出归谁，分界正好是角平分线
                    double len = Math.Max(1, Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py))), c = Math.Min(0.2, Trim / len), tx = (x - px) * c, ty = (y - py) * c; Meet(px, py, ax.Count); Meet(x, y, ax.Count);
                    ax.Add((float)(px + tx)); ay.Add((float)(py + ty)); bx.Add((float)(x - tx)); by.Add((float)(y - ty)); half.Add(2 * i + (2 * s <= n ? 0 : 1)); isle.Add(Root(r.A)); px = x; py = y;
                }
            }
            var dry0 = new HashSet<int>(roads.SelectMany(i => new[] { map.Roads[i].A, map.Roads[i].B }));
            for (int i = 0; i < map.Nodes.Count; i++) { var n = map.Nodes[i]; if (n.Castle < 0 || dry0.Contains(n.Id)) continue; Meet(n.X, n.Y, ax.Count); ax.Add(n.X); ay.Add(n.Y); bx.Add(n.X); by.Add(n.Y); half.Add(2 * map.Roads.Count + i); isle.Add(Root(n.Id)); }
            Ax = ax.ToArray(); Ay = ay.ToArray(); Bx = bx.ToArray(); By = by.ToArray(); Half = half.ToArray(); if (Half.Length == 0) { W = H = 0; Shore = new float[0]; Near = new int[0]; return; }
            float pad = Side + Heal + 6 * Cell; X0 = Math.Min(Ax.Min(), Bx.Min()) - pad; Y0 = Math.Min(Ay.Min(), By.Min()) - pad; W = (int)((Math.Max(Ax.Max(), Bx.Max()) + pad - X0) / Cell) + 1; H = (int)((Math.Max(Ay.Max(), By.Max()) + pad - Y0) / Cell) + 1;

            var touch = new int[Half.Length][]; { var l = new HashSet<int>[Half.Length]; for (int i = 0; i < l.Length; i++) l[i] = new HashSet<int>(); foreach (var m in meet.Values) foreach (int i in m) foreach (int j in m) if (i != j) l[i].Add(j); for (int i = 0; i < l.Length; i++) touch[i] = l[i].ToArray(); }

            // 每个格点最近的路
            var seg = Fill(W * H, -1);
            for (int i = 0; i < Half.Length; i++) { int n = 1 + (int)(Math.Max(Math.Abs(Bx[i] - Ax[i]), Math.Abs(By[i] - Ay[i])) / Cell * 1.5f); for (int s = 0; s <= n; s++) { float u = (float)s / n; seg[At(Ax[i] + (Bx[i] - Ax[i]) * u, Ay[i] + (By[i] - Ay[i]) * u)] = i; } }
            var from = Closest(i => seg[i] >= 0); var near = Near = new int[W * H]; var far = new float[W * H];
            Parallel.For(0, H, y =>
            {
                for (int x = 0, i = y * W; x < W; x++, i++)
                {
                    int best = seg[from[i]]; float d = Away(best, X(x), Y(y));
                    // 种子落在格子里，差半格：旁边几格记的也比一比
                    for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++) { int qx = x + dx, qy = y + dy; if (qx < 0 || qy < 0 || qx >= W || qy >= H) continue; int k = seg[from[qy * W + qx]]; if (k == best) continue; float e = Away(k, X(x), Y(y)); if (e < d) { d = e; best = k; } }
                    for (int again = 0; again < 3; again++) { int was = best; foreach (int k in touch[was]) { float e = Away(k, X(x), Y(y)); if (e < d) { d = e; best = k; } } if (best == was) break; }   // 接在同一个路口上的都比一比
                    near[i] = best; far[i] = (float)Math.Sqrt(d);
                }
            });

            // 路边和城下
            var land = new bool[W * H]; for (int i = 0; i < land.Length; i++) land[i] = far[i] < Side;
            var town = new bool[W * H]; foreach (var t in towns) Cover(t, town); if (town.Any(b => b)) { var c = Closest(i => town[i]); float lim = Town / Cell; for (int i = 0; i < land.Length; i++) if (!land[i] && Dist2(i, c[i]) < lim * lim) land[i] = true; }
            // 补窄缝：往外长一圈再缩回来；两片陆地之间的中线不许长过去
            var grown = Closest(i => land[i]); var wide = new bool[W * H]; float g2 = Heal / Cell * (Heal / Cell);
            Parallel.For(1, H - 1, y => { for (int x = 1; x < W - 1; x++) { int i = y * W + x, me = isle[near[i]]; wide[i] = Dist2(i, grown[i]) < g2 && isle[near[i + 1]] == me && isle[near[i - 1]] == me && isle[near[i + W]] == me && isle[near[i - W]] == me; } });
            var back = Closest(i => !wide[i]); for (int i = 0; i < land.Length; i++) if (wide[i] && Dist2(i, back[i]) >= g2) land[i] = true;
            // 填空当：从外面淹不到、四周都是同一片陆地的
            var mark = new int[W * H]; var q = new Stack<int>(); int Flood(int at, int no, HashSet<int> shores)
            {
                int n = 0; q.Push(at); mark[at] = no;
                while (q.Count > 0) { int i = q.Pop(), x = i % W, y = i / W; n++; if (x > 0) Go(i - 1); if (x < W - 1) Go(i + 1); if (y > 0) Go(i - W); if (y < H - 1) Go(i + W); }
                return n;
                void Go(int j) { if (land[j]) { shores?.Add(isle[near[j]]); return; } if (mark[j] != 0) return; mark[j] = no; q.Push(j); }
            }
            Flood(0, 1, null); var fill = new HashSet<int>(); int next = 2;
            for (int i = 0; i < land.Length; i++) if (!land[i] && mark[i] == 0) { var shores = new HashSet<int>(); int no = next++, n = Flood(i, no, shores); if (shores.Count == 1) { fill.Add(no); Holes++; Biggest = Math.Max(Biggest, n); } }
            if (fill.Count > 0) for (int i = 0; i < land.Length; i++) if (!land[i] && fill.Contains(mark[i])) land[i] = true;

            // 两片陆地挨着的地方留一道海峡
            var rift = new bool[W * H]; Parallel.For(1, H, y => { for (int x = 1; x < W; x++) { int i = y * W + x, me = isle[near[i]]; rift[i] = isle[near[i - 1]] != me || isle[near[i - W]] != me; } });
            if (rift.Any(b => b)) { var c = Closest(i => rift[i]); for (int i = 0; i < land.Length; i++) if (land[i] && Dist2(i, c[i]) < Strait * Strait) land[i] = false; }

            // 离海岸多远，再抹匀格子留下的台阶
            var sea = Closest(i => !land[i]); var dry = Closest(i => land[i]); var h = new float[W * H]; for (int i = 0; i < h.Length; i++) h[i] = Math.Max(-20, Math.Min(20, land[i] ? (float)Math.Sqrt(Dist2(i, sea[i])) - 0.5f : 0.5f - (float)Math.Sqrt(Dist2(i, dry[i])))) * Cell;
            for (int n = 0; n < 3; n++) h = Soften(h); Shore = h; Ms = sw.Elapsed.TotalMilliseconds;
        }
        static int[] Fill(int n, int v) { var a = new int[n]; for (int i = 0; i < n; i++) a[i] = v; return a; }
        float X(int x) => X0 + (x + 0.5f) * Cell; float Y(int y) => Y0 + (y + 0.5f) * Cell;
        int At(float x, float y) => Math.Max(0, Math.Min(H - 1, (int)((y - Y0) / Cell))) * W + Math.Max(0, Math.Min(W - 1, (int)((x - X0) / Cell)));
        float Dist2(int a, int b) { float dx = a % W - b % W, dy = a / W - b / W; return dx * dx + dy * dy; }
        /// <summary>一点离第 i 段路多远，平方。</summary>
        public float Away(int i, float x, float y)
        {
            float ax = Ax[i], ay = Ay[i], dx = Bx[i] - ax, dy = By[i] - ay, l2 = dx * dx + dy * dy, t = l2 > 0 ? ((x - ax) * dx + (y - ay) * dy) / l2 : 0; t = t < 0 ? 0 : t > 1 ? 1 : t; ax += t * dx - x; ay += t * dy - y; return ax * ax + ay * ay;
        }
        /// <summary>同上，另给出从那段路指向这一点的方向（单位长）。</summary>
        public float Away(int i, float x, float y, out float ux, out float uy)
        {
            float ax = Ax[i], ay = Ay[i], dx = Bx[i] - ax, dy = By[i] - ay, l2 = dx * dx + dy * dy, t = l2 > 0 ? ((x - ax) * dx + (y - ay) * dy) / l2 : 0; t = t < 0 ? 0 : t > 1 ? 1 : t; ux = x - ax - t * dx; uy = y - ay - t * dy;
            float d = (float)Math.Sqrt(ux * ux + uy * uy); if (d > 0) { ux /= d; uy /= d; } return d;
        }
        /// <summary>多边形盖住的格子。</summary>
        void Cover(float[] p, bool[] on)
        {
            float lo = float.MaxValue, hi = float.MinValue; for (int i = 1; i < p.Length; i += 2) { lo = Math.Min(lo, p[i]); hi = Math.Max(hi, p[i]); }
            for (int y = Math.Max(0, (int)((lo - Y0) / Cell)); y <= Math.Min(H - 1, (int)((hi - Y0) / Cell)); y++)
            {
                float py = Y(y); var cut = new List<float>(); for (int i = 0, j = p.Length - 2; i < p.Length; j = i, i += 2) if (p[i + 1] > py != p[j + 1] > py) cut.Add(p[i] + (py - p[i + 1]) / (p[j + 1] - p[i + 1]) * (p[j] - p[i])); cut.Sort();
                for (int k = 0; k + 1 < cut.Count; k += 2) for (int x = Math.Max(0, (int)Math.Ceiling((cut[k] - X0) / Cell - 0.5f)); x < W && X(x) <= cut[k + 1]; x++) on[y * W + x] = true;
            }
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
        /// <summary>这一点离海岸多远（测试用）。</summary>
        internal float ShoreAt(float x, float y) => Shore[At(x, y)];
        /// <summary>和上下左右按 1-2-1 匀一匀。</summary>
        float[] Soften(float[] a)
        {
            int w = W; var t = new float[a.Length]; var o = new float[a.Length];
            Parallel.For(0, H, y => { int b = y * w; for (int x = 0; x < w; x++) t[b + x] = (a[b + Math.Max(0, x - 1)] + 2 * a[b + x] + a[b + Math.Min(w - 1, x + 1)]) / 4; });
            Parallel.For(0, H, y => { int b = y * w, u = Math.Max(0, y - 1) * w, d = Math.Min(H - 1, y + 1) * w; for (int x = 0; x < w; x++) o[b + x] = (t[u + x] + 2 * t[b + x] + t[d + x]) / 4; });
            return o;
        }
    }

    /// <summary>地面上了颜色：每一半路一种颜色。Block 是 8×8 格一块，整块同色的记下颜色，画的时候不用逐点问。</summary>
    sealed class Soil
    {
        public const int Size = 8, Mixed = -1, Empty = -2;
        public readonly Terrain T; public readonly uint[] Paint; public readonly int[] Of; public readonly int Bw, Bh; public readonly int[] Block;
        /// <param name="half">每一半路是第几种颜色。</param>
        public Soil(Terrain t, uint[] paint, int[] half)
        {
            T = t; Paint = paint.Select(p => p | 0xFF000000u).ToArray(); Of = t.Half.Select(h => half[h]).ToArray(); Bw = (t.W + Size - 1) / Size; Bh = (t.H + Size - 1) / Size; Block = new int[Bw * Bh];
            Parallel.For(0, Bh, by =>
            {
                for (int bx = 0; bx < Bw; bx++)
                {
                    int one = Empty; for (int y = Math.Max(0, by * Size - 1); y <= Math.Min(t.H - 1, by * Size + Size) && one != Mixed; y++) for (int x = Math.Max(0, bx * Size - 1); x <= Math.Min(t.W - 1, bx * Size + Size); x++) { int i = y * t.W + x; if (t.Shore[i] < -2 * Terrain.Cell) continue; int c = Of[t.Near[i]]; if (one == Empty) one = c; else if (one != c) { one = Mixed; break; } }
                    Block[by * Bw + bx] = one;
                }
            });
        }
    }
}
