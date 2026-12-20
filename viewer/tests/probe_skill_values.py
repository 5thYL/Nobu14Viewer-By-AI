# -*- coding: utf-8 -*-
"""核对：游戏内存里的专长条目是否存了 wiki 上的効果数值。

专长表基址同样会漂移，这里用「连续几条名字对得上」来定位。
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

STEP, COUNT = 0xF4, 200
ANCHORS = ["疾行", "電光石火", "神速", "衝鋒"]     # 开头连续 4 条的名字

g = Game()
pm = g._pm


def cstr(addr, n=40):
    raw = pm.read(addr, n)
    return raw.split(b"\0")[0].decode("cp950", "ignore") if raw else ""


def find_table():
    """用锚点名字定位专长表基址。"""
    pat = ANCHORS[0].encode("cp950")
    hits = pm.find_pattern(pat)
    for h in hits:
        base = h - 0x08
        if all(cstr(base + i * STEP + 0x08) == nm
               for i, nm in enumerate(ANCHORS)):
            return base
    return None


BASE = find_table()
print("专长表基址 = %s" % (hex(BASE) if BASE else "未找到"))
if not BASE:
    g.close()
    raise SystemExit(1)

wiki = json.load(open(os.path.join(_REPO, r"docs\reference\atwiki_skills.json"),
                      encoding="utf-8"))
byname = {w["name"]: w for w in wiki}
ours = json.load(open(os.path.join(_REPO, r"viewer\data\skill_effects.json"),
                      encoding="utf-8"))

TOK = re.compile(r"([^\s↑↓]+)([↑↓])(-?\d+)?")


def wvals(w):
    return [int(m.group(3)) for m in TOK.finditer(w or "") if m.group(3)]


print("\n%-4s %-8s %-8s %-20s %s" % ("idx", "名字", "wiki", "wiki効果", "内存 +0xAE..+0xCE"))
shown = 0
for i, row in enumerate(ours):
    w = byname.get(row.get("name_jp") or "")
    if not w or shown >= 16:
        continue
    e = pm.read(BASE + i * STEP, STEP)
    f = struct.unpack_from("<16H", e, 0xAE)
    print("%-4d %-8s %-8s %-20s %s" % (
        i, row["name"][:8], w["name"],
        w["effect"][:20].replace("\n", "/"), f))
    shown += 1
g.close()
