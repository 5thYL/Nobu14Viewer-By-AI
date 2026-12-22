using System;
using System.Collections.Generic;
using System.Linq;

namespace Nobu14Viewer.Data
{
    // 固定不变的表：专长、成长类型、战法、设施、参数（读一次就留着）
    public sealed partial class LiveGame
    {
        /// <summary>
        /// param_pk.n14 载入后的位置：设施自动建成 / 升二级 / 升三级要的开发度（文件里连着的「35 60 85」），扩张 / 更改区块的资金
        /// （「3000 30 3000 500 100 8000」，后面依次是修复、开发、筑城，和说明书的价钱一致）。
        /// </summary>
        static readonly int[] ParamRva = { 0xC6C8F4, 0xC6C8FC, 0xC6C904, 0xC6C140, 0xC6C148 };
        /// <summary>开第 4–10 块地要的人口：文件里连着的「20000 25000 … 50000」。1543 年全部城对过，开了 n 块的城人口都不低于对应的数。</summary>
        const int PlotPopRva = 0xC6C100;
        /// <summary>新筑的城前三块区块的基础适性（石高、商业、兵舍）；后面一个是完工时的人口。</summary>
        static readonly int[] NewCastleRva = { 0xC6C598, 0xC6C5A0, 0xC6C5A8, 0xC6C5B0 };

        public GameTables Tables()
        {
            if (_static != null) return _static;
            var t = new GameTables();
            // 专长：+0x04 名字、+0x26 说明、+0xA8 分級、+0xA9 分类、+0xAA 强度、+0xAF 发动率、+0xB2 等级、+0xB3 顺序、+0xB4 起效果值 i16×16。200 起是官位
            var sk = Table(SkillAt);
            for (int i = 0; i < sk.Count; i++)
            {
                var r = sk[i];
                t.Skills.Add(new RawSkill
                {
                    Id = i, Order = r.U8(0xB3), Name = r.Note(0x04, 0x0D), Desc = r.Note(0x26, 0x51), Grade = r.U8(0xA8), Cat = r.U8(0xA9), Amount = r.U8(0xAA), Rate = r.U8(0xAF), Tier = r.U8(0xB2),
                    Vals = Enumerable.Range(0, 16).Select(k => r.I16(0xB4 + 2 * k)).ToArray(),
                });
            }
            // 成长类型：+0x04 名字（空 = 没用的位置）、+0x13 起每个专长一字节条件码（0xFF = 学不到）、+0x10A 显示顺序
            var gr = Table(GrowthAt);
            for (int i = 0; i < gr.Count; i++)
            {
                var r = gr[i];
                var g = new RawGrowth { Id = i, Order = r.U16(0x10A), Name = r.Note(0x04, 0x0F) };
                if (g.Name.Length == 0) break;
                for (int k = 0; k < Math.Min(sk.Count, GrowthAt.Stride - 0x13); k++) if (r.U8(0x13 + k) != 0xFF) g.Conds.Add((k, r.U8(0x13 + k)));
                t.Growths.Add(g);
            }
            // 专长条件：+0x04 统武智政各一字节成长要求、+0x08 性别（1 = 女）
            var cd = Table(CondAt);
            for (int i = 0; i < cd.Count; i++) { var r = cd[i]; t.Conditions.Add(new RawCondition { Need = Enumerable.Range(0, 4).Select(k => r.U8(4 + k)).ToArray(), Female = r.U32(8) != 0 }); }
            // 战法：+0x04 名字、+0x26 说明、+0x46 分类标志、+0x48 系统、+0x4C 参数（系统 3 = 关联专长，其余 = 采配）、+0x50 效果槽 ×8（类型 0xFFFF = 结束）
            var ta = Table(TacticAt);
            for (int i = 0; i < ta.Count; i++)
            {
                var r = ta[i];
                var x = new RawTactic { Id = i, Name = r.Note(0x04, 0x22), Desc = r.Note(0x26, 0x22), Kind = r.U16(0x46), System = r.U8(0x48), Param = r.U16(0x4C) };
                if (x.Name.Length == 0) continue;
                for (int o = 0x50; o < 0x50 + 8 * 8 && r.U16(o) != 0xFFFF; o += 8) x.Slots.Add(new TacticSlot { Type = r.U16(o), Duration = r.U16(o + 2), Target = r.U16(o + 4), Value = r.U16(o + 6) });
                t.Tactics.Add(x);
            }
            // 设施（城郭表）：+0x04 名字、+0x2E / +0x57 两行说明、+0xF8 必要设施、+0xFE 费用、+0x106 要求特产、+0x108 起本区画适性增量、+0x10E 起邻接区画增量、
            // +0x111 创造性增量、+0x115 档次、+0x11A 区块类型位、+0x11B 条件位。0–64 设施、65 整備中、66–74 特产
            var fa = Table(FacilityAt);
            for (int i = 0; i < fa.Count; i++)
            {
                var r = fa[i];
                t.Facilities.Add(new RawFacility
                {
                    Id = i, Name = r.Text(4, 56), Pre = fa.IndexOf(r.U32(0xF8)), Resource = r.U16(0x106) == 0xFFFF ? -1 : r.U16(0x106),
                    Cost = r.U16(0xFE), Creat = r.I8(0x111), Tier = r.U8(0x115), Mask = r.U8(0x11A), Cond = r.U8(0x11B),
                    Self = new[] { r.U8(0x108), r.U8(0x109), r.U8(0x10A) }, Adj = new[] { r.U8(0x10E), r.U8(0x10F), r.U8(0x110) },
                    Desc = (r.Text(0x2E, 0x29) + "\n" + r.Text(0x57, 0x29)).Trim('\n'),
                });
            }
            var v = ParamRva.Select(a => (int)_pm.U32(_base + a)).ToArray();
            var p = new GameParams { Auto = v[0], Up2 = v[1], Up3 = v[2], Extend = v[3], Rezone = v[4], PlotPop = Enumerable.Range(0, 7).Select(k => (int)_pm.U32(_base + PlotPopRva + k * 4)).ToArray(),
                NewApt = NewCastleRva.Take(3).Select(a => (int)_pm.U32(_base + a)).ToArray(), NewPop = (int)_pm.U32(_base + NewCastleRva[3]) };
            t.Params = p.Sane ? p : null;
            return _static = t;
        }
    }
}
