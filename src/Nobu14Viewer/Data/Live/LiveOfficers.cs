using System;
using System.Collections.Generic;
using System.Linq;

namespace Nobu14Viewer.Data
{
    // 武将：四维、身份、所在的城、正在执行的命令
    public sealed partial class LiveGame
    {
        /// <summary>
        /// 武将记录：+0x04 姓、+0x0F 名（各 11 字节）、+0x88 战法链表、+0xA4 势力、+0xAC 位置（指针）、+0xB0 位置的种类、+0xB4 任务、
        /// +0xC2 / +0xC4 / +0xC6 生年 / 元服年 / 没年、+0xCB 四维（统武智政）、+0xF8 四维经验 u16×4、+0x13A 身份、+0x13E 成长类型。
        /// </summary>
        const int OfTactics = 0x88, OfForce = 0xA4, OfPlace = 0xAC, OfPlaceKind = 0xB0, OfTask = 0xB4, OfBirth = 0xC2, OfDebut = 0xC4, OfDeath = 0xC6,
            OfStats = 0xCB, OfExp = 0xF8, OfStatus = 0x13A, OfGrowth = 0x13E;

        /// <summary>位置的种类（武将 +0xB0，路口也用同一套）：指针分别指向城、部队、行军命令、村庄。</summary>
        const int InCastle = 3, InUnit = 4, OnMarch = 5;

        public List<Officer> Officers()
        {
            var t = Table(OfficerAt);
            var outp = new List<Officer>();
            for (int i = 0; i < t.Count; i++)
            {
                var r = t[i];
                string name = r.Text(0x04, 11) + r.Text(0x0F, 11);
                if (name.Length == 0 || r.U16(OfBirth) == 0xFFFF) continue;   // 空槽位、「預備預備」占位
                var o = new Officer
                {
                    Idx = i, Name = name, Lead = r.U8(OfStats), Valor = r.U8(OfStats + 1), Intel = r.U8(OfStats + 2), Politics = r.U8(OfStats + 3),
                    Growth = r.U8(OfGrowth), Force = ForceIdx(r.U32(OfForce)), TacticId = TacticOf(r),
                    Birth = r.U16(OfBirth), Debut = r.U16(OfDebut), Death = r.U16(OfDeath), Status = (OfficerStatus)r.U8(OfStatus),
                    CastleIdx = CastleOf(r), Action = ActionOf(r),
                };
                if (r.I32(OfPlaceKind) == InUnit) ReadUnit(UnitOf(r.U32(OfPlace)), o);
                if (r.I32(OfPlaceKind) == OnMarch && r.U32(OfTask) == 0) o.DestIdx = MarchTo(MarchOf(r.U32(OfPlace)));
                for (int s = 0; s < 4; s++) o.Exp[s] = Math.Min(2000, r.U16(OfExp + 2 * s));   // = 成长 × 100 + 经验
                o.Castle = CastleName(o.CastleIdx);
                outp.Add(o);
            }
            return outp;
        }

        int? TacticOf(Rec r)
        {
            long node = _pm.U32(r.U32(OfTactics));
            int id = Table(TacticAt).IndexOf(_pm.U32(node + 8));
            return id < 0 ? (int?)null : id;
        }

        // ================= 所属城池 =================
        /// <summary>行军命令的两种类：「移動」「返回」。+0x18 都是出发城；只有「移動」有目标表：+0x0C → +0x04 → +0x08 = 目标城。</summary>
        const int MoveCmdVt = 0xB47108, ReturnCmdVt = 0xB47218;

        int CastleOf(Rec r)
        {
            long p = r.U32(OfPlace);
            switch (r.I32(OfPlaceKind))
            {
                case InCastle: return NamedCastle(p);
                case InUnit: return NamedCastle(UnitOf(p).U32(0x38));
                case OnMarch: return NamedCastle(MarchOf(p).U32(0x18));
                default: return -1;
            }
        }

        Rec UnitOf(long ptr) { var t = Table(UnitAt); return t[t.IndexOf(ptr)]; }

        /// <summary>
        /// 部队：+0x38 所属的城；+0x40 成员名单（第一个 = 大将）、+0x48 俘虏名单，都是双向链表：表头 → 节点，节点 +8 = 武将指针；
        /// +0x04 / +0x08 正去的地方和它的种类（0 = 已经停下）、+0x7C、+0x11C 作战目标（多半同一座城，停下以后只剩后两个）。
        /// </summary>
        const int UnitMembers = 0x40;
        void ReadUnit(Rec u, Officer o)
        {
            o.UnitLead = Table(OfficerAt).IndexOf(_pm.U32(_pm.U32(u.U32(UnitMembers)) + 8));
            o.UnitTo = new[] { 0x04, 0x7C, 0x11C }.Select(k => NamedCastle(u.U32(k))).Where(k => k >= 0).DefaultIfEmpty(-1).First();
            o.UnitHalt = u.U32(0x04) == 0;
        }

        /// <summary>行军节点 → 命令对象（+0x10 / +0x14 里是「移動」或「返回」的那个）。</summary>
        Rec MarchOf(long node)
        {
            var d = _pm.Rec(node, 0x18);
            foreach (int off in new[] { 0x10, 0x14 })
            {
                var c = _pm.Rec(d.U32(off), 0x1C);
                long vt = c.U32(0) - _base;
                if (vt == MoveCmdVt || vt == ReturnCmdVt) return c;
            }
            return default;
        }

        // ================= 命令 =================
        static readonly string[] CommandLabels =
        {
            "营造", "修复", "交易", "侦察", "巡察", "举用", "返回", "移动", "建设", "修缮",
            "怀柔", "工作", "扩张", "更改", "筑城", "改修", "密谈", "朝廷", "军粮", "继续",
            "街町", "资金", "募款", "解体", "撤退", "迎击", "出征",
        };

        string ActionOf(Rec r)
        {
            string label = CommandOf(_pm.U32(r.U32(OfTask)));
            if (label.Length > 0) return label;
            long p = r.U32(OfPlace);
            if (r.I32(OfPlaceKind) == OnMarch)
            {
                var c = MarchOf(p);
                if (!c.Ok) return "";
                label = CommandOf(c.U32(0));
                if (label != "移动") return label;
                int to = MarchTo(c);
                return to >= 0 ? "去" + CastleName(to) : label;
            }
            return "";
        }

        /// <summary>「移動」的目标城；是「返回」、读不到、或者等于出发城 = -1，不猜。</summary>
        int MarchTo(Rec c) => c.U32(0) == (uint)(_base + MoveCmdVt) && _pm.U32(_pm.U32(c.U32(0x0C) + 4) + 8) is uint to && to != c.U32(0x18) ? NamedCastle(to) : -1;

        /// <summary>任务 / 命令对象的类 → 命令名：第 9 个虚函数只有一句「返回命令编号」，读出那个编号。</summary>
        string CommandOf(long vtable)
        {
            if (vtable == 0) return "";
            if (_taskLabel.TryGetValue(vtable, out var l)) return l;
            var code = _pm.Rec(_pm.U32(vtable + 9 * 4), 8);
            int id = code.U8(0) == 0xB8 && code.U8(5) == 0xC3 ? code.I32(1)                                         // mov eax, 编号; ret
                : (code.U8(0) == 0x31 || code.U8(0) == 0x33) && code.U8(1) == 0xC0 && code.U8(2) == 0xC3 ? 0 : -1;   // xor eax, eax; ret
            return _taskLabel[vtable] = id >= 0 && id < CommandLabels.Length ? CommandLabels[id] : "";
        }

        // ================= 国人众 =================
        /// <summary>国人众：+0x98 名字、+0x2C0 头领（武将指针）。返回 头领的武将编号 → 国人众名。</summary>
        public Dictionary<int, string> KokujinHeads()
        {
            var t = Table(KokujinAt); var off = Table(OfficerAt);
            return Enumerable.Range(0, t.Count).Select(i => (name: t[i].Text(0x98, 32), head: off.IndexOf(t[i].U32(0x2C0))))
                .Where(x => x.name.Length > 0 && x.head >= 0).GroupBy(x => x.head).ToDictionary(g => g.Key, g => g.Last().name);
        }
    }
}
