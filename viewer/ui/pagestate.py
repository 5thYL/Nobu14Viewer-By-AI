# -*- coding: utf-8 -*-
"""页面状态对象。

重构前，"我在看什么"由 6 个散落的属性描述：
    _cur_officer / _current_growth / _current_skill / _tab_page / _tab_stack / _render
任何一处漏设就会出错（跨页签返回崩溃就是这么来的）。

现在收敛成一个不可变对象，页面之间只传它。
"""

from dataclasses import dataclass, replace


@dataclass(frozen=True)
class PageState:
    """一个页面的完整描述（页签 + 页 + 实体）。"""

    tab: str                  # 所属页签：list / allgrowth / allskill / team
    page: str                 # 页面：list / officer / allgrowth / growth / ...
    officer: dict = None      # 武将详情用
    growth: dict = None       # 成长类型详情用
    skill_id: int = None      # 专长详情用
    castle: dict = None       # 城池详情用

    def with_officer(self, officer):
        return replace(self, officer=officer)


def state_for(tab, page, **kw):
    return PageState(tab=tab, page=page, **kw)
