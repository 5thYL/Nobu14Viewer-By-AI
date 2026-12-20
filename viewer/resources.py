# -*- coding: utf-8 -*-
"""资源路径解析：兼容源码运行与 PyInstaller 单文件打包。

数据文件统一放在 data/ 目录下：
    data/game_data.json     专长表 + 成长类型表
    data/value_map.json     条件值 -> 文本
    data/koei_chars.json    KOEI 自定义字符映射
    data/officer_meta.json  武将静态元数据（身分/生卒年/战法兜底；登场年读内存）

打包后 PyInstaller 把 data/ 解到 sys._MEIPASS/data，
源码运行时用本项目根目录下的 data/。
"""

import os
import sys

DATA_DIR = "data"


def base_dir():
    """项目根（打包后是解包临时目录）。"""
    meipass = getattr(sys, "_MEIPASS", None)
    if meipass:
        return meipass
    return os.path.dirname(os.path.abspath(__file__))


def res(name):
    """拼出 data/ 下资源文件的绝对路径。"""
    return os.path.join(base_dir(), DATA_DIR, name)


def out_path(name):
    """与程序同目录的可写文件路径（用户数据用，不能放临时目录）。"""
    if getattr(sys, "frozen", False):
        d = os.path.dirname(os.path.abspath(sys.executable))
    else:
        d = base_dir()
    return os.path.join(d, name)
