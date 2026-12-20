# -*- coding: utf-8 -*-
"""用正确的说明文字，给专长的「分类」定名，并导出专长效果静态表。"""
import json
import struct
import sys
from collections import Counter, defaultdict
import os
_REPO = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))  # 仓库根

sys.stdout.reconfigure(encoding="utf-8", errors="replace")
sys.path.insert(0, os.path.join(_REPO, r"viewer"))

from memread import Game

BASE, STEP, COUNT = 0x10F50D18 - 0x08, 0xF4, 200
gd = json.load(open(os.path.join(_REPO, r"viewer\data\game_data.json"),
                    encoding="utf-8"))
skills = gd["skills"]


def cstr(b):
    b = b.split(b"\0")[0]
    for enc in ("cp950", "big5"):
        try:
            t = b.decode(enc)
            if t:
                return t.strip()
        except Exception:
            continue
    return ""


g = Game()
pm = g._pm
rows = []
for i in range(COUNT):
    e = pm.read(BASE + i * STEP, STEP)
    if not e or len(e) < STEP:
        break
    cat, packed = struct.unpack_from("<2H", e, 0xAC)
    nm = cstr(e[0x08:0x18])
    rows.append({
        "id": i,
        "name": nm or (skills[i]["name"] if i < len(skills) else ""),
        "desc": skills[i]["desc"] if i < len(skills) else "",
        "cat": cat >> 8,
        "catidx": cat & 0xFF,
        "amount": packed & 0xFF,
        "level": packed >> 8,
    })
g.close()

KW = ["速度", "攻擊", "守備", "移動", "射擊", "突擊", "混亂", "士氣", "兵力",
      "政治", "統率", "智略", "武勇", "建設", "外交", "收入", "治安", "勞力"]
by_cat = defaultdict(list)
for r in rows:
    by_cat[r["cat"]].append(r)

print("=== 分类 -> 说明关键词 ===")
for c in sorted(by_cat):
    rs = by_cat[c]
    kws = Counter()
    for r in rs:
        for k in KW:
            if k in r["desc"]:
                kws[k] += 1
    print("\n分类 0x%02X（%d 条）  关键词 %s" % (c, len(rs), dict(kws.most_common(5))))
    for r in rs[:5]:
        print("    %-8s 量%-3d 级%d  %s" % (r["name"], r["amount"], r["level"], r["desc"][:34]))

with open(os.path.join(_REPO, r"viewer\data\skill_effects.json"), "w",
          encoding="utf-8") as f:
    json.dump(rows, f, ensure_ascii=False, indent=1)
print("\n已写 data/skill_effects.json（%d 条）" % len(rows))
