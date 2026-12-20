# -*- coding: utf-8 -*-
"""成长类型：列表页 + 详情页。"""

import tkinter as tk
from tkinter import ttk, messagebox

from ..theme import *
from ..tree import SortableTree, AutoHeightTree
from ..winutil import numkey as _numkey
from ..infobar import InfoBar
from ..pagestate import PageState
from ..columns import *
from officermeta import field as meta_field
from officermeta import debut_sort_key as _debut_sort_key
from valuemap import condition_of
import tacticmeta as tacticdesc


class GrowthPages:
    """成长类型：列表页 + 详情页。"""

    def _build_all_growth_page(self):
        page = self.pages["allgrowth"]
        f = tk.Frame(page, bg=BG)
        f.pack(fill="both", expand=True)

        head = tk.Frame(f, bg=BG)
        head.pack(fill="x", padx=16, pady=(14, 4))
        self.lbl_ag_head = tk.Label(
            head, text="全部成长类型", bg=BG, fg=FG_GOLD,
            font=(UI_FONT, 15, "bold"))
        self.lbl_ag_head.pack(side="left")
        tk.Label(head, text="　双击查看该成长类型的专长",
                 bg=BG, fg=FG_DIM, font=(UI_FONT, 11)).pack(side="left")

        cols = ("id", "name", "nskills", "sample")
        heads = {"id": "ID", "name": "成长类型", "nskills": "专长数",
                 "sample": "专长一览"}
        widths = {"id": 60, "name": 220, "nskills": 90, "sample": 900}
        anchors = {"name": "w", "sample": "w"}

        wrap = tk.Frame(f, bg=BG)
        wrap.pack(fill="both", expand=True, padx=16, pady=(0, 12))
        self.tbl_allgrowth = AutoHeightTree(wrap, cols, heads, widths, anchors,
                                      selectmode="browse")
        self._style(self.tbl_allgrowth)
        self.tbl_allgrowth.pack(side="left", fill="both", expand=True)
        for c in ("id", "nskills"):
            self.tbl_allgrowth.set_sort_key(
                c, lambda v: int(v) if str(v).isdigit() else 0)
        self.tbl_allgrowth.bind("<Double-1>", self._open_growth_from_allrowth)
        self.tbl_allgrowth.bind("<Return>", self._open_growth_from_allrowth)

    def _fill_all_growth(self):
        rows = []
        for g in self.static["growth_types"]:
            names = []
            for e in g["skills"]:
                s = self.sk_by_id.get(e["skill"], {})
                names.append(s.get("name", f"#{e['skill']}"))
            rows.append((str(g["id"]), (
                g["id"], g["name"], len(g["skills"]), "　".join(names))))
        self.tbl_allgrowth.set_rows(rows)
        self.lbl_ag_head.config(
            text=f"全部成长类型（{len(self.static['growth_types'])} 种）")

    def _open_growth_from_allrowth(self, evt=None):
        if not self._row_mouse_event(self.tbl_allgrowth, evt):
            return
        sel = self.tbl_allgrowth.selection()
        if not sel:
            return
        gid = int(sel[0])
        self.show_growth_type(gid)

    def _build_growth_page(self):
        page = self.pages["growth"]
        f = tk.Frame(page, bg=BG)
        f.pack(fill="both", expand=True)

        self.lbl_gt_title = tk.Label(f, text="", bg=BG, fg=FG_GOLD,
                                     font=(GAME_FONT, 19, "bold"))
        self.lbl_gt_title.pack(pady=(10, 4))

        # 战法条 / 专长条：同一个 InfoBar 组件，版式与表格分节行一致
        self.bar_gt_tactic = InfoBar(f, "战法", name_width=13)
        self.bar_gt_tactic.detach()
        # 专长条常驻：悬停只改文字，不反复 pack/unpack（否则每次移动都重排，很卡）
        self.bar_gt_skill = InfoBar(f, "专长", name_width=13)
        self.bar_gt_skill.attach(before=None)

        wrap = tk.Frame(f, bg=BG)
        wrap.pack(fill="both", expand=True, padx=14, pady=(0, 10))
        self.tbl_growth = SortableTree(
            wrap, COMBO_COLS, COMBO_HEADS, COMBO_WIDTHS, COMBO_ANCHORS,
            selectmode="browse")
        self._style(self.tbl_growth)
        self._scrolled(wrap, self.tbl_growth)
        for c in ("lead", "valor", "intel", "politics"):
            self.tbl_growth.set_sort_key(c, _numkey)
        self.tbl_growth.set_sort_key("service", _debut_sort_key)
        self.tbl_growth.bind("<Double-1>", self._gt_all_dbl)
        self.tbl_growth.bind("<Return>", self._gt_all_dbl)
        self.tbl_growth.bind("<Motion>", self._gt_all_hover)
        self.tbl_growth.bind("<Leave>", lambda e: self._gt_clear_hover())
        self.tbl_growth.bind("<Button-1>", self._combo_mark_click)

    def show_growth_type(self, gid):
        """打开「纯成长类型」详情（不带武将）。"""
        g = self.gt_by_id.get(gid)
        if not g:
            messagebox.showinfo("提示", f"成长类型 #{gid} 无数据")
            return
        self.navigate(PageState("allgrowth", "growth", growth=g))

    def show_growth_of_officer(self, officer):
        """从某个武将打开该武将的成长类型详情（带战法与四维）。"""
        if not officer:
            return
        g = self.gt_by_id.get(officer.get("growth"))
        self.navigate(PageState("allgrowth", "growth", officer=officer,
                                growth=g))

    def _page_growth(self, state):
        """画出成长类型详情页（由导航层调用）。

        两种情况：
            · state.officer 非空：从某武将进来，标题带四维、显示战法条
            · state.officer 为空：纯成长类型，只有类型名 + 专长 + 武将清单
        """
        officer = state.officer
        if officer:
            officer = self._fresh_officer(officer)

        g = state.growth or (self.gt_by_id.get(officer.get("growth"))
                             if officer else None)
        if not g:
            return
        gid = g["id"]

        stats = ""
        if officer:
            stats = "　　%s　%s" % (officer["name"],
                                    "/".join(self._stat_cells(officer)))
        self.lbl_gt_title.config(text=f"{g['name']}{stats}")

        # 战法条：只在「从某个武将进来」时显示
        tac = ""
        if officer:
            tac = self.tactic_name(officer)
        if tac:
            self.bar_gt_tactic.show(tac, tacticdesc.desc(tac, "（暂无描述）"))
            if not self.bar_gt_tactic.winfo_manager():
                # 必须插在「专长条」之前，否则会跑到专长条下面
                self.bar_gt_tactic.attach(before=self.bar_gt_skill)
        else:
            self.bar_gt_tactic.detach()
        self._gt_clear_hover()

        members = [o for o in self._corps_members() if o["growth"] == g["id"]]

        # 合并到一张表：专长段 + 武将段
        rows = []
        # --- 分段标题 1 ---
        rows.append(("h_sk", ("━━ 专长（%d）━━" % len(g["skills"]),) +
                     ("",) * (len(COMBO_COLS) - 1)))
        blank = ("",) * (len(COMBO_COLS) - 2)
        for e in g["skills"]:
            sid = e["skill"]
            sk = self.sk_by_id.get(sid, {})
            rows.append(("s%d" % sid,
                         (sk.get("name", f"#{sid}"),
                          condition_of(e["val"])) + blank))

        # --- 分段标题 2 ---
        rows.append(("h_mem", ("━━ 拥有此成长类型的武将（%d）━━" % len(members),) +
                     ("",) * (len(COMBO_COLS) - 1)))
        for o in members:
            g2 = self.gt_by_id.get(o["growth"], {})
            idx = o.get("idx", -1)
            rows.append(("o%d" % o["addr"], (
                o["name"], "双击查看该武将的详情",
                *self._stat_cells(o),
                g2.get("name", f"#{o['growth']}"),
                self.tactic_of(o),
                self.debut_of(o),
                self._corps_label(o),
                self.castle_of(o),
                self.action_of(o),
                MARK_ON if idx in self.marked else MARK_OFF,
            )))

        self.tbl_growth.set_rows(rows)
        self._tag_section_rows(self.tbl_growth, "h_sk", "h_mem")

        self._current_growth = g
        self._cur_officer = officer
        self.lbl_crumb.config(
            text=(f"{g['name']} › {officer['name']}" if officer else g["name"]))
        # 实体已记录在 PageState 里，导航层负责渲染

    def _gt_all_dbl(self, ev=None):
        """成长类型页双击：专长行 -> 专长页；武将行 -> 该武将的成长类型。"""
        if not self._row_mouse_event(self.tbl_growth, ev):
            return
        sel = self.tbl_growth.selection()
        if not sel:
            return
        iid = sel[0]
        if iid.startswith("s"):
            self.show_skill(int(iid[1:]))
        elif iid.startswith("o"):
            self._open_growth_from_member_addr(int(iid[1:]))

    PLACEHOLDER_SKILL = "（把鼠标移到下面的「专长」行，这里显示它的说明）"

    def _gt_clear_hover(self):
        self._gt_hover_iid = None
        self.bar_gt_skill.show("", self.PLACEHOLDER_SKILL)

    def _gt_all_hover(self, ev):
        iid = self.tbl_growth.identify_row(ev.y)
        if iid == getattr(self, "_gt_hover_iid", None):
            return                      # 同一行，跳过（鼠标移动很频繁）
        self._gt_hover_iid = iid
        if not iid or not iid.startswith("s"):
            self.bar_gt_skill.show("", self.PLACEHOLDER_SKILL)
            return
        sk = self.sk_by_id.get(int(iid[1:]), {})
        if sk:
            self.bar_gt_skill.set_tag("专长")
            nm = sk.get("name", "")
            desc = sk.get("desc", "")
            eff = self.skill_effect_text(nm)
            if eff:
                desc = (desc + "　" + eff) if desc else eff
            self.bar_gt_skill.show(nm, desc)

    def _open_growth_from_member_addr(self, addr):
        """成员段里的「武将」行 -> 打开该武将的详情页。"""
        o = next((x for x in self.offs if x["addr"] == addr), None)
        if o:
            self.show_officer(o)

    def _open_growth_from_skill_gid(self, gid):
        """专长页点「成长类型」行 -> 纯成长类型详情（不带武将）。"""
        self.show_growth_type(gid)
