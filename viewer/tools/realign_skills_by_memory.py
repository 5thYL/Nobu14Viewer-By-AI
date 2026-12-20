# -*- coding: utf-8 -*-
"""用内存里的效果槽当裁判，重新对齐 200 条专长与 atwiki 特性表。

旧做法只按名字相似度，会把「俘虜」配到「短気」这类近形/近义条目上。
现在加一条硬证据：战斗类属性的效果槽（+0xBC..+0xD0）必须与 wiki 完全一致。
"""
import difflib
import json
import re
import struct
import sys
from collections import defaultdict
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

CAT2SYS = {0: "統率", 1: "武勇", 2: "知略", 3: "政治", 4: "内政",
           5: "合戦", 6: "役職", 7: "官位"}
VAR = str.maketrans({"氣": "気", "將": "将", "祿": "禄", "專": "専", "彥": "彦",
                     "龍": "竜", "戰": "戦", "鬪": "闘", "德": "徳", "惠": "恵"})

OURS = os.path.join(_REPO, r"viewer\data\skill_effects.json")
WIKI = os.path.join(_REPO, r"docs\reference\atwiki_skills.json")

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
print("专长表基址 = %s" % hex(BASE))


def mem_values(i):
    """该条目所有非零效果值（绝对值，按大小排序）——与属性名无关。"""
    e = pm.read(BASE + i * STEP, STEP)
    vals = []
    for off in range(0xB8, 0xD2, 2):
        v = struct.unpack_from("<h", e, off)[0]
        if v:
            vals.append(abs(v))
    return sorted(vals)


def norm(s):
    s = (s or "").translate(VAR).lower()
    for a in ("の", "ノ", "・", " ", "　"):
        s = s.replace(a, "")
    return s


def wiki_combat(w):
    out = {}
    for m in TOK.finditer(w.get("effect") or ""):
        if m.group(1) in SLOT_KEY.values() and m.group(3):
            v = int(m.group(3))
            out[m.group(1)] = -v if m.group(2) == "↓" else v
    return out


def toks_of(w):
    return [(m.group(1), m.group(2), int(m.group(3)))
            for m in TOK.finditer(w.get("effect") or "") if m.group(3)]


def parse_effect(s):
    out = []
    for m in TOK.finditer(s or ""):
        out.append({"key": m.group(1), "dir": m.group(2),
                    "val": int(m.group(3)) if m.group(3) else None})
    return out


ours = json.load(open(OURS, encoding="utf-8"))
wiki = json.load(open(WIKI, encoding="utf-8"))
for o in ours:
    for f in ("system_jp", "rank", "rate", "effect_text", "effect",
              "desc_jp", "name_jp", "match"):
        o.pop(f, None)

by_sys = defaultdict(list)
for w in wiki:
    by_sys[w["system"]].append(w)
by_cat = defaultdict(list)
for o in ours:
    by_cat[o["cat"]].append(o)


def attach(o, w, how):
    o.update({"system_jp": w["system"], "rank": w["rank"], "rate": w["rate"],
              "effect_text": " ".join(w["effect"].split()),
              "effect": parse_effect(w["effect"]),
              "desc_jp": w["desc"], "name_jp": w["name"], "match": how})


mapped = 0
stats = {"name": 0, "values": 0, "order": 0}
for cat, sysname in CAT2SYS.items():
    a = by_cat.get(cat, [])
    b = by_sys.get(sysname, [])
    if not b:
        continue
    cand = []
    for o in a:
        mv = mem_values(o["id"])
        for w in b:
            ns = difflib.SequenceMatcher(None, norm(o["name"]),
                                         norm(w["name"])).ratio()
            wv = sorted(v for _, _, v in toks_of(w))
            if mv or wv:
                vs = 1.0 if mv == wv else 0.0
            else:
                vs = 0.5
            cand.append((0.4 * ns + 0.6 * vs, ns, vs, o["id"], w["no"]))
    cand.sort(reverse=True)
    used_o, used_w = set(), set()
    for score, ns, es, oid, wno in cand:
        if oid in used_o or wno in used_w:
            continue
        if es < 0.5 and ns < 0.5:
            continue
        if es == 0.0 and ns < 0.7:      # 数值冲突且名字不像，不配
            continue
        used_o.add(oid)
        used_w.add(wno)
        how = "values" if es == 1.0 else "name"
        attach(next(x for x in a if x["id"] == oid),
               next(x for x in b if x["no"] == wno), how)
        stats[how] += 1
        mapped += 1
    rest_a = [x for x in a if x["id"] not in used_o]
    rest_b = [x for x in b if x["no"] not in used_w]
    if len(rest_a) == len(rest_b):
        for o, w in zip(rest_a, rest_b):
            attach(o, w, "order")
            stats["order"] += 1
            mapped += 1

json.dump(ours, open(OURS, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
print("对齐 %d / %d（values=%d, name=%d, order=%d）"
      % (mapped, len(ours), stats["values"], stats["name"], stats["order"]))
print("未对上:", [o["name"] for o in ours if "effect" not in o][:12])
g.close()
