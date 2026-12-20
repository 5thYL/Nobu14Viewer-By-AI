# -*- coding: utf-8 -*-
"""解析 atwiki 的「武将特性」页面，导出结构化 JSON。"""
import json
import os
import re
import sys
_REPO = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))  # 仓库根

sys.stdout.reconfigure(encoding="utf-8", errors="replace")

SRC = os.path.join(os.path.expanduser("~"), "Desktop", "武将特性 - 信長の野望・創造PK 攻略wiki - "
       "atwiki（アットウィキ）.htm")
OUT = os.path.join(_REPO, r"docs\reference\atwiki_skills.json")

t = open(SRC, "rb").read().decode("utf-8")
rows = re.findall(r"<tr[^>]*>(.*?)</tr>", t, re.S)


def cells(r):
    out = []
    for c in re.findall(r"<t[dh][^>]*>(.*?)</t[dh]>", r, re.S):
        c = re.sub(r"<br\s*/?>", "\n", c)
        c = re.sub(r"<[^>]+>", "", c)
        c = (c.replace("&nbsp;", " ").replace("&amp;", "&")
             .replace("&lt;", "<").replace("&gt;", ">"))
        out.append(re.sub(r"[ \t]+", " ", c).strip())
    return out


data = []
section = ""
for r in rows:
    c = cells(r)
    if not c:
        continue
    # 表格标题行（合并单元格）
    if len(c) == 1 and c[0] and not c[0].isdigit():
        section = c[0][:30]
        continue
    if len(c) < 6:
        continue
    if c[0] == "番":
        continue
    if not c[0].isdigit():
        continue
    data.append({
        "no": int(c[0]),
        "name": c[1],
        "system": c[2],
        "rank": c[3],
        "desc": c[4],
        "effect": c[5],
        "rate": c[6] if len(c) > 6 else "",
        "kana": c[7] if len(c) > 7 else "",
        "section": section,
    })

print("解析出 %d 条特性" % len(data))
from collections import Counter
print("系統分布:", dict(Counter(d["system"] for d in data)))
print("格付分布:", dict(Counter(d["rank"] for d in data)))

# 効果 分词
TOK = re.compile(r"([^\s↑↓]+)([↑↓])(-?\d+)?")


def parse_effect(s):
    out = []
    for m in TOK.finditer(s or ""):
        out.append({"key": m.group(1), "dir": m.group(2),
                    "val": int(m.group(3)) if m.group(3) else None})
    return out


withval = sum(1 for d in data if parse_effect(d["effect"]))
print("効果 能拆出数值的 %d 条" % withval)

print("\n样例：")
for d in data[:4] + data[40:42]:
    print("  %3d %-8s %-4s %-2s 効果=%s 率=%s" % (
        d["no"], d["name"], d["system"], d["rank"], d["effect"][:40], d["rate"]))
    print("       %s" % d["desc"][:52])

json.dump(data, open(OUT, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
print("\n已写 %s" % OUT)
