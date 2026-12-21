using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Nobu14Viewer.Infra;

namespace Nobu14Viewer.Data
{
    /// <summary>
    /// 专长 / 成长类型 / 战法的显示用数据：由游戏来源读到的 GameTables 生成（实机读内存，离线读快照），程序里不存这三张表。
    /// 程序里只留游戏里没有的东西：skill_wiki.json（atwiki 外部资料：系统、格付、发动率、逐项效果）、
    /// 战法效果类型 → 文字的规则（TacticEffectText，docs/10 第二节考证）。说明文字和战法名用 Windows 自带换算转成简体。
    /// </summary>
    public sealed class StaticData
    {
        public readonly List<Skill> Skills = new List<Skill>();
        public readonly List<GrowthType> GrowthTypes = new List<GrowthType>();
        public readonly Dictionary<int, Skill> SkillById = new Dictionary<int, Skill>();
        public readonly Dictionary<int, GrowthType> GrowthById = new Dictionary<int, GrowthType>();
        /// <summary>战法编号 → 名字（简体）。</summary>
        public readonly Dictionary<int, string> TacticById = new Dictionary<int, string>();
        readonly Dictionary<string, RawTactic> _tacticByName = new Dictionary<string, RawTactic>();
        static Dictionary<int, JObj> _wiki;

        public static object LoadResource(string name)
        {
            var asm = Assembly.GetExecutingAssembly();
            using (var s = asm.GetManifestResourceStream(name))
            {
                if (s == null) return null;
                using (var r = new StreamReader(s, Encoding.UTF8))
                    return Json.Parse(r.ReadToEnd());
            }
        }

        /// <summary>atwiki 特性表（外部资料，游戏里没有），按专长编号。</summary>
        static Dictionary<int, JObj> Wiki
        {
            get
            {
                if (_wiki != null) return _wiki;
                var w = new Dictionary<int, JObj>();
                if (LoadResource("skill_wiki.json") is JObj root && root.Arr("skills") is List<object> list)
                    foreach (JObj r in list) w[r.Int("id")] = r;
                return _wiki = w;
            }
        }

        public StaticData(GameTables t)
        {
            foreach (var r in t.Skills)
            {
                var sk = new Skill { Id = r.Id, Name = r.Name, Desc = Hans.FromHant(r.Desc) };
                (sk.Sys, sk.Rank, sk.Rate, sk.Effect) = SkillParts(r);
                Skills.Add(sk);
                SkillById[sk.Id] = sk;
            }
            foreach (var g in t.Growths)
            {
                var gt = new GrowthType { Id = g.Id, Name = g.Name };
                gt.Skills.AddRange(g.Conds);
                GrowthTypes.Add(gt);
                GrowthById[gt.Id] = gt;
            }
            foreach (var r in t.Tactics)
            {
                string nm = Hans.FromHant(r.Name);
                TacticById[r.Id] = nm;
                if (!_tacticByName.ContainsKey(nm)) _tacticByName[nm] = r;
                // 特性战法（System 3）的 Param 是关联专长：专长发动时一起放出的效果（合战触发）
                if (r.System == 3 && SkillById.TryGetValue(r.Param, out var sk))
                    sk.Trigger = TacticEffectText(r);
            }
            foreach (var s in Skills) s.FullText = BuildSkillFullText(s);
        }

        // ---------------- 条件值 ----------------
        static readonly string[] StatName = { "统率", "武勇", "智略", "政治" };

        /// <summary>条件文字（由 NeedOf 生成）：初期所有 / 统率+5 / 统率+4 武勇+4 …，女性版本后缀「　女」。</summary>
        public string ConditionOf(int value)
        {
            if (value == 0xFF) return "—";
            var n = NeedOf(value);
            if (n == null) return "条件#" + value;
            var parts = Enumerable.Range(0, 4).Where(k => n[k] > 0).Select(k => StatName[k] + "+" + n[k]).ToList();
            var text = parts.Count == 0 ? "初期所有" : string.Join(" ", parts);
            return value >= 22 ? text + "　女" : text;
        }

        /// <summary>
        /// 条件码数据化：返回统·武·智·政各自需要的成长点数（0 = 不要求）；null = 无法判断。
        /// 0 初期所有；1-3 统率 +5/10/20；4-6 武勇；7-9 智略；10-12 政治；13-15 统武 +4/8/16；
        /// 16-18 智政 +4/8/16；19-21 四维 +3/8/15；22-43 同 0-21（女性版本）。
        /// </summary>
        public static int[] NeedOf(int value)
        {
            if (value == 0xFF || value < 0 || value > 43) return null;
            int v = value >= 22 ? value - 22 : value;
            var n = new int[4];
            if (v == 0) return n;
            int tier = (v - 1) % 3;
            int[] single = { 5, 10, 20 }, pair = { 4, 8, 16 }, all = { 3, 8, 15 };
            if (v <= 12) n[(v - 1) / 3] = single[tier];
            else if (v <= 15) n[0] = n[1] = pair[tier];
            else if (v <= 18) n[2] = n[3] = pair[tier];
            else n[0] = n[1] = n[2] = n[3] = all[tier];
            return n;
        }

        /// <summary>某武将离满足条件还差多少：(已满足, 还差点数, 还差经验)。</summary>
        public static (bool ok, int points, int exp) Progress(Officer o, int value)
        {
            var need = NeedOf(value);
            if (need == null) return (false, 0, 0);
            int pts = 0, exp = 0;
            for (int k = 0; k < 4; k++)
            {
                if (need[k] == 0) continue;
                pts += System.Math.Max(0, need[k] - o.Grow(k));
                exp += System.Math.Max(0, need[k] * 100 - o.Exp[k]);
            }
            return (pts == 0, pts, exp);
        }

        /// <summary>某一维按经验算的完成度 0..1：每 100 经验 1 成长点，未满 100 也算小数进度。</summary>
        public static double Fraction(Officer o, int need, int k)
        {
            if (need <= 0) return 0;
            return System.Math.Max(0, System.Math.Min(1, o.Exp[k] / (need * 100.0)));
        }

        /// <summary>条件要求的合计完成度 0..1：按各维需要的成长点加权，经验未满 100 也计入。</summary>
        public static double Fraction(Officer o, int value)
        {
            var need = NeedOf(value);
            if (need == null) return 0;
            int total = need.Sum() * 100;
            if (total == 0) return 1;
            double got = 0;
            for (int k = 0; k < 4; k++) got += System.Math.Min(need[k] * 100, System.Math.Max(0, o.Exp[k]));
            return System.Math.Max(0, System.Math.Min(1, got / total));
        }

        /// <summary>条件的简写（多项相同时合并：四维+15、统武+16、智政+8），用于空间紧的地方。</summary>
        public string ConditionShort(int value)
        {
            var n = NeedOf(value);
            if (n == null || (n[0] == 0 && n[1] == 0 && n[2] == 0 && n[3] == 0)) return ConditionOf(value);
            string fem = value >= 22 ? "　女" : "";
            if (n[0] > 0 && n[0] == n[1] && n[1] == n[2] && n[2] == n[3]) return "四维+" + n[0] + fem;
            if (n[0] > 0 && n[0] == n[1] && n[2] == 0 && n[3] == 0) return "统武+" + n[0] + fem;
            if (n[2] > 0 && n[2] == n[3] && n[0] == 0 && n[1] == 0) return "智政+" + n[2] + fem;
            return ConditionOf(value);
        }

        public static string ProgressText(Officer o, int value)
        {
            var (ok, pts, exp) = Progress(o, value);
            if (NeedOf(value) == null) return "";
            return ok ? "✓ 已解锁" : $"差 {pts} 点 / {exp} 经验";
        }

        public string GrowthName(int gid) => GrowthById.TryGetValue(gid, out var g) ? g.Name : "#" + gid;
        public string SkillName(int sid) => SkillById.TryGetValue(sid, out var s) ? s.Name : "#" + sid;

        // ---------------- 战法 ----------------
        static readonly Dictionary<int, string> TacticSys = new Dictionary<int, string>
        { [0] = "强化", [1] = "回复", [2] = "妨害", [4] = "突击", [5] = "齐射" };

        /// <summary>
        /// 效果类型 → 界面名。0–7、11 有游戏内说明佐证，其余按日文 atwiki「戦法」页逐条对照槽位解出（docs/10 第二节）。
        /// </summary>
        static readonly Dictionary<int, string> EffType = new Dictionary<int, string>
        {
            [0] = "速度", [1] = "速度", [2] = "混战攻击", [3] = "混战攻击", [4] = "射击攻击", [5] = "射击攻击", [6] = "防御力", [7] = "防御力",
            [8] = "命令不可", [9] = "强制前进", [10] = "强制后退", [11] = "无敌", [12] = "目标重置", [13] = "引向自己",
            [14] = "突击状态", [15] = "齐射状态", [16] = "攻击无效", [19] = "反突击混乱", [20] = "反齐射混乱",
            [21] = "混战致混乱", [22] = "射击致混乱", [23] = "清除妨害效果", [24] = "清除强化效果", [25] = "射程",
            [26] = "混乱恢复", [27] = "攻击友军", [28] = "无视雨天", [29] = "破坏栅栏", [30] = "越队射击",
        };
        static readonly HashSet<int> EffDown = new HashSet<int> { 1, 3, 5, 7 };
        static readonly HashSet<int> EffPct = new HashSet<int> { 0, 1, 2, 3, 4, 5, 6, 7, 25 };   // 数值是增减百分比
        static readonly HashSet<int> EffRate = new HashSet<int> { 21, 22 };                     // 数值是致混乱概率
        static readonly string[] EffWho = { "", "友军", "敌军" };

        static string SlotText(TacticSlot s)
        {
            string who = s.Target >= 0 && s.Target < EffWho.Length ? EffWho[s.Target] : "";
            if (!EffType.TryGetValue(s.Type, out var name)) return "特殊效果(" + s.Type + ")" + (s.Value != 0 ? " 值" + s.Value : "");
            if (s.Value != 0 && EffPct.Contains(s.Type)) return who + name + " " + (EffDown.Contains(s.Type) ? "-" : "+") + s.Value + "%";
            if (s.Value != 0 && EffRate.Contains(s.Type)) return who + name + " " + s.Value + "%";
            if (s.Value != 0) return who + name + " 值" + s.Value;
            return who + name;
        }

        /// <summary>
        /// 整条战法的效果文字。持续值照原数写「持续 1000」（单位不明，不换算）。没有持续值的一次性效果放前面；
        /// 其余按持续值分组，同组共用一个「（持续 N）」，组间「；」分隔，组内保持槽位顺序。没有效果槽 = 常时型。
        /// </summary>
        public static string TacticEffectText(RawTactic t)
        {
            if (t.Slots.Count == 0) return "常时型（无持续时间）";
            var parts = new List<string>();
            var instant = t.Slots.Where(x => x.Duration == 0).Select(SlotText).ToList();
            if (instant.Count > 0) parts.Add(string.Join("、", instant));
            foreach (var grp in t.Slots.Where(x => x.Duration != 0).GroupBy(x => x.Duration))
                parts.Add(string.Join("、", grp.Select(SlotText)) + "（持续 " + grp.Key + "）");
            return string.Join("；", parts);
        }

        RawTactic TacticOf(string name) => name != null && _tacticByName.TryGetValue(name, out var r) ? r : null;

        public string TacticDesc(string name) => Hans.FromHant(TacticOf(name)?.Desc ?? "");

        // ---------------- 专长说明 ----------------
        static readonly Dictionary<string, string> SkillTok = new Dictionary<string, string>
        {
            ["移動"] = "移动", ["常攻"] = "常时攻击", ["常守"] = "常时守备",
            ["発攻"] = "发动时攻击", ["発守"] = "发动时守备", ["包囲"] = "包围",
            ["形態"] = "形态", ["挟撃"] = "夹击", ["労力"] = "劳力", ["設営"] = "设营",
            ["延長"] = "延长", ["開発"] = "开发", ["逃走率"] = "逃走率", ["影響"] = "影响",
            ["腰兵"] = "腰兵", ["混乱"] = "混乱", ["行動不能"] = "行动不能",
            ["経験"] = "经验", ["民忠"] = "民忠", ["整備"] = "整备", ["築城"] = "筑城",
            ["信用"] = "信用", ["獲得"] = "获得", ["忠誠"] = "忠诚", ["捕縛率"] = "捕缚率",
            ["各項目"] = "各项目", ["叛心"] = "叛心", ["特殊"] = "特殊",
        };
        static readonly Dictionary<int, string> SkillCat = new Dictionary<int, string>
        { [0] = "统率", [1] = "武勇", [2] = "知略", [3] = "政治", [4] = "内政", [5] = "合战", [6] = "役职", [7] = "官位", [9] = "内部" };
        static readonly Dictionary<int, string> SkillStr = new Dictionary<int, string>
        { [0] = "无", [10] = "极弱", [20] = "弱", [30] = "略微", [40] = "普通", [50] = "大幅", [60] = "极大幅", [70] = "最高" };
        static readonly Dictionary<string, string> SysName = new Dictionary<string, string>
        { ["合戦"] = "合战", ["内政"] = "内政", ["役職"] = "役职", ["統率"] = "统率", ["武勇"] = "武勇", ["知略"] = "智略", ["政治"] = "政治", ["官位"] = "官位" };

        static string PyStr(object v)
        {
            switch (v)
            {
                case double d: return d == Math.Floor(d) ? d.ToString("0.0", CultureInfo.InvariantCulture) : d.ToString("R", CultureInfo.InvariantCulture);
                case null: return "None";
                default: return Convert.ToString(v, CultureInfo.InvariantCulture);
            }
        }

        /// <summary>专长属性拆开：系统 / 等级 / 发动率 / 效果（没有逐项效果时给「强度 …」）。分類、分級、强度、发动率读自游戏，系統名和逐项效果来自 atwiki。</summary>
        /// <summary>发动率字节 → 文字：0xFF = 常时（显示 100%，和合战里一直生效一致）；0 = 没有发动率（内政类）。</summary>
        /// <summary>分級字节 0..5 → E D C B A S（游戏专长说明里的「分級」）。</summary>
        const string Grades = "EDCBAS";

        public static string RateText(int rate) => rate == 0xFF ? "100%" : rate > 0 ? rate + "%" : "";

        static (string sys, string rank, string rate, string effect) SkillParts(RawSkill s)
        {
            Wiki.TryGetValue(s.Id, out var r);
            string sys = r?.Str("system_jp") ?? "";
            if (sys.Length == 0) SkillCat.TryGetValue(s.Cat, out sys);
            sys = sys ?? "";
            if (SysName.TryGetValue(sys, out var mapped)) sys = mapped;
            string rank = s.Grade >= 0 && s.Grade < Grades.Length ? Grades[s.Grade].ToString() : "";
            string rate = RateText(s.Rate);
            string effect = "";
            var eff = r?.Arr("effect");
            if (eff != null && eff.Count > 0)
            {
                var bits = new List<string>();
                foreach (JObj e in eff)
                {
                    string k = e.Str("key");
                    if (SkillTok.TryGetValue(k, out var kk)) k = kk;
                    var v = e["val"];
                    bits.Add(k + e.Str("dir") + (v != null ? PyStr(v) : ""));
                }
                effect = string.Join("、", bits);
            }
            else if (s.Amount != 0)
                effect = "强度 " + (SkillStr.TryGetValue(s.Amount, out var st) ? st : s.Amount.ToString()) + "（" + s.Amount + "）";
            return (sys, rank, rate, effect);
        }

        static string SkillEffectText(Skill s)
        {
            var (sys, rank, rate, effect) = (s.Sys, s.Rank, s.Rate, s.Effect);
            var parts = new List<string>();
            if (sys.Length > 0) parts.Add("【系统】" + sys);
            if (rank.Length > 0) parts.Add("【等级】" + rank);
            if (rate.Length > 0) parts.Add("【发动率】" + rate);
            if (effect.Length > 0) parts.Add(effect.StartsWith("强度 ") ? "【强度】" + effect.Substring(3) : "【效果】" + effect);
            return string.Join("　", parts);
        }

        /// <summary>合战触发效果的一行说明（随专长发动，概率 = 发动率）；没有 = 空。</summary>
        public static string TriggerLine(Skill sk) =>
            sk == null || sk.Trigger.Length == 0 ? "" : "合战触发" + (sk.Rate.Length > 0 ? "（发动率 " + sk.Rate + "）" : "") + "：" + sk.Trigger;

        static string BuildSkillFullText(Skill s)
        {
            var bits = new List<string>();
            if (!string.IsNullOrEmpty(s.Desc)) bits.Add(s.Desc);
            var e = SkillEffectText(s);
            if (e.Length > 0) bits.Add(e);
            if (s.Trigger.Length > 0) bits.Add("【合战触发】" + s.Trigger);
            return string.Join("　", bits);
        }

        public string SkillFullText(int sid) => SkillById.TryGetValue(sid, out var s) ? s.FullText : "";

        /// <summary>战法条的说明：描述 + 系统/采配 + 效果。</summary>
        public string TacticFullText(string tac)
        {
            var t = TacticOf(tac);
            string sub = TacticDesc(tac);
            if (sub.Length == 0) sub = "（暂无描述）";
            if (t != null)
            {
                var tags = new List<string>();
                if (TacticSys.TryGetValue(t.System, out var sys)) tags.Add("系统 " + sys);
                // 采配消耗只有可下令的战法才有；特性战法（System 3）的 Param 是关联专长，不是消耗
                if (t.System != 3 && t.Param != 0) tags.Add("采配 " + t.Param);
                tags.Add(TacticEffectText(t));
                sub += "\n" + string.Join("　·　", tags);
            }
            return sub;
        }
    }

    /// <summary>拼音搜索：原文 / 全拼 / 首字母 / 多音字（Resources/pinyin.json 离线表，不依赖第三方库）。</summary>
    public static class Pinyin
    {
        static Dictionary<char, string[]> _tbl;
        static readonly Dictionary<string, (string full, string ini, string[][] rd)> _cache =
            new Dictionary<string, (string, string, string[][])>();

        static Dictionary<char, string[]> Table
        {
            get
            {
                if (_tbl != null) return _tbl;
                var t = new Dictionary<char, string[]>();
                try
                {
                    if (StaticData.LoadResource("pinyin.json") is JObj o)
                        foreach (var k in o.Keys)
                            if (k.Length == 1 && o[k] is List<object> l)
                                t[k[0]] = l.Select(x => Convert.ToString(x)).Where(x => x.Length > 0).ToArray();
                }
                catch { }
                return _tbl = t;
            }
        }

        static (string full, string ini, string[][] rd) Codes(string text)
        {
            lock (_cache)
                if (_cache.TryGetValue(text, out var hit)) return hit;
            var tbl = Table;
            var rd = new List<string[]>();
            foreach (var ch in text)
                if (tbl.TryGetValue(ch, out var r) && r.Length > 0) rd.Add(r);
            var val = (string.Concat(rd.Select(r => r[0])), string.Concat(rd.Select(r => r[0][0])), rd.ToArray());
            lock (_cache)
                if (_cache.Count < 20000) _cache[text] = val;
            return val;
        }

        static bool DpContains(string q, string[][] rd)
        {
            int n = rd.Length, m = q.Length;
            bool Dfs(int i, int pos)
            {
                if (pos == m) return true;
                if (i >= n) return false;
                foreach (var r in rd[i])
                    if (string.CompareOrdinal(q, pos, r, 0, r.Length) == 0 && pos + r.Length <= m && Dfs(i + 1, pos + r.Length))
                        return true;
                return false;
            }
            for (int s = 0; s < n; s++)
                if (Dfs(s, 0)) return true;
            return false;
        }

        public static bool Matches(string query, string text)
        {
            var q0 = (query ?? "").Trim().ToLowerInvariant();
            if (MatchesCore(q0, text)) return true;
            // 拼音表里 ü 写作 v（略 = lve）：也接受 lue / nue 的写法
            var q1 = q0.Replace("lue", "lve").Replace("nue", "nve");
            return q1 != q0 && MatchesCore(q1, text);
        }

        static bool MatchesCore(string q, string text)
        {
            if (q.Length == 0) return true;
            var s = text ?? "";
            if (s.ToLowerInvariant().Contains(q)) return true;
            foreach (var c in q)
                if (c > 127 || !char.IsLetter(c)) return false;
            var (full, ini, rd) = Codes(s);
            if (rd.Length == 0) return false;
            if (full.Contains(q) || ini.Contains(q)) return true;
            if (rd.Length <= 12)
            {
                if (DpContains(q, rd)) return true;
                if (DpContains(q, rd.Select(rs => rs.Select(r => r.Substring(0, 1)).ToArray()).ToArray())) return true;
            }
            return false;
        }
    }
}
