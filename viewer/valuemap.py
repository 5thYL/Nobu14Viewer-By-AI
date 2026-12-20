# -*- coding: utf-8 -*-
"""条件值渲染：0-21 无性别后缀，22-43 追加「女」。"""

import json
import os
import sys

if sys.stdout is not None:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

from resources import res

_MAP_PATH = res("value_map.json")

_cache = None


def load_value_map():
    global _cache
    if _cache is not None:
        return _cache
    if not os.path.exists(_MAP_PATH):
        _cache = {}
        return _cache
    with open(_MAP_PATH, encoding="utf-8") as f:
        raw = json.load(f)
    _cache = {int(k): v for k, v in raw.items() if not k.startswith("_")}
    return _cache


def condition_of(value):
    """条件值 -> 完整文本。

    0-21   属性门槛（男性 / 无性别要求）
    22-43  同样的属性门槛，额外要求「女」
    0xFF   无该专长
    """
    if value == 0xFF:
        return "—"
    m = load_value_map()
    text = m.get(value)
    if text is None:
        return f"条件#{value}"
    if value >= 22:
        return text + "　女"
    return text


if __name__ == "__main__":
    m = load_value_map()
    print(f"{len(m)} 条映射")
    for v in sorted(m):
        print(f"  {v:2d}: {condition_of(v)}")
