# -*- coding: utf-8 -*-
"""用内存里的说明文字给效果类型定名，输出可读表格。"""
import json
import sys
from collections import Counter, defaultdict
import os
_REPO = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))  # 仓库根

sys.stdout.reconfigure(encoding="utf-8", errors="replace")

rows = json.load(open(os.path.join(_REPO, r"viewer\data\tactic_effects.json"),
                     encoding="utf-8"))

KW = ["速度", "射擊", "攻擊", "守備", "亂戰", "混亂", "士氣", "兵力",
      "強化", "弱化", "引誘", "封鎖", "狀態", "傷害", "無效"]

by_type = defaultdict(list)
for r in rows:
    for s in r["slots"]:
        by_type[s["type"]].append((r["name"], r["desc"], s))

print("=== 各类型：出现次数 / flag 分布 / 取值 / 说明关键词 ===")
for t in sorted(by_type):
    ex = by_type[t]
    flags = Counter(s["flag"] for _, _, s in ex)
    vals = sorted({s["value"] for _, _, s in ex})
    kws = Counter()
    for _, d, _ in ex:
        for k in KW:
            if k in d:
                kws[k] += 1
    print("\n类型 %2d  %2d 条  flag=%s  值=%s" % (t, len(ex), dict(flags), vals[:9]))
    if kws:
        print("  关键词 %s" % dict(kws.most_common(4)))
    for nm, d, s in ex[:3]:
        print("    %-8s 时%-5d 标%d 值%-4d %s" % (nm, s["duration"], s["flag"], s["value"], d))

print("\n\n=== 完整战法表 ===")
for r in rows:
    sl = " | ".join("%d/%d/%d" % (s["type"], s["value"], s["duration"]) for s in r["slots"])
    print("%3d %-8s %-28s %s" % (r["id"], r["name"], r["desc"][:26], sl))
