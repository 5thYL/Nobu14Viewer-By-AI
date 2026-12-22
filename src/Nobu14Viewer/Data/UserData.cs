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

        /// <summary>保存点单独一个文件：不混进用户数据，撤销不会连它一起退，存档坏了它还在。换了 --userdata 就跟着那个文件走。</summary>
        public static string SavePointPath => Beside(".savepoint.json", AppFiles.SavePointFile);
        /// <summary>上次关闭时的撤销记录。</summary>
        public static string UndoPath => Beside(".undo.json", AppFiles.UndoFile);
        static string Beside(string ext, string name) => OverridePath != null ? Path.ChangeExtension(OverridePath, null) + ext : AppFiles.PathOf(name);

        /// <summary>读保存点 / 撤销记录；没有、读不出来或内容坏了 = null（当作没有，文件不动）。</summary>
        public static JObj LoadExtra(string path)
        {
            try { var t = ReadText(path); return string.IsNullOrWhiteSpace(t) ? null : Json.Parse(t) as JObj; }
            catch (Exception ex) when (ex is IOException || ex is FormatException) { return null; }
        }

        public static bool SaveExtra(string path, JObj d) => Write(path, d);

        /// <summary>存档文件现在的指纹：撤销记录只对得上关闭时的那份内容，之后换过、改过就不能再用。</summary>
        public static string Stamp()
        {
            using (var h = System.Security.Cryptography.SHA256.Create()) return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(ReadText(DataPath) ?? ""))).Replace("-", "");
        }

        public static bool Save(JObj d) => Write(DataPath, d);

        static bool Write(string p, JObj d)
        {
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
