# -*- coding: utf-8 -*-
"""部署页「导入配队」的目标回归测试。

约定：部署页的「导入配队」把所选配队成员合并进**当前选中城池**的部署成员；
不清空已有部署、不改全局已标记集合。配队页的导入仍进「已标记武将」。

测试只改内存里的 teams/deploy，不调用保存、不碰真实 userdata。
用法：python tests/test_deploy_team_import.py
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
    r._on_tab("deploy")
    r.update()

    bad = 0

    def check(cond, label):
        nonlocal bad
        print("%s %s" % ("ok" if cond else "FAIL", label))
        if not cond:
            bad += 1

    c = r._deploy_active_castle()
    if c is None:
        print("skip: no active deploy castle")
        r.destroy()
        return 0

    old = list(c.get("deploy", []))
    old_set = set(old)
    candidates = []
    for o in r.offs or []:
        idx = o.get("idx", -1)
        if idx in r._by_idx and idx not in old_set and idx not in candidates:
            candidates.append(idx)
        if len(candidates) == 2:
            break
    if len(candidates) < 2:
        print("skip: no free officers to import")
        r.destroy()
        return 0

    old_marked = set(r.marked)
    invalid = -999999 if -999999 not in r._by_idx else -999998
    r.teams.append({"name": "回归测试配队",
                    "members": [candidates[0], candidates[1], candidates[0],
                                invalid]})
    team_index = len(r.teams) - 1
    r._deploy_dirty = False

    n = r._import_team_into_deploy(team_index)
    r.update()
    dep = c.setdefault("deploy", [])
    check(n == 2, "import adds two unique valid team members (invalid/dup skipped)")
    check(set(dep) == old_set | set(candidates),
          "existing deployment members kept, targets merged")
    check(len(dep) == len(old) + 2, "no duplicate deployments added")
    check(bool(r._deploy_dirty), "deployment marked unsaved")
    check(set(r.marked) == old_marked,
          "global 已标记武将 set is untouched by deploy import")
    member_iids = set(r.tbl_deploy_members.get_children())
    check(all(("d%d" % x) in member_iids for x in candidates),
          "imported officers appear in the deployment members table")
    check("新增 2 名部署成员" in r.lbl_status.cget("text"),
          "status reports the import result")

    # 部署页弹窗应使用“加入当前城池部署”的回调，并写明目标城池。
    r._deploy_import_dialog()
    r.update()
    dlg = getattr(r, "_team_import_dlg", None)
    check(dlg is not None and getattr(dlg._on_import, "__name__", "")
          == "_import_team_into_deploy",
          "deploy dialog imports into deployment callback")
    check(dlg is not None and c["name"] in dlg._hint,
          "deploy dialog hint names the selected castle")
    if dlg is not None:
        dlg._close()
    r.update()

    # 配队页的导入入口仍进全局已标记。
    r._team_import_dialog()
    r.update()
    dlg2 = getattr(r, "_team_import_dlg", None)
    check(dlg2 is not None and getattr(dlg2._on_import, "__name__", "")
          == "_import_team_into_marks",
          "team-page dialog still imports into 已标记武将")
    if dlg2 is not None:
        dlg2._close()

    print("bad=%d" % bad)
    r.destroy()
    return 0 if bad == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
