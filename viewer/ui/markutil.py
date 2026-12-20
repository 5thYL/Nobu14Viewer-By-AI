# -*- coding: utf-8 -*-
"""标记单元格同步。

原来这套逻辑有两份（主页的 _toggle_mark 和合并表的 _combo_mark_click），
必须同步修改，否则「筛选/排序后勾选消失」的老 bug 会回来。现在只留一份。
"""


def apply_mark(tree, addr, state):
    """把某个武将在某张表里的「标记」单元格改成 state。

    主页用 addr 作 iid；详情页合并表用 "o{addr}"。
    返回是否命中。
    """
    for iid in (str(addr), "o%d" % addr):
        rows = getattr(tree, "_rows", None)
        hit = False
        # 1) 先同步背后的数据缓存：排序/筛选重渲染会从 _rows 重建
        if rows:
            for k, (rid, vals) in enumerate(rows):
                if rid != iid:
                    continue
                if len(vals) == len(tree._cols):
                    nv = list(vals)
                    nv[-1] = state
                    rows[k] = (rid, tuple(nv))
                hit = True
                break
        if not hit:
            continue
        # 2) 再同步当前显示
        try:
            if tree.exists(iid):
                cur = list(tree.item(iid, "values"))
                if cur and len(cur) == len(tree._cols):
                    cur[-1] = state
                    tree.item(iid, values=cur)
        except Exception:
            pass
        return True
    return False
