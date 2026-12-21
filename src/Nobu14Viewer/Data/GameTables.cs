using System;
using System.Collections.Generic;
using System.Linq;
using Nobu14Viewer.Infra;

namespace Nobu14Viewer.Data
{
    /// <summary>
    /// 游戏里的静态表（专长 / 成长类型 / 专长条件 / 战法），原样保存读到的内容：文字是游戏原文（繁体），不做任何换算。
    /// 来源只有两个：LiveGame 从内存读，SnapshotGame 从快照读（快照里的 "tables" 由 ToJson 写出，FromJson 读回，两边一一对应）。
    /// 怎么显示（简体、效果文字、外部资料）由 StaticData 负责。内存布局见 docs/02「静态表」。
    /// </summary>
    public sealed class GameTables
    {
        public readonly List<RawSkill> Skills = new List<RawSkill>();
        public readonly List<RawGrowth> Growths = new List<RawGrowth>();
        public readonly List<RawTactic> Tactics = new List<RawTactic>();
        /// <summary>专长条件表：下标 = 成长类型里的条件码。</summary>
        public readonly List<RawCondition> Conditions = new List<RawCondition>();

        public static readonly GameTables Empty = new GameTables();
        public bool IsEmpty => Skills.Count == 0 && Growths.Count == 0 && Tactics.Count == 0 && Conditions.Count == 0;

        public JObj ToJson()
        {
            long L(int v) => v;
            var root = new JObj();
            root["skills"] = Skills.Select(s =>
            {
                var j = new JObj();
                j["id"] = L(s.Id); j["name"] = s.Name; j["desc"] = s.Desc;
                j["cat"] = L(s.Cat); j["grade"] = L(s.Grade); j["amount"] = L(s.Amount); j["rate"] = L(s.Rate); j["tier"] = L(s.Tier);
                j["vals"] = s.Vals.Select(v => (object)(long)v).ToList();
                return (object)j;
            }).ToList();
            root["growth_types"] = Growths.Select(g =>
            {
                var j = new JObj();
                j["id"] = L(g.Id); j["name"] = g.Name;
                j["skills"] = g.Conds.Select(c => (object)new List<object> { L(c.skill), L(c.val) }).ToList();
                return (object)j;
            }).ToList();
            root["conditions"] = Conditions.Select(c =>
            {
                var j = new JObj();
                j["need"] = c.Need.Select(v => (object)(long)v).ToList(); j["female"] = c.Female;
                return (object)j;
            }).ToList();
            root["tactics"] = Tactics.Select(t =>
            {
                var j = new JObj();
                j["id"] = L(t.Id); j["name"] = t.Name; j["desc"] = t.Desc;
                j["system"] = L(t.System); j["param"] = L(t.Param); j["kind"] = L(t.Kind);
                j["slots"] = t.Slots.Select(s => (object)new List<object> { L(s.Type), L(s.Duration), L(s.Target), L(s.Value) }).ToList();
                return (object)j;
            }).ToList();
            return root;
        }

        public static GameTables FromJson(JObj root)
        {
            var t = new GameTables();
            if (root == null) return t;
            int I(object v) => (int)Json.ToLong(v);
            foreach (JObj s in root.Arr("skills") ?? new List<object>())
                t.Skills.Add(new RawSkill
                {
                    Id = s.Int("id"), Name = s.Str("name"), Desc = s.Str("desc"),
                    Cat = s.Int("cat"), Grade = s.Int("grade"), Amount = s.Int("amount"), Rate = s.Int("rate"), Tier = s.Int("tier"),
                    Vals = (s.Arr("vals") ?? new List<object>()).Select(v => (int)I(v)).ToArray(),
                });
            foreach (JObj g in root.Arr("growth_types") ?? new List<object>())
            {
                var x = new RawGrowth { Id = g.Int("id"), Name = g.Str("name") };
                foreach (var e in g.Arr("skills") ?? new List<object>())
                    if (e is List<object> p && p.Count >= 2) x.Conds.Add((I(p[0]), I(p[1])));
                t.Growths.Add(x);
            }
            foreach (JObj c in root.Arr("conditions") ?? new List<object>())
                t.Conditions.Add(new RawCondition
                {
                    Need = (c.Arr("need") ?? new List<object>()).Select(v => I(v)).ToArray(),
                    Female = c.Bool("female"),
                });
            foreach (JObj r in root.Arr("tactics") ?? new List<object>())
            {
                var x = new RawTactic
                {
                    Id = r.Int("id"), Name = r.Str("name"), Desc = r.Str("desc"),
                    System = r.Int("system"), Param = r.Int("param"), Kind = r.Int("kind"),
                };
                foreach (var e in r.Arr("slots") ?? new List<object>())
                    if (e is List<object> p && p.Count >= 4)
                        x.Slots.Add(new TacticSlot { Type = I(p[0]), Duration = I(p[1]), Target = I(p[2]), Value = I(p[3]) });
                t.Tactics.Add(x);
            }
            return t;
        }
    }

    /// <summary>
    /// 专长（游戏叫「特性」）。Cat 分类、Grade 分級（0..5 = E D C B A S，游戏专长说明里的「分級」）、Amount 强度档位（docs/10 第四节）；
    /// Rate 发动率（百分数；0xFF = 常时、不用发动；0 = 没有发动这回事，如内政类）；Tier 官阶（官位才有，0..14）；
    /// Vals 效果数值（条目 +0xB4 起 16 个 s16，每个位置一种效果，见 StaticData.SkillValSlots / docs/02 第五节）。
    /// </summary>
    public sealed class RawSkill
    {
        public int Id, Cat, Grade, Amount, Rate, Tier;
        public int[] Vals = new int[0];
        public string Name = "", Desc = "";
    }

    /// <summary>成长类型：能学的专长 → 条件码（StaticData.NeedOf 解释）。</summary>
    public sealed class RawGrowth
    {
        public int Id;
        public string Name = "";
        public readonly List<(int skill, int val)> Conds = new List<(int, int)>();
    }

    /// <summary>专长条件（游戏里一条一个对象）：统 / 武 / 智 / 政 各要多少成长点数（0 = 不要求），以及是否女性专用。</summary>
    public sealed class RawCondition
    {
        public int[] Need = new int[4];
        public bool Female;
    }

    /// <summary>
    /// 战法。System：0 强化、1 回复、2 妨害、3 特性（随专长发动）、4 突击、5 齐射。
    /// Param：System = 3 时是关联专长编号（500 = 没有），其余是采配消耗。Kind：常时型的分类标志（0x400…）。
    /// </summary>
    public sealed class RawTactic
    {
        public int Id, System, Param, Kind;
        public string Name = "", Desc = "";
        public readonly List<TacticSlot> Slots = new List<TacticSlot>();
    }

    /// <summary>战法效果槽：类型、持续值（单位不明，照原数显示）、作用对象（0 自部队 / 1 友军 / 2 敌军）、数值。</summary>
    public struct TacticSlot
    {
        public int Type, Duration, Target, Value;
    }
}
