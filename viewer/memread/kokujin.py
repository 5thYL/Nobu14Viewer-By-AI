# -*- coding: utf-8 -*-
"""国人众记录（200 个槽位）与頭領的只读解析。

国人众表是一组连续记录，步长 0x324、共 200 个槽位：

    偏移     类型   含义
    0x200    u32    国人众頭領的武将记录指针（存的是 record_start - 4）
    0x210    u16    国人众 ID（稳定 ID，不一定等于槽位号）
    0x212    u16    兵数
    0x2FC    bytes  国人众名（KOEI Big5，NUL 结尾）

隨游戏推进，被消灭/合并的国人众槽位名字会变空、兵数 0。读取时跳过空名
的槽位。当前 1542 年存档只有 177 个启用（1534 年有 200 个）；伊賀眾、富樫眾等
已经空掉，百地三太夫从 state0 国人众頭領变成了 state3 的一般武将。

頭領指针按**槽位顺序**错位：槽位 i 的頭領指针保存在槽位 i+1 的 +0x200，
且指针指向武将记录的 `record_start - 4`（所以 `head_ptr + 4` 才是武将记录）。
1542 年 177 个启用槽位逐个验证：168 个頭領名字（去掉「頭領」）与国人众名
（去掉「眾」）一致，另 9 个是 state0 历史頭領（如 本堂忠親、井伊直盛）。
1534 年还有 187 个 state15 名号頭領 + 13 个 state0 历史頭領。

不做写入；表基址运行时定位（重启会变，不能写死）。
"""

from .textcodec import decode
from .officers import STEP as OFFICER_STEP, decode_name

STEP = 0x324
COUNT = 200
OFF_HEAD = 0x200
OFF_ID = 0x210
OFF_TROOPS = 0x212
OFF_NAME = 0x2FC
NAME_MAX = 32

# 「津島眾」是槽位 0，用它作锚点；UI 里出现的同名文本用下面的结构校验排除
_ANCHOR = "津島眾".encode("cp950")
# 本版本实测：国人众表 = 势力表 + 0x576DC（重启后两者一起平移，只作锚点失败时的兜底）
_FORCE_TO_TABLE = 0x576DC


def _iter_find(pm, needle, chunk=64 * 1024 * 1024):
    """分块在所有可读区域里找字节串（跨块时保留重叠）。"""
    overlap = len(needle) - 1
    for base, size in pm.regions():
        if size < len(needle):
            continue
        off = 0
        while off < size:
            n = min(chunk, size - off)
            data = pm.read(base + off, n)
            if not data:
                break
            pos = 0
            while True:
                i = data.find(needle, pos)
                if i < 0:
                    break
                yield base + off + i
                pos = i + 1
            if off + n >= size:
                break
            off += max(1, n - overlap)


def _read_name(pm, addr):
    raw = pm.read(addr, NAME_MAX)
    if not raw:
        return ""
    return decode(raw.split(b"\0")[0])


def _norm(name):
    return name.replace("頭領", "").replace("眾", "").strip()


def _table_score(pm, base, officer_table):
    """用「槽位 i 的頭領在槽位 i+1 指针里」校验一段候选表，返回名字吻合数。"""
    if base <= 0 or not officer_table:
        return 0
    ok = 0
    for gid in range(COUNT):
        name = _read_name(pm, base + gid * STEP + OFF_NAME)
        if not name:
            continue
        p = pm.u32(base + (gid + 1) * STEP + OFF_HEAD)
        if not p:
            continue
        delta = (p + 4) - officer_table
        if delta < 0 or delta % OFFICER_STEP:
            continue
        idx = delta // OFFICER_STEP
        if not (0 <= idx < 4000):
            continue
        rec = pm.read(officer_table + idx * OFFICER_STEP, OFFICER_STEP)
        if not rec:
            continue
        hn = decode_name(rec)
        if hn and _norm(hn) == _norm(name):
            ok += 1
    return ok


def find_table(pm, officer_table=0, force_table=0):
    """定位国人众表起点（200 槽位）；找不到返回 0。

    主路径：扫描「津島眾」锚点，再用槽位/頭領指针结构校验。
    兜底：本版本实测国人众表固定在 势力表 + 0x576DC；用同一套结构校验确认。
    """
    best_score, best_base = 0, 0
    if officer_table:
        for hit in _iter_find(pm, _ANCHOR):
            base = hit - OFF_NAME
            if base <= 0:
                continue
            if _read_name(pm, base + OFF_NAME) != "津島眾":
                continue
            score = _table_score(pm, base, officer_table)
            if score > best_score:
                best_score, best_base = score, base
            if score >= 30:
                return base
        if force_table:
            base = force_table + _FORCE_TO_TABLE
            score = _table_score(pm, base, officer_table)
            if score >= 20:
                return base
    return best_base if best_score >= 20 else 0


def read_heads(pm, table, officer_table):
    """读 200 个国人众 -> 頭領映射。

    返回 {officer_idx: 国人众名}。頭領指针 N 存在 N+1 条记录里，
    指针指向武将记录末尾前 4 字节，所以武将记录起点 = p + 4。
    """
    out = {}
    if not table or not officer_table:
        return out
    for gid in range(COUNT):
        p = pm.u32(table + (gid + 1) * STEP + OFF_HEAD)
        if not p:
            continue
        delta = (p + 4) - officer_table
        if delta < 0 or delta % OFFICER_STEP:
            continue
        idx = delta // OFFICER_STEP
        if not (0 <= idx < 4000):
            continue
        name = _read_name(pm, table + gid * STEP + OFF_NAME)
        if name:
            out[int(idx)] = name
    return out
