# -*- coding: utf-8 -*-
"""四维「成长经验」采集 + 基准/当前属性开关的回归测试。

数据：officer +0xF4 起四个 u16（统/武/智/政），原值 = 成长*100 + 经验余数。
界面：不再单列展示，而是并入统率/武勇/智略/政治四个属性单元格。
· 基准：82(+¹³) —— 括号内上标小字是成长，排序仍按括号前的 82。
· 当前：95 = 82 + 13。
"""

import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
sys.path.insert(0, ROOT)
sys.stdout.reconfigure(encoding="utf-8", errors="replace")

import app as A
from snapshot_mode import SnapshotGame
from ui.columns import (LIST_COLS, LIST_WIDTHS, COMBO_WIDTHS,
                        GROWTH_EXP_COLS, STAT_BASE_COLS)

SUP = str.maketrans("0123456789", "⁰¹²³⁴⁵⁶⁷⁸⁹")


def shown(base, growth):
    return "%s(+%s)" % (base, str(growth).translate(SUP))


def head_int(value):
    return int(str(value).split("(", 1)[0])


def main():
    bad = 0

    def check(cond, label):
        nonlocal bad
        print("%s %s" % ("ok" if cond else "FAIL", label))
        if not cond:
            bad += 1

    g = SnapshotGame()
    offs = g.officers()
    by_name = {o["name"]: o for o in offs if not o.get("blank")}
    sun = by_name.get("松永久秀")
    check(sun is not None, "松永久秀 exists in snapshot")
    if sun is not None:
        check((sun.get("lead_exp"), sun.get("valor_exp"),
               sun.get("intel_exp"), sun.get("politics_exp"))
              == (1308, 1673, 1594, 1050),
              "松永久秀 growth exp = 1308/1673/1594/1050")
        check(sun["lead"] + sun["lead_exp"] // 100 == 95
              and sun["valor"] + sun["valor_exp"] // 100 == 83
              and sun["intel"] + sun["intel_exp"] // 100 == 108
              and sun["politics"] + sun["politics_exp"] // 100 == 100,
              "raw stat + exp//100 equals game 成长页 統率95/武勇83/智略108/政治100")
        check(sun["lead_exp"] % 100 == 8 and sun["valor_exp"] % 100 == 73
              and sun["intel_exp"] % 100 == 94
              and sun["politics_exp"] % 100 == 50,
              "exp%100 equals shown 經驗 8/73/94/50")

    nonblank = [o for o in offs if not o.get("blank")]
    check(all(isinstance(o.get(k), int) and 0 <= o.get(k) <= 2000
              for o in nonblank for k in GROWTH_EXP_COLS),
          "all 2362 nonblank officers carry four valid exp ints")

    # 不再有独立成长经验列；LIST_COLS 回到 12 列。
    check(len(LIST_COLS) == 12
          and not any(k in LIST_COLS for k in GROWTH_EXP_COLS)
          and "action" in LIST_COLS and "mark" in LIST_COLS,
          "no standalone growth-exp columns: LIST_COLS is the normal 12")
    check(sum(LIST_WIDTHS.values()) <= 1548
          and sum(COMBO_WIDTHS.values()) <= 1548,
          "widened stat columns still fit the 1580px window (LIST/COMBO)")

    orig_game = A.Game
    A.Game = lambda: SnapshotGame()
    r = None
    try:
        r = A.App()
        r.withdraw()
        r.update()
        # 等掉 App 初始化时 after(200, refresh) 的自动刷新，否则测试中段它
        # 会突然触发并把 sort_stack/filters 清空（不是本次功能的问题）。
        import time
        time.sleep(0.35)
        r.update()
        r.refresh()
        r.update()
        r._on_tab("list")
        r.update()
        cols = list(r.tbl_list._cols)
        check(cols == list(LIST_COLS), "main list uses plain LIST_COLS")
        check(r.stat_mode == "base", "stat mode defaults to 基准")
        addr = str(sun["addr"]) if sun else ""
        i = cols.index("lead")
        vals = list(r.tbl_list.item(addr, "values"))
        check(tuple(vals[i:i + 4]) == (
            shown(82, 13), shown(67, 16), shown(93, 15), shown(90, 10)),
            "基准 shows 82(+¹³) / 67(+¹⁶) / 93(+¹⁵) / 90(+¹⁰) with superscript")
        check(vals[i + 4] == "梟雄型" and vals[i + 7] == "松永家",
              "neighbouring columns kept their positions after merge")
        check("82(+¹³)" in r._filter_universe("lead"),
              "filter universe uses the displayed 基准 text")

        # 基准排序：按 82，不能把括号里的 +13 混进数值。
        r.tbl_list.sort_stack = [("lead", True)]
        r.tbl_list.apply_sort()
        r.update()
        nums = [head_int(r.tbl_list.item(k, "values")[i])
                for k in r.tbl_list.get_children()]
        check(nums == sorted(nums, reverse=True),
              "基准 sorts by the prefix base number (82), not the whole string")
        check(any("(" in r.tbl_list.item(k, "values")[i]
                  for k in r.tbl_list.get_children()),
              "基准 still shows growth annotation after sorting")

        # 切到当前：显示 82+13=95，排序也按 95。
        r.stat_mode = "base"
        r.tbl_list.filters["lead"] = {shown(82, 13)}
        r._set_stat_mode("current")
        r.update()
        vals = list(r.tbl_list.item(addr, "values"))
        check(tuple(vals[i:i + 4]) == ("95", "83", "108", "100"),
              "当前 shows 95/83/108/100 for 松永久秀")
        check("lead" not in r.tbl_list.filters,
              "切换模式清掉旧的属性列筛选，避免旧字符串全部失配")
        check("95" in r._filter_universe("lead"),
              "filter universe follows current-mode display")
        nums = [head_int(r.tbl_list.item(k, "values")[i])
                for k in r.tbl_list.get_children()]
        check(nums == sorted(nums, reverse=True),
              "当前 sorts by the shown current value 95")
        check(r.stat_buttons["current"].cget("bg") != r.stat_buttons["base"].cget("bg"),
              "toggle highlights the selected 当前 button")

        # 切回基准：恢复 82(+¹³) 与按 82 排序。
        r._set_stat_mode("base")
        r.update()
        vals = list(r.tbl_list.item(addr, "values"))
        check(vals[i] == shown(82, 13), "switching back restores 基准 text")
        check(r.stat_mode == "base", "stat_mode is back to base")

        # 详情标题和 combo 表也走同一个 _stat_cells。
        r.show_officer(r._by_idx[sun["idx"]])
        r.update()
        check(shown(82, 13) in r.lbl_of_title.cget("text"),
              "officer detail title uses the same merged stat text")
        combo = list(r.tbl_officer._cols)
        ci = combo.index("lead")
        for iid in r.tbl_officer.get_children():
            if iid.startswith("o"):
                addr2 = int(iid[1:])
                oo = next((x for x in r.offs if x["addr"] == addr2), None)
                if oo is not None:
                    cv = list(r.tbl_officer.item(iid, "values"))
                    check(tuple(cv[ci:ci + 4]) == r._stat_cells(oo),
                          "detail combo officer rows use merged stat text")
                break

        # 配队/部署成员也一起展示（同一个 helper）。
        tm = r._team_current()
        old = list(tm.get("members", []))
        tm["members"] = [sun["idx"]]
        r._team_refresh_members()
        r.update()
        tw = r.tbl_team_members
        tc = list(tw._cols)
        tv = list(tw.item(tw.get_children()[0], "values"))
        check(tv[tc.index("lead")] == shown(82, 13),
              "team member table also shows 82(+¹³)")
        tm["members"] = old
        r._team_refresh_members()
    finally:
        if r is not None:
            r.destroy()
        A.Game = orig_game

    print("bad=%d" % bad)
    return 0 if bad == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
