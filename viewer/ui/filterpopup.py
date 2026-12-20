# -*- coding: utf-8 -*-
"""Excel 风格的列筛选弹窗。

功能：
    · 勾选允许的值（「全部」/ 全选 / 清空）
    · 上方搜索框，实时过滤勾选项（不改变已勾选状态）
    · 列表顶部常驻「全部」勾选：即便在搜索筛选后也一直显示，
      点它 = 真正的全部/清空（跨势力、跨全部可选值），而不是只作用于当前列出的值
    · 「确定」应用 / 「取消」放弃
    · 打开期间独占输入：**鼠标左键或右键点在弹窗外都算取消**，Esc 也可以
    · 尺寸较大，但会自动夹在屏幕可用区域内

实现要点：
    勾选项**不用 Checkbutton**，而是用一个 `tk.Listbox` 显示「☑ 名称」文本，
    点击切换。理由：131 个中文 Checkbutton 的创建要 0.7 秒（每个都要量字宽），
    而单个 Listbox 只要几毫秒。搜索时也只是重填这一个控件。

    注意 `values`（当前列表里能看到的）和 `universe`（这一列跨全部势力/
    全部数据的值域）是两回事：上方「势力」下拉本身会先筛一次数据，
    如果只按当前看到的 values 去算「全选」，切到别的势力就会丢数据。
    所以「全部」/全选 用的是 universe，应用时直接回传 None（不筛选）。
"""

import tkinter as tk

import pinyin
from .thin_scrollbar import install_overlay_scrollbar

BG = "#16161a"
BG2 = "#1e1e24"
BG3 = "#2a2a33"
FG = "#d6d3cc"
FG_GOLD = "#e8c860"
FG_DIM = "#7e7b74"
SEL_BG = "#4a3f2a"
BORDER = "#3a3a44"
UI_FONT = "Microsoft YaHei UI"
GAME_FONT = "Microsoft JhengHei"

POP_W = 340
POP_H = 605
POP_MARGIN = 12

CHECK_ON = "☑"
CHECK_OFF = "☐"


class FilterPopup(tk.Toplevel):
    """列筛选弹窗（无边框，深色）。

    用法：
        pop = FilterPopup(master, title, values, current, on_apply)
        pop.show_at(x, y, parent)
        # on_apply(selected_set)；selected_set 为 None 表示不筛选
    """

    def __init__(self, master, title, values, current, on_apply, universe=None):
        super().__init__(master)
        self.overrideredirect(True)
        self.configure(bg=BORDER)

        self._all_values = list(values)          # 当前列表能看到的全部可选值
        # 这一列跨全部势力/全部数据的值域（不受上方势力筛选影响）。
        # current 是 None 表示「全部」；否则是允许值集合。
        self._universe = list(universe) if universe is not None \
            else list(values)
        self._universe_set = set(self._universe)
        self._all_mode = current is None or set(current) >= self._universe_set
        self._checked = set(self._universe) if self._all_mode \
            else set(current)
        self._on_apply = on_apply
        self._view = []                          # 当前显示的值（过滤后）
        self._filled = False
        self._query = tk.StringVar()

        wrap = tk.Frame(self, bg=BG2, padx=1, pady=1)
        wrap.pack(fill="both", expand=True)

        # ---- 标题 ----
        tk.Label(wrap, text=title, bg=BG2, fg=FG_GOLD,
                 font=(UI_FONT, 11, "bold"), anchor="w").pack(
            fill="x", padx=12, pady=(10, 6))

        # ---- 搜索框 ----
        sbox = tk.Frame(wrap, bg=BG3)
        sbox.pack(fill="x", padx=12, pady=(0, 8))
        tk.Label(sbox, text="🔍", bg=BG3, fg=FG_DIM,
                 font=(UI_FONT, 10)).pack(side="left", padx=(8, 2))
        self.ent_search = tk.Entry(
            sbox, textvariable=self._query, bg=BG3, fg=FG, bd=0,
            insertbackground=FG, font=(UI_FONT, 11), relief="flat")
        self.ent_search.pack(side="left", fill="x", expand=True,
                             ipady=5, padx=(0, 6))
        self._query.trace_add("write", lambda *a: self._refilter())

        tk.Label(wrap, text="支持拼音 / 首字母 / 多音字",
                 bg=BG2, fg=FG_DIM, font=(UI_FONT, 8),
                 anchor="w").pack(fill="x", padx=14, pady=(0, 4))

        # ---- 全选 / 清空 ----
        bar = tk.Frame(wrap, bg=BG2)
        bar.pack(fill="x", padx=12, pady=(0, 6))
        for txt, fn in (("全选", self._all), ("清空", self._none)):
            tk.Button(bar, text=txt, command=fn, bg=BG3, fg=FG,
                      activebackground=SEL_BG, activeforeground=FG_GOLD,
                      relief="flat", bd=0, font=(UI_FONT, 10),
                      padx=10, pady=2, cursor="hand2").pack(
                side="left", padx=(0, 6))
        self.lbl_count = tk.Label(bar, text="", bg=BG2, fg=FG_DIM,
                                  font=(UI_FONT, 9))
        self.lbl_count.pack(side="right")

        # ---- 勾选列表（单个 Listbox）----
        box = tk.Frame(wrap, bg=BORDER)
        box.pack(fill="both", expand=True, padx=12)
        self.lb = tk.Listbox(
            box, bg=BG2, fg=FG, selectbackground=SEL_BG,
            selectforeground=FG_GOLD, bd=0, highlightthickness=0,
            activestyle="none", exportselection=False,
            font=(GAME_FONT, 11))
        self.lb.pack(side="left", fill="both", expand=True)
        self._sb = install_overlay_scrollbar(self.lb)

        self.lb.bind("<Button-1>", self._on_item_click)
        self.lb.bind("<space>", self._on_space)
        self.lb.bind("<MouseWheel>", self._wheel)
        self.ent_search.bind("<MouseWheel>", self._wheel)

        # ---- 底部按钮 ----
        foot = tk.Frame(wrap, bg=BG2)
        foot.pack(fill="x", padx=12, pady=10)
        tk.Button(foot, text="取消", command=self._close, bg=BG3, fg=FG_DIM,
                  activebackground=BG3, relief="flat", bd=0,
                  font=(UI_FONT, 10), padx=16, pady=4,
                  cursor="hand2").pack(side="right")
        tk.Button(foot, text="确定", command=self._apply, bg=SEL_BG,
                  fg=FG_GOLD, activebackground=SEL_BG,
                  activeforeground=FG_GOLD, relief="flat", bd=0,
                  font=(UI_FONT, 10, "bold"), padx=16, pady=4,
                  cursor="hand2").pack(side="right", padx=(0, 8))

        # 先不填列表：等窗口显示出来再填（首次填充要 0.3s+，
        # 放在后面用户就看到"窗口立刻出来、列表随后出现"）。

        # ---- 输入处理 ----
        self._want_grab = False
        self.bind("<Map>", self._on_map, add="+")
        self.bind("<Key>", self._on_key, add="+")
        for seq in ("<Button-1>", "<Button-3>", "<Button-2>"):
            self.bind(seq, self._on_click, add="+")
        self.bind("<Escape>", lambda e: self._close(), add="+")
        self.bind("<Return>", lambda e: self._apply(), add="+")

    def _on_key(self, ev):
        """兜底：焦点万一没落在搜索框，也把可打印字符送进去。

        窗口刚弹出的几十毫秒内，键盘焦点偶尔会被主窗口抢回去，
        这时用户的输入会丢失。这里接管一次，保证「打了字就一定进搜索框」。
        """
        try:
            if self.focus_get() is self.ent_search:
                return None
        except Exception:
            return None
        ch = getattr(ev, "char", "")
        if ch and ch.isprintable():
            try:
                self.ent_search.focus_set()
                self.ent_search.insert("insert", ch)
            except Exception:
                return None
            return "break"
        return None

    # ================= 位置 =================
    def show_at(self, x=None, y=None, parent=None, grab=True):
        """定位并显示。

        顺序必须是：**先 geometry，再 transient**。
        反过来的话 Windows 在映射时会把 overrideredirect 窗口重置到 (0,0)。
        """
        w, h = POP_W, POP_H
        if x is None or y is None:
            try:
                parent.update_idletasks()
                x = parent.winfo_rootx() + (parent.winfo_width() - w) // 2
                y = parent.winfo_rooty() + (parent.winfo_height() - h) // 3
            except Exception:
                x, y = 200, 200
        sw = self.winfo_screenwidth()
        sh = self.winfo_screenheight()
        x = max(POP_MARGIN, min(int(x), sw - w - POP_MARGIN))
        if y + h > sh - POP_MARGIN:
            y = max(POP_MARGIN, sh - h - POP_MARGIN)
        y = max(POP_MARGIN, int(y))

        self.geometry(f"{w}x{h}+{x}+{y}")
        if parent is not None:
            self.transient(parent)
        self.lift()
        if not self._filled:
            self._filled = True
            self.after_idle(self._refilter)
        # 键盘焦点必须等窗口真正映射之后再抢，否则时灵时不灵
        self._want_grab = grab
        self.after(1, self._take_focus)

    def _take_focus(self, tries=0):
        """把键盘焦点弄到搜索框上（窗口映射完成前会失败，重试）。

        overrideredirect 窗口不会自己拿到激活，必须 focus_force；
        而 focus_force 在窗口还没 viewable 时会静默失败，所以这里重试几次。
        """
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
        # 还没 viewable，或者抢焦点失败，就再来一次
        try:
            ok = (self.focus_get() is self.ent_search)
        except Exception:
            ok = False
        if not ok and viewable and tries < 12:
            self.after(25, lambda: self._take_focus(tries + 1))
        elif not viewable and tries < 12:
            self.after(25, lambda: self._take_focus(tries + 1))

    def _on_map(self, ev=None):
        """窗口刚显示出来时补一次抢焦点。"""
        if ev is not None and getattr(ev, "widget", None) is not self:
            return
        self.after(1, self._take_focus)

    # ================= 列表 =================
    def _visible_values(self):
        q = self._query.get().strip().lower()
        if not q:
            return list(self._all_values)
        # 原文 / 全拼 / 首字母 / 多音字 都能命中（见 pinyin.py）
        return [v for v in self._all_values if pinyin.matches(q, v)]

    def _all_line(self):
        return "%s 全部" % (CHECK_ON if self._all_mode else CHECK_OFF)

    def _refilter(self):
        """按搜索词重建列表（只动一个控件，很快）。

        第 0 行永远是「全部」，不随搜索隐藏。
        """
        self._view = self._visible_values()
        self.lb.delete(0, "end")
        lines = [self._all_line()]
        for v in self._view:
            on = self._all_mode or v in self._checked
            lines.append("%s %s" % (CHECK_ON if on else CHECK_OFF,
                                    v if v else "(空)"))
        # 一次性插入：逐条 insert 时 Listbox 每次都要重算宽度，
        # 131 条要 0.5 秒；批量插入一次 Tcl 调用就够。
        self.lb.insert("end", *lines)
        self._update_count()

    def _update_all_row(self):
        try:
            self.lb.delete(0)
            self.lb.insert(0, self._all_line())
        except Exception:
            pass

    def refilter_one(self, i):
        """只更新第 i 行的勾选标记（0 = 全部行；1.. = _view[i-1]）。"""
        if i == 0:
            self._update_all_row()
            return
        j = i - 1
        if not (0 <= j < len(self._view)):
            return
        v = self._view[j]
        on = self._all_mode or v in self._checked
        mark = CHECK_ON if on else CHECK_OFF
        self.lb.delete(i)
        self.lb.insert(i, "%s %s" % (mark, v if v else "(空)"))

    def _toggle_value(self, v):
        """切换单个值；「全部」状态先转成显式集合（用完整值域，不会丢别的势力）。"""
        if self._all_mode:
            self._checked = set(self._universe)
            self._all_mode = False
        if v in self._checked:
            self._checked.discard(v)
        else:
            self._checked.add(v)
        if self._universe_set and self._checked >= self._universe_set:
            self._all_mode = True

    def _toggle_all(self):
        """点「全部」：真全部（选全部值）/ 取消全部（一个都不选）。"""
        if self._all_mode:
            self._all_mode = False
            self._checked.clear()
        else:
            self._all_mode = True
            self._checked = set(self._universe)
        self._refilter()

    def _on_item_click(self, ev):
        """点某一行 -> 切换勾选（第 0 行是「全部」）。"""
        i = self.lb.nearest(ev.y)
        if i < 0 or i > len(self._view):
            return "break"
        # delete+insert 重写一行时，Tk Listbox 会把滚动位置往上找回一点；
        # 尤其滚到底再点某一项会跳。先记住原滚动位置，操作完再还原。
        try:
            top = self.lb.yview()[0]
        except Exception:
            top = None
        if i == 0:
            self._toggle_all()
            self._restore_yview(top)
            return "break"
        v = self._view[i - 1]
        self._toggle_value(v)
        self.lb.selection_clear(0, "end")
        self.refilter_one(i)
        self._update_all_row()
        self._update_count()
        self._restore_yview(top)
        return "break"

    def _restore_yview(self, top):
        if top is not None:
            try:
                self.lb.yview_moveto(top)
            except Exception:
                pass

    def _on_space(self, ev=None):
        """空格切换当前高亮项。"""
        sel = self.lb.curselection()
        if not sel:
            return "break"
        try:
            top = self.lb.yview()[0]
        except Exception:
            top = None
        i = sel[0]
        if i == 0:
            self._toggle_all()
            self.lb.selection_set(0)
            self._restore_yview(top)
            return "break"
        if 0 <= i - 1 < len(self._view):
            v = self._view[i - 1]
            self._toggle_value(v)
            self._refilter()
            self.lb.selection_set(i)
        self._restore_yview(top)
        return "break"

    def _wheel(self, evt):
        try:
            self.lb.yview_scroll(int(-1 * (evt.delta / 120)), "units")
            return "break"
        except Exception:
            pass

    def _update_count(self):
        total = len(self._all_values)
        shown = len(self._view)
        if self._all_mode:
            txt = "全部（%d）" % total
        else:
            txt = "已选 %d/%d" % (len(self._checked), len(self._universe))
        if shown != total:
            txt += "　显示 %d" % shown
        try:
            self.lbl_count.config(text=txt)
        except Exception:
            pass

    # ================= 按钮 =================
    def _all(self):
        """全选 = 真全部（跨势力、跨全部值域），应用时等于不筛选。"""
        self._all_mode = True
        self._checked = set(self._universe)
        self._refilter()

    def _none(self):
        """清空 = 真全不选（跨全部值域）。"""
        self._all_mode = False
        self._checked.clear()
        self._refilter()

    def _apply(self):
        if self._all_mode or (self._universe_set and
                              self._checked >= self._universe_set):
            sel = None              # 全部 = 不筛选
        else:
            sel = set(self._checked)
        self._close()
        self._on_apply(sel)

    # ================= 关闭 =================
    def _inside(self, ev):
        try:
            x0 = self.winfo_rootx()
            y0 = self.winfo_rooty()
            return (x0 <= ev.x_root < x0 + self.winfo_width()
                    and y0 <= ev.y_root < y0 + self.winfo_height())
        except Exception:
            return True

    def _on_click(self, ev):
        if not self._inside(ev):
            self._close()
            return "break"
        return None

    def _close(self):
        try:
            self.grab_release()
        except Exception:
            pass
        self.destroy()
