# -*- coding: utf-8 -*-
"""武将表定位与读取。

武将记录布局（步长 0x150，已全部实测确认）：

    偏移     类型    含义
    0x00     char[11] 姓（Big5，KOEI 自定义字符）
    0x0B     char[11] 名（同上）
    0xA0     u32      所属势力记录指针（0 = 无势力/浪人/未登场）
    0xC7     u8       统率
    0xC8     u8       武勇
    0xC9     u8       智略
    0xCA     u8       政治
    0x102    u16      元服/仕官年
    0x104    u16      extra/追加标记：0x0106=额外武将，0x0101=普通
    0x134    u16      大名标志（不可靠，織田信秀实测为 0，只作参考）
    0x136    u8       登场状态：0x08=未登场；0x07=已登场；0x03=浪人登场；0x00/0x01=未元服/未登场
    0x13A    u8       成长类型 ID
    0xF4     u16[4]  四维成长经验（统/武/智/政）。原值 = 成长×100 + 经验：
                       松永久秀 統成長13 統經驗8 → 0xF4 = 1308；
                       0xF6 武=1673，0xF8 智=1594，0xFA 政=1050。
                       全部非空武将低两位都 <100，最高商 20。

**注意**：0xA0 是 DWORD 指针，早期误读成 WORD「军团 ID」，
读 WORD 只会拿到指针低位，得到毫无意义的数字。

定位方法：用姓「蠣崎」的 Big5 字节做锚点扫描，再用四维值做校验
（1..120 且不全相同），命中即视为武将表起点。之所以用「蠣崎」，
是因为它 idx=0，永远是表头第一条，且姓氏罕见不易误撞。
"""

import struct

from .textcodec import decode as koei_decode

# ---- 记录布局 ----
STEP = 0x150
OFF_SURNAME = 0x00
OFF_GIVEN = 0x0B
OFF_FORCE = 0xA0          # 势力指针（原来叫 OFF_CORPS，语义已纠正）
OFF_STATS = 0xC7
OFF_BIRTH = 0xBE          # 生年（u16）
OFF_DEBUT = 0xC0          # 登场/元服年（u16）
OFF_DEATH = 0xC2          # 没年（u16）
OFF_STATE = 0xAC          # 记录状态（u32）：0=未启用/预备，3=正常武将，15=汎用頭領
OFF_SERVICE = 0x102
OFF_EXTRA_FLAG = 0x104    # u16：0x0106=extra/追加，0x0101=普通；不是列表过滤
OFF_APPEAR_STATUS = 0x136 # u8：0x08=未登场；0x07/0x03=已登场；0x00/0x01=未元服/未登场
OFF_DAIMYO_FLAG = 0x134
OFF_GROWTH = 0x13A
OFF_GROWTH_EXP = 0xF4    # u16[4] 统/武/智/政成长经验（=成长*100+经验）
OFF_LOCATION = 0xA8      # 所在据点对象指针（城池 / 部队 / 命令对象）

# ---- 战法链路（2026-12 逆向确认，2363/2363 实测一致）----
#
# 记录 +0x84 指向一个「3 个 std::list 哨兵」的结构（每个哨兵 12 字节），
# +0x88 是第一个链表的元素个数（实测全部武将都是 1）。
#
#     p     = *(u32*)(记录 + 0x84)
#     node  = *(u32*)(p)            ; 第一个链表的首节点
#     entry = *(u32*)(node + 8)     ; 指向战法表条目
#     编号  = (entry - 战法表基址) / 0x94
#
# 战法表条目 0x94 字节，里面存的是战法的数值参数与说明文字（cp950），
# 名字本身不在条目里，用 data/tactic_by_id.json（编号 -> 名字，静态表）。
OFF_TACTIC_LINK = 0x84
OFF_TACTIC_COUNT = 0x88
TACTIC_STEP = 0x94
TACTIC_COUNT = 103
# 103 个条目的首 dword 全部相同（战法条目类的 vtable），用来定位 + 校验。
# 它在模块 .rdata 里，**必须按模块基址换算**：base=0x40000 时是 0x00B86E20，
# 基址换了（实测 0x5C0000）写死的绝对值就一条都对不上，全部武将的战法都会读成 None。
TACTIC_VT_RVA = 0xB46E20

# 战法表基址**不能硬编码**：它是游戏堆上的对象，重启后位置会变
# （实测两次会话相差 0x7FF0）。每次刷新用签名扫描定位一次。
TACTIC_MIN_RUN = 50           # 连续多少条签名才认作战法表


def find_tactic_table(pm):
    """用「连续 50 条、步长 0x94、首 dword == 模块基址 + TACTIC_VT_RVA」定位战法表。

    失败返回 None（界面会显示「未取到」，不会给出错值）。
    """
    sig = struct.pack("<I", pm.module_base() + TACTIC_VT_RVA)
    try:
        hits = pm.find_pattern(sig, min_run=TACTIC_MIN_RUN,
                               stride=TACTIC_STEP, limit=1)
    except Exception:
        return None
    return hits[0] if hits else None

STRLEN = 11
MAX_RECORDS = 6000
ANCHOR_SURNAME = "蠣崎"    # idx = 0 的姓（Big5 编码后当锚点）


def decode_name(rec):
    """解码姓 + 名（含 KOEI 自定义字符）。"""
    s = rec[OFF_SURNAME:OFF_SURNAME + STRLEN].split(b"\0")[0]
    g = rec[OFF_GIVEN:OFF_GIVEN + STRLEN].split(b"\0")[0]
    return koei_decode(s) + koei_decode(g)


def stats_valid(st):
    """四维校验：都在 1..120 且不完全相同（排除整块为 0 的空白区）。"""
    return all(1 <= x <= 120 for x in st) and len(set(st)) >= 2


def tissue_ptr(v):
    """判断一个 dword 是否像可读的用户态指针。"""
    return 0x10000 <= v < 0x7FFF0000


def read_tactic_id(pm, rec, table):
    """从一条武将记录解出战法编号（0..102）。

    走的是游戏自己的链表结构：记录 +0x84 → 哨兵 → 首节点 → 节点 +8 是战法条目指针。
    任何一步不通就返回 None（空白武将、数据未载入、结构变动都会走到这里）。
    """
    p = struct.unpack_from("<I", rec, OFF_TACTIC_LINK)[0]
    if not tissue_ptr(p):
        return None
    node = pm.u32(p)
    if not node or not tissue_ptr(node):
        return None
    entry = pm.u32(node + 8)
    if not entry:
        return None
    if not table:
        return None
    off = entry - table
    if off < 0 or off % TACTIC_STEP:
        return None
    tid = off // TACTIC_STEP
    if not (0 <= tid < TACTIC_COUNT):
        return None
    # 条目首 dword 是固定签名；对不上说明基址漂了，宁可返回 None 显示「未取到」
    if pm.u32(entry) != pm.u32(table):     # 条目首 dword 必须和表头一样（同一个 vtable）
        return None
    return tid


def find_table(pm):
    """定位武将表起点。返回地址，失败抛 RuntimeError。"""
    anchor = ANCHOR_SURNAME.encode("big5")
    for base, size in pm.regions():
        data = pm.read(base, size)
        if not data:
            continue
        i = data.find(anchor)
        while i >= 0:
            addr = base + i
            rec = pm.read(addr, STEP)
            if rec and len(rec) >= OFF_GROWTH + 1:
                st = rec[OFF_STATS:OFF_STATS + 4]
                if stats_valid(st):
                    return addr
            i = data.find(anchor, i + 1)
    raise RuntimeError("找不到武将表（游戏是否已载入进度？）")


def parse_record(rec, addr, idx):
    """把一条记录解析成 dict（字段与旧版保持一致，便于 GUI 无痛迁移）。"""
    st = rec[OFF_STATS:OFF_STATS + 4]
    nm = decode_name(rec)
    fptr = struct.unpack_from("<I", rec, OFF_FORCE)[0]
    ge = struct.unpack_from("<4H", rec, OFF_GROWTH_EXP)
    return {
        "addr": addr,
        "name": nm,
        "lead": st[0],
        "valor": st[1],
        "intel": st[2],
        "politics": st[3],
        "lead_exp": ge[0],
        "valor_exp": ge[1],
        "intel_exp": ge[2],
        "politics_exp": ge[3],
        "growth": rec[OFF_GROWTH],
        "force_ptr": fptr,
        "loc_ptr": struct.unpack_from("<I", rec, OFF_LOCATION)[0],
        "castle": "",
        "birth": struct.unpack_from("<H", rec, OFF_BIRTH)[0],
        "debut": struct.unpack_from("<H", rec, OFF_DEBUT)[0],
        "death": struct.unpack_from("<H", rec, OFF_DEATH)[0],
        "state": struct.unpack_from("<I", rec, OFF_STATE)[0],
        "extra_flag": struct.unpack_from("<H", rec, OFF_EXTRA_FLAG)[0],
        "appear_status": rec[OFF_APPEAR_STATUS],
        "service": struct.unpack_from("<H", rec, OFF_SERVICE)[0],
        "idx": idx,
        "is_daimyo": struct.unpack_from("<H", rec, OFF_DAIMYO_FLAG)[0] != 0,
        "blank": not bool(nm),
    }


def read_all(pm, start, force_idx_of, tactic_table=None):
    """从表头开始顺序读取到数据结束。

    结束判定：连续 4 条记录四维都不合法，或读不到数据。
    空白记录会被保留（blank=True），以维持 idx 与修改器列表的行号对齐。
    """
    out = []
    bad = 0
    for k in range(MAX_RECORDS):
        addr = start + k * STEP
        rec = pm.read(addr, STEP)
        if not rec or len(rec) < OFF_GROWTH + 1:
            break
        st = rec[OFF_STATS:OFF_STATS + 4]
        if not all(1 <= x <= 120 for x in st):
            bad += 1
            if bad > 3:
                break
            out.append({"addr": addr, "name": "", "lead": 0, "valor": 0,
                        "intel": 0, "politics": 0,
                        "lead_exp": 0, "valor_exp": 0,
                        "intel_exp": 0, "politics_exp": 0, "growth": 0,
                        "force": 0, "force_ptr": 0, "loc_ptr": 0,
                        "castle": "", "birth": 0, "debut": 0, "death": 0,
                        "state": 0, "extra_flag": 0, "appear_status": 0,
                        "service": 0, "idx": k, "tactic_id": None,
                        "is_daimyo": False, "blank": True})
            continue
        bad = 0
        o = parse_record(rec, addr, k)
        o["force"] = force_idx_of(o["force_ptr"])
        o["tactic_id"] = read_tactic_id(pm, rec, tactic_table)
        out.append(o)
    return out
