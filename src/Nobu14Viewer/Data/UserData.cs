using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Nobu14Viewer.Infra;

namespace Nobu14Viewer.Data
{
    /// <summary>
    /// nobu14viewer_userdata.json 读写（与旧版 userdata.py 完全兼容）：
    /// 同目录优先、不可写退回 ~/.nobu14viewer；写盘走 .tmp + 原子替换；
    /// 每次保存先读回磁盘内容，只改调用方负责的字段，其余字段原样保留。
    /// </summary>
    public static class UserData
    {
        public const string FileName = "nobu14viewer_userdata.json";
        static string _path;

        /// <summary>测试/便携用：命令行 --userdata 指定文件。</summary>
        public static string OverridePath;

        public static string DataPath
        {
            get
            {
                if (OverridePath != null) return OverridePath;
                if (_path != null) return _path;
                string dir = AppDomain.CurrentDomain.BaseDirectory;
                string p = Path.Combine(dir, FileName);
                try
                {
                    if (File.Exists(p))
                    {
                        using (new FileStream(p, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) { }
                        return _path = p;
                    }
                    using (new FileStream(p, FileMode.Append, FileAccess.Write)) { }
                    return _path = p;
                }
                catch { }
                string fb = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nobu14viewer");
                Directory.CreateDirectory(fb);
                return _path = Path.Combine(fb, FileName);
            }
        }

        static JObj DefaultTeam() { var t = new JObj(); t["name"] = "配队 1"; t["members"] = new List<object>(); t["deployed"] = false; return t; }

        static void FillDefaults(JObj d)
        {
            d.SetDefault("marked", new List<object>());
            d.SetDefault("teams", new List<object> { DefaultTeam() });
            d.SetDefault("active_team", 0L);
            d.SetDefault("player_cid", null);
            d.SetDefault("frontline_castles", new List<object>());
            d.SetDefault("rear_castles", new List<object>());
            d.SetDefault("deployments", new JObj());
            if (!(d["teams"] is List<object> t) || t.Count == 0) d["teams"] = new List<object> { DefaultTeam() };
        }

        /// <summary>读盘；文件缺失或损坏时返回默认内容（同 ud.load）。</summary>
        public static JObj Load()
        {
            var p = DataPath;
            JObj d = null;
            try
            {
                if (File.Exists(p) && new FileInfo(p).Length > 0)
                    d = Json.Parse(File.ReadAllText(p, Encoding.UTF8)) as JObj;
            }
            catch { d = null; }
            d = d ?? new JObj();
            FillDefaults(d);
            return d;
        }

        public static bool Save(JObj d)
        {
            var p = DataPath;
            var tmp = p + ".tmp";
            try
            {
                // 与旧版一致：Python 在 Windows 文本模式写出的是 CRLF（字符串里的换行已转义，不受影响）
                File.WriteAllText(tmp, Json.Write(d, 1).Replace("\n", "\r\n"), new UTF8Encoding(false));
                if (File.Exists(p)) File.Replace(tmp, p, null, true);
                else File.Move(tmp, p);
                return true;
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                return false;
            }
        }
    }
}
