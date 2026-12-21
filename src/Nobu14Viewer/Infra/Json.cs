using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Nobu14Viewer.Infra
{
    /// <summary>保持键顺序的 JSON 对象（写回时键顺序不变，文件 diff 干净）。</summary>
    public sealed class JObj
    {
        readonly List<string> _keys = new List<string>();
        readonly Dictionary<string, object> _map = new Dictionary<string, object>();

        public IReadOnlyList<string> Keys => _keys;
        public int Count => _keys.Count;
        public bool Has(string k) => _map.ContainsKey(k);

        public object this[string k]
        {
            get => _map.TryGetValue(k, out var v) ? v : null;
            set { if (!_map.ContainsKey(k)) _keys.Add(k); _map[k] = value; }
        }

        public void Remove(string k) { if (_map.Remove(k)) _keys.Remove(k); }
        public void SetDefault(string k, object v) { if (!Has(k)) this[k] = v; }

        public string Str(string k, string d = "") => this[k] is string s ? s : d;
        public long Long(string k, long d = 0) => Json.ToLong(this[k], d);
        public int Int(string k, int d = 0) => (int)Json.ToLong(this[k], d);
        public bool Bool(string k, bool d = false) => this[k] is bool b ? b : d;
        public List<object> Arr(string k) => this[k] as List<object>;
        public JObj Obj(string k) => this[k] as JObj;
    }

    /// <summary>最小 JSON 读写：值类型 null/bool/long/double/string/List&lt;object&gt;/JObj。</summary>
    public static class Json
    {
        public static long ToLong(object v, long d = 0)
        {
            switch (v)
            {
                case long l: return l;
                case int i: return i;
                case double f: return (long)f;
                case bool b: return b ? 1 : 0;
                case string s when long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var r): return r;
                default: return d;
            }
        }

        public static bool IsNumber(object v) => v is long || v is int || v is double;

        // ---------------- 解析 ----------------
        public static object Parse(string s)
        {
            var p = new Parser(s);
            p.Ws();
            var v = p.Value();
            p.Ws();
            if (p.I != s.Length) throw new FormatException("JSON 末尾有多余内容，位置 " + p.I);
            return v;
        }

        sealed class Parser
        {
            readonly string _s;
            public int I;
            public Parser(string s) { _s = s; if (s.Length > 0 && s[0] == '﻿') I = 1; }

            public void Ws()
            {
                while (I < _s.Length)
                {
                    char c = _s[I];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') I++;
                    else break;
                }
            }

            Exception Err(string m) => new FormatException(m + "，位置 " + I);

            public object Value()
            {
                if (I >= _s.Length) throw Err("JSON 意外结束");
                char c = _s[I];
                switch (c)
                {
                    case '{': return Object();
                    case '[': return Array();
                    case '"': return String();
                    case 't': Lit("true"); return true;
                    case 'f': Lit("false"); return false;
                    case 'n': Lit("null"); return null;
                    case 'N': Lit("NaN"); return double.NaN;
                    default: return Number();
                }
            }

            void Lit(string w)
            {
                if (string.CompareOrdinal(_s, I, w, 0, w.Length) != 0) throw Err("无效的 JSON 字面量");
                I += w.Length;
            }

            JObj Object()
            {
                var o = new JObj();
                I++; Ws();
                if (I < _s.Length && _s[I] == '}') { I++; return o; }
                while (true)
                {
                    Ws();
                    if (I >= _s.Length || _s[I] != '"') throw Err("应为键名");
                    string k = String();
                    Ws();
                    if (I >= _s.Length || _s[I] != ':') throw Err("应为冒号");
                    I++; Ws();
                    o[k] = Value();
                    Ws();
                    if (I >= _s.Length) throw Err("对象未结束");
                    if (_s[I] == ',') { I++; continue; }
                    if (_s[I] == '}') { I++; return o; }
                    throw Err("应为逗号或 }");
                }
            }

            List<object> Array()
            {
                var a = new List<object>();
                I++; Ws();
                if (I < _s.Length && _s[I] == ']') { I++; return a; }
                while (true)
                {
                    Ws();
                    a.Add(Value());
                    Ws();
                    if (I >= _s.Length) throw Err("数组未结束");
                    if (_s[I] == ',') { I++; continue; }
                    if (_s[I] == ']') { I++; return a; }
                    throw Err("应为逗号或 ]");
                }
            }

            string String()
            {
                I++;
                int start = I;
                // 快路径：无转义
                while (I < _s.Length && _s[I] != '"' && _s[I] != '\\') I++;
                if (I < _s.Length && _s[I] == '"') { var r = _s.Substring(start, I - start); I++; return r; }
                var sb = new StringBuilder(_s, start, I - start, (I - start) + 16);
                while (true)
                {
                    if (I >= _s.Length) throw Err("字符串未结束");
                    char c = _s[I++];
                    if (c == '"') return sb.ToString();
                    if (c != '\\') { sb.Append(c); continue; }
                    if (I >= _s.Length) throw Err("转义未结束");
                    char e = _s[I++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (I + 4 > _s.Length) throw Err("\\u 转义不完整");
                            sb.Append((char)int.Parse(_s.Substring(I, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                            I += 4; break;
                        default: throw Err("未知转义");
                    }
                }
            }

            object Number()
            {
                int start = I;
                if (I < _s.Length && (_s[I] == '-' || _s[I] == '+')) I++;
                bool frac = false;
                while (I < _s.Length)
                {
                    char c = _s[I];
                    if (c >= '0' && c <= '9') I++;
                    else if (c == '.' || c == 'e' || c == 'E' || c == '-' || c == '+') { frac = true; I++; }
                    else break;
                }
                if (I == start) throw Err("无效的 JSON 值");
                var t = _s.Substring(start, I - start);
                if (!frac && long.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l)) return l;
                return double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }

        // ---------------- 写出（缩进 1、非 ASCII 原样输出） ----------------
        public static string Write(object v, int indent = 1)
        {
            var sb = new StringBuilder(4096);
            WriteValue(sb, v, indent, 0);
            return sb.ToString();
        }

        static void Nl(StringBuilder sb, int indent, int depth)
        {
            sb.Append('\n');
            sb.Append(' ', indent * depth);
        }

        static void WriteValue(StringBuilder sb, object v, int indent, int depth)
        {
            switch (v)
            {
                case null: sb.Append("null"); return;
                case bool b: sb.Append(b ? "true" : "false"); return;
                case string s: WriteString(sb, s); return;
                case long l: sb.Append(l.ToString(CultureInfo.InvariantCulture)); return;
                case int i: sb.Append(i.ToString(CultureInfo.InvariantCulture)); return;
                case double d:
                    if (double.IsNaN(d)) sb.Append("NaN");
                    else if (d == Math.Floor(d) && Math.Abs(d) < 1e15) sb.Append(d.ToString("0.0", CultureInfo.InvariantCulture));
                    else sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                    return;
                case JObj o:
                    if (o.Count == 0) { sb.Append("{}"); return; }
                    sb.Append('{');
                    for (int k = 0; k < o.Count; k++)
                    {
                        if (k > 0) sb.Append(',');
                        Nl(sb, indent, depth + 1);
                        WriteString(sb, o.Keys[k]);
                        sb.Append(": ");
                        WriteValue(sb, o[o.Keys[k]], indent, depth + 1);
                    }
                    Nl(sb, indent, depth);
                    sb.Append('}');
                    return;
                case System.Collections.IEnumerable e:
                    var items = new List<object>();
                    foreach (var x in e) items.Add(x);
                    if (items.Count == 0) { sb.Append("[]"); return; }
                    sb.Append('[');
                    for (int k = 0; k < items.Count; k++)
                    {
                        if (k > 0) sb.Append(',');
                        Nl(sb, indent, depth + 1);
                        WriteValue(sb, items[k], indent, depth + 1);
                    }
                    Nl(sb, indent, depth);
                    sb.Append(']');
                    return;
                default:
                    WriteString(sb, Convert.ToString(v, CultureInfo.InvariantCulture));
                    return;
            }
        }

        static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
