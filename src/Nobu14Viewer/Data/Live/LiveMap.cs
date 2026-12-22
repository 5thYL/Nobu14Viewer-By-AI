using System;
using System.Collections.Generic;
using System.Linq;

namespace Nobu14Viewer.Data
{
    // 地图：路口、街道、矿山、能筑城的用地
    public sealed partial class LiveGame
    {
        /// <summary>路口的寻路表：RVA 处是个数、下一个是表头；步长 0x44，+6 u8 类型（3、4 = 海上）、+0x40 路口编号。</summary>
        const int GraphRva = 0xCA000C, GraphStride = 0x44;
        /// <summary>每个路口的城下用地：管理对象指针 + SiteOff 处是一棵 std::map（路口编号 → 记录），记录 +0x41C 起四个 int = 左上右下。
        /// 记录 +0x410 起是预先画好的地块（起点、终点、容量末尾三个指针；载入后终点被清回起点，内容还在，所以按容量算块数），每块 48 字节，+0x24 u16 第一小格、+0x28 u16 小格数。
        /// 小格在记录 +0x404（同样按容量算），每格 6 字节，前两个 u16 = 位置 ÷ 16。</summary>
        const int SiteMgrRva = 0xCD5E98, SiteOff = 0x3A88 + 0xA27F54, PlotsOff = 0x410, PlotStep = 48, PCellsOff = 0x404, PCellStep = 6, PCellHalf = 150;
        /// <summary>地图上的设施（矿山在里面）在总管理对象里的 Slot；金山在设施表里的序号（下一个是银山）；格子换成地图坐标的乘数 / 除数。</summary>
        /// <summary>领地在总管理对象里的 Slot（指针表，76 块）；领地的边：RVA 处是指针，指向 i32 段数，每段 = 领地甲、领地乙（等于领地总数 = 海）、线的条数，每条线 = 点数 + 点（i32 x、i32 y、float 粗细）。</summary>
        const int AreaSlot = 0x110, BorderRva = 0x1701504;
        /// <summary>街道的真实走向。线：RVA 处是数组指针（每项 = 点的指针、点数；点 = float x、float y、float 粗细），个数在 LineCountRva；
        /// 街道 → 线：vector 首尾，每项三个 u16 = 第几条线、从第几点、到第几点，次序同街道表；路口的中心：vector 首尾，每项 float x、float y、i32 条数、指针（u16：第几条线，最高位 = 线尾）。坐标 × WayScale = 地图坐标。</summary>
        const int LineRva = 0x13C15CC, LineCountRva = 0x13C162C, PieceRva = 0x13C163C, MeetRva = 0x13C15D8; const double WayScale = 204.8; const float WayFine = 20;
        const int SpotSlot = 0x80, MineGold = 56, SpotMulRva = 0xC6C210, SpotDivRva = 0xC69A58;
        Dictionary<int, (int[] rect, int[] plots, int[] links, int[][] shapes)> _sites;

        /// <summary>
        /// 路口：+4 名字、+0x24 领地、+0x28 / +0x2C 坐标、+0x30 城池 / 村庄指针、+0x34 位置的种类（0 空、2 正在筑城、3 城、15 村庄）。
        /// 街道：+0x04 / +0x08 中点、+0x0C / +0x10 两端路口、+0x14 路程、+0x18 等级、+0x1C 标志、+0x1D 地形（3、4 = 海路）。
        /// </summary>
        public WorldMap Map()
        {
            var w = new WorldMap();
            var t = Table(NodeAt); var castles = Table(CastleAt); var roads = Table(RoadAt);
            var sites = Sites();
            var sea = new HashSet<int>();
            int gn = (int)Math.Min(5000u, _pm.U32(_base + GraphRva));
            var g = new GameTable(0, gn, GraphStride, _pm.Read(_pm.U32(_base + GraphRva + 4), gn * GraphStride));
            for (int i = 0; i < gn; i++) if (g[i].U8(6) == 3 || g[i].U8(6) == 4) sea.Add(g[i].I32(0x40));
            var areas = new Dictionary<uint, int>();   // 领地指针 → 第几块
            long aLo = _pm.U32(_world + AreaSlot), aHi = _pm.U32(_world + AreaSlot + 4); for (long p = aLo; aLo != 0 && p < aHi && p - aLo < 4 * 1000; p += 4) areas[_pm.U32(p)] = areas.Count;
            for (int i = 0; i < t.Count; i++)
            {
                var r = t[i];
                var n = new MapNode { Id = i, Name = r.Text(4, 12), X = r.I32(0x28), Y = r.I32(0x2C), Kind = r.I32(0x34), Sea = sea.Contains(i) };
                if (n.X == 0 && n.Y == 0) continue;   // 没用的槽位
                if (n.Kind == MapNode.CastleAt) n.Castle = castles.IndexOf(r.U32(0x30));
                n.Area = areas.TryGetValue(r.U32(0x24), out int area) ? area : -1;
                if (sites.TryGetValue(i, out var site)) (n.Site, n.Plots, n.Links, n.Shapes) = site;
                w.Nodes.Add(n);
            }
            var ways = Ways(roads.Count);
            for (int i = 0; i < roads.Count; i++)
            {
                var r = roads[i]; int a = t.IndexOf(r.U32(0x0C)), b = t.IndexOf(r.U32(0x10));
                if (a >= 0 && b >= 0) w.Roads.Add(new Road { A = a, B = b, Len = r.I32(0x14), Type = r.I32(0x18), Flag = r.U8(0x1C), Terrain = r.U8(0x1D), X = r.I32(4), Y = r.I32(8), Way = i < ways.Length ? ways[i] : null });
            }
            w.Mines = Mines(); w.Borders = Borders(areas.Count);
            return w.Join();
        }

        Trace[] _ways;
        /// <summary>每条街道的真实走向，固定数据，读一次就够。数不对就当没有。</summary>
        Trace[] Ways(int roads)
        {
            if (_ways != null) return _ways; var none = new Trace[0];
            long lines = _pm.U32(_base + LineRva), at = _pm.U32(_base + PieceRva), end = _pm.U32(_base + PieceRva + 4), meet = _pm.U32(_base + MeetRva), meetEnd = _pm.U32(_base + MeetRva + 4); int n = (int)_pm.U32(_base + LineCountRva), m = (int)((end - at) / 6);
            if (lines == 0 || at == 0 || n <= 0 || n > 20000 || m <= 0 || m > roads) return none;
            float F(Rec r, int off) { uint u = r.U32(off); return BitConverter.ToSingle(BitConverter.GetBytes(u), 0); } int W(float v) => (int)Math.Round(v * WayScale);
            var head = _pm.Rec(lines, n * 8); var piece = _pm.Rec(at, m * 6); if (!head.Ok || !piece.Ok) return none; var pts = new int[n][];
            for (int i = 0; i < n; i++)
            {
                int c = head.I32(8 * i + 4); if (c < 2 || c > 20000) return none; var r = _pm.Rec(head.U32(8 * i), c * 12); if (!r.Ok) return none;
                var p = pts[i] = new int[c * 2]; for (int k = 0; k < c; k++) { p[2 * k] = W(F(r, 12 * k)); p[2 * k + 1] = W(F(r, 12 * k + 4)); }
            }
            // 线在路口前断开一小截（游戏盖一张路口的贴图），接到路口中心
            var hub = new Dictionary<int, (int x, int y)>(); int mc = (int)Math.Max(0, Math.Min(20000, (meetEnd - meet) / 16)); var mt = _pm.Rec(meet, mc * 16); if (mt.Ok) for (int i = 0; i < mc; i++) { int c = mt.I32(16 * i + 8); if (c <= 0 || c > 16) break; var l = _pm.Rec(mt.U32(16 * i + 12), c * 2); if (!l.Ok) break; for (int k = 0; k < c; k++) hub[l.U16(2 * k)] = (W(F(mt, 16 * i)), W(F(mt, 16 * i + 4))); }
            var o = new Trace[m];
            for (int i = 0; i < m; i++)
            {
                int l = piece.U16(6 * i), a = piece.U16(6 * i + 2), b = piece.U16(6 * i + 4); if (l >= n || a >= b || 2 * b + 1 >= pts[l].Length) return none;
                var p = new List<int>(2 * (b - a) + 6); if (a == 0 && hub.TryGetValue(l, out var h)) { p.Add(h.x); p.Add(h.y); } for (int k = 2 * a; k < 2 * b + 2; k++) p.Add(pts[l][k]); if (2 * b + 2 == pts[l].Length && hub.TryGetValue(l | 0x8000, out h)) { p.Add(h.x); p.Add(h.y); }
                o[i] = new Trace(p, WayFine);
            }
            return _ways = o;
        }

        List<AreaLine> _borders;
        /// <summary>领地的边，固定数据，读一次就够。数不对就当没有，不拿错的画。</summary>
        List<AreaLine> Borders(int areas)
        {
            if (_borders != null) return _borders;
            long at = _pm.U32(_base + BorderRva); int n = at == 0 ? 0 : (int)_pm.U32(at); at += 4; var l = new List<AreaLine>(); if (n <= 0 || n > 2000) return l;
            for (int i = 0; i < n; i++)
            {
                var head = _pm.Rec(at, 12); at += 12; if (!head.Ok) return new List<AreaLine>();
                int a = head.I32(0), b = head.I32(4), lines = head.I32(8); if (a < 0 || a >= areas || b < 0 || b > areas || lines < 1 || lines > 100) return new List<AreaLine>();
                for (; lines > 0; lines--)
                {
                    int m = (int)_pm.U32(at); at += 4; if (m < 2 || m > 20000) return new List<AreaLine>();
                    var r = _pm.Rec(at, m * 12); at += m * 12; if (!r.Ok) return new List<AreaLine>();
                    var p = new int[m * 2]; for (int k = 0; k < m; k++) { p[2 * k] = r.I32(k * 12); p[2 * k + 1] = r.I32(k * 12 + 4); }
                    l.Add(new AreaLine { A = a, B = b == areas ? -1 : b, P = p });
                }
            }
            return _borders = l;
        }

        /// <summary>金山、银山：+4 设施类型、+0x10 / +0x12 位置、+0x20 状态（1 没发现、2 已发现、255 这一局没有）。</summary>
        List<Mine> Mines()
        {
            var l = new List<Mine>();
            long lo = _pm.U32(_world + SpotSlot), hi = _pm.U32(_world + SpotSlot + 4), mul = _pm.U32(_base + SpotMulRva), div = _pm.U32(_base + SpotDivRva);
            var fac = Table(FacilityAt);
            for (long p = lo; lo != 0 && div != 0 && p < hi && p - lo < 4 * 5000; p += 4)
            {
                var r = _pm.Rec(_pm.U32(p), 0x24);
                int kind = fac.IndexOf(r.U32(4)), state = r.U8(0x20);
                if (kind != MineGold && kind != MineGold + 1 || state != 1 && state != 2) continue;
                l.Add(new Mine { X = (int)(r.U16(0x10) * mul / div), Y = (int)(r.U16(0x12) * mul / div), Silver = kind != MineGold, Found = state == 2 });
            }
            return l;
        }

        /// <summary>一块地的边界：小格中心的凸包，每个角往外推半格。</summary>
        static int[] Hull(List<(int x, int y)> cells)
        {
            var c = cells.Distinct().OrderBy(p => p.x).ThenBy(p => p.y).ToList(); if (c.Count == 0) return new int[0];
            long Turn((int x, int y) a, (int x, int y) b, (int x, int y) p) => (long)(b.x - a.x) * (p.y - a.y) - (long)(b.y - a.y) * (p.x - a.x);
            List<(int x, int y)> Half(IEnumerable<(int x, int y)> l) { var h = new List<(int x, int y)>(); foreach (var p in l) { while (h.Count > 1 && Turn(h[h.Count - 2], h[h.Count - 1], p) <= 0) h.RemoveAt(h.Count - 1); h.Add(p); } h.RemoveAt(h.Count - 1); return h; }
            var o = Half(c); o.AddRange(Half(Enumerable.Reverse(c))); double mx = c.Average(p => p.x), my = c.Average(p => p.y);
            return o.SelectMany(p => { double dx = p.x - mx, dy = p.y - my, l = Math.Max(1, Math.Sqrt(dx * dx + dy * dy)); return new[] { (int)(p.x + dx / l * PCellHalf), (int)(p.y + dy / l * PCellHalf) }; }).ToArray();
        }

        Dictionary<int, (int[] rect, int[] plots, int[] links, int[][] shapes)> Sites()
        {
            if (_sites != null) return _sites;   // 固定数据，读一次就够
            var r = new Dictionary<int, (int[], int[], int[], int[][])>();
            long mgr = _pm.U32(_base + SiteMgrRva), head = mgr == 0 ? 0 : _pm.U32(mgr + SiteOff);
            if (head == 0) return r;
            var st = new Stack<long>(); st.Push(_pm.U32(head + 4));
            while (st.Count > 0 && r.Count < 5000)
            {
                var d = _pm.Rec(st.Pop(), 0x440);
                if (!d.Ok || d.U8(0xD) != 0) continue;   // +0xD = 空节点标记
                long at = d.U32(0x14 + PlotsOff), n = (d.U32(0x14 + PlotsOff + 8) - at) / PlotStep;
                bool has = at != 0 && n > 0 && n <= DistrictSlots; var p = has ? _pm.Rec(at, (int)n * PlotStep) : default;
                int[] plots = null, links = null; int[][] shapes = null;
                if (has && p.Ok)
                {
                    plots = Enumerable.Range(0, (int)n).Select(k => (int)p.U16(k * PlotStep + 0x28)).ToArray(); links = Enumerable.Range(0, (int)n).Select(k => (int)p.U16(k * PlotStep + 0x2C)).ToArray();
                    long ca = d.U32(0x14 + PCellsOff), cn = (d.U32(0x14 + PCellsOff + 8) - ca) / PCellStep; var cells = ca != 0 && cn > 0 && cn <= 4096 ? _pm.Rec(ca, (int)cn * PCellStep) : default;
                    if (cells.Ok) shapes = Enumerable.Range(0, (int)n).Select(k => Hull(Enumerable.Range(p.U16(k * PlotStep + 0x24), plots[k]).Where(z => z < cn).Select(z => (cells.U16(z * PCellStep) * 16, cells.U16(z * PCellStep + 2) * 16)).ToList())).ToArray();
                }
                r[d.I32(0x10)] = (Enumerable.Range(0, 4).Select(k => d.I32(0x14 + 0x41C + k * 4)).ToArray(), plots, links, shapes);
                st.Push(d.U32(0)); st.Push(d.U32(8));
            }
            return _sites = r;
        }
    }
}
