# -*- coding: utf-8 -*-
"""统计：单效果专长的值是否都落在 +0xB8，多效果的第二个值在哪。"""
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


single_hit = single_miss = 0
multi_hit = multi_miss = 0
miss_examples = []
where = {}

for row in ours:
    w = wiki.get(row.get("name_jp") or "")
    if not w:
        continue
    ts = toks(w["effect"])
    if not ts:
        continue
    e = pm.read(BASE + row["id"] * STEP, STEP)
    b8 = struct.unpack_from("<h", e, 0xB8)[0]
    if len(ts) == 1:
        key, d, v = ts[0]
        if abs(b8) == v:
            single_hit += 1
        else:
            single_miss += 1
            if len(miss_examples) < 8:
                miss_examples.append((row["name"], key, v, b8))
    else:
        vals = [abs(struct.unpack_from("<h", e, o)[0])
                for o in range(0xB8, 0xD2, 2)]
        need = [v for _, _, v in ts]
        if all(v in vals for v in need):
            multi_hit += 1
        else:
            multi_miss += 1

print("单效果专长：+0xB8 命中 %d，未命中 %d" % (single_hit, single_miss))
for nm, k, v, b8 in miss_examples:
    print("   %-8s %s%d  但 +0xB8=%d" % (nm, k, v, b8))
print("多效果专长：全部值都能在 +0xB8..+0xD0 找到 %d，缺 %d" % (multi_hit, multi_miss))
g.close()
