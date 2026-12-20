# -*- coding: utf-8 -*-
"""重排战法/专长的效果文案，提升可读性（并统一为简体）。

旧：敌军 速度 −50%・2.0 秒；敌军 防御力 −50%・2.0 秒
新：敌军速度 -50%（2 秒）、敌军防御力 -50%（2 秒）
"""
import json
import sys
import os
_REPO = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))  # 仓库根

sys.stdout.reconfigure(encoding="utf-8", errors="replace")

W = os.path.join(_REPO, r"viewer\data")

TYPE = {
    0: "速度", 1: "速度", 2: "混战攻击", 3: "混战攻击", 4: "射击攻击",
    5: "射击攻击", 6: "防御力", 7: "防御力", 11: "无敌", 12: "引诱",
    13: "限制行动", 14: "突击", 15: "齐射", 19: "三段射击",
    21: "混乱时混战攻击", 22: "混乱强化", 23: "消除妨害",
}
DOWN = {1, 3, 5, 7}
TARGET = {0: "", 1: "友军", 2: "敌军"}


def secs(ms):
    s = ms / 1000.0
    return ("%g" % s) + " 秒"


def fmt_slot(s):
    t, dur, flag, val = s["type"], s["duration"], s["flag"], s["value"]
    who = TARGET.get(flag, "")
    name = TYPE.get(t)
    if name:
        if val:
            sign = "-" if t in DOWN else "+"
            txt = "%s%s %s%d%%" % (who, name, sign, val)
        else:
            txt = who + name
    else:
        txt = "特殊效果(%d)" % t
        if val:
            txt += " 值%d" % val
    if dur:
        txt += "（%s）" % secs(dur)
    return txt


path = W + r"\tactic_effects.json"
rows = json.load(open(path, encoding="utf-8"))
changed = 0
for r in rows:
    raw = r.get("raw") or []
    if raw:
        new = "、".join(fmt_slot(s) for s in raw)
        if new != "、".join(r.get("effects") or []):
            r["effects"] = [new] if new else []
            changed += 1
    else:
        if r.get("effects"):
            r["effects"] = ["常时型（无持续时间）"]
            changed += 1
json.dump(rows, open(path, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
print("战法文案重排 %d 条" % changed)

for r in rows:
    if r["name"] in ("军神", "雷神", "铁壁", "三段射击"):
        print("  %-8s %s" % (r["name"], "；".join(r.get("effects") or [])))
