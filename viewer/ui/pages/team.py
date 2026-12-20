# -*- coding: utf-8 -*-
"""配队页。"""

import tkinter as tk
from tkinter import ttk, messagebox

from ..theme import *
from ..tree import SortableTree, AutoHeightTree
from ..clipboard import bind_table
from ..columns import MARK_ON, MARK_OFF
from ..winutil import numkey as _numkey
from officermeta import field as meta_field
from officermeta import debut_sort_key as _debut_sort_key
import userdata as ud
import os


class TeamPages:
    """配队页。"""

    def _build_team_page(self):
        page = self.pages["team"]
        f = tk.Frame(page, bg=BG)
        f.pack(fill="both", expand=True, padx=12, pady=10)

        # ===== 最左：配队列表（表头：配队 / 已部署，上方 + / -）=====
        left = tk.Frame(f, bg=BG, width=170)
        left.pack(side="left", fill="y")
        left.pack_propagate(False)

        bar = tk.Frame(left, bg=BG)
        bar.pack(fill="x", pady=(0, 3))
        tk.Button(bar, text="＋", command=self._team_add, bg=BG3, fg=FG_GOLD,
                  relief="flat", bd=0, font=(UI_FONT, 11, "bold"), width=2,
                  padx=0, cursor="hand2", activebackground=SEL_BG,
                  activeforeground=FG_GOLD).pack(side="right", padx=(1, 0))
        tk.Button(bar, text="－", command=self._team_del, bg=BG3, fg=FG_DIM,
                  relief="flat", bd=0, font=(UI_FONT, 11, "bold"), width=2,
                  padx=0, cursor="hand2", activebackground=SEL_BG,
                  activeforeground=FG_GOLD).pack(side="right")
        tk.Label(bar, text="配队", bg=BG, fg=FG_GOLD,
                 font=(UI_FONT, 12, "bold")).pack(side="left")

        box = tk.Frame(left, bg=BORDER, padx=1, pady=1)
        box.pack(fill="both", expand=True)
        self.lb_teams = ttk.Treeview(
            box, columns=("name", "deployed"), show="headings",
            selectmode="browse", height=20)
        self.lb_teams.heading("name", text="配队", anchor="w")
        self.lb_teams.heading("deployed", text="已部署", anchor="center")
        self.lb_teams.column("name", width=98, minwidth=50,
                              anchor="w", stretch=True)
        self.lb_teams.column("deployed", width=64, minwidth=56,
                              anchor="center", stretch=False)
        self._style(self.lb_teams)
        self._scrolled(box, self.lb_teams)
        self.lb_teams.bind("<<TreeviewSelect>>", self._on_team_select)
        self.lb_teams.bind("<Double-1>", self._team_rename)
        # 已部署 checkbox 列：点一下就切换，不触发选中/改名。
        self.lb_teams.bind("<Button-1>", self._team_deployed_click, add="+")
        # 配队列表仍保留原 Listbox 的手感：点击拖选、上下键切换。
        self.lb_teams.bind("<Button-1>", self._team_list_click_focus, add="+")
        self.lb_teams.bind("<B1-Motion>", self._team_list_drag, add="+")
        self.lb_teams.bind("<Up>", self._team_list_key)
        self.lb_teams.bind("<Down>", self._team_list_key)
        bind_table(self.lb_teams)          # Ctrl+C 复制配队行

        # 列表下方：调整配队顺序
        order = tk.Frame(left, bg=BG)
        order.pack(fill="x", pady=(4, 0))
        for txt, delta, tip in (("↑", -1, "上移"), ("↓", 1, "下移")):
            tk.Button(order, text=txt, command=lambda d=delta: self._team_move(d),
                      bg=BG3, fg=FG, relief="flat", bd=0,
                      font=(UI_FONT, 11, "bold"), width=3, padx=0,
                      cursor="hand2", activebackground=SEL_BG,
                      activeforeground=FG_GOLD).pack(side="left", padx=(0, 4))

        # ===== 中左：已标记武将（实现在 marks.py）=====
        self._build_marks_panel(f)

        # ===== 右侧：上（成员区）下（专长汇总）=====
        right = tk.Frame(f, bg=BG)
        right.pack(side="left", fill="both", expand=True, padx=(8, 0))

        # 上：成员区（固定约 4 行高）
        top = tk.Frame(right, bg=BG)
        top.pack(fill="x")
        hd = tk.Frame(top, bg=BG)
        hd.pack(fill="x", pady=(0, 3))
        self.lbl_team_name = tk.Label(
            hd, text="配队成员", bg=BG, fg=FG_GOLD,
            font=(UI_FONT, 11, "bold"))
        self.lbl_team_name.pack(side="left")
        tk.Label(hd, text="　双击左侧已标记武将加入；双击成员移除　·　选中成员按 Enter 看详情",
                 bg=BG, fg=FG_DIM, font=(UI_FONT, 10)).pack(side="left")

        dropbox = tk.Frame(top, bg=BORDER, padx=1, pady=1)
        dropbox.pack(fill="x")
        self.tbl_team_members = AutoHeightTree(
            dropbox, ("name", "lead", "valor", "intel", "politics",
                      "growth", "tactic", "service", "corps", "castle",
                      "action"),
            {"name": "武将", "lead": "统率", "valor": "武勇",
             "intel": "智略", "politics": "政治",
             "growth": "成长类型", "tactic": "战法",
             "service": "登场", "corps": "势力", "castle": "所属城池",
             "action": "命令"},
            {"name": 120, "lead": 68, "valor": 68, "intel": 68, "politics": 68,
             "growth": 136, "tactic": 88, "service": 68, "corps": 104,
             "castle": 104, "action": 128},
            {"name": "w", "tactic": "center", "corps": "w", "castle": "w",
             "action": "w"},
            selectmode="browse", max_rows=4)
        self._style(self.tbl_team_members)
        self.tbl_team_members.configure(height=4)
        self.tbl_team_members.pack(side="left", fill="x", expand=True)
        self.tbl_team_members.bind("<Double-1>", self._member_remove)
        self.tbl_team_members.bind("<Return>", self._member_detail)
        for c in ("lead", "valor", "intel", "politics"):
            self.tbl_team_members.set_sort_key(c, _numkey)
        self.tbl_team_members.set_sort_key("service", _debut_sort_key)

        # 下：专长汇总（占满剩余高度）
        bot = tk.Frame(right, bg=BG)
        bot.pack(fill="both", expand=True, pady=(8, 0))
        hd2 = tk.Frame(bot, bg=BG)
        hd2.pack(fill="x", pady=(0, 3))
        self.lbl_team_skills = tk.Label(
            hd2, text="配队专长总和", bg=BG, fg=FG_GOLD,
            font=(UI_FONT, 11, "bold"))
        self.lbl_team_skills.pack(side="left")
        tk.Label(hd2, text="　（人数 = 配队中有该专长的武将数）",
                 bg=BG, fg=FG_DIM, font=(UI_FONT, 10)).pack(side="left")

        box3 = tk.Frame(bot, bg=BORDER, padx=1, pady=1)
        box3.pack(fill="both", expand=True)
        self.tbl_team_skills = AutoHeightTree(
            box3, ("name", "n", "desc"),
            {"name": "专长", "n": "人数", "desc": "说明"},
            {"name": 180, "n": 70, "desc": 700},
            {"name": "w", "desc": "w"}, selectmode="browse")
        self._style(self.tbl_team_skills)
        self.tbl_team_skills.pack(side="left", fill="both", expand=True)
        self.tbl_team_skills.set_sort_key(
            "n", lambda v: int(v) if str(v).isdigit() else 0)

        # 右下：保存 / 重置
        foot = tk.Frame(bot, bg=BG)
        foot.pack(fill="x", pady=(6, 0))
        tk.Button(foot, text="重置", command=self._team_reset, bg=BG3,
                  fg=FG, relief="flat", bd=0, font=(UI_FONT, 11),
                  padx=16, pady=4, cursor="hand2",
                  activebackground=SEL_BG,
                  activeforeground=FG_GOLD).pack(side="right")
        tk.Button(foot, text="保存", command=self._team_save, bg=SEL_BG,
                  fg=FG_GOLD, relief="flat", bd=0,
                  font=(UI_FONT, 11, "bold"), padx=16, pady=4,
                  cursor="hand2", activebackground=SEL_BG,
                  activeforeground=FG_GOLD).pack(side="right", padx=(0, 6))

    def _team_current(self):
        if not self.teams:
            self.teams = [{"name": "配队 1", "members": []}]
        self.active_team = max(0, min(self.active_team, len(self.teams) - 1))
        return self.teams[self.active_team]

    def _team_refresh_list(self, see=False):
        tree = self.lb_teams
        try:
            top = tree.yview()[0]
        except Exception:
            top = None
        tree.delete(*tree.get_children())
        for i, t in enumerate(self.teams):
            tree.insert("", "end", iid=str(i), values=(
                t.get("name", ""),
                MARK_ON if t.get("deployed") else MARK_OFF))
        if self.teams:
            iid = str(self.active_team)
            try:
                tree.selection_set(iid)
                tree.focus(iid)
                if see:
                    tree.see(iid)
                elif top is not None:
                    tree.yview_moveto(top)
            except Exception:
                pass

    def _team_add(self):
        self.teams.append({"name": f"配队 {len(self.teams) + 1}",
                           "members": [], "deployed": False})
        self.active_team = len(self.teams) - 1
        self._team_dirty = True
        self._team_refresh_list(see=True)
        self._team_refresh_members()

    def _team_del(self):
        if len(self.teams) <= 1:
            return
        self.teams.pop(self.active_team)
        self.active_team = max(0, self.active_team - 1)
        self._team_dirty = True
        self._team_refresh_list(see=True)
        self._team_refresh_members()

    def _team_move(self, delta):
        """把当前配队上移/下移（只改顺序，保存后写回文件）。"""
        if len(self.teams) <= 1:
            return
        i = self.active_team
        j = i + delta
        if not (0 <= j < len(self.teams)):
            return
        self.teams[i], self.teams[j] = self.teams[j], self.teams[i]
        self.active_team = j
        self._team_dirty = True
        self._team_refresh_list(see=True)
        self._team_refresh_members()
        self.lbl_status.config(
            text="配队顺序已调整（点「保存」写入文件）")

    def _on_team_select(self, ev=None):
        sel = self.lb_teams.selection()
        if not sel:
            return
        try:
            i = int(sel[0])
        except Exception:
            return
        if not (0 <= i < len(self.teams)) or i == self.active_team:
            return
        self.active_team = i
        self._team_refresh_members()

    def _team_list_click_focus(self, ev):
        try:
            if self.lb_teams.identify_region(ev.x, ev.y) == "cell":
                self.lb_teams.focus_set()
        except Exception:
            pass

    def _team_list_select_iid(self, iid, see=False):
        """选中配队 → 同步 active_team 并刷新右侧成员。拖选/上下键共用。"""
        if not iid:
            return
        tree = self.lb_teams
        try:
            if not tree.exists(iid):
                return
            if tree.selection() != (iid,):
                tree.selection_set(iid)
            tree.focus(iid)
            tree.focus_set()
            if see:
                tree.see(iid)
        except Exception:
            return
        self._on_team_select()

    def _team_list_drag(self, ev):
        """按住左键拖过配队行时，当前选中随经过的行变化。"""
        try:
            if self.lb_teams.identify_region(ev.x, ev.y) != "cell":
                return
            iid = self.lb_teams.identify_row(ev.y)
        except Exception:
            return
        if iid:
            self._team_list_select_iid(iid)

    def _team_list_key(self, ev):
        """配队列表 ↑/↓：逐行切换选中并刷新右侧。"""
        if getattr(ev, "keysym", "") not in ("Up", "Down"):
            return None
        tree = self.lb_teams
        kids = tuple(tree.get_children())
        if not kids:
            return "break"
        sel = tree.selection()
        cur = sel[0] if sel else str(getattr(self, "active_team", ""))
        if cur in kids:
            i = kids.index(cur)
            i = max(0, min(len(kids) - 1,
                           i + (1 if ev.keysym == "Down" else -1)))
        else:
            i = 0 if ev.keysym == "Down" else len(kids) - 1
        self._team_list_select_iid(kids[i], see=True)
        return "break"

    def _team_deployed_click(self, ev):
        """点「已部署」列切换 ☐/☑（不改变当前选中的配队）。"""
        tree = self.lb_teams
        try:
            if tree.identify_region(ev.x, ev.y) != "cell":
                return None
            col = tree.identify_column(ev.x)
            ci = int(col.replace("#", "")) - 1
            cols = tree["columns"]
            if not (0 <= ci < len(cols)) or cols[ci] != "deployed":
                return None
            i = int(tree.identify_row(ev.y))
        except Exception:
            return None
        if 0 <= i < len(self.teams):
            self.teams[i]["deployed"] = not bool(
                self.teams[i].get("deployed"))
            self._team_dirty = True
            self._team_refresh_list()
            self._team_refresh_members()
        return "break"

    def _team_refresh_members(self):
        t = self._team_current()
        rows = []
        for idx in t["members"]:
            o = self._by_idx.get(idx)
            if not o:
                continue
            g = self.gt_by_id.get(o["growth"], {})
            rows.append((f"t{idx}", (
                o["name"], *self._stat_cells(o),
                g.get("name", ""),
                self.tactic_of(o),
                self.debut_of(o),
                self._corps_label(o),
                self.castle_of(o),
                self.action_of(o))))
        self.tbl_team_members.set_rows(rows)
        star = "　·　* 未保存" if getattr(self, "_team_dirty", False) else ""
        self.lbl_team_name.config(
            text=f"配队成员　{t['name']}（{len(t['members'])} 人）{star}")
        self._team_refresh_skills()
        # 已标记列表照常按「已入队」重排，但刷新保留滚动位置不跳走
        self._refresh_marked_panel()

    def _team_refresh_skills(self):
        """统计配队成员的专长并集，并记录每个专长有几人拥有。"""
        t = self._team_current()
        counts = {}
        for idx in t["members"]:
            o = self._by_idx.get(idx)
            if not o:
                continue
            g = self.gt_by_id.get(o["growth"])
            if not g:
                continue
            seen = set()
            for e in g["skills"]:
                sid = e["skill"]
                if sid in seen:
                    continue
                seen.add(sid)
                counts[sid] = counts.get(sid, 0) + 1
        rows = []
        for sid, n in counts.items():
            s = self.sk_by_id.get(sid, {})
            rows.append((f"s{sid}", (s.get("name", f"#{sid}"), n,
                                     self.skill_full_text(sid))))
        self.tbl_team_skills.set_rows(rows)
        self.lbl_team_skills.config(
            text=f"配队专长总和（{len(rows)} 种）")

    def _team_rename(self, ev=None):
        """双击配队名称列 -> 改名（双击「已部署」列不算）。"""
        if not self.teams:
            return
        if ev is not None:
            tree = self.lb_teams
            try:
                if tree.identify_region(ev.x, ev.y) != "cell":
                    return
                ci = int(tree.identify_column(ev.x).replace("#", "")) - 1
                cols = tree["columns"]
                # 复选框列由 _team_deployed_click 处理，不能弹改名框。
                if not (0 <= ci < len(cols)) or cols[ci] == "deployed":
                    return
                iid = tree.identify_row(ev.y)
                if not iid:
                    return
                i = int(iid)
            except Exception:
                return
        else:
            i = self.active_team
        if not (0 <= i < len(self.teams)):
            return
        self.active_team = i
        self._team_refresh_list()
        self._team_refresh_members()

        top = self.winfo_toplevel()
        dlg = tk.Toplevel(top)
        dlg.title("修改配队名称")
        dlg.configure(bg=BG2)
        dlg.resizable(False, False)
        dlg.transient(top)

        tk.Label(dlg, text="配队名称", bg=BG2, fg=FG_GOLD,
                 font=(UI_FONT, 11, "bold")).pack(anchor="w",
                                                  padx=16, pady=(14, 6))
        var = tk.StringVar(value=self.teams[i]["name"])
        ent = tk.Entry(dlg, textvariable=var, bg=BG3, fg=FG, bd=0,
                       insertbackground=FG, font=(UI_FONT, 12), width=24)
        ent.pack(padx=16, ipady=4)
        ent.focus_set()
        ent.select_range(0, "end")

        def ok(_e=None):
            name = var.get().strip()
            if name:
                self.teams[i]["name"] = name
            self._team_dirty = True
            self._team_refresh_list()
            self._team_refresh_members()
            dlg.destroy()

        def cancel(_e=None):
            dlg.destroy()

        row = tk.Frame(dlg, bg=BG2)
        row.pack(fill="x", padx=16, pady=12)
        tk.Button(row, text="取消", command=cancel, bg=BG3, fg=FG,
                  relief="flat", bd=0, font=(UI_FONT, 11), padx=14, pady=3,
                  cursor="hand2").pack(side="right")
        tk.Button(row, text="确定", command=ok, bg=SEL_BG, fg=FG_GOLD,
                  relief="flat", bd=0, font=(UI_FONT, 11, "bold"),
                  padx=14, pady=3, cursor="hand2").pack(side="right",
                                                       padx=(0, 6))
        ent.bind("<Return>", ok)
        ent.bind("<Escape>", cancel)
        dlg.update_idletasks()
        x = top.winfo_rootx() + (top.winfo_width() - dlg.winfo_width()) // 2
        y2 = top.winfo_rooty() + (top.winfo_height() - dlg.winfo_height()) // 3
        dlg.geometry(f"+{max(0, x)}+{max(0, y2)}")
        try:
            dlg.grab_set()
        except Exception:
            pass

    def _team_add_member(self, idx):
        t = self._team_current()
        if not self._by_idx.get(idx):
            return
        if idx not in t["members"]:
            t["members"].append(idx)
            self._team_dirty = True
            self._team_refresh_members()
        # 新增后滚到该武将并选中（已在该配队里时也直接定位过去）
        self._jump_to_tree_row(self.tbl_team_members, f"t{idx}")

    def _team_remove_member(self, idx):
        t = self._team_current()
        if idx in t["members"]:
            t["members"].remove(idx)
            self._team_dirty = True
            self._team_refresh_members()

    def _member_remove(self, ev=None):
        """双击配队成员 -> 移除。"""
        if not self._row_mouse_event(self.tbl_team_members, ev):
            return
        sel = self.tbl_team_members.selection()
        if not sel:
            return
        self._team_remove_member(int(sel[0][1:]))

    def _member_detail(self, ev=None):
        """选中配队成员按 Enter -> 进入该武将详情。"""
        sel = self.tbl_team_members.selection()
        if not sel:
            return
        key = sel[0]
        if not key.startswith("t"):
            return
        o = self._by_idx.get(int(key[1:]))
        if o:
            self.show_officer(o)

    def _team_save(self):
        self._persist_userdata()
        self._team_refresh_members()
        self.lbl_status.config(text="配队已保存到 "
                                    f"{os.path.basename(ud.data_path())}")

    def _team_reset(self):
        """放弃未保存修改，从文件重新读回。"""
        d = ud.load()
        self.marked = set(d.get("marked", []))
        self.teams = d.get("teams") or [{"name": "配队 1", "members": [],
                                         "deployed": False}]
        self.active_team = min(d.get("active_team", 0), len(self.teams) - 1)
        self.user_data = d
        self._team_dirty = False
        self._team_refresh_list(see=True)
        self._team_refresh_members()
        self._refresh_marked_panel()
        self._fill_list()
        self.lbl_status.config(text="已重置为文件内容")

