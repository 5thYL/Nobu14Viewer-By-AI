# -*- coding: utf-8 -*-
"""专长：列表页 + 详情页。"""

import tkinter as tk
from tkinter import ttk, messagebox

from ..theme import *
from ..tree import SortableTree, AutoHeightTree
from ..winutil import numkey as _numkey
from ..pagestate import PageState
from ..columns import *
from officermeta import field as meta_field
from officermeta import debut_sort_key as _debut_sort_key
from valuemap import condition_of


class SkillPages:
    """专长：列表页 + 详情页。"""

    def _build_all_skill_page(self):
        page = self.pages["allskill"]
        f = tk.Frame(page, bg=BG)
        f.pack(fill="both", expand=True)

        head = tk.Frame(f, bg=BG)
        head.pack(fill="x", padx=16, pady=(14, 4))
        self.lbl_as_head = tk.Label(
            head, text="全部专长", bg=BG, fg=FG_GOLD,
            font=(UI_FONT, 15, "bold"))
        self.lbl_as_head.pack(side="left")
        tk.Label(head, text="　双击查看该专长的各成长类型条件",
                 bg=BG, fg=FG_DIM, font=(UI_FONT, 11)).pack(side="left")

        cols = ("id", "name", "desc")
        heads = {"id": "ID", "name": "专长", "desc": "说明"}
        widths = {"id": 60, "name": 200, "desc": 1000}
        anchors = {"name": "w", "desc": "w"}

        wrap = tk.Frame(f, bg=BG)
        wrap.pack(fill="both", expand=True, padx=16, pady=(0, 12))
        self.tbl_allskill = AutoHeightTree(wrap, cols, heads, widths, anchors,
                                      selectmode="browse")
        self._style(self.tbl_allskill)
        self.tbl_allskill.pack(side="left", fill="both", expand=True)
        self.tbl_allskill.set_sort_key(
            "id", lambda v: int(v) if str(v).isdigit() else 0)
        self.tbl_allskill.bind("<Double-1>", self._open_skill_from_all)
        self.tbl_allskill.bind("<Return>", self._open_skill_from_all)

    def _build_skill_page(self):
        page = self.pages["skill"]
        f = tk.Frame(page, bg=BG)
        f.pack(fill="both", expand=True)

        self.lbl_sk_title = tk.Label(f, text="", bg=BG, fg=FG_GOLD,
                                     font=(GAME_FONT, 19, "bold"))
        self.lbl_sk_title.pack(pady=(10, 2))
        self.lbl_sk_desc = tk.Label(f, text="", bg=BG, fg=FG, wraplength=1300,
                                    justify="center", font=(GAME_FONT, 11))
        self.lbl_sk_desc.pack(pady=(0, 6))

        wrap = tk.Frame(f, bg=BG)
        wrap.pack(fill="both", expand=True, padx=14, pady=(0, 10))
        self.tbl_skill = SortableTree(
            wrap, COMBO_COLS, COMBO_HEADS, COMBO_WIDTHS, COMBO_ANCHORS,
            selectmode="browse")
        self._style(self.tbl_skill)
        self._scrolled(wrap, self.tbl_skill)
        for c in ("lead", "valor", "intel", "politics"):
            self.tbl_skill.set_sort_key(c, _numkey)
        self.tbl_skill.set_sort_key("service", _debut_sort_key)
        self.tbl_skill.bind("<Double-1>", self._sk_all_dbl)
        self.tbl_skill.bind("<Return>", self._sk_all_dbl)
        self.tbl_skill.bind("<Button-1>", self._combo_mark_click)

    def show_skill(self, sid):
        """打开某个专长的详情（导航入口）。"""
        self.navigate(PageState("allskill", "skill", skill_id=sid))

    def _page_skill(self, state):
        """画出专长详情页（由导航层调用）。"""
        sid = state.skill_id
        if sid is None:
            return
        s = self.sk_by_id.get(sid, {})
        self.lbl_sk_title.config(text=s.get("name", f"#{sid}"))

        # 该专长出现在哪些成长类型
        grows = []
        for g in self.static["growth_types"]:
            for e in g["skills"]:
                if e["skill"] == sid:
                    grows.append((g, e["val"]))
                    break

        # 哪些武将有这个专长（同时记下他成长类型里的条件）
        members = []
        for o in self._corps_members():
            g = self.gt_by_id.get(o["growth"])
            if not g:
                continue
            for e in g["skills"]:
                if e["skill"] == sid:
                    members.append((o, e["val"]))
                    break

        full = self.skill_full_text(sid)
        self.lbl_sk_desc.config(
            text=f"{full}　（出现于 {len(grows)} 个成长类型，"
                 f"当前势力有 {len(members)} 人会此专长）")

        rows = []
        rows.append(("h_g", ("━━ 出现于以下成长类型（%d）━━" % len(grows),) +
                     ("",) * (len(COMBO_COLS) - 1)))
        blank = ("",) * (len(COMBO_COLS) - 2)
        for g, val in grows:
            rows.append(("g%d" % g["id"],
                         (g["name"], condition_of(val)) + blank))

        rows.append(("h_m", ("━━ 拥有此专长的武将（%d）━━" % len(members),) +
                     ("",) * (len(COMBO_COLS) - 1)))
        for o, sval in members:
            g2 = self.gt_by_id.get(o["growth"], {})
            idx = o.get("idx", -1)
            rows.append(("o%d" % o["addr"], (
                o["name"], condition_of(sval), *self._stat_cells(o),
                g2.get("name", f"#{o['growth']}"),
                self.tactic_of(o),
                self.debut_of(o),
                self._corps_label(o),
                self.castle_of(o),
                self.action_of(o),
                MARK_ON if idx in self.marked else MARK_OFF,
            )))

        self.tbl_skill.set_rows(rows)
        self._tag_section_rows(self.tbl_skill, "h_g", "h_m")

        self._current_skill = sid
        if self._current_growth:
            self.lbl_crumb.config(
                text=f"{self._current_growth['name']} › {s.get('name','')}")
        else:
            self.lbl_crumb.config(text=s.get("name", ""))

    def _sk_all_dbl(self, ev=None):
        """专长页双击：成长类型行 -> 成长类型详情；武将行 -> 该武将详情。"""
        if not self._row_mouse_event(self.tbl_skill, ev):
            return
        sel = self.tbl_skill.selection()
        if not sel:
            return
        iid = sel[0]
        if iid.startswith("g"):
            self._open_growth_from_skill_gid(int(iid[1:]))
        elif iid.startswith("o"):
            self._open_growth_from_member_addr(int(iid[1:]))

    def _fill_all_skill(self):
        rows = []
        for s in self.static["skills"]:
            rows.append((str(s["id"]), (s["id"], s.get("name", ""),
                                        self.skill_full_text(s["id"]))))
        self.tbl_allskill.set_rows(rows)
        self.lbl_as_head.config(
            text=f"全部专长（{len(self.static['skills'])} 种）")

    def _open_skill_from_all(self, evt=None):
        if not self._row_mouse_event(self.tbl_allskill, evt):
            return
        sel = self.tbl_allskill.selection()
        if not sel:
            return
        self._current_growth = None
        self.show_skill(int(sel[0]))
