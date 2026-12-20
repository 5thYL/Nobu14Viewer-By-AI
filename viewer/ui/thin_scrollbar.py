# -*- coding: utf-8 -*-
"""极简悬浮滚动条（Canvas 自绘，覆盖在列表右侧，不占布局宽度）。

平时只有一条 3px 的细线；鼠标靠近列表右边（约 22px）时浮起变宽到 14px，
方便按住拖动。变宽只是覆盖在表格最右侧，不会把表格挤窄。
"""

import tkinter as tk

from .theme import BG2, BORDER, FG_DIM


class ThinScrollbar(tk.Canvas):
    """纵向悬浮细滚动条。放在目标控件（Treeview/Listbox）里面使用。"""

    COLLAPSED_W = 3
    EXPANDED_W = 14
    THUMB_W = 10            # 展开时的滑块宽度
    PAD = 2                 # 上下留白
    MIN_THUMB = 26
    HIT_RANGE = 22          # 鼠标离右边多近就展开

    def __init__(self, target, command=None, **kw):
        # 兼容旧构造参数 orient= / style=（本控件永远纵向）
        kw.pop("orient", None)
        kw.pop("style", None)
        kw.pop("takefocus", None)
        kw.pop("arrowsize", None)
        kw.pop("width", None)
        kw.setdefault("highlightthickness", 0)
        kw.setdefault("bd", 0)
        kw.setdefault("bg", BG2)
        super().__init__(target, width=self.COLLAPSED_W, **kw)

        self._target = target
        self._command = command
        self._first = 0.0
        self._last = 1.0
        self._cur_width = self.COLLAPSED_W
        self._expanded = False
        self._visible = True
        self._drag_offset = None
        self._thumb_top = 0
        self._thumb_bottom = 0
        self._thumb = self.create_rectangle(
            0, 0, 0, 0, fill=BORDER, outline="", width=0)

        # 平时覆盖在目标控件右侧，不参与 pack/grid，故不挤表格宽度。
        self.place(relx=1.0, y=0, relheight=1.0, anchor="ne",
                   width=self.COLLAPSED_W)
        self.bind("<Configure>", self._on_configure)
        self.bind("<Enter>", self._on_enter)
        self.bind("<Leave>", self._on_leave)
        self.bind("<Button-1>", self._on_press)
        self.bind("<B1-Motion>", self._on_drag)
        self.bind("<ButtonRelease-1>", self._on_release)
        self.bind("<MouseWheel>", self._on_wheel)

        # 指针靠近表格右边（还没进 3px 线时）也提前展开。
        try:
            target.bind("<Motion>", self._on_target_motion, add="+")
            target.bind("<Leave>", self._on_target_leave, add="+")
        except Exception:
            pass

    # ---- 与 ttk.Scrollbar 兼容的接口 --------------------------------------
    def set(self, first, last):
        try:
            self._first = float(first)
            self._last = float(last)
        except (TypeError, ValueError):
            return
        self._draw()

    def show(self):
        if self._visible:
            return
        self._visible = True
        w = self.EXPANDED_W if self._expanded else self.COLLAPSED_W
        self._cur_width = w
        self.place(relx=1.0, y=0, relheight=1.0, anchor="ne", width=w)
        self._draw()

    def hide(self):
        if not self._visible:
            return
        self._visible = False
        try:
            self.place_forget()
        except Exception:
            pass

    # ---- 展开 / 收起 ------------------------------------------------------
    def _set_expanded(self, flag):
        flag = bool(flag)
        if flag == self._expanded:
            return
        self._expanded = flag
        w = self.EXPANDED_W if flag else self.COLLAPSED_W
        self._cur_width = w
        if self._visible:
            try:
                self.place_configure(width=w)
            except Exception:
                pass
        self._draw()

    def _on_configure(self, ev):
        try:
            self._cur_width = int(ev.width)
        except Exception:
            pass
        self._draw()

    def _draw(self):
        h = self.winfo_height()
        if h <= 2 * self.PAD + 2:
            return
        span = max(0.0, min(1.0, self._last - self._first))
        track = max(0, h - 2 * self.PAD)
        if span >= 0.999:
            th = track
            y = self.PAD
        else:
            th = max(self.MIN_THUMB, int(round(h * span)))
            th = min(track, th)
            rest = max(0, track - th)
            denom = max(1e-9, 1.0 - span)
            y = int(round(self.PAD + rest * min(1.0, self._first / denom)))
        w = max(1, self._cur_width)
        if self._expanded:
            tw = min(self.THUMB_W, w)
            x0 = w - tw
            x1 = w
        else:
            x0, x1 = 0, w
        self.coords(self._thumb, x0, y, x1, y + th)
        self._thumb_top, self._thumb_bottom = y, y + th
        self.itemconfigure(self._thumb,
                           fill=FG_DIM if self._expanded else BORDER)
        self.tag_raise(self._thumb)

    def _track_len(self):
        h = self.winfo_height()
        th = max(0, self._thumb_bottom - self._thumb_top)
        return max(0, h - 2 * self.PAD - th), th

    # ---- 指针接近检测 ----------------------------------------------------
    def _on_target_motion(self, ev):
        try:
            near = ev.x >= max(0, self._target.winfo_width() - self.HIT_RANGE)
        except Exception:
            near = False
        self._set_expanded(near)

    def _on_target_leave(self, ev=None):
        self._schedule_hover_check()

    def _schedule_hover_check(self):
        try:
            self.after(35, self._check_pointer)
        except Exception:
            pass

    def _check_pointer(self):
        try:
            if not self.winfo_exists():
                return
            tx = self._target.winfo_rootx()
            ty = self._target.winfo_rooty()
            tw = self._target.winfo_width()
            th = self._target.winfo_height()
            px, py = self.winfo_pointerxy()
            near = (tx + tw - self.HIT_RANGE <= px < tx + tw
                    and ty <= py < ty + th)
            self._set_expanded(near)
        except Exception:
            pass

    def _on_enter(self, ev=None):
        self._set_expanded(True)

    def _on_leave(self, ev=None):
        self._schedule_hover_check()

    # ---- 拖动 / 点击 ------------------------------------------------------
    def _on_press(self, ev):
        if self._command is None:
            return
        self._set_expanded(True)
        if self._thumb_top <= ev.y <= self._thumb_bottom:
            self._drag_offset = ev.y - self._thumb_top
            return
        rest, th = self._track_len()
        if rest > 0:
            frac = (ev.y - self.PAD - th / 2.0) / rest
            frac = max(0.0, min(1.0, frac))
            self._command("moveto", frac)

    def _on_drag(self, ev):
        if self._command is None or self._drag_offset is None:
            return
        rest, _th = self._track_len()
        if rest <= 0:
            return
        frac = (ev.y - self._drag_offset - self.PAD) / rest
        frac = max(0.0, min(1.0, frac))
        self._command("moveto", frac)

    def _on_release(self, ev=None):
        self._drag_offset = None
        self._draw()

    def _on_wheel(self, ev):
        if self._command is None:
            return "break"
        d = -1 if ev.delta > 0 else 1
        self._command("scroll", d, "units")
        return "break"


def install_overlay_scrollbar(target):
    """给 Treeview/Listbox 装一个悬浮细滚动条；内容全显示时自动隐藏。"""
    sb = ThinScrollbar(target, command=target.yview)

    def _update(first, last):
        try:
            sb.set(first, last)
            if float(first) <= 0.0 and float(last) >= 1.0:
                sb.hide()
            else:
                sb.show()
        except Exception:
            pass

    target.configure(yscrollcommand=_update)
    return sb
