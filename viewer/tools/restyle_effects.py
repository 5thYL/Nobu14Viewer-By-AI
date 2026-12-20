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

# 效果类型名：0-7 和 11 有游戏内说明文字佐证；其余按日文 atwiki「戦法」页的效果说明表
# （w.atwiki.jp/nobu14pk/pages/79.html）逐条对照槽位解出，见 docs/10-战法与专长效果.md。
TYPE = {
    0: "速度", 1: "速度", 2: "混战攻击", 3: "混战攻击", 4: "射击攻击",
    5: "射击攻击", 6: "防御力", 7: "防御力",
    8: "命令不可", 9: "强制前进", 10: "强制后退", 11: "无敌",
    12: "目标重置", 13: "引向自己", 14: "突击状态", 15: "齐射状态",
    16: "攻击无效", 19: "反突击混乱", 20: "反齐射混乱",
    21: "混战致混乱", 22: "射击致混乱", 23: "清除妨害效果", 24: "清除强化效果",
    25: "射程", 26: "混乱恢复", 27: "攻击友军", 28: "无视雨天", 29: "破坏栅栏",
    30: "越队射击",
}
DOWN = {1, 3, 5, 7}
PCT = {0, 1, 2, 3, 4, 5, 6, 7, 25}   # 数值是增减百分比
RATE = {21, 22}                       # 数值是致混乱概率
TARGET = {0: "", 1: "友军", 2: "敌军"}


def secs(ms):
    s = ms / 1000.0
    return ("%g" % s) + " 秒"


def fmt_slot(s):
    t, dur, flag, val = s["type"], s["duration"], s["flag"], s["value"]
    who = TARGET.get(flag, "")
    name = TYPE.get(t)
    if name:
        if val and t in PCT:
            sign = "-" if t in DOWN else "+"
            txt = "%s%s %s%d%%" % (who, name, sign, val)
        elif val and t in RATE:
            txt = "%s%s %d%%" % (who, name, val)
        elif val:
            txt = "%s%s 值%d" % (who, name, val)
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
    if r["name"] in ("军神", "倾奇者", "谋神", "三段射击", "八咫乌", "挑釁", "突击"):
        print("  %-8s %s" % (r["name"], "；".join(r.get("effects") or [])))
