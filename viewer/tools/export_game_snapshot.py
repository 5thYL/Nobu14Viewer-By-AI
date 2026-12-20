# -*- coding: utf-8 -*-
"""从正在运行的游戏内存导出一份只读快照，供离线前端演示/重构使用。

输出 data/game_snapshot.json，内容全部是 Game 门面的返回数据：
  · officers：Game.officers() 的完整列表（含 blank 占位、idx 不变）
  · castles：Game.castles() 的完整列表
  · kokujin_heads：Game.kokujin_heads()（JSON 键转成字符串保存）
  · force_names：当前武将/势力表用到的 force idx -> 名称
  · current_year / player_force / pid

只读游戏内存，不写游戏。生成后再跑 viewer 的 run_snapshot.py 可离线打开界面。

用法：
    python tools/export_game_snapshot.py
    python tools/export_game_snapshot.py path/to/game_snapshot.json
"""

import datetime
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
sys.path.insert(0, ROOT)

from memread import Game  # noqa: E402


def export(out_path):
    g = Game()
    try:
        officers = g.officers()
        castles = g.castles()
        kokujin = g.kokujin_heads()
        force_ids = sorted({int(o.get("force", 0)) for o in officers
                            if o.get("force", 0)})
        force_names = {str(fid): g.force_name(fid) for fid in force_ids}
        player = g.find_player_force()
        snap = {
            "_meta": {
                "schema": "nobu14pk-viewer-snapshot-v1",
                "generated_at": datetime.datetime.now().astimezone()
                                   .isoformat(timespec="seconds"),
                "source": "NOBU14PK.exe live process memory (read-only)",
                "source_pid": g.pid,
                "source_module_base": g.find_game_base(),
                "current_year": g.current_year,
                "officers_raw": len(officers),
                "officers_nonblank": sum(1 for o in officers
                                          if not o.get("blank")),
                "castles": len(castles),
                "kokujin_heads": len(kokujin),
                "force_names": len(force_names),
            },
            "current_year": g.current_year,
            "pid": g.pid,
            "officers": officers,
            "castles": castles,
            "kokujin_heads": {str(k): v for k, v in kokujin.items()},
            "force_names": force_names,
            "player_force": player,
        }
    finally:
        g.close()

    os.makedirs(os.path.dirname(os.path.abspath(out_path)), exist_ok=True)
    tmp = out_path + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(snap, f, ensure_ascii=False, separators=(",", ":"))
        f.write("\n")
    os.replace(tmp, out_path)
    return snap


def main():
    default = os.path.join(ROOT, "data", "game_snapshot.json")
    out_path = os.path.abspath(sys.argv[1]) if len(sys.argv) > 1 else default
    snap = export(out_path)
    m = snap["_meta"]
    print("wrote", out_path)
    print("officers raw=%d nonblank=%d castles=%d kokujin=%d forces=%d year=%s"
          % (m["officers_raw"], m["officers_nonblank"], m["castles"],
             m["kokujin_heads"], m["force_names"], m["current_year"]))
    print("bytes", os.path.getsize(out_path))


if __name__ == "__main__":
    main()
