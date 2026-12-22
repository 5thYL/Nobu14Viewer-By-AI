using System;
using System.Collections.Generic;
using System.Text;
using Nobu14Viewer.Infra;

namespace Nobu14Viewer.Data
{
    /// <summary>KOEI 自定义字符 + Big5 解码。</summary>
    static class TextCodec
    {
        static Dictionary<int, string> _map;
        static readonly Encoding Cp950 = Encoding.GetEncoding(950, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

        static Dictionary<int, string> Map
        {
            get
            {
                if (_map != null) return _map;
                var m = new Dictionary<int, string>();
                if (StaticData.LoadResource("koei_chars.json") is JObj o && o.Obj("chars") is JObj c)
                    foreach (var k in c.Keys)
                        if (k.Length == 4) m[Convert.ToInt32(k, 16)] = Convert.ToString(c[k]);
                return _map = m;
            }
        }

        public static string Decode(byte[] raw, int off = 0, int len = -1)
        {
            if (raw == null) return "";
            int end = len < 0 ? raw.Length : Math.Min(raw.Length, off + len);
            var sb = new StringBuilder();
            var map = Map;
            int i = off;
            while (i < end)
            {
                byte b0 = raw[i];
                if (b0 == 0) break;
                if (b0 >= 0x81 && b0 <= 0xFE && i + 1 < end)
                {
                    int key = (b0 << 8) | raw[i + 1];
                    if (map.TryGetValue(key, out var s)) sb.Append(s);
                    else
                    {
                        try { sb.Append(Cp950.GetString(raw, i, 2)); }
                        catch (DecoderFallbackException) { }
                    }
                    i += 2;
                }
                else i++;
            }
            return sb.ToString();
        }

        public static byte[] Encode(string s) => Cp950.GetBytes(s);
    }
}
