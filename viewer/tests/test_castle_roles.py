# -*- coding: utf-8 -*-
"""城池「前线 / 后方」互斥标记与部署三分组的回归测试。

覆盖：
  · 主城池列表只有一个三档「定位」列，覆盖层画 前线/未标/后方 三个按钮
  · 点某个按钮直接选对应档位（互斥），只有选中的按钮着色、不整行染色
  · 部署列表固定 前线 → 未标 → 后方，且前方金色 / 后方冷色 tag
  · 标题分别统计前线、后方座数
  · 标记写入 userdata（用临时替身 save，不真的改磁盘）
  · 旧数据无 rear_castles、以及两表重叠（前线优先）的兼容

游戏未开 / 当前势力无城池时跳过。用法：
    python tests/test_castle_roles.py
"""

import importlib
import os
import sys
from types import SimpleNamespace

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
sys.path.insert(0, ROOT)
sys.stdout.reconfigure(encoding="utf-8", errors="replace")

import app as A


def main():
    r = A.App()
    r.refresh()
    r.update()

    cp = importlib.import_module("ui.pages.castles")
    bad = 0

    def check(cond, label):
        nonlocal bad
        print("%s %s" % ("ok" if cond else "FAIL", label))
        if not cond:
            bad += 1

    r._on_tab("castles")
    r.update()
    cols = list(r.tbl_allcastles._cols)
    check("role" in cols and "frontline" not in cols and "rear" not in cols,
          "castle list has one combined 定位 toggle column")

    castles = list(r._castle_list_for_scope())
    neutral = [c for c in castles
               if not c.get("frontline") and not c.get("rear")]
    if len(neutral) < 2:
        print("skip: not enough unmarked castles in current scope")
        r.destroy()
        return 0

    a, b = neutral[0], neutral[1]
    saved = []
    real_save = cp.ud.save

    def fake_save(d):
        saved.append(d)
        return True

    try:
        cp.ud.save = fake_save
        r._toggle_castle_role(a, "frontline")
        r.update()
        r._toggle_castle_role(b, "rear")
        r.update()

        t = r.tbl_allcastles
        vals_a = list(t.item(str(a["id"]), "values"))
        vals_b = list(t.item(str(b["id"]), "values"))
        ri = cols.index("role")
        check(a.get("frontline") and not a.get("rear"), "front toggle sets a")
        check(b.get("rear") and not b.get("frontline"), "rear toggle sets b")
        check(vals_a[ri] == "前线", "main list shows a as 前线 only")
        check(vals_b[ri] == "后方", "main list shows b as 后方 only")
        check(not t.item(str(a["id"]), "tags")
              and not t.item(str(b["id"]), "tags"),
              "main list no longer fills the whole row with role color")
        r.update()
        ov = getattr(r, "_castle_role_overlay", None)
        check(ov is not None and ov.winfo_ismapped(),
              "role toggle overlay is visible over the 定位 column")
        if ov is not None:
            texts = [ov.itemcget(i, "text") for i in ov.find_all()
                     if ov.type(i) == "text"]
            check(all(x in texts for x in ("前线", "未标", "后方")),
                  "overlay draws three separate button labels")

        saved_d = saved[-1] if saved else {}
        check(a["idx"] in saved_d.get("frontline_castles", [])
              and b["idx"] in saved_d.get("rear_castles", []),
              "front/rear marks are written to separate userdata lists")

        # Mutex in both directions: a front -> rear, b rear -> front.
        r._toggle_castle_role(a, "rear")
        r._toggle_castle_role(b, "frontline")
        r.update()
        check(a.get("rear") and not a.get("frontline")
              and a["idx"] not in r.frontline_ids,
              "front -> rear clears a from front set")
        check(b.get("frontline") and not b.get("rear")
              and b["idx"] not in r.rear_ids,
              "rear -> front clears b from rear set")

        # Deploy list: groups must be sorted even after a column sort.
        r._on_tab("deploy")
        r.update()
        dt = r.tbl_deploy_castles
        check("population" in dt._cols, "deploy castle list has 人口 column")
        for key in ("name", "population", "troops"):
            dt.toggle_sort(key)
            r.update()
            roles = [r._deploy_castle_role(iid) for iid in dt.get_children()]
            keys = [0 if x == "frontline" else 2 if x == "rear" else 1
                    for x in roles]
            check(keys == sorted(keys),
                  "deploy group order after sort by %s" % key)
        kids = dt.get_children()
        check(dt.item(str(b["id"]), "tags") == ("frontline",),
              "front rows keep frontline gold tag")
        check(dt.item(str(a["id"]), "tags") == ("rearline",),
              "rear rows keep rearline cold tag")
        check("后方" in r.lbl_deploy_counts.cget("text"),
              "deploy header includes 后方 count")
        check("前线" in r.lbl_deploy_counts.cget("text"),
              "deploy header includes 前线 count")

        # Every option is an individual button: click it to select directly.
        r._on_tab("castles")
        r.update()
        r._set_castle_role(a, None)
        r.update()
        t = r.tbl_allcastles
        ov = getattr(r, "_castle_role_overlay", None)
        row = next((rw for rw in (ov._rowmap if ov is not None else [])
                    if rw[0] == str(a["id"])), None)
        check(row is not None, "role row is drawn in the toggle overlay")
        if row is not None:
            _iid, y0, y1, w = row
            cy = (y0 + y1) // 2

            def click(frac):
                ov._on_click(SimpleNamespace(x=int(w * frac), y=cy))
                r.update()

            check(t.item(str(a["id"]), "values")[ri] == "未标",
                  "unmarked toggle shows 未标 in underlying value")
            click(1.0 / 6.0)
            check(a.get("frontline") and not a.get("rear"),
                  "click 前线 button selects 前线 directly")
            check(t.item(str(a["id"]), "values")[ri] == "前线",
                  "click 前线 updates underlying text")
            click(1.0 / 2.0)
            check(not a.get("frontline") and not a.get("rear"),
                  "click 未标 button clears the role directly")
            click(5.0 / 6.0)
            check(a.get("rear") and not a.get("frontline"),
                  "click 后方 button selects 后方 directly")
    finally:
        cp.ud.save = real_save

    # Backward compatibility / overlap resolution.
    r._load_castle_plan({"frontline_castles": [1, 2],
                         "rear_castles": [2, 3], "deployments": {}})
    check(r.frontline_ids == {1, 2} and r.rear_ids == {3},
          "overlap resolves to 前线 priority")
    r._load_castle_plan({"frontline_castles": [], "deployments": {}})
    check(r.rear_ids == set(), "old userdata without rear_castles loads as empty")

    print("bad=%d" % bad)
    r.destroy()
    return 0 if bad == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
