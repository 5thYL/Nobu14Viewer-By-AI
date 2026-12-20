# -*- coding: utf-8 -*-
"""战法描述查询。

数据来自 data/tactics.json：
    {"tactics": {"<简体战法名>": {"trad": "繁体名", "desc": "描述"}}}

键用的是 officer_meta.json 里的写法（简体，与修改器一致），
所以这里可以直接按名查，不需要运行时做简繁转换。
"""

import json
import os

from resources import res

_PATH = res("tactics.json")
_table = None


def _load():
    global _table
    if _table is not None:
        return _table
    _table = {}
    if os.path.exists(_PATH):
        try:
            with open(_PATH, encoding="utf-8") as f:
                d = json.load(f)
            _table = d.get("tactics", {})
        except Exception:
            _table = {}
    return _table


def desc(name, default=""):
    """战法名 -> 描述。查不到返回 default。"""
    if not name:
        return default
    v = _load().get(name)
    if not v:
        return default
    return v.get("desc", default)


def trad(name, default=""):
    """战法名 -> 游戏内繁体写法（查不到就原样返回）。"""
    if not name:
        return default
    v = _load().get(name)
    if not v:
        return name
    return v.get("trad", name)


def all_tactics():
    return dict(_load())
