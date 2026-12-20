# -*- coding: utf-8 -*-
"""「已标记武将」双击加入后不要跟着重排位置滚走的回归测试。

配队页 / 部署页的已标记列表会把已入队/已部署的武将排到后面并加灰色
删除线；但双击其中一人加入后，列表滚动位置必须保持原来那里，不能
跟着被选中的行跳到后方。测试只改内存里的 marked / teams / deploy，
不保存、不碰真实 userdata。

用法：python tests/test_marked_scroll.py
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

    def check(cond, label):
        nonlocal bad
        print("%s %s" % ("ok" if cond else "FAIL", label))
        if not cond:
            bad += 1

    # 需要足够多的行才能滚动（不依赖当前用户恰好标了很多）。
    idxs = [o["idx"] for o in r.offs if o.get("idx", -1) in r._by_idx]
    if len(idxs) < 30:
        print("skip: not enough officers")
        r.destroy()
        return 0
    r.marked = set(idxs[:40])

    # ---------------- 配队页 ----------------
    r._on_tab("team")
    r.update()
    t = r._team_current()
    t["members"] = []                 # 只改内存；让待点的那一行从 non-team 区开始
    r._team_refresh_members()
    r.update()
    tr = r.tbl_team_marks
    kids = tr.get_children()
    check(len(kids) >= 20, "team marked list is long enough to scroll")
    # 滚动到中间，选一个当前可见行作为“上一行”，不一定是第一条。
    tr.yview_moveto(0.35)
    r.update()
    vis = [iid for iid in tr.get_children() if tr.bbox(iid)]
    if not vis:
        print("skip: team marked list has no visible row")
        r.destroy()
        return 0
    clicked = vis[len(vis) // 2]
    clicked_idx = int(clicked[1:])
    tr.selection_set(clicked)
    tr.focus(clicked)
    tr.see(clicked)
    r.update()
    before_top = tr.yview()[0]
    before_order = list(tr.get_children())
    check(clicked_idx not in t["members"], "chosen team row is not yet in team")

    r._team_add_member(clicked_idx)
    r.update()
    after_top = tr.yview()[0]
    after_order = list(tr.get_children())
    check(clicked_idx in t["members"], "double-click adds officer to team")
    check(after_order[-1] == clicked and after_order != before_order,
          "team marked list still reorders joined officer to the end")
    check(abs(after_top - before_top) < 0.005,
          "team marked list keeps its scroll top after add")
    check(tr.selection() == (clicked,),
          "team marked list keeps the same selected row after add")

    # ---------------- 部署页 ----------------
    r._on_tab("deploy")
    r.update()
    c = r._deploy_active_castle()
    if c is None:
        print("skip: no active deploy castle")
        r.destroy()
        return 0
    # 只清内存里的部署，让待点行在 non-deployed 区；不写盘。
    for arr in getattr(r, "deployments", {}).values():
        arr.clear()
    c["deploy"] = getattr(r, "deployments", {}).setdefault(c.get("idx"), [])
    r._deploy_refresh_marks()
    r.update()
    tr2 = r.tbl_deploy_marks
    tr2.yview_moveto(0.35)
    r.update()
    vis2 = [iid for iid in tr2.get_children() if tr2.bbox(iid)]
    if not vis2:
        print("skip: deploy marked list has no visible row")
        r.destroy()
        return 0
    # 选一个中间可见、且尚未在此城部署的人。
    dep = c["deploy"]
    clicked2 = next((iid for iid in vis2 if int(iid[1:]) not in dep), None)
    if clicked2 is None:
        print("skip: no visible deploy candidate")
        r.destroy()
        return 0
    idx2 = int(clicked2[1:])
    tr2.selection_set(clicked2)
    tr2.focus(clicked2)
    tr2.see(clicked2)
    r.update()
    before_top2 = tr2.yview()[0]
    before_order2 = list(tr2.get_children())

    r._deploy_add_member(idx2)
    r.update()
    after_top2 = tr2.yview()[0]
    after_order2 = list(tr2.get_children())
    check(idx2 in dep, "double-click adds officer to deployment")
    check(after_order2[-1] == clicked2 and after_order2 != before_order2,
          "deploy marked list still reorders deployed officer to the end")
    check(abs(after_top2 - before_top2) < 0.005,
          "deploy marked list keeps its scroll top after add")
    check(tr2.selection() == (clicked2,),
          "deploy marked list keeps the same selected row after add")

    print("bad=%d" % bad)
    r.destroy()
    return 0 if bad == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
