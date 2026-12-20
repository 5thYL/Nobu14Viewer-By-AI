using System.Collections.Generic;
using System.Linq;
using Nobu14Viewer.Data;
using Nobu14Viewer.Infra;

namespace Nobu14Viewer.Core
{
    /// <summary>一名武将的培养目标与进度。</summary>
    public sealed class Goal
    {
        public Officer O;
        public int Skill;          // 目标专长 id
        public int Cond;           // 该专长在其成长类型里的条件码；-1 = 他的成长类型没有这个专长
        public bool Own;           // true = 武将单独设的；false = 沿用成长类型默认
        public bool Ok;            // 已练成
        public int Points, Exp;    // 还差的成长点数 / 经验
        public double Frac;        // 进度 0..1（四维已有 / 需要，按点数加权）
        public bool Reachable => Cond >= 0 && StaticData.NeedOf(Cond) != null;
        public string StateText => !Reachable ? "无此专长" : Ok ? "已练成" : $"差 {Points} 点";
    }

    /// <summary>
    /// 培养目标：成长类型给默认目标专长，单个武将可以覆盖（或设为「不培养」）。
    /// 只有已标记的武将参与培养：没标记的人即使类型有默认目标也算「没有目标」（存档里的单独设置保留，重新标记即恢复）。
    /// 存档键 "training": {"growth": {"成长类型id": 专长id}, "officer": {"武将idx": 专长id | -1}}，改了立即保存（同标记）。
    /// </summary>
    public sealed partial class Store
    {
        public const int NoGoal = -1;
        public readonly Dictionary<int, int> GrowthGoal = new Dictionary<int, int>();
        public readonly Dictionary<int, int> OfficerGoal = new Dictionary<int, int>();

        void LoadTraining(JObj d)
        {
            GrowthGoal.Clear(); OfficerGoal.Clear();
            var t = d?.Obj("training");
            if (t == null) return;
            void Read(JObj src, Dictionary<int, int> dst)
            {
                if (src == null) return;
                foreach (var k in src.Keys)
                    if (int.TryParse(k, out int id) && src[k] != null) dst[id] = (int)Json.ToLong(src[k]);
            }
            Read(t.Obj("growth"), GrowthGoal);
            Read(t.Obj("officer"), OfficerGoal);
        }

        public bool PersistTraining()
        {
            var d = FileData();
            var t = new JObj();
            JObj W(Dictionary<int, int> src)
            {
                var o = new JObj();
                foreach (var kv in src.OrderBy(x => x.Key)) o[kv.Key.ToString()] = (long)kv.Value;
                return o;
            }
            t["growth"] = W(GrowthGoal);
            t["officer"] = W(OfficerGoal);
            d["training"] = t;
            return Save(d);
        }

        public void ResetTrainingFromDisk() => LoadTraining(FileData());

        public int CondIn(int growthId, int skill)
        {
            if (!S.GrowthById.TryGetValue(growthId, out var g)) return -1;
            foreach (var (sid, val) in g.Skills) if (sid == skill) return val;
            return -1;
        }

        /// <summary>武将的目标（单独设的优先，其次成长类型默认）；没标记或没有目标返回 null。</summary>
        public Goal GoalOf(Officer o)
        {
            if (o == null || !Marked.Contains(o.Idx)) return null;
            bool own = OfficerGoal.TryGetValue(o.Idx, out int sid);
            if (!own && !GrowthGoal.TryGetValue(o.Growth, out sid)) return null;
            if (sid == NoGoal) return null;
            var g = new Goal { O = o, Skill = sid, Own = own, Cond = CondIn(o.Growth, sid) };
            if (g.Reachable)
            {
                (g.Ok, g.Points, g.Exp) = StaticData.Progress(o, g.Cond);
                var need = StaticData.NeedOf(g.Cond);
                int tot = need.Sum(), have = 0;
                for (int k = 0; k < 4; k++) have += System.Math.Min(need[k], o.Grow(k));
                g.Frac = g.Ok || tot == 0 ? 1 : (double)have / tot;
            }
            return g;
        }

        /// <summary>名字下面那条培养进度条的悬停说明：目标专长、进度、差在哪几维。</summary>
        public string GoalTip(Officer o)
        {
            var g = GoalOf(o);
            if (g == null) return null;
            var head = "培养目标　" + S.SkillName(g.Skill) + (g.Own ? "（单独设）" : "（类型默认）");
            if (!g.Reachable) return head + "\n他的成长类型没有这个专长";
            if (g.Ok) return head + "\n已练成";
            var need = StaticData.NeedOf(g.Cond);
            string[] n = { "统", "武", "智", "政" };
            var gap = string.Join(" · ", Enumerable.Range(0, 4).Where(k => need[k] > o.Grow(k)).Select(k => $"{n[k]} {o.Grow(k)}/{need[k]}"));
            return head + $"\n还差 {g.Points} 点 / {g.Exp:N0} 经验　{gap}";
        }

        public string GoalText(Officer o)
        {
            var g = GoalOf(o);
            if (g == null) return OfficerGoal.TryGetValue(o.Idx, out var v) && v == NoGoal ? "不培养" : "";
            return S.SkillName(g.Skill) + "（" + (g.Ok ? "已练成" : g.Reachable ? $"差 {g.Points} 点 / {g.Exp} 经验" : "成长类型没有这个专长") + "）" + (g.Own ? "" : "·类型默认");
        }

        public void SetGrowthGoal(int growthId, int? skill)
        {
            if (skill.HasValue) GrowthGoal[growthId] = skill.Value; else GrowthGoal.Remove(growthId);
            PersistTraining();
        }

        /// <summary>skill: 专长 id；NoGoal = 不培养；null = 恢复成长类型默认。</summary>
        public void SetOfficerGoal(int idx, int? skill)
        {
            if (skill.HasValue) OfficerGoal[idx] = skill.Value; else OfficerGoal.Remove(idx);
            PersistTraining();
        }
    }
}
