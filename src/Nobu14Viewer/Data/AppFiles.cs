using System;
using System.IO;
using System.Linq;

namespace Nobu14Viewer.Data
{
    /// <summary>
    /// 程序自己的文件全部放在 exe 所在文件夹（便携：整个文件夹拷走就是全部），不往 C 盘别处写：
    ///   nobu14viewer_userdata.json   用户数据（标记 / 配队 / 部署 / 城池定位 / 培养目标）
    ///   nobu14viewer_window.json     窗口位置大小
    ///   nobu14viewer_savepoint.json  上次点「保存」时的配队和部署，「重置」用
    ///   nobu14viewer_undo.json       上次关闭时的撤销记录
    ///   启动错误.log                  出错时才有
    /// </summary>
    public static class AppFiles
    {
        public static string Dir => AppDomain.CurrentDomain.BaseDirectory;
        public static string PathOf(string name) => Path.Combine(Dir, name);

        public const string WindowFile = "nobu14viewer_window.json";
        public const string SavePointFile = "nobu14viewer_savepoint.json";
        public const string UndoFile = "nobu14viewer_undo.json";
    }
}
