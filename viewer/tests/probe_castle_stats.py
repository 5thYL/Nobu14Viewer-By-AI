# -*- coding: utf-8 -*-
"""探查城池的 人口 / 兵舍 / 最大领民兵 / 最大常备兵（2026-12）。

已确认的城池记录字段（城池记录步长 0x2E4C，表地址运行时扫描）：

    0xA4  u32  人口                 （湯築城 = 22974）
    0xA8  u16  商業 当前             （1530）
    0xAA  u16  石高 当前             （915）
    0xAC  u16  兵舍 当前             （867）
    0xAE  u16  商業 最大             （1530）
    0xB0  u16  石高 最大             （1320）
    0xB2  u16  兵舍 最大             （1068）
    0xBA  s8   民忠 当前             （64）

「最大领民兵」「最大常备兵」不是记录里直接存的字段，而是显示时计算的。
用 1542 年湯築城对照游戏「據點情報」可完全对齐：

    最大领民兵 = 基础值 * (F8 + 10 * (P11 + 10)) // 100
        基础值 = ((人口 * 1 // 6) * 民忠) // 100 = 2450
        湯築城：P11=0（当前政策无影响），F8=0 → 2450

    最大常备兵 = (4 * 兵舍 // 2) * (100 + F9 + 10 * P12) // 100
        湯築城：兵舍 867 → 基础 1734
        城郭施設 造船所：F9 = +25
        政策 夫役強化：P12 = -1（-10%）
        → 1734 * (100 + 25 - 10) // 100 = 1994

其中：
  * F8 / F9 = 城郭施設对两个最大兵的修正。
    取城池记录 +0xBC 起 7 个施設对象，分别读 +0xDC / +0xDE 的 s16 求和。
    （7 个槽位 1542 年湯築城为：御殿、唐門、板屏、無、無、三丸、造船所）
  * P11 / P12 = 当前势力已执行政策的修正。
    势力记录 +0x20 -> 政策效果对象；该对象 +0x34 起 3 个 dword 是政策启用位图
    （bit i = 第 i 个政策启用）。政策定义表由全局指针 0x42B5E08 -> +0x1B8 的
    vector 给出（85 条，步长 0x154）；每个政策 +0x111 + index 的 s8 是效果值。
    index 11 对最大领民兵；最大常备兵按城池类型分：本城 index 12、分城 index 45。
    （0x652860 -> 0x63b2c0 -> 0x676b00 查 manager+0xF8 表：0..6=本城）
    1542 年松永家启用：24,27,28,45,46,47；其中 47 夫役強化的 index12 = -1。

运行：python tests/probe_castle_stats.py [城名筛选]
"""
import struct
import sys
import os
_REPO = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))  # 仓库根

sys.stdout.reconfigure(encoding="utf-8", errors="replace")
sys.path.insert(0, os.path.join(_REPO, r"viewer"))

from memread import Game
from memread.textcodec import decode as koei_decode

CASTLE_VT_RVA = 0xB45158
NAME_VT_RVA = 0xB45268
CASTLE_STEP = 0x2E4C
OFF_POP = 0xA4
OFF_LOYAL = 0xBA
# 以下绝对地址是本次实例 base=0x40000 时的 VA；读时按 base 换算。
POLICY_MGR_ABS = 0x42B5E08
GLOBAL_DIV_NUM_ABS = 0xCACE84
GLOBAL_DIV_DEN_ABS = 0xCACE8C
GLOBAL_STAND_ABS = 0xCACFCC


def find_castle_table(pm):
    vt = pm.module_base() + CASTLE_VT_RVA
    hits = pm.find_pattern(struct.pack("<I", vt), min_run=50,
                           stride=CASTLE_STEP, limit=1)
    return hits[0] if hits else None


def _name_of(pm, name_ptr, name_vt):
    if not name_ptr:
        return ""
    head = pm.read(name_ptr, 4)
    if not head or struct.unpack("<I", head)[0] != name_vt:
        return ""
    raw = pm.read(name_ptr + 4, 24)
    return koei_decode(raw.split(b"\0")[0]) if raw else ""


def castle_name(pm, rec, name_vt):
    p = pm.read(rec + 0x8C, 4)
    return _name_of(pm, struct.unpack("<I", p)[0], name_vt) if p else ""


def _base_rel(base, absolute_at_40000):
    return base + (absolute_at_40000 - 0x40000)


def facility_modifiers(pm, rec):
    """7 个城郭施設对象 -> (F8, F9, 明细)；F8=最大领民兵, F9=最大常备兵。"""
    f8 = f9 = 0
    detail = []
    for j in range(7):
        p = pm.u32(rec + 0xBC + j * 4)
        if not p:
            continue
        d = pm.read(p, 0xE0)
        if not d or len(d) < 0xE0:
            continue
        # 施設对象名字在 +4（Big5 原始字节）；这一段的字段是 s16：
        # index 8 取 +0xDC，index 9 取 +0xDE。
        nm = koei_decode(d[4:60].split(b"\0")[0])
        v8 = struct.unpack_from("<h", d, 0xDC)[0]
        v9 = struct.unpack_from("<h", d, 0xDE)[0]
        f8 += v8
        f9 += v9
        if v8 or v9:
            detail.append((nm, v8, v9))
    return f8, f9, detail


def is_main_castle(pm, base, rec):
    """城池是否「本城」。

    0x652860 -> 0x63b2c0 -> 0x676b00：取 castle+0x94 的对象 [obj+4]，
    在 manager+0xF8 的指针表里查序号，序号 0..6 是本城类型
    （本城平丸/平歪/山丸/山歪/安土城/大坂城/小田原），7/8 才是分城。
    条件为真 -> 政策效果用 index 0xC；为假 -> 分城用 index 0x2D。
    """
    mgr = pm.u32(_base_rel(base, POLICY_MGR_ABS))
    tbl = pm.u32(mgr + 0xF8) if mgr else 0
    node = pm.u32(rec + 0x94)
    obj = pm.u32(node + 4) if node else 0
    if not (tbl and obj):
        return False
    return any(pm.u32(tbl + i * 4) == obj for i in range(7))


def policy_modifiers(pm, base, rec):
    """势力启用政策 -> (P11, P12, 已启用政策明细, P45)。"""
    force = pm.u32(rec + 0x14)
    if not force:
        return 0, 0, [], 0
    eff = pm.u32(force + 0x20)      # 势力记录 +0x20：政策效果/启用位图对象
    if not eff:
        return 0, 0, [], 0
    mgr = pm.u32(_base_rel(base, POLICY_MGR_ABS))
    if not mgr:
        return 0, 0, [], 0
    beg = pm.u32(mgr + 0x1B8)
    end = pm.u32(mgr + 0x1BC)
    if not beg or not end or end <= beg or end - beg > 0x2000:
        return 0, 0, [], 0
    out = {11: 0, 12: 0, 45: 0}
    names = []
    for pi in range((end - beg) // 4):
        pol = pm.u32(beg + pi * 4)
        if not pol:
            continue
        active = (pm.u32(eff + 0x34 + (pi // 32) * 4) >> (pi % 32)) & 1
        if not active:
            continue
        d = pm.read(pol, 0x154)
        if not d:
            continue
        nm = koei_decode(d[4:80].split(b"\0")[0])
        names.append("%d:%s" % (pi, nm))
        for k in out:
            out[k] += struct.unpack_from("<b", d, 0x111 + k)[0]
    return out[11], out[12], names, out[45]


def read_stats(pm, base, rec):
    d = pm.read(rec, CASTLE_STEP)
    pop = struct.unpack_from("<I", d, OFF_POP)[0]
    commercial, koku, barrack, cmax, kmax, bmax = struct.unpack_from(
        "<6H", d, 0xA8)
    loyalty = struct.unpack_from("<b", d, OFF_LOYAL)[0]
    g1 = pm.u32(_base_rel(base, GLOBAL_DIV_NUM_ABS))
    g2 = pm.u32(_base_rel(base, GLOBAL_DIV_DEN_ABS))
    standk = pm.u32(_base_rel(base, GLOBAL_STAND_ABS))
    levy_base = ((pop * g1 // g2) * loyalty) // 100
    standing_base = (standk * barrack) // 2
    f8, f9, fdetail = facility_modifiers(pm, rec)
    p11, p12, policies, p45 = policy_modifiers(pm, base, rec)
    main = is_main_castle(pm, base, rec)
    p_stand = p12 if main else p45
    levy = levy_base * (f8 + 10 * (p11 + 10)) // 100
    standing = standing_base * (100 + f9 + 10 * p_stand) // 100
    return {
        "pop": pop, "commercial": commercial, "koku": koku,
        "barrack": barrack, "commercial_max": cmax, "koku_max": kmax,
        "barrack_max": bmax, "loyalty": loyalty,
        "levy_base": levy_base, "standing_base": standing_base,
        "f8": f8, "f9": f9, "fdetail": fdetail,
        "p11": p11, "p12": p12, "p45": p45, "p_stand": p_stand,
        "is_main": main, "policies": policies,
        "levy": levy, "standing": standing,
    }


def main():
    want = sys.argv[1] if len(sys.argv) > 1 else "湯築城"
    g = Game()
    pm = g._pm
    base = pm.module_base()
    table = find_castle_table(pm)
    if not table:
        print("没找到城池表")
        return
    name_vt = base + NAME_VT_RVA
    print("PID %s  模块基址 %08X  城池表 %08X" % (g.pid, base, table))
    print("公式常数: 人口系数=%d/%d, 常备兵系数=%d" % (
        pm.u32(_base_rel(base, GLOBAL_DIV_NUM_ABS)),
        pm.u32(_base_rel(base, GLOBAL_DIV_DEN_ABS)),
        pm.u32(_base_rel(base, GLOBAL_STAND_ABS))))

    found = 0
    for i in range(601):
        rec = table + i * CASTLE_STEP
        d = pm.read(rec, CASTLE_STEP)
        if not d or struct.unpack_from("<I", d, 0)[0] != base + CASTLE_VT_RVA:
            break
        nm = castle_name(pm, rec, name_vt)
        if not nm:
            continue
        found += 1
        if want not in nm:
            continue
        st = read_stats(pm, base, rec)
        print("\n[%d] %s  记录=%08X" % (i, nm, rec))
        print("  人口 +0xA4        %d" % st["pop"])
        print("  民忠 +0xBA        %d" % st["loyalty"])
        print("  商業 +0xA8/+0xAE  %d / %d" % (
            st["commercial"], st["commercial_max"]))
        print("  石高 +0xAA/+0xB0  %d / %d" % (
            st["koku"], st["koku_max"]))
        print("  兵舍 +0xAC/+0xB2  %d / %d" % (
            st["barrack"], st["barrack_max"]))
        print("  施設修正 F8/F9    %+d / %+d  %s" % (
            st["f8"], st["f9"], st["fdetail"]))
        print("  城类型            %s → 最大常备政策 index %d" % (
            "本城" if st["is_main"] else "分城",
            12 if st["is_main"] else 45))
        print("  政策修正 P11/P12/P45  %+d / %+d / %+d（本城用12，分城用45）" % (
            st["p11"], st["p12"], st["p45"]))
        print("  启用政策          %s" % "、".join(st["policies"]))
        print("  最大领民兵        %d  (基础 %d × %d%%)" % (
            st["levy"], st["levy_base"], st["f8"] + 10 * (st["p11"] + 10)))
        print("  最大常备兵        %d  (基础 %d × %d%%)" % (
            st["standing"], st["standing_base"],
            100 + st["f9"] + 10 * st["p_stand"]))
    print("\n共找到有名字的城池 %d 座" % found)
    g.close()


if __name__ == "__main__":
    main()
