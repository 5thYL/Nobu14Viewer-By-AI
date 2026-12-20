# -*- coding: utf-8 -*-
"""跨页面共用的表格/行构造与标记列处理。"""

import tkinter as tk
from tkinter import ttk, messagebox

from ..theme import *
from ..tree import SortableTree, AutoHeightTree
from ..columns import *
from officermeta import field as meta_field
from valuemap import condition_of

_SUPER_DIGITS = str.maketrans("0123456789", "⁰¹²³⁴⁵⁶⁷⁸⁹")


class CommonPages:
    """跨页面共用的表格/行构造与标记列处理。"""

    def _combo_mark_click(self, ev):
        """合并表里点「标记」列 -> 切换勾选。"""
        tree = ev.widget
        if tree.identify_region(ev.x, ev.y) != "cell":
            return None
        col = tree.identify_column(ev.x)
        try:
            ci = int(col.replace("#", "")) - 1
        except Exception:
            return None
        if not (0 <= ci < len(tree._cols)) or tree._cols[ci] != "mark":
            return None
        iid = tree.identify_row(ev.y)
        if not iid or not iid.startswith("o"):
            return "break"
        self._toggle_mark(int(iid[1:]))
        return "break"

    def _tag_section_rows(self, tree, *header_prefixes):
        """给分段标题行加深色底色，和内容行区分开。"""
        for iid in tree.get_children():
            if any(iid.startswith(p.split("_")[0] + "_")
                   for p in header_prefixes):
                try:
                    tree.tag_configure("section", background=HEAD_BG,
                                       foreground=FG_GOLD)
                    tree.item(iid, tags=("section",))
                except Exception:
                    pass

    @staticmethod
    def _row_mouse_event(tree, ev):
        """双击处理是否来自数据行内的鼠标事件。

        滚轮滚下去以后，Tk 的 selection 可能仍停在旧行；此时双击表头会
        误触发页面的双击回调，打开「表头后面那一行」的详情。双击表头
        只应交给列头排序（heading command），所以鼠标事件若不在 cell
        区域就直接忽略。键盘 Return 事件（num 不是 1）照常放行。
        """
        if ev is None or getattr(ev, "num", None) != 1:
            return True
        try:
            return tree.identify_region(ev.x, ev.y) == "cell"
        except Exception:
            return False

    @staticmethod
    def _jump_to_tree_row(tree, iid):
        """选中并滚动到指定行（新增成员后定位用）。"""
        try:
            if not tree.exists(iid):
                return False
            tree.selection_set(iid)
            tree.focus(iid)
            tree.see(iid)
            return True
        except Exception:
            return False

    def _cond_text(self, gid, sid):
        g = self.gt_by_id.get(gid)
        if not g:
            return "—"
        for e in g["skills"]:
            if e["skill"] == sid:
                return condition_of(e["val"])
        return "—"

    def _stat_text(self, base, exp):
        """单个属性单元格：基准 82(+¹³) / 当前 95。

        原始成长经验是 `成长*100+经验余数`；`//100` 是成长（括号内上标小字），
        基准排序按括号前的 82，当前直接返回 82+13=95。
        """
        grow = int(exp or 0) // 100
        if getattr(self, "stat_mode", "base") == "current":
            return str(int(base) + grow)
        if grow:
            return "%s(+%s)" % (base, str(grow).translate(_SUPER_DIGITS))
        return str(base)

    def _stat_cells(self, o):
        """四维显示值（顺序与 STAT_BASE_COLS 一致）。"""
        return tuple(self._stat_text(o.get(base, 0), o.get(exp_key, 0))
                     for base, exp_key in STAT_EXP_PAIRS)

    def _officer_row(self, o):
        """统一的武将行（列顺序与 LIST_COLS 一致，末列是标记）。"""
        g = self.gt_by_id.get(o["growth"], {})
        idx = o.get("idx", -1)
        return (str(o["addr"]), (
            o["name"], *self._stat_cells(o),
            g.get("name", f"#{o['growth']}"),
            self.tactic_of(o),
            self.debut_of(o),
            self._corps_label(o),
            self.castle_of(o),
            self.action_of(o),
            MARK_ON if idx in self.marked else MARK_OFF,
        ))
