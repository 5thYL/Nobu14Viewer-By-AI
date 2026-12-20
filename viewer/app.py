# -*- coding: utf-8 -*-
"""信长之野望·创造 PK — 成长类型查看器（主程序）。

本文件只负责：窗口、顶栏、导航与状态、数据装载、用户数据持久化。
各业务页面在 ui/pages/ 下的 mixin 里：

    OfficerPages  武将：列表 + 详情
    GrowthPages   成长类型：列表 + 详情
    SkillPages    专长：列表 + 详情
    TeamPages     配队
    CastlePages   城池（真实内存数据）
    DeployPages   部署（真实城池 + 本地部署计划）

内存采集在 memread/，静态数据在 data/，说明见 docs/。
"""

import ctypes
import ctypes.wintypes as wt
import difflib
import json
import os
import struct
import subprocess
import sys
import tkinter as tk
from tkinter import ttk, messagebox

from memread import Game, load_static

# 离线演示/重构：设置 NOBU14VIEWER_SNAPSHOT=1（或快照文件路径）时，
# 用导出的游戏快照代替 NOBU14PK.exe 进程内存；默认路径 data/game_snapshot.json。
if os.environ.get("NOBU14VIEWER_SNAPSHOT"):
    from snapshot_mode import SnapshotGame as Game

import officermeta as om
from officermeta import debut_sort_key
from ui.theme import *
from ui.columns import *
from ui.winutil import enable_dark_titlebar
from ui.thin_scrollbar import install_overlay_scrollbar
from ui.pagestate import PageState
from ui.pages import (CommonPages, OfficerPages, GrowthPages, SkillPages,
                      TeamPages, MarksPages, CastlePages, DeployPages)
from valuemap import condition_of
import userdata as ud

# 兼容历史写法
_debut_sort_key = debut_sort_key

# 所有页面 key（每个实体 = 列表页 + 详情页）
PAGE_KEYS = ("list", "officer",           # 武将
             "allgrowth", "growth",       # 成长类型
             "allskill", "skill",         # 专长
             "team",                       # 配队
             "allcastles", "castle",       # 城池
             "deploy")                    # 部署

# 页面 -> 所属页签（顶栏高亮用）
TAB_OF_PAGE = {
    "list": "list", "officer": "list",
    "allgrowth": "allgrowth", "growth": "allgrowth",
    "allskill": "allskill", "skill": "allskill",
    "team": "team",
    "allcastles": "castles", "castle": "castles",
    "deploy": "deploy",
}

# 页签 -> 该页签的「主列表页」（返回的终点）
TAB_ROOT = {
    "list": "list",
    "allgrowth": "allgrowth",
    "allskill": "allskill",
    "team": "team",
    "castles": "allcastles",
    "deploy": "deploy",
}

# 哪些页面是"主列表页"
ROOT_PAGES = ("list", "allgrowth", "allskill", "team",
              "allcastles", "deploy")


class App(CommonPages, OfficerPages, GrowthPages, SkillPages, TeamPages,
          MarksPages, CastlePages, DeployPages, tk.Tk):
    """主窗口。

    页面 key：
        list       武将列表          officer   武将详情
        allgrowth  成长类型列表      growth    成长类型详情
        allskill   专长列表          skill     专长详情
        team       配队
    """

    # 页面/页签常量（mixin 里通过 self 访问）
    PAGE_KEYS = PAGE_KEYS
    TAB_OF_PAGE = TAB_OF_PAGE
    _TAB_OF_PAGE = TAB_OF_PAGE

    def __init__(self):
        # 必须在创建 Tk 之前声明 DPI 感知，否则打包后 Windows 会做位图拉伸，
        # 导致窗口几何被缩放、内容被裁切。
        try:
            ctypes.windll.shcore.SetProcessDpiAwareness(1)
        except Exception:
            try:
                ctypes.windll.user32.SetProcessDPIAware()
            except Exception:
                pass

        super().__init__()
        # 先隐藏窗口，等标题栏套好深色再显示，避免启动白闪
        self.withdraw()

        self.title("信长之野望·创造 PK — 成长类型查看器 - AI抄Van大版")
        self.geometry("1580x900")
        self.configure(bg=BG)
        self.minsize(1000, 600)
        self.protocol("WM_DELETE_WINDOW", self._on_close)

        # 按实际屏幕可用区域收敛初始尺寸，避免超出屏幕
        try:
            self.update_idletasks()
            sw = self.winfo_screenwidth()
            sh = self.winfo_screenheight()
            w = min(1580, max(1000, sw - 80))
            h = min(900, max(600, sh - 100))
            x = max(0, (sw - w) // 2)
            y = max(0, (sh - h) // 3)
            self.geometry(f"{w}x{h}+{x}+{y}")
        except Exception:
            pass

        self.game = None
        self.offs = []
        self.static = load_static()
        self.gt_by_id = {g["id"]: g for g in self.static["growth_types"]}
        self.sk_by_id = {s["id"]: s for s in self.static["skills"]}

        self.corps_list = []       # [(cid, label, count)]
        self.cur_corps = None      # None = 全部，否则 cid
        self.player_cid = None

        self._cur_officer = None       # 当前武将（dict）
        self._current_growth = None    # 当前成长类型（dict）
        self._current_skill = None     # 当前专长 id
        # 导航状态
        self._meta = {}          # addr -> meta 行（对齐后的）
        self._cur = None                                  # 当前渲染的页
        self._state = {t: PageState(t, TAB_ROOT[t]) for t in TAB_ROOT}   # 每页签停留页
        self._history = []                                # 全局长链历史

        # 属性显示开关：base=基准 82(+¹³)（排序按82）/ current=当前 95。
        # 只影响显示和排序，不改内存、不写 userdata。
        self.stat_mode = "base"

        # 用户数据：标记 / 配队
        self.user_data = ud.load()
        self.marked = set(self.user_data.get("marked", []))
        self.teams = self.user_data.get("teams") or [{
            "name": "配队 1", "members": [], "deployed": False}]
        self.active_team = min(self.user_data.get("active_team", 0),
                               len(self.teams) - 1)
        self._by_idx = {}
        self._team_dirty = False
        # 城池（内存实时读取） + 本地前线/部署计划（持久化到 userdata）
        self.castles = []
        self.frontline_ids = set()
        self.rear_ids = set()
        self.deployments = {}
        self._deploy_active = None
        self._deploy_dirty = False
        self._load_castle_plan(self.user_data)

        self._build()

        # 自绘深色标题栏（不依赖 DWM，系统无法重置）
        try:
            self._setup_custom_titlebar()
        except Exception:
            import traceback
            traceback.print_exc()
            try:
                self.overrideredirect(False)
            except Exception:
                pass

        self.deiconify()
        self.update_idletasks()
        self.after(140, self._prewarm_filter)
        # Tk 回调里的异常默认只打到 stderr（打包成窗口程序后根本看不到），
        # 表现为"点了没反应/直接崩"。这里统一记录到文件并提示。
        self.report_callback_exception = self._on_tk_error

        self.after(200, self.refresh)

    def _setup_custom_titlebar(self):
        """保留系统标题栏（任务栏图标/关闭按钮正常），只做深色化。

        之前自绘边框虽然颜色绝对可控，但 overrideredirect 窗口不进任务栏、
        没有关闭按钮，体验更差。这里改用 DWM + 定期重申的方式保持深色。
        """
        self._tb_retries = 0
        self._dark_now()
        # DWM 属性会被系统在多种时机重置，定期检查并重申。
        # 只在颜色确实变浅时才重设，避免无谓开销。
        self.after(120, self._dark_watch)

    def _dark_watch(self):
        try:
            if self._titlebar_is_dark():
                # 已深色，降低检查频率
                self.after(3000, self._dark_watch)
            else:
                self._dark_now()
                self.after(500, self._dark_watch)
        except Exception:
            pass

    def _titlebar_is_dark(self):
        """读取 DWM 深色属性，判断当前是否仍为深色。"""
        try:
            dwm = ctypes.windll.dwmapi
            dwm.DwmGetWindowAttribute.argtypes = [
                ctypes.c_void_p, ctypes.c_uint, ctypes.c_void_p, ctypes.c_uint]
            dwm.DwmGetWindowAttribute.restype = ctypes.c_long
            hwnd = self._root_hwnd or self.winfo_id()
            for attr in (20, 38):
                val = ctypes.c_int(0)
                hr = dwm.DwmGetWindowAttribute(
                    ctypes.c_void_p(hwnd), attr, ctypes.byref(val), 4)
                if hr == 0:
                    return bool(val.value)
        except Exception:
            pass
        return True          # 读不到就当它是好的，避免频繁重设

    def _dark_now(self):
        """立即给顶层窗口套深色标题栏（不依赖 after 延迟）。"""
        try:
            u32 = ctypes.windll.user32
            u32.GetAncestor.argtypes = [ctypes.c_void_p, ctypes.c_uint]
            u32.GetAncestor.restype = ctypes.c_void_p
            root = u32.GetAncestor(ctypes.c_void_p(self.winfo_id()), 2)
            if not root:
                root = self.winfo_id()
            self._root_hwnd = root
            enable_dark_titlebar(root)
        except Exception:
            pass

    def _dark(self):
        """兼容旧调用：转给 _dark_now。"""
        self._dark_now()

    # ==================== 错误处理 ====================
    def _on_tk_error(self, exc, val, tb):
        """Tk 回调异常：写日志 + 弹窗，绝不让界面静默失效。"""
        import traceback
        from resources import base_dir
        import os
        text = "".join(traceback.format_exception(exc, val, tb))
        try:
            path = os.path.join(base_dir(), "启动错误.log")
            with open(path, "a", encoding="utf-8") as f:
                f.write("\n" + "=" * 60 + "\n" + text)
        except Exception:
            path = "(日志写入失败)"
        try:
            messagebox.showerror(
                "出错了",
                "操作失败，程序仍在运行。\n\n%s\n\n详细日志：\n%s"
                % (val, path))
        except Exception:
            pass

    def _build(self):
        bar = tk.Frame(self, bg=BG2, height=54)
        bar.pack(fill="x", side="top")
        bar.pack_propagate(False)
        tk.Frame(bar, bg=BORDER, height=1).pack(fill="x", side="bottom")

        self.btn_refresh = tk.Button(
            bar, text="⟳  刷新", command=self.refresh,
            bg=BG3, fg=FG_GOLD, activebackground=SEL_BG, activeforeground=FG_GOLD,
            relief="flat", font=(UI_FONT, 10, "bold"), padx=14, pady=4,
            cursor="hand2", bd=0, highlightthickness=0)
        self.btn_refresh.pack(side="left", padx=(14, 4))

        # 页签：武将 / 成长类型 / 专长 / 城池 / 配队 / 部署
        self.tab_buttons = {}
        for key, label in (("list", "武将"), ("allgrowth", "成长类型"),
                           ("allskill", "专长"), ("castles", "城池"),
                           ("team", "配队"), ("deploy", "部署")):
            b = tk.Button(
                bar, text=label, command=lambda k=key: self._on_tab(k),
                bg=BG3, fg=FG_DIM, activebackground=SEL_BG,
                activeforeground=FG_GOLD, relief="flat",
                font=(UI_FONT, 10), padx=14, pady=3, cursor="hand2",
                bd=0, highlightthickness=0)
            b.pack(side="left", padx=(8 if key == "list" else 2, 0))
            self.tab_buttons[key] = b

        # 势力下拉
        tk.Label(bar, text="势力", bg=BG2, fg=FG_DIM,
                 font=(UI_FONT, 11)).pack(side="left", padx=(12, 4))
        self.var_corps = tk.StringVar(value="玩家势力")
        self.cmb_corps = ttk.Combobox(
            bar, textvariable=self.var_corps, state="readonly",
            width=22, font=(GAME_FONT, 9))
        self.cmb_corps.pack(side="left")
        self.cmb_corps.bind("<<ComboboxSelected>>", self._on_corps_change)

        self.btn_setplayer = tk.Button(
            bar, text="★", command=self._set_player_corps,
            bg=BG3, fg=FG_DIM, activebackground=SEL_BG,
            activeforeground=FG_GOLD, relief="flat", bd=0,
            font=(UI_FONT, 11), padx=6, pady=2, cursor="hand2")
        self.btn_setplayer.pack(side="left", padx=(4, 0))

        # 属性显示开关：基准 82(+¹³) / 当前 95（只影响显示/排序，不改数据）
        tk.Label(bar, text="属性", bg=BG2, fg=FG_DIM,
                 font=(UI_FONT, 11)).pack(side="left", padx=(10, 2))
        self.stat_buttons = {}
        for key, label in (("base", "基准"), ("current", "当前")):
            b = tk.Button(
                bar, text=label,
                command=lambda k=key: self._set_stat_mode(k),
                bg=BG3, fg=FG_DIM, activebackground=SEL_BG,
                activeforeground=FG_GOLD, relief="flat",
                font=(UI_FONT, 10), padx=10, pady=3, cursor="hand2",
                bd=0, highlightthickness=0)
            b.pack(side="left", padx=(2 if key == "current" else 0, 0))
            self.stat_buttons[key] = b
        self._style_stat_buttons()

        self.lbl_status = tk.Label(bar, text="", bg=BG2, fg=FG_DIM,
                                   font=(UI_FONT, 11))
        self.lbl_status.pack(side="left", padx=12)

        self.btn_back = tk.Button(
            bar, text="←  返回", command=self.go_back,
            bg=BG3, fg=FG, activebackground=SEL_BG, activeforeground=FG_GOLD,
            relief="flat", font=(UI_FONT, 11), padx=14, pady=4,
            cursor="hand2", bd=0, highlightthickness=0, state="disabled",
            disabledforeground="#55524c")
        self.btn_back.pack(side="right", padx=(4, 14))

        self.lbl_crumb = tk.Label(bar, text="", bg=BG2, fg=FG_GOLD,
                                  font=(UI_FONT, 10, "bold"))
        self.lbl_crumb.pack(side="right", padx=6)

        self.container = tk.Frame(self, bg=BG)
        self.container.pack(fill="both", expand=True)

        # 页面 key：<实体>_<层> —— 每个实体都有自己的列表页与详情页
        self.pages = {}
        for n in PAGE_KEYS:
            self.pages[n] = tk.Frame(self.container, bg=BG)

        self._build_list_page()        # 武将 · 列表
        self._build_officer_page()     # 武将 · 详情
        self._build_growth_page()      # 成长类型 · 详情
        self._build_skill_page()       # 专长 · 详情
        self._build_all_growth_page()  # 成长类型 · 列表
        self._build_all_skill_page()   # 专长 · 列表
        self._build_team_page()        # 配队
        self._build_all_castles_page() # 城池 · 列表
        self._build_castle_page()      # 城池 · 详情
        self._build_deploy_page()      # 部署
        self._install_filter_universes()
        self.navigate(PageState("list", "list"))

    def _prewarm_filter(self):
        """预热筛选弹窗（建好即销毁，不抢输入）。

        进程里第一次创建 FilterPopup 要 0.3~0.8 秒（Tk 首次建控件 / 量字体），
        之后只要 0.01 秒。放到启动阶段做掉，用户右键时就不用等。
        """
        try:
            from ui.filterpopup import FilterPopup
            p = FilterPopup(self, "预热",
                            ["預熱項目編號%03d" % i for i in range(150)],
                            None, lambda s: None)
            p.update_idletasks()
            p._close()
        except Exception:
            pass

    def _style(self, tree):
        s = ttk.Style()
        if not getattr(self, "_theme_done", False):
            s.theme_use("clam")
            s.configure("Nobu.Treeview", background=BG2, fieldbackground=BG2,
                        foreground=FG, rowheight=32, borderwidth=0,
                        font=(GAME_FONT, 12))
            s.configure("Nobu.Treeview.Heading", background=HEAD_BG,
                        foreground=FG_GOLD, font=(UI_FONT, 10, "bold"),
                        relief="flat", borderwidth=0)
            s.map("Nobu.Treeview", background=[("selected", SEL_BG)],
                  foreground=[("selected", FG_GOLD)])
            s.layout("Nobu.Treeview",
                     [("Nobu.Treeview.treearea", {"sticky": "nswe"})])

            self._theme_done = True
        tree.configure(style="Nobu.Treeview")

    def _scrolled(self, parent, tree):
        """带自动隐藏悬浮细滚动条的列表（滚动条不占布局宽度）。"""
        sb = install_overlay_scrollbar(tree)
        tree.pack(side="left", fill="both", expand=True)
        return sb

    def _on_close(self):
        """关窗：配队有未保存修改时问一下，避免误丢。"""
        if getattr(self, "_team_dirty", False):
            r = messagebox.askyesnocancel(
                "保存配队", "配队有未保存的修改，要保存吗？\n\n"
                          "是 = 保存并退出\n否 = 不保存退出\n取消 = 不退出")
            if r is None:
                return
            if r:
                self._persist_userdata()
        self.destroy()

    # ==================== 页面路由 ====================
    # 列表页填充；新增页签时只改这张表
    _FILLERS = {
        "list": lambda self: self._fill_list(),
        "allgrowth": lambda self: self._fill_all_growth(),
        "allskill": lambda self: self._fill_all_skill(),
        "team": lambda self: (self._team_refresh_list(),
                              self._refresh_marked_panel(),
                              self._team_refresh_members()),
        "allcastles": lambda self: self._fill_all_castles(),
        "deploy": lambda self: self._deploy_refresh_all(),
    }

    # ==================== 导航 ====================
    #   navigate(state)  记录历史 + 渲染
    #   _render(state)   只负责画（路由到 _page_<name>）
    #   go_back()        沿全局历史一路回退
    def navigate(self, state, push=True):
        """切到一个页面。这是唯一的页面切换入口。

        push=True 时把当前页面压入全局历史，因此「返回」可以跨页签、
        一路点回最初的位置。主动点页签会清空历史（见 _on_tab）。
        """
        if push and self._cur is not None and self._cur != state:
            self._history.append(self._cur)

        self._cur = state
        self._state[state.tab] = state
        self._render(state)

    def _render(self, state):
        """画出 state 描述的页面。不碰历史。"""
        if state.page in ROOT_PAGES:
            self._fill_root_page(state.page)

        for f in self.pages.values():
            f.pack_forget()
        self.pages[state.page].pack(fill="both", expand=True)
        self.current_page = state.page

        draw = getattr(self, "_page_" + state.page, None)
        if draw is not None:
            draw(state)

        self._sync_tabs(state.tab)
        if state.page in ROOT_PAGES:
            self.lbl_crumb.config(text="")
        self._update_back_button()

    def _fill_root_page(self, name):
        """填充某个页签的列表页（幂等）。"""
        fn = self._FILLERS.get(name)
        if fn is None:
            return
        try:
            fn(self)
        except Exception:
            pass                        # 列表页填充失败不应打断导航

    def _sync_tabs(self, key):
        for k, b in self.tab_buttons.items():
            b.config(bg=SEL_BG if k == key else BG3,
                     fg=FG_GOLD if k == key else FG_DIM)

    def _current_tab(self):
        return self._cur.tab if self._cur else None

    def _update_back_button(self):
        """历史非空即可返回；在详情页时也允许回到本页签列表。"""
        if self._cur is None:
            self.btn_back.config(state="disabled")
            return
        can = bool(self._history)
        if not can and self._cur.page != TAB_ROOT[self._cur.tab]:
            can = True
        self.btn_back.config(state="normal" if can else "disabled")

    def go_back(self):
        """沿全局历史回退一格；历史空了就回本页签列表。"""
        if self._history:
            state = self._history.pop()
            self._cur = state
            self._state[state.tab] = state
            self._render(state)
            return
        if self._cur is not None and self._cur.page != TAB_ROOT[self._cur.tab]:
            root = PageState(self._cur.tab, TAB_ROOT[self._cur.tab])
            self._cur = root
            self._state[root.tab] = root
            self._render(root)
        else:
            self._update_back_button()

    def _on_tab(self, key):
        """点顶栏页签。

        · 主动切页签 = 打断长链（清空历史）
        · 同页签再点一次 = 回该页签的列表首页
        """
        root = TAB_ROOT[key]
        cur_tab = self._cur.tab if self._cur else None

        if key == cur_tab:
            if self._cur.page != root:
                self._history.clear()
                state = PageState(key, root)
                self._cur = state
                self._state[key] = state
                self._render(state)
            return

        # 切到别的页签：断链，恢复该页签上次停留的页面
        self._history.clear()
        state = self._state.get(key) or PageState(key, root)
        self._cur = state
        self._render(state)

    def _reload(self, state):
        """数据变了（刷新 / 换势力）后按实体重绘，尽量保持原页面。"""
        page = state.page
        if page == "officer" and state.officer:
            fresh = self._by_idx.get(state.officer.get("idx", -1))
            if fresh is None:
                state = PageState(state.tab, TAB_ROOT[state.tab])
            else:
                state = state.with_officer(fresh)
        elif page == "growth":
            g = self._growth_by_id(state)
            if g is None:
                state = PageState(state.tab, TAB_ROOT[state.tab])
            else:
                state = PageState(state.tab, page, officer=state.officer,
                                  growth=g)
        elif page == "castle" and state.castle:
            fresh = self._castle_by_id(state.castle.get("id"))
            if fresh is None:
                state = PageState(state.tab, TAB_ROOT[state.tab])
            else:
                state = PageState(state.tab, page, castle=fresh)
        self._state[state.tab] = state
        self._render(state)

    def _reload_current_page(self):
        if self._cur is None:
            return
        self._reload(self._cur)

    # ==================== 静态数据（对齐后）====================
    def meta_of(self, o):
        """该武将对应的 meta 行；动态武将返回 None。"""
        if not o:
            return None
        return self._meta.get(o.get("addr", 0))

    def meta_value(self, o, key, default=0):
        v = om.row_field(self.meta_of(o), key, default)
        # 动态武将（养女、女儿等）没有静态 meta，用内存记录里的年字段兜底
        if key in ("birth", "death") and self._placeholder_years(o):
            return default
        if not v and o and key in ("birth", "death"):
            v = o.get(key, default)
        return v

    @staticmethod
    def _placeholder_years(o):
        """游戏给特殊/虚构武将的占位生卒年，不是真实数据。"""
        if not o:
            return False
        b = o.get("birth", 0)
        d = o.get("death", 0)
        return b == 65535 or (b == 1400 and d == 1700)

    @staticmethod
    def _present(o):
        """当前这一局里是否真的登场。

        「武将情報→家臣」列表的过滤条件是：记录状态 +0xAC == 3（正常武将）
        且登场状态 +0x136 ∈ {0x03, 0x07}。
        +0x136=0/1 是未元服/未登场（1265人，debut 都晚于当前年，service=0）；
        0x07=已登场；0x03=浪人登场；0x08=未登场（43个未启用占位特典）。
        这不能用 +0xA0 势力判断：用户新造的浪人 force=0 也在列表里。

        +0x104=0x0106 是另一层 extra/追加标记（19人=12特典+7普通），
        不是这个列表的过滤条件；列表里大量 +0x104=0x0101 的普通武将也在。

        注意：只读当前局（存档已载入）时有效；若停在「登场、待命」
        新游戏配置界面，当前局被卸载，全部特典会暂时变回未登场。
        """
        if not o:
            return False
        return (o.get("state") == 3
                and o.get("appear_status") in (0x03, 0x07))

    @staticmethod
    def _is_bonus(o):
        """是否是「特典」占位武将。

        特典在内存里的特征是：state=3，且生/没年使用占位日期
        （生年 1400、没年 1700）。当前这一局有 55 个：12 个启用、
        43 个未启用。不能用 +0x104=0x0106 判断——那 19 人里有 7 个
        是普通 extra 武将，不是特典。
        """
        return (bool(o) and o.get("state") == 3
                and o.get("birth") == 1400 and o.get("death") == 1700)

    def tactic_coverage(self):
        """有多少名武将从游戏内存里读到了战法编号。"""
        got = sum(1 for o in self.offs if o.get("tactic_id") is not None)
        self.live_hit = got
        return got

    def debut_of(self, o):
        """登场列显示值。

        - 常规武将：已登场/登场年 <= 当前年 →「是」；否则显示登场年（+0xC0）。
        - 特典武将（state=3、生年 1400 / 没年 1700 的占位记录）：
          已登场 →「是」；未启用（+0x136=8）→「未启用」；
          已启用但还没登场 → 登场年。
        - 其它占位记录（如生年 65535 的「預備預備」）→「—」。

        常规武将按登场年判断（如百地三太夫 1532 <= 1534）；
        特典是否启用/登场则看内存的 +0x136，不能按年份判断。
        登场年本身总是直接读内存记录 +0xC0。
        """
        if not o:
            return "—"
        yr = o.get("debut", 0)
        if self._is_bonus(o):
            if self._present(o):
                return "是"
            if o.get("appear_status") == 0x08:
                return "未启用"
            return str(yr) if yr else "—"
        if self._placeholder_years(o):
            return "—"
        if self._present(o) or (yr and yr <= om.CURRENT_YEAR):
            return "是"
        return str(yr) if yr else "—"

    def tactic_name(self, o):
        """战法名。

        从游戏内存直接读编号——走的是游戏自己的链表
        （记录 +0x84 → 哨兵 → 节点 +8 → 战法表条目），实测 2365/2365 一致。
        编号读不到时才退回内置静态表。整个链路不涉及任何第三方工具。
        """
        if o:
            tid = o.get("tactic_id")
            if tid is not None:
                nm = self.tactic_by_id().get(int(tid))
                if nm:
                    return nm
        t = self.meta_value(o, "tactic", "") or ""
        return t

    def tactic_of(self, o):
        """战法名；取不到时显示「—」。"""
        return self.tactic_name(o) or "—"

    def tactic_by_id(self):
        """编号 -> 战法名（静态表，来自游戏战法表顺序）。"""
        mp = getattr(self, "_tac_by_id", None)
        if mp is None:
            import resources as res
            try:
                with open(res.res("tactic_by_id.json"), encoding="utf-8") as f:
                    mp = {int(k): str(v) for k, v in json.load(f).items()}
            except Exception:
                mp = {}
            self._tac_by_id = mp
        return mp

    # 专长类别 / 强度（逆向自游戏专长表的两个字段）
    # 专长的效果关键词（日文 -> 中文），来自 atwiki 特性表的「効果」列
    SKILL_TOK = {
        "移動": "移动", "常攻": "常时攻击", "常守": "常时守备",
        "発攻": "发动时攻击", "発守": "发动时守备", "包囲": "包围",
        "形態": "形态", "挟撃": "夹击", "労力": "劳力", "設営": "设营",
        "延長": "延长", "開発": "开发", "逃走率": "逃走率", "影響": "影响",
        "腰兵": "腰兵", "混乱": "混乱", "行動不能": "行动不能",
        "経験": "经验", "民忠": "民忠", "整備": "整备", "築城": "筑城",
        "信用": "信用", "獲得": "获得", "忠誠": "忠诚", "捕縛率": "捕缚率",
        "各項目": "各项目", "叛心": "叛心", "特殊": "特殊",
    }
    # 专长类别 / 强度（逆向自游戏专长表，作为没有 wiki 数据时的兜底）
    SKILL_CAT = {0: "统率", 1: "武勇", 2: "知略", 3: "政治", 4: "内政",
                 5: "合战", 6: "役职", 7: "官位", 9: "内部"}
    SKILL_STR = {0: "无", 10: "极弱", 20: "弱", 30: "略微", 40: "普通",
                 50: "大幅", 60: "极大幅", 70: "最高"}

    def skill_effect(self, name):
        """专长的类别与强度（静态表，逆向自游戏专长表）。"""
        tbl = getattr(self, "_sk_eff", None)
        if tbl is None:
            import resources as res
            try:
                with open(res.res("skill_effects.json"), encoding="utf-8") as f:
                    tbl = {r["name"]: r for r in json.load(f)}
            except Exception:
                tbl = {}
            self._sk_eff = tbl
        return tbl.get(name) or {}

    def skill_effect_text(self, name):
        """拼出专长的效果串：优先用 atwiki 的 効果/発動率，没有就退回强度档。"""
        r = self.skill_effect(name)
        if not r:
            return ""
        parts = []
        sysname = r.get("system_jp") or self.SKILL_CAT.get(r.get("cat"), "")
        sysname = {"合戦": "合战", "内政": "内政", "役職": "役职",
                   "統率": "统率", "武勇": "武勇", "知略": "智略",
                   "政治": "政治", "官位": "官位"}.get(sysname, sysname)
        if sysname:
            parts.append("【系统】" + sysname)
        if r.get("rank"):
            parts.append("【等级】" + str(r["rank"]))
        if r.get("rate"):
            parts.append("【发动率】%s%%" % r["rate"])
        eff = r.get("effect") or []
        if eff:
            bits = []
            for e in eff:
                k = self.SKILL_TOK.get(e["key"], e["key"])
                v = e.get("val")
                bits.append(k + e["dir"] + (str(v) if v is not None else ""))
            parts.append("【效果】" + "、".join(bits))
        elif r.get("amount"):
            parts.append("【强度】%s（%d）" % (
                self.SKILL_STR.get(r["amount"], str(r["amount"])), r["amount"]))
        return "　".join(parts)

    def skill_full_text(self, sid):
        """专长说明 + 详细数值（系统 / 等级 / 发动率 / 效果）。"""
        s = self.sk_by_id.get(sid) or {}
        bits = []
        if s.get("desc"):
            bits.append(s["desc"])
        nm = s.get("name", "")
        if nm:
            eff = self.skill_effect_text(nm)
            if eff:
                bits.append(eff)
        return "　".join(bits)

    def _tactic_table(self):
        """战法静态表（懒加载一次）。"""
        tbl = getattr(self, "_tac_eff", None)
        if tbl is None:
            import resources as res
            try:
                with open(res.res("tactic_effects.json"), encoding="utf-8") as f:
                    tbl = {r["name"]: r for r in json.load(f)}
            except Exception:
                tbl = {}
            self._tac_eff = tbl
        return tbl

    def tactic_meta(self, name):
        """战法的整条静态数据（效果 / 系统 / 采配）。"""
        return self._tactic_table().get(name) or {}

    def tactic_effect(self, name):
        """战法效果（静态表，逆向自游戏战法表的数值参数）。"""
        return (self._tactic_table().get(name) or {}).get("effects") or []

    def _fresh_officer(self, o):
        """返回该武将的最新数据（刷新后旧 dict 会过期）。"""
        if not o:
            return o
        return self._by_idx.get(o.get("idx", -1), o)

    def _growth_by_id(self, state):
        """取 state 指定的成长类型 dict。"""
        if state.growth:
            return self.gt_by_id.get(state.growth.get("id"))
        if state.officer:
            return self.gt_by_id.get(state.officer.get("growth"))
        return None

    def _on_corps_change(self, evt=None):
        label = self.var_corps.get()
        for cid, lab, _n, _ld in self.corps_list:
            if lab == label:
                self.cur_corps = cid
                break
        else:
            self.cur_corps = None
        self._fill_list()
        # 切势力后，详情页里的「拥有该成长类型/专长的武将」要跟着重算
        self._reload_current_page()

    def _style_stat_buttons(self):
        for key, b in getattr(self, "stat_buttons", {}).items():
            on = key == getattr(self, "stat_mode", "base")
            b.configure(bg=SEL_BG if on else BG3,
                        fg=FG_GOLD if on else FG_DIM)

    def _set_stat_mode(self, mode):
        """顶栏 基准/当前 开关：只重绘显示，不重新读游戏，也不写盘。"""
        if mode not in ("base", "current") or mode == getattr(self, "stat_mode", "base"):
            return
        self.stat_mode = mode
        self._style_stat_buttons()
        # 旧筛选里存的是切换前的显示字符串（82 vs 95 / 82(+¹³)）；属性列的
        # 筛选在切模式时清掉，否则新值一个都匹配不上。其它筛选保留。
        for name in ("tbl_list", "tbl_officer", "tbl_growth", "tbl_skill",
                     "tbl_team_members", "tbl_castle_officers",
                     "tbl_deploy_members"):
            tree = getattr(self, name, None)
            if tree is not None:
                for col in STAT_BASE_COLS:
                    tree.filters.pop(col, None)
        # 非当前页面的表也要下次进来就是新样式：重算已有数据，不重置排序。
        self._fill_list()
        try:
            self._team_refresh_members()
        except Exception:
            pass
        try:
            self._deploy_refresh_members()
        except Exception:
            pass
        self._reload_current_page()
        self.update_idletasks()

    def _no_force_members(self):
        """无势力的武将：势力指针为 0，且是有名字的真实武将。"""
        return [o for o in self.offs
                if not o["force"] and o["name"].strip()]

    def _corps_members(self):
        if self.cur_corps is None:
            # 全部势力：所有有名字的武将（含有势力 + 无势力）
            return [o for o in self.offs if o["name"].strip()]
        if self.cur_corps == "__none__":
            return self._no_force_members()
        return [o for o in self.offs if o["force"] == self.cur_corps]

    def _force_label(self, cid):
        """势力序号 -> 势力名（缓存）。"""
        if not cid:
            return "—"
        return getattr(self, "_force_names", {}).get(cid, f"#{cid}")

    def _corps_label(self, o):
        """「势力」列显示：国人众頭領显示国人众名，其余显示原势力名。"""
        if o and o.get("kokujin"):
            return o["kokujin"]
        return self._force_label((o or {}).get("force", 0))

    def castle_of(self, o):
        """武将在城 / 移动 / 部队状态下的正式所属城池；取不到显示 —。"""
        return (o or {}).get("castle") or "—"

    def action_of(self, o):
        """武将当前行为（游戏「命令」列：密谈 / 建设 / 返回 / 去某城…）。"""
        return (o or {}).get("action") or "—"

    def _install_filter_universes(self):
        """给各表注入列筛选的「全部」值域（全量数据，不受上方势力筛选影响）。"""
        for name in ("tbl_list", "tbl_officer", "tbl_growth", "tbl_skill",
                     "tbl_allgrowth", "tbl_allskill",
                     "tbl_team_members", "tbl_team_skills",
                     "tbl_castle_officers", "tbl_deploy_members",
                     "tbl_deploy_skills"):
            tree = getattr(self, name, None)
            if tree is not None:
                tree.universe_func = self._filter_universe

    def _filter_universe(self, col):
        """某一列的全量值域（所有势力 / 所有武将 / 所有专长等）。

        FilterPopup 的「全部」/全选 以它为准，避免只选了当前势力的值、
        切到别的势力后把别处独有的值过滤掉。
        """
        offs = self.offs
        if col == "name":
            vals = [o["name"] for o in offs]
            vals += [g["name"] for g in self.static["growth_types"]]
            vals += [s["name"] for s in self.static["skills"]]
        elif col in STAT_BASE_COLS:
            # 与表格里当前显示的文字一致（基准=82(+¹³)，当前=95）。
            vals = []
            for base, exp_key in STAT_EXP_PAIRS:
                if base == col:
                    vals = [self._stat_text(o.get(base, 0),
                                            o.get(exp_key, 0)) for o in offs]
                    break
        elif col == "growth":
            vals = [g["name"] for g in self.static["growth_types"]]
        elif col == "tactic":
            vals = [self.tactic_of(o) for o in offs]
            vals += list(self.tactic_by_id().values())
        elif col == "service":
            vals = [self.debut_of(o) for o in offs]
        elif col == "corps":
            vals = [self._corps_label(o) for o in offs] + ["—"]
        elif col == "castle":
            vals = [self.castle_of(o) for o in offs] + ["—"]
        elif col == "action":
            vals = [self.action_of(o) for o in offs] + ["—"]
        elif col == "cond":
            vals = []
            for g in self.static["growth_types"]:
                for e in g["skills"]:
                    vals.append(condition_of(e["val"]))
            vals += ["·", "双击查看该武将的详情"]
        elif col == "mark":
            vals = [MARK_ON, MARK_OFF]
        else:
            return None
        return sorted(set(vals))

    def refresh(self):
        self.lbl_status.config(text="正在读取游戏内存…")
        self.update_idletasks()
        # 刷新时清空所有排序和筛选
        for t in (self.tbl_list, self.tbl_growth, self.tbl_skill):
            t.sort_stack = []
            t.filters = {}
        try:
            if self.game:
                self.game.close()
            self.game = Game()
            self.offs = self.game.officers()
            # 去掉空记录（预备位），但保留 idx 以对齐修改器列表
            self.offs = [o for o in self.offs if not o.get("blank")]
            # 国人众：頭領记录本身 force=0，但属于国人众。用国人众表
            # （200 条，自动扫描）的頭領指针补出名称，供「势力」列显示。
            try:
                k_heads = self.game.kokujin_heads()
            except Exception:
                k_heads = {}
            for o in self.offs:
                o["kokujin"] = k_heads.get(o.get("idx", -1), "")
            # idx -> officer 索引（标记/配队用）
            self._by_idx = {o.get("idx", -1): o for o in self.offs
                            if o.get("idx", -1) >= 0}
            # 按记录顺序把武将对齐到静态 meta（动态武将会错位，见 officermeta.align）
            self._meta = om.align(self.offs)
            # 当前游戏年用内存推导值覆盖（登场列据此判断「是 / 年份」）
            om.set_current_year(getattr(self.game, "current_year", 0))
            # 战法：直接从游戏内存读（编号 → 内置名表）
            self.tactic_coverage()

            # 玩家势力：用户手动指定(★) / 游戏内存直接读取
            saved_pid = self.user_data.get("player_cid")
            if saved_pid in (None, ""):
                saved_pid = None
            groups = {}
            for o in self.offs:
                if o["force"]:
                    groups.setdefault(o["force"], []).append(o)
            # 缓存势力名（idx -> 名）
            self._force_names = {}
            for fid in groups:
                nm = self.game.force_name(fid)
                self._force_names[fid] = nm if nm else f"势力{fid}"

            self._player_src = None
            player_force = None
            if saved_pid is not None and saved_pid in groups:
                player_force = saved_pid
                self._player_src = "saved"
            else:
                # 直接读游戏内存的玩家势力（记录 +0x1C 非零的那条）
                try:
                    pf = self.game.find_player_force()
                    if pf and pf.get("idx") in groups:
                        player_force = pf["idx"]
                        self._player_src = "game"
                except Exception:
                    pass
            self.player_cid = player_force

            def _flabel(fid):
                return self._force_names.get(fid, f"势力{fid}")

            self.corps_list = []
            items = []
            if self.player_cid is not None and self.player_cid in groups:
                ms = groups[self.player_cid]
                nm = _flabel(self.player_cid)
                tag = "我的势力" if self._player_src == "saved" else "玩家"
                lab = f"{tag} · {nm}（{len(ms)} 人）"
                self.corps_list.append((self.player_cid, lab, len(ms), nm))
                items.append(lab)
            ordered = sorted(groups.items(), key=lambda x: -len(x[1]))
            for c, ms in ordered:
                if c == self.player_cid:
                    continue
                if len(self.corps_list) >= 41:
                    break
                nm = _flabel(c)
                lab = f"{nm}（{len(ms)} 人）"
                self.corps_list.append((c, lab, len(ms), nm))
                items.append(lab)
            n_none = len(self._no_force_members())
            n_all = sum(len(v) for v in groups.values()) + n_none
            if self.player_cid is None:
                # 没识别出玩家势力：把「全部势力」放到最前面
                items.insert(0, f"全部势力（{n_all} 人）")
                self.corps_list.insert(0, (None, f"全部势力（{n_all} 人）",
                                           n_all, "全部"))
            else:
                self.corps_list.append((None, f"全部势力（{n_all} 人）",
                                        n_all, "全部"))
                items.append(f"全部势力（{n_all} 人）")
            # 无势力（浪人 / 未仕官 / 未登场）
            lab_none = f"无势力（{n_none} 人）"
            self.corps_list.append(("__none__", lab_none, n_none, "无势力"))
            items.append(lab_none)

            self.cmb_corps["values"] = items
            if items:
                self.var_corps.set(items[0])
                self.cur_corps = self.corps_list[0][0]

            self._fill_list()
            # 城池表（含人口/兵舍与设施/政策修正）；同时绑定城内武将
            self._load_castles_from_game()
            n = len(self._corps_members())
            hint = ""
            if self._player_src == "saved":
                hint = "　|　已记住「我的势力」"
            elif self._player_src != "game":
                hint = "　|　未识别玩家势力：请在下拉选好势力后点「★」指定"
            src = ("游戏快照" if getattr(self.game, "is_snapshot", False)
                   else f"PID {self.game.pid}")
            self.lbl_status.config(
                text=f"已连接 {src}　|　武将 {len(self.offs)} 人"
                     f"　|　当前 {n} 人　|　城池 {len(self.castles)} 座{hint}")
            # 详情页按实体重新解析后重绘（数据可能变了）
            self._reload_current_page()
            # 立刻把积压的布局算完。
            # 否则这些任务会攒到「第一次点开筛选框」时才执行，
            # 表现为弹窗打开很卡（实测 0.5~0.8 秒）。
            self.update_idletasks()
        except Exception as e:
            self.lbl_status.config(text=f"读取失败：{e}")
            messagebox.showerror("错误", str(e))

    def _set_player_corps(self):
        """把当前下拉选中的势力设为「我的势力」并记住；再点一次取消。"""
        cid = self.cur_corps
        if cid is None or cid == "__none__":
            self.lbl_status.config(text="「全部势力 / 无势力」不能设为我的势力")
            return
        if self.user_data.get("player_cid") == cid:
            # 取消指定：回到自动识别（游戏内存）
            self._persist_field("player_cid", None)
            self.player_cid = None
            self._player_src = None
            try:
                pf = self.game.find_player_force()
                if pf:
                    self.player_cid = pf["idx"]
                    self._player_src = "game"
            except Exception:
                pass
            self._rebuild_corps_items()
            self.lbl_status.config(text="已取消「我的势力」指定，改回自动识别")
            return
        self._persist_field("player_cid", cid)
        self.player_cid = cid
        self._player_src = "saved"
        self._rebuild_corps_items()
        self.lbl_status.config(text="已记住「我的势力」，下次启动沿用")

    def _rebuild_corps_items(self):
        """按当前 player_cid 重建下拉标签（不重新读内存）。"""
        groups = {}
        for o in self.offs:
            if o["force"]:
                groups.setdefault(o["force"], []).append(o)

        def _flabel(fid):
            return getattr(self, "_force_names", {}).get(fid, f"势力{fid}")

        self.corps_list = []
        items = []
        if self.player_cid is not None and self.player_cid in groups:
            ms = groups[self.player_cid]
            nm = _flabel(self.player_cid)
            tag = "我的势力" if self._player_src == "saved" else "玩家"
            lab = f"{tag} · {nm}（{len(ms)} 人）"
            self.corps_list.append((self.player_cid, lab, len(ms), nm))
            items.append(lab)
        for c, ms in sorted(groups.items(), key=lambda x: -len(x[1])):
            if c == self.player_cid or len(self.corps_list) >= 41:
                continue
            nm = _flabel(c)
            lab = f"{nm}（{len(ms)} 人）"
            self.corps_list.append((c, lab, len(ms), nm))
            items.append(lab)
        n_none = len(self._no_force_members())
        n_all = sum(len(v) for v in groups.values()) + n_none
        if self.player_cid is None:
            items.insert(0, f"全部势力（{n_all} 人）")
            self.corps_list.insert(0, (None, f"全部势力（{n_all} 人）",
                                       n_all, "全部"))
        else:
            self.corps_list.append((None, f"全部势力（{n_all} 人）",
                                    n_all, "全部"))
            items.append(f"全部势力（{n_all} 人）")
        lab_none = f"无势力（{n_none} 人）"
        self.corps_list.append(("__none__", lab_none, n_none, "无势力"))
        items.append(lab_none)

        keep = self.var_corps.get()
        self.cmb_corps["values"] = items
        if keep in items:
            self.var_corps.set(keep)
        elif items:
            self.var_corps.set(items[0])
            self.cur_corps = self.corps_list[0][0]
        self._fill_list()

    def _file_data(self):
        """读回磁盘上最后一次保存的内容（不覆盖内存里未保存的配队修改）。"""
        try:
            d = ud.load()
        except Exception:
            d = {}
        if not isinstance(d, dict):
            d = {}
        d.setdefault("marked", [])
        d.setdefault("teams", [{"name": "配队 1", "members": [],
                                "deployed": False}])
        d.setdefault("active_team", 0)
        d.setdefault("player_cid", None)
        d.setdefault("frontline_castles", [])
        d.setdefault("rear_castles", [])
        d.setdefault("deployments", {})
        return d

    def _persist_marks(self):
        """只写「标记」——标记是即时保存的。"""
        d = self._file_data()
        d["marked"] = sorted(self.marked)
        ud.save(d)
        self.user_data = d

    def _persist_field(self, key, value):
        """只写单个字段（如 player_cid），不动配队。"""
        d = self._file_data()
        d[key] = value
        ud.save(d)
        self.user_data = d

    def _persist_userdata(self):
        """保存「标记 + 配队」——只有点「保存」才调用。"""
        d = self._file_data()
        d["marked"] = sorted(self.marked)
        d["teams"] = self.teams
        d["active_team"] = self.active_team
        ud.save(d)
        self.user_data = d
        self._team_dirty = False


if __name__ == "__main__":
    # 打包成窗口程序后 stdout/stderr 为 None，先兜底
    if sys.stdout is None:
        sys.stdout = open(os.devnull, "w", encoding="utf-8")
    if sys.stderr is None:
        sys.stderr = open(os.devnull, "w", encoding="utf-8")

    try:
        app = App()
        app.mainloop()
    except Exception:
        import traceback
        detail = traceback.format_exc()
        try:
            log = os.path.join(os.path.dirname(os.path.abspath(sys.argv[0])),
                               "启动错误.log")
            with open(log, "w", encoding="utf-8") as f:
                f.write(detail)
        except Exception:
            pass
        try:
            root = tk.Tk()
            root.withdraw()
            messagebox.showerror("启动失败", detail[-1500:])
            root.destroy()
        except Exception:
            pass
        raise
