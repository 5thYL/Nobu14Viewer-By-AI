# -*- coding: utf-8 -*-
"""对比 WPF 版与 Python 采集端从同一个正在运行的游戏读到的数据（都只读）。

用法（游戏已载入进度时，由 build.ps1 -Live 调用）：
    python -I tools/compare_live.py out/live_dump.json out/live_py.json
live_dump.json 由 Nobu14Viewer.exe --livetest 生成；live_py.json 由 viewer/tools/export_game_snapshot.py 生成。
两边读的是同一时刻附近的内存：游戏暂停（或停在菜单）时对比，避免读取间隔里数值变化。

两边对比只能发现「两边不一致」，发现不了「两边一起读错 / 读空」（2.3.0 之前战法就是两边都读成 None）。
所以另外对 WPF 一侧做覆盖率断言（COVERAGE）：某字段在有效武将里的非空比例低于下限也算失败。
"""
import json
import sys

FIELDS = ["blank", "name", "lead", "valor", "intel", "politics",
          "lead_exp", "valor_exp", "intel_exp", "politics_exp",
          "growth", "force", "castle", "action", "castle_ptr", "tactic_id"]

# 字段 → 有效武将里「非空」比例的下限。战法实测 2245/2245；所在城只有本势力外的浪人等会空，实测 > 90%。
COVERAGE = {"tactic_id": 0.95, "growth": 0.95, "castle_ptr": 0.80}


def coverage(officers):
    live = [o for o in officers if not o.get("blank")]
    out = []
    for f, need in COVERAGE.items():
        empty = (None, "", 0) if f == "castle_ptr" else (None, "")   # growth 0 是合法的成长类型 id
        n = sum(1 for o in live if o.get(f) not in empty)
        r = n / len(live) if live else 0
        out.append((f, n, len(live), r, r >= need, need))
    return out


def main(wpf_path, py_path):
    sys.stdout.reconfigure(encoding="utf-8")
    wpf = json.load(open(wpf_path, encoding="utf-8"))
    py = json.load(open(py_path, encoding="utf-8"))
    po = {o["idx"]: o for o in py["officers"]}
    wo = {o["idx"]: o for o in wpf["officers"]}
    diffs = []
    for idx in sorted(set(po) | set(wo)):
        a, b = wo.get(idx), po.get(idx)
        if a is None or b is None:
            # Python 会保留空槽位（blank 占位），WPF 跳过空槽：只有一边、且是空槽的不算差异
            if (a or b).get("blank"):
                continue
            diffs.append(f"武将 #{idx}: 只在{'Python' if a is None else 'WPF'}里有")
            continue
        if b.get("blank") and a.get("blank"):
            continue
        for f in FIELDS:
            va, vb = a.get(f), b.get(f, 0 if f.endswith("_exp") else None)
            if f in ("castle", "action", "name"):
                va, vb = va or "", vb or ""
            if va != vb:
                diffs.append(f"武将 #{idx} {b.get('name')}: {f} WPF={va!r} Python={vb!r}")
    pc = {c["idx"]: c for c in py["castles"]}
    for c in wpf["castles"]:
        q = pc.get(c["idx"])
        if q is None:
            diffs.append(f"城 #{c['idx']} {c['name']}: Python 没有")
        elif q.get("name") != c["name"]:
            diffs.append(f"城 #{c['idx']}: name WPF={c['name']!r} Python={q.get('name')!r}")
    n_off = sum(1 for o in wpf["officers"] if not o.get("blank"))
    print(f"武将 {n_off} 人 · 城 {len(wpf['castles'])} 座 · 差异 {len(diffs)} 处")
    for d in diffs[:60]:
        print("  " + d)
    bad = 0
    for f, n, total, r, ok, need in coverage(wpf["officers"]):
        print(f"覆盖率 {f}: {n}/{total} = {r:.1%}（下限 {need:.0%}）{'' if ok else '  ← 低于下限，可能整列读空'}")
        bad += not ok
    return 1 if diffs or bad else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1], sys.argv[2]))
