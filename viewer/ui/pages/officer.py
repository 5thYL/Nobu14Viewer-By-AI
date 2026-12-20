# -*- coding: utf-8 -*-
"""武将：列表页 + 详情页。

列表页 list     全部武将表格（可排序/筛选/标记）
详情页 officer  单个武将：四维、战法、成长类型、专长与获得条件
"""

import tkinter as tk
from tkinter import ttk, messagebox

from ..theme import *
from ..tree import SortableTree, numkey as _numkey
from ..columns import *
from ..infobar import InfoBar
from ..markutil import apply_mark
from ..pagestate import PageState
from officermeta import field as meta_field
from officermeta import debut_sort_key as _debut_sort_key
from valuemap import condition_of
import tacticmeta as tacticdesc

# 武将详情页表格与成长类型详情页同一套列，方便显示「同类型武将」段
OF_COLS = COMBO_COLS
OF_HEADS = COMBO_HEADS
OF_WIDTHS = COMBO_WIDTHS
OF_ANCHORS = COMBO_ANCHORS


class OfficerPages:
    """武将：列表页 + 详情页。"""

    # ==================== 列表页 ====================
    def _build_list_page(self):
        f = self.pages["list"]

        head = tk.Frame(f, bg=BG)
        head.pack(fill="x", padx=16, pady=(12, 6))
        self.lbl_list_head = tk.Label(
            head, text="武将列表", bg=BG, fg=FG_GOLD,
            font=(UI_FONT, 14, "bold"))
        self.lbl_list_head.pack(side="left")
        tk.Label(head,
                 text="　双击查看武将详情　·　点标题排序　·　"
                      "右键标题筛选　·　点「标记」勾选",
                 bg=BG, fg=FG_DIM, font=(UI_FONT, 11)).pack(side="left")

        wrap = tk.Frame(f, bg=BG)
        wrap.pack(fill="both", expand=True, padx=16, pady=(0, 6))
        self.tbl_list = SortableTree(wrap, LIST_COLS, LIST_HEADS,
                                      LIST_WIDTHS, LIST_ANCHORS,
                                      selectmode="browse")
        self._style(self.tbl_list)
        self._scrolled(wrap, self.tbl_list)
        self.tbl_list.bind("<Button-1>", self._on_mark_click)

        for c in ("lead", "valor", "intel", "politics"):
            self.tbl_list.set_sort_key(c, _numkey)
        self.tbl_list.set_sort_key("service", _debut_sort_key)
        self.tbl_list.set_sort_key("growth", lambda v: v)

        self.tbl_list.bind("<Double-1>", self._open_officer)
        self.tbl_list.bind("<Return>", self._open_officer)

        tk.Label(f, text="双击或按 Enter 进入该武将的详情",
                 bg=BG, fg=FG_DIM, font=(UI_FONT, 11)).pack(
            anchor="w", padx=16, pady=(0, 10))

    def _fill_list(self):
        members = self._corps_members()
        rows = []
        for o in members:
            g = self.gt_by_id.get(o["growth"], {})
            idx = o.get("idx", -1)
            rows.append((str(o["addr"]), (
                o["name"], *self._stat_cells(o),
                g.get("name", f"#{o['growth']}"),
                self.tactic_of(o),
                self.debut_of(o),
                self._corps_label(o),
                self.castle_of(o),
                self.action_of(o),
                MARK_ON if idx in self.marked else MARK_OFF,
            )))
        self.tbl_list.set_rows(rows)
        self.lbl_list_head.config(text=f"武将列表（{len(members)} 人）")

    def _open_officer(self, evt=None):
        """列表双击 -> 武将详情。"""
        if not self._row_mouse_event(self.tbl_list, evt):
            return
        sel = self.tbl_list.selection()
        if not sel:
            return
        addr = int(sel[0])
        o = next((x for x in self.offs if x["addr"] == addr), None)
        if o:
            self.show_officer(o)

    # ==================== 详情页 ====================
    def _build_officer_page(self):
        f = self.pages["officer"]

        self.lbl_of_title = tk.Label(f, text="", bg=BG, fg=FG_GOLD,
                                     font=(GAME_FONT, 19, "bold"))
        self.lbl_of_title.pack(pady=(10, 2))
        self.lbl_of_title.configure(cursor="hand2")
        self.lbl_of_title.bind("<Double-1>", self._of_open_growth)
        # 武将自身的信息（与成长类型详情区分开）
        self.lbl_of_meta = tk.Label(f, text="", bg=BG, fg=FG_DIM,
                                    font=(UI_FONT, 11))
        self.lbl_of_meta.pack(pady=(0, 4))

        # 战法条 / 专长条：与成长类型详情页完全一致的版式
        self.bar_of_tactic = InfoBar(f, "战法", name_width=13)
        self.bar_of_tactic.detach()
        # 专长条常驻：悬停只改文字，避免反复重排
        self.bar_of_skill = InfoBar(f, "专长", name_width=13)
        self.bar_of_skill.attach()

        wrap = tk.Frame(f, bg=BG)
        wrap.pack(fill="both", expand=True, padx=14, pady=(8, 10))
        self.tbl_officer = SortableTree(wrap, OF_COLS, OF_HEADS, OF_WIDTHS,
                                    OF_ANCHORS, selectmode="browse")
        self._style(self.tbl_officer)
        self._scrolled(wrap, self.tbl_officer)
        self.tbl_officer.set_sort_key("name", lambda v: v)
        self.tbl_officer.bind("<Double-1>", self._of_dbl)
        self.tbl_officer.bind("<Return>", self._of_dbl)
        self.tbl_officer.bind("<Motion>", self._of_hover)
        self.tbl_officer.bind("<Leave>", lambda e: self._of_clear_hover())
        self.tbl_officer.bind("<Button-1>", self._combo_mark_click)

    def show_officer(self, officer):
        """打开某个武将的详情（导航入口）。"""
        self.navigate(PageState("list", "officer", officer=officer))

    def _page_officer(self, state):
        """画出武将详情页（由导航层调用）。"""
        if not state.officer:
            return
        officer = self._fresh_officer(state.officer)
        g = self.gt_by_id.get(officer["growth"], {})
        idx = officer.get("idx", -1)

        # 标题：成长类型 + 姓名 + 四维（与成长类型详情页同一写法）
        sv = self._stat_cells(officer)
        stats = (f"{g.get('name', '')}　　{officer['name']}"
                 f"　{'/'.join(sv)}")
        self.lbl_of_title.config(text=stats)

        # 第二行：势力 / 身分 / 登场 / 生没
        parts = []
        fl = self._corps_label(officer)
        if fl and fl != "—":
            parts.append(f"势力　{fl}")
        st = self.meta_value(officer, "status", "")
        if st and st != "-":
            parts.append(f"身分　{st}")
        parts.append(f"登场　{self.debut_of(officer)}")
        b = self.meta_value(officer, "birth", 0)
        d = self.meta_value(officer, "death", 0)
        if b:
            parts.append(f"{b if b else '?'} - {d if d else '?'}")
        self.lbl_of_meta.config(text="　·　".join(parts))

        # 战法条：直接从游戏内存读（记录 +0x84 链表 → 战法表条目）。
        # 不做任何手工补录——取不到就显示「未取到」，而不是让人手填。
        tac = self.tactic_name(officer)
        if tac:
            meta = self.tactic_meta(tac)
            eff = "；".join(meta.get("effects") or [])
            sub = tacticdesc.desc(tac, "（暂无描述）")
            tag = []
            if meta.get("system"):
                tag.append("【系统】" + meta["system"])
            if meta.get("cost"):
                tag.append("【采配】%d" % meta["cost"])
            if tag:
                sub += "　" + "　".join(tag)
            if eff:
                sub += "　【效果】" + eff
            self.bar_of_tactic.show(tac, sub)
        else:
            self.bar_of_tactic.show(
                "—", "没有取到这名武将的战法")
        if not self.bar_of_tactic.winfo_manager():
            self.bar_of_tactic.attach(before=self.bar_of_skill)
        self.bar_of_tactic.set_action("")
        self._of_clear_hover()

        # 表格：专长段 + 同类型武将段
        skills = g.get("skills", [])
        blank = ("",) * (len(COMBO_COLS) - 2)
        rows = [("h_s", ("━━ 专长（%d）━━" % len(skills),) +
                 ("",) * (len(COMBO_COLS) - 1))]
        for e in skills:
            sid = e["skill"]
            sk = self.sk_by_id.get(sid, {})
            rows.append(("s%d" % sid,
                         (sk.get("name", f"#{sid}"),
                          condition_of(e["val"])) + blank))

        same = [o for o in self._corps_members()
                if o["growth"] == officer["growth"]]
        rows.append(("h_mem", ("━━ 同类型武将（%d）━━" % len(same),) +
                     ("",) * (len(COMBO_COLS) - 1)))
        for o in same:
            g2 = self.gt_by_id.get(o["growth"], {})
            i2 = o.get("idx", -1)
            rows.append(("o%d" % o["addr"], (
                o["name"], "·", *self._stat_cells(o),
                g2.get("name", f"#{o['growth']}"),
                self.tactic_of(o),
                self.debut_of(o),
                self._corps_label(o),
                self.castle_of(o),
                self.action_of(o),
                MARK_ON if i2 in self.marked else MARK_OFF,
            )))

        self.tbl_officer.set_rows(rows)
        self._tag_section_rows(self.tbl_officer, "h_s", "h_mem")

        self._cur_officer = officer
        self.lbl_crumb.config(text=officer["name"])

    # ---- 详情页交互 ----
    PLACEHOLDER_SKILL = "（把鼠标移到下面的「专长」行，这里显示它的说明）"

    def _of_open_growth(self, ev=None):
        """双击标题 -> 该武将的成长类型详情。"""
        if self._cur_officer:
            self.show_growth_of_officer(self._cur_officer)

    def _of_dbl(self, evt=None):
        if not self._row_mouse_event(self.tbl_officer, evt):
            return
        sel = self.tbl_officer.selection()
        if not sel:
            return
        iid = sel[0]
        if iid.startswith("s"):
            self.show_skill(int(iid[1:]))
        elif iid.startswith("o"):
            o = next((x for x in self.offs if x["addr"] == int(iid[1:])), None)
            if o:
                self.show_officer(o)

    def _of_hover(self, ev):
        """悬停专长行 -> 专长条显示该专长的说明。"""
        iid = self.tbl_officer.identify_row(ev.y)
        if iid == getattr(self, "_of_hover_iid", None):
            return                       # 同一行，跳过
        self._of_hover_iid = iid
        if not iid or not iid.startswith("s"):
            self.bar_of_skill.show("", self.PLACEHOLDER_SKILL)
            return
        sk = self.sk_by_id.get(int(iid[1:]), {})
        if sk:
            nm = sk.get("name", "")
            sub = sk.get("desc", "")
            eff = self.skill_effect_text(nm)
            if eff:
                sub += "　" + eff
            self.bar_of_skill.show(nm, sub)

    def _of_clear_hover(self):
        self._of_hover_iid = None
        self.bar_of_skill.show("", self.PLACEHOLDER_SKILL)

    # ==================== 标记列 ====================
    def _on_mark_click(self, ev):
        """点击「标记」列切换勾选状态。"""
        if self.tbl_list.identify_region(ev.x, ev.y) != "cell":
            return None
        col = self.tbl_list.identify_column(ev.x)
        try:
            ci = int(col.replace("#", "")) - 1
        except Exception:
            return None
        cols = self.tbl_list._cols
        if not (0 <= ci < len(cols)) or cols[ci] != "mark":
            return None
        iid = self.tbl_list.identify_row(ev.y)
        if not iid:
            return None
        self._toggle_mark(int(iid))
        return "break"

    def _toggle_mark(self, addr, refresh_trees=None):
        """按武将地址切换标记，并立即写入文件。"""
        o = next((x for x in self.offs if x["addr"] == addr), None)
        if not o:
            return
        idx = o.get("idx", -1)
        if idx < 0:
            return
        if idx in self.marked:
            self.marked.discard(idx)
        else:
            self.marked.add(idx)
        state = MARK_ON if idx in self.marked else MARK_OFF

        trees = [self.tbl_list]
        for name in ("tbl_officer", "tbl_growth", "tbl_skill",
                     "tbl_castle_officers"):
            w = getattr(self, name, None)
            if w is not None:
                trees.append(w)
        if refresh_trees:
            trees.extend(refresh_trees)
        for tree in trees:
            apply_mark(tree, addr, state)

        self._persist_marks()
        self._refresh_marked_panel()
