using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Nobu14Viewer.Data
{
    /// <summary>
    /// 运行中的 NOBU14PK.exe 的只读门面（依据见 docs/02、docs/16；改动偏移后跑 build.ps1 -Live）。
    /// 只调用 ReadProcessMemory，从不写游戏内存。
    ///
    /// 所有表都从游戏自己的总管理对象拿：模块里一个固定位置存着它的指针，它里面每张表是一个指针数组（头、尾两个指针），
    /// 条数、位置都是现成的，不用搜内存，也不用猜表有多长。拿到以后再核对一遍类签名（vtable）和步长，对不上就报错，不硬读。
    /// </summary>
    public sealed partial class LiveGame : IGameSource
    {
        public const string GameExe = "NOBU14PK.exe";

        /// <summary>总管理对象的指针。下面各表的 Slot = 指针数组的头在这个对象里的位置（尾 = +4）。</summary>
        const int WorldRva = 0x4275E08;
        /// <summary>日期对象指针在总管理对象里的位置；它的 +0x1CC = 现在的日期：u16 年、u8 月、u8 日。</summary>
        const int DateSlot = 0x21C, DateNow = 0x1CC;

        /// <summary>一张表在哪：Slot、类签名的 RVA、每条多大。</summary>
        readonly struct Where
        {
            public readonly string Name; public readonly int Slot, Vt, Stride;
            public Where(string name, int slot, int vt, int stride) { Name = name; Slot = slot; Vt = vt; Stride = stride; }
        }
        static readonly Where
            OfficerAt = new Where("武将", 0x8C, 0xB44AEC, 0x150), ForceAt = new Where("势力", 0xA4, 0xB457B4, 0x118),
            CastleAt = new Where("城池", 0xB0, 0xB45158, 0x2E4C), UnitAt = new Where("部队", 0xC8, 0xB46EB8, 0x1A0),
            NodeAt = new Where("路口", 0xE0, 0xB16A40, 0x40), RoadAt = new Where("街道", 0x134, 0xB16ABC, 0x20),
            FacilityAt = new Where("设施", 0xF8, 0xB4561C, 0x11C), KokujinAt = new Where("国人众", 0x1C4, 0xB46CA8, 0x324),
            SkillAt = new Where("专长", 0x158, 0xB16F00, 0xF4), CondAt = new Where("专长条件", 0x164, 0xB16F44, 0x0C),
            GrowthAt = new Where("成长类型", 0x170, 0xB16F64, 0x10C), TacticAt = new Where("战法", 0x194, 0xB46E20, 0x94);

        readonly ProcessMemory _pm;
        readonly long _base;
        long _world;
        readonly Dictionary<string, GameTable> _read = new Dictionary<string, GameTable>();
        GameTables _static;
        readonly Dictionary<long, string> _taskLabel = new Dictionary<long, string>();

        public bool IsSnapshot => false;
        public string SourceLabel => "PID " + _pm.Pid;
        public int Pid => _pm.Pid;

        /// <summary>正在运行的游戏。开了不止一个时取有窗口的、占内存最多的：重复启动会留下一个没有窗口的空进程，里面什么都没有。</summary>
        public static int? FindPid()
        {
            var ps = Process.GetProcessesByName(System.IO.Path.GetFileNameWithoutExtension(GameExe));
            long Size(Process p) { try { return (p.MainWindowHandle != IntPtr.Zero ? 1L << 40 : 0) + p.WorkingSet64; } catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception) { return -1; } }   // 刚好退出了
            try { return ps.Length > 0 ? ps.OrderByDescending(Size).First().Id : (int?)null; }
            finally { foreach (var p in ps) p.Dispose(); }
        }

        public LiveGame(int pid)
        {
            _pm = new ProcessMemory(pid);
            _base = _pm.ModuleBase();
            if (_base != 0) { NewRound(); return; }
            _pm.Dispose();
            throw new InvalidOperationException("无法读取游戏模块基址（32/64 位不匹配或权限不足）");
        }

        public void Dispose() => _pm.Dispose();

        /// <summary>开始新的一轮读取：上一轮读进来的表作废（专长、战法这些固定不变的除外）。</summary>
        public void NewRound() { _read.Clear(); _castleName = null; _world = _pm.U32(_base + WorldRva); }

        /// <summary>这一轮用到的表，各有几条（在线自测报告用）。</summary>
        public IEnumerable<(string name, int count)> TablesRead => _read.Select(kv => (kv.Key, kv.Value.Count));

        /// <summary>取一张表；同一轮里只读一次，各处看到的是同一时刻的数据。</summary>
        GameTable Table(Where at)
        {
            if (_read.TryGetValue(at.Name, out var got)) return got;
            long lo = _world == 0 ? 0 : _pm.U32(_world + at.Slot), hi = lo == 0 ? 0 : _pm.U32(_world + at.Slot + 4);
            if (hi <= lo) throw new InvalidOperationException($"未找到{at.Name}表（游戏是否已载入存档？）");
            int n = (int)Math.Min(20000, (hi - lo) / 4);
            long head = _pm.U32(lo), last = _pm.U32(lo + 4L * (n - 1));
            var d = last == head + (long)(n - 1) * at.Stride && _pm.U32(head) == (uint)(_base + at.Vt) ? _pm.Read(head, n * at.Stride) : null;
            if (d == null) throw new InvalidOperationException($"{at.Name}表的结构与预期不符（游戏版本不同，或正在载入）");
            return _read[at.Name] = new GameTable(head, n, at.Stride, d);
        }

        public (int year, int month) Date
        {
            get { var d = _pm.Rec(_pm.U32(_world + DateSlot) + DateNow, 4); return (d.U16(0), d.U8(2)); }
        }

        // ================= 势力 =================
        /// <summary>势力指针 → 编号；没有势力 = -1（0 号是真的势力：1534 年开局的剧本里是齋藤家）。</summary>
        int ForceIdx(long ptr) => Table(ForceAt).IndexOf(ptr);

        /// <summary>势力 +0x20 → 本体（+0x04 名字、+0x34 已启用的政策）；+0x1C 只有玩家的势力才有。</summary>
        const int ForceBody = 0x20, ForceUser = 0x1C, BodyName = 0x04, BodyPolicies = 0x34;

        public string ForceName(int idx) => _pm.Rec(Table(ForceAt)[idx].U32(ForceBody) + BodyName, 0x20).Text(0, 0x20);

        public PlayerForce FindPlayerForce()
        {
            var t = Table(ForceAt);
            for (int i = 0; i < t.Count; i++) if (t[i].U32(ForceUser) != 0) return new PlayerForce { Idx = i, Name = ForceName(i) };
            return null;
        }
    }
}
