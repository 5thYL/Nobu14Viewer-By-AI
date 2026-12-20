# -*- coding: utf-8 -*-
"""KOEI 自定义字符解码。

游戏把自造字（雫/籾/峠/簗/鑓/垪/梶/榊/畠/樋/樫/条/坂/宍/誾）放在
Big5 的 A2/A3 符号区，直接按 cp950 解码会得到 ├ ┼ │ 这类制表符。

映射表存在 data/koei_chars.json 的 "chars" 字段：
    {"a263": "雫", "a265": "籾", ...}   键是 4 位十六进制 Big5 码

解码顺序：先查映射表 → 再试 cp950 → big5 → big5hkscs → 都失败就跳过。
"""

import json
import os

try:
    from resources import res
except ImportError:      # pragma: no cover
    from ..resources import res

_MAP_PATH = None
_table = None


def _map_path():
    global _MAP_PATH
    if _MAP_PATH is None:
        _MAP_PATH = res("koei_chars.json")
    return _MAP_PATH


def _load():
    global _table
    if _table is not None:
        return _table
    _table = {}
    path = _map_path()
    if os.path.exists(path):
        try:
            with open(path, encoding="utf-8") as f:
                d = json.load(f)
            for k, v in d.get("chars", {}).items():
                _table[bytes([int(k[0:2], 16), int(k[2:4], 16)])] = v
        except Exception:
            pass
    return _table


def decode(raw):
    """解码游戏 Big5 字节串（含 KOEI 自定义字符）。"""
    if not raw:
        return ""
    table = _load()
    out = []
    i = 0
    n = len(raw)
    while i < n:
        b0 = raw[i]
        if b0 == 0:
            break
        if 0x81 <= b0 <= 0xFE and i + 1 < n:
            pair = raw[i:i + 2]
            if pair in table:
                out.append(table[pair])
                i += 2
                continue
            for enc in ("cp950", "big5", "big5hkscs"):
                try:
                    out.append(pair.decode(enc))
                    i += 2
                    break
                except Exception:
                    continue
            else:
                i += 2
                out.append("")
        else:
            i += 1
    return "".join(out)
