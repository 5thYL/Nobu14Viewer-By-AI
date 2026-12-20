# -*- coding: utf-8 -*-
"""核对两套采集实现里的内存偏移是否一致（离线，不连游戏）。

Python 采集端（viewer/memread/*.py）和 WPF 版（src/Nobu14Viewer/Data/LiveGame.cs）各写了一份偏移常量。
改了一边忘了另一边，在线对比（compare_live.py）只有开着游戏才发现；这里每次 build 都核对。

用法：python -I tools/check_offsets.py        （不一致时退出码 1）
新增偏移时：两边都加常量，再在 PAIRS 里登记一行。
"""
import os
import re
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))

# (Python 模块, Python 常量, C# 常量)
PAIRS = [
    ("officers", "STEP", "Step"), ("officers", "OFF_FORCE", "OffForce"), ("officers", "OFF_STATS", "OffStats"),
    ("officers", "OFF_BIRTH", "OffBirth"), ("officers", "OFF_DEBUT", "OffDebut"), ("officers", "OFF_DEATH", "OffDeath"),
    ("officers", "OFF_STATE", "OffState"), ("officers", "OFF_SERVICE", "OffService"),
    ("officers", "OFF_EXTRA_FLAG", "OffExtra"), ("officers", "OFF_APPEAR_STATUS", "OffAppear"),
    ("officers", "OFF_DAIMYO_FLAG", "OffDaimyo"), ("officers", "OFF_GROWTH", "OffGrowth"),
    ("officers", "OFF_GROWTH_EXP", "OffGrowthExp"), ("officers", "OFF_LOCATION", "OffLocation"),
    ("officers", "OFF_TACTIC_LINK", "OffTacticLink"), ("actions", "OFF_TASK", "OffTask"),
    ("officers", "TACTIC_STEP", "TacticStep"), ("officers", "TACTIC_COUNT", "TacticCount"),
    ("officers", "TACTIC_VT_RVA", "TacticVtRva"),
    ("forces", "STEP", "ForceStep"), ("forces", "COUNT", "ForceCount"), ("forces", "VTABLE_RVA", "ForceVtRva"),
    ("castles", "CASTLE_VT_RVA", "CastleVtRva"), ("castles", "NAME_VT_RVA", "NameVtRva"),
    ("castles", "UNIT_VT_RVA", "UnitVtRva"), ("castles", "CORPS_VT_RVA", "CorpsVtRva"),
    ("castles", "DAIMYO_CORPS_VT_RVA", "DaimyoCorpsVtRva"), ("castles", "CASTLE_STEP", "CastleStep"),
    ("castles", "CASTLE_COUNT", "CastleCount"), ("castles", "POLICY_MGR_ABS", "PolicyMgrAbs"),
    ("castles", "GLOBAL_DIV_NUM_ABS", "GDivNumAbs"), ("castles", "GLOBAL_DIV_DEN_ABS", "GDivDenAbs"),
    ("castles", "GLOBAL_STAND_ABS", "GStandAbs"),
    ("kokujin", "STEP", "KStep"), ("kokujin", "COUNT", "KCount"), ("kokujin", "OFF_HEAD", "KOffHead"),
    ("kokujin", "OFF_NAME", "KOffName"), ("kokujin", "_FORCE_TO_TABLE", "KForceToTable"),
    ("actions", "COMMAND_LABEL_TABLE_RVA", "CommandLabelRva"),
    ("actions", "PARTY_OFF_TARGET", "PartyOffTarget"), ("actions", "PARTY_OFF_ORIGIN", "PartyOffOrigin"),
    ("actions", "TARGET_OFF_CASTLE", "TargetOffCastle"),
]

NUM = r"(0x[0-9A-Fa-f]+|\d+)"


def py_consts(module):
    src = open(os.path.join(ROOT, "viewer", "memread", module + ".py"), encoding="utf-8").read()
    return {m.group(1): int(m.group(2), 0) for m in re.finditer(r"^([A-Z_][A-Z_0-9]*)\s*=\s*" + NUM + r"\b", src, re.M)}


def cs_consts():
    src = open(os.path.join(ROOT, "src", "Nobu14Viewer", "Data", "LiveGame.cs"), encoding="utf-8-sig").read()
    out = {}
    for decl in re.finditer(r"\bconst\s+(?:int|long|uint)\s+([^;]+);", src):
        for m in re.finditer(r"(\w+)\s*=\s*" + NUM + r"\b", decl.group(1)):
            out[m.group(1)] = int(m.group(2), 0)
    return out


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    cs = cs_consts()
    py = {}
    bad = []
    for mod, pn, cn in PAIRS:
        py.setdefault(mod, py_consts(mod))
        a, b = py[mod].get(pn), cs.get(cn)
        if a is None or b is None:
            bad.append(f"{mod}.{pn} / {cn}: {'Python' if a is None else 'C#'} 里找不到")
        elif a != b:
            bad.append(f"{mod}.{pn} = 0x{a:X}  ≠  {cn} = 0x{b:X}")
    print(f"偏移核对：{len(PAIRS)} 项，不一致 {len(bad)} 项")
    for x in bad:
        print("  " + x)
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
