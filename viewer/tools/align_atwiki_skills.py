# -*- coding: utf-8 -*-
"""验证：我们的专长表按 (分类, 序号) 能否与 atwiki 的特性表顺序一一对应。"""
import json
import re
import sys
from collections import defaultdict
import os
_REPO = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))  # 仓库根

sys.stdout.reconfigure(encoding="utf-8", errors="replace")

OURS = os.path.join(_REPO, r"viewer\data\skill_effects.json")
WIKI = os.path.join(_REPO, r"docs\reference\atwiki_skills.json")

ours = json.load(open(OURS, encoding="utf-8"))
wiki = json.load(open(WIKI, encoding="utf-8"))

CAT2SYS = {0: "統率", 1: "武勇", 2: "知略", 3: "政治", 4: "内政",
           5: "合戦", 6: "役職", 7: "官位"}

by_sys = defaultdict(list)
for w in wiki:
    by_sys[w["system"]].append(w)
for k in by_sys:
    by_sys[k].sort(key=lambda x: x["no"])

by_cat = defaultdict(list)
for o in ours:
    by_cat[o["cat"]].append(o)
for k in by_cat:
    by_cat[k].sort(key=lambda x: x["id"])

print("分类对齐情况：")
pairs = []
for cat, sysname in CAT2SYS.items():
    a = by_cat.get(cat, [])
    b = by_sys.get(sysname, [])
    print("  0x%02X %-4s 我们 %3d 条 / wiki %3d 条" % (cat, sysname, len(a), len(b)))
    for i in range(min(len(a), len(b))):
        pairs.append((a[i], b[i]))

print("\n共可对齐 %d 对" % len(pairs))

# 用「amount/10 是否等于主要效果值」验证
TOK = re.compile(r"([^\s↑↓]+)([↑↓])(-?\d+)?")


def vals(s):
    return [int(m.group(3)) for m in TOK.finditer(s or "") if m.group(3)]

hit = miss = 0
bad = []
for o, w in pairs:
    vs = vals(w["effect"])
    amt = o.get("amount") or 0
    if amt and vs:
        if amt / 10 in [abs(v) for v in vs] or amt in [abs(v) for v in vs]:
            hit += 1
        else:
            miss += 1
            if len(bad) < 8:
                bad.append((o["name"], amt, w["name"], w["effect"]))
    else:
        miss += 1
print("数值吻合 %d，不吻合 %d" % (hit, miss))
for b in bad:
    print("   %-8s amount=%-3s ↔ %-8s %s" % b)

print("\n前 12 对样例：")
for o, w in pairs[:12]:
    print("  %-8s(%-3s) ↔ %-8s %-4s %s  率%s" % (
        o["name"], o.get("amount"), w["name"], w["rank"], w["effect"][:26], w["rate"]))
