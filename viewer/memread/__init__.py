# -*- coding: utf-8 -*-
"""内存采集层：从运行中的游戏进程只读解析出武将 / 势力数据。

本包是**纯采集层**，不含任何界面代码，也不写游戏内存。
上层（app.py）只需要：

    from memread import Game, load_static
    g = Game()
    offs = g.officers()           # 武将列表
    g.find_player_force()          # 玩家势力
    g.force_name(idx)              # 势力名 -> str
    g.close()

模块划分：
    win32.py      ctypes 声明（kernel32 函数原型、结构体、常量）
    process.py    进程附着、模块基址、内存区域枚举、读内存、字节扫描
    officers.py   武将表定位与记录解析（偏移常量都在这里）
    forces.py     势力表定位与记录解析（vtable 签名法）
    textcodec.py  KOEI 自定义字符解码（Big5 + 自造字映射）

详细的内存布局与踩坑记录见 docs/02-内存结构.md、docs/03-采集原理.md。
"""

import json

from .process import ProcessMemory, find_game_pid
from . import officers as _officers
from . import forces as _forces
from . import castles as _castles
from . import actions as _actions
from . import kokujin as _kokujin
from .textcodec import decode as koei_decode

__all__ = ["Game", "load_static", "find_game_pid", "koei_decode"]


class Game:
    """游戏内存的只读访问门面。

    对外保持与旧版 core.Game 完全一致的字段/方法，便于 GUI 平滑迁移。
    额外把职位拆分到了 memread 子模块，这里只做编排。
    """

    # 兼容旧代码里直接引用的类常量
    STEP = _officers.STEP
    OFF_SURNAME = _officers.OFF_SURNAME
    OFF_GIVEN = _officers.OFF_GIVEN
    OFF_CORPS = _officers.OFF_FORCE        # 旧名，语义为「势力指针」
    OFF_STATS = _officers.OFF_STATS
    OFF_GROWTH = _officers.OFF_GROWTH
    ANCHOR = _officers.ANCHOR_SURNAME

    FORCE_STEP = _forces.STEP
    FORCE_COUNT = _forces.COUNT
    FORCE_SIG_RVA = _forces.VTABLE_RVA
    FORCE_OFF_PLAYER = _forces.OFF_PLAYER
    FORCE_OFF_NAME = _forces.OFF_NAME

    def __init__(self, pid=None):
        self.pid = pid or find_game_pid()
        if not self.pid:
            raise RuntimeError("找不到游戏进程 NOBU14PK.exe，请先启动游戏")
        self._pm = ProcessMemory(self.pid)
        self._start = None
        self._force_table = None
        self._tactic_table = None
        self._castle_table = None
        self._castle_resolver = None
        self._action_resolver = None
        self._kokujin_table = None
        self.current_year = 0

    # ---- 生命周期 ----
    @property
    def h(self):
        """兼容旧代码里访问 game.h 的地方。"""
        return self._pm.h

    def close(self):
        self._pm.close()

    # ---- 基础读 ----
    def read(self, addr, size):
        return self._pm.read(addr, size)

    def find_game_base(self):
        return self._pm.module_base()

    def _regions(self):
        return self._pm.regions()

    # ---- 武将 ----
    def find_table(self):
        if self._start is None:
            self._start = _officers.find_table(self._pm)
        return self._start

    def tactic_table(self):
        """战法表基址（运行时签名扫描，不硬编码）。"""
        if self._tactic_table is None:
            self._tactic_table = _officers.find_tactic_table(self._pm) or 0
        return self._tactic_table or None

    def officers(self):
        """读取全部武将（含空白占位，保持 idx 对齐）。

        同时把「所属城池」解析成字符串放进 o["castle"]：
        在城 = 城池对象；移动中 = 命令对象→军团→本拠；部队 = 出发城。
        取不到就是空字符串。
        「当前行为」放在 o["action"]（如 密谈 / 建设 / 返回 / 去某城），
        由 memread.actions 从武将 +0xB0 的任务对象 / state 解析。
        """
        start = self.find_table()
        out = _officers.read_all(self._pm, start, self.force_idx_of,
                                 self.tactic_table())
        if self._castle_resolver is None:
            self._castle_resolver = _castles.CastleResolver(self._pm)
        if self._action_resolver is None:
            self._action_resolver = _actions.ActionResolver(
                self._pm, self._castle_resolver)
        for o in out:
            if not o.get("blank"):
                o["castle"] = self._castle_resolver.resolve(o.get("loc_ptr", 0))
                # 数据里有两个「清洲城」；用城池对象指针而不是名字做归属/列表关联。
                o["castle_ptr"] = self._castle_resolver.resolve_ptr(
                    o.get("loc_ptr", 0))
                o["action"] = self._action_resolver.action_of(o)
            else:
                o["action"] = ""
        yrs = [o["service"] for o in out if o["service"]]
        self.current_year = max(yrs) if yrs else 0
        return out

    # ---- 势力 ----
    def find_force_table(self):
        if self._force_table is None:
            self._force_table = _forces.find_table(self._pm)
        return self._force_table

    def force_idx_of(self, ptr):
        return _forces.idx_of(self.find_force_table(), ptr)

    def force_name(self, idx):
        return _forces.name_of(self._pm, self.find_force_table(), idx,
                               koei_decode)

    def find_player_force(self):
        return _forces.find_player(self._pm, self.find_force_table(),
                                   koei_decode)

    # ---- 城池 ----
    def find_castle_table(self):
        if self._castle_table is None:
            self._castle_table = _castles.find_table(self._pm) or 0
        return self._castle_table or None

    def castles(self):
        """读取全部有名字、人口>0 的城池及最大兵数（含设施/政策修正）。"""
        table = self.find_castle_table()
        if not table:
            return []
        return _castles.read_all(self._pm, table, self.force_idx_of)

    # ---- 国人众 ----
    def kokujin_heads(self):
        """国人众頭領 -> 国人众名（按武将 idx）。

        从内存的 200 条国人众表读取；表基址自动扫描，不硬编码。
        找不到表时返回 {}，调用方退回原来的势力显示。
        """
        if self._kokujin_table is None:
            self._kokujin_table = _kokujin.find_table(
                self._pm, self.find_table(), self.find_force_table()) or 0
        if not self._kokujin_table:
            return {}
        return _kokujin.read_heads(self._pm, self._kokujin_table,
                                   self.find_table())


def load_static(path=None):
    """读 data/game_data.json（专长表 + 成长类型表）。"""
    if path is None:
        try:
            from resources import res
        except ImportError:      # pragma: no cover
            from ..resources import res
        path = res("game_data.json")
    with open(path, encoding="utf-8") as f:
        return json.load(f)
