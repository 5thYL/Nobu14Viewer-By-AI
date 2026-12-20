# -*- coding: utf-8 -*-
"""战法链路回归检查：直接用运行中的游戏验证。

跑法：
    python tests/verify_tactics.py

做法：
    真值里存的是简体名、游戏里是繁体名，没法按名字对；
    改用「四维序列对齐」（difflib），新武将登场只会表现为插入块，
    不影响其余部分的对齐。

判定：
    - 每名非空武将都要能读出 tactic_id
    - 对齐上的每一名，战法必须与冻结真值一致（要求 100%）
"""
import difflib
import json
import os
import sys

sys.stdout.reconfigure(encoding="utf-8", errors="replace")

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
sys.path.insert(0, ROOT)

from memread import Game  # noqa: E402


def main():
    truth = json.load(open(os.path.join(HERE, "fixtures", "officers_truth.json"),
                           encoding="utf-8"))

    g = Game()
    try:
        offs = [o for o in g.officers() if not o.get("blank")]
    finally:
        g.close()

    tbl = {}
    for k, v in json.load(open(os.path.join(ROOT, "data", "tactic_by_id.json"),
                               encoding="utf-8")).items():
        tbl[int(k)] = v

    print("游戏内非空武将：%d" % len(offs))
    print("冻结真值：%d" % len(truth))

    missing = [o for o in offs if o.get("tactic_id") is None]
    print("读不到战法编号：%d" % len(missing))
    for o in missing[:5]:
        print("   %s (idx=%s)" % (o.get("name"), o.get("idx")))

    game_stats = [(o.get("lead"), o.get("valor"), o.get("intel"),
                   o.get("politics")) for o in offs]
    truth_stats = [tuple(int(x) for x in r["stats"]) for r in truth]

    sm = difflib.SequenceMatcher(a=game_stats, b=truth_stats, autojunk=False)
    ok = 0
    compared = 0
    diff = []
    blocks = [b for b in sm.get_opcodes() if b[0] == "equal"]
    for _, i1, i2, j1, _ in blocks:
        for k in range(i2 - i1):
            o = offs[i1 + k]
            want = truth[j1 + k]["tactic"]
            got = tbl.get(o.get("tactic_id"), "")
            compared += 1
            if got == want:
                ok += 1
            elif len(diff) < 10:
                diff.append((o.get("name"), got, want))

    ins = sum(b[2] - b[1] for b in sm.get_opcodes() if b[0] != "equal")
    print("对齐比对上 %d 名（另有 %d 名是真值之后新增/变动，无真值可比）"
          % (compared, ins))
    print("一致：%d / %d = %.4f" % (ok, compared, ok / max(1, compared)))
    for d in diff:
        print("   差异：%s 取到 %r 期望 %r" % d)

    her = [o for o in offs if o.get("name") == "畠山雪"]
    if her:
        print("抽查 畠山雪：编号 %s -> %s" % (
            her[0].get("tactic_id"), tbl.get(her[0].get("tactic_id"), "?")))

    bad = bool(missing) or (compared and ok != compared)
    print("\n结论：%s" % ("失败" if bad else "通过"))
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
