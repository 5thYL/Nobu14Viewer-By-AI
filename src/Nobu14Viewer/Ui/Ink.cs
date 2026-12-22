using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 地图专用的光栅化：整幅画面每一帧从头画，不到一帧的工夫，所以不用先烘成图再挪、再拉伸，任何缩放、任何时候都是清楚的。
    ///
    /// WPF 的软件渲染把什么都当成任意形状的路径，一幅要几十毫秒。地图上其实只有几样东西：粗细一致的线（地面也是粗线铺的）、圆、方、菱形、
    /// 区块的多边形、现成的字。前几样都能直接算出「像素中心离它多远」，覆盖多少就是多少：中间整段填满，只有边上一两个像素要算。
    /// 地面最费：几千段几十像素粗的线互相叠着，照着一段段填，同一个像素要填七八遍。所以地面按 8×8 的小格算（Land）：先看整格是不是都在某一段里，
    /// 是就只填一次，被它盖住的都不看；只有边界上的格子才逐个像素求距离。
    ///
    /// 用法：Begin → 按从下到上的次序往里加 → 每帧 Look 说看哪一块 → Draw。加进去的是「要画什么」，只跟缩放有关，平移时不用重新列；像素每帧都从头画。画布横切成条，各线程各画一条，互不相干，结果和一条画完逐点相同。
    /// 坐标的原点固定在世界原点（不是窗口左上角），窗口只是看哪一块；所以平移前后重叠的地方逐点相同，不会闪。
    /// </summary>
    sealed unsafe class Ink
    {
        /// <summary>一层线：同色、同粗细、圆头。重叠的地方只算一次，半透明也不会叠深。</summary>
        public sealed class Line
        {
            public float[] V = new float[256]; public int N; public float R; public uint Rgb; public int A;
            public void Add(double ax, double ay, double bx, double by)
            {
                if (N + 4 > V.Length) Array.Resize(ref V, V.Length * 2);
                V[N] = (float)ax; V[N + 1] = (float)ay; V[N + 2] = (float)bx; V[N + 3] = (float)by; N += 4;
            }
            /// <summary>从 a 到 b、控制点是 k 的弯线，拆成短直线，误差不到五分之一像素；特别粗的线不到三分之一像素。</summary>
            public void Curve(double ax, double ay, double kx, double ky, double bx, double by)
            {
                double ex = ax - 2 * kx + bx, ey = ay - 2 * ky + by; int n = Math.Min(64, (int)Math.Ceiling(Math.Sqrt(Math.Sqrt(ex * ex + ey * ey) / (R > 4 ? 1.3 : 0.7)))); double px = ax, py = ay;
                for (int i = 1; i < n; i++) { double u = (double)i / n, w = 1 - u, x = w * w * ax + 2 * u * w * kx + u * u * bx, y = w * w * ay + 2 * u * w * ky + u * u * by; Add(px, py, x, y); px = x; py = y; }
                Add(px, py, bx, by);
            }
            /// <summary>同一条弯线画成虚线：画 on、空 off（像素）。</summary>
            public void Dash(double ax, double ay, double kx, double ky, double bx, double by, double on, double off)
            {
                double L = Math.Sqrt((kx - ax) * (kx - ax) + (ky - ay) * (ky - ay)) + Math.Sqrt((bx - kx) * (bx - kx) + (by - ky) * (by - ky)); int n = Math.Max(2, (int)Math.Ceiling(L / 5));
                bool ink = true; double left = on, px = ax, py = ay;
                for (int i = 1; i <= n; i++)
                {
                    double u = (double)i / n, w = 1 - u, x = w * w * ax + 2 * u * w * kx + u * u * bx, y = w * w * ay + 2 * u * w * ky + u * u * by;
                    for (; ; )
                    {
                        double d = Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py)); if (d < left) { if (ink) Add(px, py, x, y); left -= d; px = x; py = y; break; }
                        double qx = px + (x - px) * left / d, qy = py + (y - py) * left / d; if (ink) Add(px, py, qx, qy); px = qx; py = qy; ink = !ink; left = ink ? on : off;
                    }
                }
            }
        }
        public enum Form { Disc, Box, Diamond }
        struct Shape { public Form Kind; public float X, Y, R, Rim; public uint Fill, Edge; public int Fa, Ea; }
        struct Poly { public int From, N; public uint Rgb; public float X0, Y0, X1, Y1; }
        struct Stamp { public DirectBlit.Art Art; public int X, Y; }
        enum Kind { Land, Lines, Shapes, Polys, Stamps }
        struct Step { public Kind Kind; public int From, To; }

        readonly List<Line> _lines = new List<Line>(); int _nLines; Shape[] _shapes = new Shape[512]; int _nShapes; Poly[] _polys = new Poly[256]; int _nPolys; float[] _pts = new float[2048]; int _nPts; Stamp[] _stamps = new Stamp[512]; int _nStamps;
        readonly List<Step> _steps = new List<Step>();
        /// <summary>窗口看的是哪一块（像素，世界原点为 0）。</summary>
        public int X0, Y0, X1, Y1;
        /// <summary>清单列到哪为止：比窗口大一圈，窗口还在里面就不用重列。</summary>
        public int Left, Top, Right, Bottom;

        public void Look(int x0, int y0, int w, int h) { X0 = x0; Y0 = y0; X1 = x0 + w; Y1 = y0 + h; }
        public bool Listed => X0 >= Left && Y0 >= Top && X1 <= Right && Y1 <= Bottom;
        /// <summary>重新列清单，管到窗口四周再多 more 像素。</summary>
        public void Begin(int more) { Left = X0 - more; Top = Y0 - more; Right = X1 + more; Bottom = Y1 + more; _nLines = _nShapes = _nPolys = _nPts = _nStamps = 0; _steps.Clear(); }
        public bool Sees(double x, double y, double r) => x + r >= Left && x - r <= Right && y + r >= Top && y - r <= Bottom;
        void Mark(Kind k, int i) { int n = _steps.Count - 1; if (n >= 0 && _steps[n].Kind == k && _steps[n].To == i) { var s = _steps[n]; s.To = i + 1; _steps[n] = s; } else _steps.Add(new Step { Kind = k, From = i, To = i + 1 }); }
        /// <summary>开一层线，之后随时往里加；层的上下由开的先后决定。width = 粗细，a = 不透明度。</summary>
        public Line Layer(uint rgb, double a, double width)
        {
            if (_nLines == _lines.Count) _lines.Add(new Line()); var l = _lines[_nLines]; Mark(Kind.Lines, _nLines++);
            l.N = 0; l.Rgb = rgb | 0xFF000000u; l.A = (int)Math.Round(a * 256); l.R = (float)(width / 2); return l;
        }
        /// <summary>
        /// 地面：soils 从下到上各是一种颜色的地，粗 width；最底下露出一圈 rim 粗的海岸。返回每种颜色的线，往里加就行。
        /// </summary>
        public Line[] Land(uint[] soils, double width, uint coast, double rim)
        {
            _coast = coast | 0xFF000000u; _rim = (float)rim; _landFrom = _nLines; var o = new Line[soils.Length]; Mark(Kind.Land, 0);
            for (int i = 0; i < o.Length; i++) { if (_nLines == _lines.Count) _lines.Add(new Line()); var l = o[i] = _lines[_nLines++]; l.N = 0; l.Rgb = soils[i] | 0xFF000000u; l.A = 256; l.R = (float)(width / 2); }
            _landTo = _nLines; return o;
        }
        uint _coast; float _rim; int _landFrom, _landTo;
        /// <summary>圆、方、菱形，r = 半径（方是半边长）；rim = 描边粗细，骑在边上。</summary>
        public void Put(Form kind, double x, double y, double r, uint fill, double fa, uint edge = 0, double ea = 0, double rim = 0)
        {
            if (!Sees(x, y, r + rim + 2)) return; if (_nShapes == _shapes.Length) Array.Resize(ref _shapes, _nShapes * 2); Mark(Kind.Shapes, _nShapes);
            _shapes[_nShapes++] = new Shape { Kind = kind, X = (float)x, Y = (float)y, R = (float)r, Rim = (float)(rim / 2), Fill = fill | 0xFF000000u, Edge = edge | 0xFF000000u, Fa = (int)Math.Round(fa * 256), Ea = (int)Math.Round(ea * 256) };
        }
        /// <summary>多边形，先 Point 逐点加，再 Close。边不做平滑：上面都压着描边。</summary>
        public void Point(double x, double y) { if (_nPts + 2 > _pts.Length) Array.Resize(ref _pts, _pts.Length * 2); _pts[_nPts++] = (float)x; _pts[_nPts++] = (float)y; }
        public void Close(int points, uint rgb)
        {
            int from = _nPts - 2 * points; var p = new Poly { From = from, N = points, Rgb = rgb | 0xFF000000u, X0 = float.MaxValue, Y0 = float.MaxValue, X1 = float.MinValue, Y1 = float.MinValue };
            for (int i = from; i < _nPts; i += 2) { p.X0 = Math.Min(p.X0, _pts[i]); p.X1 = Math.Max(p.X1, _pts[i]); p.Y0 = Math.Min(p.Y0, _pts[i + 1]); p.Y1 = Math.Max(p.Y1, _pts[i + 1]); }
            if (_nPolys == _polys.Length) Array.Resize(ref _polys, _nPolys * 2); Mark(Kind.Polys, _nPolys); _polys[_nPolys++] = p;
        }
        /// <summary>现成的小图（字、牌子），左上角放在 (x, y)。</summary>
        public void Put(DirectBlit.Art a, int x, int y)
        {
            if (x >= Right || y >= Bottom || x + a.W <= Left || y + a.H <= Top) return; if (_nStamps == _stamps.Length) Array.Resize(ref _stamps, _nStamps * 2); Mark(Kind.Stamps, _nStamps); _stamps[_nStamps++] = new Stamp { Art = a, X = x, Y = y };
        }

        // ---------------- 画 ----------------
        const int Rows = 24;   // 一条多高：切得细，谁空着谁接着画
        /// <summary>全部画到 d（和 Begin 的窗口一样大）。single = 不分给别的线程（测试用，结果应该一样）。</summary>
        public void Draw(DirectBlit.Pixels d, uint ground, bool single = false)
        {
            int n = (Y1 - Y0 + Rows - 1) / Rows; if (single) for (int i = 0; i < n; i++) Band(d, ground, i); else Parallel.For(0, n, Most, i => Band(d, ground, i));
        }
        static readonly ParallelOptions Most = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(12, Environment.ProcessorCount - 1)) };
        /// <summary>每个线程自己的草稿：这一层在每个像素上盖了多少（0–255）、动过哪些像素。</summary>
        sealed class Pad { public byte[] Cover = new byte[0]; public int[] Hit = new int[0]; public int[] Full = new int[0], Head, Tail; public int[] Next = new int[1024], Cap = new int[1024]; public float[] Near = new float[Tile * Tile * 9]; }
        [ThreadStatic] static Pad _pad;

        void Band(DirectBlit.Pixels d, uint ground, int i)
        {
            int y0 = Y0 + i * Rows, y1 = Math.Min(Y1, y0 + Rows), w = X1 - X0; var pad = _pad ?? (_pad = new Pad()); if (pad.Cover.Length < w * Rows) { pad.Cover = new byte[w * Rows]; pad.Hit = new int[w * Rows]; }
            uint* o = d.P + (long)(y0 - Y0) * w; for (uint* p = o, e = o + (long)(y1 - y0) * w; p < e; p++) *p = ground;
            fixed (byte* cover = pad.Cover) fixed (int* hit = pad.Hit)
                foreach (var s in _steps)
                    for (int k = s.From; k < s.To; k++)
                        switch (s.Kind)
                        {
                            case Kind.Land: Land(pad, o, w, y0, y1); break;
                            case Kind.Lines: Lines(_lines[k], o, cover, hit, w, y0, y1); break;
                            case Kind.Shapes: Shapes(ref _shapes[k], o, w, y0, y1); break;
                            case Kind.Polys: Polys(ref _polys[k], o, w, y0, y1); break;
                            case Kind.Stamps: DirectBlit.Blend(_stamps[k].Art, d, _stamps[k].X - X0, _stamps[k].Y - Y0, new DirectBlit.Area(0, y0 - Y0, w, y1 - Y0)); break;
                        }
        }
        static uint Mix(uint d, uint s, uint a) => ((((d & 0xff00ff) * (256 - a) + (s & 0xff00ff) * a) >> 8) & 0xff00ff) | ((((d & 0xff00) * (256 - a) + (s & 0xff00) * a) >> 8) & 0xff00) | 0xff000000;

        const int Tile = 8;
        /// <summary>
        /// 画地面。一格的中心离某段线不超过「半径 − 半条对角线」，整格就都在里面。颜色从下往上过，后来的整格盖住前面的，前面记下的就不用算了。
        /// 剩下的格子：每种颜色取最近的一段的距离（重叠处自然并成一片），海岸取全部线里最近的，然后从下往上叠。一次算四个像素。
        /// </summary>
        void Land(Pad pad, uint* o, int w, int y0, int y1)
        {
            int cols = (w + Tile - 1) / Tile, rows = (y1 - y0 + Tile - 1) / Tile, n = cols * rows, used = 0; if (pad.Full.Length < n) { pad.Full = new int[n]; pad.Head = new int[n]; pad.Tail = new int[n]; }
            for (int i = 0; i < n; i++) { pad.Full[i] = -1; pad.Head[i] = -1; }
            const float half = Tile / 2f, diag = (Tile - 1) * 0.70711f + 0.05f;
            for (int k = _landFrom; k < _landTo; k++)
            {
                var l = _lines[k]; float inside = l.R - 0.5f - diag, outside = l.R + _rim + 0.5f + diag, in2 = inside > 0 ? inside * inside : -1, out2 = outside * outside, reach = l.R + _rim + 0.5f;
                fixed (float* v = l.V)
                    for (int at = 0; at < l.N; at += 4)
                    {
                        float ax = v[at], ay = v[at + 1], bx = v[at + 2], by = v[at + 3], top = (ay < by ? ay : by) - reach, bot = (ay < by ? by : ay) + reach, lo = (ax < bx ? ax : bx) - reach, hi = (ax < bx ? bx : ax) + reach;
                        if (bot <= y0 || top >= y1 || hi <= X0 || lo >= X1) continue;
                        float dx = bx - ax, dy = by - ay, l2 = dx * dx + dy * dy, inv = l2 > 1e-6f ? 1 / l2 : 0;
                        int r0 = top <= y0 ? 0 : (int)(top - y0) / Tile, r1 = bot >= y1 ? rows - 1 : (int)(bot - y0) / Tile, c0 = lo <= X0 ? 0 : (int)(lo - X0) / Tile, c1 = hi >= X1 ? cols - 1 : (int)(hi - X0) / Tile;
                        for (int r = r0; r <= r1; r++)
                        {
                            float ey = y0 + r * Tile + half - ay;
                            for (int q = c0, i = r * cols + c0; q <= c1; q++, i++)
                            {
                                if (pad.Full[i] == k) continue;
                                float ex = X0 + q * Tile + half - ax, t = (ex * dx + ey * dy) * inv; t = t < 0 ? 0 : t > 1 ? 1 : t; float rx = ex - t * dx, ry = ey - t * dy, d2 = rx * rx + ry * ry; if (d2 >= out2) continue;
                                if (d2 <= in2) { pad.Full[i] = k; pad.Head[i] = -1; continue; }
                                if (used == pad.Next.Length) { Array.Resize(ref pad.Next, used * 2); Array.Resize(ref pad.Cap, used * 2); }
                                pad.Next[used] = -1; pad.Cap[used] = k << 20 | at / 4; if (pad.Head[i] < 0) pad.Head[i] = used; else pad.Next[pad.Tail[i]] = used; pad.Tail[i] = used++;
                            }
                        }
                    }
            }
            var ramp = new Vector4(0, 1, 2, 3);
            for (int r = 0, i = 0; r < rows; r++)
                for (int q = 0; q < cols; q++, i++)
                {
                    int x0 = q * Tile, x1 = Math.Min(w, x0 + Tile), yb = Math.Min(y1 - y0, r * Tile + Tile), full = pad.Full[i]; uint under = full >= 0 ? _lines[full].Rgb : 0;
                    if (full >= 0) for (int y = r * Tile; y < yb; y++) { uint* p = o + (long)y * w; for (int x = x0; x < x1; x++) p[x] = under; }
                    if (pad.Head[i] < 0) continue;
                    // 每种颜色一张「离最近一段多远（平方）」，最多记 8 种；第 0 张是全部颜色里最近的，给海岸
                    int* kinds = stackalloc int[9]; int nk = 0;
                    fixed (float* near = pad.Near)
                    {
                        Vector4* all = (Vector4*)near, cur = all;
                        for (int z = 0; z < Tile * Tile / 4; z++) all[z] = new Vector4(1e9f);
                        for (int e = pad.Head[i]; e >= 0; e = pad.Next[e])
                        {
                            int k = pad.Cap[e] >> 20, at = (pad.Cap[e] & 0xfffff) * 4; if (nk == 0 || kinds[nk] != k) { if (nk < 8) nk++; kinds[nk] = k; cur = all + nk * (Tile * Tile / 4); for (int z = 0; z < Tile * Tile / 4; z++) cur[z] = new Vector4(1e9f); }
                            var v = _lines[k].V; float ax = v[at], ay = v[at + 1], dx = v[at + 2] - ax, dy = v[at + 3] - ay, l2 = dx * dx + dy * dy, inv = l2 > 1e-6f ? 1 / l2 : 0;
                            Vector4 vdx = new Vector4(dx), vdy = new Vector4(dy), step = new Vector4(dx * inv), e0 = ramp + new Vector4(X0 + x0 + 0.5f - ax), e1 = e0 + new Vector4(4f); Vector4* m = cur;
                            for (int y = 0; y < Tile; y++)
                            {
                                float ey = y0 + r * Tile + y + 0.5f - ay; Vector4 vey = new Vector4(ey), bias = new Vector4(ey * dy * inv);
                                Vector4 t = Vector4.Min(Vector4.Max(e0 * step + bias, Vector4.Zero), Vector4.One), rx = e0 - t * vdx, ry = vey - t * vdy; *m = Vector4.Min(*m, rx * rx + ry * ry); m++;
                                t = Vector4.Min(Vector4.Max(e1 * step + bias, Vector4.Zero), Vector4.One); rx = e1 - t * vdx; ry = vey - t * vdy; *m = Vector4.Min(*m, rx * rx + ry * ry); m++;
                            }
                        }
                        if (full < 0)
                        {
                            for (int k = 1; k <= nk; k++) { var m = all + k * (Tile * Tile / 4); for (int z = 0; z < Tile * Tile / 4; z++) all[z] = Vector4.Min(all[z], m[z]); }
                            Lay(near, o + (long)r * Tile * w + x0, w, x1 - x0, yb - r * Tile, _lines[_landFrom].R + _rim, _coast);
                        }
                        for (int k = 1; k <= nk; k++) Lay(near + k * Tile * Tile, o + (long)r * Tile * w + x0, w, x1 - x0, yb - r * Tile, _lines[kinds[k]].R, _lines[kinds[k]].Rgb);
                    }
                }
        }
        /// <summary>一格里离线不超过 r 的像素上色，边上按盖住多少混。near = 距离的平方。</summary>
        static void Lay(float* near, uint* o, int w, int nx, int ny, float r, uint rgb)
        {
            float in2 = (r - 0.5f) * (r - 0.5f), out2 = (r + 0.5f) * (r + 0.5f);
            for (int y = 0; y < ny; y++, near += Tile, o += w)
                for (int x = 0; x < nx; x++) { float d = near[x]; if (d >= out2) continue; if (d <= in2) { o[x] = rgb; continue; } o[x] = Mix(o[x], rgb, (uint)((r + 0.5f - (float)Math.Sqrt(d)) * 256)); }
        }

        /// <summary>
        /// 一层圆头线。线上每个点往外 R 以内都是它的：一行像素和它相交总是连着的一段，两头直接解出来；离边超过半个像素的一段整段填满，只有两头几个像素算距离。
        /// 边上的先记在草稿里取最大，一层画完再一次上色，所以接头和重叠的地方不会更深。
        /// </summary>
        void Lines(Line l, uint* o, byte* cover, int* hit, int w, int y0, int y1)
        {
            float r = l.R, ro = r + 0.5f, ri = r - 0.5f, ro2 = ro * ro, ri2 = ri * ri, wx0 = X0, wx1 = X1; bool solid = l.A >= 256 && ri > 0.5f; uint rgb = l.Rgb; int hits = 0, left = X0, right = X1 - 1;
            fixed (float* v = l.V)
                for (float* q = v, end = v + l.N; q < end; q += 4)
                {
                    // 上面的端点记作 a
                    float ax = q[0], ay = q[1], bx = q[2], by = q[3]; if (ay > by) { float z = ax; ax = bx; bx = z; z = ay; ay = by; by = z; }
                    if (by + ro <= y0 || ay - ro >= y1) continue; if (ax < bx ? bx + ro <= wx0 || ax - ro >= wx1 : ax + ro <= wx0 || bx - ro >= wx1) continue;
                    float dx = bx - ax, dy = by - ay, l2 = dx * dx + dy * dy, inv = l2 > 1e-6f ? 1 / l2 : 0, len = (float)Math.Sqrt(l2);
                    bool tilt = dx > 1e-3f || dx < -1e-3f, steep = dy > 1e-3f;
                    // 中间长方形和一行的交：两端的垂线 x = e + n·(y − ay)，两条边 x = ax + m·(y − ay) ± h·r，都随 y 直线变化
                    float n = tilt ? -dy / dx : 0, span = tilt ? l2 / dx : 0, m = steep ? dx / dy : 0, h = steep ? len / dy : 0;
                    int ya = Up(ay - ro - 0.5f), yb = Down(by + ro - 0.5f); if (ya < y0) ya = y0; if (yb >= y1) yb = y1 - 1;
                    for (int y = ya; y <= yb; y++)
                    {
                        float ea = y + 0.5f - ay, eb = y + 0.5f - by, ea2 = ea * ea, eb2 = eb * eb, lo = float.MaxValue, hi = float.MinValue, li = float.MaxValue, hj = float.MinValue, k;
                        if ((k = ro2 - ea2) > 0) { k = (float)Math.Sqrt(k); lo = ax - k; hi = ax + k; }
                        if ((k = ro2 - eb2) > 0) { k = (float)Math.Sqrt(k); if (bx - k < lo) lo = bx - k; if (bx + k > hi) hi = bx + k; }
                        if (solid)
                        {
                            if ((k = ri2 - ea2) > 0) { k = (float)Math.Sqrt(k); li = ax - k; hj = ax + k; }
                            if ((k = ri2 - eb2) > 0) { k = (float)Math.Sqrt(k); if (bx - k < li) li = bx - k; if (bx + k > hj) hj = bx + k; }
                        }
                        float a, z2; bool body = true;
                        if (tilt) { a = ax + n * ea; z2 = a + span; if (a > z2) { float u = a; a = z2; z2 = u; } } else { a = float.MinValue; z2 = float.MaxValue; body = ea >= 0 && eb <= 0; }
                        if (body)
                        {
                            if (steep)
                            {
                                float mid = ax + m * ea, wide = h * ro, p = a > mid - wide ? a : mid - wide, e = z2 < mid + wide ? z2 : mid + wide; if (p <= e) { if (p < lo) lo = p; if (e > hi) hi = e; }
                                if (solid) { wide = h * ri; p = a > mid - wide ? a : mid - wide; e = z2 < mid + wide ? z2 : mid + wide; if (p <= e) { if (p < li) li = p; if (e > hj) hj = e; } }
                            }
                            else { if (ea < ro && ea > -ro) { if (a < lo) lo = a; if (z2 > hi) hi = z2; } if (solid && ea < ri && ea > -ri) { if (a < li) li = a; if (z2 > hj) hj = z2; } }
                        }
                        if (lo > hi || hi < wx0 || lo > wx1) continue;
                        int xa = lo < wx0 ? left : Up(lo - 0.5f), xb = hi > wx1 ? right : Down(hi - 0.5f), sa = xb + 1, sb = xb; if (xa < left) xa = left; if (xb > right) xb = right;
                        uint* line = o + (y - y0) * w - X0; int row = (y - y0) * w - X0;
                        if (li <= hj && li < wx1 && hj > wx0)
                        {
                            sa = li < wx0 ? left : Up(li - 0.5f); sb = hj > wx1 ? right : Down(hj - 0.5f); if (sa < xa) sa = xa; if (sb > xb) sb = xb;
                            if (sa <= sb) { uint* p = line + sa, e = line + sb; ulong two = (ulong)rgb << 32 | rgb; for (; p < e; p += 2) *(ulong*)p = two; if (p == e) *p = rgb; } else { sa = xb + 1; sb = xb; }
                        }
                        for (int x = xa; x <= xb; x++)
                        {
                            if (x == sa) { x = sb; continue; }
                            if (solid && line[x] == rgb) continue;   // 已经是这个颜色：前面的线填过了
                            float ex = x + 0.5f - ax, ey = ea, t = (ex * dx + ey * dy) * inv; t = t < 0 ? 0 : t > 1 ? 1 : t; ex -= t * dx; ey -= t * dy; float d = (float)Math.Sqrt(ex * ex + ey * ey);
                            float f = (d + 0.5f < r ? d + 0.5f : r) - (d - 0.5f > -r ? d - 0.5f : -r); if (f <= 0.004f) continue;
                            int at = row + x; byte g = f >= 1 ? (byte)255 : (byte)(f * 255); if (g > cover[at]) { if (cover[at] == 0) hit[hits++] = at; cover[at] = g; }
                        }
                    }
                }
            uint al = (uint)l.A; for (int i = 0; i < hits; i++) { int at = hit[i]; uint g = cover[at]; cover[at] = 0; o[at] = Mix(o[at], rgb, (g + (g >> 7)) * al >> 8); }
        }
        // 取整自己写：.NET Framework 的 Math.Ceiling / Floor 每次都是一次函数调用，一帧几十万次
        static int Up(float v) { int i = (int)v; return i < v ? i + 1 : i; }
        static int Down(float v) { int i = (int)v; return i > v ? i - 1 : i; }
        void Shapes(ref Shape s, uint* o, int w, int y0, int y1)
        {
            float r = s.R, rim = s.Rim, sx = s.X, sy = s.Y, R = r + rim + 0.5f, core = r - rim - 0.5f; if (sy + R <= y0 || sy - R >= y1) return; uint fill = s.Fill, edge = s.Edge; int fa = s.Fa, ea = s.Ea; var form = s.Kind;
            int ya = Math.Max(y0, Down(sy - R)), yb = Math.Min(y1 - 1, Up(sy + R)), xa = Math.Max(X0, Down(sx - R)), xb = Math.Min(X1 - 1, Up(sx + R)); float R2 = R * R, core2 = core > 0 ? core * core : -1;
            for (int y = ya; y <= yb; y++)
            {
                uint* p = o + (y - y0) * w - X0; float ey = y + 0.5f - sy; if (ey < 0) ey = -ey;
                for (int x = xa; x <= xb; x++)
                {
                    float ex = x + 0.5f - sx, d; if (ex < 0) ex = -ex;
                    if (form == Form.Disc) { d = ex * ex + ey * ey; if (d >= R2) continue; if (d <= core2) { if (fa >= 256) p[x] = fill; else if (fa > 0) p[x] = Mix(p[x], fill, (uint)fa); continue; } d = (float)Math.Sqrt(d) - r; }   // 里面整片同色，不用开方
                    else { d = form == Form.Box ? (ex > ey ? ex : ey) - r : (ex + ey - r) * 0.7071f; if (d >= rim + 0.5f) continue; }
                    if (fa > 0) { float c = 0.5f - d; if (c > 0) p[x] = Mix(p[x], fill, (uint)(c >= 1 ? fa : c * fa)); }
                    if (ea > 0) { if (d < 0) d = -d; float c = (d + 0.5f < rim ? d + 0.5f : rim) - (d - 0.5f > -rim ? d - 0.5f : -rim); if (c > 0) p[x] = Mix(p[x], edge, (uint)(c >= 1 ? ea : c * ea)); }
                }
            }
        }
        void Polys(ref Poly g, uint* o, int w, int y0, int y1)
        {
            if (g.Y1 <= y0 || g.Y0 >= y1 || g.X1 <= X0 || g.X0 >= X1) return; float* at = stackalloc float[g.N];
            int ya = Math.Max(y0, (int)Math.Ceiling(g.Y0 - 0.5f)), yb = Math.Min(y1 - 1, (int)Math.Floor(g.Y1 - 0.5f));
            fixed (float* v = &_pts[g.From])
                for (int y = ya; y <= yb; y++)
                {
                    float py = y + 0.5f; int n = 0;
                    for (int i = 0, j = g.N - 1; i < g.N; j = i++)
                    {
                        float yi = v[2 * i + 1], yj = v[2 * j + 1]; if (yi > py == yj > py) continue;
                        float x = v[2 * i] + (py - yi) / (yj - yi) * (v[2 * j] - v[2 * i]); int k = n++; for (; k > 0 && at[k - 1] > x; k--) at[k] = at[k - 1]; at[k] = x;
                    }
                    uint* p = o + (y - y0) * w - X0;
                    for (int k = 0; k + 1 < n; k += 2) { int xa = Math.Max(X0, (int)Math.Ceiling(at[k] - 0.5f)), xb = Math.Min(X1 - 1, (int)Math.Floor(at[k + 1] - 0.5f)); for (int x = xa; x <= xb; x++) p[x] = g.Rgb; }
                }
        }
    }
}
