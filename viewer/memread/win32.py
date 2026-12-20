# -*- coding: utf-8 -*-
"""Win32 API 声明（只读内存用到的部分）。

集中在这里，避免每个模块各写一份 ctypes 声明导致参数类型不一致。
所有函数都显式声明 argtypes/restype——不声明在 64 位 Python 下传
指针参数会溢出（OverflowError: int too long to convert）。
"""

import ctypes
import ctypes.wintypes as wt

k32 = ctypes.WinDLL("kernel32", use_last_error=True)

# ---- 进程 / 内存 ----
k32.OpenProcess.restype = wt.HANDLE
k32.OpenProcess.argtypes = [wt.DWORD, wt.BOOL, wt.DWORD]

k32.ReadProcessMemory.argtypes = [wt.HANDLE, ctypes.c_void_p, ctypes.c_void_p,
                                  ctypes.c_size_t,
                                  ctypes.POINTER(ctypes.c_size_t)]
k32.ReadProcessMemory.restype = wt.BOOL

k32.CloseHandle.argtypes = [wt.HANDLE]
k32.CloseHandle.restype = wt.BOOL

# ---- 模块枚举 ----
k32.CreateToolhelp32Snapshot.restype = wt.HANDLE
k32.CreateToolhelp32Snapshot.argtypes = [wt.DWORD, wt.DWORD]
k32.Module32First.argtypes = [wt.HANDLE, ctypes.c_void_p]
k32.Module32Next.argtypes = [wt.HANDLE, ctypes.c_void_p]


class MBI(ctypes.Structure):
    """MEMORY_BASIC_INFORMATION（32 位进程用 32 位版本即可）。"""
    _fields_ = [
        ("BaseAddress", ctypes.c_void_p),
        ("AllocationBase", ctypes.c_void_p),
        ("AllocationProtect", wt.DWORD),
        ("RegionSize", ctypes.c_size_t),
        ("State", wt.DWORD),
        ("Protect", wt.DWORD),
        ("Type", wt.DWORD),
    ]


k32.VirtualQueryEx.argtypes = [wt.HANDLE, ctypes.c_void_p,
                               ctypes.POINTER(MBI), ctypes.c_size_t]
k32.VirtualQueryEx.restype = ctypes.c_size_t


class MODULEENTRY32(ctypes.Structure):
    """MODULEENTRY32W 的 ANSI 版（进程名是 ASCII，够用）。"""
    _fields_ = [
        ("dwSize", wt.DWORD),
        ("th32ModuleID", wt.DWORD),
        ("th32ProcessID", wt.DWORD),
        ("GlblcntUsage", wt.DWORD),
        ("ProccntUsage", wt.DWORD),
        ("modBaseAddr", ctypes.POINTER(ctypes.c_byte)),
        ("modBaseSize", wt.DWORD),
        ("hModule", wt.HMODULE),
        ("szModule", ctypes.c_char * 256),
        ("szExePath", ctypes.c_char * 260),
    ]


# ---- 常量 ----
# 只申请读权限（与 WPF 版 LiveGame 一致）：拿不到写权限，也就不可能误写游戏内存。
PROCESS_VM_READ = 0x0010
PROCESS_QUERY_INFORMATION = 0x0400
PROCESS_READ_ONLY = PROCESS_VM_READ | PROCESS_QUERY_INFORMATION
MEM_COMMIT = 0x1000
TH32CS_SNAPMODULE = 0x00000008
TH32CS_SNAPMODULE32 = 0x00000010
CREATE_NO_WINDOW = 0x08000000
MAX_USER_ADDR = 0x7FFFFFFF      # 32 位进程用户空间上限

GAME_EXE = "NOBU14PK.exe"
