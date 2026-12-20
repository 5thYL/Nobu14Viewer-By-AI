# -*- coding: utf-8 -*-
"""信息条：一条「标签块 + 名称 + 描述」的深色横条。

详情页用它统一展示「战法」「专长」这类单值信息，
视觉上与下方表格的分节行保持一致。

    ┌──────┬────────────┬──────────────────────────────┐
    │ 战法 │ 貫穿       │ 在短暫時間內，大幅強化亂戰。   │
    └──────┴────────────┴──────────────────────────────┘
"""

import tkinter as tk

from .theme import BG2, FG, FG_GOLD, FG_DIM, HEAD_BG, UI_FONT, GAME_FONT


class InfoBar(tk.Frame):
    """标签 + 名称 + 描述 的一条信息。"""

    def __init__(self, master, tag, name_width=13):
        super().__init__(master, bg=BG2)
        self._tag = tk.Label(
            self, text=tag, bg=HEAD_BG, fg=FG_GOLD,
            font=(UI_FONT, 11, "bold"), padx=10, pady=5)
        self._tag.pack(side="left")
        self._name = tk.Label(
            self, text="", bg=BG2, fg=FG_GOLD, anchor="w",
            font=(GAME_FONT, 12, "bold"), width=name_width, padx=10, pady=5)
        self._name.pack(side="left")
        self._desc = tk.Label(
            self, text="", bg=BG2, fg=FG, anchor="w", justify="left",
            font=(GAME_FONT, 11), padx=8, pady=5)
        self._desc.pack(side="left", fill="x", expand=True)

    # ---- 内容 ----
    def show(self, name, desc=""):
        # 名称留空时不要显示占位符，交给描述区说清楚
        self._name.config(text=name or "")
        self._desc.config(text=desc or "")

    def clear(self):
        self._name.config(text="")
        self._desc.config(text="")

    def set_tag(self, text):
        self._tag.config(text=text)

    # ---- 右端操作按钮（战法补录用）----
    def set_action(self, text="", command=None):
        """在信息条右端放一个按钮；text 为空表示隐藏。"""
        btn = getattr(self, "_act", None)
        if not text:
            if btn is not None:
                btn.pack_forget()
            return
        if btn is None:
            from .theme import BG3
            btn = tk.Button(self, bg=BG3, fg=FG_GOLD, relief="flat", bd=0,
                            font=(UI_FONT, 10), padx=10, pady=2,
                            cursor="hand2")
            self._act = btn
        btn.config(text=text, command=command)
        btn.pack(side="right", padx=(6, 10), pady=4)

    # ---- 显示控制 ----
    def attach(self, before=None, padx=14, pady=(0, 6)):
        """把本控件挂到父容器（可指定排在某个控件之前）。"""
        kw = {"fill": "x", "padx": padx, "pady": pady}
        if before is not None:
            kw["before"] = before
        self.pack(**kw)

    def detach(self):
        self.pack_forget()
