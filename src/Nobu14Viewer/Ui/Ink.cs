using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 地图专用的光栅化：整幅画面每一帧从头画，不到一帧的工夫，所以不用先烘成图再挪、再拉伸，任何缩放、任何时候都是清楚的。
    ///
    /// WPF 的软件渲染把什么都当成任意形状的路径，一幅要几十毫秒。地图上其实只有几样东西：地面、粗细一致的线、圆、方、菱形、
    /// 区块的多边形、现成的字。前几样都能直接算出「像素中心离它多远」，覆盖多少就是多少：中间整段填满，只有边上一两个像素要算。
    /// 地面的形状事先算好了（Terrain）：每个格点离海岸多远、在哪块领地、离领地的边多远、领地里最近的是哪条路。按 8×8 的小格画，先看整格是不是都在陆地里、都是一种颜色，
    /// 是就整格填满；只有海岸和分界上的小格才逐个像素算。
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
            /// <summary>一条走向，s = 世界一个单位多少像素；看不出来的点（偏不到三分之一像素）跳过。</summary>
            public void Way(Data.Trace t, double s)
            {
                double px = t.P[0] * s, py = t.P[1] * s; float min = (float)(0.33 / s); for (int i = 1; i < t.Keep.Length; i++) { if (t.Keep[i] < min) continue; double x = t.P[2 * i] * s, y = t.P[2 * i + 1] * s; Add(px, py, x, y); px = x; py = y; }
            }
            /// <summary>同一条走向画成虚线：画 on、空 off（像素）。</summary>
            public void Dash(Data.Trace t, double s, double on, double off)
            {
                bool ink = true; double left = on, px = t.P[0] * s, py = t.P[1] * s; float min = (float)(0.33 / s);
                for (int i = 1; i < t.Keep.Length; i++)
                {
                    if (t.Keep[i] < min) continue; double x = t.P[2 * i] * s, y = t.P[2 * i + 1] * s;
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
        /// <summary>地面：scale = 世界一个单位多少像素；最外面一圈 rim 粗的海岸；领地的边画成 width 粗的线，a = 不透明度。</summary>
        public void Land(Soil soil, double scale, uint coast, double rim, uint line, double a, double width) { _soil = soil; _scale = (float)scale; _coast = coast | 0xFF000000u; _rim = (float)rim; _lineRgb = line | 0xFF000000u; _lineA = (float)(a * 256); _lineR = (float)(width / 2); Mark(Kind.Land, 0); }
        Soil _soil; float _scale; uint _coast, _lineRgb; float _rim, _lineA, _lineR;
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
        sealed class Pad { public byte[] Cover = new byte[0]; public int[] Hit = new int[0]; }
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
                            case Kind.Land: Land(o, w, y0, y1); break;
                            case Kind.Lines: Lines(_lines[k], o, cover, hit, w, y0, y1); break;
                            case Kind.Shapes: Shapes(ref _shapes[k], o, w, y0, y1); break;
                            case Kind.Polys: Polys(ref _polys[k], o, w, y0, y1); break;
                            case Kind.Stamps: DirectBlit.Blend(_stamps[k].Art, d, _stamps[k].X - X0, _stamps[k].Y - Y0, new DirectBlit.Area(0, y0 - Y0, w, y1 - Y0)); break;
                        }
        }
        static uint Mix(uint d, uint s, uint a) => ((((d & 0xff00ff) * (256 - a) + (s & 0xff00ff) * a) >> 8) & 0xff00ff) | ((((d & 0xff00) * (256 - a) + (s & 0xff00) * a) >> 8) & 0xff00) | 0xff000000;

        const int Tile = 8;
        /// <summary>
        /// 画地面。「离海岸多远」每走一步最多变一步，所以小格中心离海岸比半条对角线远，整格就都在陆地里（或都在海里）。
        /// 领地的边和海岸一样从格点上插值。领地里两种颜色的分界：四角格点最近的路颜色不一样，就拿这几段路真的量一遍，谁近归谁，正好压在分界上的按盖住多少混。
        /// </summary>
        void Land(uint* o, int w, int y0, int y1)
        {
            var t = _soil.T; if (t.W == 0) return; int tw = t.W, th = t.H; float k = 1 / (_scale * Terrain.Cell), ox = -t.X0 / Terrain.Cell - 0.5f, oy = -t.Y0 / Terrain.Cell - 0.5f, px = _scale * Terrain.Cell; const float half = Tile / 2f, diag = (Tile - 1) * 0.70711f + 0.6f; float inPx = 1 / Terrain.Cell * px; var whose = _soil.Of;
            fixed (float* shore = t.Shore) fixed (float* edge = t.Edge) fixed (int* area = t.Area) fixed (int* near = t.Near) fixed (int* of = _soil.Of) fixed (uint* paint = _soil.Paint) fixed (int* block = _soil.Block)
                for (int ty = y0; ty < y1; ty += Tile)
                    for (int tx = X0; tx < X1; tx += Tile)
                    {
                        float cx = (tx + half) * k + ox, cy = (ty + half) * k + oy; if (cx < 0 || cy < 0 || cx >= tw - 1 || cy >= th - 1) continue;
                        int gx = (int)cx, gy = (int)cy; float fx = cx - gx, fy = cy - gy; float* g = shore + gy * tw + gx; float mid = ((g[0] * (1 - fx) + g[1] * fx) * (1 - fy) + (g[tw] * (1 - fx) + g[tw + 1] * fx) * fy) * inPx;
                        if (mid < -(diag + _rim)) continue; bool inside = mid > diag; int xe = tx + Tile < X1 ? tx + Tile : X1, ye = ty + Tile < y1 ? ty + Tile : y1;
                        // 这一格碰到的几块是不是一种颜色
                        float l = (tx + 0.5f) * k + ox, u = (ty + 0.5f) * k + oy; int bx0 = Clip((int)l / Soil.Size, _soil.Bw), bx1 = Clip((int)((xe - 0.5f) * k + ox) / Soil.Size, _soil.Bw), by0 = Clip((int)u / Soil.Size, _soil.Bh), by1 = Clip((int)((ye - 0.5f) * k + oy) / Soil.Size, _soil.Bh), one = Soil.Empty;
                        for (int by = by0; by <= by1 && one != Soil.Mixed; by++) for (int bx = bx0; bx <= bx1; bx++) { int c = block[by * _soil.Bw + bx]; if (c == Soil.Empty) continue; if (one == Soil.Empty) one = c; else if (one != c) { one = Soil.Mixed; break; } }
                        if (one == Soil.Mixed && px >= 1.5f)
                        {
                            // 放大以后一块比小格大得多：只看这一小格碰到的几个格点，同色、离边够远就还是整格填
                            int gx0 = Clip((int)l, tw), gx1 = Clip((int)((xe - 0.5f) * k + ox) + 1, tw), gy0 = Clip((int)u, th), gy1 = Clip((int)((ye - 0.5f) * k + oy) + 1, th), c = of[near[gy0 * tw + gx0]], m = area[gy0 * tw + gx0]; float clear = (_lineR + 0.5f) / inPx; bool same = true;
                            for (int j = gy0; j <= gy1 && same; j++) for (int i = j * tw + gx0, e = j * tw + gx1; i <= e; i++) if (area[i] != m || edge[i] <= clear || of[near[i]] != c) { same = false; break; }
                            if (same) one = c;
                        }
                        uint flat = one >= 0 ? paint[one] : 0;
                        for (int y = ty; y < ye; y++)
                        {
                            uint* p = o + (long)(y - y0) * w - X0; if (inside && one >= 0) { for (int x = tx; x < xe; x++) p[x] = flat; continue; }
                            float v = (y + 0.5f) * k + oy; int iy = (int)v; if (v < 0 || iy >= th - 1) continue; float b = v - iy;
                            for (int x = tx; x < xe; x++)
                            {
                                float h = (x + 0.5f) * k + ox; int ix = (int)h; if (h < 0 || ix >= tw - 1) continue; float a = h - ix; int at = iy * tw + ix; float d = 1e9f;
                                if (!inside) { float* z = shore + at; d = ((z[0] * (1 - a) + z[1] * a) * (1 - b) + (z[tw] * (1 - a) + z[tw + 1] * a) * b) * inPx; if (d <= -_rim - 0.5f) continue; if (d < 0.5f) { float c = d + _rim + 0.5f; p[x] = c >= 1 ? _coast : Mix(p[x], _coast, (uint)(c * 256)); if (d <= -0.5f) continue; } }
                                uint col = flat;
                                if (one < 0)
                                {
                                    int k0 = area[at], k1 = area[at + 1], k2 = area[at + tw], k3 = area[at + tw + 1], me = k0; float w0 = (1 - a) * (1 - b), w1 = a * (1 - b), w2 = (1 - a) * b, w3 = a * b, e0 = edge[at] * w0, e1 = edge[at + 1] * w1, e2 = edge[at + tw] * w2, e3 = edge[at + tw + 1] * w3, gap = e0 + e1 + e2 + e3;
                                    if (k1 != k0 || k2 != k0 || k3 != k0)
                                    {
                                        // 四角不在同一块领地：每块领地看「离边多远」，自己的格点算正、别人的算负，插值后最大的就是这一点所在的
                                        float all = gap, top = float.MinValue, next = float.MinValue; void Of(int c) { if (c == me && top > float.MinValue) return; float s = 2 * ((c == k0 ? e0 : 0) + (c == k1 ? e1 : 0) + (c == k2 ? e2 : 0) + (c == k3 ? e3 : 0)) - all; if (s > top) { next = top; top = s; me = c; } else if (s > next) next = s; }
                                        Of(k0); if (k1 != k0) Of(k1); if (k2 != k0 && k2 != k1) Of(k2); if (k3 != k0 && k3 != k1 && k3 != k2) Of(k3); gap = (top - next) / 2;
                                    }
                                    int s0 = near[at], s1 = near[at + 1], s2 = near[at + tw], s3 = near[at + tw + 1], c0 = me == k0 ? of[s0] : me == k1 ? of[s1] : me == k2 ? of[s2] : of[s3]; col = paint[c0];
                                    if (me == k0 && of[s0] != c0 || me == k1 && of[s1] != c0 || me == k2 && of[s2] != c0 || me == k3 && of[s3] != c0)
                                    {
                                        float wx = (x + 0.5f) / _scale, wy = (y + 0.5f) / _scale, d1 = float.MaxValue, d2 = float.MaxValue, ux = 0, uy = 0, vx = 0, vy = 0; int c1 = -1, c2 = -1;
                                        void Try(int s) { int c = whose[s]; float e = t.Away(s, wx, wy, out float ex, out float ey); if (c == c1) { if (e < d1) { d1 = e; ux = ex; uy = ey; } } else if (e < d1) { d2 = d1; c2 = c1; vx = ux; vy = uy; d1 = e; c1 = c; ux = ex; uy = ey; } else if (e < d2) { d2 = e; c2 = c; vx = ex; vy = ey; } }
                                        if (me == k0) Try(s0); if (me == k1) Try(s1); if (me == k2) Try(s2); if (me == k3) Try(s3); col = paint[c1]; if (c2 >= 0) { ux -= vx; uy -= vy; float mid2 = (d2 - d1) * _scale / Math.Max(1e-4f, (float)Math.Sqrt(ux * ux + uy * uy)); if (mid2 < 0.5f) col = Mix(col, paint[c2], (uint)((0.5f - mid2) * 256)); }   // 离分界多远 = 远近之差 ÷ 差得有多快
                                    }
                                    gap = _lineR + 0.5f - gap * inPx; if (gap > 0) col = Mix(col, _lineRgb, (uint)((gap < 1 ? gap : 1) * _lineA));
                                }
                                p[x] = d >= 0.5f ? col : Mix(p[x], col, (uint)((d + 0.5f) * 256));
                            }
                        }
                    }
        }
        static int Clip(int v, int n) => v < 0 ? 0 : v >= n ? n - 1 : v;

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
