using System;
using System.Collections.Generic;
using System.Linq;
using Nobu14Viewer.Infra;

namespace Nobu14Viewer.Data
{
    /// <summary>地图节点（游戏里街道的路口）。每次刷新都从内存读：筑了新城 / 撤了城，这里跟着变。</summary>
    public sealed class MapNode
    {
        /// <summary>Building = 正在筑城：已占住用地，完工才变成 CastleAt、才有城池数据。</summary>
        public const int Empty = 0, Building = 2, CastleAt = 3, Village = 15;
        public int Id, X, Y, Kind;
        /// <summary>城池序号；不是城 = -1。</summary>
        public int Castle = -1;
        public string Name = "";
        /// <summary>属于哪块领地（每块领地有且只有一座本城，本城归谁领地就归谁）；编号和 AreaLine 里的一致。</summary>
        public int Area = -1;
        public bool Sea;
        /// <summary>游戏给这个路口预先划好的城下用地（左、上、右、下）；null = 没有。</summary>
        public int[] Site;
        /// <summary>游戏给这个路口预先画好的地块，各有几小格；块数 = 在这里筑城最多能有几块区块（和筑好以后一模一样）。
        /// null = 没有画过：能筑城，但筑好也一块区块都没有（游戏筑城时会提醒「城下町在此地形無法期待發展」；实筑过一座核对）。</summary>
        public int[] Plots;
        /// <summary>每块预设地块的大致边界（地图坐标，x y 交替），由小格位置外扩半格围成；筑好以后的准确边界由游戏算。</summary>
        public int[][] Shapes;
        /// <summary>每块预设地块和哪几块相连，一位一块（筑好以后照搬）。</summary>
        public int[] Links;
        /// <summary>在这里筑城最多能有几块区块。</summary>
        public int Size => Plots?.Length ?? 0;
        /// <summary>格数：各块小格合计，决定上限能做到多高（见 Castle.Cells）。</summary>
        public int Cells => Plots?.Sum() ?? 0;
    }

    /// <summary>两个节点之间的一段路。Len = 游戏里的路程长度。</summary>
    public sealed class Road
    {
        public int A, B, Len, Type, Flag, Terrain;
        /// <summary>路中间经过的一点（路是弯的，不一定在两端连线上）。</summary>
        public int X, Y;
        /// <summary>海路（3 近海 / 4 外海）。</summary>
        public bool Sea => Terrain >= 3;
        // 标志是从游戏自己的判断里读出来的（2026-12-21）：1 = 捷径；2 = 还未探明；0x10 = 开局时没抽中，这一局里没有这条路
        /// <summary>捷径（已探明的也算）。</summary>
        public bool Shortcut => (Flag & 1) != 0;
        /// <summary>这一局里根本没有的捷径：怎么找都找不到，地图上不画。</summary>
        public bool Absent => (Flag & 0x10) != 0;
        /// <summary>有，但还未探明：巡察离它最近的城能找到，在旁边筑城也会找到。</summary>
        public bool Hidden => !Absent && (Flag & 2) != 0;
    }

    /// <summary>一段领地的边：游戏地图上的蓝线，靠海的就是海岸。首尾相接围成一块块领地。佐渡、天草、小豆岛、能島游戏没画边。</summary>
    public sealed class AreaLine
    {
        /// <summary>两边各是哪块领地；另一边是海时 B = -1。</summary>
        public int A, B;
        /// <summary>折线，地图坐标，x y 交替。</summary>
        public int[] P;
    }

    /// <summary>金山 / 银山。本局没有的不列。</summary>
    public sealed class Mine
    {
        public int X, Y; public bool Silver, Found;
        public string Name => Silver ? "银山" : "金山";
    }

    /// <summary>
    /// 游戏参数（param_pk.n14 里的数，读的是游戏运行时正在用的值，玩家改过 param 就跟着变）。null = 没读到，相关判断不做。
    /// </summary>
    public sealed class GameParams
    {
        /// <summary>区块开发到百分之几：自动建成一级 / 能升二级 / 能升三级。</summary>
        public int Auto, Up2, Up3;
        /// <summary>扩张、更改区块类型的资金。</summary>
        public int Extend, Rezone;
        /// <summary>开第 4、5 … 10 块地各要多少人口（前三块不要）。</summary>
        public int[] PlotPop = new int[0];
        /// <summary>新筑的城：前三块区块的基础适性（石高、商业、兵舍；第 4 块起游戏固定是 NewAptRest）、完工时的人口。</summary>
        public int[] NewApt = new int[0]; public int NewPop; public const int NewAptRest = 2;
        /// <summary>这么多人口最多能有几块开发了的地。</summary>
        public int PlotsFor(long pop) => 3 + PlotPop.Count(v => pop >= v);
        /// <summary>要有 n 块地得多少人口。</summary>
        public int PopFor(int n) => n <= 3 || PlotPop.Length == 0 ? 0 : PlotPop[Math.Min(n - 4, PlotPop.Length - 1)];
        public int NeedFor(int level) => level <= 1 ? Auto : level == 2 ? Up2 : Up3;
        public bool Sane => Auto > 0 && Auto <= Up2 && Up2 <= Up3 && Up3 <= 100 && Extend >= 0 && Extend < 200000 && Rezone >= 0 && Rezone < 200000
            && PlotPop.Length == 7 && PlotPop[0] > 0 && PlotPop.Zip(PlotPop.Skip(1), (a, b) => a <= b).All(x => x)
            && NewApt.Length == 3 && NewApt.All(v => v >= 0 && v < 32) && NewPop >= 0;

        public JObj ToJson() { var j = new JObj(); j["fac_auto"] = (long)Auto; j["fac_up2"] = (long)Up2; j["fac_up3"] = (long)Up3; j["extend"] = (long)Extend; j["rezone"] = (long)Rezone; j["plot_pop"] = PlotPop.Select(v => (object)(long)v).ToList(); j["new_apt"] = NewApt.Select(v => (object)(long)v).ToList(); j["new_pop"] = (long)NewPop; return j; }
        public static GameParams FromJson(JObj j)
        {
            if (j == null) return null;
            var p = new GameParams { Auto = j.Int("fac_auto"), Up2 = j.Int("fac_up2"), Up3 = j.Int("fac_up3"), Extend = j.Int("extend"), Rezone = j.Int("rezone"), NewPop = j.Int("new_pop"),
                NewApt = (j.Arr("new_apt") ?? new List<object>()).Select(v => (int)Json.ToLong(v)).ToArray(),
                PlotPop = (j.Arr("plot_pop") ?? new List<object>()).Select(v => (int)Json.ToLong(v)).ToArray() };
            return p.Sane ? p : null;
        }
    }

    public sealed class WorldMap
    {
        public List<MapNode> Nodes = new List<MapNode>();
        public List<Road> Roads = new List<Road>();
        public List<Mine> Mines = new List<Mine>();
        public List<AreaLine> Borders = new List<AreaLine>();

        // 快照里一条一行字符串，免得几千条把文件撑大
        public JObj ToJson()
        {
            var j = new JObj();
            j["nodes"] = Nodes.Select(n => (object)$"{n.Id},{n.X},{n.Y},{n.Kind},{n.Castle},{n.Area},{(n.Sea ? 1 : 0)},{(n.Site == null ? "" : string.Join(" ", n.Site))},{(n.Plots == null ? "" : string.Join(" ", n.Plots))},{(n.Links == null || n.Castle >= 0 ? "" : string.Join(" ", n.Links))},{(n.Shapes == null || n.Castle >= 0 ? "" : string.Join(";", n.Shapes.Select(q => string.Join(" ", q.Select((v, i) => (v - (i % 2 == 0 ? n.X : n.Y)) / 16)))))},{n.Name}").ToList();
            j["roads"] = Roads.Select(r => (object)$"{r.A},{r.B},{r.Len},{r.Type},{r.Flag},{r.Terrain},{r.X},{r.Y}").ToList();
            j["mines"] = Mines.Select(m => (object)$"{m.X},{m.Y},{(m.Silver ? 1 : 0)},{(m.Found ? 1 : 0)}").ToList();
            j["borders"] = Borders.Select(b => (object)$"{b.A},{b.B},{string.Join(",", b.P)}").ToList();
            return j;
        }
        public static WorldMap FromJson(JObj j)
        {
            var w = new WorldMap();
            if (j == null) return w;
            foreach (var s in (j.Arr("nodes") ?? new List<object>()).OfType<string>())
            {
                int[] Ints(string t) => t.Length == 0 ? null : t.Split(' ').Select(int.Parse).ToArray();
                var p = s.Split(new[] { ',' }, 12); if (p.Length != 12) continue;
                var n = new MapNode { Id = int.Parse(p[0]), X = int.Parse(p[1]), Y = int.Parse(p[2]), Kind = int.Parse(p[3]), Castle = int.Parse(p[4]), Area = int.Parse(p[5]), Sea = p[6] == "1", Site = Ints(p[7]), Plots = Ints(p[8]), Links = Ints(p[9]), Name = p[11] };
                if (p[10].Length > 0) n.Shapes = p[10].Split(';').Select(q => Ints(q).Select((v, i) => v * 16 + (i % 2 == 0 ? n.X : n.Y)).ToArray()).ToArray();
                w.Nodes.Add(n);
            }
            foreach (var s in (j.Arr("roads") ?? new List<object>()).OfType<string>())
            {
                var p = s.Split(',').Select(int.Parse).ToArray();
                if (p.Length == 8) w.Roads.Add(new Road { A = p[0], B = p[1], Len = p[2], Type = p[3], Flag = p[4], Terrain = p[5], X = p[6], Y = p[7] });
            }
            foreach (var s in (j.Arr("mines") ?? new List<object>()).OfType<string>())
            {
                var p = s.Split(',').Select(int.Parse).ToArray();
                if (p.Length == 4) w.Mines.Add(new Mine { X = p[0], Y = p[1], Silver = p[2] == 1, Found = p[3] == 1 });
            }
            foreach (var s in (j.Arr("borders") ?? new List<object>()).OfType<string>()) { var p = s.Split(',').Select(int.Parse).ToArray(); w.Borders.Add(new AreaLine { A = p[0], B = p[1], P = p.Skip(2).ToArray() }); }
            return w;
        }
    }
}
