# -*- coding: utf-8 -*-
"""把专长表 200 条的候选数值字段全导出来，找与说明文字的相关性。"""
import json
import struct
import sys
import os
_REPO = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))  # 仓库根

sys.stdout.reconfigure(encoding="utf-8", errors="replace")
sys.path.insert(0, os.path.join(_REPO, r"viewer"))

from memread import Game

NAME0 = 0x10F50D18          # 「疾行」名字位置
BASE = NAME0 - 0x08
STEP = 0xF4
COUNT = 200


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


g = Game()
pm = g._pm

rows = []
for i in range(COUNT):
    e = pm.read(BASE + i * STEP, STEP)
    if not e or len(e) < STEP:
        break
    rows.append(e)

print("读到 %d 条" % len(rows))

# 先看第 0 条整条的 u16 网格，确定字段边界
e = rows[0]
print("\n=== 第 0 条 %s 的 u16 网格 ===" % cstr(e[0x08:0x18]))
for off in range(0, STEP - 1, 16):
    vals = struct.unpack_from("<8H", e, off)
    print("  +0x%03X %s   | %s" % (off, " ".join("%5d" % v for v in vals),
                                   "".join(chr(b) if 32 <= b < 127 else "." for b in e[off:off+16])))

# 找出全表在某个偏移上「取值种类少且像效果量」的字段
print("\n=== 各偏移的取值分布（只列 2..40 种不同值且多数非零的） ===")
for off in range(0, STEP - 1, 2):
    vals = [struct.unpack_from("<H", r, off)[0] for r in rows]
    distinct = sorted(set(vals))
    if 2 <= len(distinct) <= 40 and sum(1 for v in vals if v) > len(rows) * 0.3:
        print("  +0x%03X: %d 种  样例 %s" % (off, len(distinct), distinct[:12]))
g.close()
