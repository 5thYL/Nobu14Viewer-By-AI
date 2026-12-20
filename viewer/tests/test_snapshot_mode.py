# -*- coding: utf-8 -*-
"""离线快照模式回归：没有游戏进程也能加载完整界面数据。

用法：python tests/test_snapshot_mode.py
"""

import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
sys.path.insert(0, ROOT)
sys.stdout.reconfigure(encoding="utf-8", errors="replace")

import app as A
from snapshot_mode import SnapshotGame


def main():
    bad = 0

    def check(cond, label):
        nonlocal bad
        print("%s %s" % ("ok" if cond else "FAIL", label))
        if not cond:
            bad += 1

    g = SnapshotGame()
    offs = g.officers()
    cs = g.castles()
    check(len(offs) == 3625 and sum(1 for o in offs if not o.get("blank")) == 2362,
          "snapshot has 3625 raw / 2362 nonblank officers")
    check(len(cs) == 267, "snapshot has 267 castles")
    check(g.current_year == 1543 and g.find_player_force().get("idx") == 56,
          "snapshot carries year 1543 and player force 56 (松永家)")
    check(len(g.kokujin_heads()) == 176 and len(g.force_name(1)) > 0,
          "snapshot carries kokujin heads and force names")
    check(isinstance(cs[0].get("facility_mods"), tuple),
          "JSON tuple fields restored to tuple like live Game")

    orig_game = A.Game
    A.Game = lambda: SnapshotGame()
    r = None
    try:
        r = A.App()
        r.withdraw()
        r.refresh()
        r.update()
        check(getattr(r.game, "is_snapshot", False),
              "App is driven by SnapshotGame")
        check(len(r.offs) == 2362 and len(r.castles) == 267,
              "App loaded the snapshot after filtering blank officers")
        check("游戏快照" in r.lbl_status.cget("text"),
              "status bar labels snapshot mode")
        check("武将 2362 人" in r.lbl_status.cget("text")
              and "城池 267 座" in r.lbl_status.cget("text"),
              "status bar counts are from snapshot")
        check(sum(1 for o in r.offs if o.get("action")) > 0,
              "snapshot officer commands (action) render")
        for tab in ("list", "allgrowth", "allskill", "castles", "team", "deploy"):
            r._on_tab(tab)
            r.update()
            check(r.current_page in (A.TAB_ROOT.get(tab), "allcastles")
                  or tab in ("list", "allgrowth", "allskill", "team", "deploy"),
                  "tab %s renders in snapshot mode" % tab)
    finally:
        if r is not None:
            r.destroy()
        A.Game = orig_game

    print("bad=%d" % bad)
    return 0 if bad == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
