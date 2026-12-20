# -*- coding: utf-8 -*-
"""离线快照模式：用 data/game_snapshot.json 代替运行中的游戏进程。

给重构前端/没有游戏的机器使用。接口与 memread.Game 的读取面一致；
所有方法只读 JSON，不接触进程内存。

    from snapshot_mode import SnapshotGame
    g = SnapshotGame()             # 默认 data/game_snapshot.json
    offs = g.officers()
    castles = g.castles()

一般直接用 run_snapshot.py 启动界面即可。
"""

import copy
import json
import os

DEFAULT_SNAPSHOT = os.path.join(os.path.dirname(os.path.abspath(__file__)),
                                "data", "game_snapshot.json")


class SnapshotGame:
    """把导出的游戏内存快照伪装成 Game 门面（只读）。"""

    is_snapshot = True

    def __init__(self, path=None):
        path = path or os.environ.get("NOBU14VIEWER_SNAPSHOT") or DEFAULT_SNAPSHOT
        if path == "1":
            path = DEFAULT_SNAPSHOT
        path = os.path.abspath(path)
        with open(path, encoding="utf-8") as f:
            self._snap = json.load(f)
        self.snapshot_path = path
        self._meta = self._snap.get("_meta") or {}
        self._officers = self._snap.get("officers") or []
        self._castles = self._snap.get("castles") or []
        self._kokujin = {int(k): v for k, v in
                         (self._snap.get("kokujin_heads") or {}).items()}
        self._force_names = {int(k): v for k, v in
                             (self._snap.get("force_names") or {}).items()}
        self._player = self._snap.get("player_force")
        self.current_year = int(self._snap.get("current_year") or
                                self._meta.get("current_year") or 0)
        self.pid = self._snap.get("pid")

    # ---- 与 memread.Game 相同的读取接口 ----
    def officers(self):
        # UI 会在刷新时给每个 dict 加 kokujin 等派生字段，所以每次给副本。
        return copy.deepcopy(self._officers)

    def castles(self):
        out = copy.deepcopy(self._castles)
        # 原来 Game 返回的是 tuple；JSON 会变 list，这里还原，避免前端
        # 将来对 tuple 做拼接/解包时与在线模式不一致。
        for c in out:
            c["facility_mods"] = tuple(c.get("facility_mods") or ())
            c["policy_mods"] = tuple(c.get("policy_mods") or ())
            c["facility_detail"] = [tuple(x) for x in
                                    (c.get("facility_detail") or [])]
        return out

    def kokujin_heads(self):
        return dict(self._kokujin)

    def force_name(self, idx):
        try:
            return self._force_names.get(int(idx), "") or ""
        except Exception:
            return ""

    def find_player_force(self):
        return copy.deepcopy(self._player) if self._player else None

    def find_game_base(self):
        return self._meta.get("source_module_base") or 0

    def close(self):
        pass

    # ---- 给调试/README 的说明信息 ----
    def snapshot_meta(self):
        return dict(self._meta)
