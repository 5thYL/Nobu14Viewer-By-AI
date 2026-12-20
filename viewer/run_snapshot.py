# -*- coding: utf-8 -*-
"""离线快照模式启动界面（无需运行 NOBU14PK.exe）。

用法（在 viewer 目录下）：
    python run_snapshot.py
    python run_snapshot.py ..\\samples\\other_snapshot.json

默认数据：data/game_snapshot.json（tools/export_game_snapshot.py 从游戏导出）。
默认用户数据：viewer/nobu14viewer_userdata.json（本重构包里是任务提供的用户数据）。
"""

import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
if HERE not in sys.path:
    sys.path.insert(0, HERE)

import app as app_module
from snapshot_mode import SnapshotGame, DEFAULT_SNAPSHOT


def main():
    path = os.path.abspath(sys.argv[1]) if len(sys.argv) > 1 \
        else os.environ.get("NOBU14VIEWER_SNAPSHOT") or DEFAULT_SNAPSHOT
    if not os.path.exists(path):
        raise SystemExit("找不到快照文件：%s" % path)
    # app.refresh() 里会调用 Game()；把它换成只读 JSON 快照的实现。
    app_module.Game = lambda: SnapshotGame(path)
    root = app_module.App()
    root.mainloop()


if __name__ == "__main__":
    main()
