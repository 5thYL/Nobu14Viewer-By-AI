# -*- coding: utf-8 -*-
"""「导入配队」选择弹窗（深色无边框，不沿用系统白底菜单）。"""

import tkinter as tk

from .theme import *
from .clipboard import bind_listbox
from .thin_scrollbar import install_overlay_scrollbar
import pinyin


class TeamImportDialog(tk.Toplevel):
    """从现有配队里选一个，把成员导入指定目标（已标记武将 / 城池部署成员）。"""

    W, H = 390, 480

    def __init__(self, master, teams, initial_index, on_import, hint=None,
                 hide_deployed=False):
        super().__init__(master)
        self.overrideredirect(True)
        self.configure(bg=BORDER)
        self._teams = list(teams or [])
        # 部署页导入时隐藏配队页勾了「已部署」的配队；配队页自己的导入不受影响。
        self._hide_deployed = hide_deployed
        self._on_import = on_import
        self._hint = hint or ("选一个配队，把成员合并进「已标记武将」"
                              "（不清空原标记）")
        self._filtered = []          # 当前列表显示的配队索引
        self._selected = None        # 当前选中配队的原索引
        self._initial_index = initial_index
        self._query = tk.StringVar()

        wrap = tk.Frame(self, bg=BG2, padx=1, pady=1)
        wrap.pack(fill="both", expand=True)

        hd = tk.Frame(wrap, bg=BG2)
        hd.pack(fill="x", padx=14, pady=(12, 2))
        tk.Label(hd, text="导入配队", bg=BG2, fg=FG_GOLD,
                 font=(UI_FONT, 12, "bold")).pack(side="left")
        tk.Button(hd, text="×", command=self._close, bg=BG2, fg=FG_DIM,
                  relief="flat", bd=0, font=(UI_FONT, 13, "bold"),
                  padx=6, pady=0, cursor="hand2",
                  activebackground=BG3, activeforeground=FG_GOLD).pack(
            side="right")
        tk.Label(wrap, text=self._hint, wraplength=356, justify="left",
                 bg=BG2, fg=FG_DIM, font=(UI_FONT, 9), anchor="w").pack(
            fill="x", padx=14, pady=(0, 8))

        # 搜索框：支持原文 / 拼音 / 首字母
        sbox = tk.Frame(wrap, bg=BG3)
        sbox.pack(fill="x", padx=14, pady=(0, 7))
        tk.Label(sbox, text="🔍", bg=BG3, fg=FG_DIM,
                 font=(UI_FONT, 10)).pack(side="left", padx=(8, 2))
        self.ent_search = tk.Entry(
            sbox, textvariable=self._query, bg=BG3, fg=FG, bd=0,
            insertbackground=FG, font=(UI_FONT, 11), relief="flat")
        self.ent_search.pack(side="left", fill="x", expand=True,
                             ipady=5, padx=(0, 6))
        self._query.trace_add("write", lambda *a: self._refilter())

        box = tk.Frame(wrap, bg=BG3)
        box.pack(fill="both", expand=True, padx=14, pady=(0, 7))
        self.lb = tk.Listbox(
            box, bg=BG3, fg=FG, selectbackground=SEL_BG,
            selectforeground=FG_GOLD, activestyle="none", bd=0,
            highlightthickness=0, font=(UI_FONT, 11),
            selectmode="browse", exportselection=False, height=12)
        self.lb.pack(side="left", fill="both", expand=True, padx=(2, 0),
                     pady=2)
        self._sb = install_overlay_scrollbar(self.lb)
        bind_listbox(self.lb)

        self.lb.bind("<<ListboxSelect>>", self._on_select)
        self.lb.bind("<Double-1>", self._accept)
        self.lb.bind("<Return>", self._accept)
        self.ent_search.bind("<Return>", self._accept)
        self.ent_search.bind("<Down>", self._focus_list)
        self.lb.bind("<Escape>", lambda e: self._close())
        self.ent_search.bind("<Escape>", lambda e: self._close())

        foot = tk.Frame(wrap, bg=BG2)
        foot.pack(fill="x", padx=14, pady=(0, 11))
        self.lbl_sel = tk.Label(foot, text="请选择一个配队", bg=BG2,
                                fg=FG_GOLD, font=(UI_FONT, 9), anchor="w")
        self.lbl_sel.pack(side="left")
        tk.Button(foot, text="取消", command=self._close, bg=BG3,
                  fg=FG, activebackground=SEL_BG, activeforeground=FG_GOLD,
                  relief="flat", bd=0, font=(UI_FONT, 10), padx=12,
                  pady=3, cursor="hand2").pack(side="right")
        self.btn_import = tk.Button(
            foot, text="导入", command=self._accept, bg=SEL_BG,
            fg=FG_GOLD, activebackground=HEAD_ACTIVE, activeforeground=FG_GOLD,
            relief="flat", bd=0, font=(UI_FONT, 10, "bold"),
            padx=16, pady=3, cursor="hand2")
        self.btn_import.pack(side="right", padx=(0, 6))

        self._want_grab = True
        self._refilter(initial=True)
        self.after(1, lambda: self._take_focus(0))

    # ---- 显示 / 焦点 -------------------------------------------------------
    def show_centered(self):
        """先 geometry 再 transient，避免 Windows 把无边框窗重置到 (0,0)。"""
        try:
            p = self.master
            p.update_idletasks()
            w, h = self.W, self.H
            x = p.winfo_rootx() + max(0, (p.winfo_width() - w) // 2)
            y = p.winfo_rooty() + max(0, (p.winfo_height() - h) // 2)
            sw, sh = self.winfo_screenwidth(), self.winfo_screenheight()
            x = max(8, min(x, sw - w - 8))
            y = max(8, min(y, sh - h - 8))
        except Exception:
            x, y = 200, 200
        self.geometry("%dx%d+%d+%d" % (self.W, self.H, x, y))
        try:
            self.transient(self.master)
        except Exception:
            pass
        self.lift()
        self.after(2, lambda: self._take_focus(0))

    def _take_focus(self, tries=0):
        """无边框窗映射完成前 focus_force 会静默失败，稍作重试。"""
        try:
            if not self.winfo_exists():
                return
            viewable = bool(self.winfo_viewable())
        except Exception:
            return
        try:
            if self._want_grab:
                try:
                    self.grab_set()
                except Exception:
                    pass
            self.focus_force()
            self.ent_search.focus_set()
            self.ent_search.icursor("end")
        except Exception:
            pass
        try:
            ok = self.focus_get() is self.ent_search
        except Exception:
            ok = False
        if not ok and tries < 12:
            self.after(25, lambda: self._take_focus(tries + 1))

    def _focus_list(self, ev=None):
        if self._filtered:
            self.lb.focus_set()
            if self._selected is None:
                self._select_team(self._filtered[0])
            return "break"
        return None

    # ---- 列表 / 搜索 -------------------------------------------------------
    def _team_name(self, i):
        t = self._teams[i] if 0 <= i < len(self._teams) else {}
        return str(t.get("name") or ("配队 %d" % (i + 1)))

    def _team_count(self, i):
        t = self._teams[i] if 0 <= i < len(self._teams) else {}
        return len(t.get("members") or [])

    def _team_label(self, i):
        return "%s　（%d 人）" % (self._team_name(i), self._team_count(i))

    def _refilter(self, initial=False):
        q = self._query.get().strip()
        candidates = [
            i for i in range(len(self._teams))
            if not (self._hide_deployed and self._teams[i].get("deployed"))
        ]
        self._filtered = [
            i for i in candidates
            if not q or pinyin.matches(q, self._team_name(i))
        ]
        self.lb.delete(0, "end")
        for i in self._filtered:
            self.lb.insert("end", self._team_label(i))
        if initial and self._initial_index in self._filtered:
            self._select_team(self._initial_index)
        elif self._selected in self._filtered:
            self._select_team(self._selected)
        elif self._filtered:
            self._select_team(self._filtered[0])
        else:
            self._selected = None
            self.lbl_sel.config(
                text="没有可导入的配队" if not candidates else "没有匹配的配队")

    def _select_team(self, i):
        if i not in self._filtered:
            return
        pos = self._filtered.index(i)
        self.lb.selection_clear(0, "end")
        self.lb.selection_set(pos)
        self.lb.activate(pos)
        self.lb.see(pos)
        self._selected = i
        self.lbl_sel.config(
            text="将导入：%s（%d 人）" %
                 (self._team_name(i), self._team_count(i)))

    def _on_select(self, ev=None):
        if not self.lb.curselection():
            return
        pos = self.lb.curselection()[0]
        if 0 <= pos < len(self._filtered):
            self._selected = self._filtered[pos]
            self.lbl_sel.config(
                text="将导入：%s（%d 人）" %
                     (self._team_name(self._selected),
                      self._team_count(self._selected)))

    # ---- 确定 / 关闭 -------------------------------------------------------
    def _accept(self, ev=None):
        if self._selected is None:
            return "break"
        cb = self._on_import
        idx = self._selected
        self._close()
        cb(idx)
        return "break"

    def _close(self):
        self._want_grab = False
        try:
            self.grab_release()
        except Exception:
            pass
        try:
            self.destroy()
        except Exception:
            pass
