# -*- coding: utf-8 -*-
"""部署页（真实城池数据；部署成员是本地计划）。

布局照配队页：
  最左「城池」：当前势力的全部城池，列 城池 / 人口 / 兵力（可点表头排序）；
              前线整行金色并永远置顶，后方整行冷色并永远置底（都不受排序影响）；
              三列宽度按实际最长城名/人口/兵力数字 + 排序筛选标题自动测量，左栏跟着收窄
  中间「已标记武将」：与配队页共用同一个全局标记集合，双击加入当前城池；
              底部「导入配队」把所选配队成员加入当前选中城池的部署成员
  右上「部署成员」：双击移除，选中按 Enter 看武将详情
  右下「部署专长总和」

每座城池有自己的部署成员列表（本地计划，不会修改游戏里的城池守军）。
前线/后方选择、部署成员保存在 nobu14viewer_userdata.json 的 frontline_castles /
rear_castles / deployments；「保存」写入磁盘，「重置」读回磁盘。
"""

import tkinter as tk
import tkinter.font as tkfont

from ..theme import *
from ..tree import SortableTree, AutoHeightTree
from ..clipboard import bind_table
from ..winutil import numkey as _numkey
from officermeta import debut_sort_key as _debut_sort_key


class DeployPages:
    """部署页（真实城池 + 本地部署计划）。"""

    def _build_deploy_page(self):
        page = self.pages["deploy"]
        f = tk.Frame(page, bg=BG)
        f.pack(fill="both", expand=True, padx=12, pady=10)

        # ===== 最左：当前势力城池列表（金色前线置顶 / 冷色后方置底，可排序） =====
        left = tk.Frame(f, bg=BG, width=240)
        left.pack(side="left", fill="y")
        left.pack_propagate(False)
        self._deploy_left_frame = left

        hd = tk.Frame(left, bg=BG)
        hd.pack(fill="x", pady=(0, 3))
        self.lbl_deploy_castles = tk.Label(
            hd, text="城池", bg=BG, fg=FG_GOLD,
            font=(UI_FONT, 12, "bold"))
        self.lbl_deploy_castles.pack(side="left", anchor="w")
        # 计数和标题同一行，字号小一些（不再单独占一行）
        self.lbl_deploy_counts = tk.Label(
            hd, text="前线 0 座 · 后方 0 座", bg=BG, fg=FG_DIM,
            font=(UI_FONT, 8))
        self.lbl_deploy_counts.pack(side="left", anchor="s",
                                     padx=(5, 0), pady=(0, 2))

        box = tk.Frame(left, bg=BORDER, padx=1, pady=1)
        box.pack(fill="both", expand=True)
        self.tbl_deploy_castles = SortableTree(
            box, ("name", "population", "troops"),
            {"name": "城池", "population": "人口", "troops": "兵力"},
            {"name": 166, "population": 60, "troops": 60},
            {"name": "w"}, selectmode="browse")
        self._style(self.tbl_deploy_castles)
        self.tbl_deploy_castles.tag_configure(
            "frontline", background=HEAD_BG, foreground=FG_GOLD)
        self.tbl_deploy_castles.tag_configure(
            "rearline", background=REAR_BG, foreground=REAR_FG)
        # 行内容按「前线组 / 未标组 / 后方组」固定分组：列排序之后再做
        # 稳定分组排序，所以点任何列（升/降）都仍是前线置顶、后方置底，
        # 组内保持列排序。
        self.tbl_deploy_castles.group_key_func = self._deploy_castle_group_key
        self.tbl_deploy_castles.row_tag_func = self._deploy_castle_row_tags
        self._deploy_castle_sb = self._scrolled(box, self.tbl_deploy_castles)
        self.tbl_deploy_castles.set_sort_key(
            "troops", lambda v: int(v) if str(v).isdigit() else 0)
        self.tbl_deploy_castles.set_sort_key(
            "population", lambda v: int(v) if str(v).isdigit() else 0)
        self.tbl_deploy_castles.bind("<<TreeviewSelect>>",
                                    self._deploy_on_castle_select)
        # 与配队左侧 Listbox 相同的选择手感：按住拖动经过行即切换，
        # 上下键逐行切换；右侧城池部署成员随之刷新。
        self.tbl_deploy_castles.bind("<B1-Motion>",
                                    self._deploy_castle_drag, add="+")
        self.tbl_deploy_castles.bind("<Button-1>",
                                    self._deploy_castle_click_focus, add="+")
        self.tbl_deploy_castles.bind("<Up>", self._deploy_castle_key)
        self.tbl_deploy_castles.bind("<Down>", self._deploy_castle_key)

        # ===== 中左：已标记武将 =====
        mid = tk.Frame(f, bg=BG, width=170)
        mid.pack(side="left", fill="y", padx=(8, 0))
        mid.pack_propagate(False)
        mbar = tk.Frame(mid, bg=BG)
        mbar.pack(fill="x", pady=(0, 2))
        tk.Label(mbar, text="已标记武将", bg=BG, fg=FG_GOLD,
                 font=(UI_FONT, 12, "bold")).pack(side="left")
        tk.Button(mbar, text="－", command=self._deploy_unmark_selected,
                  bg=BG3, fg=FG_DIM, relief="flat", bd=0,
                  font=(UI_FONT, 11, "bold"), width=3, cursor="hand2",
                  activebackground=SEL_BG,
                  activeforeground=FG_GOLD).pack(side="right")
        # 「导入配队」放面板最底部（侧底 pack，先占位）；列表填剩余空间
        footer = tk.Frame(mid, bg=BG)
        footer.pack(side="bottom", fill="x", pady=(3, 0))
        self.btn_deploy_import = tk.Button(
            footer, text="导入配队", command=self._deploy_import_dialog,
            bg=BG3, fg=FG_GOLD, relief="flat", bd=0,
            font=(UI_FONT, 9), padx=6, pady=2, cursor="hand2",
            activebackground=SEL_BG, activeforeground=FG_GOLD)
        self.btn_deploy_import.pack(fill="x")
        self._deploy_mark_frame = mid
        self._deploy_mark_mbar = mbar
        box2 = tk.Frame(mid, bg=BORDER, padx=1, pady=1)
        box2.pack(fill="both", expand=True)
        # 与主武将表同款的 SortableTree：单列「武将」也有表头，
        # 点表头排序、点右端/右键弹筛选。
        self.tbl_deploy_marks = SortableTree(
            box2, ("name",), {"name": "武将"}, {"name": 160},
            {"name": "w"}, selectmode="browse", height=12)
        self._style(self.tbl_deploy_marks)
        self.tbl_deploy_marks.row_tag_func = (
            lambda iid, _vals: ("inteam",)
            if iid in getattr(self, "_deploy_mark_in_deploy_iids", ())
            else ())
        self._scrolled(box2, self.tbl_deploy_marks)
        self.tbl_deploy_marks.bind("<Double-1>", self._deploy_marked_to_castle)
        bind_table(self.tbl_deploy_marks)

        # ===== 右侧：上（部署成员）下（专长汇总） =====
        right = tk.Frame(f, bg=BG)
        right.pack(side="left", fill="both", expand=True, padx=(8, 0))

        top = tk.Frame(right, bg=BG)
        top.pack(fill="x")
        th = tk.Frame(top, bg=BG)
        th.pack(fill="x", pady=(0, 3))
        self.lbl_deploy_name = tk.Label(
            th, text="部署成员", bg=BG, fg=FG_GOLD,
            font=(UI_FONT, 11, "bold"))
        self.lbl_deploy_name.pack(side="left")
        tk.Label(th, text="　双击左侧已标记武将加入；双击成员移除　·　"
                          "选中成员按 Enter 看详情",
                 bg=BG, fg=FG_DIM, font=(UI_FONT, 10)).pack(side="left")

        dropbox = tk.Frame(top, bg=BORDER, padx=1, pady=1)
        dropbox.pack(fill="x")
        self.tbl_deploy_members = AutoHeightTree(
            dropbox, ("name", "lead", "valor", "intel", "politics",
                      "growth", "tactic", "service", "corps", "castle",
                      "action"),
            {"name": "武将", "lead": "统率", "valor": "武勇",
             "intel": "智略", "politics": "政治",
             "growth": "成长类型", "tactic": "战法",
             "service": "登场", "corps": "势力", "castle": "所属城池",
             "action": "命令"},
            {"name": 120, "lead": 68, "valor": 68, "intel": 68,
             "politics": 68, "growth": 136, "tactic": 88,
             "service": 68, "corps": 104, "castle": 104,
             "action": 128},
            {"name": "w", "tactic": "center", "corps": "w",
             "castle": "w", "action": "w"}, selectmode="browse", max_rows=4)
        self._style(self.tbl_deploy_members)
        self.tbl_deploy_members.configure(height=4)
        self.tbl_deploy_members.pack(side="left", fill="x", expand=True)
        self.tbl_deploy_members.bind("<Double-1>", self._deploy_member_remove)
        self.tbl_deploy_members.bind("<Return>", self._deploy_member_detail)
        for c in ("lead", "valor", "intel", "politics"):
            self.tbl_deploy_members.set_sort_key(c, _numkey)
        self.tbl_deploy_members.set_sort_key("service", _debut_sort_key)

        bot = tk.Frame(right, bg=BG)
        bot.pack(fill="both", expand=True, pady=(8, 0))
        bh = tk.Frame(bot, bg=BG)
        bh.pack(fill="x", pady=(0, 3))
        self.lbl_deploy_skills = tk.Label(
            bh, text="部署专长总和", bg=BG, fg=FG_GOLD,
            font=(UI_FONT, 11, "bold"))
        self.lbl_deploy_skills.pack(side="left")
        tk.Label(bh, text="　（人数 = 当前城池部署中有该专长的武将数）",
                 bg=BG, fg=FG_DIM, font=(UI_FONT, 10)).pack(side="left")

        box3 = tk.Frame(bot, bg=BORDER, padx=1, pady=1)
        box3.pack(fill="both", expand=True)
        self.tbl_deploy_skills = AutoHeightTree(
            box3, ("name", "n", "desc"),
            {"name": "专长", "n": "人数", "desc": "说明"},
            {"name": 180, "n": 70, "desc": 700},
            {"name": "w", "desc": "w"}, selectmode="browse")
        self._style(self.tbl_deploy_skills)
        self.tbl_deploy_skills.pack(side="left", fill="both", expand=True)
        self.tbl_deploy_skills.set_sort_key(
            "n", lambda v: int(v) if str(v).isdigit() else 0)

        foot = tk.Frame(bot, bg=BG)
        foot.pack(fill="x", pady=(6, 0))
        self.lbl_deploy_demo = tk.Label(
            foot, text="部署计划 · 只改本地存档，不改游戏", bg=BG, fg=FG_DIM,
            font=(UI_FONT, 9))
        self.lbl_deploy_demo.pack(side="left")
        tk.Button(foot, text="重置", command=self._deploy_reset, bg=BG3,
                  fg=FG, relief="flat", bd=0, font=(UI_FONT, 11),
                  padx=16, pady=4, cursor="hand2",
                  activebackground=SEL_BG,
                  activeforeground=FG_GOLD).pack(side="right")
        tk.Button(foot, text="保存", command=self._deploy_save, bg=SEL_BG,
                  fg=FG_GOLD, relief="flat", bd=0,
                  font=(UI_FONT, 11, "bold"), padx=16, pady=4,
                  cursor="hand2", activebackground=SEL_BG,
                  activeforeground=FG_GOLD).pack(side="right", padx=(0, 6))

    # ---- 状态辅助 ------------------------------------------------------
    def _deploy_active_castle(self):
        cid = getattr(self, "_deploy_active", None)
        return self._castle_by_id(cid) if cid else None

    def _deploy_castle_role(self, iid):
        return self._castle_role(self._castle_by_id(iid))

    def _deploy_castle_group_key(self, iid, _vals=None):
        """前线 / 未标 / 后方 三组：0 前线（置顶），1 未标，2 后方（置底）。"""
        role = self._deploy_castle_role(iid)
        if role == "frontline":
            return 0
        if role == "rear":
            return 2
        return 1

    def _deploy_castle_row_tags(self, iid, _vals):
        role = self._deploy_castle_role(iid)
        if role == "frontline":
            return ("frontline",)
        if role == "rear":
            return ("rearline",)
        return ()

    def _deploy_fit_castle_columns(self, castles):
        """按实际城名/人口/兵力数据 + 表头，自动定三列与左栏的宽度。"""
        try:
            body = tkfont.Font(family=GAME_FONT, size=12)
            head = tkfont.Font(family=UI_FONT, size=10, weight="bold")
            title = tkfont.Font(family=UI_FONT, size=12, weight="bold")
            small = tkfont.Font(family=UI_FONT, size=8)
        except Exception:
            return
        name_px = max([body.measure(c["name"]) for c in castles] or [0])
        pop_px = max([body.measure(str(c.get("population", 0)))
                      for c in castles] or [0])
        troop_px = max([body.measure(str(self._castle_troops(c)))
                        for c in castles] or [0])
        # 表头被点击后 SortableTree 会追加 " ▼2 ▽" / "●" 等后缀。
        head_w = max(head.measure("城池 ▼2 ▽●"),
                     head.measure("人口 ▼2 ▽●"),
                     head.measure("兵力 ▼2 ▽●"))
        name_w = max(96, name_px + 16, head_w + 16)
        pop_w = max(60, pop_px + 16, head_w + 16)
        troop_w = max(60, troop_px + 16, head_w + 16)
        self.tbl_deploy_castles.column("name", width=name_w)
        self.tbl_deploy_castles.column("population", width=pop_w)
        self.tbl_deploy_castles.column("troops", width=troop_w)
        title_w = title.measure(self.lbl_deploy_castles.cget("text"))
        count_w = small.measure(self.lbl_deploy_counts.cget("text"))
        # 滚动条现在悬浮覆盖，不占布局宽度
        # 标题和计数同一行：宽度按「标题 + 间距 5 + 计数 + 左右余量」算，
        # 而不是原来分开两行时的 max(标题, 计数)。
        self._deploy_left_frame.configure(
            width=max(name_w + pop_w + troop_w + 4,
                      title_w + 5 + count_w + 16))

    def _deploy_values(self, o):
        g = self.gt_by_id.get(o.get("growth"), {})
        return (o["name"], *self._stat_cells(o),
                g.get("name", f"#{o.get('growth')}"), self.tactic_of(o),
                self.debut_of(o), self._corps_label(o), self.castle_of(o),
                self.action_of(o))

    # ---- 刷新：城池 ----------------------------------------------------
    def _deploy_refresh_castles(self):
        """当前势力全部城池（前线置顶、后方置底）+ 右侧选中城池成员。"""
        castles = list(self._castle_list_for_scope())
        front_n = sum(1 for c in castles if c.get("frontline"))
        rear_n = sum(1 for c in castles if c.get("rear"))
        rows = [(c["id"], (c["name"], c.get("population", 0),
                           self._castle_troops(c)))
                for c in castles]
        self.tbl_deploy_castles.set_rows(rows)
        # 排序/筛选后的可见行；当前选中被隐藏时落到第一行
        visible = list(self.tbl_deploy_castles.get_children())
        if getattr(self, "_deploy_active", None) not in visible:
            self._deploy_active = visible[0] if visible else None
        self.lbl_deploy_castles.config(text=f"城池 {len(castles)} 座")
        self.lbl_deploy_counts.config(
            text=f"前线 {front_n} 座 · 后方 {rear_n} 座")
        self._deploy_fit_castle_columns(castles)
        if self._deploy_active:
            try:
                self.tbl_deploy_castles.selection_set(self._deploy_active)
                self.tbl_deploy_castles.focus(self._deploy_active)
            except Exception:
                pass
        self._deploy_refresh_members()

    def _deploy_on_castle_select(self, ev=None):
        sel = self.tbl_deploy_castles.selection()
        if not sel:
            return
        cid = sel[0]
        if cid == getattr(self, "_deploy_active", None):
            return
        self._deploy_active = cid
        self._deploy_refresh_members()

    def _deploy_castle_click_focus(self, ev):
        """点中城池数据行后把键盘焦点交给列表，上下键才能直接生效。"""
        try:
            if self.tbl_deploy_castles.identify_region(ev.x, ev.y) == "cell":
                self.tbl_deploy_castles.focus_set()
        except Exception:
            pass

    def _deploy_castle_select_iid(self, iid, see=False):
        """选中一座城并立即刷新右侧数据（拖选和上下键共用）。"""
        if not iid:
            return
        tree = self.tbl_deploy_castles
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
        # <<TreeviewSelect>> 是异步的；直接调用使拖过每一行时右侧都实时跟上。
        # 之后虚拟事件到达时 active 已相同，会自动跳过，不会刷新两次。
        self._deploy_on_castle_select()

    def _deploy_castle_drag(self, ev):
        """按住左键拖过城池行时，当前选中随经过的行变化。"""
        tree = self.tbl_deploy_castles
        if getattr(tree, "_resizing", None):
            return
        try:
            if tree.identify_region(ev.x, ev.y) != "cell":
                return
            iid = tree.identify_row(ev.y)
        except Exception:
            return
        if iid:
            self._deploy_castle_select_iid(iid)

    def _deploy_castle_key(self, ev):
        """城池列表 ↑/↓：逐行切换选中并刷新右侧（与配队列表一致）。"""
        if getattr(ev, "keysym", "") not in ("Up", "Down"):
            return None
        tree = self.tbl_deploy_castles
        kids = tuple(tree.get_children())
        if not kids:
            return "break"
        sel = tree.selection()
        cur = sel[0] if sel else getattr(self, "_deploy_active", None)
        if cur in kids:
            i = kids.index(cur)
            i = max(0, min(len(kids) - 1,
                           i + (1 if ev.keysym == "Down" else -1)))
        else:
            i = 0 if ev.keysym == "Down" else len(kids) - 1
        self._deploy_castle_select_iid(kids[i], see=True)
        return "break"

    # ---- 刷新：成员 + 专长 ---------------------------------------------
    def _deploy_refresh_members(self):
        c = self._deploy_active_castle()
        if c is None:
            self.tbl_deploy_members.set_rows([])
            self.tbl_deploy_skills.set_rows([])
            self.lbl_deploy_name.config(
                text="部署成员　（请在左侧选择城池）")
            self.lbl_deploy_skills.config(text="部署专长总和")
            return
        members = c.setdefault("deploy", [])
        valid = [i for i in members if i in self._by_idx]
        rows = [(f"d{i}", self._deploy_values(self._by_idx[i]))
                for i in valid]
        self.tbl_deploy_members.set_rows(rows)
        star = "　·　* 未保存" if getattr(self, "_deploy_dirty", False) else ""
        self.lbl_deploy_name.config(
            text=f"部署成员　{c['name']}（{len(valid)} 人）{star}")
        self._deploy_refresh_skills(valid)
        self._deploy_refresh_marks()

    def _deploy_refresh_skills(self, member_idxs):
        counts = {}
        for idx in member_idxs:
            o = self._by_idx.get(idx)
            if not o:
                continue
            g = self.gt_by_id.get(o.get("growth"))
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
        self.tbl_deploy_skills.set_rows(rows)
        self.lbl_deploy_skills.config(
            text=f"部署专长总和（{len(rows)} 种）")

    # ---- 增删成员与详情 ------------------------------------------------
    def _deploy_import_dialog(self):
        """部署页的「导入配队」：目标 = 当前选中的城池部署成员。"""
        c = self._deploy_active_castle()
        if c is None:
            self.lbl_status.config(text="请先在左侧列表中选择一座城池")
            return
        self._open_team_import_dialog(
            on_import=self._import_team_into_deploy,
            hint=("选一个配队，把成员加入「%s」的部署名单"
                  "（不清空现有成员）" % c["name"]),
            hide_deployed=True)

    def _import_team_into_deploy(self, team_index):
        """把第 team_index 个配队成员合并进当前城池的部署成员。"""
        c = self._deploy_active_castle()
        if c is None:
            self.lbl_status.config(text="请先在左侧列表中选择一座城池")
            return 0
        teams = list(getattr(self, "teams", None) or [])
        if not (0 <= team_index < len(teams)):
            return 0
        t = teams[team_index]
        members = [x for x in (t.get("members") or []) if x in self._by_idx]
        dep = c.setdefault("deploy", [])
        new = []
        for x in members:
            if x not in dep and x not in new:
                new.append(x)
        if new:
            dep.extend(new)
            self._deploy_dirty = True
        self._deploy_refresh_members()
        nm = str(t.get("name") or ("配队 %d" % (team_index + 1)))
        self.lbl_status.config(
            text="已从「%s」导入「%s」：新增 %d 名部署成员（配队共 %d 人）"
                 % (nm, c["name"], len(new), len(members)))
        return len(new)

    def _deploy_add_member(self, idx):
        c = self._deploy_active_castle()
        if c is None:
            self.lbl_status.config(text="请先在左侧列表中选择一座城池")
            return
        if not self._by_idx.get(idx):
            return
        members = c.setdefault("deploy", [])
        if idx not in members:
            members.append(idx)
            self._deploy_dirty = True
            self._deploy_refresh_members()
        # 新增后滚到该武将并选中（已在该城池部署里时也直接定位过去）
        self._jump_to_tree_row(self.tbl_deploy_members, f"d{idx}")

    def _deploy_remove_member(self, idx):
        c = self._deploy_active_castle()
        if c is None:
            return
        members = c.setdefault("deploy", [])
        if idx in members:
            members.remove(idx)
            self._deploy_dirty = True
            self._deploy_refresh_members()

    def _deploy_member_remove(self, ev=None):
        if not self._row_mouse_event(self.tbl_deploy_members, ev):
            return
        sel = self.tbl_deploy_members.selection()
        if not sel:
            return
        key = sel[0]
        if key.startswith("d"):
            self._deploy_remove_member(int(key[1:]))

    def _deploy_member_detail(self, ev=None):
        sel = self.tbl_deploy_members.selection()
        if not sel:
            return
        key = sel[0]
        if not key.startswith("d"):
            return
        o = self._by_idx.get(int(key[1:]))
        if o:
            self.show_officer(o)

    # ---- 已标记武将面板 ------------------------------------------------
    def _deploy_marked_to_castle(self, ev=None):
        if ev is not None and self.tbl_deploy_marks.identify_region(
                ev.x, ev.y) != "cell":
            return
        sel = self.tbl_deploy_marks.selection()
        if not sel:
            return
        self._deploy_add_member(int(sel[0][1:]))

    def _deploy_in_deploy(self):
        """已出现在任意城池部署计划中的武将 idx 集合。"""
        out = set()
        for members in getattr(self, "deployments", {}).values():
            out.update(members or [])
        return out

    def _deploy_refresh_marks(self):
        tree = getattr(self, "tbl_deploy_marks", None)
        if tree is None:
            return
        try:
            top = tree.yview()[0]
        except Exception:
            top = None
        in_deploy = self._deploy_in_deploy()
        # 已部署者仍排到末尾，但双击加入后保留原来滚动位置，不跟着
        # 跳到重排后的那一行；是否已部署由灰色 + 删除线标识。
        order = ([i for i in sorted(self.marked) if i not in in_deploy] +
                 [i for i in sorted(self.marked) if i in in_deploy])
        if not getattr(self, "_font_strike", None):
            try:
                import tkinter.font as tkfont
                f = tkfont.nametofont("TkDefaultFont").copy()
                f.configure(overstrike=1)
                self._font_strike = f
            except Exception:
                self._font_strike = None
        try:
            tree.tag_configure("inteam", foreground=FG_DIM)
            if self._font_strike:
                tree.tag_configure("inteam", font=self._font_strike,
                                   foreground=FG_DIM)
        except Exception:
            pass
        self._deploy_mark_in_deploy_iids = {f"m{i}" for i in in_deploy}
        rows = []
        for idx in order:
            o = self._by_idx.get(idx)
            if not o:
                continue
            rows.append((f"m{idx}", (o["name"],)))
        tree.set_rows(rows)

        # 行数超过可视高度时固定 12 行；滚动条为悬浮细条（_scrolled 安装）
        try:
            n = len(tree.get_children())
            tree.configure(height=max(1, min(n, 12)))
        except Exception:
            pass
        self._fit_marked_panel(
            self._deploy_mark_frame, self._deploy_mark_mbar,
            tree, [v[0] for _i, v in rows])
        if top is not None:
            try:
                tree.yview_moveto(top)
            except Exception:
                pass

    def _deploy_unmark_selected(self):
        """「－」按钮：剔除标记（与配队页同一个已标记集合）。"""
        tree = self.tbl_deploy_marks
        sel = list(tree.selection())
        if not sel:
            self.lbl_status.config(
                text="请先在「已标记武将」里选中要剔除的武将")
            return
        kids = list(tree.get_children())
        first_pos = kids.index(sel[0]) if sel[0] in kids else 0
        for iid in sel:
            idx = int(iid[1:])
            self.marked.discard(idx)
            o = self._by_idx.get(idx)
            if o:
                try:
                    row = str(o["addr"])
                    vals = list(self.tbl_list.item(row, "values"))
                    if vals:
                        vals[-1] = MARK_OFF
                        self.tbl_list.item(row, values=vals)
                except Exception:
                    pass
        self._persist_marks()
        self._deploy_refresh_marks()
        try:
            self._refresh_marked_panel()
        except Exception:
            pass
        rest = list(tree.get_children())
        if rest:
            nxt = min(first_pos, len(rest) - 1)
            tree.selection_set(rest[nxt])
            tree.focus(rest[nxt])
            tree.see(rest[nxt])
        self.lbl_status.config(text="已剔除 %d 个标记" % len(sel))

    # ---- 保存/重置（nobu14viewer_userdata.json） --------------------------------
    def _deploy_save(self):
        self._persist_castle_plan()
        self._deploy_dirty = False
        self._deploy_refresh_members()
        self.lbl_status.config(text="部署已保存到 nobu14viewer_userdata.json")

    def _deploy_reset(self):
        d = self._file_data()
        self._load_castle_plan(d)
        self._apply_castle_plan()
        self._deploy_dirty = False
        self._deploy_refresh_castles()
        self._fill_all_castles()
        self.lbl_status.config(text="已重置为上次保存的部署")

    def _deploy_refresh_all(self):
        self._deploy_refresh_castles()
        self._deploy_refresh_marks()
