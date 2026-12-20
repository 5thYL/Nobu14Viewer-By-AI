# -*- coding: utf-8 -*-
"""列表选中行恢复的确定性回归测试（无头）。

覆盖：武将列表 / 成长类型列表 / 专长列表 / 城池列表从详情返回，
以及列表排序后选中行仍保持。数据为空（游戏未开）时跳过。

用法：python tests/test_selection_restore.py
"""

import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
sys.path.insert(0, ROOT)
sys.stdout.reconfigure(encoding="utf-8", errors="replace")

import app as A


def main():
    r = A.App()
    r.withdraw()
    r.refresh()
    r.update()
    bad = 0
    checked = 0

    def check_roundtrip(tab, tree, open_iid):
        """选中 iid → 打开详情 → 返回，检查 selection/focus/可见性。"""
        nonlocal bad, checked
        root_page = A.TAB_ROOT[tab]
        r._on_tab(tab)
        r.update()
        kids = tree.get_children()
        if not kids:
            print("skip %s: list empty" % tab)
            return
        iid = kids[-1]
        tree.selection_set(iid)
        tree.focus(iid)
        tree.see(iid)
        r.update()
        open_iid(iid)
        r.update()
        if r.current_page == root_page:
            print("FAIL %s: did not enter detail" % tab)
            bad += 1
            return
        r.go_back()
        r.update()
        ok = (r.current_page == root_page
              and tuple(tree.selection()) == (iid,)
              and tree.focus() == iid
              and bool(tree.bbox(iid)))
        checked += 1
        print("%s %s: back selection=%r" %
              ("ok" if ok else "FAIL", tab, tree.selection()))
        if not ok:
            bad += 1

    offs = r.offs or []
    if offs:
        def open_officer(iid):
            o = next((x for x in r.offs if str(x.get("addr")) == iid), None)
            if o is not None:
                r.show_officer(o)
        check_roundtrip("list", r.tbl_list, open_officer)

    if r.static.get("growth_types"):
        check_roundtrip("allgrowth", r.tbl_allgrowth,
                        lambda iid: r.show_growth_type(int(iid)))
    if r.static.get("skills"):
        check_roundtrip("allskill", r.tbl_allskill,
                        lambda iid: r.show_skill(int(iid)))
    if getattr(r, "castles", None):
        check_roundtrip("castles", r.tbl_allcastles,
                        lambda iid: r._open_castle_by_id(iid))

    # 排序也走 apply_sort 重绘，不能丢选中行。
    r._on_tab("castles")
    r.update()
    t = r.tbl_allcastles
    kids = t.get_children()
    if kids:
        iid = kids[-1]
        t.selection_set(iid)
        t.focus(iid)
        r.update()
        t.toggle_sort("name")
        r.update()
        ok = tuple(t.selection()) == (iid,) and t.focus() == iid
        print("%s sort keeps selection" % ("ok" if ok else "FAIL"))
        if not ok:
            bad += 1
        t.toggle_sort("name")
        r.update()

    print("checked=%d bad=%d" % (checked, bad))
    r.destroy()
    return 0 if bad == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
