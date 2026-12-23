using System;
using System.Collections.Generic;
using System.Linq;

namespace Nobu14Viewer.Data
{
    // 城池：数值、最大兵力、城下区块
    public sealed partial class LiveGame
    {
        /// <summary>城池 +0x8C → 城名对象，名字在它的 +4。</summary>
        const int CaName = 0x8C, NameVt = 0xB45268;
        string[] _castleName;   // 这一轮的城名，按编号
        string CastleName(int i)
        {
            if (_castleName == null)
            {
                var t = Table(CastleAt);
                _castleName = Enumerable.Range(0, t.Count).Select(k => _pm.Rec(t[k].U32(CaName), 28)).Select(r => r.U32(0) == (uint)(_base + NameVt) ? r.Text(4, 24) : "").ToArray();
            }
            return i < 0 ? "" : _castleName[i];
        }
        /// <summary>城池指针 → 编号；不是城，或者是没用上的空城位（没有名字）= -1。</summary>
        int NamedCastle(long ptr) { int i = Table(CastleAt).IndexOf(ptr); return i >= 0 && CastleName(i).Length > 0 ? i : -1; }

        /// <summary>常备兵 / 领民兵公式里的几个系数（模块里的参数）；政策表在总管理对象里的 Slot。</summary>
        const int LevyNumRva = 0xC6CE84, LevyDenRva = 0xC6CE8C, StandRva = 0xC6CFCC, PolicySlot = 0x1B8, PolicyStride = 0x154;

        /// <summary>政策定义：(序号, 领民兵加成, 本城常备兵加成, 分城常备兵加成)，每 1 = 10%。</summary>
        List<(int id, int levy, int main, int branch)> Policies()
        {
            long lo = _pm.U32(_world + PolicySlot), hi = _pm.U32(_world + PolicySlot + 4);
            var l = new List<(int, int, int, int)>();
            for (int i = 0; lo != 0 && i < (hi - lo) / 4 && i < 512; i++)
            {
                var r = _pm.Rec(_pm.U32(lo + i * 4), PolicyStride);
                if (r.Ok) l.Add((i, r.I8(0x111 + 11), r.I8(0x111 + 12), r.I8(0x111 + 45)));
            }
            return l;
        }

        public List<Castle> Castles()
        {
            var outp = new List<Castle>();
            var t = Table(CastleAt); var forces = Table(ForceAt); var fac = Table(FacilityAt);
            var names = Enumerable.Range(0, fac.Count).Select(i => fac[i].Text(4, 56)).ToList();
            long Or(int rva, long d) { long v = _pm.U32(_base + rva); return v == 0 ? d : v; }
            long g1 = Or(LevyNumRva, 1), g2 = Or(LevyDenRva, 6), stand = Or(StandRva, 4);
            var policies = Policies();
            var sums = new Dictionary<int, (int levy, int main, int branch)>();

            for (int i = 0; i < t.Count; i++)
            {
                var r = t[i];
                string name = CastleName(i);
                long pop = r.U32(0xA4);
                if (name.Length == 0 || pop <= 0) continue;
                int force = ForceIdx(r.U32(0x14));
                if (!sums.TryGetValue(force, out var pol))
                {
                    long body = force < 0 ? 0 : forces[force].U32(ForceBody);
                    if (body != 0)
                        foreach (var p in policies)
                            if ((_pm.U32(body + BodyPolicies + p.id / 32 * 4) >> (p.id % 32) & 1) != 0) { pol.levy += p.levy; pol.main += p.main; pol.branch += p.branch; }
                    sums[force] = pol;
                }
                var c = new Castle
                {
                    Id = i.ToString(), Idx = i, Name = name, Force = force, Population = pop, CurrentSoldiers = r.U16(0x18), Loyalty = r.I8(0xBA),
                    Commercial = r.U16(0xA8), Koku = r.U16(0xAA), Barrack = r.U16(0xAC), CommercialMax = r.U16(0xAE), KokuMax = r.U16(0xB0), BarrackMax = r.U16(0xB2),
                    P11 = pol.levy, P12 = pol.main, P45 = pol.branch,
                };
                // 本城 / 分城：城郭类型是设施表的前 7 条 = 本城
                int kind = fac.IndexOf(_pm.U32(_pm.U32(r.Addr + 0x94) + 4));
                c.IsMain = kind >= 0 && kind < 7;
                c.Kind = c.IsMain ? "本城" : "分城";
                c.PolicyModStand = c.IsMain ? pol.main : pol.branch;
                for (int j = 0; j < 7; j++)   // 城郭设施：+0xDC 领民兵、+0xDE 常备兵加成
                {
                    var f = _pm.Rec(r.U32(0xBC + j * 4), 0xE0);
                    int v8 = f.I16(0xDC), v9 = f.I16(0xDE);
                    c.F8 += v8; c.F9 += v9;
                    if (v8 != 0 || v9 != 0) c.FacilityDetail.Add((f.Text(4, 56), v8, v9));
                }
                c.LevyBase = FloorDiv(FloorDiv(pop * g1, g2) * c.Loyalty, 100);
                c.StandingBase = FloorDiv(stand * c.Barrack, 2);
                c.MaxLevy = FloorDiv(c.LevyBase * (c.F8 + 10 * (c.P11 + 10)), 100);
                c.MaxStanding = FloorDiv(c.StandingBase * (100 + c.F9 + 10 * c.PolicyModStand), 100);
                c.Districts = Districts(r, names);
                outp.Add(c);
            }
            Rezoning(outp);
            return outp;
        }

        /// <summary>
        /// 正在更改类型、正在扩张的区块。动工期间区块自己的记录一点不变，改成什么写在执行武将的任务里（武将 +0xB4）：
        /// 任务 +0x0C → +0x04 → +0x08 = 区块指针、+0x0C = 0x13（目标是区块）；任务 +0x4C = 目标类型 0 石高 / 1 商业 / 2 兵舍。
        /// 2026-12-23 在游戏里各下一条命令核对过：改兵舍 = 2、改农业 = 0、扩张成商业 = 1。
        /// </summary>
        const int TaskGoal = 0x4C, PlotTarget = 0x13;
        void Rezoning(List<Castle> all)
        {
            var t = Table(OfficerAt); var castles = Table(CastleAt); Dictionary<int, Castle> by = null;
            for (int i = 0; i < t.Count; i++)
            {
                long task = t[i].U32(OfTask); if (task == 0) continue;
                var cmd = CommandOf(_pm.U32(task)); if (cmd != "更改" && cmd != "扩张") continue;
                var node = _pm.Rec(_pm.U32(_pm.U32(task + 0x0C) + 4), 0x10); long plot = node.U32(8); int goal = (int)_pm.U32(task + TaskGoal);
                if (node.U32(0x0C) != PlotTarget || goal < 0 || goal > 2) continue;
                by = by ?? all.ToDictionary(c => c.Idx);
                int at = castles.IndexOf(_pm.U32(plot + 4)); if (at >= 0 && by.TryGetValue(at, out var home) && home.Districts.FirstOrDefault(d => d.Slot == _pm.U32(plot + 0x10)) is District it) it.Next = goal;
            }
        }

        static long FloorDiv(long a, long b) { long q = a / b; if (a % b != 0 && ((a < 0) != (b < 0))) q--; return q; }

        /// <summary>
        /// 城下区块：嵌在城池记录 +0x211C 起，10 格、步长 0x14C。2026-12-21 和游戏「建設」画面逐格对过。
        /// +0x1A 已建设施、+0x1B 建设中设施（0xFF = 无）；+0x24 起边界点 (x, y)，+0x136 点数（0 = 这格不存在）；
        /// +0x124 / 126 / 128 石高 / 商业 / 兵舍上限（全 0 = 未开发）；+0x130 第一小格、+0x132 小格数；+0x134 相连格位图；+0x13A 特产（0xFFFF = 无）；+0x144 特产已发现；
        /// +0x148 每 5 位一项：三种基础适性、三种设施加成。设施、特产都是设施表的序号。
        /// 上限 = 3 × 格数 × (基础适性 + 加成 + 1)；当前值 = 各小格开发值相加（小格表在城池 +0x11C 起，步长 16，+8 = 开发值）。
        /// </summary>
        const int DistrictOff = 0x211C, DistrictStep = 0x14C, DistrictSlots = 10, CellOff = 0x11C, CellStep = 16;

        List<District> Districts(Rec c, List<string> fac)
        {
            var outp = new List<District>();
            var masks = new int[DistrictSlots];
            string Name(int id, int none) => id == none || id >= fac.Count ? "" : fac[id];
            for (int k = 0; k < DistrictSlots; k++)
            {
                int o = DistrictOff + k * DistrictStep, points = c.U16(o + 0x136);
                if (points == 0) continue;
                int built = c.U8(o + 0x1A), building = c.U8(o + 0x1B), res = c.U32(o + 0x144) == 0 ? 0xFFFF : c.U16(o + 0x13A);   // 没发现的特产当没有，和游戏画面一致
                var x = new District
                {
                    Slot = k, Cells = c.U16(o + 0x132), Facility = Name(built, 0xFF), Building = Name(building, 0xFF), Resource = Name(res, 0xFFFF),
                    FacId = built == 0xFF ? -1 : built, ResId = res == 0xFFFF ? -1 : res,
                };
                uint bits = c.U32(o + 0x148);
                for (int t = 0; t < 3; t++)
                {
                    x.Apt[t] = (int)(bits >> (5 * t) & 31); x.Inc[t] = (int)(bits >> (15 + 5 * t) & 31);
                    int cap = c.U16(o + 0x124 + t * 2);
                    if (cap != 0 && x.Kind < 0) { x.Kind = t; x.Cap = cap; }
                }
                int c0 = CellOff + c.U16(o + 0x130) * CellStep;
                if (x.Kind >= 0 && c0 + x.Cells * CellStep <= DistrictOff)
                    for (int t = 0; t < x.Cells; t++) x.Cur += c.U8(c0 + t * CellStep + 8);
                masks[k] = c.U16(o + 0x134);
                for (int t = 0; t < Math.Min(points, (0x124 - 0x24) / 8); t++) x.Poly.Add((c.I32(o + 0x24 + t * 8), c.I32(o + 0x28 + t * 8)));
                outp.Add(x);
            }
            foreach (var x in outp) x.Links.AddRange(outp.Select(y => y.Slot).Where(j => (masks[x.Slot] >> j & 1) != 0));
            return outp;
        }
    }
}
