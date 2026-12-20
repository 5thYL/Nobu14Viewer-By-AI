# -*- coding: utf-8 -*-
"""表格列规格与标记符号。

所有页面共用同一份定义，保证表头/列宽/对齐一致。
"""

OFFICER_COLS = ("name", "lead", "valor", "intel", "politics",
                "growth", "tactic", "service", "corps", "castle", "action")

OFFICER_HEADS = {"name": "武将", "lead": "统率", "valor": "武勇",
                 "intel": "智略", "politics": "政治",
                 "growth": "成长类型", "tactic": "战法",
                 "service": "登场", "corps": "势力", "castle": "所属城池",
                 "action": "命令"}

# 列宽按「最大可能数据的实测像素 + 留白」定：
#   武将名 96 / 数值 / 成长类型 112 / 战法 64 / 登场 44 /
#   势力 80 / 所属城池 80 / 命令 108 / 标记 27，各加 ~20px 余量。
OFFICER_WIDTHS = {"name": 120, "lead": 68, "valor": 68, "intel": 68,
                  "politics": 68, "growth": 136, "tactic": 88,
                  "service": 68, "corps": 104, "castle": 104,
                  "action": 128}

OFFICER_ANCHORS = {"name": "w", "growth": "center", "tactic": "center",
                   "corps": "w", "castle": "w", "action": "w"}

COMBO_COLS = ("name", "cond", "lead", "valor", "intel", "politics",
              "growth", "tactic", "service", "corps", "castle", "action",
              "mark")

COMBO_HEADS = {"name": "名称", "cond": "条件 / 说明", "lead": "统率",
               "valor": "武勇", "intel": "智略", "politics": "政治",
               "growth": "成长类型", "tactic": "战法", "service": "登场",
               "corps": "势力", "castle": "所属城池", "action": "命令",
               "mark": "标记"}

# combo 的「名称」列还要放分段标题（最长「━━ 拥有此成长类型的武将（2362）━━」≈272px），
# 「条件 / 说明」列最长条件串 ≈292px，所以这两列单独放宽。
COMBO_WIDTHS = {"name": 286, "cond": 312, "lead": 68, "valor": 68,
                "intel": 68, "politics": 68, "growth": 136,
                "tactic": 88, "service": 68, "corps": 104,
                "castle": 104, "action": 128, "mark": 46}

COMBO_ANCHORS = {"name": "w", "cond": "w", "corps": "w", "castle": "w",
                 "action": "w"}

# 四维成长经验只读原值：officers 记录 +0xF4 起 4 个 u16，原值 = 成长×100 + 经验余数。
# UI 不单独列这四项，而是合并进「统率/武勇/智略/政治」的属性单元格：
#   基准：82(+¹³)（上标小字，仅标记），当前：95。
STAT_BASE_COLS = ("lead", "valor", "intel", "politics")
GROWTH_EXP_COLS = ("lead_exp", "valor_exp", "intel_exp", "politics_exp")
STAT_EXP_PAIRS = tuple(zip(STAT_BASE_COLS, GROWTH_EXP_COLS))

LIST_COLS = OFFICER_COLS + ("mark",)

LIST_HEADS = dict(OFFICER_HEADS, mark="标记")

LIST_WIDTHS = dict(OFFICER_WIDTHS, mark=46)

LIST_ANCHORS = dict(OFFICER_ANCHORS, mark="center")

MARK_ON = "☑"

MARK_OFF = "☐"
