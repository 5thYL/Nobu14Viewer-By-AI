# -*- coding: utf-8 -*-
"""复制选中行到剪贴板（Ctrl+C）。

所有表格、列表框都绑这个，复制出来的内容是制表符分隔的纯文本，
可以直接粘到 Excel / 记事本。

    · 表格：按当前列顺序复制所选行的每一列
    · 分节标题行（iid 以 h_ 开头）自动跳过，避免复制出一堆空单元格
    · 只有树形列的表（已标记武将）复制该节点的文本
"""


def _status(widget, text):
    """尽力在状态栏给个反馈（拿不到就算了）。"""
    try:
        top = widget.winfo_toplevel()
        lbl = getattr(top, "lbl_status", None)
        if lbl is not None:
            lbl.config(text=text)
    except Exception:
        pass


def table_text(tree):
    """把选中的行拼成制表符分隔的文本。"""
    lines = []
    for iid in tree.selection():
        if str(iid).startswith("h_"):
            continue                      # 分节标题行
        vals = tree.item(iid, "values")
        if not vals:
            txt = tree.item(iid, "text")  # 树形列
            if txt:
                lines.append(txt)
            continue
        lines.append("\t".join(str(v) for v in vals))
    return "\n".join(lines)


def copy_table(tree, event=None):
    text = table_text(tree)
    if text:
        try:
            tree.clipboard_clear()
            tree.clipboard_append(text)
            _status(tree, "已复制 %d 行" % len(text.splitlines()))
        except Exception:
            pass
    return "break"


def copy_listbox(lb, event=None):
    """Listbox 的 Ctrl+C。"""
    lines = [lb.get(i) for i in lb.curselection()]
    if lines:
        try:
            lb.clipboard_clear()
            lb.clipboard_append("\n".join(lines))
            _status(lb, "已复制 %d 行" % len(lines))
        except Exception:
            pass
    return "break"


def bind_table(tree):
    tree.bind("<Control-c>", lambda e: copy_table(tree), add="+")
    tree.bind("<Control-C>", lambda e: copy_table(tree), add="+")


def bind_listbox(lb):
    lb.bind("<Control-c>", lambda e: copy_listbox(lb), add="+")
    lb.bind("<Control-C>", lambda e: copy_listbox(lb), add="+")
