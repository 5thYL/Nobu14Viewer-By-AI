# -*- coding: utf-8 -*-
"""配队列表表头 / 已部署打勾 / 部署页导入过滤 的回归测试。

覆盖：
  · 配队列表是带表头的 Treeview：列 = 配队 / 已部署，值 = ☑ / ☐
  · 在「已部署」列点击切换打勾，不改变当前选中的配队
  · 部署页的「导入配队」弹窗隐藏勾了「已部署」的配队（搜索后也不出现）
  · 配队页自己的「导入配队」仍显示所有配队
  · 转换后配队列表仍支持上下键、左键拖选，右侧成员跟着变

只改内存，不调用保存、不碰真实 userdata。
"""

import os
import sys
from types import SimpleNamespace

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
sys.path.insert(0, ROOT)
sys.stdout.reconfigure(encoding="utf-8", errors="replace")

import app as A
from ui.columns import MARK_ON, MARK_OFF
import userdata as ud


def main():
    bad = 0

    def check(cond, label):
        nonlocal bad
        print("%s %s" % ("ok" if cond else "FAIL", label))
        if not cond:
            bad += 1

    r = A.App()
    r.deiconify()
    r.update()
    r.refresh()
    r.update()
    r._on_tab("team")
    r.update()
    while len(r.teams) < 3:
        r._team_add()
        r.update()
    # 测试条件下先把所有已部署标记清掉（只改内存）。
    for t in r.teams:
        t["deployed"] = False
    r._team_refresh_list()
    r.update()
    tree = r.lb_teams

    check(tree.heading("name", "text") == "配队"
          and tree.heading("deployed", "text") == "已部署",
          "team list has 配队 / 已部署 headers")
    check(tuple(tree["columns"]) == ("name", "deployed"),
          "team list has two named columns")
    check(all(tree.item(i, "values")[1] == MARK_OFF
              for i in tree.get_children()),
          "new teams are unchecked ☐ by default")

    # 上下键 / 拖选：换成 Treeview 后仍保留原 Listbox 的切换手感。
    r._team_list_select_iid("0")
    r.update()
    check(r.active_team == 0 and tree.selection() == ("0",),
          "selecting team row updates active_team")
    r.focus_force()
    r.update()
    tree.focus_set()
    r.update()
    tree.event_generate("<Down>")
    r.update()
    check(r.active_team == 1 and tree.selection() == ("1",),
          "Down arrow switches team selection")
    check(r.teams[1]["name"] in r.lbl_team_name.cget("text"),
          "right-side heading follows Down arrow team")
    tree.event_generate("<Up>")
    r.update()
    check(r.active_team == 0 and tree.selection() == ("0",),
          "Up arrow switches team selection back")

    bb = tree.bbox("2")
    if bb:
        tree.event_generate("<B1-Motion>", x=20, y=bb[1] + bb[3] // 2)
        r.update()
    check(r.active_team == 2 and tree.selection() == ("2",),
          "mouse drag changes team selection")

    # 点第 0 个配队的「已部署」列：切换 ☑，但 active 仍停留在第 2 个配队。
    flag_i = 0
    bb = tree.bbox(str(flag_i))
    check(bb is not None, "flagged team row has a bounding box")
    x = bb[0] + bb[2] - 8
    y = bb[1] + bb[3] // 2
    check(tree.identify_region(x, y) == "cell"
          and tree.identify_column(x) == "#2",
          "click point is inside the 已部署 column")
    tree.event_generate("<ButtonPress-1>", x=x, y=y)
    r.update()
    tree.event_generate("<ButtonRelease-1>", x=x, y=y)
    r.update()
    check(r.teams[flag_i].get("deployed") is True,
          "clicking 已部署 toggles the model flag on")
    check(tree.item(str(flag_i), "values")[1] == MARK_ON,
          "clicked 已部署 row shows ☑")
    check(r.active_team == 2 and tree.selection() == ("2",),
          "clicking 已部署 does not change the selected team")
    check(bool(r._team_dirty), "toggling 已部署 marks team data unsaved")

    # 保存时 deployed 字段必须随 teams 一起写盘（这里拦截 ud.save，不碰真实文件）。
    saved_payload = {}
    orig_save = ud.save

    def fake_save(d):
        saved_payload["d"] = d
        return True

    ud.save = fake_save
    try:
        r._team_save()
    finally:
        ud.save = orig_save
    r.update()
    check(saved_payload.get("d", {}).get("teams", [{}])[flag_i]
          .get("deployed") is True,
          "save payload carries the 已部署 flag for its team")

    # 部署页的「导入配队」应隐藏已部署配队；搜索也不把它找回来。
    r._on_tab("deploy")
    r.update()
    if r._deploy_active_castle() is None:
        print("skip: no active deploy castle")
        r.destroy()
        print("bad=%d" % bad)
        return 0 if bad == 0 else 1
    r._deploy_import_dialog()
    r.update()
    dlg = getattr(r, "_team_import_dlg", None)
    check(dlg is not None, "deploy import dialog opened")
    if dlg is not None:
        check(flag_i not in dlg._filtered,
              "deploy import dialog hides the 已部署 team")
        check(set(dlg._filtered) == set(
            i for i, t in enumerate(r.teams) if not t.get("deployed")),
            "deploy import dialog keeps all other teams")
        dlg._query.set(str(r.teams[flag_i]["name"]))
        r.update()
        check(flag_i not in dlg._filtered,
              "searching cannot bring the hidden 已部署 team back")
        dlg._close()
        r.update()

    # 配队页自己的导入入口不受这个标记影响。
    r._on_tab("team")
    r.update()
    r._team_import_dialog()
    r.update()
    dlg2 = getattr(r, "_team_import_dlg", None)
    check(dlg2 is not None and flag_i in dlg2._filtered,
          "team-page import still shows the 已部署 team")
    if dlg2 is not None:
        dlg2._close()
        r.update()

    # 再点一次：☑ -> ☐，已部署标记可撤销。
    r._on_tab("team")
    r.update()
    tree = r.lb_teams
    bb = tree.bbox(str(flag_i))
    if bb:
        r._team_deployed_click(
            SimpleNamespace(x=bb[0] + bb[2] - 8, y=bb[1] + bb[3] // 2))
        r.update()
    check(r.teams[flag_i].get("deployed") is False
          and tree.item(str(flag_i), "values")[1] == MARK_OFF,
          "clicking 已部署 again toggles it back to ☐")

    r.destroy()
    print("bad=%d" % bad)
    return 0 if bad == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
