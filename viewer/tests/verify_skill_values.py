# -*- coding: utf-8 -*-
"""最终核对：wiki 上的每个数值，能不能在游戏专长条目的对应位置找到。

分三档：
    A 完全一致（属性名 + 方向 + 数值都对上）
    B 数值全在，但属性名还没解码（内政类属性存在 +0xB8）
    C 对不上
"""
import json
import re
import struct
import sys
import os
_REPO = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))  # 仓库根

sys.stdout.reconfigure(encoding="utf-8", errors="replace")
sys.path.insert(0, os.path.join(_REPO, r"viewer"))

from memread import Game

STEP = 0xF4
ANCHORS = ["疾行", "電光石火", "神速", "衝鋒"]
TOK = re.compile(r"([^\s↑↓]+)([↑↓])(-?\d+)?")

SLOT_KEY = {0xBC: "発攻", 0xBE: "発守", 0xC0: "常攻", 0xC2: "常守",
            0xC4: "移動", 0xC6: "形態", 0xC8: "包囲", 0xCA: "設営",
            0xCC: "挟撃", 0xCE: "行動不能", 0xD0: "混乱"}

g = Game()
pm = g._pm


def cstr(addr, n=40):
    raw = pm.read(addr, n)
    return raw.split(b"\0")[0].decode("cp950", "ignore") if raw else ""


def find_table():
    pat = ANCHORS[0].encode("cp950")
    for h in pm.find_pattern(pat):
        base = h - 0x08
        if all(cstr(base + i * STEP + 0x08) == nm
               for i, nm in enumerate(ANCHORS)):
            return base
    return None


BASE = find_table()
wiki = {w["name"]: w for w in json.load(
    open(os.path.join(_REPO, r"docs\reference\atwiki_skills.json"), encoding="utf-8"))}
ours = json.load(open(os.path.join(_REPO, r"viewer\data\skill_effects.json"),
                      encoding="utf-8"))


def toks(w):
    return [(m.group(1), m.group(2), int(m.group(3)))
            for m in TOK.finditer(w or "") if m.group(3)]


A = B = C = 0
cmiss = []
for row in ours:
    w = wiki.get(row.get("name_jp") or "")
    if not w:
        continue
    ts = toks(w["effect"])
    if not ts:
        continue
    e = pm.read(BASE + row["id"] * STEP, STEP)
    exact = set()
    for off, key in SLOT_KEY.items():
        v = struct.unpack_from("<h", e, off)[0]
        if v:
            exact.add((key, "↓" if v < 0 else "↑", abs(v)))
    allvals = {abs(struct.unpack_from("<h", e, o)[0])
               for o in range(0xB8, 0xD2, 2)
               if struct.unpack_from("<h", e, o)[0]}
    exp = set(ts)
    if exact == exp:
        A += 1
    elif all(v in allvals for _, _, v in exp):
        B += 1
    else:
        C += 1
        if len(cmiss) < 5:
            cmiss.append((row["name"], w["name"], sorted(exp), sorted(allvals)))

total = A + B + C
print("核对 %d 条（wiki 有数值、且已对齐的）" % total)
print("  A 属性+数值完全一致 : %d  (%.0f%%)" % (A, A * 100.0 / total))
print("  B 数值对得上、属性未解码 : %d" % B)
print("  C 对不上 : %d" % C)
for nm, wn, exp, got in cmiss:
    print("    %-8s(%s) wiki=%s 内存=%s" % (nm, wn, exp, got))
g.close()
