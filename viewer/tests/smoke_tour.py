# -*- coding: utf-8 -*-
"""随机操作回归测试（不需要人工输入）。

用法：
    python tests/smoke_tour.py [次数]

它会无头启动 App（窗口不显示），随机执行上千次页面操作，
任何异常都会打印出来并以非 0 退出码结束。

    · 覆盖：进详情、鉴定长链返回、切页签、标记、配队、换势力、刷新
    · 不依赖游戏是否运行：读不到内存时会退化为空数据，仍能跑
"""

import os
import random
import sys
import traceback

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
sys.path.insert(0, ROOT)
sys.stdout.reconfigure(encoding="utf-8", errors="replace")

import tkinter.messagebox as mb

for _f in ("showinfo", "showerror", "showwarning"):
    setattr(mb, _f, lambda *a, **k: None)

import app as A

for _f in ("showinfo", "showerror", "showwarning"):
    setattr(A.messagebox, _f, getattr(mb, _f))


def main(n=1500):
    root = A.App()
    errs = []
    root.report_callback_exception = lambda *a: errs.append(
        traceback.format_exc())
    root.refresh()
    root.update()

    offs = root.offs or []
    if not offs:
        print("没有读到武将（游戏没运行），只做空数据检查")
    sids = [x["id"] for x in root.static.get("skills", [])]
    gids = [g["id"] for g in root.static.get("growth_types", [])]
    idxes = [o["idx"] for o in offs if o.get("idx", -1) >= 0]

    random.seed(2025)
    bad = 0

    def pick(seq, default=None):
        return random.choice(seq) if seq else default

    for _ in range(n):
        o = pick(offs, {"addr": 0, "idx": -1, "growth": pick(gids, 0)})
        name, fn = random.choice([
            ("officer", lambda: root.show_officer(o)),
            ("growth_of", lambda: root.show_growth_of_officer(o)),
            ("growth_type", lambda: root.show_growth_type(pick(gids, 0))),
            ("skill", lambda: root.show_skill(pick(sids, 1))),
            ("back", root.go_back),
            ("tab", lambda: root._on_tab(random.choice(
                ["list", "allgrowth", "allskill", "team",
                 "castles", "deploy"]))),
            ("reload", root._reload_current_page),
            ("mark", lambda: root._toggle_mark(pick(offs, o)["addr"])),
            ("team", lambda: root._team_add_member(pick(idxes, -1))),
            ("deploy", lambda: root._deploy_add_member(pick(idxes, -1))),
            ("corps", root._on_corps_change),
        ])
        try:
            fn()
            root.update_idletasks()
        except Exception:
            bad += 1
            errs.append("[%s] %s" % (name, traceback.format_exc()))

    print("%d 次操作：直接异常 %d，回调异常 %d" % (n, bad, len(errs)))
    for e in errs[:4]:
        print(e[:800])
    print("最终 page=%s 历史=%d 列表=%d 成长=%d 专长=%d" % (
        root.current_page, len(root._history),
        len(root.tbl_list.get_children()),
        len(root.tbl_allgrowth.get_children()),
        len(root.tbl_allskill.get_children())))
    root.destroy()
    return 0 if not bad and not errs else 1


if __name__ == "__main__":
    n = int(sys.argv[1]) if len(sys.argv) > 1 else 1500
    sys.exit(main(n))
