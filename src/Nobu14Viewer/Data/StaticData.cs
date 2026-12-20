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
    /// <summary>内置静态表：构建时把 viewer/data/*.json（快照除外）作为嵌入资源编进 exe，与 Python 采集端共用一份。</summary>
    public sealed class StaticData
    {
        public readonly List<Skill> Skills = new List<Skill>();
        public readonly List<GrowthType> GrowthTypes = new List<GrowthType>();
        public readonly Dictionary<int, Skill> SkillById = new Dictionary<int, Skill>();
        public readonly Dictionary<int, GrowthType> GrowthById = new Dictionary<int, GrowthType>();
        public readonly Dictionary<int, string> TacticById = new Dictionary<int, string>();
        public readonly List<JMeta> MetaRows = new List<JMeta>();
        readonly Dictionary<int, string> _valueMap = new Dictionary<int, string>();
        readonly Dictionary<string, string> _tacticDesc = new Dictionary<string, string>();
        readonly Dictionary<string, JObj> _tacticEff = new Dictionary<string, JObj>();
        readonly Dictionary<string, JObj> _skillEff = new Dictionary<string, JObj>();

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

        public StaticData()
        {
            var gd = (JObj)LoadResource("game_data.json");
            foreach (JObj s in gd.Arr("skills"))
            {
                var sk = new Skill { Id = s.Int("id"), Name = s.Str("name"), Desc = s.Str("desc") };
                Skills.Add(sk);
                SkillById[sk.Id] = sk;
            }
            foreach (JObj g in gd.Arr("growth_types"))
            {
                var gt = new GrowthType { Id = g.Int("id"), Name = g.Str("name") };
                foreach (JObj e in g.Arr("skills"))
                    gt.Skills.Add((e.Int("skill"), e.Int("val")));
                GrowthTypes.Add(gt);
                GrowthById[gt.Id] = gt;
            }

            if (LoadResource("value_map.json") is JObj vm)
                foreach (var k in vm.Keys)
                    if (!k.StartsWith("_") && int.TryParse(k, out int n) && vm[k] is string t)
                        _valueMap[n] = t;

            if (LoadResource("tactic_by_id.json") is JObj tb)
                foreach (var k in tb.Keys)
                    if (int.TryParse(k, out int n)) TacticById[n] = Convert.ToString(tb[k]);

            if (LoadResource("tactics.json") is JObj tj && tj.Obj("tactics") is JObj tt)
                foreach (var k in tt.Keys)
                    if (tt[k] is JObj v) _tacticDesc[k] = v.Str("desc");

            var tacById = new Dictionary<long, JObj>();
            if (LoadResource("tactic_effects.json") is List<object> te)
                foreach (JObj r in te) { _tacticEff[r.Str("name")] = r; tacById[r.Long("id", -1)] = r; }

            if (LoadResource("skill_effects.json") is List<object> se)
                foreach (JObj r in se) _skillEff[r.Str("name")] = r;

            if (LoadResource("officer_meta.json") is List<object> om)
                foreach (JObj r in om)
                    MetaRows.Add(new JMeta
                    {
                        Status = r.Str("status"),
                        Birth = r.Int("birth"), Death = r.Int("death"),
                        Lead = r.Int("lead"), Valor = r.Int("valor"),
                        Intel = r.Int("intel"), Politics = r.Int("politics"),
                        Tactic = r.Str("tactic"),
                    });

            foreach (var s in Skills)
            {
                (s.Sys, s.Rank, s.Rate, s.Effect) = SkillParts(s.Name);
                // 合战触发效果：skill_effects.json 的 tactic 字段指向同名特性战法（对应关系见 viewer/tools/link_skill_tactics.py）
                if (_skillEff.TryGetValue(s.Name, out var se2) && se2.Has("tactic") && tacById.TryGetValue(se2.Long("tactic", -1), out var tr)
                    && tr.Arr("effects") is List<object> fx && fx.Count > 0)
                    s.Trigger = string.Join("、", fx.Select(x => Convert.ToString(x)));
                s.FullText = BuildSkillFullText(s);
            }
        }

        // ---------------- 条件值 ----------------
        public string ConditionOf(int value)
        {
            if (value == 0xFF) return "—";
            if (!_valueMap.TryGetValue(value, out var text)) return "条件#" + value;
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
        public string TacticDesc(string name) =>
            !string.IsNullOrEmpty(name) && _tacticDesc.TryGetValue(name, out var d) && !string.IsNullOrEmpty(d) ? d : "";

        public JObj TacticMeta(string name) => name != null && _tacticEff.TryGetValue(name, out var r) ? r : null;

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
        static readonly Dictionary<long, string> SkillCat = new Dictionary<long, string>
        { [0] = "统率", [1] = "武勇", [2] = "知略", [3] = "政治", [4] = "内政", [5] = "合战", [6] = "役职", [7] = "官位", [9] = "内部" };
        static readonly Dictionary<long, string> SkillStr = new Dictionary<long, string>
        { [0] = "无", [10] = "极弱", [20] = "弱", [30] = "略微", [40] = "普通", [50] = "大幅", [60] = "极大幅", [70] = "最高" };
        static readonly Dictionary<string, string> SysName = new Dictionary<string, string>
        { ["合戦"] = "合战", ["内政"] = "内政", ["役職"] = "役职", ["統率"] = "统率", ["武勇"] = "武勇", ["知略"] = "智略", ["政治"] = "政治", ["官位"] = "官位" };

        static bool Truthy(object v) =>
            v != null && !(v is string s && s.Length == 0) && !(v is long l && l == 0) && !(v is bool b && !b)
            && !(v is double d && d == 0) && !(v is List<object> a && a.Count == 0);

        static string PyStr(object v)
        {
            switch (v)
            {
                case double d: return d == Math.Floor(d) ? d.ToString("0.0", CultureInfo.InvariantCulture) : d.ToString("R", CultureInfo.InvariantCulture);
                case null: return "None";
                default: return Convert.ToString(v, CultureInfo.InvariantCulture);
            }
        }

        /// <summary>专长属性拆开：系统 / 等级 / 发动率 / 效果（没有逐项效果时给「强度 …」）。</summary>
        (string sys, string rank, string rate, string effect) SkillParts(string name)
        {
            if (name == null || !_skillEff.TryGetValue(name, out var r)) return ("", "", "", "");
            string sys = r.Str("system_jp");
            if (string.IsNullOrEmpty(sys) && r.Has("cat")) SkillCat.TryGetValue(r.Long("cat", -1), out sys);
            sys = sys ?? "";
            if (SysName.TryGetValue(sys, out var mapped)) sys = mapped;
            string rank = Truthy(r["rank"]) ? PyStr(r["rank"]) : "";
            string rate = Truthy(r["rate"]) ? PyStr(r["rate"]) + "%" : "";
            string effect = "";
            var eff = r.Arr("effect");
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
            else if (Truthy(r["amount"]))
            {
                long a = r.Long("amount");
                effect = "强度 " + (SkillStr.TryGetValue(a, out var st) ? st : a.ToString()) + "（" + a + "）";
            }
            return (sys, rank, rate, effect);
        }

        public string SkillEffectText(string name)
        {
            var (sys, rank, rate, effect) = SkillParts(name);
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

        string BuildSkillFullText(Skill s)
        {
            var bits = new List<string>();
            if (!string.IsNullOrEmpty(s.Desc)) bits.Add(s.Desc);
            if (!string.IsNullOrEmpty(s.Name))
            {
                var e = SkillEffectText(s.Name);
                if (e.Length > 0) bits.Add(e);
                if (s.Trigger.Length > 0) bits.Add("【合战触发】" + s.Trigger);
            }
            return string.Join("　", bits);
        }

        public string SkillFullText(int sid) => SkillById.TryGetValue(sid, out var s) ? s.FullText : "";

        /// <summary>战法条的说明：描述 + 系统/采配 + 效果。</summary>
        public string TacticFullText(string tac)
        {
            var meta = TacticMeta(tac);
            string sub = TacticDesc(tac);
            if (sub.Length == 0) sub = "（暂无描述）";
            if (meta != null)
            {
                var tags = new List<string>();
                if (meta.Str("system").Length > 0) tags.Add("系统 " + meta.Str("system"));
                if (meta.Long("cost") != 0) tags.Add("采配 " + meta.Long("cost"));
                var eff = meta.Arr("effects");
                if (eff != null && eff.Count > 0) tags.Add(string.Join("、", eff.Select(x => Convert.ToString(x))));
                if (tags.Count > 0) sub += "\n" + string.Join("　·　", tags);
            }
            return sub;
        }

        // ---------------- 武将 meta 对齐（处理动态武将造成的错位） ----------------
        public Dictionary<long, JMeta> Align(List<Officer> offs)
        {
            var outp = new Dictionary<long, JMeta>();
            if (MetaRows.Count == 0 || offs.Count == 0) return outp;
            int j = 0, n = MetaRows.Count;
            foreach (var o in offs.OrderBy(x => x.Addr))
            {
                int hit = -1;
                for (int k = j; k < Math.Min(j + 80, n); k++)
                {
                    var m = MetaRows[k];
                    if (m.Lead == o.Lead && m.Valor == o.Valor && m.Intel == o.Intel && m.Politics == o.Politics) { hit = k; break; }
                }
                if (hit >= 0) { outp[o.Addr] = MetaRows[hit]; j = hit + 1; }
            }
            return outp;
        }
    }

    /// <summary>拼音搜索：原文 / 全拼 / 首字母 / 多音字（data/pinyin.json 离线表，不依赖第三方库）。</summary>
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
