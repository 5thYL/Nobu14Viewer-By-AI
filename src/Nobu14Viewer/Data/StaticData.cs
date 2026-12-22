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
    /// 专长 / 成长类型 / 专长条件 / 战法的显示用数据：由游戏来源读到的 GameTables 生成（实机读内存，离线读快照），程序里不存这些表。
    /// 程序里只留游戏里没有的东西：skill_wiki.json（atwiki：专长「参数」位叫什么，如劳力 / 开发 / 经验）、
    /// 战法效果类型 → 文字的规则（TacticEffectText，docs/10 第二节考证）。文字都是换过的简体（GameTables.ToHans）。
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
        /// <summary>
        /// 专长条件表（下标 = 条件码）。条件码在全程序里到处用静态的 NeedOf 解释，所以表放在静态字段里，
        /// 每次由游戏来源构造 StaticData 时换成读到的那份（同一版本游戏里这张表不变）。
        /// </summary>
        static IReadOnlyList<RawCondition> _conds = new RawCondition[0];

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

        /// <summary>atwiki 特性表里「参数」位的名字（游戏里只有数值，没有它是什么），按专长编号。</summary>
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
                var sk = new Skill { Id = r.Id, Name = r.Name, Desc = r.Desc };
                (sk.Sys, sk.Rank, sk.Rate, sk.Effect) = SkillParts(r);
                Skills.Add(sk);
                SkillById[sk.Id] = sk;
            }
            if (t.Conditions.Count > 0) _conds = t.Conditions.ToArray();   // 空数据源（还没连上游戏）不清掉已读到的表
            foreach (var g in t.Growths)
            {
                var gt = new GrowthType { Id = g.Id, Name = g.Name };
                gt.Skills.AddRange(g.Conds);
                GrowthById[gt.Id] = gt;
            }
            // 列表、下拉、搜索都按游戏里的显示顺序；Id 只用来查
            var ord = t.Skills.ToDictionary(s => s.Id, s => s.Order);
            Skills.Sort((a, b) => ord[a.Id].CompareTo(ord[b.Id]));
            foreach (var s in t.Skills) if (!_order.ContainsKey("s" + s.Name) || _order["s" + s.Name] > s.Order) _order["s" + s.Name] = s.Order;
            GrowthTypes.AddRange(t.Growths.OrderBy(g => g.Order).Select(g => GrowthById[g.Id]));
            foreach (var g in t.Growths) _order["g" + g.Name] = g.Order;
            foreach (var g in GrowthTypes) g.Skills.Sort((a, b) => (ord.TryGetValue(a.skill, out int x) ? x : a.skill).CompareTo(ord.TryGetValue(b.skill, out int y) ? y : b.skill));
            foreach (var r in t.Tactics)
            {
                string nm = r.Name;
                TacticById[r.Id] = nm;
                if (!_tacticByName.ContainsKey(nm)) _tacticByName[nm] = r;
                // 特性战法（System 3）的 Param 是关联专长：专长发动时一起放出的效果（合战触发）
                if (r.System == 3 && SkillById.TryGetValue(r.Param, out var sk))
                    sk.Trigger = TacticEffectText(r);
            }
            foreach (var s in Skills) s.FullText = BuildSkillFullText(s);
        }

        // 名字 → 游戏里的显示顺序（"g" 成长类型 / "s" 专长），给表格按这两列排序用
        static readonly Dictionary<string, int> _order = new Dictionary<string, int>();
        public static object GrowthOrder(string name) => _order.TryGetValue("g" + name, out int v) ? (object)(long)v : 9999L;
        public static object SkillOrder(string name) => _order.TryGetValue("s" + name, out int v) ? (object)(long)v : 9999L;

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
            return _conds[value].Female ? text + "　女" : text;
        }

        /// <summary>
        /// 条件码 → 统·武·智·政各自需要的成长点数（0 = 不要求）；null = 表里没有（0xFF = 学不到）。
        /// 来自游戏的专长条件表（docs/02 第五节末）：1542 年版本里 0 初期所有；1-12 单项 +5/10/20；13-18 两项 +4/8/16；
        /// 19-21 四维 +3/9/15；22-43 同 0-21 的女性版本。
        /// </summary>
        public static int[] NeedOf(int value)
        {
            if (value < 0 || value >= _conds.Count) return null;
            var n = _conds[value].Need;
            return n.Length == 4 ? (int[])n.Clone() : null;
        }

        /// <summary>某武将离满足条件尚缺多少：(已满足, 尚缺点数, 尚缺经验)。</summary>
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
            string fem = _conds[value].Female ? "　女" : "";
            if (n[0] > 0 && n[0] == n[1] && n[1] == n[2] && n[2] == n[3]) return "四维+" + n[0] + fem;
            if (n[0] > 0 && n[0] == n[1] && n[2] == 0 && n[3] == 0) return "统武+" + n[0] + fem;
            if (n[2] > 0 && n[2] == n[3] && n[0] == 0 && n[1] == 0) return "智政+" + n[2] + fem;
            return ConditionOf(value);
        }

        public static string ProgressText(Officer o, int value)
        {
            var (ok, pts, exp) = Progress(o, value);
            if (NeedOf(value) == null) return "";
            return ok ? "✓ 已练成" : $"差 {pts} 点 / {exp} 经验";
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

        /// <summary>战法表的一行：系统、采配、效果（特性战法没有采配）。</summary>
        public (string sys, string cost, string effect) TacticRow(string name)
        {
            var t = TacticOf(name);
            if (t == null) return ("", "", "");
            return (TacticSys.TryGetValue(t.System, out var s) ? s : t.System == 3 ? "特性" : "", t.System != 3 && t.Param != 0 ? t.Param.ToString() : "", TacticEffectText(t));
        }

        RawTactic TacticOf(string name) => name != null && _tacticByName.TryGetValue(name, out var r) ? r : null;

        public string TacticDesc(string name) => TacticOf(name)?.Desc ?? "";

        // ---------------- 专长说明 ----------------
        /// <summary>系统 = 专长条目 +0xA9（游戏 / 编辑器叫「系統」）；和 atwiki 的系統列逐条一致。</summary>
        static readonly Dictionary<int, string> SkillSys = new Dictionary<int, string>
        { [0] = "统率", [1] = "武勇", [2] = "智略", [3] = "政治", [4] = "内政", [5] = "合战", [6] = "役职", [7] = "官位", [9] = "内部" };
        static readonly Dictionary<int, string> SkillStr = new Dictionary<int, string>
        { [0] = "无", [10] = "极弱", [20] = "弱", [30] = "略微", [40] = "普通", [50] = "大幅", [60] = "极大幅", [70] = "最高" };

        /// <summary>
        /// 效果数值 Vals[k]（条目 +0xB4 + 2k）各位置是哪种效果。和 atwiki 逐项效果对照得出（docs/02 第五节）。
        /// 0 号位置是「参数」：含义随专长而定（劳力、开发、经验…；官位 = 礼物效果期间），名字取 skill_wiki.json 的 param。
        /// 正数 = 上升，负数 = 下降。行动不能 / 混乱是开关（1 = 有）。
        /// 口粮（1 号）不是百分比，是周期 N：部队每 N 天免一天兵粮消耗（游戏代码里按日期取余），所以越小越强，
        /// 一支部队取成员里最小的 N，不叠加（docs/10 四之三）。
        /// </summary>
        static readonly string[] SkillValSlots = { "", "口粮消耗", "发动时攻击", "发动时守备", "常时攻击", "常时守备", "移动", "形态", "包围", "设营", "夹击", "行动不能", "混乱" };

        /// <summary>分級字节 0..5 → E D C B A S（游戏专长说明里的「分級」）。</summary>
        const string Grades = "EDCBAS";

        /// <summary>发动率字节 → 文字：0xFF = 常时（显示 100%，和合战里一直生效一致）；0 = 没有发动率（内政类）。</summary>
        public static string RateText(int rate) => rate == 0xFF ? "100%" : rate > 0 ? rate + "%" : "";

        /// <summary>效果数值 → 文字（「常时攻击↑20、移动↑5」）。官位先写官阶，参数位写礼物期间。</summary>
        public static string SkillValuesText(RawSkill s)
        {
            var bits = new List<string>();
            int V(int k) => k < s.Vals.Length ? s.Vals[k] : 0;
            if (s.Cat == 7) bits.Add("官阶 " + s.Tier);
            if (V(0) != 0)
            {
                if (s.Cat == 7) bits.Add("礼物期间↑" + V(0));
                else if (Wiki.TryGetValue(s.Id, out var w) && w.Str("param") is string pk && pk.Length > 0)
                    bits.Add(pk + (w.Str("dir") ?? "↑") + Math.Abs(V(0)));
                else bits.Add("参数 " + V(0));
            }
            for (int k = 1; k < s.Vals.Length; k++)
            {
                int v = V(k);
                if (v == 0) continue;
                if (k >= SkillValSlots.Length) { bits.Add($"未知 +0x{0xB4 + 2 * k:X} = {v}"); continue; }
                string lab = SkillValSlots[k];
                if ((k == 11 || k == 12) && v == 1) { bits.Add(lab); continue; }
                if (k == 1 && v > 0) { bits.Add($"{lab}↓{100.0 / v:0.#}%（每 {v} 天免一天）"); continue; }
                bits.Add(lab + (v < 0 ? "↓" : "↑") + Math.Abs(v));
            }
            return string.Join("、", bits);
        }

        /// <summary>专长属性拆开：系统 / 等级 / 发动率 / 效果（没有效果数值时给「强度 …」）。全部读自游戏；atwiki 只给「参数」位的名字。</summary>
        static (string sys, string rank, string rate, string effect) SkillParts(RawSkill s)
        {
            SkillSys.TryGetValue(s.Cat, out var sys);
            string rank = s.Grade >= 0 && s.Grade < Grades.Length ? Grades[s.Grade].ToString() : "";
            string effect = SkillValuesText(s);
            if (effect.Length == 0 && s.Amount != 0)
                effect = "强度 " + (SkillStr.TryGetValue(s.Amount, out var st) ? st : s.Amount.ToString()) + "（" + s.Amount + "）";
            return (sys ?? "", rank, RateText(s.Rate), effect);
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
                // 资料里是游戏原文的字，换成简体以后也要拼得出
                foreach (var k in t.Keys.ToList()) { var h = Hans.FromHant(k.ToString()); if (h.Length == 1 && !t.ContainsKey(h[0])) t[h[0]] = t[k]; }
                return _tbl = t;
            }
        }

        internal static bool Knows(char c) => Table.ContainsKey(c);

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

        /// <summary>
        /// 对得多好：4 = 整个名字正好对上（首字母或全拼），3 = 从头对上，2 = 中间一段对上，1 = 要用多音字的别的读音才对上，0 = 对不上。
        /// </summary>
        public static int Rank(string query, string text)
        {
            var q = (query ?? "").Trim().ToLowerInvariant().Replace("lue", "lve").Replace("nue", "nve");
            if (q.Length == 0 || !Matches(q, text)) return 0;
            var (full, ini, _) = Codes(text ?? "");
            if (ini == q || full == q) return 4;
            if (ini.StartsWith(q, StringComparison.Ordinal) || full.StartsWith(q, StringComparison.Ordinal)) return 3;
            return ini.Contains(q) || full.Contains(q) ? 2 : 1;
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
