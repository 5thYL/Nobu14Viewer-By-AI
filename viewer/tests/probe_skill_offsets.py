# -*- coding: utf-8 -*-
"""看特定专长条目的全部非零字段，找出「労力/民忠/整備」这些值存在哪。"""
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
ours = json.load(open(os.path.join(_REPO, r"viewer\data\skill_effects.json"),
                      encoding="utf-8"))
want = {"能吏": [2], "宰相": [3], "民心掌握": [5], "土木名人": [200],
        "沾潤": [12], "幹練": [1]}

for row in ours:
    exp = want.get(row["name"])
    if not exp:
        continue
    e = pm.read(BASE + row["id"] * STEP, STEP)
    print("\n=== %s (id %d) 期望值 %s ===" % (row["name"], row["id"], exp))
    hits = []
    for off in range(0x08, STEP - 2, 2):
        v = struct.unpack_from("<h", e, off)[0]
        u = struct.unpack_from("<H", e, off)[0]
        if v and abs(v) in exp:
            hits.append("+0x%02X=%d" % (off, v))
    print("  命中:", ", ".join(hits) if hits else "（无）")
    # 0xB0..0xF4 全列
    print("  0xB0..:", [struct.unpack_from("<h", e, o)[0] for o in range(0xB0, STEP - 1, 2)])
g.close()
