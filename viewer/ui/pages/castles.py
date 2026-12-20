# -*- coding: utf-8 -*-
"""城池页（真实游戏内存数据）。

城池列表：当前顶部「势力」选中势力的城池（读游戏城池表，运行时扫描定位）；
列：城池 / 种类（本城/分城）/ 武将数量 / 人口 / 兵力 / 定位。
「兵力」= 最大领民兵 + 最大常备兵（由人口/民忠/兵舍经设施、政策修正算出）。

双击城池行或选中后按 Enter 进入城池详情，显示该城武将列表（与武将
列表一样支持排序、筛选、标记和进入武将详情）。
「定位」是一个单格三档按钮（覆盖层自绘）：前线 / 未标 / 后方并排，
点哪个就选哪个，只有选中的那个按钮着色（不再整行染色）；部署页左侧
列出全部城池，前线整行金色并永远排在最上面，后方整行冷色并永远排在最下面。

前线/后方选择与部署计划保存在 nobu14viewer_userdata.json（frontline_castles /
rear_castles / deployments）。武将所属城池用城堡对象指针归属，避免
「清洲城」同名冲突。
"""

import tkinter as tk

from ..theme import *
from ..tree import SortableTree, AutoHeightTree, numkey as _numkey
from ..role_toggle import RoleToggleOverlay
from ..columns import (LIST_COLS, LIST_HEADS, LIST_WIDTHS, LIST_ANCHORS,
                       MARK_ON, MARK_OFF)
from ..pagestate import PageState
from officermeta import debut_sort_key as _debut_sort_key
import userdata as ud

CASTLE_COLS = ("name", "kind", "n_officers", "population", "troops",
               "role")
CASTLE_HEADS = {"name": "城池", "kind": "种类", "n_officers": "武将数量",
                "population": "人口", "troops": "兵力", "role": "定位"}
CASTLE_WIDTHS = {"name": 180, "kind": 70, "n_officers": 90,
                 "population": 100, "troops": 90, "role": 140}
CASTLE_ANCHORS = {"name": "w", "kind": "center", "role": "center"}

# 定位列的单格文字（覆盖层 RoleToggleOverlay 会在上面画三个按钮；
# 这里保留文字值用于筛选 / 复制）。
CASTLE_ROLE_CELLS = {
    "frontline": "前线",
    None: "未标",
    "rear": "后方",
}


class CastlePages:
    """城池列表 + 城池详情（真实内存数据）。"""

    # ---- 真实城池数据 -----------------------------------------------------
    def _castle_scope(self):
        """当前顶部势力选择 -> (过滤 key, 显示名)。"""
        cid = getattr(self, "cur_corps", None)
        if cid == "__none__":
            return "__none__", "无势力"
        if isinstance(cid, int):
            return cid, self._force_label(cid)
        return "__all__", "全部势力"

    def _castle_list_for_scope(self):
        """当前选中势力的城池（整张城池表来自 Game.castles()）。"""
        key, _label = self._castle_scope()
        rows = getattr(self, "castles", []) or []
        if key == "__all__":
            return list(rows)
        if key == "__none__":
            return [c for c in rows if not c.get("force")]
        return [c for c in rows if c.get("force") == key]

    def _castle_by_id(self, cid):
        if cid is None:
            return None
        target = str(cid)
        for c in getattr(self, "castles", []) or []:
            if str(c.get("id")) == target:
                return c
        return None

    @staticmethod
    def _castle_troops(c):
        return int(c.get("max_levy", 0)) + int(c.get("max_standing", 0))

    # ---- 前线 / 部署计划持久化 -------------------------------------------
    def _load_castle_plan(self, d):
        """从 userdata 字典读回 前线/后方/部署计划（不改文件）。"""
        def _id_set(key):
            out = set()
            for x in (d.get(key) or []):
                try:
                    out.add(int(x))
                except (TypeError, ValueError):
                    pass
            return out

        fronts = _id_set("frontline_castles")
        rears = _id_set("rear_castles")
        # 前线 / 后方互斥；手改过的旧数据若重叠，前线优先。
        rears -= fronts
        self.frontline_ids = fronts
        self.rear_ids = rears

        deps = {}
        raw = d.get("deployments") or {}
        if isinstance(raw, dict):
            for k, v in raw.items():
                try:
                    cid = int(k)
                except (TypeError, ValueError):
                    continue
                if not isinstance(v, list):
                    continue
                vals = []
                for x in v:
                    try:
                        xi = int(x)
                    except (TypeError, ValueError):
                        continue
                    if xi not in vals:
                        vals.append(xi)
                deps[cid] = vals
        self.deployments = deps

    def _apply_castle_plan(self):
        """把 app 级前线/后方集合与部署字典套到刚读回来的城池对象上。"""
        for c in getattr(self, "castles", []) or []:
            idx = c.get("idx")
            c["frontline"] = idx in self.frontline_ids
            c["rear"] = idx in self.rear_ids
            # 同一个 list 对象：部署页增删后 app 级字典立即同步
            c["deploy"] = self.deployments.setdefault(idx, [])

    def _load_castles_from_game(self):
        """每次 refresh 后重读城池、绑定城内武将、套用本地前线/部署计划。"""
        try:
            self.castles = self.game.castles() if self.game else []
        except Exception:
            self.castles = []
        # 武将按 castle_ptr 归到城池记录（城名可能重复，不能按 name 分组）
        by_ptr = {}
        for o in getattr(self, "offs", []) or []:
            ptr = o.get("castle_ptr") or 0
            idx = o.get("idx", -1)
            if ptr and idx >= 0:
                by_ptr.setdefault(ptr, []).append(idx)
        for c in self.castles:
            officers = by_ptr.get(c.get("addr"), [])
            c["officers"] = officers
            # 列表的「武将数量」只统计已登场武将（登場列 = 是）；
            # 未登场/未启用（登场列显示年份或「—」）不纳入统计。
            c["officers_present"] = [
                i for i in officers
                if (self._by_idx.get(i)
                    and self.debut_of(self._by_idx[i]) == "是")
            ]
            c["n_officers"] = len(c["officers_present"])
        self._apply_castle_plan()

    def _persist_castle_plan(self):
        d = self._file_data()
        d["frontline_castles"] = sorted(self.frontline_ids)
        d["rear_castles"] = sorted(self.rear_ids)
        d["deployments"] = {str(k): list(v) for k, v in self.deployments.items()
                            if v}
        ud.save(d)
        self.user_data = d

    def _persist_castle_marks(self):
        """前线 / 后方标记即时保存；不动尚未保存的部署成员。"""
        d = self._file_data()
        d["frontline_castles"] = sorted(self.frontline_ids)
        d["rear_castles"] = sorted(self.rear_ids)
        ud.save(d)
        self.user_data = d

    # ---- 城池列表页 ----------------------------------------------------
    def _build_all_castles_page(self):
        page = self.pages["allcastles"]
        f = tk.Frame(page, bg=BG)
        f.pack(fill="both", expand=True)

        head = tk.Frame(f, bg=BG)
        head.pack(fill="x", padx=16, pady=(14, 4))
        self.lbl_castle_head = tk.Label(
            head, text="城池", bg=BG, fg=FG_GOLD,
            font=(UI_FONT, 15, "bold"))
        self.lbl_castle_head.pack(side="left")
        tk.Label(head, text="　双击查看城池详情　·　点标题排序　·　"
                            "右键标题筛选　·　点「定位」按钮直接选择",
                 bg=BG, fg=FG_DIM, font=(UI_FONT, 10)).pack(side="left")
        self.lbl_castle_demo = tk.Label(
            head, text="实时内存数据", bg=BG, fg=FG_DIM,
            font=(UI_FONT, 10))
        self.lbl_castle_demo.pack(side="right")

        wrap = tk.Frame(f, bg=BG)
        wrap.pack(fill="both", expand=True, padx=16, pady=(0, 12))
        self.tbl_allcastles = SortableTree(
            wrap, CASTLE_COLS, CASTLE_HEADS, CASTLE_WIDTHS, CASTLE_ANCHORS,
            selectmode="browse")
        self._style(self.tbl_allcastles)
        self._scrolled(wrap, self.tbl_allcastles)
        for c in ("n_officers", "population", "troops"):
            self.tbl_allcastles.set_sort_key(
                c, lambda v: int(v) if str(v).isdigit() else 0)
        self.tbl_allcastles.bind("<Double-1>", self._open_castle_selected)
        self.tbl_allcastles.bind("<Return>", self._open_castle_selected)
        self._castle_role_overlay = RoleToggleOverlay(
            self.tbl_allcastles, "role",
            lambda iid: self._castle_role(self._castle_by_id(iid)),
            lambda iid, role: self._set_castle_role(
                self._castle_by_id(iid), role))
        tk.Label(f, text="双击或按 Enter 进入该城池的详情",
                 bg=BG, fg=FG_DIM, font=(UI_FONT, 11)).pack(
            anchor="w", padx=16, pady=(0, 10))

    def _fill_all_castles(self):
        _, label = self._castle_scope()
        castles = self._castle_list_for_scope()
        rows = []
        for c in castles:
            rows.append((c["id"], (
                c["name"], c["kind"], c.get("n_officers", 0),
                c.get("population", 0), self._castle_troops(c),
                self._castle_role_cell(c))))
        self.tbl_allcastles.set_rows(rows)
        self.lbl_castle_head.config(
            text=f"城池 · 当前势力：{label}（{len(castles)} 座）")
        self.lbl_castle_demo.config(
            text=("游戏快照" if getattr(self.game, "is_snapshot", False)
                  else "实时内存数据"))
        ov = getattr(self, "_castle_role_overlay", None)
        if ov is not None:
            ov.schedule()

    def _castle_role(self, c):
        """返回城池对象的当前角色：'frontline' / 'rear' / None。"""
        if c is None:
            return None
        if c.get("frontline"):
            return "frontline"
        if c.get("rear"):
            return "rear"
        return None

    def _castle_role_cell(self, c):
        """定位列底层文字值（筛选/复制用；显示由 RoleToggleOverlay 负责）。"""
        return CASTLE_ROLE_CELLS[self._castle_role(c)]

    def _castle_role_ids(self, role):
        return self.frontline_ids if role == "frontline" else self.rear_ids

    def _toggle_castle_role(self, c, role):
        """兼容旧调用：当前是 role 就取消，否则设为 role。"""
        if role not in ("frontline", "rear") or c is None:
            return
        target = None if self._castle_role(c) == role else role
        self._set_castle_role(c, target)

    def _set_castle_role(self, c, role):
        """把城池设为 前线 / 后方 / 未标（None）之一，三者互斥。"""
        if role not in (None, "frontline", "rear") or c is None:
            return
        prev = self._castle_role(c)
        if prev == role:
            return
        if prev is not None:
            c[prev] = False
            self._castle_role_ids(prev).discard(c.get("idx"))
        if role is not None:
            c[role] = True
            self._castle_role_ids(role).add(c.get("idx"))
        self._persist_castle_marks()
        self._update_castle_role_cells(c)
        ov = getattr(self, "_castle_role_overlay", None)
        if ov is not None:
            ov.schedule()
        if getattr(self, "tbl_deploy_castles", None) is not None:
            self._deploy_refresh_castles()
        names = {"frontline": "前线", "rear": "后方"}
        if role is None:
            msg = "已取消" + names[prev] + "：" + c["name"]
        else:
            msg = "已标为" + names[role] + "：" + c["name"]
            if prev is not None:
                msg += "（已取消" + names[prev] + "）"
        self.lbl_status.config(text=msg)

    def _update_castle_role_cells(self, c):
        """原地更新底层「定位」文字值（供筛选/复制），保留行选择与当前排序。"""
        tree = self.tbl_allcastles
        iid = c.get("id")
        cols = list(getattr(tree, "_cols", ()))
        if "role" not in cols:
            return
        i = cols.index("role")
        text = self._castle_role_cell(c)
        rows = getattr(tree, "_rows", None)
        if rows:
            for k, (rid, vals) in enumerate(rows):
                if str(rid) != str(iid):
                    continue
                if len(vals) == len(cols):
                    nv = list(vals)
                    nv[i] = text
                    rows[k] = (rid, tuple(nv))
                break
        try:
            if tree.exists(iid):
                cur = list(tree.item(iid, "values"))
                if cur and len(cur) == len(cols):
                    cur[i] = text
                    tree.item(iid, values=cur)
        except Exception:
            pass

    def _open_castle_selected(self, ev=None):
        if not self._row_mouse_event(self.tbl_allcastles, ev):
            return
        sel = self.tbl_allcastles.selection()
        if sel:
            self._open_castle_by_id(sel[0])

    def _open_castle_by_id(self, cid):
        c = self._castle_by_id(cid)
        if c:
            self.navigate(PageState("castles", "castle", castle=c))

    # ---- 城池详情页 ----------------------------------------------------
    def _build_castle_page(self):
        page = self.pages["castle"]
        f = tk.Frame(page, bg=BG)
        f.pack(fill="both", expand=True)

        head = tk.Frame(f, bg=BG)
        head.pack(fill="x", padx=16, pady=(12, 4))
        self.lbl_castle_title = tk.Label(
            head, text="", bg=BG, fg=FG_GOLD,
            font=(GAME_FONT, 19, "bold"))
        self.lbl_castle_title.pack(side="left")
        self.lbl_castle_sub = tk.Label(
            head, text="", bg=BG, fg=FG_DIM,
            font=(UI_FONT, 11))
        self.lbl_castle_sub.pack(side="left", padx=(14, 0))

        wrap = tk.Frame(f, bg=BG)
        wrap.pack(fill="both", expand=True, padx=16, pady=(0, 12))
        self.tbl_castle_officers = SortableTree(
            wrap, LIST_COLS, LIST_HEADS, LIST_WIDTHS,
            LIST_ANCHORS, selectmode="browse")
        self._style(self.tbl_castle_officers)
        self._scrolled(wrap, self.tbl_castle_officers)
        for c in ("lead", "valor", "intel", "politics"):
            self.tbl_castle_officers.set_sort_key(c, _numkey)
        self.tbl_castle_officers.set_sort_key("service", _debut_sort_key)
        self.tbl_castle_officers.set_sort_key("growth", lambda v: v)
        self.tbl_castle_officers.bind("<Button-1>", self._combo_mark_click)
        self.tbl_castle_officers.bind("<Double-1>", self._castle_officer_open)
        self.tbl_castle_officers.bind("<Return>", self._castle_officer_open)

    def _castle_officer_open(self, ev=None):
        if not self._row_mouse_event(self.tbl_castle_officers, ev):
            return
        sel = self.tbl_castle_officers.selection()
        if not sel:
            return
        iid = sel[0]
        if not iid.startswith("o"):
            return
        addr = int(iid[1:])
        o = next((x for x in self.offs if x.get("addr") == addr), None)
        if o:
            self.show_officer(o)

    def _page_castle(self, state):
        c = state.castle
        if not c:
            return
        officers = [self._by_idx[i] for i in c.get("officers", [])
                    if i in self._by_idx]
        present_n = c.get("n_officers", len(officers))
        hidden_n = len(officers) - present_n
        count_text = f"已登场武将 {present_n} 人"
        if hidden_n:
            count_text += f"　·　未登场 {hidden_n} 人"
        role_text = ("☑ 前线" if c.get("frontline")
                     else "☑ 后方" if c.get("rear") else "☐ 未标")
        self.lbl_castle_title.config(text=f"{c['name']}　{c['kind']}")
        self.lbl_castle_sub.config(
            text=(f"{count_text}　·　人口 {c.get('population', 0)}"
                  f"　·　兵力 {self._castle_troops(c)}"
                  f"（最大领民兵 {c.get('max_levy', 0)} + 最大常备兵 "
                  f"{c.get('max_standing', 0)}）"
                  f"　·　{role_text}"))
        rows = []
        for o in officers:
            g = self.gt_by_id.get(o.get("growth", -1), {})
            idx = o.get("idx", -1)
            rows.append((f"o{o['addr']}", (
                o["name"], *self._stat_cells(o),
                g.get("name", f"#{o.get('growth')}"),
                self.tactic_of(o), self.debut_of(o),
                self._corps_label(o), self.castle_of(o), self.action_of(o),
                MARK_ON if idx in self.marked else MARK_OFF)))
        self.tbl_castle_officers.set_rows(rows)
        self.lbl_crumb.config(text=c["name"])
