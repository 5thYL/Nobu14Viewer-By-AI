# -*- coding: utf-8 -*-
"""给 skill_effects.json 里有「合战触发效果」的专长写上 tactic 字段（= tactic_effects.json 的 id）。

游戏里一批合战专长在战法表（步长 0x94）里有同名条目（日文 atwiki「戦法」页叫「特性系」），
专长发动时就放出那条的效果槽。专长表、战法表里都没有互相引用的字段（2026-12-20 只读扫描过：
两个方向的 u8/u16/u32 id、条目指针都没有），游戏是在代码里按条目对应的，所以这里按名字固化。
对照来源：内存里两张表的名字逐字相同；唯一例外是专长「才貌雙全」= 战法「才貌兼備」（日文都是花実兼備）。
只收效果槽非空的那些（衝鋒/猛攻/馬術… 这类同名条目是没有槽位的常時占位，不算触发效果）。
"""
import json
import os
import sys

sys.stdout.reconfigure(encoding="utf-8", errors="replace")
_REPO = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))
D = os.path.join(_REPO, "viewer", "data")

# 专长 id -> 战法 id
PAIRS = {32: 38, 34: 40, 36: 42, 42: 43, 48: 45, 49: 46, 60: 48, 81: 51, 84: 53, 85: 54, 86: 55,
         87: 56, 88: 57, 69: 58, 70: 59, 73: 60, 83: 61, 56: 65, 100: 98, 105: 99, 108: 100, 109: 101}

tac = {t["id"]: t for t in json.load(open(os.path.join(D, "tactic_effects.json"), encoding="utf-8"))}
path = os.path.join(D, "skill_effects.json")
skills = json.load(open(path, encoding="utf-8"))
n = 0
for s in skills:
    t = PAIRS.get(s["id"])
    if t is None:
        s.pop("tactic", None)
        continue
    assert tac[t]["raw"], (s["id"], t)
    s["tactic"] = t
    n += 1
    print("%3d %-6s -> %3d %-6s %s" % (s["id"], s["name"], t, tac[t]["name"], "".join(tac[t]["effects"])))
json.dump(skills, open(path, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
print("写入 %d 条" % n)
