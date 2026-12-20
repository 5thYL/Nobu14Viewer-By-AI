# -*- coding: utf-8 -*-
"""Treeview「定位」列的三档按钮覆盖层。

Treeview 的 tag 只能给整行的文字 / 背景着色，做不到「只给选中的按钮变色」。
所以在 Treeview 的指定列上方放一块透明感的 Canvas（只盖住数据行、不盖表头），
用普通的 Text 画出 前线 / 未标 / 后方 三个按钮，只给选中的那个上色。

点击是直接按按钮位置选对应档位，不再循环；鼠标离开 / 滚轮 / 排序 / 筛选 /
键盘选中变化时，覆盖层会跟着 Treeview 的 bbox 重画。
"""

import tkinter as tk
import tkinter.font as tkfont

from .theme import (BG2, BG3, FG, FG_DIM, SEL_BG, HEAD_BG, FG_GOLD,
                    REAR_BG, REAR_FG, GAME_FONT)

ROLE_ORDER = ("frontline", None, "rear")
ROLE_LABELS = {"frontline": "前线", None: "未标", "rear": "后方"}
ROLE_STYLES = {
    "frontline": (HEAD_BG, FG_GOLD),
    None: (BG3, FG),
    "rear": (REAR_BG, REAR_FG),
}


class RoleToggleOverlay(tk.Canvas):
    """覆盖在 Treeview 某一列上的三档按钮。"""

    POLL_MS = 130

    def __init__(self, tree, column, getter, setter):
        super().__init__(tree, bg=BG2, bd=0, highlightthickness=0,
                         cursor="hand2")
        self.tree = tree
        self.column = column
        self._getter = getter
        self._setter = setter
        self._font = tkfont.Font(family=GAME_FONT, size=12)
        self._font_b = tkfont.Font(family=GAME_FONT, size=12, weight="bold")
        self._rowmap = []           # [(iid, y0, y1, width)]
        self._signature = None
        self._pending = False
        self.bind("<Button-1>", self._on_click)
        self.bind("<MouseWheel>", self._on_wheel)

        for seq in ("<<TreeviewSelect>>", "<Configure>", "<MouseWheel>",
                    "<ButtonRelease-1>", "<KeyRelease>"):
            try:
                tree.bind(seq, self._schedule, add="+")
            except Exception:
                pass
        self.schedule()
        try:
            self.after(self.POLL_MS, self._on_poll)
        except tk.TclError:
            pass

    # ---- 重画调度 ---------------------------------------------------------
    def schedule(self):
        if self._pending:
            return
        self._pending = True
        try:
            self.after_idle(self._run_scheduled)
        except tk.TclError:
            self._pending = False

    def _run_scheduled(self):
        self._pending = False
        self.refresh()

    def _on_poll(self):
        try:
            if not self.winfo_exists():
                return
            self.refresh()
            self.after(self.POLL_MS, self._on_poll)
        except tk.TclError:
            pass

    def _schedule(self, ev=None):
        self.schedule()

    def _signature_now(self, children):
        return (tuple(children), tuple(self.tree.selection()),
                tuple(self._getter(iid) for iid in children),
                tuple(self.tree.yview()),
                self.tree.winfo_width(), self.tree.winfo_height(),
                tuple(self.tree.column(c, "width")
                      for c in self.tree["columns"]))

    def refresh(self):
        try:
            if not self.winfo_exists():
                return
            # 页面被 pack_forget / 最小化时不要记下几何签名：重新可见时
            # 必须强制重画一次，否则会停在不可见时的空 bbox 状态。
            if not self.tree.winfo_ismapped():
                self._signature = None
                return
            children = tuple(self.tree.get_children())
            sig = self._signature_now(children)
            if sig == self._signature:
                return
            self._redraw(children)
            self._signature = sig
        except tk.TclError:
            pass

    # ---- 绘制 -------------------------------------------------------------
    def _redraw(self, children):
        boxes = []
        for iid in children:
            try:
                b = self.tree.bbox(iid, self.column)
            except tk.TclError:
                continue
            if b and len(b) == 4 and b[2] > 0 and b[3] > 0:
                boxes.append((iid, b))
        if not boxes:
            self._rowmap = []
            self.place_forget()
            return

        x0 = boxes[0][1][0]
        width = boxes[0][1][2]
        top = min(b[1] for _, b in boxes)
        bottom = max(b[1] + b[3] for _, b in boxes)
        self.place(x=x0, y=top, width=width, height=bottom - top)
        self.delete("all")
        self._rowmap = []
        selected = set(self.tree.selection())

        for iid, (bx, by, bw, bh) in boxes:
            y = by - top
            if iid in selected:
                self.create_rectangle(0, y, width, y + bh,
                                      fill=SEL_BG, outline="")
            role = self._getter(iid)
            centers = [width * (2 * i + 1) / 6.0 for i in range(3)]
            for role_key, cx in zip(ROLE_ORDER, centers):
                self._draw_button(iid, role_key, cx, y + bh / 2, bh,
                                  role_key == role)
            self._rowmap.append((iid, y, y + bh, width))
        self.lift()

    def _draw_button(self, iid, role_key, cx, cy, row_h, selected):
        label = ROLE_LABELS[role_key]
        if selected:
            bg, fg = ROLE_STYLES[role_key]
            font = self._font_b
            tw = max(self._font.measure(label),
                     self._font_b.measure(label))
            half = tw / 2.0 + 6
            ph = max(18, min(24, row_h - 8))
            self.create_rectangle(cx - half, cy - ph / 2.0,
                                  cx + half, cy + ph / 2.0,
                                  fill=bg, outline="")
        else:
            fg = FG_DIM
            font = self._font
        self.create_text(cx, cy, text=label, fill=fg, font=font,
                         anchor="center")

    # ---- 点击 / 滚轮 ------------------------------------------------------
    def _on_wheel(self, ev):
        # 覆盖层是 Canvas，不会自动走 Treeview 的滚轮绑定；手动转发给树。
        try:
            d = int(-1 * (ev.delta / 120.0))
            if d:
                self.tree.yview_scroll(d, "units")
                self.schedule()
        except tk.TclError:
            pass
        return "break"

    def _on_click(self, ev):
        if not self._rowmap:
            return "break"
        for iid, y0, y1, w in self._rowmap:
            if y0 <= ev.y < y1:
                rel = ev.x / max(1.0, float(w))
                idx = min(2, max(0, int(rel * 3.0)))
                role = ROLE_ORDER[idx]
                self._setter(iid, role)
                self.schedule()
                break
        return "break"
