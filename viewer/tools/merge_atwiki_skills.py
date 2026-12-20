# -*- coding: utf-8 -*-
"""把 atwiki 的特性数据并进 data/skill_effects.json。

两版译名不同（疾行/疾走、衝鋒/突貫、氣勢/気合），所以：
  1. 先把日文/繁体的异体字归一
  2. 同「系統」组内按名字相似度做 1:1 分配
  3. 剩下没配上的，组内按顺序补齐（两表条目数相同时很可靠）
"""
import difflib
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

# 繁体/日文异体字归一
VAR = str.maketrans({
    "氣": "気", "將": "将", "祿": "禄", "專": "専", "彥": "彦", "龍": "竜",
    "戰": "戦", "鬪": "闘", "鬭": "闘", "德": "徳", "惠": "恵", "藤": "藤",
    "邊": "辺", "廣": "広", "藏": "蔵", "臟": "臓", "醫": "医", "學": "学",
})

TOK = re.compile(r"([^\s↑↓]+)([↑↓])(-?\d+)?")


def norm(s):
    s = (s or "").translate(VAR).lower()
    for a in ("の", "ノ", "・", " ", "　"):
        s = s.replace(a, "")
    return s


def parse_effect(s):
    out = []
    for m in TOK.finditer(s or ""):
        out.append({"key": m.group(1), "dir": m.group(2),
                    "val": int(m.group(3)) if m.group(3) else None})
    return out


# 先清掉上一次并进去的字段
WIKI_FIELDS = ("system_jp", "rank", "rate", "effect_text", "effect",
               "desc_jp", "name_jp")
for o in ours:
    for f in WIKI_FIELDS:
        o.pop(f, None)

by_sys = defaultdict(list)
for w in wiki:
    by_sys[w["system"]].append(w)

by_cat = defaultdict(list)
for o in ours:
    by_cat[o["cat"]].append(o)


def attach(o, w, how):
    o["system_jp"] = w["system"]
    o["rank"] = w["rank"]
    o["rate"] = w["rate"]
    o["effect_text"] = " ".join(w["effect"].split())
    o["effect"] = parse_effect(w["effect"])
    o["desc_jp"] = w["desc"]
    o["name_jp"] = w["name"]
    o["match"] = how


mapped = 0
for cat, sysname in CAT2SYS.items():
    a = by_cat.get(cat, [])
    b = by_sys.get(sysname, [])
    if not b:
        continue
    cand = []
    for o in a:
        for w in b:
            r = difflib.SequenceMatcher(None, norm(o["name"]),
                                        norm(w["name"])).ratio()
            cand.append((r, o["id"], w["no"]))
    cand.sort(reverse=True)
    used_o, used_w = set(), set()
    for r, oid, wno in cand:
        if oid in used_o or wno in used_w or r < 0.5:
            continue
        used_o.add(oid)
        used_w.add(wno)
        attach(next(x for x in a if x["id"] == oid),
               next(x for x in b if x["no"] == wno), "name")
        mapped += 1
    # 兜底：两表条数相同时，剩下的按顺序配
    rest_a = [x for x in a if x["id"] not in used_o]
    rest_b = [x for x in b if x["no"] not in used_w]
    if len(rest_a) == len(rest_b):
        for o, w in zip(rest_a, rest_b):
            attach(o, w, "order")
            mapped += 1

json.dump(ours, open(OURS, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
unmatched = [o["name"] for o in ours if "effect" not in o]
print("对齐 %d / %d 条，未对上 %d 条" % (mapped, len(ours), len(unmatched)))
print("未对上：", unmatched[:14])

print("\n你之前提到的两个：")
for nm in ("軍神", "風林火山"):
    o = next((x for x in ours if x["name"] == nm), None)
    if o and o.get("effect_text"):
        print("  %-6s 系统=%s 格付=%s 効果=%s 発動率=%s%%" % (
            nm, o["system_jp"], o["rank"], o["effect_text"], o["rate"]))
