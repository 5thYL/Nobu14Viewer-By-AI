# -*- coding: utf-8 -*-
"""把游戏内存里的战法效果参数，固化成可读的静态表 data/tactic_effects.json。

效果类型含义的来源（用游戏内说明文字反证，不是猜的）：
    0/1  速度 ↑/↓    ← 神速「強化速度」、三河魂「雖然速度下降…」
    2/3  攻擊 ↑/↓    ← 叫阵「稍微加強攻擊」、今孔明「弱化敵方攻擊」
    4/5  射擊 ↑/↓    ← 连环射击「強化射擊」、今孔明
    6/7  守備 ↑/↓    ← 鼓舞「強化守備」、雷神「弱化敵方的速度與守備」
    21   混亂         ← 咆哮「偶爾會使敵方混亂」
    23   妨害無效     ← 毅力「將周圍的妨害效果無效化」
    11   無敵         ← 公主武者「在短時間內無敵」
    12/13 引誘/限制動作 ← 挑釁「引誘敵人」、钓野伏「限制敵方動作」
    14/15 突擊/齊射   ← 突击「以軍馬突擊」、齐射「以鐵砲射擊」
    19   三段射擊     ← 三段射击「大幅強化我軍部隊的射擊」
其余类型游戏里没有直接文字佐证，统一标为「特殊效果」并保留原始编号。
"""
import json
import struct
import sys
import os
_REPO = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))  # 仓库根

sys.stdout.reconfigure(encoding="utf-8", errors="replace")
sys.path.insert(0, os.path.join(_REPO, r"viewer"))

from memread import Game

STEP, COUNT, MAX_SLOTS = 0x94, 103, 8
OUT = os.path.join(_REPO, r"viewer\data\tactic_effects.json")

# 术语取自 3DM《全战法效果数据一览》，与逆向出的槽位一一对应
TRAD_SYS = {"强化": "強化", "齐射": "齊射", "突击": "突擊",
            "妨害": "妨害", "回復": "回復", "回復": "回復"}

TYPE_NAME = {
    0: "速度", 1: "速度", 2: "混戰攻擊", 3: "混戰攻擊", 4: "射擊攻擊", 5: "射擊攻擊",
    6: "防禦力", 7: "防禦力",
    11: "無敵", 12: "引誘", 13: "限制行動", 14: "突擊", 15: "齊射",
    19: "三段射擊", 21: "混亂時混戰攻擊", 22: "混亂強化", 23: "消除妨害",
}
DOWN = {1, 3, 5, 7}
TARGET = {0: "自部隊", 1: "友軍範圍", 2: "敵軍範圍"}

names = {int(k): v for k, v in json.load(
    open(os.path.join(_REPO, r"viewer\data\tactic_by_id.json"),
         encoding="utf-8")).items()}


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


def effect_text(s):
    t, dur, flag, val = s["type"], s["duration"], s["flag"], s["value"]
    tgt = TARGET.get(flag, "?")
    if t in TYPE_NAME:
        nm = TYPE_NAME[t]
        sign = "−" if t in DOWN else "+"
        if val:
            txt = "%s %s%d%%" % (nm, sign, val)
            if flag == 2:
                txt = "敵軍 " + txt
            elif flag == 1:
                txt = "友軍 " + txt
        else:
            txt = ("敵軍 " + nm) if flag == 2 else (("友軍 " + nm) if flag == 1 else nm)
    else:
        txt = "特殊效果(%d)" % t
        if val:
            txt += " 值%d" % val
    if dur:
        txt += "・%.1f 秒" % (dur / 1000.0)
    return txt, tgt


g = Game()
pm = g._pm
TAC_BASE = g.tactic_table()      # 运行时签名扫描，基址会变
if not TAC_BASE:
    raise SystemExit("找不到战法表")
out = []
for i in range(COUNT):
    e = pm.read(TAC_BASE + i * STEP, STEP)
    if not e or len(e) < STEP:
        break
    slots = []
    for k in range(MAX_SLOTS):
        t, dur, flag, val = struct.unpack_from("<4H", e, 0x50 + k * 8)
        if t == 0xFFFF:
            break
        slots.append({"type": t, "duration": dur, "flag": flag, "value": val})
    texts = [effect_text(s)[0] for s in slots]
    if not texts:
        # 31..37 这几条是常時型：没有效果槽，+0x46 是 0x400/0x500/0x600/0x700 的分类标志
        kind = struct.unpack_from("<H", e, 0x46)[0]
        texts = ["常時型（無持續時間；分類標誌 0x%X）" % kind]
    out.append({
        "id": i,
        "name": names.get(i, ""),
        "desc": (lambda d: "" if d == "dummy" else d)(cstr(e[0x26:0x50])),
        "effects": texts,
        "raw": slots,
    })
g.close()

with open(OUT, "w", encoding="utf-8") as f:
    json.dump(out, f, ensure_ascii=False, indent=1)
print("已写 %s（%d 条）" % (OUT, len(out)))

for r in out:
    if r["name"] in ("军神", "风林火山", "神速", "鼓舞", "铁壁", "三段射击", "赤备"):
        print("\n%3d %-8s %s" % (r["id"], r["name"], r["desc"]))
        print("     效果: %s" % "；".join(r["effects"]))
