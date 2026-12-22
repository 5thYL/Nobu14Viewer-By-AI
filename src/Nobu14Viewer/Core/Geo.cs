using System.Collections.Generic;
using System.Linq;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Core
{
    /// <summary>
    /// 从街道网算出来的位置关系：哪座城直接对着敌城、隔几座城、每个路口离哪座城最近、哪些路口能筑城。
    /// 只用陆路，不算海路和带标志的小路。每次刷新重算，城多了少了都跟着变。
    /// </summary>
    public sealed class Geo
    {
        public readonly WorldMap Map;
        readonly Dictionary<int, List<(int to, int len)>> _adj = new Dictionary<int, List<(int, int)>>();
        public readonly Dictionary<int, MapNode> Node;
        /// <summary>城 → 走陆路、中间不经过别的城就能到的城（近的在前）。</summary>
        public readonly Dictionary<int, List<(int castle, int len)>> Next = new Dictionary<int, List<(int, int)>>();
        /// <summary>路口 → 最近的城（按路程）。</summary>
        public readonly Dictionary<int, int> Nearest = new Dictionary<int, int>();
        readonly Dictionary<int, List<int>> _all = new Dictionary<int, List<int>>();

        public Geo(WorldMap map)
        {
            Map = map ?? new WorldMap();
            Node = Map.Nodes.ToDictionary(n => n.Id);
            foreach (var r in Map.Roads)
            {
                if (!Node.ContainsKey(r.A) || !Node.ContainsKey(r.B)) continue;
                Any(r.A, r.B); Any(r.B, r.A);
                if (r.Sea || r.Minor) continue;
                Link(r.A, r.B, r.Len); Link(r.B, r.A, r.Len);
            }
            foreach (var n in Map.Nodes.Where(n => n.Castle >= 0)) Next[n.Castle] = Walk(n);
            Spread();
        }
        void Any(int a, int b) { if (!_all.TryGetValue(a, out var l)) _all[a] = l = new List<int>(); l.Add(b); }
        void Link(int a, int b, int len) { if (!_adj.TryGetValue(a, out var l)) _adj[a] = l = new List<(int, int)>(); l.Add((b, len)); }
        List<(int to, int len)> Adj(int n) => _adj.TryGetValue(n, out var l) ? l : new List<(int, int)>();

        List<(int, int)> Walk(MapNode from)
        {
            var best = new Dictionary<int, int>(); var q = new SortedSet<(int d, int n)> { (0, from.Id) }; var hit = new List<(int, int)>();
            while (q.Count > 0)
            {
                var (d, n) = q.Min; q.Remove(q.Min);
                if (best.ContainsKey(n)) continue;
                best[n] = d;
                if (n != from.Id && Node[n].Castle >= 0) { hit.Add((Node[n].Castle, d)); continue; }   // 到了一座城就停，不穿过去
                foreach (var (to, len) in Adj(n)) if (!best.ContainsKey(to)) q.Add((d + len, to));
            }
            return hit;
        }

        void Spread()
        {
            var q = new SortedSet<(int d, int n, int c)>(Map.Nodes.Where(n => n.Castle >= 0).Select(n => (0, n.Id, n.Castle)));
            while (q.Count > 0)
            {
                var (d, n, c) = q.Min; q.Remove(q.Min);
                if (Nearest.ContainsKey(n)) continue;
                Nearest[n] = c;
                foreach (var (to, len) in Adj(n)) if (!Nearest.ContainsKey(to)) q.Add((d + len, to, c));
            }
        }

        /// <summary>
        /// 每座自己的城离敌城隔几座城：1 = 出门就是敌城（直接接敌），2 = 中间隔着一座自己的城……走不到 = 没有这一项。
        /// </summary>
        public Dictionary<int, int> Depth(System.Func<int, bool> own)
        {
            var r = new Dictionary<int, int>(); var q = new Queue<int>();
            foreach (var kv in Next) if (own(kv.Key) && kv.Value.Any(x => !own(x.castle))) { r[kv.Key] = 1; q.Enqueue(kv.Key); }
            while (q.Count > 0)
            {
                int c = q.Dequeue();
                foreach (var (to, _) in Next[c]) if (own(to) && !r.ContainsKey(to) && Next.ContainsKey(to)) { r[to] = r[c] + 1; q.Enqueue(to); }
            }
            return r;
        }

        // ---------------- 筑城 ----------------
        /// <summary>全国城数的上限（到了就不能再筑）。</summary>
        public const int MaxCastles = 350;
        /// <summary>末森、墨俣、海津、宮尾：不看用地挤不挤，总能筑。</summary>
        static readonly HashSet<int> Always = new HashSet<int> { 122, 140, 181, 1000 };
        const int Cell = 512, Shrink = 1000;

        /// <summary>从 n 走 steps 段路以内的路口（海路、小路都算，和游戏一样）。</summary>
        HashSet<int> Around(int n, int steps)
        {
            var seen = new HashSet<int> { n }; var edge = new List<int> { n };
            for (int s = 0; s < steps; s++) { var nx = new List<int>(); foreach (int a in edge) if (_all.TryGetValue(a, out var l)) foreach (int b in l) if (seen.Add(b)) nx.Add(b); edge = nx; }
            seen.Remove(n);
            return seen;
        }
        static bool Overlap(MapNode a, MapNode b)
        {
            if (a.Site == null || b.Site == null) return false;
            int L(MapNode n) => n.Site[0] * Cell + Shrink; int T(MapNode n) => n.Site[1] * Cell + Shrink; int R(MapNode n) => n.Site[2] * Cell - Shrink; int B(MapNode n) => n.Site[3] * Cell - Shrink;
            return System.Math.Max(L(a), L(b)) < System.Math.Min(R(a), R(b)) && System.Math.Max(T(a), T(b)) < System.Math.Min(B(a), B(b));
        }

        /// <summary>
        /// 现在能筑城的路口，和收拢国人众以后才能筑的村庄。规则是从游戏自己的判断里读出来的（2026-12-21 用 1543 年的局面和「築城」画面的可选路口逐个对过，301 个全中）：
        /// 在自己的领地里，或离自己某座城两段路以内；是空的陆上路口；预设用地和两段路以内的城都不重叠；全国不到 350 座城。
        /// </summary>
        public (HashSet<int> now, HashSet<int> later) BuildSites(System.Func<int, bool> own, System.Func<int, bool> ownArea)
        {
            var now = new HashSet<int>(); var later = new HashSet<int>();
            if (Map.Nodes.Count(n => n.Castle >= 0) >= MaxCastles) return (now, later);
            var reach = new HashSet<int>(Map.Nodes.Where(n => ownArea(n.Area)).Select(n => n.Id));
            foreach (var n in Map.Nodes.Where(n => n.Castle >= 0 && own(n.Castle))) reach.UnionWith(Around(n.Id, 2));
            foreach (int id in reach)
            {
                var n = Node[id];
                if (n.Sea || n.Kind != MapNode.Empty && n.Kind != MapNode.Village) continue;
                if (!Always.Contains(id) && Around(id, 2).Any(m => Node[m].Kind == MapNode.CastleAt && Overlap(n, Node[m]))) continue;
                (n.Kind == MapNode.Empty ? now : later).Add(id);
            }
            return (now, later);
        }
    }

    /// <summary>一个区块的设施能不能升级。门槛读自游戏参数。</summary>
    public sealed class UpState
    {
        /// <summary>现在的设施是几级（0 = 还没有）；开发到上限的百分之几；下一级要百分之几（0 = 没有下一级）。</summary>
        public int Level, Percent, Need;
        /// <summary>现在就能升。</summary>
        public bool Ready;
        public bool Building, Top;
        /// <summary>下一级能建的设施。</summary>
        public List<RawFacility> Next = new List<RawFacility>();
        public int Cost => Next.Count > 0 ? Next.Min(f => f.Cost) : 0;
        public string Text => Building ? "建设中" : Ready ? $"可升{Han(Level + 1)}级（{Cost:N0}）" : Top ? "已到顶" : Need > 0 ? (Level == 0 ? $"到 {Need}% 自动建一级" : $"到 {Need}% 可升{Han(Level + 1)}级") : "";
        /// <summary>「市→三齋市 / 茶室」：能升成哪些。</summary>
        public string Choices(District d) => d.Facility + "→" + string.Join(" / ", Next.Select(f => f.Name));
        public static string Han(int n) => n == 1 ? "一" : n == 2 ? "二" : n == 3 ? "三" : n.ToString();

        public static UpState Of(District d, List<RawFacility> facs, GameParams p, bool allowCond, ISet<int> condMet = null)
        {
            var u = new UpState();
            if (d.Kind < 0 || d.Cap <= 0) return u;
            u.Percent = (int)(100L * d.Cur / d.Cap);
            var f = d.FacId >= 0 && facs != null && d.FacId < facs.Count ? facs[d.FacId] : null;
            u.Level = f?.Tier ?? 0;
            u.Building = d.Building.Length > 0;
            if (p == null || facs == null) return u;
            if (f == null) { u.Need = p.Auto; return u; }
            u.Next = facs.Where(x => x.IsDistrictFacility && x.Pre == f.Id && x.Tier == f.Tier + 1 && x.Fits(d.Kind) && (x.Resource < 0 || x.Resource == d.ResId)
                                     && (allowCond || x.Cond == 0 || condMet != null && condMet.Contains(x.Cond))).ToList();
            if (u.Next.Count == 0) { u.Top = true; return u; }
            u.Need = p.NeedFor(u.Level + 1);
            u.Ready = !u.Building && 100L * d.Cur >= (long)u.Need * d.Cap;
            return u;
        }
    }

    public sealed partial class Store
    {
        public Geo Geo { get; private set; } = new Geo(null);
        public Dictionary<int, int> AreaForce { get; private set; } = new Dictionary<int, int>();
        /// <summary>能筑城的路口；收拢国人众以后能筑的村庄。</summary>
        public HashSet<int> Sites { get; private set; } = new HashSet<int>();
        public HashSet<int> LaterSites { get; private set; } = new HashSet<int>();
        Dictionary<int, int> _depth = new Dictionary<int, int>();
        void BuildGeo(WorldMap map)
        {
            Geo = new Geo(map);
            // 领地归谁 = 领地里那座本城归谁
            AreaForce = Geo.Map.Nodes.Where(n => n.Castle >= 0).Select(n => (n.Area, c: CastleByIdx(n.Castle))).Where(x => x.c != null && x.c.IsMain).GroupBy(x => x.Area).ToDictionary(g => g.Key, g => g.First().c.Force);
            (Sites, LaterSites) = PlayerCid == null ? (new HashSet<int>(), new HashSet<int>())
                : Geo.BuildSites(i => CastleByIdx(i)?.Force == PlayerCid, a => AreaForce.TryGetValue(a, out var f) && f == PlayerCid);
            _depth = Geo.Depth(i => PlayerCid != null && CastleByIdx(i)?.Force == PlayerCid);
        }
        /// <summary>离最近的敌城隔几座城；1 = 直接接敌；0 = 走陆路到不了（隔着海）。</summary>
        public int DepthOf(Castle c) => c != null && _depth.TryGetValue(c.Idx, out var d) ? d : 0;
        /// <summary>出门就能走到的敌城（近的在前）。</summary>
        public List<(Castle c, int len)> Facing(Castle c) => c != null && Geo.Next.TryGetValue(c.Idx, out var l)
            ? l.Select(x => (CastleByIdx(x.castle), x.len)).Where(x => x.Item1 != null && x.Item1.Force != c.Force).ToList() : new List<(Castle, int)>();
        public static string DepthText(int d) => d == 0 ? "隔海" : d == 1 ? "接敌" : "隔 " + (d - 1) + " 城";

        public UpState UpOf(Castle c, District d) => UpState.Of(d, Tables.Facilities, Tables.Params, PlanGated,
            new HashSet<int>(c.Districts.Where(x => x.FacId >= 0 && x.FacId < Tables.Facilities.Count).Select(x => Tables.Facilities[x.FacId].Cond).Where(x => x != 0)));
        /// <summary>这座城现在能升级的区块。</summary>
        public List<(District d, UpState u)> Ready(Castle c) => c.Districts.Select(d => (d, u: UpOf(c, d))).Where(x => x.u.Ready).ToList();
    }
}
