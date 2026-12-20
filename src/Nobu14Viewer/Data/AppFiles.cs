using System;
using System.IO;
using System.Linq;

namespace Nobu14Viewer.Data
{
    /// <summary>
    /// 程序自己的文件全部放在 exe 所在文件夹（便携：整个文件夹拷走就是全部），不往 C 盘别处写：
    ///   nobu14viewer_userdata.json   用户数据（标记 / 配队 / 部署 / 城池定位 / 培养目标）
    ///   nobu14viewer_window.json     窗口位置大小
    ///   启动错误.log                  出错时才有
    /// 以前的版本写过两个程序外的位置，启动时搬回来并删掉（见 MigrateLegacy）。
    /// </summary>
    public static class AppFiles
    {
        public static string Dir => AppDomain.CurrentDomain.BaseDirectory;
        public static string PathOf(string name) => Path.Combine(Dir, name);

        public const string WindowFile = "nobu14viewer_window.json";

        /// <summary>旧位置（2026-12-20 之前的版本用过）：用户数据的备用目录、窗口位置目录。</summary>
        public static string LegacyUserDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nobu14viewer");
        public static string LegacyLocalDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nobu14Viewer");

        /// <summary>
        /// 一次性搬家：旧位置的文件 → 程序文件夹，核对一致后删掉旧文件；旧目录空了一并删掉。
        /// 程序文件夹里已经有同名文件时不覆盖、也不删旧文件（两份都留着，交给人判断），返回提示。
        /// 只在正常启动时调用（自测 / 截图用 --userdata 副本，不碰真实位置）。返回给状态栏的说明，没事 = null。
        /// </summary>
        public static string MigrateLegacy() => MigrateLegacy(LegacyUserDir, LegacyLocalDir, Dir);

        /// <summary>同上，目录可指定（自测用临时目录，不碰真实位置）。</summary>
        public static string MigrateLegacy(string userDir, string localDir, string destDir)
        {
            var notes = new System.Collections.Generic.List<string>();
            Move(Path.Combine(userDir, UserData.FileName), Path.Combine(destDir, UserData.FileName), notes);
            Move(Path.Combine(localDir, "window.json"), Path.Combine(destDir, WindowFile), notes);
            RemoveIfEmpty(userDir);
            RemoveIfEmpty(localDir);
            return notes.Count == 0 ? null : string.Join("；", notes);
        }

        static void Move(string from, string to, System.Collections.Generic.List<string> notes)
        {
            try
            {
                if (!File.Exists(from)) return;
                if (File.Exists(to))
                {
                    notes.Add($"旧位置还有一份 {Path.GetFileName(from)}（{from}），程序文件夹里已有同名文件，没有覆盖");
                    return;
                }
                File.Copy(from, to);
                if (!File.ReadAllBytes(from).SequenceEqual(File.ReadAllBytes(to)))
                {
                    File.Delete(to);
                    notes.Add("搬 " + from + " 失败（复制后不一致），旧文件没动");
                    return;
                }
                File.Delete(from);
                notes.Add($"已把 {from} 搬到程序文件夹");
            }
            catch (Exception ex) { notes.Add("搬 " + from + " 失败：" + ex.Message); }
        }

        static void RemoveIfEmpty(string dir)
        {
            try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
            catch { }
        }
    }
}
