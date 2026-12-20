# -*- coding: utf-8 -*-
"""在游戏进程里动态定位战法表：签名 = 模块基址 + 0xB46E20（base=0x40000 时为 0x00B86E20）+ 步长 0x94 的连续段。"""
import struct
import sys
import os
_REPO = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))  # 仓库根

sys.stdout.reconfigure(encoding="utf-8", errors="replace")
sys.path.insert(0, os.path.join(_REPO, r"viewer"))

from memread import Game

STEP = 0x94

g = Game()
pm = g._pm
SIG = pm.module_base() + 0xB46E20   # 战法条目 vtable，按模块基址换算

print("扫描内存找战法表（连续 >=5 条签名）：")
found = []
for base, size in pm.regions():
    if size < STEP * 8:
        continue
    data = pm.read(base, size)
    if not data:
        continue
    # 粗筛：出现签名的地方
    idx = data.find(struct.pack("<I", SIG))
    while idx >= 0:
        addr = base + idx
        # 验证后续 4 条
        n = 0
        p = addr
        while n < 400:
            b = pm.read(p, 4)
            if len(b) < 4 or struct.unpack("<I", b)[0] != SIG:
                break
            n += 1
            p += STEP
        if n >= 5:
            found.append((addr, n))
            idx = data.find(struct.pack("<I", SIG), idx + n * STEP)
        else:
            idx = data.find(struct.pack("<I", SIG), idx + 4)
g.close()

for addr, n in found:
    print("  基址 %08X  连续 %d 条  跨度 0x%X" % (addr, n, n * STEP))
if not found:
    print("  没找到")
