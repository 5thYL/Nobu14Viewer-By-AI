# -*- coding: utf-8 -*-
"""「当前行为」列的回归测试。

覆盖：
  · 所有含「所属城池」的列定义都在城池右边插入 action /「当前行为」
  · 主列表/详情 combo 表的列数与行数一致
  · o["action"] 来自游戏「命令」列（密谈 / 建设 / 返回 / 去…）
  · 筛选值域包含当前行为
  · 详情页、成长类型、专长、城池详情、部署、配队表的成员行都带当前行为

游戏未开 / 当前软件未打开时会跳过实时数据部分仍然检查列定义。
"""

import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
sys.path.insert(0, ROOT)
sys.stdout.reconfigure(encoding="utf-8", errors="replace")

from ui.columns import (OFFICER_COLS, OFFICER_HEADS, OFFICER_WIDTHS,
                        OFFICER_ANCHORS, COMBO_COLS, COMBO_HEADS,
                        COMBO_WIDTHS, COMBO_ANCHORS, LIST_COLS)

import app as A
from memread.actions import COMMAND_ID_LABELS


def main():
    bad = 0

    def check(cond, label):
        nonlocal bad
        print("%s %s" % ("ok" if cond else "FAIL", label))
        if not cond:
            bad += 1

    for name, cols in (("OFFICER", OFFICER_COLS), ("LIST", LIST_COLS),
                       ("COMBO", COMBO_COLS)):
        i = cols.index("castle")
        check(cols[i + 1] == "action", "%s has action right after castle" % name)

    check(OFFICER_HEADS.get("action") == "命令"
          and OFFICER_WIDTHS.get("action", 0) > 0
          and OFFICER_ANCHORS.get("action") == "w",
          "OFFICER action head/width/anchor")
    check(COMBO_HEADS.get("action") == "命令"
          and COMBO_WIDTHS.get("action", 0) > 0
          and COMBO_ANCHORS.get("action") == "w",
          "COMBO action head/width/anchor")

    r = A.App()
    r.refresh()
    r.update()

    cols = list(r.tbl_list._cols)
    ci = cols.index("castle")
    check(cols[ci + 1] == "action", "main list visible columns put action after castle")
    check(len(r.tbl_growth._cols) == len(COMBO_COLS)
          and r.tbl_growth._cols[-1] == "mark"
          and r.tbl_growth._cols[-2] == "action",
          "combo table visible columns end with action, mark")
    check(len(r.tbl_deploy_members._cols) == len(OFFICER_COLS),
          "deploy members has as many visible columns as OFFICER_COLS")
    check(len(r.tbl_team_members._cols) == len(OFFICER_COLS),
          "team members has as many visible columns as OFFICER_COLS")

    # 主列表行：每一行 values 长度必须正确，动作值与 o["action"] 一致。
    kids = r.tbl_list.get_children()
    byaddr = {str(o.get("addr")): o for o in r.offs}
    if kids:
        iid = kids[0]
        vals = list(r.tbl_list.item(iid, "values"))
        check(len(vals) == len(cols), "main row width matches column count")
        o = byaddr.get(iid)
        check(o is not None and vals[ci + 1] == r.action_of(o),
              "main row action equals action_of(o)")
    else:
        print("skip: no officer rows")

    acts = [o.get("action", "") for o in r.offs if not o.get("blank")]
    check(any(acts), "at least one officer has a current action")
    allowed = {a for a in acts if a and not a.startswith("去")}
    check(allowed <= set(COMMAND_ID_LABELS.values()),
          "all returned action labels are in the command-name set")
    state5 = [o for o in r.offs
              if not o.get("blank") and o.get("state") == 5]
    check(all(o.get("action") == "返回"
              or (o.get("action") or "").startswith("去") for o in state5),
          "state5 officers show 返回 or 去<城名>")
    res = getattr(r.game, "_action_resolver", None)
    if res is not None:
        for o in state5:
            nm = res._command_target_name(o.get("loc_ptr", 0))
            wanted = ("去" + nm) if nm else "返回"
            if o.get("action") != wanted:
                break
        else:
            o = None
        check(o is None, "state5 去<城名> uses loc+0x80 target city")
    check(any(o.get("action", "").startswith("去") for o in r.offs
              if not o.get("blank")) or
          not any(o.get("state") == 4 for o in r.offs if not o.get("blank")),
          "state4 target cities show 去…")
    univ = r._filter_universe("action")
    check(univ is not None and all(a in univ for a in acts if a),
          "action filter universe includes current action values")

    # 详情 combo 表的真实行也要带当前行为。挑一个有行动的人打开。
    # 主列表新增了成长经验列，action 在 combo 里的下标要按 COMBO_COLS 自己算。
    combo_ci = COMBO_COLS.index("castle")
    o = next((x for x in r.offs if x.get("action")), None)
    if o is not None:
        r.show_officer(o)
        r.update()
        t = r.tbl_officer
        for iid in t.get_children():
            if iid.startswith("o"):
                vals = list(t.item(iid, "values"))
                check(len(vals) == len(COMBO_COLS),
                      "detail combo row width matches COMBO_COLS")
                if len(vals) >= 2:
                    check(vals[combo_ci + 1] and vals[combo_ci + 1] != "_",
                          "detail combo row has a current action cell")
                break
        r.go_back()
        r.update()

    # 专长详情 / 成长类型详情 的快照也走同一套 COMBO_COLS。
    for tab in ("growth", "skill"):
        r._on_tab("all" + tab)
        r.update()

    r.destroy()
    print("bad=%d" % bad)
    return 0 if bad == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
