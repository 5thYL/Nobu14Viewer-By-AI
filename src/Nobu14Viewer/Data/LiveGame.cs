using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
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

    /// <summary>一个进程的只读内存视图（只申请 VM_READ + QUERY_INFORMATION 权限）。</summary>
    sealed class ProcessMemory : IDisposable
    {
        public readonly int Pid;
        IntPtr _h;
        long? _base;
        List<(long b, long s)> _regions;
        /// <summary>其中的堆内存（不含模块映像和映射文件）：游戏的各张表都在这里。</summary>
        readonly List<(long b, long s)> _private = new List<(long, long)>();
        const long MaxUserAddr = 0x7FFFFFFF;

        public ProcessMemory(int pid)
        {
            Pid = pid;
            _h = Native.OpenProcess(Native.PROCESS_VM_READ | Native.PROCESS_QUERY_INFORMATION, false, pid);
            if (_h == IntPtr.Zero)
                throw new InvalidOperationException("无法打开游戏进程（权限不足时请用管理员身份运行本程序）");
        }

        public void Dispose()
        {
            if (_h != IntPtr.Zero) { Native.CloseHandle(_h); _h = IntPtr.Zero; }
        }

        public byte[] Read(long addr, int size)
        {
            if (_h == IntPtr.Zero || addr == 0 || size <= 0) return null;
            var buf = new byte[size];
            if (!Native.ReadProcessMemory(_h, new IntPtr(addr), buf, new IntPtr(size), out var got)) return null;
            int n = (int)got.ToInt64();
            if (n == size) return buf;
            var r = new byte[n];
            Buffer.BlockCopy(buf, 0, r, 0, n);
            return r;
        }

        public uint U32(long addr)
        {
            var d = Read(addr, 4);
            return d != null && d.Length == 4 ? BitConverter.ToUInt32(d, 0) : 0;
        }

        public List<(long b, long s)> Regions()
        {
            if (_regions != null) return _regions;
            var outp = new List<(long, long)>();
            long addr = 0;
            int sz = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.MEMORY_BASIC_INFORMATION));
            while (addr < MaxUserAddr)
            {
                if (Native.VirtualQueryEx(_h, new IntPtr(addr), out var mbi, new IntPtr(sz)) == IntPtr.Zero) break;
                long b = mbi.BaseAddress.ToInt64();
                long s = mbi.RegionSize.ToInt64();
                if (mbi.State == Native.MEM_COMMIT && s > 0
                    && (mbi.Protect & Native.PAGE_GUARD) == 0 && mbi.Protect != Native.PAGE_NOACCESS)
                {
                    outp.Add((b, s));
                    if (mbi.Type == Native.MEM_PRIVATE) _private.Add((b, s));
                }
                long nxt = b + s;
                if (nxt <= addr) break;
                addr = nxt;
            }
            return _regions = outp;
        }

        public long ModuleBase(string exe = LiveGame.GameExe)
        {
            if (_base.HasValue) return _base.Value;
            long result = 0;
            var snap = Native.CreateToolhelp32Snapshot(Native.TH32CS_SNAPMODULE | Native.TH32CS_SNAPMODULE32, Pid);
            if (snap != new IntPtr(-1) && snap != IntPtr.Zero)
            {
                try
                {
                    var me = new Native.MODULEENTRY32W { dwSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.MODULEENTRY32W)) };
                    if (Native.Module32FirstW(snap, ref me))
                        do
                        {
                            if (string.Equals(me.szModule, exe, StringComparison.OrdinalIgnoreCase))
                            { result = me.modBaseAddr.ToInt64(); break; }
                        } while (Native.Module32NextW(snap, ref me));
                }
                finally { Native.CloseHandle(snap); }
            }
            _base = result;
            return result;
        }

        /// <summary>分块扫描所有已提交区域（块之间保留重叠，跨块的命中也能找到）。</summary>
        public IEnumerable<long> Scan(byte[] needle, long minRegion = 0)
        {
            const int Chunk = 32 * 1024 * 1024;
            int overlap = needle.Length - 1;
            foreach (var (b, s) in Regions())
            {
                if (s < Math.Max(minRegion, needle.Length)) continue;
                long off = 0;
                while (off < s)
                {
                    int n = (int)Math.Min(Chunk, s - off);
                    var data = Read(b + off, n);
                    if (data == null || data.Length < needle.Length) break;
                    // 上一块只报完整落在块内的命中，所以重叠区里的命中不会重复
                    for (int i = IndexOf(data, needle, 0); i >= 0; i = IndexOf(data, needle, i + 1))
                        yield return b + off + i;
                    if (off + n >= s) break;
                    off += Math.Max(1, n - overlap);
                }
            }
        }

        /// <summary>
        /// 一遍扫完堆内存，同时找多个 4 字节值（只看 4 字节对齐的位置），多核并行。返回 值 → 地址（升序）。
        /// 各表的签名（vtable 指针、武将 / 国人众表头名字的前两个字）都是对齐的，所以 9 张表扫一遍就够，不用各扫一遍。
        /// </summary>
        /// <param name="close">彼此挨得近的值（vtable 都在模块的一小段里）：先用一次范围比较筛掉绝大多数。</param>
        /// <param name="r0">另外两个离得远的值。</param>
        public Dictionary<uint, List<long>> ScanDwords(uint[] close, uint r0, uint r1)
        {
            const int Chunk = 256 * 1024;   // 放得进 CPU 二级缓存；实测 24 线程 256 KB 74 ms、4 MB 351 ms
            var parts = new List<(long at, int len)>();
            Regions();
            foreach (var (b, s) in _private)
                for (long off = 0; off < s; off += Chunk) parts.Add((b + off, (int)Math.Min(Chunk, s - off)));
            uint lo = close.Min(), span = close.Max() - lo;   // v - lo 按无符号算，一次比较同时排除更小和更大的
            var found = close.Concat(new[] { r0, r1 }).Distinct().ToDictionary(v => v, v => new List<long>());
            System.Threading.Tasks.Parallel.ForEach(parts, () => (buf: new uint[Chunk / 4], hits: new List<(uint, long)>()), (part, _, my) =>
            {
                if (_h == IntPtr.Zero || !Native.ReadProcessMemory(_h, new IntPtr(part.at), my.buf, new IntPtr(part.len), out var got)) return my;
                int n = (int)(got.ToInt64() / 4);
                var buf = my.buf;
                for (int i = 0; i < n && i < buf.Length; i++)
                {
                    uint v = buf[i];
                    if (v - lo <= span ? Array.IndexOf(close, v) >= 0 : v == r0 || v == r1) my.hits.Add((v, part.at + 4L * i));
                }
                return my;
            }, my => { lock (found) foreach (var (v, at) in my.hits) found[v].Add(at); });
            foreach (var l in found.Values) l.Sort();
            return found;
        }

        /// <summary>
        /// 找「从命中点开始每隔 stride 字节都还是同一个 pattern，连续 ≥ minRun 次」的签名，
        /// 只看 ≥ 0x1000 的区域。给了 near 就先找包含 near 的那块区域（同一批静态表挨在一起，省掉大半扫描）。
        /// </summary>
        public long FindRun(byte[] pattern, int minRun, int stride, long near = 0)
        {
            var regions = Regions().ToList();
            if (near != 0) regions = regions.OrderBy(r => near >= r.Item1 && near < r.Item1 + r.Item2 ? 0 : 1).ToList();
            foreach (var (b, s) in regions)
            {
                if (s < 0x1000) continue;
                if (s > int.MaxValue) continue;
                var data = Read(b, (int)s);
                if (data == null) continue;
                int plen = pattern.Length;
                for (int i = IndexOf(data, pattern, 0); i >= 0; i = IndexOf(data, pattern, i + 1))
                {
                    int run = 0, p = i;
                    while (p + plen <= data.Length && Eq(data, p, pattern)) { run++; p += stride; }
                    if (run >= minRun) return b + i;
                }
            }
            return 0;
        }

        /// <summary>
        /// data 里从 from 起第一次出现 pat 的位置（没有返回 -1）。先用 Array.IndexOf 找一个「支点」字节
        /// （.NET 对 byte[] 走按字长比较的快速路径，接近 memchr），再逐字节比对整段。
        /// 支点挑模式里不常见的字节：vtable 指针以 0x20、0x00、0x01 开头的很多，拿它们当支点会频繁误停。
        /// 平时用不到（各表由 ScanDwords 一遍找齐），只在那里没找到时兜底。
        /// </summary>
        static int IndexOf(byte[] data, byte[] pat, int from)
        {
            int pv = Pivot(pat), last = data.Length - pat.Length;
            byte b = pat[pv];
            while (from <= last)
            {
                int i = Array.IndexOf(data, b, from + pv, last - from + 1);
                if (i < 0) return -1;
                i -= pv;
                if (Eq(data, i, pat)) return i;
                from = i + 1;
            }
            return -1;
        }

        /// <summary>两个地址在不在同一块内存区域里。</summary>
        public bool SameRegion(long a, long b)
        {
            foreach (var (at, s) in Regions()) if (a >= at && a < at + s) return b >= at && b < at + s;
            return false;
        }

        static int Pivot(byte[] pat)
        {
            for (int k = 0; k < pat.Length; k++)
            {
                byte x = pat[k];
                if (x != 0x00 && x != 0xFF && x != 0x20 && x != 0x01 && x != 0x02) return k;
            }
            return 0;
        }

        static bool Eq(byte[] d, int i, byte[] p)
        {
            for (int k = 0; k < p.Length; k++) if (d[i + k] != p[k]) return false;
            return true;
        }
    }

    /// <summary>
    /// 运行中的 NOBU14PK.exe 只读门面（偏移与判定依据见 docs/02、docs/16；改动偏移后跑 build.ps1 -Live）。
    /// 只调用 ReadProcessMemory / VirtualQueryEx，从不写游戏内存。
    /// </summary>
    public sealed class LiveGame : IGameSource
    {
        public const string GameExe = "NOBU14PK.exe";

        // ---- 武将 ----
        const int Step = 0x150, OffForce = 0xA0, OffStats = 0xC7, OffBirth = 0xBE, OffDebut = 0xC0, OffDeath = 0xC2,
            OffState = 0xAC, OffService = 0x102, OffExtra = 0x104, OffAppear = 0x136, OffDaimyo = 0x134,
            OffGrowth = 0x13A, OffGrowthExp = 0xF4, OffLocation = 0xA8, OffTacticLink = 0x84, OffTask = 0xB0;
        const int TacticStep = 0x94, TacticCount = 103;
        /// <summary>
        /// 战法条目：+0x04 名字、+0x26 说明（"dummy" = 没有）、+0x46 u16 常时型分类标志、+0x48 u8 系统、
        /// +0x4C u16 参数（系统 3 = 关联专长，其余 = 采配消耗）、+0x50 效果槽 ×8（u16 类型 / 持续 / 对象 / 数值，类型 0xFFFF 结束）。
        /// </summary>
        const int TacOffName = 0x04, TacOffDesc = 0x26, TacOffKind = 0x46, TacOffSys = 0x48, TacOffParam = 0x4C, TacOffSlots = 0x50, TacSlots = 8;
        // ---- 专长 / 成长类型（2026-12-21 实测：都有自己的 vtable，和战法表在同一块堆内存里，按签名定位，不依赖地址）----
        const long SkillVtRva = 0xB16F00, GrowthVtRva = 0xB16F64;
        /// <summary>专长条目：+0x04 名字、+0x26 说明、+0xA8 分类内序号、+0xA9 分类、+0xAA 强度、+0xAB 等级。共 247 条（200 起是官位）。</summary>
        const int SkillStep = 0xF4, SkOffName = 0x04, SkOffDesc = 0x26, SkOffGrade = 0xA8, SkOffCat = 0xA9, SkOffAmount = 0xAA, SkOffRate = 0xAF, SkOffTier = 0xB2, SkOffOrder = 0xB3, SkOffVals = 0xB4, SkValCount = 16;
        /// <summary>成长类型条目：+0x04 名字、+0x13 起每个专长一字节条件码（下标 = 专长编号，0xFF = 学不到），+0x10A u16 = 显示顺序（0 起，不重复）。名字为空 = 表尾。</summary>
        const int GrowthStep = 0x10C, GrOffName = 0x04, GrOffConds = 0x13, GrOffOrder = 0x10A;
        /// <summary>专长条件条目（下标 = 条件码，共 44 条）：+0x04 统 / 武 / 智 / 政 各一字节成长要求，+0x08 u32 性别（1 = 女）。2026-12-21 和修改器「特性条件」对照。</summary>
        const long CondVtRva = 0xB16F44;
        const int CondStep = 0x0C, CdOffNeed = 0x04, CdOffFemale = 0x08, CondMax = 64;
        /// <summary>战法条目类的 vtable RVA（base=0x40000 时的 0x00B86E20）。必须按基址换算，写死绝对值会在基址变化后全部读空。</summary>
        const long TacticVtRva = 0xB46E20;
        uint TacticSig => (uint)(_base + TacticVtRva);
        // ---- 势力 ----
        const int ForceStep = 0x118, ForceCount = 376;
        const long ForceVtRva = 0xB457B4;
        // ---- 城池 ----
        const long CastleVtRva = 0xB45158, NameVtRva = 0xB45268, UnitVtRva = 0xB46EB8, MoveCmdVtRva = 0xB47108, ReturnCmdVtRva = 0xB47218;
        /// <summary>
        /// state5 行军命令对象（命令节点 +0x10/+0x14）。只有两种类：MoveCmdVtRva =「移動」（vtable 第 9 个虚函数返回命令编号 7），
        /// ReturnCmdVtRva =「返回」（编号 6）；早先误以为是「军团 / 大名军团」。两种的 +0x18 都是出发城；
        /// 只有「移動」的 +0x0C 是目标表（+0x04 → 目标节点），**节点 +0x08 才是目标城**；「返回」不能读目标表。
        /// 2026-12-21 实测 37 个「移動」全部解出，且目的地全属自己势力（松永久秀→吉田郡山城、遊佐信教→岸和田城）。
        /// 之前错把目标表头的 +0x18 当目标城，才会显示去砥石城或读成 0。
        /// </summary>
        const int PartyOffTargetList = 0x0C, PartyOffOrigin = 0x18, TargetNodeOffCastle = 0x08;
        const int CastleStep = 0x2E4C, CastleCount = 601;
        /// <summary>
        /// 城下区块（区画）：嵌在城池记录 +0x211C 起，10 格、步长 0x14C，每格首 dword = DistrictVtRva。2026-12-21 和游戏「建設」画面逐格对过。
        /// +0x04 → 本城池；+0x10 格号；+0x1A u8 已建设施、+0x1B u8 建设中设施（0xFF = 无）；
        /// +0x124 / +0x126 / +0x128 u16 = 这格给的石高 / 商业 / 兵舍上限（只有一项非 0，三项全 0 = 未开发；各格合计 = 城池 +0xB0 / +0xAE / +0xB2）；
        /// +0x24 起 (u32 x, u32 y) × 边界点数 = 边界多边形（地图坐标，x 向东、y 向南）；
        /// +0x134 u16 = 相连格位图（bit j = 和第 j 格相连，左右对称）；+0x136 u16 = 边界点数（0 = 这格不存在）；+0x13A u16 特产（0xFFFF = 无）。
        /// 设施和特产都是「城郭」表（FacilityVtRva，步长 0x11C，75 条，名字在 +4）的序号：0–64 设施、65 整備中、66–74 特产。
        /// +0x132 u16 = 格数；+0x148 u32 位域，每 5 位一项：石高 / 商业 / 兵舍基础适性、三种设施加成（只有已开发的格存）、最高两位 = 已开发 3 / 未开发 1。
        /// 上限 = 3 × 格数 × (基础适性 + 设施加成 + 1)，全部 961 个已开发区块逐个对上（修改器「区画信息」只标了 +0x130 / +0x132，没解释）。
        /// 当前值（悬停显示的「商業 B 595/1032」的 595）= 这格名下各小格的开发值相加：小格表在城池记录 +CellOff 起，步长 16，
        /// 首 dword 是 vtable，+4 / +6 u16 = 坐标 ÷ 16，+8 u8 = 开发值，+0xA u8 = 类型；+0x130 u16 = 这格的第一小格、+0x132 = 小格数。
        /// 2026-12-21 验证：267 座城三项当前值全部等于各格合计。
        /// </summary>
        const long DistrictVtRva = 0xB45148, FacilityVtRva = 0xB4561C;
        const int DistrictOff = 0x211C, DistrictStep = 0x14C, DistrictSlots = 10, CellOff = 0x11C, CellStep = 16, FacilityStep = 0x11C, FacilityMax = 200;
        const long PolicyMgrAbs = 0x42B5E08, GDivNumAbs = 0xCACE84, GDivDenAbs = 0xCACE8C, GStandAbs = 0xCACFCC;
        // ---- 地图：路口和街道 ----
        /// <summary>路口：步长 0x40，+4 名字（Big5）、+0x28 / +0x2C 坐标、+0x30 城池 / 村庄指针、+0x34 类型（0 空、3 城、15 国人众村庄）。</summary>
        const long NodeVtRva = 0xB16A40;
        const int NodeStep = 0x40, NodeMax = 1500;
        /// <summary>路口的寻路表：RVA 处是个数、下一个是表头；步长 0x44，+6 u8 类型（3、4 = 海上）、+0x40 路口编号。</summary>
        const long GraphCountRva = 0xCA000C, GraphHeadRva = 0xCA0010;
        const int GraphStep = 0x44;
        /// <summary>全国数据的管理对象指针；金山在「城郭」表里的序号（下一个是银山）。</summary>
        const long WorldMgrRva = 0x4275E08; const int MineGold = 56;
        /// <summary>每个路口的城下用地：管理对象指针 + SiteOff 处是一棵 std::map（路口编号 → 记录），记录 +0x41C 起四个 int = 左上右下。</summary>
        const long SiteMgrRva = 0xCD5E98, SiteOff = 0x3A88 + 0xA27F54;
        Dictionary<int, int[]> _sites;
        Dictionary<int, int[]> Sites()
        {
            if (_sites != null) return _sites;   // 固定数据，读一次就够
            var r = new Dictionary<int, int[]>();
            long mgr = _pm.U32(_base + SiteMgrRva), head = mgr == 0 ? 0 : _pm.U32(mgr + SiteOff);
            if (!UserPtr(head)) return r;
            var st = new Stack<long>(); st.Push(_pm.U32(head + 4));
            while (st.Count > 0 && r.Count < 5000)
            {
                long p = st.Pop();
                if (!UserPtr(p)) continue;
                var d = _pm.Read(p, 0x440);
                if (d == null || d.Length < 0x440 || d[0xD] != 0) continue;   // +0xD = 空节点标记
                r[(int)U32(d, 0x10)] = Enumerable.Range(0, 4).Select(k => (int)U32(d, 0x14 + 0x41C + k * 4)).ToArray();
                st.Push(U32(d, 0)); st.Push(U32(d, 8));
            }
            return _sites = r;
        }
        /// <summary>街道：步长 0x20，+0xC / +0x10 两端路口、+0x14 路程、+0x18 等级、+0x1C 标志、+0x1D 地形（3、4 = 海路）。</summary>
        const long RoadVtRva = 0xB16ABC;
        const int RoadStep = 0x20, RoadMax = 3000;
        /// <summary>
        /// param_pk.n14 载入后的位置：设施自动建成 / 升二级 / 升三级要的开发度（文件里连着的「35 60 85」），扩张 / 更改区块的资金
        /// （「3000 30 3000 500 100 8000」，后面依次是修复、开发、筑城，和说明书的价钱一致）。
        /// </summary>
        static readonly long[] ParamRva = { 0xC6C8F4, 0xC6C8FC, 0xC6C904, 0xC6C140, 0xC6C148 };
        /// <summary>开第 4–10 块地要的人口：文件里连着的「20000 25000 … 50000」，隔 4 字节。1543 年全部城对过，开了 n 块的城人口都不低于对应的数。</summary>
        const long PlotPopRva = 0xC6C100;
        // ---- 国人众 ----
        const int KStep = 0x324, KCount = 200, KOffHead = 0x200, KOffName = 0x2FC, KForceToTable = 0x576DC;
        // ---- 命令 ----
        const long CommandLabelRva = 0xC95DE8;

        readonly ProcessMemory _pm;
        long _base, _start = -1, _forceTable = -1, _tacticTable = -1, _castleTable = -1, _kokujinTable = -1, _skillTable = -1, _growthTable = -1, _condTable = -1, _facTable = -1, _nodeTable = -1, _roadTable = -1;
        GameTables _tables;
        readonly Dictionary<long, string> _castleName = new Dictionary<long, string>();
        /// <summary>首次定位各表花的时间（毫秒），供在线自测报告；沿用已定位的表时不再增加。</summary>
        public readonly Dictionary<string, long> LocateMs = new Dictionary<string, long>();
        long Timed(string name, Func<long> locate)
        {
            var sw = Stopwatch.StartNew();   // 局部计时：定位国人众时会嵌套定位武将 / 势力
            long r = locate();
            LocateMs[name] = sw.ElapsedMilliseconds;
            return r;
        }
        readonly Dictionary<long, string> _taskLabel = new Dictionary<long, string>();

        public bool IsSnapshot => false;
        public string SourceLabel => "PID " + _pm.Pid;
        public int CurrentYear { get; private set; }

        public static int? FindPid()
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(GameExe);
            var ps = Process.GetProcessesByName(name);
            try { return ps.Length > 0 ? ps[0].Id : (int?)null; }
            finally { foreach (var p in ps) p.Dispose(); }
        }

        public LiveGame(int pid)
        {
            _pm = new ProcessMemory(pid);
            _base = _pm.ModuleBase();
            if (_base == 0)
            {
                _pm.Dispose();
                throw new InvalidOperationException("读不到游戏模块基址（32/64 位不匹配或权限不足）");
            }
        }

        public void Dispose() => _pm.Dispose();

        public int Pid => _pm.Pid;

        /// <summary>
        /// 再次刷新前调用：已定位的表是否仍然有效（武将表首条仍是「蠣崎」、城池/势力表 vtable 没变）。
        /// 有效就沿用，省掉整块内存扫描（首次约 0.1 秒）。实测读档后表的位置不变、内容被新存档覆盖，所以沿用也能读到新存档；
        /// 对不上（进程重启、内存被重新分配）返回 false，调用方新建一个实例重新定位。
        /// </summary>
        public bool Revalidate()
        {
            try
            {
                if (!Process.GetProcessesByName(System.IO.Path.GetFileNameWithoutExtension(GameExe)).Any(p => p.Id == Pid)) return false;
                if (_start < 0) return false;
                var rec = _pm.Read(_start, Step);
                if (rec == null || rec.Length < Step || !StatsValid(rec) || !TextCodec.Decode(rec, 0x00, 11).StartsWith(OfficerAnchor)) return false;
                if (_castleTable >= 0 && _pm.U32(_castleTable) != (uint)(_base + CastleVtRva)) return false;
                if (_nodeTable > 0 && _pm.U32(_nodeTable) != (uint)(_base + NodeVtRva) || _roadTable > 0 && _pm.U32(_roadTable) != (uint)(_base + RoadVtRva)) return false;
                if (_facTable > 0 && _pm.U32(_facTable) != (uint)(_base + FacilityVtRva)) return false;
                if (_forceTable >= 0 && _forceTable != 0 && _pm.U32(_forceTable) != (uint)(_base + ForceVtRva)) return false;
                _castleName.Clear();
                _taskLabel.Clear();
                return true;
            }
            catch { return false; }
        }

        static uint U32(byte[] d, int off) => d != null && d.Length >= off + 4 ? BitConverter.ToUInt32(d, off) : 0;
        static ushort U16(byte[] d, int off) => d != null && d.Length >= off + 2 ? BitConverter.ToUInt16(d, off) : (ushort)0;
        static bool UserPtr(long v) => v >= 0x10000 && v < 0x7FFF0000;
        static long FloorDiv(long a, long b) { long q = a / b; if (a % b != 0 && ((a < 0) != (b < 0))) q--; return q; }
        long Rel(long absAt40000) => _base + (absAt40000 - 0x40000);

        // ================= 表定位 =================
        const string OfficerAnchor = "蠣崎", KokujinAnchor = "津島眾";
        Dictionary<uint, List<long>> _hits;

        /// <summary>某个签名在内存里的全部位置（升序）。第一次用到时把所有表的签名一遍扫完。</summary>
        List<long> Hits(uint sig)
        {
            if (_hits == null)
            {
                var vts = new[] { SkillVtRva, GrowthVtRva, CondVtRva, TacticVtRva, ForceVtRva, CastleVtRva, FacilityVtRva, NodeVtRva, RoadVtRva }.Select(r => (uint)(_base + r)).ToArray();
                Timed("扫描内存", () => { _hits = _pm.ScanDwords(vts, Dword(OfficerAnchor), Dword(KokujinAnchor)); return 0; });
            }
            return _hits.TryGetValue(sig, out var l) ? l : new List<long>();
        }
        static uint Dword(string s) => BitConverter.ToUInt32(TextCodec.Encode(s), 0);

        /// <summary>
        /// 定位一张表：签名从某处起每隔 stride 字节连续出现 ≥ minRun 次。给了 near 就先看和它同一块区域的（静态表挨在一起）。
        /// 一遍扫描里没有（不会发生在正常情况下）才退回逐表扫描。
        /// </summary>
        long FindTable(long vtRva, int minRun, int stride, long near = 0)
        {
            uint sig = (uint)(_base + vtRva);
            foreach (long at in Hits(sig).OrderBy(h => near != 0 && _pm.SameRegion(near, h) ? 0 : 1))
                if (RunLength(at, sig, stride, minRun) >= minRun) return at;
            return _pm.FindRun(BitConverter.GetBytes(sig), minRun, stride, near);
        }

        long OfficerTable()
        {
            if (_start >= 0) return _start;
            return _start = Timed("武将", LocateOfficers);
        }

        long LocateOfficers()
        {
            foreach (var hit in Hits(Dword(OfficerAnchor)).Concat(_pm.Scan(TextCodec.Encode(OfficerAnchor))))
            {
                var rec = _pm.Read(hit, Step);
                if (rec != null && rec.Length > OffGrowth && StatsValid(rec))
                    return hit;
            }
            throw new InvalidOperationException("找不到武将表（游戏是否已载入进度？）");
        }

        static bool StatsValid(byte[] rec)
        {
            int a = rec[OffStats], b = rec[OffStats + 1], c = rec[OffStats + 2], d = rec[OffStats + 3];
            if (a < 1 || a > 120 || b < 1 || b > 120 || c < 1 || c > 120 || d < 1 || d > 120) return false;
            return !(a == b && b == c && c == d);
        }

        long ForceTable()
        {
            if (_forceTable >= 0) return _forceTable;
            return _forceTable = Timed("势力", () => FindTable(ForceVtRva, 3, ForceStep));
        }

        long TacticTable()
        {
            if (_tacticTable >= 0) return _tacticTable;
            return _tacticTable = Timed("战法", () => FindTable(TacticVtRva, 50, TacticStep));
        }

        long CastleTable()
        {
            if (_castleTable >= 0) return _castleTable;
            return _castleTable = Timed("城池", () => FindTable(CastleVtRva, 50, CastleStep));
        }

        // ================= 专长 / 成长类型 / 战法（静态表，读一次就缓存） =================
        static string Text(byte[] rec, int off, int len)
        {
            var t = TextCodec.Decode(rec, off, len).Trim();
            return t == "dummy" ? "" : t;
        }

        int RunLength(long start, long vt, int step, int max)
        {
            int n = 0;
            while (n < max && _pm.U32(start + (long)n * step) == (uint)vt) n++;
            return n;
        }

        public GameTables Tables()
        {
            if (_tables != null) return _tables;
            var t = new GameTables();
            long tt = TacticTable();
            if (_skillTable < 0) _skillTable = Timed("专长", () => FindTable(SkillVtRva, 50, SkillStep, tt));
            if (_growthTable < 0) _growthTable = Timed("成长类型", () => FindTable(GrowthVtRva, 50, GrowthStep, tt));
            if (_condTable < 0) _condTable = Timed("专长条件", () => FindTable(CondVtRva, 40, CondStep, tt));
            if (_skillTable == 0 || _growthTable == 0 || _condTable == 0 || tt == 0) throw new InvalidOperationException("找不到专长 / 成长类型 / 专长条件 / 战法表");

            int ns = RunLength(_skillTable, _base + SkillVtRva, SkillStep, 1000);
            for (int i = 0; i < ns; i++)
            {
                var r = _pm.Read(_skillTable + (long)i * SkillStep, SkillStep);
                if (r == null || r.Length < SkillStep) break;
                t.Skills.Add(new RawSkill
                {
                    Id = i, Order = r[SkOffOrder], Name = Text(r, SkOffName, 0x0D), Desc = Text(r, SkOffDesc, 0x51),
                    Grade = r[SkOffGrade], Cat = r[SkOffCat], Amount = r[SkOffAmount], Rate = r[SkOffRate], Tier = r[SkOffTier],
                    Vals = Enumerable.Range(0, SkValCount).Select(k => (int)BitConverter.ToInt16(r, SkOffVals + 2 * k)).ToArray(),
                });
            }
            int condCount = Math.Min(ns, GrowthStep - GrOffConds);
            int ng = RunLength(_growthTable, _base + GrowthVtRva, GrowthStep, 1000);
            for (int i = 0; i < ng; i++)
            {
                var r = _pm.Read(_growthTable + (long)i * GrowthStep, GrowthStep);
                if (r == null || r.Length < GrowthStep) break;
                var g = new RawGrowth { Id = i, Order = BitConverter.ToUInt16(r, GrOffOrder), Name = Text(r, GrOffName, 0x0F) };
                if (g.Name.Length == 0) break;
                for (int k = 0; k < condCount; k++)
                    if (r[GrOffConds + k] != 0xFF) g.Conds.Add((k, r[GrOffConds + k]));
                t.Growths.Add(g);
            }
            int nc = RunLength(_condTable, _base + CondVtRva, CondStep, CondMax);
            for (int i = 0; i < nc; i++)
            {
                var r = _pm.Read(_condTable + (long)i * CondStep, CondStep);
                if (r == null || r.Length < CondStep) break;
                t.Conditions.Add(new RawCondition
                {
                    Need = Enumerable.Range(0, 4).Select(k => (int)r[CdOffNeed + k]).ToArray(),
                    Female = BitConverter.ToUInt32(r, CdOffFemale) != 0,
                });
            }
            int nt = RunLength(tt, TacticSig, TacticStep, 1000);
            for (int i = 0; i < nt; i++)
            {
                var r = _pm.Read(tt + (long)i * TacticStep, TacticStep);
                if (r == null || r.Length < TacticStep) break;
                var x = new RawTactic
                {
                    Id = i, Name = Text(r, TacOffName, TacOffDesc - TacOffName), Desc = Text(r, TacOffDesc, TacOffSys - TacOffDesc),
                    Kind = U16(r, TacOffKind), System = r[TacOffSys], Param = U16(r, TacOffParam),
                };
                if (x.Name.Length == 0) continue;
                for (int k = 0; k < TacSlots; k++)
                {
                    int o = TacOffSlots + 8 * k, type = U16(r, o);
                    if (type == 0xFFFF) break;
                    x.Slots.Add(new TacticSlot { Type = type, Duration = U16(r, o + 2), Target = U16(r, o + 4), Value = U16(r, o + 6) });
                }
                t.Tactics.Add(x);
            }
            t.Facilities.AddRange(FacilityTable());
            t.Params = Params();
            return _tables = t;
        }

        GameParams Params()
        {
            var v = ParamRva.Select(r => (int)_pm.U32(_base + r)).ToArray();
            var p = new GameParams { Auto = v[0], Up2 = v[1], Up3 = v[2], Extend = v[3], Rezone = v[4], PlotPop = Enumerable.Range(0, 7).Select(k => (int)_pm.U32(_base + PlotPopRva + k * 4)).ToArray() };
            return p.Sane ? p : null;
        }

        /// <summary>
        /// 金山、银山：全国的设施表（管理对象 +0x80 / +0x84 = 指针数组的头和尾），+4 类型指针、+0x10 / +0x12 位置、+0x20 状态（1 没发现、2 已发现、255 这一局没有）。
        /// </summary>
        List<Mine> Mines()
        {
            var l = new List<Mine>();
            long mgr = _pm.U32(_base + WorldMgrRva); if (!UserPtr(mgr)) return l;
            long lo = _pm.U32(mgr + 0x80), hi = _pm.U32(mgr + 0x84), kinds = _pm.U32(mgr + 0xF8); if (UserPtr(kinds)) kinds = _pm.U32(kinds);
            long mul = _pm.U32(_base + 0xC6C210), div = _pm.U32(_base + 0xC69A58);
            if (!UserPtr(lo) || !UserPtr(kinds) || hi <= lo || hi - lo > 4 * 5000 || div == 0) return l;
            var ps = _pm.Read(lo, (int)(hi - lo));
            for (int i = 0; ps != null && i + 4 <= ps.Length; i += 4)
            {
                var r = _pm.Read(U32(ps, i), 0x24);
                if (r == null || r.Length < 0x24) continue;
                long k = U32(r, 4) - kinds;
                if (k != MineGold * FacilityStep && k != (MineGold + 1) * FacilityStep || r[0x20] != 1 && r[0x20] != 2) continue;
                l.Add(new Mine { X = (int)(U16(r, 0x10) * mul / div), Y = (int)(U16(r, 0x12) * mul / div), Silver = k != MineGold * FacilityStep, Found = r[0x20] == 2 });
            }
            return l;
        }

        public WorldMap Map()
        {
            var w = new WorldMap();
            if (_nodeTable < 0) _nodeTable = Timed("路口", () => FindTable(NodeVtRva, 1000, NodeStep));
            if (_roadTable < 0) _roadTable = Timed("街道", () => FindTable(RoadVtRva, 1000, RoadStep));
            long ct = CastleTable();
            if (_nodeTable <= 0 || _roadTable <= 0) return w;
            uint nv = (uint)(_base + NodeVtRva), rv = (uint)(_base + RoadVtRva);
            var d = _pm.Read(_nodeTable, NodeMax * NodeStep);
            for (int i = 0, o = 0; d != null && o + NodeStep <= d.Length && U32(d, o) == nv; i++, o += NodeStep)
            {
                var n = new MapNode { Id = i, Name = TextCodec.Decode(d, o + 4, 12), X = (int)U32(d, o + 0x28), Y = (int)U32(d, o + 0x2C), Kind = (int)U32(d, o + 0x34) };
                if (n.X == 0 && n.Y == 0) continue;   // 没用的槽位
                long p = U32(d, o + 0x30);
                if (n.Kind == MapNode.CastleAt && p >= ct && (p - ct) % CastleStep == 0) n.Castle = (int)((p - ct) / CastleStep);
                w.Nodes.Add(n);
            }
            // 领地：路口 +0x24 指向它，换成从 0 起的编号；海上的路口、预设用地各查一张表
            var areas = new Dictionary<uint, int>();
            var sites = Sites();
            var sea = new HashSet<int>();
            int gn = (int)Math.Min(5000u, _pm.U32(_base + GraphCountRva));
            var gd = _pm.Read(_pm.U32(_base + GraphHeadRva), gn * GraphStep);
            for (int o = 0; gd != null && o + GraphStep <= gd.Length; o += GraphStep) if (gd[o + 6] >= 3 && gd[o + 6] <= 4) sea.Add((int)U32(gd, o + 0x40));
            foreach (var n in w.Nodes)
            {
                uint ap = U32(d, n.Id * NodeStep + 0x24);
                if (!areas.TryGetValue(ap, out n.Area)) areas[ap] = n.Area = areas.Count;
                n.Sea = sea.Contains(n.Id);
                if (sites.TryGetValue(n.Id, out var site)) n.Site = site;
            }
            var r = _pm.Read(_roadTable, RoadMax * RoadStep);
            for (int o = 0; r != null && o + RoadStep <= r.Length && U32(r, o) == rv; o += RoadStep)
            {
                long a = U32(r, o + 0xC) - _nodeTable, b = U32(r, o + 0x10) - _nodeTable;
                if (a < 0 || b < 0 || a % NodeStep != 0 || b % NodeStep != 0 || a / NodeStep >= NodeMax || b / NodeStep >= NodeMax) continue;
                w.Roads.Add(new Road { A = (int)(a / NodeStep), B = (int)(b / NodeStep), Len = (int)U32(r, o + 0x14), Type = (int)U32(r, o + 0x18), Flag = r[o + 0x1C], Terrain = r[o + 0x1D], X = (int)U32(r, o + 4), Y = (int)U32(r, o + 8) });
            }
            w.Mines = Mines();
            return w;
        }

        int ForceIdxOf(long ptr)
        {
            long t = ForceTable();
            if (t == 0 || ptr == 0 || ptr < t) return 0;
            long idx = (ptr - t) / ForceStep;
            return idx >= 0 && idx < ForceCount ? (int)idx : 0;
        }

        // ================= 武将 =================
        int? ReadTacticId(byte[] rec, long table)
        {
            long p = U32(rec, OffTacticLink);
            if (!UserPtr(p)) return null;
            long node = _pm.U32(p);
            if (node == 0 || !UserPtr(node)) return null;
            long entry = _pm.U32(node + 8);
            if (entry == 0 || table == 0) return null;
            long off = entry - table;
            if (off < 0 || off % TacticStep != 0) return null;
            long tid = off / TacticStep;
            if (tid < 0 || tid >= TacticCount) return null;
            if (_pm.U32(entry) != TacticSig) return null;
            return (int)tid;
        }

        public List<Officer> Officers()
        {
            long start = OfficerTable();
            long tt = TacticTable();
            var outp = new List<Officer>();
            int bad = 0;
            for (int k = 0; k < 6000; k++)
            {
                long addr = start + (long)k * Step;
                var rec = _pm.Read(addr, Step);
                if (rec == null || rec.Length <= OffGrowth) break;
                int a = rec[OffStats], b = rec[OffStats + 1], c = rec[OffStats + 2], d = rec[OffStats + 3];
                if (a < 1 || a > 120 || b < 1 || b > 120 || c < 1 || c > 120 || d < 1 || d > 120)
                {
                    if (++bad > 3) break;
                    outp.Add(new Officer { Addr = addr, Idx = k, Blank = true });
                    continue;
                }
                bad = 0;
                string nm = TextCodec.Decode(rec, 0x00, 11) + TextCodec.Decode(rec, 0x0B, 11);
                var o = new Officer
                {
                    Addr = addr, Name = nm, Lead = a, Valor = b, Intel = c, Politics = d,
                    Growth = rec[OffGrowth], ForcePtr = U32(rec, OffForce), LocPtr = U32(rec, OffLocation),
                    Birth = U16(rec, OffBirth), Debut = U16(rec, OffDebut), Death = U16(rec, OffDeath),
                    State = U32(rec, OffState), ExtraFlag = U16(rec, OffExtra), AppearStatus = rec[OffAppear],
                    Service = U16(rec, OffService), Idx = k, IsDaimyo = U16(rec, OffDaimyo) != 0, Blank = nm.Length == 0,
                };
                // 四维成长经验：+0xF4 起 4 个 u16（统/武/智/政），= 成长×100 + 经验，正常 0..2000
                for (int s = 0; s < 4; s++) o.Exp[s] = Math.Min(2000, (int)U16(rec, OffGrowthExp + 2 * s));
                o.Force = ForceIdxOf(o.ForcePtr);
                o.TacticId = ReadTacticId(rec, tt);
                outp.Add(o);
            }
            foreach (var o in outp)
            {
                if (o.Blank) { o.Action = ""; continue; }
                o.CastlePtr = ResolvePtr(o.LocPtr);
                o.Castle = ResolveName(o.LocPtr);
                o.Action = ActionOf(o);
            }
            var yrs = outp.Where(x => x.Service != 0).Select(x => x.Service).ToList();
            CurrentYear = yrs.Count > 0 ? yrs.Max() : 0;
            return outp;
        }

        // ================= 所属城池 =================
        long Vtable(long addr) => UserPtr(addr) ? _pm.U32(addr) : 0;

        string NameOf(long namePtr)
        {
            if (!UserPtr(namePtr) || _pm.U32(namePtr) != (uint)(_base + NameVtRva)) return "";
            var raw = _pm.Read(namePtr + 4, 24);
            return raw == null ? "" : TextCodec.Decode(raw);
        }

        public string CastleName(long castlePtr)
        {
            if (castlePtr == 0) return "";
            if (_castleName.TryGetValue(castlePtr, out var nm)) return nm;
            nm = "";
            if (UserPtr(castlePtr))
            {
                var d = _pm.Read(castlePtr, 0x90);
                if (d != null && d.Length >= 0x90 && U32(d, 0) == (uint)(_base + CastleVtRva))
                    nm = NameOf(U32(d, 0x8C));
            }
            _castleName[castlePtr] = nm;
            return nm;
        }

        long UnitCastlePtr(long obj)
        {
            var d = UserPtr(obj) ? _pm.Read(obj, 0x120) : null;
            if (d == null || d.Length < 0x3C) return 0;
            long p = U32(d, 0x38);
            return CastleName(p).Length > 0 ? p : 0;
        }

        /// <summary>state5 命令节点 → 行军命令对象（+0x10/+0x14 里 vtable 是「移動」或「返回」的那个）；没有返回 0。</summary>
        long PartyOf(long node)
        {
            var d = UserPtr(node) ? _pm.Read(node, 0x18) : null;
            if (d == null || d.Length < 0x18) return 0;
            uint vt1 = (uint)(_base + MoveCmdVtRva), vt2 = (uint)(_base + ReturnCmdVtRva);
            foreach (int off in new[] { 0x10, 0x14 })
            {
                long p = U32(d, off);
                long vt = Vtable(p);
                if (vt == vt1 || vt == vt2) return p;
            }
            return 0;
        }

        /// <summary>
        /// state5（任務中）的命令列：先按行军命令对象的类认命令（和任务对象一样读 vtable 第 9 个虚函数的命令编号），
        /// 「返回」就是返回；「移動」再读目的地：+0x0C（目标表）→ +0x04（目标节点）→ +0x08 = 目标城，显示「去<城名>」。
        /// 旧做法错把目标表头的 +0x18 当目标城；表头里的 +0x18 不是目的地，读出来会是别的城或 0。
        /// 2026-12-21 实测 37 个「移動」全部解出，37 个目的地均属自己势力。
        /// </summary>
        string MarchAction(long node)
        {
            long party = PartyOf(node);
            if (party == 0) return "";
            string label = TaskLabel(Vtable(party));
            if (label != "移动") return label;
            var d = _pm.Read(party, 0x1C);
            if (d == null || d.Length < 0x1C) return label;
            long list = U32(d, PartyOffTargetList);
            long first = UserPtr(list) ? _pm.U32(list + 4) : 0;
            long dst = UserPtr(first) ? _pm.U32(first + TargetNodeOffCastle) : 0;
            string name = dst != 0 && dst != U32(d, PartyOffOrigin) ? CastleName(dst) : "";   // 读不到或 = 出发城：只写「移动」，不猜
            return name.Length > 0 ? "去" + name : label;
        }

        long MarchOriginPtr(long obj)
        {
            var d = UserPtr(obj) ? _pm.Read(obj, 0x200) : null;
            if (d == null) return 0;
            uint vt1 = (uint)(_base + MoveCmdVtRva), vt2 = (uint)(_base + ReturnCmdVtRva);
            foreach (int off in new[] { 0x10, 0x14 })
            {
                if (d.Length < off + 4) continue;
                long p = U32(d, off);
                long vt = Vtable(p);
                if (vt != vt1 && vt != vt2) continue;
                var cd = _pm.Read(p, 0x1C);
                if (cd != null && cd.Length >= 0x1C)
                {
                    long cp = U32(cd, 0x18);
                    if (CastleName(cp).Length > 0) return cp;
                }
            }
            return 0;
        }

        long ResolvePtr(long ptr)
        {
            if (ptr == 0) return 0;
            try
            {
                long vt = Vtable(ptr);
                if (vt == _base + CastleVtRva) return CastleName(ptr).Length > 0 ? ptr : 0;
                if (vt == _base + UnitVtRva) return UnitCastlePtr(ptr);
                return MarchOriginPtr(ptr);
            }
            catch { return 0; }
        }

        string ResolveName(long ptr)
        {
            long p = ResolvePtr(ptr);
            return p == 0 ? "" : CastleName(p);
        }

        // ================= 当前行为（命令列） =================
        static readonly Dictionary<long, string> TaskVtLabel = new Dictionary<long, string>
        {
            [0xB04130] = "筑城", [0xB041C0] = "侦察", [0xB04248] = "工作", [0xB042C8] = "朝廷",
            [0xB04350] = "更改", [0xB043E0] = "巡察", [0xB04468] = "改修", [0xB044F8] = "扩张",
            [0xB04588] = "建设", [0xB04618] = "怀柔", [0xB04698] = "密谈", [0xB04720] = "修缮",
            [0xB47188] = "营造", [0xB47298] = "修复",
        };
        static readonly string[] CommandLabels =
        {
            "营造", "修复", "交易", "侦察", "巡察", "举用", "返回", "移动", "建设", "修缮",
            "怀柔", "工作", "扩张", "更改", "筑城", "改修", "密谈", "朝廷", "军粮", "继续",
            "街町", "资金", "募款", "解体", "撤退", "迎击", "出征",
        };

        long? ReadCommandId(long vtable)
        {
            long fn = _pm.U32(vtable + 9 * 4);
            var code = fn != 0 ? _pm.Read(fn, 8) : null;
            if (code == null || code.Length < 3) return null;
            if (code[0] == 0xB8 && code.Length >= 6 && code[5] == 0xC3) return BitConverter.ToUInt32(code, 1);
            if ((code[0] == 0x31 || code[0] == 0x33) && code[1] == 0xC0 && code[2] == 0xC3) return 0;
            return null;
        }

        string TaskLabel(long vtable)
        {
            if (_taskLabel.TryGetValue(vtable, out var l)) return l;
            string label = "";
            var cid = ReadCommandId(vtable);
            if (cid.HasValue)
            {
                if (cid.Value >= 0 && cid.Value < CommandLabels.Length) label = CommandLabels[cid.Value];
                else
                {
                    long ptr = _pm.U32(_base + CommandLabelRva + cid.Value * 4);
                    var raw = ptr != 0 ? _pm.Read(ptr, 80) : null;
                    if (raw != null) label = TextCodec.Decode(raw);
                }
            }
            if (label.Length == 0 && TaskVtLabel.TryGetValue(vtable - _base, out var t)) label = t;
            _taskLabel[vtable] = label;
            return label;
        }

        string ActionOf(Officer o)
        {
            long task = _pm.U32(o.Addr + OffTask);
            if (task != 0)
            {
                long vt = _pm.U32(task);
                var label = vt != 0 ? TaskLabel(vt) : "";
                if (label.Length > 0) return label;
            }
            if (o.State == 5) return MarchAction(o.LocPtr);
            if (o.State == 4 && o.LocPtr != 0)
            {
                var d = _pm.Read(o.LocPtr, 0x120);
                if (d != null && d.Length >= 8)
                    foreach (int off in new[] { 0x11C, 0x7C, 0x04 })
                    {
                        if (d.Length < off + 4) continue;
                        long ptr = U32(d, off);
                        if (ptr == 0) continue;
                        var name = CastleName(ptr);
                        if (name.Length > 0) return "去" + name;
                    }
            }
            return "";
        }

        // ================= 势力 =================
        public string ForceName(int idx)
        {
            long t = ForceTable();
            if (t == 0) return "";
            var rec = _pm.Read(t + (long)idx * ForceStep, 0x24);
            return ForceNameOfRecord(rec);
        }

        string ForceNameOfRecord(byte[] rec)
        {
            if (rec == null || rec.Length < 0x24) return "";
            long p = U32(rec, 0x20);
            if (p == 0) return "";
            var d = _pm.Read(p + 4, 0x20);
            return d == null ? "" : TextCodec.Decode(d);
        }

        public PlayerForce FindPlayerForce()
        {
            long t = ForceTable();
            if (t == 0) return null;
            for (int idx = 0; idx < ForceCount; idx++)
            {
                var rec = _pm.Read(t + (long)idx * ForceStep, 0x24);
                if (rec == null || rec.Length < 0x24) break;
                if (U32(rec, 0x1C) != 0) return new PlayerForce { Idx = idx, Name = ForceNameOfRecord(rec) };
            }
            return null;
        }

        // ================= 城池 =================
        /// <summary>城下区块：城池记录 d（地址 rec）里的 10 格区画，只留存在的格（有边界点）。</summary>
        List<District> Districts(byte[] d, long rec, List<string> fac)
        {
            var outp = new List<District>();
            uint vt = (uint)(_base + DistrictVtRva);
            var masks = new Dictionary<int, int>();
            for (int k = 0; k < DistrictSlots; k++)
            {
                int o = DistrictOff + k * DistrictStep;
                if (d.Length < o + DistrictStep || U32(d, o) != vt || U32(d, o + 4) != (uint)rec || U16(d, o + 0x136) == 0) continue;
                string Name(int id, int none) => id == none || fac == null || id >= fac.Count ? "" : fac[id];
                var x = new District
                {
                    Slot = k,
                    Facility = Name(d[o + 0x1A], 0xFF), Building = Name(d[o + 0x1B], 0xFF), Resource = Name(U16(d, o + 0x13A), 0xFFFF),
                    FacId = d[o + 0x1A] == 0xFF ? -1 : d[o + 0x1A], ResId = U16(d, o + 0x13A) == 0xFFFF ? -1 : U16(d, o + 0x13A), ResHidden = U16(d, o + 0x13A) != 0xFFFF && U32(d, o + 0x144) == 0,
                    Cells = U16(d, o + 0x132),
                };
                uint bits = U32(d, o + 0x148);
                for (int t = 0; t < 3; t++) { x.Apt[t] = (int)(bits >> (5 * t) & 31); x.Inc[t] = (int)(bits >> (15 + 5 * t) & 31); }
                for (int t = 0; t < 3; t++)
                {
                    int cap = U16(d, o + 0x124 + t * 2);
                    if (cap != 0) { x.Kind = t; x.Cap = cap; break; }
                }
                int c0 = CellOff + U16(d, o + 0x130) * CellStep;
                if (x.Kind >= 0 && c0 + x.Cells * CellStep <= DistrictOff)
                    for (int t = 0; t < x.Cells; t++) x.Cur += d[c0 + t * CellStep + 8];
                masks[k] = U16(d, o + 0x134);
                int npt = Math.Min((int)U16(d, o + 0x136), (0x124 - 0x24) / 8);
                for (int t = 0; t < npt; t++) x.Poly.Add(((int)U32(d, o + 0x24 + t * 8), (int)U32(d, o + 0x28 + t * 8)));
                outp.Add(x);
            }
            foreach (var x in outp)
                for (int j = 0; j < DistrictSlots; j++)
                    if ((masks[x.Slot] >> j & 1) != 0 && masks.ContainsKey(j)) x.Links.Add(j);
            return outp;
        }

        /// <summary>
        /// 「城郭」表（本城平丸…市、鍛造場…水源、鐵、海產…）全部名字：签名扫描定位表头（连续 ≥50 条、步长 0x11C），往后读到 vtable 不同为止。
        /// 注意城池 +0xBC 的城郭设施（御殿、唐門…）是另一个类，不在这张表里。
        /// </summary>
        List<string> FacilityNames()
        {
            uint vt = (uint)(_base + FacilityVtRva);
            if (_facTable < 0) _facTable = Timed("区块设施", () => FindTable(FacilityVtRva, 50, FacilityStep));
            if (_facTable == 0) return null;
            long head = _facTable;
            var names = new List<string>();
            for (int n = 0; n < FacilityMax; n++)
            {
                var r = _pm.Read(head + (long)n * FacilityStep, 0x40);
                if (r == null || r.Length < 0x40 || U32(r, 0) != vt) break;
                names.Add(TextCodec.Decode(r, 4, 56));
            }
            return names;
        }

        /// <summary>
        /// 「城郭」表全部条目的数值（字段名照修改器「设施信息」：+0xF8 必要设施指针、+0xFC 耐久、+0xFE 费用、+0x106 要求特产、
        /// +0x2E / +0x57 两行效果说明（各 0x29 字节，游戏建设画面的说明原文）、
        /// +0x108..0x10A 本区画石高 / 商业 / 兵舍适性增量、+0x10E..0x110 邻接区画适性增量、+0x111 创造性增量 s8、+0x115 档次、+0x11A 区块类型位、+0x11B 条件位）。
        /// </summary>
        List<RawFacility> FacilityTable()
        {
            var outp = new List<RawFacility>();
            uint vt = (uint)(_base + FacilityVtRva);
            if (FacilityNames() == null) return outp;   // 顺便定位表头
            long head = _facTable;
            for (int n = 0; n < FacilityMax; n++)
            {
                var r = _pm.Read(head + (long)n * FacilityStep, FacilityStep);
                if (r == null || r.Length < FacilityStep || U32(r, 0) != vt) break;
                long pre = U32(r, 0xF8);
                outp.Add(new RawFacility
                {
                    Id = n, Name = TextCodec.Decode(r, 4, 56),
                    Pre = pre == 0 || pre < head || (pre - head) % FacilityStep != 0 ? -1 : (int)((pre - head) / FacilityStep),
                    Resource = U16(r, 0x106) == 0xFFFF ? -1 : U16(r, 0x106),
                    Cost = U16(r, 0xFE), Creat = (sbyte)r[0x111], Tier = r[0x115], Mask = r[0x11A], Cond = r[0x11B],
                    Self = new[] { (int)r[0x108], r[0x109], r[0x10A] }, Adj = new[] { (int)r[0x10E], r[0x10F], r[0x110] },
                    Desc = (TextCodec.Decode(r, 0x2E, 0x29) + "\n" + TextCodec.Decode(r, 0x57, 0x29)).Trim('\n'),
                });
            }
            return outp;
        }

        public List<Castle> Castles()
        {
            var outp = new List<Castle>();
            long table = CastleTable();
            if (table == 0) return outp;
            uint vt = (uint)(_base + CastleVtRva), nameVt = (uint)(_base + NameVtRva);
            long mgr = _pm.U32(Rel(PolicyMgrAbs));

            // 政策定义：(序号, e11, e12, e45)
            var policies = new List<(int pi, int e11, int e12, int e45)>();
            if (mgr != 0)
            {
                long beg = _pm.U32(mgr + 0x1B8), end = _pm.U32(mgr + 0x1BC);
                if (beg != 0 && end != 0 && end > beg && end - beg <= 0x2000)
                    for (int pi = 0; pi < (end - beg) / 4; pi++)
                    {
                        long p = _pm.U32(beg + pi * 4);
                        if (p == 0) continue;
                        var d = _pm.Read(p, 0x154);
                        if (d == null || d.Length < 0x154) continue;
                        policies.Add((pi, (sbyte)d[0x111 + 11], (sbyte)d[0x111 + 12], (sbyte)d[0x111 + 45]));
                    }
            }
            var mainObjs = new HashSet<long>();
            if (mgr != 0)
            {
                long tbl = _pm.U32(mgr + 0xF8);
                if (tbl != 0) for (int i = 0; i < 7; i++) mainObjs.Add(_pm.U32(tbl + i * 4));
            }
            long g1 = _pm.U32(Rel(GDivNumAbs)); if (g1 == 0) g1 = 1;
            long g2 = _pm.U32(Rel(GDivDenAbs)); if (g2 == 0) g2 = 6;
            long standk = _pm.U32(Rel(GStandAbs)); if (standk == 0) standk = 4;
            var polCache = new Dictionary<long, (int, int, int)>();
            var facNames = FacilityNames();   // 区块的设施 / 特产序号查这里

            for (int i = 0; i < CastleCount; i++)
            {
                long rec = table + (long)i * CastleStep;
                var d = _pm.Read(rec, CastleStep);
                if (d == null || d.Length < 0x100 || U32(d, 0) != vt) break;
                try
                {
                    long p = U32(d, 0x8C);
                    if (p == 0 || _pm.U32(p) != nameVt) continue;
                    var nmRaw = _pm.Read(p + 4, 24);
                    string nm = nmRaw == null ? "" : TextCodec.Decode(nmRaw);
                    long pop = U32(d, 0xA4);
                    if (nm.Length == 0 || pop <= 0) continue;
                    int commercial = U16(d, 0xA8), koku = U16(d, 0xAA), barrack = U16(d, 0xAC);
                    int cmax = U16(d, 0xAE), kmax = U16(d, 0xB0), bmax = U16(d, 0xB2);
                    int loyalty = (sbyte)d[0xBA];
                    int soldiers = U16(d, 0x18);

                    int f8 = 0, f9 = 0;
                    var detail = new List<(string, int, int)>();
                    for (int j = 0; j < 7; j++)
                    {
                        long fp = U32(d, 0xBC + j * 4);
                        if (fp == 0) continue;
                        var fd = _pm.Read(fp, 0xE0);
                        if (fd == null || fd.Length < 0xE0) continue;
                        string fnm = TextCodec.Decode(fd, 4, 56);
                        int v8 = BitConverter.ToInt16(fd, 0xDC), v9 = BitConverter.ToInt16(fd, 0xDE);
                        f8 += v8; f9 += v9;
                        if (v8 != 0 || v9 != 0) detail.Add((fnm, v8, v9));
                    }

                    long forcePtr = U32(d, 0x14);
                    int fid = forcePtr != 0 ? ForceIdxOf(forcePtr) : 0;
                    if (!polCache.TryGetValue(forcePtr, out var sums))
                    {
                        int s11 = 0, s12 = 0, s45 = 0;
                        long eff = forcePtr != 0 ? _pm.U32(forcePtr + 0x20) : 0;
                        if (eff != 0)
                            foreach (var (pi, e11, e12, e45) in policies)
                            {
                                long bits = _pm.U32(eff + 0x34 + (pi / 32) * 4);
                                if (((bits >> (pi % 32)) & 1) != 0) { s11 += e11; s12 += e12; s45 += e45; }
                            }
                        sums = (s11, s12, s45);
                        polCache[forcePtr] = sums;
                    }
                    var (p11, p12, p45) = sums;
                    long node = _pm.U32(rec + 0x94);
                    long obj = node != 0 ? _pm.U32(node + 4) : 0;
                    bool isMain = mainObjs.Contains(obj);
                    int pStand = isMain ? p12 : p45;
                    long levyBase = FloorDiv(FloorDiv(pop * g1, g2) * loyalty, 100);
                    long standingBase = FloorDiv(standk * barrack, 2);
                    long maxLevy = FloorDiv(levyBase * (f8 + 10 * (p11 + 10)), 100);
                    long maxStanding = FloorDiv(standingBase * (100 + f9 + 10 * pStand), 100);
                    outp.Add(new Castle
                    {
                        Id = i.ToString(), Idx = i, Addr = rec, Name = nm, Kind = isMain ? "本城" : "分城",
                        IsMain = isMain, Force = fid, Population = pop, CurrentSoldiers = soldiers, Loyalty = loyalty,
                        Commercial = commercial, Koku = koku, Barrack = barrack, CommercialMax = cmax, KokuMax = kmax, BarrackMax = bmax,
                        MaxLevy = maxLevy, MaxStanding = maxStanding, LevyBase = levyBase, StandingBase = standingBase,
                        F8 = f8, F9 = f9, P11 = p11, P12 = p12, P45 = p45, PolicyModStand = pStand, FacilityDetail = detail,
                        Districts = Districts(d, rec, facNames),
                    });
                }
                catch { }
            }
            return outp;
        }

        // ================= 国人众 =================
        string ReadName(long addr)
        {
            var raw = _pm.Read(addr, 32);
            return raw == null ? "" : TextCodec.Decode(raw);
        }

        static string Norm(string n) => n.Replace("頭領", "").Replace("眾", "").Trim();

        int TableScore(long kbase, long officerTable)
        {
            if (kbase <= 0 || officerTable == 0) return 0;
            int ok = 0;
            for (int gid = 0; gid < KCount; gid++)
            {
                var name = ReadName(kbase + (long)gid * KStep + KOffName);
                if (name.Length == 0) continue;
                long p = _pm.U32(kbase + (long)(gid + 1) * KStep + KOffHead);
                if (p == 0) continue;
                long delta = p + 4 - officerTable;
                if (delta < 0 || delta % Step != 0) continue;
                long idx = delta / Step;
                if (idx < 0 || idx >= 4000) continue;
                var rec = _pm.Read(officerTable + idx * Step, Step);
                if (rec == null) continue;
                string hn = TextCodec.Decode(rec, 0, 11) + TextCodec.Decode(rec, 0x0B, 11);
                if (hn.Length > 0 && Norm(hn) == Norm(name)) ok++;
            }
            return ok;
        }

        long KokujinTable()
        {
            if (_kokujinTable >= 0) return _kokujinTable;
            long ot = OfficerTable(), ft = ForceTable();
            return _kokujinTable = Timed("国人众", () => LocateKokujin(ot, ft));
        }

        long LocateKokujin(long ot, long ft)
        {
            int bestScore = 0; long bestBase = 0;
            foreach (var hit in Hits(Dword(KokujinAnchor)).Concat(_pm.Scan(TextCodec.Encode(KokujinAnchor))))
            {
                long kb = hit - KOffName;
                if (kb <= 0 || ReadName(kb + KOffName) != KokujinAnchor) continue;
                int score = TableScore(kb, ot);
                if (score > bestScore) { bestScore = score; bestBase = kb; }
                if (score >= 30) return kb;
            }
            if (ft != 0)
            {
                long kb = ft + KForceToTable;
                if (TableScore(kb, ot) >= 20) return kb;
            }
            return bestScore >= 20 ? bestBase : 0;
        }

        public Dictionary<int, string> KokujinHeads()
        {
            var outp = new Dictionary<int, string>();
            long table = KokujinTable(), ot = OfficerTable();
            if (table == 0 || ot == 0) return outp;
            for (int gid = 0; gid < KCount; gid++)
            {
                long p = _pm.U32(table + (long)(gid + 1) * KStep + KOffHead);
                if (p == 0) continue;
                long delta = p + 4 - ot;
                if (delta < 0 || delta % Step != 0) continue;
                long idx = delta / Step;
                if (idx < 0 || idx >= 4000) continue;
                var name = ReadName(table + (long)gid * KStep + KOffName);
                if (name.Length > 0) outp[(int)idx] = name;
            }
            return outp;
        }
    }
}
