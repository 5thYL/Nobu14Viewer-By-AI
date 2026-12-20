# -*- coding: utf-8 -*-
"""UI 细节回归：命令表头 / 启动宽度 / 筛选滚动 / 滚动后双击表头。

覆盖：
  · 「当前行为」表头已改名为「命令」（定义和真实 Treeview 表头）
  · 启动默认宽度从 1480 加宽到 1580（屏幕够宽时）
  · 筛选弹窗滚到底后点筛选项目，滚动位置不能往上跳一点
  · 列表滚下去后选着旧行，再双击表头不能进入旧行详情；仍只触发排序
  · 正常的数据行双击仍可进入详情

用实际 Tk 控件测试滚动与表头区域识别。用法：
    python tests/test_ui_polish.py
"""

import os
import sys
from types import SimpleNamespace

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
sys.path.insert(0, ROOT)
sys.stdout.reconfigure(encoding="utf-8", errors="replace")

import app as A
from ui.filterpopup import FilterPopup
from ui.columns import OFFICER_HEADS, COMBO_HEADS


def main():
    bad = 0

    def check(cond, label):
        nonlocal bad
        print("%s %s" % ("ok" if cond else "FAIL", label))
        if not cond:
            bad += 1

    r = A.App()
    r.update_idletasks()
    sw = r.winfo_screenwidth()
    if sw >= 1660:
        check(r.winfo_width() == 1580, "startup width is 1580 (was 1480 +100)")
    else:
        print("skip: screen too narrow for 1580, actual=%d" % r.winfo_width())
    r.deiconify()
    r.update()

    check(OFFICER_HEADS.get("action") == "命令"
          and COMBO_HEADS.get("action") == "命令",
          "action column heading is now 命令 (not 当前行为)")

    r.refresh()
    r.update()
    r._on_tab("list")
    r.update()
    t = r.tbl_list
    check(t.heading("action", "text").startswith("命令"),
          "actual Treeview heading starts with 命令")
    for name in ("tbl_officer", "tbl_growth", "tbl_skill",
                 "tbl_castle_officers", "tbl_deploy_members",
                 "tbl_team_members"):
        tr = getattr(r, name, None)
        if tr is not None:
            check(tr.heading("action", "text").startswith("命令"),
                  "%s action heading also starts with 命令" % name)
    t.yview_moveto(0.3)
    r.update()
    check(t.yview()[0] > 0, "main list is scrolled after yview_moveto")
    vis = [iid for iid in t.get_children() if t.bbox(iid)]
    check(bool(vis), "has visible rows after scroll")
    if vis:
        # 旧 bug 的触发条件：滚动后 selection 还停在别的行，双击表头。
        t.selection_set(vis[0])
        t.focus(vis[0])
        r.update()
        page_before = r.current_page
        hist_before = len(r._history)
        heading_ev = SimpleNamespace(x=50, y=10, num=1)
        check(not r._row_mouse_event(t, heading_ev),
              "heading double-click event is not treated as a row double-click")
        # 直接调页面双击处理器（模拟 Tk 的 <Double-1> 回调）。
        res = r._open_officer(heading_ev)
        r.update()
        check(r.current_page == page_before and len(r._history) == hist_before,
              "heading double-click does not open the stale selected row")
        check(res is None,
              "heading double-click handler returns None so heading sort still runs")

        # 数据区内的正常双击仍可以进详情。
        bb = t.bbox(vis[0])
        cell_ev = SimpleNamespace(x=100, y=bb[1] + bb[3] // 2, num=1)
        check(r._row_mouse_event(t, cell_ev),
              "cell double-click event is still accepted")
        r._open_officer(cell_ev)
        r.update()
        check(r.current_page == "officer",
              "normal cell double-click still opens officer detail")

    # 真正用事件生成点一次表头：排序会生效（不要求双击）。规则这里没有变。
    r.go_back()
    r.update()
    r._on_tab("list")
    r.update()
    del r.tbl_list.sort_stack[:]
    r.tbl_list.event_generate("<ButtonPress-1>", x=50, y=10)
    r.tbl_list.event_generate("<ButtonRelease-1>", x=50, y=10)
    r.update()
    check(bool(r.tbl_list.sort_stack), "header click still toggles sorting")

    # ---------- 筛选弹窗滚到底点击项目 ----------
    vals = ["value%02d" % i for i in range(100)]
    pop = FilterPopup(r, "列　筛选", vals, None, lambda s: None, universe=vals)
    pop.show_at(100, 100, parent=r, grab=False)
    r.update()
    lb = pop.lb
    lb.yview_moveto(1.0)
    r.update()
    before_top = lb.yview()[0]
    last_i = lb.size() - 1
    bb = lb.bbox(last_i)
    check(bb is not None, "last filter item is visible at bottom")
    if bb is not None:
        pop._on_item_click(SimpleNamespace(y=bb[1] + bb[3] // 2))
        r.update()
        after_top = lb.yview()[0]
        check(abs(after_top - before_top) < 0.005,
              "filter list stays at bottom after toggling an item")
        check("☐" in lb.get(last_i), "clicked filter item toggled its checkbox")
    pop.destroy()

    r.destroy()
    print("bad=%d" % bad)
    return 0 if bad == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
