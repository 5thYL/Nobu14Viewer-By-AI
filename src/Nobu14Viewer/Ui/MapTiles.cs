using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 一个缩放下的地图，切成小块，画过的留着（地图软件的做法）。屏幕上要的块现在就画；屏幕外一圈由后台先画好，拖过去时已经在了，界面只管搬。
    /// 小块铺的是屏幕，和地图什么形状无关；整块都是海的不存像素，搬的时候填底色。
    /// 小块的边对齐世界原点，同一个点在哪都是同一个颜色，拼起来没有缝。
    ///
    /// 界面线程和后台不共用锁：各画各的，画完放进 _tiles，碰巧画了同一块就用先放进去的。
    /// </summary>
    sealed unsafe class MapTiles : IDisposable
    {
        /// <summary>一块多大（像素）。</summary>
        internal static int Size = 256;
        /// <summary>屏幕外多备几圈。</summary>
        const int Ring = 1;
        /// <summary>最多留多少像素的块：约 64 MB，够屏幕的二十倍。</summary>
        const long Most = 16L << 20;

        sealed class Tile { public DirectBlit.Pixels Px; public int Used; }
        readonly ConcurrentDictionary<(int x, int y), Tile> _tiles = new ConcurrentDictionary<(int, int), Tile>();
        readonly uint _ground; int _now, _busy; volatile bool _gone; Ink _ink;
        /// <summary>这一版该怎么列清单（只在界面线程上调）。</summary>
        readonly Action<Ink> _list;

        public MapTiles(uint ground, Action<Ink> list) { _ground = ground | 0xFF000000u; _list = list; }
        /// <summary>不要了。后台还在画就由它画完手上这块再收拾。</summary>
        public void Dispose() { _gone = true; if (Volatile.Read(ref _busy) == 0) Free(); }
        int _freed;
        void Free() { if (Interlocked.Exchange(ref _freed, 1) != 0) return; foreach (var t in _tiles.Values) Back(t.Px); _tiles.Clear(); }

        static int Down(int v) => v >= 0 ? v / Size : -((-v + Size - 1) / Size);
        /// <summary>盖住 a 的块：左上角那块到右下角那块（不含）。</summary>
        static DirectBlit.Area Grid(DirectBlit.Area a, int more = 0) => new DirectBlit.Area(Down(a.X0) - more, Down(a.Y0) - more, Down(a.X1 - 1) + 1 + more, Down(a.Y1 - 1) + 1 + more);
        List<(int x, int y)> Missing(DirectBlit.Area g) { var l = new List<(int, int)>(); for (int y = g.Y0; y < g.Y1; y++) for (int x = g.X0; x < g.X1; x++) if (!_tiles.ContainsKey((x, y))) l.Add((x, y)); return l; }

        /// <summary>
        /// 屏幕上看 view 这一块（像素，世界原点为 0）：缺的现在画齐。返回画了几块。
        /// </summary>
        public int Need(DirectBlit.Area view)
        {
            _now++; var l = Missing(Grid(view)); if (l.Count > 0) { var ink = List(Grid(view)); Paint(ink, l); }
            return l.Count;
        }
        /// <summary>清单：现在这份管得到就用，管不到重新列，多管出去几圈。旧的那份后台可能还在用，不动它。</summary>
        Ink List(DirectBlit.Area g)
        {
            var a = new DirectBlit.Area(g.X0 * Size, g.Y0 * Size, g.X1 * Size, g.Y1 * Size); if (_ink != null && _ink.Covers(a)) return _ink;
            // 刚到这个缩放只列看得见的，来得快；再往外拖说明要在这里看一阵，一次多列两屏
            int more = _ink == null ? 0 : Math.Max(a.X1 - a.X0, a.Y1 - a.Y0); var ink = new Ink(); ink.Begin(new DirectBlit.Area(a.X0 - more, a.Y0 - more, a.X1 + more, a.Y1 + more)); _list(ink); return _ink = ink;
        }
        void Paint(Ink ink, List<(int x, int y)> l)
        {
            if (l.Count == 1) One(ink, l[0]); else Parallel.For(0, l.Count, Threads, i => One(ink, l[i]));
        }
        static readonly ParallelOptions Threads = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(12, Environment.ProcessorCount - 1)) };
        void One(Ink ink, (int x, int y) at)
        {
            if (_tiles.ContainsKey(at)) return; var px = Take(); ink.Draw(px, at.x * Size, at.y * Size, _ground);
            if (Plain(px)) { Back(px); px = null; }
            if (!_tiles.TryAdd(at, new Tile { Px = px, Used = Volatile.Read(ref _now) })) Back(px);
        }
        /// <summary>用完的块内存留着接着用：每滚一格滚轮要三十来块，每次都向系统要，光清零就比画还久。</summary>
        static readonly ConcurrentBag<DirectBlit.Pixels> _spare = new ConcurrentBag<DirectBlit.Pixels>();
        static DirectBlit.Pixels Take() { while (_spare.TryTake(out var p)) { if (p.W == Size) return p; p.Dispose(); } return new DirectBlit.Pixels(Size, Size); }
        static void Back(DirectBlit.Pixels p) { if (p == null) return; if (_spare.Count < 96) _spare.Add(p); else p.Dispose(); }
        bool Plain(DirectBlit.Pixels p) { ulong two = (ulong)_ground << 32 | _ground; ulong* a = (ulong*)p.P, e = a + (long)p.W * p.H / 2; for (; a < e; a++) if (*a != two) return false; return true; }

        /// <summary>这一帧交出去以后：屏幕外一圈还缺的，让后台画。同时只派一个；画的时候窗口又挪了，画完下一帧接着派。</summary>
        public void Ahead(DirectBlit.Area view)
        {
            if (_gone || Volatile.Read(ref _busy) != 0) return; var g = Grid(view, Ring); var l = Missing(g); if (l.Count == 0) { Trim(g); return; }
            var ink = List(g); double cx = (g.X0 + g.X1 - 1) / 2.0, cy = (g.Y0 + g.Y1 - 1) / 2.0; l = l.OrderBy(t => Math.Max(Math.Abs(t.x - cx), Math.Abs(t.y - cy))).ToList(); _busy = 1;
            Task.Run(() => { try { foreach (var t in l) { if (_gone) break; One(ink, t); } } finally { Volatile.Write(ref _busy, 0); if (_gone) Free(); } });
        }
        /// <summary>留得太多了：很久没用、又不在附近的先丢。只在后台空着的时候做。</summary>
        void Trim(DirectBlit.Area near)
        {
            long each = (long)Size * Size, have = _tiles.Values.Count(t => t.Px != null) * each; if (have <= Most) return;
            foreach (var t in _tiles.Where(t => t.Value.Px != null && !(t.Key.x >= near.X0 && t.Key.x < near.X1 && t.Key.y >= near.Y0 && t.Key.y < near.Y1)).OrderBy(t => t.Value.Used).ToList())
            { if (have <= Most * 3 / 4) break; if (_tiles.TryRemove(t.Key, out var gone)) { Back(gone.Px); have -= each; } }
        }

        /// <summary>把 view 里 cut 那部分（窗口坐标）搬到 to，一行 stride 个像素。块要先 Need 过。</summary>
        public void Copy(DirectBlit.Area view, DirectBlit.Area cut, uint* to, int stride)
        {
            if (cut.Empty) return; var want = new DirectBlit.Area(view.X0 + cut.X0, view.Y0 + cut.Y0, view.X0 + cut.X1, view.Y0 + cut.Y1); var g = Grid(want);
            for (int ty = g.Y0; ty < g.Y1; ty++)
                for (int tx = g.X0; tx < g.X1; tx++)
                {
                    _tiles.TryGetValue((tx, ty), out var t); if (t != null) t.Used = _now; int ox = tx * Size, oy = ty * Size, x0 = Math.Max(want.X0, ox), x1 = Math.Min(want.X1, ox + Size), y0 = Math.Max(want.Y0, oy), y1 = Math.Min(want.Y1, oy + Size); long n = (x1 - x0) * 4L;
                    for (int y = y0; y < y1; y++)
                    {
                        uint* d = to + (long)(y - view.Y0) * stride + (x0 - view.X0);
                        if (t?.Px != null) Buffer.MemoryCopy(t.Px.P + (long)(y - oy) * Size + (x0 - ox), d, n, n); else for (uint* e = d + (x1 - x0); d < e; d++) *d = _ground;
                    }
                }
        }
        /// <summary>不分块，一条线程把 view 整个从头画一遍（测试用：拿来和拼出来的逐点比）。</summary>
        internal uint[] Whole(DirectBlit.Area view) { var ink = List(Grid(view)); using (var p = new DirectBlit.Pixels(view.X1 - view.X0, view.Y1 - view.Y0)) { ink.Draw(p, view.X0, view.Y0, _ground); return p.ToArray(); } }
        /// <summary>留着多少块、其中几块是空的；后台闲不闲（测试用）。</summary>
        internal (int all, int sea) Kept => (_tiles.Count, _tiles.Values.Count(t => t.Px == null));
        internal bool Idle => Volatile.Read(ref _busy) == 0;
    }
}
