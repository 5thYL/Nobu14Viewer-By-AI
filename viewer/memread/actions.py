# -*- coding: utf-8 -*-
"""武将当前行为（「命令」列）读取。

2026-12 实测（1543 年存档、NOBU14PK.exe）：

  武将记录 +0xB0  u32  当前「命令」任务对象指针（无任务时为 0）

任务对象 `+0x00` 是 vtable；vtable 第 9 个虚函数（`+0x24`）返回该任务的
命令编号。函数体很短，或者 `mov eax, id; ret`，或者（编号 0）`xor eax,eax; ret`。
命令编号用于映射游戏「命令」列文字（通用文字表在模块 base + 0xC95DE8）。
其中编号 10 的字面是分类名「謀略」，但实机「命令」列对 0xB04618 任务
（三好康長）显示「懷柔」，所以 10 → 怀柔。1543 年当前存档已实际核对
14 类任务的 vtable RVA 记在 `TASK_VT_LABEL_RVA`，作为虚函数读取失败
时的兜底。查看器内统一用简体：營造→营造、建設→建设、密談→密谈 等。

另外两种非任务对象状态：

  · `state == 5`（所在=任務中）：武将的所在指针是一个命令节点，节点 +0x10/+0x14 是行军对象
    （vtable 与军团相同）。行军对象 +0x18 = 出发城，+0x0C → 目标据点对象，其 +0x18 = 目标城。
      目标城 ≠ 出发城 → 游戏命令列「移動」→ 显示「去<城名>」；
      目标城 = 出发城 → 做完任务回本城 →「返回」。
    （2026-12-20 实测 56 人全部解出；松永久秀等 3 人 備中高松城 → 吉田郡山城，与游戏一致。
      旧版用节点 +0x80 判断是错的：那是树的另一个节点，偶尔碰巧指向城。）
  · `state == 4`（部队对象）：没有任务时，部队对象的 `+0x11C/+0x7C/+0x04`
    是目标城（见 castles.py），有目标时记作「去<城名>」。

只读，不修改游戏内存。
"""

import struct

from . import castles as castles_mod
from .textcodec import decode as koei_decode

OFF_TASK = 0xB0             # 武将记录里的当前任务对象指针
TASK_ID_SLOT = 9            # 任务对象 vtable 第 9 个虚函数返回命令编号
COMMAND_LABEL_TABLE_RVA = 0xC95DE8   # 模块 .data 中的文字表（指针数组）
STATE_UNIT = 4
STATE_COMMAND = 5
PARTY_OFF_TARGET = 0x0C     # 行军对象 → 目标据点对象
PARTY_OFF_ORIGIN = 0x18     # 行军对象 → 出发城
TARGET_OFF_CASTLE = 0x18    # 目标据点对象 → 城池对象

# 任务对象 vtable 实测 RVA → 游戏「命令」列文字（繁体转简体）。
# 这个兜底表记录了 1543 年 2 月实际核对过的 14 个任务类。
TASK_VT_LABEL_RVA = {
    0xB04130: "筑城",
    0xB041C0: "侦察",
    0xB04248: "工作",
    0xB042C8: "朝廷",
    0xB04350: "更改",
    0xB043E0: "巡察",
    0xB04468: "改修",
    0xB044F8: "扩张",
    0xB04588: "建设",
    0xB04618: "怀柔",
    0xB04698: "密谈",
    0xB04720: "修缮",
    0xB47188: "营造",
    0xB47298: "修复",
}

# 游戏命令编号 → 文字（来自 0xC95DE8 文字表的实测解码，只列到命令部分）。
COMMAND_ID_LABELS = {
    0: "营造", 1: "修复", 2: "交易", 3: "侦察", 4: "巡察",
    5: "举用", 6: "返回", 7: "移动", 8: "建设", 9: "修缮",
    # 10 在通用文字表里是「謀略」（分类），但实机「命令」列对 0xB04618
    # 任务（三好康長 刚下令）显示「懷柔」——以实机为准，不能直接拿分类名。
    10: "怀柔", 11: "工作", 12: "扩张", 13: "更改", 14: "筑城",
    15: "改修", 16: "密谈", 17: "朝廷", 18: "军粮", 19: "继续",
    20: "街町", 21: "资金", 22: "募款", 23: "解体", 24: "撤退",
    25: "迎击", 26: "出征",
}


def _read_command_id(pm, vtable):
    """从任务对象 vtable 第 9 个虚函数读命令编号。

    只接受很短的固定形态：`B8 imm32 C3`（mov eax, imm; ret）或
    `31/33 C0 C3`（xor eax, eax; ret = 编号 0）。形态不对返回 None，
    不猜、不扫描别的东西。
    """
    try:
        fn = pm.u32(vtable + TASK_ID_SLOT * 4)
        code = pm.read(fn, 8) if fn else None
    except Exception:
        return None
    if not code or len(code) < 3:
        return None
    if code[0] == 0xB8 and len(code) >= 6 and code[5] == 0xC3:
        return struct.unpack_from("<I", code, 1)[0]
    if code[:3] in (b"\x31\xc0\xc3", b"\x33\xc0\xc3"):
        return 0
    return None


def _label_from_table(pm, command_id):
    """从游戏文字表读命令文字（繁体）——仅作备用；失败返回空字符串。"""
    try:
        ptr = pm.u32(pm.module_base() + COMMAND_LABEL_TABLE_RVA
                     + command_id * 4)
        raw = pm.read(ptr, 80) if ptr else None
    except Exception:
        return ""
    if not raw:
        return ""
    try:
        return koei_decode(raw.split(b"\0")[0]) or ""
    except Exception:
        return ""


class ActionResolver:
    """把武将记录解析成「当前行为」文字（简体，取不到返回空串）。"""

    def __init__(self, pm, castles):
        self.pm = pm
        self.castles = castles
        self.base = pm.module_base()
        self._vtable_cache = {}

    def _task_label(self, vtable):
        """vtable → 简体当前行为；解析不了返回空串（不返回错文字）。"""
        if vtable in self._vtable_cache:
            return self._vtable_cache[vtable]
        label = ""
        cid = _read_command_id(self.pm, vtable)
        if cid is not None:
            label = COMMAND_ID_LABELS.get(cid, "")
            if not label:
                # 未知编号：退回游戏文字表（繁体原文），总比留空好。
                label = _label_from_table(self.pm, cid)
        if not label:
            label = TASK_VT_LABEL_RVA.get(vtable - self.base, "")
        self._vtable_cache[vtable] = label
        return label

    def _command_target_name(self, loc_ptr):
        """state5 命令节点 → 移动目标城名；返回本城（目标 = 出发城）或解不出时为空串。"""
        if not loc_ptr:
            return ""
        try:
            d = self.pm.read(loc_ptr, 0x18)
            if not d or len(d) < 0x18:
                return ""
            corps_vts = (self.base + castles_mod.CORPS_VT_RVA, self.base + castles_mod.DAIMYO_CORPS_VT_RVA)
            party = 0
            for off in (0x10, 0x14):
                p = struct.unpack_from("<I", d, off)[0]
                if p and self.castles._vtable(p) in corps_vts:
                    party = p
                    break
            if not party:
                return ""
            pd = self.pm.read(party, 0x1C)
            tgt = struct.unpack_from("<I", pd, PARTY_OFF_TARGET)[0]
            org = struct.unpack_from("<I", pd, PARTY_OFF_ORIGIN)[0]
            if tgt < 0x10000:
                return ""
            dst = self.pm.u32(tgt + TARGET_OFF_CASTLE)
        except Exception:
            return ""
        if not dst or dst == org:
            return ""
        return self.castles.castle_name(dst)

    def _unit_target_name(self, loc_ptr):
        """部队对象 → 目标城名（+0x11C / 0x7C / 0x04，空则试下一个）。"""
        if not loc_ptr:
            return ""
        try:
            d = self.pm.read(loc_ptr, 0x120)
        except Exception:
            d = None
        if not d or len(d) < 0x08:
            return ""
        for off in (0x11C, 0x7C, 0x04):
            if len(d) < off + 4:
                continue
            ptr = struct.unpack_from("<I", d, off)[0]
            if not ptr:
                continue
            name = self.castles.castle_name(ptr)
            if name:
                return name
        return ""

    def action_of(self, o):
        """返回该武将的「当前行为」显示文字；无则空串。"""
        if not o or o.get("blank"):
            return ""
        try:
            task = self.pm.u32(o["addr"] + OFF_TASK)
        except Exception:
            task = 0
        if task:
            try:
                vtable = self.pm.u32(task)
            except Exception:
                vtable = 0
            label = self._task_label(vtable) if vtable else ""
            if label:
                return label
        state = o.get("state")
        if state == STATE_COMMAND:
            # state5（所在=任務中）有两种：「移動」（去别的城）与「返回」（回本城）。
            # 移動显示成「去<城名>」（用户要求），调度按目的地判断。
            target = self._command_target_name(o.get("loc_ptr", 0))
            if target:
                return "去" + target
            return "返回"
        if state == STATE_UNIT:
            # 有任务时上面已经返回了命令文字（与游戏「命令」列一致），
            # 没有任务才看部队目标城；游戏命令列文字是「去<城名>」。
            target = self._unit_target_name(o.get("loc_ptr", 0))
            if target:
                return "去" + target
        return ""
