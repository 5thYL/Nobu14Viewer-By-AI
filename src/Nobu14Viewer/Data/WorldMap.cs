using System.Collections.Generic;
using System.Linq;
using Nobu14Viewer.Infra;

namespace Nobu14Viewer.Data
{
    /// <summary>地图节点（游戏里街道的路口）。每次刷新都从内存读：筑了新城 / 撤了城，这里跟着变。</summary>
    public sealed class MapNode
    {
        public const int Empty = 0, CastleAt = 3, Village = 15;
        public int Id, X, Y, Kind;
        /// <summary>城池序号；不是城 = -1。</summary>
        public int Castle = -1;
        public string Name = "";
        /// <summary>属于哪块领地（每块领地有且只有一座本城，本城归谁领地就归谁；游戏地图上的蓝线就是领地的边）。</summary>
        public int Area = -1;
        public bool Sea;
        /// <summary>游戏给这个路口预先划好的城下用地（左、上、右、下）；null = 没有。</summary>
        public int[] Site;
    }

    /// <summary>两个节点之间的一段路。Len = 游戏里的路程长度。</summary>
    public sealed class Road
    {
        public int A, B, Len, Type, Flag, Terrain;
        /// <summary>海路（3 近海 / 4 外海）。</summary>
        public bool Sea => Terrain >= 3;
        /// <summary>带标志的小路（含义没确认，多半是抄近道的隐蔽小路）：画成虚线，不拿来判断接不接敌。</summary>
        public bool Minor => Flag != 0;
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
        public int NeedFor(int level) => level <= 1 ? Auto : level == 2 ? Up2 : Up3;
        public bool Sane => Auto > 0 && Auto <= Up2 && Up2 <= Up3 && Up3 <= 100 && Extend >= 0 && Extend < 200000 && Rezone >= 0 && Rezone < 200000;

        public JObj ToJson() { var j = new JObj(); j["fac_auto"] = (long)Auto; j["fac_up2"] = (long)Up2; j["fac_up3"] = (long)Up3; j["extend"] = (long)Extend; j["rezone"] = (long)Rezone; return j; }
        public static GameParams FromJson(JObj j)
        {
            if (j == null) return null;
            var p = new GameParams { Auto = j.Int("fac_auto"), Up2 = j.Int("fac_up2"), Up3 = j.Int("fac_up3"), Extend = j.Int("extend"), Rezone = j.Int("rezone") };
            return p.Sane ? p : null;
        }
    }

    public sealed class WorldMap
    {
        public List<MapNode> Nodes = new List<MapNode>();
        public List<Road> Roads = new List<Road>();

        // 快照里一条一行字符串，免得几千条把文件撑大
        public JObj ToJson()
        {
            var j = new JObj();
            j["nodes"] = Nodes.Select(n => (object)$"{n.Id},{n.X},{n.Y},{n.Kind},{n.Castle},{n.Area},{(n.Sea ? 1 : 0)},{(n.Site == null ? "" : string.Join(" ", n.Site))},{n.Name}").ToList();
            j["roads"] = Roads.Select(r => (object)$"{r.A},{r.B},{r.Len},{r.Type},{r.Flag},{r.Terrain}").ToList();
            return j;
        }
        public static WorldMap FromJson(JObj j)
        {
            var w = new WorldMap();
            if (j == null) return w;
            foreach (var s in (j.Arr("nodes") ?? new List<object>()).OfType<string>())
            {
                var p = s.Split(new[] { ',' }, 9);
                if (p.Length == 9) w.Nodes.Add(new MapNode { Id = int.Parse(p[0]), X = int.Parse(p[1]), Y = int.Parse(p[2]), Kind = int.Parse(p[3]), Castle = int.Parse(p[4]), Area = int.Parse(p[5]), Sea = p[6] == "1", Site = p[7].Length == 0 ? null : p[7].Split(' ').Select(int.Parse).ToArray(), Name = p[8] });
            }
            foreach (var s in (j.Arr("roads") ?? new List<object>()).OfType<string>())
            {
                var p = s.Split(',').Select(int.Parse).ToArray();
                if (p.Length == 6) w.Roads.Add(new Road { A = p[0], B = p[1], Len = p[2], Type = p[3], Flag = p[4], Terrain = p[5] });
            }
            return w;
        }
    }
}
