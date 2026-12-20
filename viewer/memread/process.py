# -*- coding: utf-8 -*-
"""进程附着与内存读取。

设计要点（都是踩过坑之后的结论，改之前请先看 docs/03-采集原理.md）：

1. **不要硬编码游戏基址。** 游戏每次启动基址都可能不同（见过 0x2c0000、
   0x430000 等）。必须用 CreateToolhelp32Snapshot 枚举模块拿 modBaseAddr。

2. **只读。** 全程只用 ReadProcessMemory / VirtualQueryEx，绝不写游戏内存，
   也不给游戏或修改器挂调试器（DebugActiveProcess + int3 会让修改器卡死）。

3. **区域要过滤。** VirtualQueryEx 枚举出的区域里有大量 PAGE_NOACCESS 和
   Guard 页，直接读会失败或极慢。只取 State == MEM_COMMIT 的区域。
"""

import ctypes
import struct
import subprocess

from .win32 import (k32, MBI, MODULEENTRY32, PROCESS_READ_ONLY, MEM_COMMIT,
                    TH32CS_SNAPMODULE, TH32CS_SNAPMODULE32, CREATE_NO_WINDOW,
                    MAX_USER_ADDR, GAME_EXE)


def find_game_pid(exe=GAME_EXE):
    """按镜像名找游戏进程 PID；找不到返回 None。"""
    try:
        out = subprocess.check_output(
            ["tasklist", "/FI", f"IMAGENAME eq {exe}", "/FO", "CSV", "/NH"],
            creationflags=CREATE_NO_WINDOW).decode("mbcs", "replace")
        for line in out.splitlines():
            parts = [p.strip('"') for p in line.split('","')]
            if parts and parts[0].lower().startswith(exe.split(".")[0].lower()):
                return int(parts[1])
    except Exception:
        pass
    return None


class ProcessMemory:
    """一个进程的只读内存视图。

    用法：
        pm = ProcessMemory(pid)
        data = pm.read(addr, size)
        pm.close()
    """

    def __init__(self, pid):
        self.pid = pid
        self.h = k32.OpenProcess(PROCESS_READ_ONLY, False, pid)
        if not self.h:
            raise RuntimeError("无法打开游戏进程（试试以管理员运行）")

    def close(self):
        if self.h:
            k32.CloseHandle(self.h)
            self.h = None

    # ---------- 读 ----------
    def read(self, addr, size):
        """读一段内存；失败返回 None。"""
        if not self.h or not addr:
            return None
        buf = ctypes.create_string_buffer(size)
        got = ctypes.c_size_t()
        if k32.ReadProcessMemory(self.h, ctypes.c_void_p(addr), buf, size,
                                 ctypes.byref(got)):
            return buf.raw[:got.value]
        return None

    def u32(self, addr, off=0):
        d = self.read(addr + off, 4)
        return struct.unpack("<I", d)[0] if d and len(d) == 4 else 0

    def u16(self, addr, off=0):
        d = self.read(addr + off, 2)
        return struct.unpack("<H", d)[0] if d and len(d) == 2 else 0

    # ---------- 枚举 ----------
    def regions(self):
        """枚举已提交的内存区域 [(base, size), ...]，按地址升序。"""
        out = []
        addr = 0
        while addr < MAX_USER_ADDR:
            mbi = MBI()
            if k32.VirtualQueryEx(self.h, ctypes.c_void_p(addr),
                                  ctypes.byref(mbi), ctypes.sizeof(mbi)) == 0:
                break
            base = mbi.BaseAddress or 0
            if mbi.State == MEM_COMMIT and mbi.RegionSize > 0:
                out.append((base, mbi.RegionSize))
            nxt = base + mbi.RegionSize
            if nxt <= addr:      # 防止死循环
                break
            addr = nxt
        return out

    def module_base(self, exe=GAME_EXE):
        """枚举模块，返回 exe 的加载基址（0 表示没找到）。"""
        snap = k32.CreateToolhelp32Snapshot(
            TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, self.pid)
        if snap == -1:
            return 0
        base = 0
        try:
            me = MODULEENTRY32()
            me.dwSize = ctypes.sizeof(MODULEENTRY32)
            if k32.Module32First(snap, ctypes.byref(me)):
                while True:
                    if me.szModule.decode("mbcs", "replace").lower() == \
                            exe.lower():
                        base = ctypes.cast(me.modBaseAddr,
                                           ctypes.c_void_p).value
                        break
                    if not k32.Module32Next(snap, ctypes.byref(me)):
                        break
        finally:
            k32.CloseHandle(snap)
        return base

    def find_pattern(self, pattern, min_run=1, stride=None, limit=None):
        """在所有已提交区域里找字节模式。

        min_run/stride 用于「连续多次出现」的签名扫描（势力表定位就靠它）：
            find_pattern(sig, min_run=3, stride=0x118)
        表示从匹配点开始，每隔 stride 字节都还是同一个 pattern。

        返回所有命中地址列表（limit 可限制收集数量）。
        """
        hits = []
        for base, size in self.regions():
            if size < 0x1000:
                continue
            data = self.read(base, size)
            if not data:
                continue
            i = data.find(pattern)
            while i >= 0:
                if stride:
                    run = 0
                    p = i
                    while p + len(pattern) <= len(data) and \
                            data[p:p + len(pattern)] == pattern:
                        run += 1
                        p += stride
                    if run < min_run:
                        i = data.find(pattern, i + 1)
                        continue
                hits.append(base + i)
                if limit and len(hits) >= limit:
                    return hits
                i = data.find(pattern, i + 1)
        return hits
