using System;
using System.Collections.Generic;
using System.Linq;
using Nobu14Viewer.Infra;

namespace Nobu14Viewer.Data
{
    /// <summary>
    /// 游戏里的静态表（专长 / 成长类型 / 专长条件 / 战法），原样保存读到的内容：文字是游戏原文（繁体），不做任何换算。
    /// 来源只有两个：LiveGame 从内存读，SnapshotGame 从快照读（快照里的 "tables" 由 ToJson 写出，FromJson 读回，两边一一对应）。
    /// 界面用的是 ToHans() 换成简体的那一份；效果文字、外部资料由 StaticData 负责。内存布局见 docs/02「静态表」。
    /// </summary>
    public sealed class GameTables
    {
        public readonly List<RawSkill> Skills = new List<RawSkill>();
        public readonly List<RawGrowth> Growths = new List<RawGrowth>();
        public readonly List<RawTactic> Tactics = new List<RawTactic>();
        /// <summary>专长条件表：下标 = 成长类型里的条件码。</summary>
        public readonly List<RawCondition> Conditions = new List<RawCondition>();
        /// <summary>「城郭」表：下标 = 序号（区块的 FacId / ResId 指这里）。0–8 城、9–50 区块设施、51–64 其它、65 整備中、66–74 特产。</summary>
        public readonly List<RawFacility> Facilities = new List<RawFacility>();

        /// <summary>游戏参数；没读到 = null。</summary>
        public GameParams Params;

        public static readonly GameTables Empty = new GameTables();
        public bool IsEmpty => Skills.Count == 0 && Growths.Count == 0 && Tactics.Count == 0 && Conditions.Count == 0;

        public JObj ToJson()
        {
            long L(int v) => v;
            var root = new JObj();
            root["skills"] = Skills.Select(s =>
            {
                var j = new JObj();
                j["id"] = L(s.Id); j["order"] = L(s.Order); j["name"] = s.Name; j["desc"] = s.Desc;
                j["cat"] = L(s.Cat); j["grade"] = L(s.Grade); j["amount"] = L(s.Amount); j["rate"] = L(s.Rate); j["tier"] = L(s.Tier);
                j["vals"] = s.Vals.Select(v => (object)(long)v).ToList();
                return (object)j;
            }).ToList();
            root["growth_types"] = Growths.Select(g =>
            {
                var j = new JObj();
                j["id"] = L(g.Id); j["order"] = L(g.Order); j["name"] = g.Name;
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
            root["facilities"] = Facilities.Select(f =>
            {
                var j = new JObj();
                j["id"] = L(f.Id); j["name"] = f.Name; j["pre"] = L(f.Pre); j["resource"] = L(f.Resource);
                j["mask"] = L(f.Mask); j["tier"] = L(f.Tier); j["cost"] = L(f.Cost); j["creat"] = L(f.Creat); j["cond"] = L(f.Cond);
                j["self"] = f.Self.Select(v => (object)(long)v).ToList(); j["adj"] = f.Adj.Select(v => (object)(long)v).ToList();
                j["desc"] = f.Desc;
                return (object)j;
            }).ToList();
            if (Params != null) root["params"] = Params.ToJson();
            return root;
        }

        /// <summary>名字和说明都换成简体的一份（游戏里看不到这些表的原文，简体好认）。人名、城名、势力名不在这些表里，保持原文。</summary>
        public GameTables ToHans()
        {
            var t = FromJson(ToJson());
            foreach (var x in t.Skills) { x.Name = Hans.FromHant(x.Name); x.Desc = Hans.FromHant(x.Desc); }
            foreach (var x in t.Growths) x.Name = Hans.FromHant(x.Name);
            foreach (var x in t.Tactics) { x.Name = Hans.FromHant(x.Name); x.Desc = Hans.FromHant(x.Desc); }
            foreach (var x in t.Facilities) { x.Name = Hans.FromHant(x.Name); x.Desc = Hans.FromHant(x.Desc); }
            return t;
        }

        public static GameTables FromJson(JObj root)
        {
            var t = new GameTables();
            if (root == null) return t;
            int I(object v) => (int)Json.ToLong(v);
            t.Params = GameParams.FromJson(root.Obj("params"));
            foreach (JObj s in root.Arr("skills") ?? new List<object>())
                t.Skills.Add(new RawSkill
                {
                    Id = s.Int("id"), Order = s.Int("order", s.Int("id")), Name = s.Str("name"), Desc = s.Str("desc"),
                    Cat = s.Int("cat"), Grade = s.Int("grade"), Amount = s.Int("amount"), Rate = s.Int("rate"), Tier = s.Int("tier"),
                    Vals = (s.Arr("vals") ?? new List<object>()).Select(v => (int)I(v)).ToArray(),
                });
            foreach (JObj g in root.Arr("growth_types") ?? new List<object>())
            {
                var x = new RawGrowth { Id = g.Int("id"), Order = g.Int("order", g.Int("id")), Name = g.Str("name") };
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
            int[] Three(List<object> a) => Enumerable.Range(0, 3).Select(k => a != null && k < a.Count ? I(a[k]) : 0).ToArray();
            foreach (JObj f in root.Arr("facilities") ?? new List<object>())
                t.Facilities.Add(new RawFacility
                {
                    Id = f.Int("id"), Name = f.Str("name"), Pre = f.Int("pre", -1), Resource = f.Int("resource", -1),
                    Mask = f.Int("mask"), Tier = f.Int("tier"), Cost = f.Int("cost"), Creat = f.Int("creat"), Cond = f.Int("cond"),
                    Self = Three(f.Arr("self")), Adj = Three(f.Arr("adj")), Desc = f.Str("desc"),
                });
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
        /// <summary>游戏列表里的显示顺序（Id 只是内存里的存放位置）。</summary>
        public int Order;
        public int[] Vals = new int[0];
        public string Name = "", Desc = "";
    }

    /// <summary>
    /// 「城郭」表一条（区块设施 / 特产等）。2026-12-21 用全部 961 个已开发区块验证：
    /// 区块上限 = 3 × 格数 × (基础适性 + 本格设施 Self + 相连各格设施 Adj 之和 + 1)，加成只算已建成的设施。
    /// Mask：能建在哪类区块（bit1 石高、bit2 商业、bit3 兵舍）；Pre：由哪个设施升级来（-1 = 直接建）；
    /// Resource：要求这一格有的特产（-1 = 不要）；Tier 档次 1–3；Cost 费用；Creat 创造性增减；
    /// Cond 特殊条件位（铁砲锻造 2、教会 / 大圣堂 4，含义推测是铁炮传来 / 基督教传入，修改器也没标）。
    /// </summary>
    public sealed class RawFacility
    {
        public int Id, Pre = -1, Resource = -1, Mask, Tier, Cost, Creat, Cond;
        public int[] Self = new int[3], Adj = new int[3];
        public string Name = "";
        /// <summary>游戏里的效果说明（两行，\n 隔开，游戏原文），如「讓區塊成為適合兵舍的土地。\n可買到更低價的軍馬。」。</summary>
        public string Desc = "";

        /// <summary>
        /// 说明里除了「適合 X 的土地」（适性加成，已经在 Self / Adj 里）以外的效果，如「可買到更低價的軍馬。」「會降低創造性。」。
        /// 第二行是「的土地。」的是第一行的折行，拼回去。
        /// </summary>
        public List<string> Effects
        {
            get
            {
                var lines = Desc.Split('\n').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
                for (int i = lines.Count - 1; i > 0; i--)
                    if (lines[i].StartsWith("的土地")) { lines[i - 1] += lines[i]; lines.RemoveAt(i); }
                return lines.Where(s => !s.Contains("土地") && !s.StartsWith("（") && !s.StartsWith("在用开发时")).ToList();
            }
        }

        /// <summary>效果的归类键：去掉程度词（更、更加、大幅、較、略微），同一条升级线的同类效果归到一起（廄舍「較低價軍馬」= 牧場「更低價軍馬」）。</summary>
        public static string EffectKey(string e)
        {
            foreach (var w in new[] { "更加", "大幅", "略微", "较", "更" }) e = e.Replace(w, "");
            return e.TrimEnd('。');
        }

        /// <summary>负面效果（降低創造性之类），规划不会要求保留。</summary>
        public static bool IsNegative(string key) => key.Contains("降低");

        public IEnumerable<string> EffectKeys => Effects.Select(EffectKey).Distinct();
        /// <summary>能建在区块里的设施（有类型、要花钱；特产、城、港之类不算）。</summary>
        public bool IsDistrictFacility => (Mask & 0xE) != 0 && Cost > 0;
        public bool Fits(int kind) => kind >= 0 && kind < 3 && (Mask >> (kind + 1) & 1) != 0;
    }

    /// <summary>成长类型：能学的专长 → 条件码（StaticData.NeedOf 解释）。</summary>
    public sealed class RawGrowth
    {
        public int Id;
        /// <summary>游戏列表里的显示顺序：先按类别的通用型，再是人名型（按日文读音）。</summary>
        public int Order;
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
