# -*- coding: utf-8 -*-
"""部署页城池列表拖选 / 上下键，以及 城池/配队 页签顺序的回归测试。

用真实 Tk 事件验证：
  · 城池页签在配队页签左边（两者原本相反）
  · 在城池列表上按住拖动经过另一行 -> 选中变化、右侧部署成员同步变化
  · 城池列表获得焦点后 ↑/↓ -> 逐行切换选中，右侧也跟着变
"""

import os
import sys
from types import SimpleNamespace

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
sys.path.insert(0, ROOT)
sys.stdout.reconfigure(encoding="utf-8", errors="replace")

import app as A


def main():
    bad = 0

    def check(cond, label):
        nonlocal bad
        print("%s %s" % ("ok" if cond else "FAIL", label))
        if not cond:
            bad += 1

    r = A.App()
    r.deiconify()
    r.update_idletasks()
    r.update()
    r.refresh()
    r.update()

    labels = [b.cget("text") for b in r.tab_buttons.values()]
    check(labels == ["武将", "成长类型", "专长", "城池", "配队", "部署"],
          "tab order is 武将/成长类型/专长/城池/配队/部署")
    check(r.tab_buttons["castles"].winfo_rootx()
          < r.tab_buttons["team"].winfo_rootx(),
          "城池 tab is visibly left of 配队 tab")

    r._on_tab("deploy")
    r.update()
    # 城池标题与前线/后方计数同一行，且计数更小、不溢出左栏。
    title = r.lbl_deploy_castles
    counts = r.lbl_deploy_counts
    from tkinter import font as tkfont
    fsize_t = tkfont.Font(font=title.cget("font")).actual("size")
    fsize_c = tkfont.Font(font=counts.cget("font")).actual("size")
    check(abs(counts.winfo_rooty() - title.winfo_rooty()) < 8
          and counts.winfo_rootx() > title.winfo_rootx(),
          "deploy front/rear counts sit on the same line as the title")
    check(fsize_c < fsize_t, "deploy counts font is smaller than the title")
    check(counts.winfo_x() + counts.winfo_width()
          <= r._deploy_left_frame.winfo_width(),
          "deploy count text fits inside the left column")
    t = r.tbl_deploy_castles
    kids = list(t.get_children())
    vis = [i for i in kids if t.bbox(i)]
    check(len(vis) >= 4, "deploy castle list has enough visible rows")
    if len(vis) < 4:
        r.destroy()
        print("bad=%d" % bad)
        return 1 if bad else 0

    # 当前选中先放在第 2 个可见行，然后拖过第 3 个可见行。
    before_iid, target_iid = vis[1], vis[2]
    t.selection_set(before_iid)
    t.focus(before_iid)
    r.update()
    r._deploy_on_castle_select()
    r.update()
    check(r._deploy_active == before_iid, "selected row is the deploy active castle")
    before_label = r.lbl_deploy_name.cget("text")

    # 给目标城放一个成员，验证拖选后右侧成员表也立即跟着变。
    target_castle = next((c for c in r.castles
                          if str(c.get("id")) == target_iid), None)
    check(target_castle is not None, "target castle exists in model")
    idx = r.offs[0]["idx"]
    if target_castle is not None:
        target_castle["deploy"] = [idx]

    bb = t.bbox(target_iid)
    check(bb is not None and bb[3] > 3, "target row has a drag hit box")
    if bb is not None:
        t.event_generate("<B1-Motion>",
                         x=min(20, max(1, t.winfo_width() - 1)),
                         y=bb[1] + bb[3] // 2)
        r.update()
    check(t.selection() == (target_iid,), "mouse drag changes castle selection")
    check(r._deploy_active == target_iid, "drag updates deploy active castle")
    after_label = r.lbl_deploy_name.cget("text")
    check(after_label != before_label
          and target_castle is not None
          and target_castle.get("name", "") in after_label,
          "right-side heading follows the dragged castle")
    check(f"d{idx}" in r.tbl_deploy_members.get_children(),
          "right-side member table follows the dragged castle")

    # 单击另一行既切换选中，也应把键盘焦点交给城池列表。
    click_iid = vis[3] if len(vis) > 3 else vis[-1]
    cb = t.bbox(click_iid)
    r.focus_force()
    r.update()
    t.event_generate("<ButtonPress-1>", x=20, y=cb[1] + cb[3] // 2)
    r.update()
    t.event_generate("<ButtonRelease-1>", x=20, y=cb[1] + cb[3] // 2)
    r.update()
    check(t.selection() == (click_iid,) and r._deploy_active == click_iid,
          "mouse click selects the castle row")
    check(r.focus_get() is t,
          "mouse click moves keyboard focus to the castle list")

    # 向上、向下键：焦点在城池列表上时，逐行切换且右侧同步更新。
    j = kids.index(click_iid)
    t.event_generate("<Down>")
    r.update()
    down_iid = kids[min(j + 1, len(kids) - 1)]
    check(t.selection() == (down_iid,)
          and r._deploy_active == down_iid,
          "Down arrow selects the next castle and updates active")
    down_castle = r._deploy_active_castle()
    check(down_castle is not None
          and down_castle.get("name", "") in r.lbl_deploy_name.cget("text"),
          "right-side data follows Down arrow selection")

    t.event_generate("<Up>")
    r.update()
    check(t.selection() == (click_iid,)
          and r._deploy_active == click_iid,
          "Up arrow selects the previous castle and updates active")
    up_castle = r._deploy_active_castle()
    check(up_castle is not None
          and up_castle.get("name", "") in r.lbl_deploy_name.cget("text"),
          "right-side data follows Up arrow selection")

    # 直接调用键盘处理器也应有效（边界保护：第一行按 Up 不越界）。
    first_iid = kids[0]
    r._deploy_castle_select_iid(first_iid)
    r._deploy_castle_key(SimpleNamespace(keysym="Up"))
    check(t.selection() == (first_iid,), "Up at first row stays at first row")

    r.destroy()
    print("bad=%d" % bad)
    return 0 if bad == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
