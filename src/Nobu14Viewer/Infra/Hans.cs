using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Nobu14Viewer.Infra
{
    /// <summary>
    /// 繁体 → 简体：用 Windows 自带的 LCMapStringEx（LCMAP_SIMPLIFIED_CHINESE），不在程序里存对照表。
    /// 逐字换算。Windows 不换「於」（它在简体里也是合法的字），游戏文字里的「於」都是介词，另外换成「于」。
    /// 人名、城名、势力名、地名保持游戏原文，其余（专长、战法、成长类型、设施、特产和各种说明）都换。
    /// </summary>
    public static class Hans
    {
        const uint LCMAP_SIMPLIFIED_CHINESE = 0x02000000;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern int LCMapStringEx(string locale, uint flags, string src, int srcLen, [Out] char[] dest, int destLen,
            IntPtr version, IntPtr reserved, IntPtr sortHandle);

        static readonly Dictionary<string, string> _cache = new Dictionary<string, string>();

        public static string FromHant(string s)
        {
            if (string.IsNullOrEmpty(s)) return s ?? "";
            lock (_cache)
                if (_cache.TryGetValue(s, out var hit)) return hit;
            string r = s;
            int n = LCMapStringEx("zh-CN", LCMAP_SIMPLIFIED_CHINESE, s, s.Length, null, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (n > 0)
            {
                var buf = new char[n];
                if (LCMapStringEx("zh-CN", LCMAP_SIMPLIFIED_CHINESE, s, s.Length, buf, n, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) == n)
                    r = new string(buf, 0, n).Replace('於', '于');
            }
            lock (_cache) _cache[s] = r;
            return r;
        }
    }
}
