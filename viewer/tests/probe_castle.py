# -*- coding: utf-8 -*-
"""探查「武将当前所属城池」：结构、定位方式、覆盖率。

结论（2026-12，繁中 PK 版实机验证）：

    武将记录 +0x84  战法链表（见 docs/09）
    武将记录 +0xA8  **所在据点对象指针**

所在据点对象按首 dword（vtable）区分：

    1) 城池对象   vtable = 模块基址 + 0xB45158，步长 0x2E4C，共 601 条
       +0x8C  城池名对象指针（名字对象 +4 是 Big5 城名）
       +0x14  所属势力记录指针
       在城里的武将直接指向这里 —— 城池就是所属据点。

    2) 命令 / 行动对象（移动中）
       vtable 是运行时堆上的临时类（如 0x1279A808 / 0x1007E4A8）。
       对象里 +0x10（+0x14 同值）指向**军团对象**，
       军团对象 vtable = 模块基址 + 0xB47108，
       其 +0x18 就是**所属据点**（城池对象）。
       例：少貳環 0x101E7B1C -> 军团 0x13055770 -> 湯築城（与游戏内
       「所属拠点 湯築城」一致）。

    3) 部队对象   vtable = 模块基址 + 0xB46EB8
       +0x38  移动目标城
       +0x11C / +0x7C / +0x04  出发城（所属据点，多个字段互为副本）
       （鬼庭左月齋 与 小梁川宗朝 的 +0x38 / +0x04 正好互换，印证了
         「+0x38 是目标、另一组是出发」）

    4) 其它（0xB86CA8 等）：未登场 / 浪人 / 特殊状态，无据点。

    城池名对象：vtable = 模块基址 + 0xB45268，步长 0x30，名字在 +0x04。
    **所有堆基址都必须运行时扫描定位，不能硬编码。**

用法：python tests/probe_castle.py
"""
import struct
import sys
from collections import Counter
import os
_REPO = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))  # 仓库根

sys.stdout.reconfigure(encoding="utf-8", errors="replace")
sys.path.insert(0, os.path.join(_REPO, r"viewer"))

from memread import Game
from memread.textcodec import decode as koei_decode

CASTLE_VT_RVA = 0xB45158
NAME_VT_RVA = 0xB45268
UNIT_VT_RVA = 0xB46EB8
CORPS_VT_RVA = 0xB47108
CASTLE_STEP = 0x2E4C
CASTLE_MIN_RUN = 50


def find_castle_table(pm):
    """签名扫描定位城池表：连续 ≥50 条、步长 0x2E4C、首 dword 是同一 vtable。"""
    vt = pm.module_base() + CASTLE_VT_RVA
    hits = pm.find_pattern(struct.pack("<I", vt),
                           min_run=CASTLE_MIN_RUN,
                           stride=CASTLE_STEP, limit=1)
    return hits[0] if hits else None


def _name_of(name_ptr, pm, name_vt):
    if not name_ptr:
        return None
    head = pm.read(name_ptr, 4)
    if not head or struct.unpack("<I", head)[0] != name_vt:
        return None
    raw = pm.read(name_ptr + 4, 24)
    return koei_decode(raw.split(b"\0")[0]) if raw else None


def castle_name(pm, ptr, base):
    """城池对象 -> 城名。"""
    if not ptr:
        return None
    p = pm.read(ptr + 0x8C, 4)
    if not p:
        return None
    return _name_of(struct.unpack("<I", p)[0], pm, base + NAME_VT_RVA)


def _corps_castle(pm, obj, base):
    """在命令对象里找直接指向军团对象的字段；返回军团的 +0x18 城名。"""
    data = pm.read(obj, 0x200)
    if not data:
        return None
    corps_vt = base + CORPS_VT_RVA
    for off in range(0, len(data) - 3, 4):
        p = struct.unpack_from("<I", data, off)[0]
        if not (0x10000 <= p < 0x7FFF0000):
            continue
        h = pm.read(p, 4)
        if not h or struct.unpack("<I", h)[0] != corps_vt:
            continue
        d = pm.read(p, 0x20)
        if d and len(d) >= 0x1C:
            nm = castle_name(pm, struct.unpack_from("<I", d, 0x18)[0], base)
            if nm:
                return nm
    return None


def formal_castle(pm, ptr, base):
    """所在据点对象 -> (所属城名, 状态)。"""
    if not ptr:
        return None, "无"
    head = pm.read(ptr, 4)
    if not head:
        return None, "无"
    vt = struct.unpack("<I", head)[0]
    if vt == base + CASTLE_VT_RVA:
        return castle_name(pm, ptr, base), "在城"
    if vt == base + UNIT_VT_RVA:
        d = pm.read(ptr, 0x120)
        if not d:
            return None, "部队"
        # 出发/所属城：+0x11C / +0x7C / +0x04（互为副本），+0x38 是移动目标
        for off in (0x11C, 0x7C, 0x04):
            if len(d) < off + 4:
                continue
            nm = castle_name(pm, struct.unpack_from("<I", d, off)[0], base)
            if nm:
                return nm, "部队"
        return None, "部队"
    # 移动 / 命令对象：命令 -> 军团 -> 军团本拠
    nm = _corps_castle(pm, ptr, base)
    if nm:
        return nm, "移动"
    return None, "其它(%08X)" % vt


def main():
    g = Game()
    pm = g._pm
    base = pm.module_base()
    offs = [o for o in g.officers() if not o.get("blank")]
    table = find_castle_table(pm)
    print("模块基址 %08X   城池表 %s" % (base, hex(table) if table else "未找到"))
    print("武将 %d 名" % len(offs))

    cls = Counter()
    names = Counter()
    for o in offs:
        rec = pm.read(o["addr"], 0x150)
        v = struct.unpack_from("<I", rec, 0xA8)[0]
        nm, kind = formal_castle(pm, v, base)
        cls[kind] += 1
        if nm:
            names[nm] += 1

    for k, n in cls.most_common():
        print("  %-12s %d" % (k, n))
    print("解出城名 %d 个不同城池" % len(names))
    print("样例:", names.most_common(8))
    # 指定武将
    def show(want):
        o = next((x for x in offs if x["name"] == want), None)
        if not o:
            print("  %s 未找到" % want)
            return
        rec = pm.read(o["addr"], 0x150)
        v = struct.unpack_from("<I", rec, 0xA8)[0]
        nm, kind = formal_castle(pm, v, base)
        print("  %-8s %-8s %s" % (want, kind, nm))
    print("验证:")
    for w in ("松永久秀", "少貳望", "少貳環", "太原雪齋", "石川高信"):
        show(w)
    g.close()


if __name__ == "__main__":
    main()
