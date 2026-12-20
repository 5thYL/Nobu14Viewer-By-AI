# -*- coding: utf-8 -*-
"""生成 data/pinyin.json：汉字 -> 无声调拼音（只用于搜索，运行时不需要 pypinyin）。

用法（需要临时装的 pypinyin）：
    python tools/build_pinyin.py <pypinyin目录>
"""
import json
import os
import sys

sys.stdout.reconfigure(encoding="utf-8", errors="replace")

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
DATA = os.path.join(ROOT, "data")
OUT = os.path.join(DATA, "pinyin.json")

if len(sys.argv) > 1:
    sys.path.insert(0, sys.argv[1])

try:
    from pypinyin import pinyin, Style
except ImportError:
    print("找不到 pypinyin，请先把它的目录作为参数传入")
    sys.exit(2)


def collect():
    chars = set()
    for name in ("game_data.json", "officer_meta.json", "tactics.json",
                 "tactic_by_id.json", "tactic_effects.json", "skill_effects.json"):
        p = os.path.join(DATA, name)
        if not os.path.exists(p):
            continue
        s = open(p, encoding="utf-8").read()
        for ch in s:
            if "\u4e00" <= ch <= "\u9fff":
                chars.add(ch)
    # 游戏里现存的武将名 / 势力名（覆盖本存档里的生僻字）
    try:
        sys.path.insert(0, ROOT)
        from memread import Game
        g = Game()
        offs = g.officers()
        for o in offs:
            for ch in (o.get("name") or ""):
                if "\u4e00" <= ch <= "\u9fff":
                    chars.add(ch)
        fset = {o.get("force") for o in offs if o.get("force")}
        for f in fset:
            try:
                for ch in (g.force_name(f) or ""):
                    if "\u4e00" <= ch <= "\u9fff":
                        chars.add(ch)
            except Exception:
                pass
        g.close()
    except Exception as e:
        print("读游戏名失败（不影响主流程）：%s" % e)
    return chars


chars = collect()
print("需要注音的字数：%d" % len(chars))

table = {}
for ch in sorted(chars):
    try:
        # heteronym=True 拿到多音字的全部读音（長 = zhang / chang）
        py = pinyin(ch, style=Style.NORMAL, heteronym=True, errors="ignore")
        reads = []
        if py:
            for r in py[0]:
                r = (r or "").lower()
                if r and r != ch and r not in reads:
                    reads.append(r)
        if reads:
            table[ch] = reads[:4]
    except Exception:
        pass

print("成功注音 %d 字，跳过 %d" % (len(table), len(chars) - len(table)))
with open(OUT, "w", encoding="utf-8") as f:
    json.dump(table, f, ensure_ascii=False, separators=(",", ":"))
print("已写 %s（%.0f KB）" % (OUT, os.path.getsize(OUT) / 1024))

for ch in "張飛信長織田重行": 
    print("  %s -> %s" % (ch, table.get(ch, "?")))
