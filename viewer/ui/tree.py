# -*- coding: utf-8 -*-
"""表格控件。

SortableTree     多级排序 + 列筛选 + 列宽拖拽的 Treeview
AutoHeightTree   高度自动贴合行数（超过可用高度才出滚动条）
"""

import tkinter as tk
from tkinter import ttk
import json

from .theme import *
from .filterpopup import FilterPopup
from .winutil import numkey
from .clipboard import bind_table
from .thin_scrollbar import ThinScrollbar

_numkey = numkey   # 兼容旧写法


class SortableTree(ttk.Treeview):
    """支持多级排序的 Treeview。

    self.sort_stack = [(col, reverse), ...]  按点击顺序，先点优先级高
    """

    def __init__(self, master, columns, headings, widths, anchors=None, **kw):
        super().__init__(master, columns=columns, show="headings", **kw)
        self._cols = columns
        self._headings = headings
        self._widths = widths
        self._anchors = anchors or {}
        self.sort_stack = []
        self.filters = {}        # col -> set(允许的值)
        self._rows = []          # [(iid, values_tuple)]
        self._sort_funcs = {}    # col -> callable(values) -> sortable
        # 可选：固定置顶分组（fn(iid, values) -> 可比键，小者在前）。
        # 在列排序完成后稳定再排一次，所以不受列排序方向影响。
        self.group_key_func = None
        # 可选：按行给 Treeview tag（fn(iid, values) -> None/str/tuple）。
        # 排序/筛选重绘后也能恢复行底色、字色等标识。
        self.row_tag_func = None
        # 列筛选的「全部」值域（app 注入）：不受上方势力筛选影响的全量值
        self.universe_func = None

        for c in columns:
            self.heading(c, text=headings[c], command=lambda cc=c: self.toggle_sort(cc))
            self.column(c, width=widths.get(c, 100),
                        minwidth=50,
                        anchor=self._anchors.get(c, "center"),
                        stretch=False)

        # 表头点击分发：右端 22px 区域=筛选，其余=排序
        self.bind("<Button-1>", self._head_click, add="+")
        self.bind("<Double-1>", self._head_dbl, add="+")
        self.bind("<Button-3>", self._head_right, add="+")

        bind_table(self)                 # Ctrl+C 复制选中行

        # 列宽拖拽
        self._resizing = None
        self.bind("<Button-1>", self._on_press, add="+")
        self.bind("<B1-Motion>", self._on_drag, add="+")
        self.bind("<ButtonRelease-1>", self._on_release, add="+")

        # 列索引缓存，避免 apply_sort 里反复 list.index
        self._colidx = {c: i for i, c in enumerate(columns)}
        self._head_cache = {}
        # 分段标题行（iid 以 h_ 开头）重绘时也自动带这个标签；
        # 否则排序/筛选后 _render 会重建行，把这些高亮丢掉。
        self.tag_configure("section", background=HEAD_BG,
                           foreground=FG_GOLD)

    def _head_hit(self, ev):
        """表头命中测试。

        返回 (col, in_filter_zone)。
        """
        if self.identify_region(ev.x, ev.y) != "heading":
            return None, False
        col = self.identify_column(ev.x)
        if not col:
            return None, False
        try:
            idx = int(col.replace("#", "")) - 1
        except Exception:
            return None, False
        if not (0 <= idx < len(self._cols)):
            return None, False
        # 算该列右端位置
        x0 = 0
        for i, c in enumerate(self._cols):
            w = self.column(c, "width")
            if i == idx:
                return self._cols[idx], (ev.x >= x0 + w - 22)
            x0 += w
        return None, False

    def _head_click(self, ev):
        col, fz = self._head_hit(ev)
        if col and fz:
            self.open_filter(col, ev.x_root, ev.y_root)
            return "break"
        return None

    def _head_dbl(self, ev):
        col, fz = self._head_hit(ev)
        if col and fz:
            self.open_filter(col, ev.x_root, ev.y_root)
            return "break"
        return None

    def _head_right(self, ev):
        col, _fz = self._head_hit(ev)
        if col:
            self.open_filter(col, ev.x_root, ev.y_root)
            return "break"
        return None

    def _head_col(self, ev):
        """事件位置若在表头，返回列名。"""
        if self.identify_region(ev.x, ev.y) != "heading":
            return None
        col = self.identify_column(ev.x)
        if not col:
            return None
        try:
            idx = int(col.replace("#", "")) - 1
            if 0 <= idx < len(self._cols):
                return self._cols[idx]
        except Exception:
            pass
        return None

    def open_filter(self, col, x_root=None, y_root=None):
        """弹出该列的筛选框（尺寸与定位见 ui/filterpopup.py）。"""
        allowed = self.filters.get(col)
        top = self.winfo_toplevel()
        # 「全部」用的是全量值域（不受上方势力筛选影响），由 app 注入。
        universe = None
        if self.universe_func is not None:
            try:
                universe = self.universe_func(col)
            except Exception:
                universe = None
        # 注意：master 必须是顶层窗口，不能是表格自己。
        # 以 Treeview 为 master 创建 Toplevel 时，Tk 会顺带重算这张表的布局，
        # 几百行时要多花 0.25~0.8 秒（表现为"打开筛选框很卡"）。
        pop = FilterPopup(
            top, f"{self._headings.get(col, col)}　筛选",
            self.column_values(col),
            None if allowed is None else allowed,
            lambda sel, cc=col: self.set_column_filter(cc, sel),
            universe=universe,
        )
        if x_root is not None:
            pop.show_at(x_root - 40, y_root + 6, top)
        else:
            pop.show_at(parent=top)

    def _col_at(self, x):
        """返回 x 位置所在列的右边界列名（用于拖拽）。"""
        acc = 0
        for c in self._cols:
            w = self.column(c, "width")
            if acc <= x <= acc + w:
                # 靠近边界 6px 内才可拖
                if abs(x - (acc + w)) <= 6:
                    return c
                return None
            acc += w
        return None

    def _on_press(self, ev):
        if self.identify_region(ev.x, ev.y) == "heading":
            c = self._col_at(ev.x)
            if c:
                self._resizing = (c, ev.x, self.column(c, "width"))

    def _on_drag(self, ev):
        if not self._resizing:
            return
        c, x0, w0 = self._resizing
        nw = max(50, w0 + (ev.x - x0))
        self.column(c, width=nw)

    def _on_release(self, ev):
        self._resizing = None

    def set_sort_key(self, col, fn):
        self._sort_funcs[col] = fn

    def toggle_sort(self, col):
        """三态循环：降序 -> 升序 -> 取消。

        最新点击的列优先级最高（插到 sort_stack 最前）。
        """
        for i, (c, rev) in enumerate(self.sort_stack):
            if c == col:
                if rev:
                    # 当前降序 -> 升序，并提到最前
                    self.sort_stack.pop(i)
                    self.sort_stack.insert(0, (c, False))
                else:
                    # 当前升序 -> 取消
                    self.sort_stack.pop(i)
                self.apply_sort()
                return
        # 该列不在排序中 -> 加为降序，最优先
        self.sort_stack.insert(0, (col, True))
        self.apply_sort()

    def clear_sort(self):
        self.sort_stack = []
        self.apply_sort()

    def column_values(self, col):
        """某列出现的所有不同值（按字符串排序）。"""
        idx = self._colidx.get(col, 0)
        vals = set()
        for _iid, vs in self._rows:
            vals.add(str(vs[idx]) if idx < len(vs) else "")
        return sorted(vals, key=lambda s: (_numkey(s), s))

    def set_column_filter(self, col, allowed):
        """allowed 为 None 表示不筛选；否则只显示该列值在集合内的行。"""
        if allowed is None:
            self.filters.pop(col, None)
        else:
            self.filters[col] = set(allowed)
        self.apply_sort()

    def apply_sort(self):
        # 排序 / 筛选 / set_rows 重绘都会 delete 再 insert；先把当前选中的行
        # 记下来，渲染完后 iid 还在就恢复。这样刷新、排序及从详情返回时
        # 不会把原来的高亮行弄丢。
        try:
            selected = tuple(self.selection())
        except tk.TclError:
            selected = ()
        rows = list(self._rows)

        # 先按筛选条件过滤
        if self.filters:
            conds = [(self._colidx.get(c, 0), a) for c, a in self.filters.items()]
            kept = []
            for row in rows:
                if row[0].startswith("h_"):
                    # 分段标题行不参与筛选，始终保留
                    kept.append(row)
                    continue
                vals = row[1]
                ok = True
                for idx, allow in conds:
                    v = str(vals[idx]) if idx < len(vals) else ""
                    if v not in allow:
                        ok = False
                        break
                if ok:
                    kept.append(row)
            rows = kept

        if self.sort_stack:
            if any(iid.startswith("h_") for iid, _ in rows):
                # 含分段标题行：只在各段内部排序，标题行位置不动
                rows = self._sort_within_sections(rows)
            else:
                rows = self._sort_rows(rows)

        # 固定置顶分组放在最后做稳定排序：先按用户选的列排完，再把同组
        # 的相对顺序保留下来。组键升序固定，不受列排序 reverse 影响。
        if (self.group_key_func is not None
                and not any(str(iid).startswith("h_") for iid, _ in rows)):
            rows.sort(key=lambda row: self.group_key_func(row[0], row[1]))

        self._render(rows)
        if selected:
            keep = [iid for iid in selected if self.exists(iid)]
            if keep:
                try:
                    self.selection_set(keep)
                    self.focus(keep[0])
                    self.see(keep[0])
                except tk.TclError:
                    pass

    def _sort_rows(self, rows):
        """按 sort_stack 逐级稳定排序。"""
        # 逐级稳定排序：从最低优先级（列表末尾）开始排
        for col, rev in reversed(self.sort_stack):
            idx = self._colidx.get(col, 0)
            fn = self._sort_funcs.get(col)

            def k(row, idx=idx, fn=fn):
                vals = row[1]
                v = vals[idx] if idx < len(vals) else ""
                try:
                    return fn(v) if fn else v
                except Exception:
                    return 0

            rows.sort(key=k, reverse=rev)
        return rows

    def _sort_within_sections(self, rows):
        """把行按分段标题切开，各段内部排序，标题顺序不变。"""
        out = []
        buf = []

        def flush():
            if buf:
                out.extend(self._sort_rows(list(buf)))
                buf.clear()

        for row in rows:
            if row[0].startswith("h_"):
                flush()
                out.append(row)
            else:
                buf.append(row)
        flush()
        return out

    def _render(self, rows):
        """批量重建表格内容。"""
        self.delete(*self.get_children())
        for iid, vals in rows:
            # 分段标题行每次重绘都要重新带 section 标签（排序/筛选会反复重建）
            tags = ("section",) if str(iid).startswith("h_") else ()
            if self.row_tag_func is not None and not tags:
                extra = self.row_tag_func(iid, vals)
                if extra:
                    if isinstance(extra, str):
                        extra = (extra,)
                    tags = tuple(tags) + tuple(extra)
            self.insert("", "end", iid=iid, values=vals, tags=tags)
        self._update_headings()

    def _update_headings(self):
        """标题显示排序箭头、优先级和筛选标记。"""
        prio = {}
        for i, (c, rev) in enumerate(self.sort_stack):
            prio[c] = (i + 1, rev)
        for c in self._cols:
            t = self._headings[c]
            if c in prio:
                n, rev = prio[c]
                arrow = "▼" if rev else "▲"
                t = f"{t} {arrow}{n}"
            t = f"{t} ▽"      # 右端点击可筛选
            if c in self.filters:
                t = f"{t}●"
            if self._head_cache.get(c) != t:
                self._head_cache[c] = t
                self.heading(c, text=t)

    def set_rows(self, rows):
        """rows = [(iid, values_tuple)]"""
        self._rows = list(rows)
        self.apply_sort()

class AutoHeightTree(SortableTree):
    """高度随行数自适应，但不超过可用空间；超出后由 Treeview 自己滚动。

    Tk 的 Treeview 内部滚动在 C 层做视口虚拟化，只绘制可见行，
    几千行也流畅；塞进 Canvas 一起平移才会撕裂/错行。
    """

    ROWH = 32

    def __init__(self, master, columns, headings, widths, anchors=None,
                 max_rows=None, **kw):
        super().__init__(master, columns=columns, headings=headings,
                         widths=widths, anchors=anchors, **kw)
        self._max_rows = max_rows      # None = 按可用高度自动算
        self._sb = None
        self._fit_job = None

    def set_rows(self, rows):
        super().set_rows(rows)
        self._fit_height()

    def apply_sort(self):
        super().apply_sort()
        self._fit_height()

    def _avail_rows(self):
        """按父容器可用高度算出能放几行（至少 4 行）。"""
        if self._max_rows:
            return self._max_rows
        try:
            self.update_idletasks()
            h = self.master.winfo_height()
            if h <= 1:
                h = self.winfo_toplevel().winfo_height() - 260
            return max(4, (h - 40) // self.ROWH)
        except Exception:
            return 12

    def _fit_height(self):
        n = len(self.get_children())
        limit = self._avail_rows()
        if n <= limit:
            self.configure(height=max(1, n))
            self._hide_sb()
        else:
            self.configure(height=limit)
            self._show_sb()
        self._schedule_refit()

    def _schedule_refit(self):
        """窗口尺寸变化后重新计算一次，避免初次布局时高度不准。"""
        if self._fit_job:
            try:
                self.after_cancel(self._fit_job)
            except Exception:
                pass
        self._fit_job = self.after(120, self._refit)

    def _refit(self):
        self._fit_job = None
        n = len(self.get_children())
        limit = self._avail_rows()
        if n <= limit:
            self.configure(height=max(1, n))
            self._hide_sb()
        else:
            self.configure(height=limit)
            self._show_sb()

    def _show_sb(self):
        if self._sb is None:
            self._sb = ThinScrollbar(self, command=self.yview)
        else:
            self._sb.show()
        self.configure(yscrollcommand=self._sb.set)
        try:
            self._sb.set(*self.yview())
        except Exception:
            pass

    def _hide_sb(self):
        if self._sb is None:
            return
        self._sb.hide()
        self.configure(yscrollcommand="")
