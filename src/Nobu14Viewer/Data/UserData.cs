using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Nobu14Viewer.Infra;

namespace Nobu14Viewer.Data
{
    /// <summary>
    /// nobu14viewer_userdata.json 读写：
    /// 只放在 exe 同目录（不再退回 ~/.nobu14viewer：程序文件夹写不了就保存失败并提示，不往别处丢文件）；写盘走 .tmp + 原子替换；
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
                return _path ?? (_path = AppFiles.PathOf(FileName));
            }
        }

        static void FillDefaults(JObj d)
        {
            d.SetDefault("marked", new List<object>());
            d.SetDefault("player_cid", null);
            d.SetDefault("frontline_castles", new List<object>());
            d.SetDefault("rear_castles", new List<object>());
        }

        /// <summary>
        /// 读盘。没有文件 = 默认内容（新用户）。
        /// 读不出来（被占用、没权限）= 稍等再试几次，还不行就抛 IOException：绝不能当成空的，否则下一次保存会把整份数据冲掉。
        /// 内容坏了（不是合法 JSON）= 先把坏文件另存一份 <see cref="SetAsidePath"/>，再用 lastGood（这次运行里最后一份好的）或默认内容。
        /// </summary>
        public static JObj Load(JObj lastGood = null)
        {
            var text = ReadText(DataPath);
            JObj d = null;
            if (!string.IsNullOrWhiteSpace(text))
            {
                try { d = Json.Parse(text) as JObj; } catch (FormatException) { }
                if (d == null)
                {
                    var aside = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(DataPath)), Path.GetFileNameWithoutExtension(DataPath) + $".损坏-{DateTime.Now:yyyyMMdd-HHmmss}.json");
                    File.Copy(DataPath, aside, true);
                    SetAsidePath = aside;
                    d = lastGood;
                }
            }
            d = d ?? new JObj();
            FillDefaults(d);
            return d;
        }

        /// <summary>这次运行里发现数据文件损坏时，坏文件另存到了哪里（没有 = null）。</summary>
        public static string SetAsidePath;

        static string ReadText(string p)
        {
            for (int tries = 0; ; tries++)
            {
                try
                {
                    if (!File.Exists(p)) return null;
                    using (var f = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var r = new StreamReader(f, Encoding.UTF8)) return r.ReadToEnd();
                }
                catch (FileNotFoundException) { return null; }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    if (tries >= 5) throw new IOException("无法读取用户数据文件（可能正被其他程序占用）：\n" + p + "\n\n" + ex.Message, ex);
                    System.Threading.Thread.Sleep(60);
                }
            }
        }

        public static bool Save(JObj d)
        {
            var p = DataPath;
            var tmp = p + ".tmp";
            try
            {
                // 缩进 1、CRLF（字符串里的换行已转义，不受影响）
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
