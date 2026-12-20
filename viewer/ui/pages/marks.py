# -*- coding: utf-8 -*-
"""「已标记武将」面板（配队页左侧）。

从 team.py 拆出来：只负责标记列表的展示、剔除、双击加入队伍。
"""

import tkinter as tk
import tkinter.font as tkfont

from ..theme import *
from ..columns import MARK_ON, MARK_OFF
from ..clipboard import bind_table
from ..tree import SortableTree
from ..markutil import apply_mark
from ..teamimport import TeamImportDialog


class MarksPages:
    """已标记武将面板。"""

    def _build_marks_panel(self, f):
        mid = tk.Frame(f, bg=BG, width=170)
        mid.pack(side="left", fill="y", padx=(8, 0))
        mid.pack_propagate(False)

        mbar = tk.Frame(mid, bg=BG)
        mbar.pack(fill="x", pady=(0, 2))
        tk.Label(mbar, text="已标记武将", bg=BG, fg=FG_GOLD,
                 font=(UI_FONT, 12, "bold")).pack(side="left")
        tk.Button(mbar, text="－", command=self._unmark_selected, bg=BG3,
                  fg=FG_DIM, relief="flat", bd=0, font=(UI_FONT, 11, "bold"),
                  width=3, cursor="hand2", activebackground=SEL_BG,
                  activeforeground=FG_GOLD).pack(side="right")
        # 「导入配队」放面板最底部（侧底 pack，先占位）；列表填剩余空间
        footer = tk.Frame(mid, bg=BG)
        footer.pack(side="bottom", fill="x", pady=(3, 0))
        self.btn_team_import = tk.Button(
            footer, text="导入配队", command=self._team_import_dialog,
            bg=BG3, fg=FG_GOLD, relief="flat", bd=0,
            font=(UI_FONT, 9), padx=6, pady=2, cursor="hand2",
            activebackground=SEL_BG, activeforeground=FG_GOLD)
        self.btn_team_import.pack(fill="x")
        self._team_mark_frame = mid
        self._team_mark_mbar = mbar

        box = tk.Frame(mid, bg=BORDER, padx=1, pady=1)
        box.pack(fill="both", expand=True)
        # 与主武将表同款的 SortableTree：单列「武将」也有表头，
        # 点表头排序、点右端/右键弹筛选。
        self.tbl_team_marks = SortableTree(
            box, ("name",), {"name": "武将"}, {"name": 160},
            {"name": "w"}, selectmode="browse", height=12)
        self._style(self.tbl_team_marks)
        self.tbl_team_marks.row_tag_func = (
            lambda iid, _vals: ("inteam",)
            if iid in getattr(self, "_team_mark_inteam_iids", ()) else ())
        self._scrolled(box, self.tbl_team_marks)
        self.tbl_team_marks.bind("<Double-1>", self._marked_to_team)
        bind_table(self.tbl_team_marks)

    def _marked_to_team(self, ev=None):
        """双击已标记武将 -> 加入当前配队。表头处的双击不处理。"""
        if ev is not None and self.tbl_team_marks.identify_region(
                ev.x, ev.y) != "cell":
            return
        sel = self.tbl_team_marks.selection()
        if not sel:
            return
        idx = int(sel[0][1:])
        self._team_add_member(idx)

    # ---- 导入配队：把成员合并进「已标记武将」（或指定的部署成员）---------
    def _team_import_dialog(self):
        self._open_team_import_dialog()

    def _open_team_import_dialog(self, on_import=None, hint=None,
                                 hide_deployed=False):
        """打开深色配队选择弹窗（替代系统白底菜单）。

        on_import / hint 不传时沿用旧行为：把成员合并进「已标记武将」。
        hide_deployed=True 供部署页使用：隐藏配队页勾了「已部署」的配队。
        """
        old = getattr(self, "_team_import_dlg", None)
        try:
            if old is not None and old.winfo_exists():
                old.lift()
                return
        except Exception:
            pass
        dlg = TeamImportDialog(self, list(self.teams or []),
                               getattr(self, "active_team", 0),
                               on_import or self._import_team_into_marks,
                               hint=hint, hide_deployed=hide_deployed)
        self._team_import_dlg = dlg
        dlg.show_centered()

    def _import_team_into_marks(self, team_index):
        """把第 team_index 个配队的成员合并进已标记（不清空现有标记）。"""
        teams = list(getattr(self, "teams", None) or [])
        if not (0 <= team_index < len(teams)):
            return 0
        t = teams[team_index]
        members = [x for x in (t.get("members") or [])
                   if x in self._by_idx]
        new = [x for x in members if x not in self.marked]
        if new:
            self.marked.update(new)
            for idx in new:
                o = self._by_idx.get(idx)
                if not o:
                    continue
                addr = o.get("addr")
                for name in ("tbl_list", "tbl_officer", "tbl_growth",
                             "tbl_skill", "tbl_castle_officers"):
                    w = getattr(self, name, None)
                    if w is None:
                        continue
                    try:
                        apply_mark(w, addr, MARK_ON)
                    except Exception:
                        pass
            self._persist_marks()
        self._refresh_marked_panel()
        try:
            self._deploy_refresh_marks()
        except Exception:
            pass
        nm = str(t.get("name") or ("配队 %d" % (team_index + 1)))
        self.lbl_status.config(
            text="已从「%s」导入已标记武将：新增 %d 人（配队共 %d 人）"
                 % (nm, len(new), len(members)))
        return len(new)


    def _unmark_selected(self):
        """「－」按钮：剔除当前选中的标记，并自动选中下一项便于连续操作。"""
        sel = list(self.tbl_team_marks.selection())
        if not sel:
            self.lbl_status.config(text="请先在「已标记武将」里选中要剔除的武将")
            return
        kids = list(self.tbl_team_marks.get_children())
        # 记下第一个被删项的位置，删完后在同一位置继续选中
        first_pos = kids.index(sel[0]) if sel[0] in kids else 0

        for iid in sel:
            idx = int(iid[1:])
            self.marked.discard(idx)
            # 同步主页列表最后一列的勾选框
            o = self._by_idx.get(idx)
            if o:
                try:
                    iid_row = str(o["addr"])
                    vals = list(self.tbl_list.item(iid_row, "values"))
                    if vals:
                        vals[-1] = MARK_OFF
                        self.tbl_list.item(iid_row, values=vals)
                except Exception:
                    pass
        self._persist_marks()
        self._refresh_marked_panel()

        # 自动选中下一项（若删的是末尾则选新的最后一项）
        rest = list(self.tbl_team_marks.get_children())
        if rest:
            nxt = min(first_pos, len(rest) - 1)
            self.tbl_team_marks.selection_set(rest[nxt])
            self.tbl_team_marks.focus(rest[nxt])
            self.tbl_team_marks.see(rest[nxt])

        self.lbl_status.config(text="已剔除 %d 个标记" % len(sel))


    def _refresh_marked_panel(self):
        """刷新配队页左侧的「已标记武将」列表。

        已进当前配队者排在后面，并用灰色 + 删除线标识。可以重排，但
        双击加入后保留原来的滚动位置，不跟着跳到重排后的那一行。
        """
        tree = getattr(self, "tbl_team_marks", None)
        if tree is None:
            return
        try:
            top = tree.yview()[0]
        except Exception:
            top = None

        # 全局判定：只要在任意一个配队里，就算「已入队」
        in_team = set()
        for tm in (self.teams or []):
            in_team.update(tm.get("members") or [])

        order = ([i for i in sorted(self.marked) if i not in in_team] +
                 [i for i in sorted(self.marked) if i in in_team])

        # 删除线字体（只建一次）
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

        self._team_mark_inteam_iids = {f"m{i}" for i in in_team}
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
            self._team_mark_frame, self._team_mark_mbar,
            tree, [v[0] for _i, v in rows])
        if top is not None:
            try:
                tree.yview_moveto(top)
            except Exception:
                pass

    def _fit_marked_panel(self, frame, header, tree, names):
        """按实际标记武将名 + 「武将」表头（含排序/筛选符）定窄栏宽度。

        当前标记名最宽通常 4~5 字（64~80px），旧 160px 列宽浪费了一半。
        同时确保标题行（已标记武将 + －按钮）不被裁掉。
        悬浮滚动条覆盖在右侧，不占布局宽度。
        """
        try:
            body = tkfont.Font(family=GAME_FONT, size=12)
            head = tkfont.Font(family=UI_FONT, size=10, weight="bold")
        except Exception:
            return
        name_px = max([body.measure(str(n)) for n in names] or [0])
        head_px = head.measure("武将 ▼1 ▽●")
        col_w = max(60, name_px + 14, head_px + 14)
        tree.column("name", width=col_w)
        try:
            head_w = header.winfo_reqwidth()
        except Exception:
            head_w = 0
        frame.configure(width=max(col_w + 4, head_w))
