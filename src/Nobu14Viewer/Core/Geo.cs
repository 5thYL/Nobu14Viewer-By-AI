using System;
using System.Collections.Generic;
using System.Linq;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Core
{
    /// <summary>
    /// 从街道网算出来的位置关系：哪座城直接对着敌城、隔几座城、每个路口离哪座城最近、哪些路口能筑城。
    /// 只用现在走得通的陆路：探明了的捷径算，未探明的和本局没有的不算，海路不算。每次刷新重算，城多了少了都跟着变。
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
                if (r.Sea || r.Hidden || r.Absent) continue;
                Link(r.A, r.B, r.Len); Link(r.B, r.A, r.Len);
            }
            foreach (var n in Map.Nodes.Where(n => n.Castle >= 0)) Next[n.Castle] = Walk(n);
            Spread();
        }
        void Any(int a, int b) { if (!_all.TryGetValue(a, out var l)) _all[a] = l = new List<int>(); l.Add(b); }
        void Link(int a, int b, int len) { if (!_adj.TryGetValue(a, out var l)) _adj[a] = l = new List<(int, int)>(); l.Add((b, len)); }
        List<(int to, int len)> Adj(int n) => _adj.TryGetValue(n, out var l) ? l : new List<(int, int)>();

        /// <summary>从一个路口走陆路、中间不经过别的城就能到的城。</summary>
        public List<(int castle, int len)> From(MapNode n) => Walk(n);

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

        void Spread() => Spread(Nearest, n => true, (a, b) => true);
        /// <summary>从 seed 的城出发往外走，走得到的路口归先到的那座；step = 这一步能不能走。</summary>
        void Spread(Dictionary<int, int> got, Func<MapNode, bool> seed, Func<int, int, bool> step)
        {
            var q = new SortedSet<(int d, int n, int c)>(Map.Nodes.Where(n => n.Castle >= 0 && seed(n)).Select(n => (0, n.Id, n.Castle)));
            while (q.Count > 0)
            {
                var (d, n, c) = q.Min; q.Remove(q.Min);
                if (got.ContainsKey(n)) continue;
                got[n] = c;
                foreach (var (to, len) in Adj(n)) if (!got.ContainsKey(to) && step(n, to)) q.Add((d + len, to, c));
            }
        }

        /// <summary>
        /// 领地里的地归领地里的哪座城：只在同一块领地里走，先到的那座；领地里走不到的归直线最近的一座。holds = 这座城算不算数（被别家占去的分城不算，那块地仍归领地的主人）。
        /// </summary>
        public Dictionary<int, int> Holder(Func<MapNode, bool> holds)
        {
            var got = new Dictionary<int, int>(); Spread(got, holds, (a, b) => Node[a].Area == Node[b].Area);
            var by = Map.Nodes.Where(n => n.Castle >= 0 && holds(n)).ToLookup(n => n.Area); double Far(MapNode a, MapNode b) => Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2);
            foreach (var n in Map.Nodes) if (!got.ContainsKey(n.Id) && by[n.Area].OrderBy(z => Far(z, n)).FirstOrDefault() is MapNode near) got[n.Id] = near.Castle;
            return got;
        }

        /// <summary>
        /// 每座自己的城距敌城隔几座城：1 = 接敌（与敌城相邻），2 = 中间隔着一座自己的城……走不到 = 没有这一项。
        /// </summary>
        public Dictionary<int, int> Depth(Func<int, bool> own)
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
            return Math.Max(L(a), L(b)) < Math.Min(R(a), R(b)) && Math.Max(T(a), T(b)) < Math.Min(B(a), B(b));
        }

        /// <summary>在 n 筑城以后，sites 里哪些地点因为用地重叠不能再筑（筑城判断的第 4 条，正反都一样）。</summary>
        public List<MapNode> Rivals(MapNode n, ICollection<int> sites) => Around(n.Id, 2).Where(m => sites.Contains(m) && !Always.Contains(m) && Overlap(n, Node[m])).Select(m => Node[m]).OrderByDescending(m => m.Size).ToList();

        /// <summary>
        /// 可筑城的路口，和收拢国人众以后才能筑的村庄。规则是从游戏自己的判断里读出来的（2026-12-21 用 1543 年的局面和「築城」画面的可选路口逐个对过，301 个全中）：
        /// 在自己的领地里，或离自己某座城两段路以内；是空的陆上路口；预设用地和两段路以内的城（含正在筑的）都不重叠；全国不到 350 座城。
        /// </summary>
        public (HashSet<int> now, HashSet<int> later) BuildSites(Func<int, bool> own, Func<int, bool> ownArea)
        {
            var now = new HashSet<int>(); var later = new HashSet<int>();
            if (Map.Nodes.Count(n => n.Castle >= 0 || n.Kind == MapNode.Building) >= MaxCastles) return (now, later);
            var reach = new HashSet<int>(Map.Nodes.Where(n => ownArea(n.Area)).Select(n => n.Id));
            foreach (var n in Map.Nodes.Where(n => n.Castle >= 0 && own(n.Castle))) reach.UnionWith(Around(n.Id, 2));
            foreach (int id in reach)
            {
                var n = Node[id];
                if (n.Sea || n.Kind != MapNode.Empty && n.Kind != MapNode.Village) continue;
                if (!Always.Contains(id) && Around(id, 2).Any(m => (Node[m].Kind == MapNode.CastleAt || Node[m].Kind == MapNode.Building) && Overlap(n, Node[m]))) continue;
                (n.Kind == MapNode.Empty ? now : later).Add(id);
            }
            return (now, later);
        }

        /// <summary>
        /// 只差用地被现有的城占着的地点（筑好会有区块的）→ 占着它的城在哪几个路口。这几座城都能撤（removable；游戏只能撤分城）、撤掉以后这里仍在能筑的范围内的才算。
        /// </summary>
        public Dictionary<int, List<int>> HeldSites(Func<int, bool> own, Func<int, bool> ownArea, Func<int, bool> removable)
        {
            var r = new Dictionary<int, List<int>>(); int count = Map.Nodes.Count(n => n.Castle >= 0 || n.Kind == MapNode.Building);
            foreach (var n in Map.Nodes)
            {
                if (n.Sea || n.Size == 0 || n.Kind != MapNode.Empty && n.Kind != MapNode.Village || Always.Contains(n.Id)) continue;
                var near = Around(n.Id, 2); var by = near.Where(m => (Node[m].Kind == MapNode.CastleAt || Node[m].Kind == MapNode.Building) && Overlap(n, Node[m])).ToList();
                if (by.Count == 0 || count - by.Count >= MaxCastles || by.Any(m => Node[m].Castle < 0 || !removable(Node[m].Castle))) continue;
                if (ownArea(n.Area) || near.Any(m => Node[m].Castle >= 0 && own(Node[m].Castle) && !by.Contains(m))) r[n.Id] = by;
            }
            return r;
        }
    }

    /// <summary>
    /// 一个区块的升级余地：现在几级、可升级几级、离下一级差多少开发度。
    /// 「现在就能升」游戏里看闪光就知道；这里要紧的是没到顶的格——往它身上投开发还有用，到顶的投了也升不了。门槛读自游戏参数。
    /// </summary>
    public sealed class UpState
    {
        /// <summary>现在的设施是几级（0 = 还没有）；开发到上限的百分之几；下一级要百分之几（0 = 没有下一级）；离那还差多少开发度。</summary>
        public int Level, Percent, Need, Gap;
        /// <summary>还能往上升几级（正在建的按建完算）；0 = 到顶了。</summary>
        public int Left;
        /// <summary>开发度已经够，现在就能升。</summary>
        public bool Ready;
        public bool Building, Top;
        /// <summary>下一级能建的设施；沿着升级线最后能到的设施。</summary>
        public List<RawFacility> Next = new List<RawFacility>(), Best = new List<RawFacility>();
        public int Cost => Next.Count > 0 ? Next.Min(f => f.Cost) : 0;
        public string Text => Building ? Left > 0 ? "建设中，完成后仍可升级" : "建设中，完成后满级" : Top ? "已满级" : Ready ? $"开发度已足，可升{Han(Level + 1)}级"
            : Need > 0 ? $"再开发 {Gap:N0} → {(Level == 0 ? "自动建" : "")}{Han(Level + 1)}级" : "";
        /// <summary>「商·市 差 26 → 二级」。</summary>
        public string Brief(District d) => "石商兵".Substring(Math.Max(0, d.Kind), 1) + "·" + (d.Facility.Length > 0 ? d.Facility : "空") + (Building ? " 建设中" : Ready ? " 可升" + Han(Level + 1) + "级" : $" 差 {Gap:N0}→{Han(Level + 1)}级");
        public static string Han(int n) => n == 1 ? "一" : n == 2 ? "二" : n == 3 ? "三" : n.ToString();

        public static UpState Of(District d, List<RawFacility> facs, GameParams p, bool allowCond, ISet<int> condMet = null)
        {
            var u = new UpState();
            if (d.Kind < 0 || d.Cap <= 0) return u;
            u.Percent = (int)(100L * d.Cur / d.Cap);
            RawFacility At(int id) => id >= 0 && facs != null && id < facs.Count ? facs[id] : null;
            var f = At(d.FacId);
            u.Level = f?.Tier ?? 0;
            u.Building = d.Building.Length > 0;
            if (p == null || facs == null) return u;
            List<RawFacility> Up(RawFacility x) => facs.Where(z => z.IsDistrictFacility && (x == null ? z.Pre < 0 && z.Tier == 1 : z.Pre == x.Id && z.Tier == x.Tier + 1) && z.Fits(d.Kind)
                && (z.Resource < 0 || z.Resource == d.ResId) && (allowCond || z.Cond == 0 || condMet != null && condMet.Contains(z.Cond))).ToList();
            // 沿升级线走到底：能到的最高一级
            var from = u.Building ? facs.FirstOrDefault(z => z.IsDistrictFacility && z.Name == d.Building) ?? f : f;
            var level = new List<RawFacility> { from };
            while (true)
            {
                var up = level.SelectMany(Up).Distinct().ToList();
                if (up.Count == 0) break;
                level = up; u.Left++;
            }
            u.Best = u.Left > 0 ? level : new List<RawFacility>();
            u.Next = u.Building ? new List<RawFacility>() : Up(f);
            u.Top = u.Left == 0 && !u.Building;
            if (u.Next.Count == 0) return u;
            u.Need = p.NeedFor(u.Level + 1);
            u.Gap = (int)Math.Max(0, ((long)u.Need * d.Cap + 99) / 100 - d.Cur);
            u.Ready = f != null && u.Gap == 0;
            return u;
        }

        /// <summary>这一格从现在的设施往上能到的全部设施（含现在的）。</summary>
        public static IEnumerable<RawFacility> Reach(District d, List<RawFacility> facs, bool allowCond, ISet<int> condMet)
        {
            var seen = new HashSet<int>(); var q = new Queue<RawFacility>();
            q.Enqueue(d.FacId >= 0 && d.FacId < facs.Count ? facs[d.FacId] : null);
            while (q.Count > 0)
            {
                var x = q.Dequeue();
                yield return x;
                foreach (var z in facs)
                    if (z.IsDistrictFacility && (x == null ? z.Pre < 0 && z.Tier == 1 : z.Pre == x.Id && z.Tier == x.Tier + 1) && z.Fits(d.Kind)
                        && (z.Resource < 0 || z.Resource == d.ResId) && (allowCond || z.Cond == 0 || condMet.Contains(z.Cond)) && seen.Add(z.Id)) q.Enqueue(z);
            }
        }
    }

    /// <summary>一座城的开发余地。</summary>
    public sealed class DevRoom
    {
        /// <summary>未满级的格，离下一级近的在前。</summary>
        public List<(District d, UpState u)> Open = new List<(District, UpState)>();
        /// <summary>还没开发的空地数；其中按现在的人口能开的；再开下一块要的人口、尚缺多少（0 = 不缺人口或没空地了）。</summary>
        public int Empty, OpenNow, NextPop; public long PopGap;
        /// <summary>「可扩 1」「差 863」；地都开满了 = 空。</summary>
        public string PlotText => Empty == 0 ? "" : OpenNow > 0 ? "可扩 " + OpenNow : PopGap > 0 ? "差 " + PopGap.ToString("N0") : "";
        /// <summary>现有的格都升到顶（不改类型、不扩张、不退回），石高 / 商业 / 兵舍上限各能再涨多少；每项全城最多 9999。</summary>
        public int[] Gain = new int[3];
        /// <summary>算 Gain 时每格选的设施。</summary>
        public Dictionary<int, int> Picks = new Dictionary<int, int>();
    }

    /// <summary>巡察能找到的一样东西：捷径、金山银山、区块特产。Castle = 巡察哪座城能找到。</summary>
    public sealed class Clue
    {
        public Castle Castle; public string Kind, Text; public Road Road; public Mine Mine;
        /// <summary>捷径一头是自己、一头是其他势力：敌军走未探明的捷径不会现形，要防。</summary>
        public bool Border;
    }

    public sealed partial class Store
    {
        /// <summary>全国还未探明的捷径和金山、银山（没发现的特产不算，和游戏里一样不显示）；自己的城按城查 FindsOf。</summary>
        public List<Clue> Finds { get; private set; } = new List<Clue>();
        public List<Clue> FindsOf(Castle c) => Finds.Where(f => f.Castle == c).ToList();
        void BuildFinds()
        {
            // 游戏的规则：东西归直线距离最近的那座城，巡察那座城就找到
            var at = Geo.Map.Nodes.Where(n => n.Castle >= 0).Select(n => (n, c: CastleByIdx(n.Castle))).Where(x => x.c != null).ToList();
            Castle Near(long x, long y) => at.Count == 0 ? null : at.OrderBy(p => (p.n.X - x) * (p.n.X - x) + (p.n.Y - y) * (p.n.Y - y)).First().c;
            int? Who(int node) => Geo.Nearest.TryGetValue(node, out int ci) ? CastleByIdx(ci)?.Force : null;
            var l = new List<Clue>();
            foreach (var r in Geo.Map.Roads.Where(r => r.Hidden && Geo.Node.ContainsKey(r.A) && Geo.Node.ContainsKey(r.B)))
                l.Add(new Clue { Castle = Near(r.X, r.Y), Kind = "捷径", Text = Geo.Node[r.A].Name + "–" + Geo.Node[r.B].Name, Road = r, Border = PlayerCid != null && (Who(r.A) == PlayerCid) != (Who(r.B) == PlayerCid) });
            foreach (var m in Geo.Map.Mines.Where(m => !m.Found)) l.Add(new Clue { Castle = Near(m.X, m.Y), Kind = "矿山", Text = m.Name, Mine = m });
            Finds = l;
        }
        /// <summary>「捷径 布部–佐世、伊秩–朝山；矿山 银山」。</summary>
        public static string FindText(IEnumerable<Clue> l) => string.Join("；", l.GroupBy(f => f.Kind).Select(g => g.Key + " " + string.Join("、", g.Select(f => f.Text + (f.Border ? "（通往敌境）" : "")))));

        public Geo Geo { get; private set; } = new Geo(null);
        public Dictionary<int, int> AreaForce { get; private set; } = new Dictionary<int, int>();
        /// <summary>能筑城的路口；收拢国人众以后能筑的村庄。</summary>
        public HashSet<int> Sites { get; private set; } = new HashSet<int>();
        public HashSet<int> LaterSites { get; private set; } = new HashSet<int>();
        /// <summary>其他势力领地里、攻下那块领地后就能筑的路口（含那边的国人众村庄），只列筑好后有区块的。规则同上，当全国都是自己的再算一遍，减去现在就能筑的。</summary>
        public HashSet<int> FoeSites { get; private set; } = new HashSet<int>();
        /// <summary>三种地点合在一起，判断用地互斥用。</summary>
        public HashSet<int> AllSites { get; private set; } = new HashSet<int>();
        /// <summary>撤掉一两座分城才能筑的地点 → 要撤的城。</summary>
        public Dictionary<int, List<Castle>> HeldSites { get; private set; } = new Dictionary<int, List<Castle>>();
        Dictionary<int, int> _depth = new Dictionary<int, int>();
        void BuildGeo(WorldMap map)
        {
            _room.Clear(); _siteDepth.Clear(); _siteCastle.Clear();
            Geo = new Geo(map);
            // 领地归谁 = 领地里那座本城归谁
            AreaForce = Geo.Map.Nodes.Where(n => n.Castle >= 0).Select(n => (n.Area, c: CastleByIdx(n.Castle))).Where(x => x.c != null && x.c.IsMain).GroupBy(x => x.Area).ToDictionary(g => g.Key, g => g.First().c.Force);
            (Sites, LaterSites) = PlayerCid == null ? (new HashSet<int>(), new HashSet<int>())
                : Geo.BuildSites(i => CastleByIdx(i)?.Force == PlayerCid, a => AreaForce.TryGetValue(a, out var f) && f == PlayerCid);
            FoeSites = new HashSet<int>();
            if (PlayerCid != null) { var (a1, a2) = Geo.BuildSites(_ => true, _ => true); FoeSites.UnionWith(a1.Concat(a2).Where(i => !Sites.Contains(i) && !LaterSites.Contains(i) && Geo.Node[i].Size > 0)); }
            AllSites = new HashSet<int>(Sites.Concat(LaterSites).Concat(FoeSites));
            HeldSites = PlayerCid == null ? new Dictionary<int, List<Castle>>() : Geo.HeldSites(i => CastleByIdx(i)?.Force == PlayerCid, a => AreaForce.TryGetValue(a, out var f) && f == PlayerCid, i => CastleByIdx(i)?.IsMain == false)
                .ToDictionary(x => x.Key, x => x.Value.Select(m => CastleByIdx(Geo.Node[m].Castle)).ToList());
            BuildFinds();
            _depth = Geo.Depth(i => PlayerCid != null && CastleByIdx(i)?.Force == PlayerCid);
            StartPeaks();
        }
        /// <summary>离最近的敌城隔几座城；1 = 直接接敌；0 = 走陆路到不了（隔着海）。</summary>
        public int DepthOf(Castle c) => c != null && _depth.TryGetValue(c.Idx, out var d) ? d : 0;
        readonly Dictionary<int, int> _siteDepth = new Dictionary<int, int>();
        /// <summary>在这个路口筑城的话，距敌隔几座城（算法同城池）。</summary>
        public int DepthOf(MapNode n)
        {
            if (_siteDepth.TryGetValue(n.Id, out var hit)) return hit;
            var near = Geo.From(n).Select(x => CastleByIdx(x.castle)).Where(c => c != null).ToList();
            var own = near.Where(c => c.Force == PlayerCid).Select(DepthOf).Where(d => d > 0).ToList();
            return _siteDepth[n.Id] = near.Any(c => c.Force != PlayerCid) ? 1 : own.Count > 0 ? own.Min() + 1 : 0;
        }
        /// <summary>可筑城、筑好后有区块的路口（只有自己能筑，看别家时没有）。筑了也没有区块的不算：花 8000 金只得一座不能发展的城（实筑芝生：石高、商业、兵舍、常备兵都是 0，民兵 430）。</summary>
        public List<MapNode> SitesInScope() => PlayerCid == null || CurCorps != null && CurCorps != PlayerCid ? new List<MapNode>() : Sites.Select(i => Geo.Node[i]).Where(n => n.Size > 0).ToList();
        readonly Dictionary<int, Castle> _siteCastle = new Dictionary<int, Castle>();
        /// <summary>
        /// 可筑城的地点当成一座城：完工那一刻的样子。前三块已开、依次是商业、兵舍、石高，还没有设施；其余未开；特产要到完工才随机，这里没有。
        /// 没有预设地块的地点 = null。
        /// </summary>
        public Castle SiteCastle(MapNode n)
        {
            if (n == null || n.Size == 0) return null;
            if (_siteCastle.TryGetValue(n.Id, out var hit)) return hit;
            var p = Tables.Params; var first = new[] { District.Commerce, District.Barrack, District.Koku };
            var c = new Castle { Id = "site:" + n.Id, Idx = -1000 - n.Id, Name = n.Name, Kind = "未建成", Force = PlayerCid ?? -1, Population = p?.NewPop ?? 0, Site = n };
            for (int i = 0; i < n.Size; i++)
            {
                var d = new District { Slot = i, Cells = n.Plots[i], Kind = i < 3 ? first[i] : District.Undeveloped };
                for (int k = 0; k < 3; k++) d.Apt[k] = i < 3 && p != null ? p.NewApt[k] : GameParams.NewAptRest;
                if (d.Kind >= 0) d.Cap = 3 * d.Cells * (d.Apt[d.Kind] + 1);
                if (n.Links != null) d.Links = Enumerable.Range(0, n.Size).Where(j => (n.Links[i] >> j & 1) != 0).ToList();
                if (n.Shapes != null) for (int j = 0; j + 1 < n.Shapes[i].Length; j += 2) d.Poly.Add((n.Shapes[i][j], n.Shapes[i][j + 1]));
                c.Districts.Add(d);
            }
            c.KokuMax = c.Districts.Where(d => d.Kind == District.Koku).Sum(d => d.Cap); c.CommercialMax = c.Districts.Where(d => d.Kind == District.Commerce).Sum(d => d.Cap); c.BarrackMax = c.Districts.Where(d => d.Kind == District.Barrack).Sum(d => d.Cap);
            return _siteCastle[n.Id] = c;
        }
        /// <summary>这个地点现在能不能筑、要先做什么，离哪座城近。</summary>
        public string SiteText(MapNode n) => HeldSites.TryGetValue(n.Id, out var by) ? (by.All(c => c.Force == PlayerCid) ? "撤除 " : "攻下并撤除 ") + string.Join("、", by.Select(c => c.Name)) + (n.Kind == MapNode.Village ? "，招揽国人众" : "") + " 后可筑" : (FoeSites.Contains(n.Id) ? (AreaForce.TryGetValue(n.Area, out var f) ? ForceLabel(f) : "敌方") + "领地" + (n.Kind == MapNode.Village ? " · 国人众村庄" : "")
            : LaterSites.Contains(n.Id) ? "招揽国人众后可筑" : n.Kind == MapNode.Building ? "正在筑城" : "可筑城") + (Geo.Nearest.TryGetValue(n.Id, out int ci) && CastleByIdx(ci) is Castle c ? " · 近 " + c.Name : "");
        /// <summary>和它用地重叠、只能二选一的地点（没有区块的不算：本来就不值得筑）。</summary>
        public List<MapNode> RivalsOf(MapNode n) => Geo.Rivals(n, HeldSites.ContainsKey(n.Id) ? new HashSet<int>(AllSites.Concat(HeldSites.Keys)) : AllSites).Where(m => m.Size > 0).ToList();
        /// <summary>出门就能走到的敌城（近的在前）。</summary>
        public List<(Castle c, int len)> Facing(Castle c) => c != null && Geo.Next.TryGetValue(c.Idx, out var l)
            ? l.Select(x => (CastleByIdx(x.castle), x.len)).Where(x => x.Item1 != null && x.Item1.Force != c.Force).ToList() : new List<(Castle, int)>();
        public static string DepthText(int d) => d == 0 ? "隔海" : d == 1 ? "接敌" : "隔 " + (d - 1) + " 城";

        public UpState UpOf(Castle c, District d) => UpState.Of(d, Tables.Facilities, Tables.Params, PlanGated,
            new HashSet<int>(c.Districts.Where(x => x.FacId >= 0 && x.FacId < Tables.Facilities.Count).Select(x => Tables.Facilities[x.FacId].Cond).Where(x => x != 0)));
        readonly Dictionary<Castle, DevRoom> _room = new Dictionary<Castle, DevRoom>();
        bool _roomGated;
        /// <summary>区块数据就地改过（只有自测会）：下次重算。</summary>
        internal void ForgetRooms() => _room.Clear();
        /// <summary>这座城的开发余地（按这次读到的数据算一次，存着用）。</summary>
        public DevRoom RoomOf(Castle c)
        {
            if (_roomGated != PlanGated) { _room.Clear(); _roomGated = PlanGated; }
            if (_room.TryGetValue(c, out var hit)) return hit;
            var r = new DevRoom { Empty = c.Districts.Count(d => d.Kind < 0) };
            r.Open = c.Districts.Select(d => (d, u: UpOf(c, d))).Where(x => x.u.Left > 0).OrderBy(x => x.u.Building ? int.MaxValue : x.u.Gap).ToList();
            if (r.Empty > 0 && Tables.Params != null)
            {
                int have = c.Districts.Count - r.Empty;
                r.OpenNow = Math.Max(0, Math.Min(r.Empty, Tables.Params.PlotsFor(c.Population) - have));
                if (have + r.OpenNow < c.Districts.Count) { r.NextPop = Tables.Params.PopFor(have + r.OpenNow + 1); r.PopGap = Math.Max(0, r.NextPop - c.Population); }
            }
            // 类型不变时各格选设施互不影响：一格换设施带来的变化 = 本格的 + 给相连各格的，逐格挑涨得最多的就是最好的
            var facs = Tables.Facilities;
            var met = new HashSet<int>(c.Districts.Where(x => x.FacId >= 0 && x.FacId < facs.Count).Select(x => facs[x.FacId].Cond).Where(x => x != 0));
            var sum = new int[3];
            foreach (var d in c.Districts.Where(d => d.Kind >= 0))
            {
                var now = d.FacId >= 0 && d.FacId < facs.Count ? facs[d.FacId] : null;
                int[] best = null; int id = d.FacId;
                foreach (var f in UpState.Reach(d, facs, PlanGated, met))
                {
                    var g = new int[3];
                    g[d.Kind] += 3 * d.Cells * ((f?.Self[d.Kind] ?? 0) - (now?.Self[d.Kind] ?? 0));
                    foreach (var o in c.Districts.Where(o => o.Kind >= 0 && d.Links.Contains(o.Slot))) g[o.Kind] += 3 * o.Cells * ((f?.Adj[o.Kind] ?? 0) - (now?.Adj[o.Kind] ?? 0));
                    if (best == null || g.Sum() > best.Sum()) { best = g; id = f?.Id ?? -1; }
                }
                r.Picks[d.Slot] = id;
                for (int k = 0; k < 3; k++) sum[k] += best[k];
            }
            var cap = new[] { c.KokuMax, c.CommercialMax, c.BarrackMax };
            for (int k = 0; k < 3; k++) r.Gain[k] = Math.Min(DevPlan.HardCap, cap[k] + sum[k]) - cap[k];
            return _room[c] = r;
        }
    }
}
