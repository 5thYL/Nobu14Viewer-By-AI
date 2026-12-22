using System;
using System.Text;
using Nobu14Viewer.Infra;

namespace Nobu14Viewer.Data
{
    /// <summary>一个进程的只读内存视图（只申请 VM_READ + QUERY_INFORMATION 权限，从不写）。</summary>
    sealed class ProcessMemory : IDisposable
    {
        public readonly int Pid;
        IntPtr _h;
        long? _base;

        public ProcessMemory(int pid)
        {
            Pid = pid;
            _h = Native.OpenProcess(Native.PROCESS_VM_READ | Native.PROCESS_QUERY_INFORMATION, false, pid);
            if (_h == IntPtr.Zero) throw new InvalidOperationException("无法打开游戏进程（权限不足时请用管理员身份运行本程序）");
        }

        public void Dispose()
        {
            if (_h != IntPtr.Zero) { Native.CloseHandle(_h); _h = IntPtr.Zero; }
        }

        /// <summary>读一段；读不全就当没读到（null），调用方不用再查长度。</summary>
        public byte[] Read(long addr, int size)
        {
            if (_h == IntPtr.Zero || !Ptr(addr) || size <= 0) return null;
            var buf = new byte[size];
            return Native.ReadProcessMemory(_h, new IntPtr(addr), buf, new IntPtr(size), out var got) && got.ToInt64() == size ? buf : null;
        }
        public Rec Rec(long addr, int size) => new Rec(addr, Read(addr, size), 0, size);
        public uint U32(long addr) { var d = Read(addr, 4); return d == null ? 0 : BitConverter.ToUInt32(d, 0); }
        public static bool Ptr(long v) => v >= 0x10000 && v < 0x7FFF0000;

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
    }

    /// <summary>一条记录：整块内存里的一段。没读到 = Ok 为 false，各字段读出来是 0 / 空。</summary>
    readonly struct Rec
    {
        public readonly long Addr;
        readonly byte[] _d; readonly int _at, _len;
        public Rec(long addr, byte[] d, int at, int len) { Addr = addr; _d = d; _at = at; _len = len; }
        public bool Ok => _d != null;
        bool Has(int off, int n) => _d != null && off >= 0 && off + n <= _len;
        public uint U32(int off) => Has(off, 4) ? BitConverter.ToUInt32(_d, _at + off) : 0;
        public int I32(int off) => (int)U32(off);
        public int U16(int off) => Has(off, 2) ? BitConverter.ToUInt16(_d, _at + off) : 0;
        public int I16(int off) => (short)U16(off);
        public int U8(int off) => Has(off, 1) ? _d[_at + off] : 0;
        public int I8(int off) => (sbyte)U8(off);
        /// <summary>Big5 文字，到 0 为止，最多 len 字节。</summary>
        public string Text(int off, int len) => Has(off, 1) ? TextCodec.Decode(_d, _at + off, Math.Min(len, _len - off)) : "";
        /// <summary>说明类文字：「dummy」是游戏里的占位，当空。</summary>
        public string Note(int off, int len) { var t = Text(off, len).Trim(); return t == "dummy" ? "" : t; }
    }

    /// <summary>一张表：连续存放、每条同样大小。整张一次读进来，之后取字段不再碰游戏内存。</summary>
    sealed class GameTable
    {
        public readonly long Head; public readonly int Count, Stride;
        readonly byte[] _d;
        public GameTable(long head, int count, int stride, byte[] d) { Head = head; Count = count; Stride = stride; _d = d; }
        public Rec this[int i] => i >= 0 && i < Count ? new Rec(Head + (long)i * Stride, _d, i * Stride, Stride) : default;
        /// <summary>指针指着第几条；不在这张表里 = -1。</summary>
        public int IndexOf(long ptr)
        {
            long off = ptr - Head;
            return off >= 0 && off < (long)Count * Stride && off % Stride == 0 ? (int)(off / Stride) : -1;
        }
    }
}
