# -*- coding: utf-8 -*-
"""城池对象与城池数值解析。

一、武将「所属城池」

武将记录 +0xA8 指向一个「所在据点」对象，按首 dword（vtable）区分：

    城池对象   vtable = 模块基址 + 0xB45158
               +0x8C -> 城池名对象（vtable = base+0xB45268，名字在 +0x04）
               在城的武将直接指向它；对象本身就是所属城池。

    军团对象   vtable = base+0xB47108（普通）或 base+0xB47218（大名直轄軍團）
               命令对象的 +0x10/+0x14 指向它；它 +0x18 -> 城池对象（正式所属据点）

    部队对象   vtable = base+0xB46EB8
               +0x38 是正式所属据点（「部隊情報」的「所属據點」）；
               +0x11C/+0x7C/+0x04 是目标城（多份副本，可能为 0）。

`CastleResolver.resolve()` 返回名字；`resolve_ptr()` 额外返回真正的城池对象指针，
用于把武将精确归到某一条城池记录（城名有重复「清洲城」，不能只按名字分组）。

二、城池表

  城池对象 vtable = base+0xB45158，连续 601 条，步长 0x2E4C。
  城池记录（与游戏「據點情報」对照过）：

    +0x14  ptr   所属势力记录
    +0x18  u16   当前兵数
    +0x60  u32   （不是武将数，别拿它当人数；意义未确认）
    +0xA4  u32   人口
    +0xA8  u16   商業当前   +0xAE  商業最大
    +0xAA  u16   石高当前   +0xB0  石高最大
    +0xAC  u16   兵舍当前   +0xB2  兵舍最大
    +0xBA  s8    民忠当前
    +0xBC  7 个 ptr  城郭施設对象；每个 +0xDC/+0xDE s16 是 F8/F9 修正
    +0x94  ptr   城种判断用的对象（[obj+4] 在 manager+0xF8 表中的序号）

  最大领民兵 = ((人口//6) * 民忠 // 100) * (F8 + 10*(P11+10)) // 100
  最大常备兵（本城） = (4*兵舍//2) * (100 + F9 + 10*P12) // 100
  最大常备兵（分城） = (4*兵舍//2) * (100 + F9 + 10*P45) // 100

  P11/P12/P45 来自当前势力的「已启用政策」位图和政策效果字节：
  本城用政策效果 index 12，分城用 index 45；index 11 用于最大领民兵。
  `read_all()` 返回的字典字段：
      id/idx/addr/name/kind/is_main/force/population/loyalty/
      commercial,koku,barrack,...max/flags/max_levy/max_standing/troops/
      facility_mods/policy_mods/...

注意基址、vtable 全部运行时获取，不能硬编码；只有个别全局地址写成
“base=0x40000 时的绝对地址”，读取时统一 `_base_rel()` 转成 RVA。
"""
import struct

from .textcodec import decode as koei_decode

CASTLE_VT_RVA = 0xB45158
NAME_VT_RVA = 0xB45268
UNIT_VT_RVA = 0xB46EB8
CORPS_VT_RVA = 0xB47108
DAIMYO_CORPS_VT_RVA = 0xB47218   # 大名直轄軍團（普通军团另见上）
CASTLE_STEP = 0x2E4C
CASTLE_COUNT = 601
CASTLE_MIN_RUN = 50

# 以下几个绝对地址是本次实例 base=0x40000 时的 VA（用 _base_rel 换算）。
POLICY_MGR_ABS = 0x42B5E08
GLOBAL_DIV_NUM_ABS = 0xCACE84
GLOBAL_DIV_DEN_ABS = 0xCACE8C
GLOBAL_STAND_ABS = 0xCACFCC

# 政策
POLICY_VECTOR_OFF = 0x1B8
POLICY_EFFECT_OFF = 0x111
POLICY_STEP = 0x154
POLICY_COUNT_BYTES = 0x2000
POLICY_EFFECT_LEVY = 11
POLICY_EFFECT_STAND_MAIN = 12
POLICY_EFFECT_STAND_BRANCH = 45

# 城池设施
FACILITY_OFF = 0xBC
FACILITY_SLOTS = 7
FACILITY_EFFECT8 = 0xDC   # 最大领民兵 F8
FACILITY_EFFECT9 = 0xDE   # 最大常备兵 F9
FACILITY_READ_SIZE = 0xE0

# 城种：manager+0xF8 的表里序号 0..6 是本城，7/8 是分城。
MAIN_CASTLE_KINDS = 7


def _base_rel(base, absolute_at_40000):
    return base + (absolute_at_40000 - 0x40000)


def find_table(pm):
    """签名扫描定位城池表：连续 >=50 条、步长 0x2E4C、首 dword 同 vtable。"""
    vt = pm.module_base() + CASTLE_VT_RVA
    hits = pm.find_pattern(struct.pack("<I", vt), min_run=CASTLE_MIN_RUN,
                           stride=CASTLE_STEP, limit=1)
    return hits[0] if hits else 0


def _name_from_ptr(pm, name_ptr, base):
    if not name_ptr:
        return ""
    head = pm.read(name_ptr, 4)
    if not head or struct.unpack("<I", head)[0] != base + NAME_VT_RVA:
        return ""
    raw = pm.read(name_ptr + 4, 24)
    return koei_decode(raw.split(b"\0")[0]) if raw else ""


class CastleResolver:
    """把「所在据点对象」解析成城池名 / 城池对象指针。"""

    def __init__(self, pm):
        self.pm = pm
        self.base = pm.module_base()
        self._castle_name = {}      # 城池对象 -> 城名
        self._obj_cache = {}        # 对象 -> 读到的字节块
        self._resolve_cache = {}    # 据点对象 -> 城名
        self._resolve_ptr_cache = {}  # 据点对象 -> 城池对象

    # ---- 读内存的小工具 ----
    def _read(self, addr, size):
        if not addr or not (0x10000 <= addr < 0x7FFF0000):
            return None
        try:
            return self.pm.read(addr, size)
        except Exception:
            return None

    def _block(self, addr, size=0x200):
        key = (addr, size)
        if key not in self._obj_cache:
            self._obj_cache[key] = self._read(addr, size)
        return self._obj_cache[key]

    def _vtable(self, addr):
        d = self._read(addr, 4)
        return struct.unpack("<I", d)[0] if d else 0

    def _name_of(self, name_ptr):
        d = self._read(name_ptr, 4)
        if not d or struct.unpack("<I", d)[0] != self.base + NAME_VT_RVA:
            return ""
        raw = self._read(name_ptr + 4, 24)
        return koei_decode(raw.split(b"\0")[0]) if raw else ""

    def castle_name(self, castle_ptr):
        if not castle_ptr:
            return ""
        if castle_ptr in self._castle_name:
            return self._castle_name[castle_ptr]
        nm = ""
        d = self._read(castle_ptr, 0x90)
        if d and struct.unpack_from("<I", d, 0)[0] == self.base + CASTLE_VT_RVA:
            p = struct.unpack_from("<I", d, 0x8C)[0]
            nm = self._name_of(p)
        self._castle_name[castle_ptr] = nm
        return nm

    def _unit_castle_ptr(self, obj):
        """部队对象 -> 正式所属据点。

        1542 实测（「部隊情報」截图核对）：+0x38 才是「所属據點」，
        如本泉寺蓮悟隊 +0x38=中村御所、+0x7C/+0x04=新山城（目标是新山城）。
        旧逻辑把 +0x38 当目标、把 +0x7C/+0x04 当所属，出征部队会显示错城。
        +0x11C/+0x7C/+0x04 多数时候是目标城的副本（可能为 0），不能当所属。
        """
        d = self._block(obj, 0x120)
        if not d:
            return 0
        if len(d) >= 0x3C:
            p = struct.unpack_from("<I", d, 0x38)[0]
            if self.castle_name(p):
                return p
        return 0

    def _unit_castle(self, obj):
        return self.castle_name(self._unit_castle_ptr(obj))

    def _corps_castle_ptr(self, obj):
        """命令/行动对象 -> 军团 +0x18 的正式所属据点。

        只认命令对象的固定字段 +0x10 / +0x14（两者同值），不能全对象乱扫：
        这种对象里面还可能嵌着别的军团/城池指针。1542 实测，普通军团
        vtable=base+0xB47108，而「大名直轄軍團」是 vtable=base+0xB47218；
        不认后者会让 12 个移动中的武将（如河尻秀隆）显示城名错/空。
        修好后河尻秀隆 → 军团 +0x18 = 日野山城。
        """
        d = self._block(obj, 0x200)
        if not d:
            return 0
        corps_vts = (self.base + CORPS_VT_RVA,
                     self.base + DAIMYO_CORPS_VT_RVA)
        for off in (0x10, 0x14):
            if len(d) < off + 4:
                continue
            p = struct.unpack_from("<I", d, off)[0]
            if self._vtable(p) not in corps_vts:
                continue
            cd = self._read(p, 0x1C)
            if cd:
                cp = struct.unpack_from("<I", cd, 0x18)[0]
                if self.castle_name(cp):
                    return cp
        return 0

    def _corps_castle(self, obj):
        return self.castle_name(self._corps_castle_ptr(obj))

    def resolve(self, ptr):
        """所在据点对象指针 -> 所属城池名（取不到返回 ""）。"""
        if not ptr:
            return ""
        if ptr in self._resolve_cache:
            return self._resolve_cache[ptr]
        nm = ""
        try:
            vt = self._vtable(ptr)
            if vt == self.base + CASTLE_VT_RVA:
                nm = self.castle_name(ptr)
            elif vt == self.base + UNIT_VT_RVA:
                nm = self._unit_castle(ptr)
            else:
                nm = self._corps_castle(ptr)
        except Exception:
            nm = ""
        self._resolve_cache[ptr] = nm
        return nm

    def resolve_ptr(self, ptr):
        """所在据点对象指针 -> 正式的城池对象指针（取不到返回 0）。

        与 resolve() 同一套判断：在城直接返回指针；部队取出发城；命令取
        军团 +0x18 的城池。只是这里保留指针身份，不丢失同名城池的区别。
        """
        if not ptr:
            return 0
        if ptr in self._resolve_ptr_cache:
            return self._resolve_ptr_cache[ptr]
        out = 0
        try:
            vt = self._vtable(ptr)
            if vt == self.base + CASTLE_VT_RVA:
                out = ptr if self.castle_name(ptr) else 0
            elif vt == self.base + UNIT_VT_RVA:
                out = self._unit_castle_ptr(ptr)
            else:
                out = self._corps_castle_ptr(ptr)
        except Exception:
            out = 0
        self._resolve_ptr_cache[ptr] = out
        return out


# ---------------------------------------------------------------------------
# 城池表读取：基础数值 + 设施/政策修正
# ---------------------------------------------------------------------------

def _read_policies(pm, base, mgr):
    """读 85 条政策定义：[(idx, name, e11, e12, e45)]。"""
    if not mgr:
        return []
    beg = pm.u32(mgr + POLICY_VECTOR_OFF)
    end = pm.u32(mgr + POLICY_VECTOR_OFF + 4)
    if not beg or not end or end <= beg or end - beg > POLICY_COUNT_BYTES:
        return []
    out = []
    for pi in range((end - beg) // 4):
        p = pm.u32(beg + pi * 4)
        if not p:
            continue
        d = pm.read(p, POLICY_STEP)
        if not d or len(d) < POLICY_STEP:
            continue
        nm = koei_decode(d[4:80].split(b"\0")[0])
        e11, e12, e45 = (struct.unpack_from("<b", d,
                                            POLICY_EFFECT_OFF + i)[0]
                         for i in (POLICY_EFFECT_LEVY,
                                   POLICY_EFFECT_STAND_MAIN,
                                   POLICY_EFFECT_STAND_BRANCH))
        out.append((pi, nm, e11, e12, e45))
    return out


def _read_facility_mods(pm, rec):
    """7 个城郭施設对象 -> (F8, F9, [(施設名, v8, v9)])。"""
    f8 = f9 = 0
    detail = []
    for j in range(FACILITY_SLOTS):
        p = pm.u32(rec + FACILITY_OFF + j * 4)
        if not p:
            continue
        d = pm.read(p, FACILITY_READ_SIZE)
        if not d or len(d) < FACILITY_READ_SIZE:
            continue
        nm = koei_decode(d[4:60].split(b"\0")[0])
        v8 = struct.unpack_from("<h", d, FACILITY_EFFECT8)[0]
        v9 = struct.unpack_from("<h", d, FACILITY_EFFECT9)[0]
        f8 += v8
        f9 += v9
        if v8 or v9:
            detail.append((nm, v8, v9))
    return f8, f9, detail


def _read_main_objs(pm, mgr):
    """manager+0xF8 的城种表里，前 7 个对象 = 本城（0..6）。"""
    if not mgr:
        return set()
    tbl = pm.u32(mgr + 0xF8)
    if not tbl:
        return set()
    return {pm.u32(tbl + i * 4) for i in range(MAIN_CASTLE_KINDS)}


def read_all(pm, table, force_idx_of):
    """从城池表读取全部有名字、人口>0 的城池（含最大兵数修正）。

    返回 dict 列表；`id` 是城池表槽位号（字符串，UI 当 Treeview iid 用），
    `idx` 是同值的 int，`addr` 是这次的城池对象地址。
    """
    base = pm.module_base()
    vt = base + CASTLE_VT_RVA
    name_vt = base + NAME_VT_RVA
    mgr = pm.u32(_base_rel(base, POLICY_MGR_ABS))
    policies = _read_policies(pm, base, mgr)
    main_objs = _read_main_objs(pm, mgr)
    g1 = pm.u32(_base_rel(base, GLOBAL_DIV_NUM_ABS)) or 1
    g2 = pm.u32(_base_rel(base, GLOBAL_DIV_DEN_ABS)) or 6
    standk = pm.u32(_base_rel(base, GLOBAL_STAND_ABS)) or 4
    pol_cache = {}
    out = []
    for i in range(CASTLE_COUNT):
        rec = table + i * CASTLE_STEP
        d = pm.read(rec, CASTLE_STEP)
        if not d or struct.unpack_from("<I", d, 0)[0] != vt:
            break
        try:
            p = struct.unpack_from("<I", d, 0x8C)[0]
            if not p or struct.unpack("<I", pm.read(p, 4))[0] != name_vt:
                continue
            nm = koei_decode(pm.read(p + 4, 24).split(b"\0")[0])
            pop = struct.unpack_from("<I", d, 0xA4)[0]
            if not nm or pop <= 0:
                continue
            commercial, koku, barrack, cmax, kmax, bmax = struct.unpack_from(
                "<6H", d, 0xA8)
            loyalty = struct.unpack_from("<b", d, 0xBA)[0]
            current_soldiers = struct.unpack_from("<H", d, 0x18)[0]
            f8, f9, fdetail = _read_facility_mods(pm, rec)

            force_ptr = struct.unpack_from("<I", d, 0x14)[0]
            fid = force_idx_of(force_ptr) if force_ptr else 0
            if force_ptr not in pol_cache:
                eff = pm.u32(force_ptr + 0x20) if force_ptr else 0
                sums = [0, 0, 0]
                if eff:
                    for pi, _nm, e11, e12, e45 in policies:
                        bit = (pm.u32(eff + 0x34 + (pi // 32) * 4)
                               >> (pi % 32)) & 1
                        if bit:
                            sums[0] += e11
                            sums[1] += e12
                            sums[2] += e45
                pol_cache[force_ptr] = sums
            p11, p12, p45 = pol_cache[force_ptr]

            node = pm.u32(rec + 0x94)
            obj = pm.u32(node + 4) if node else 0
            is_main = obj in main_objs
            p_stand = p12 if is_main else p45
            levy_base = ((pop * g1 // g2) * loyalty) // 100
            standing_base = (standk * barrack) // 2
            max_levy = levy_base * (f8 + 10 * (p11 + 10)) // 100
            max_standing = standing_base * (100 + f9 + 10 * p_stand) // 100
            out.append({
                "id": str(i), "idx": i, "addr": rec,
                "name": nm, "kind": "本城" if is_main else "分城",
                "is_main": is_main, "force": fid,
                "population": pop,
                "current_soldiers": current_soldiers,
                "loyalty": loyalty,
                "commercial": commercial, "koku": koku, "barrack": barrack,
                "commercial_max": cmax, "koku_max": kmax,
                "barrack_max": bmax,
                "max_levy": max_levy, "max_standing": max_standing,
                "troops": max_levy + max_standing,
                "levy_base": levy_base, "standing_base": standing_base,
                "facility_mods": (f8, f9),
                "facility_detail": fdetail,
                "policy_mods": (p11, p12, p45),
                "standing_policy_index": (12 if is_main else 45),
                "policy_mod_stand": p_stand,
            })
        except Exception:
            pass
    return out
