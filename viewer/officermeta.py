# -*- coding: utf-8 -*-
# Officer meta table (from Van editor dump): 身分/生卒年/军团长等, by index.
# 登场年不在这里：运行时直接读武将记录 +0xC0（见 memread/officers.py）。

import json
import os
import sys

if sys.stdout is not None:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

from resources import res

_PATH = res("officer_meta.json")

_rows = None


def _load():
    global _rows
    if _rows is not None:
        return _rows
    _rows = []
    if os.path.exists(_PATH):
        try:
            with open(_PATH, encoding="utf-8") as f:
                _rows = json.load(f)
        except Exception:
            _rows = []
    return _rows


def get(idx):
    r = _load()
    if 0 <= idx < len(r):
        return r[idx]
    return None


def field(idx, key, default=0):
    x = get(idx)
    return x.get(key, default) if x else default


def leader(idx):
    return field(idx, "leader", "")


def all_rows():
    return _load()


# ---------- 登场年（UI 展示用）----------
# 当前游戏年：优先用「刷新时从游戏内存推导」的值（memread.Game.current_year，
# 取所有非零仕官年的最大值）。游戏里没有可靠的年月字段，这是实测最接近的推算。
# 只有在拿不到内存值时，才退回这个保底常量。
CURRENT_YEAR = 1539


def set_current_year(year):
    """刷新时用内存推导出的年份覆盖保底值。"""
    global CURRENT_YEAR
    try:
        y = int(year)
    except (TypeError, ValueError):
        return
    if 1000 < y < 2200:          # 明显离谱的值不用
        CURRENT_YEAR = y


def debut_sort_key(v):
    """登场列排序键：「是」按当前年参与排序。"""
    s = str(v)
    if not s or s in ("—", "未启用"):
        return -1
    if s == "是":
        return CURRENT_YEAR
    m = "".join(ch for ch in s if ch.isdigit())
    return int(m) if m else -1


# ---------- 按顺序对齐（处理动态武将造成的错位）----------
_WINDOW = 80          # 向前找多少个 meta 行


def _stats(o):
    return (o["lead"], o["valor"], o["intel"], o["politics"])


def _mstats(m):
    return (m["lead"], m["valor"], m["intel"], m["politics"])


def align(offs):
    """把内存武将表对齐到 meta 表。

    返回 {addr: meta_row}；动态武将不出现在结果里。
    """
    rows = _load()
    if not rows or not offs:
        return {}
    ordered = sorted(offs, key=lambda o: o.get("addr", 0))
    out = {}
    j = 0
    n = len(rows)
    for o in ordered:
        st = _stats(o)
        hit = -1
        for k in range(j, min(j + _WINDOW, n)):
            if _mstats(rows[k]) == st:
                hit = k
                break
        if hit >= 0:
            out[o["addr"]] = rows[hit]
            j = hit + 1
    return out


def row_field(row, key, default=0):
    return row.get(key, default) if row else default


def debut_sort_key_row(s):
    """登场列排序键（字符串 -> 数值）。"""
    s = str(s)
    if not s or s in ("—", "未启用"):
        return -1
    if s == "是":
        return CURRENT_YEAR
    m = "".join(ch for ch in s if ch.isdigit())
    return int(m) if m else -1
