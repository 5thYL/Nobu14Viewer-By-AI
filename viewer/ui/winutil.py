# -*- coding: utf-8 -*-
"""Windows 深色标题栏工具。"""

import ctypes
import ctypes.wintypes as wt


def enable_dark_titlebar(hwnd):
    """把标题栏切成深色。

    Win10 1809+ 用属性 20，Win11 用 38；两个都试，谁成功用谁。
    另外设置标题栏文字为浅色（属性 36），避免深底下仍是黑字。
    """
    if not hwnd:
        return False
    try:
        dwm = ctypes.windll.dwmapi
        dwm.DwmSetWindowAttribute.argtypes = [
            ctypes.c_void_p, ctypes.c_uint, ctypes.c_void_p, ctypes.c_uint]
        dwm.DwmSetWindowAttribute.restype = ctypes.c_long

        ok = False
        for attr in (20, 38):
            val = ctypes.c_int(1)
            hr = dwm.DwmSetWindowAttribute(
                ctypes.c_void_p(hwnd), attr, ctypes.byref(val), 4)
            if hr == 0:
                ok = True

        # 标题栏文字/边框颜色（Win11 22000+），失败也不影响
        try:
            for attr, color in ((36, 0x00D6D3CC), (35, 0x001E1E24)):
                c = ctypes.c_uint(color)
                dwm.DwmSetWindowAttribute(
                    ctypes.c_void_p(hwnd), attr, ctypes.byref(c), 4)
        except Exception:
            pass
        return ok
    except Exception:
        return False

def numkey(s):
    """排序用：纯数字按数值，其它按原样（数字排前面）。

    也接受属性单元格的基准写法「82(+¹³)」：按括号前的基准值 82 排
    （括号里只是成长标记，不能把整串当非数字）。
    """
    s = str(s).strip()
    head = s.split("(", 1)[0].strip()
    return (0, int(head)) if head.lstrip("-").isdigit() else (1, 0)
