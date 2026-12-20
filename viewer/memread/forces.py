# -*- coding: utf-8 -*-
"""势力表定位与读取。

势力记录布局（步长 0x118 = 280，共 376 条）：

    偏移     类型   含义
    0x00     u32    **势力类 vtable 指针**（定位用的签名）
    0x1C     u32    玩家势力标记：非零 = 这是玩家操控的势力
    0x20     u32    势力名结构指针（名字在该结构 +0x04，Big5 编码）

## 定位原理

势力表不是一张「纯数据」表——按家纹/名字去内存里搜是死路（试过 20 多种
特征全部失败）。真正可靠的是 **vtable 指针**：

每条势力记录的 +0x00 都指向游戏 .data 段里的同一个全局对象（势力类的
vtable），其 RVA 固定为 0xB457B4。于是：

    sig = game_base + 0xB457B4

在内存里搜这个 4 字节值，然后验证「每隔 0x118 字节还是同一个值」，
连续命中 ≥ 3 条就认定找到了势力表起点。

因为 RVA 是常量、基址是运行时枚举的，所以换存档、换基址都不受影响。

## 为什么之前找不到

- 拿家纹/血族/创造性等数值去搜：那些值是修改器自己算出来的，游戏内存里
  没有同构字段
- 拿大名 officer id 去搜：势力表里存的是指针，不是索引
- 扫描「序号连续递增」：会撞上浮点数组（3070000 之类）误报

关键突破是发现 0xA0 字段是**指针**而非 ID——有了指针，就能用
`(ptr - table) / 0x118` 反推序号，整条链才通。
"""

import struct

# ---- 记录布局 ----
STEP = 0x118              # 280 字节
COUNT = 376
OFF_VTABLE = 0x00
OFF_PLAYER = 0x1C         # 非零 = 玩家势力
OFF_NAME = 0x20           # 势力名结构指针
NAME_STRUCT_OFF = 0x04    # 名字在上述结构里的偏移
NAME_MAXLEN = 0x20

# vtable 相对模块基址的 RVA（繁中 PK 版实测值）
VTABLE_RVA = 0xB457B4

MIN_RUN = 3               # 连续命中多少条才认为找到


def find_table(pm):
    """用 vtable 签名定位势力表基址；找不到返回 0。"""
    base = pm.module_base()
    if not base:
        return 0
    sig = struct.pack("<I", base + VTABLE_RVA)
    hits = pm.find_pattern(sig, min_run=MIN_RUN, stride=STEP, limit=1)
    return hits[0] if hits else 0


def idx_of(table, ptr):
    """势力记录指针 -> 势力序号（0 表示无所属）。"""
    if not table or not ptr or ptr < table:
        return 0
    idx = (ptr - table) // STEP
    return idx if 0 <= idx < COUNT else 0


def read_record(pm, table, idx):
    """读一条势力记录（前 0x24 字节就够解析）。"""
    if not table:
        return None
    return pm.read(table + idx * STEP, 0x24)


def name_of_record(pm, rec, decode):
    """从势力记录里取势力名。"""
    try:
        if not rec or len(rec) < OFF_NAME + 4:
            return ""
        p = struct.unpack_from("<I", rec, OFF_NAME)[0]
        if not p:
            return ""
        d = pm.read(p + NAME_STRUCT_OFF, NAME_MAXLEN)
        if not d:
            return ""
        return decode(d.split(b"\0")[0])
    except Exception:
        return ""


def name_of(pm, table, idx, decode):
    """按序号取势力名。"""
    return name_of_record(pm, read_record(pm, table, idx), decode)


def find_player(pm, table, decode):
    """找玩家势力：+0x1C 非零的那条。

    返回 {"idx", "addr", "table", "name"}，找不到返回 None。
    """
    if not table:
        return None
    for idx in range(COUNT):
        addr = table + idx * STEP
        rec = pm.read(addr, 0x24)
        if not rec or len(rec) < 0x24:
            break
        if struct.unpack_from("<I", rec, OFF_PLAYER)[0] != 0:
            return {"idx": idx, "addr": addr, "table": table,
                    "name": name_of_record(pm, rec, decode)}
    return None
