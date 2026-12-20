# -*- coding: utf-8 -*-
"""拼音搜索：让筛选框支持用拼音/首字母找中文。

数据来自 `data/pinyin.json`（汉字 -> 全部读音，多音字也在），
它是用 pypinyin 离线生成一次固化的，运行时**不依赖 pypinyin**。

支持的输入：
    張飛        -> 直接匹配原文
    zhangfei    -> 全拼
    zf          -> 首字母
    changwei    -> 多音字（長 = zhang/chang）也能命中
    cy          -> 多音字首字母（長野城：長=chang）也能命中
    fei         -> 片段（任意位置的全拼）
"""

import json
import os
import sys

_TABLE = None
_CACHE = {}


def _load():
    global _TABLE
    if _TABLE is not None:
        return _TABLE
    _TABLE = {}
    try:
        from resources import res
        path = res("pinyin.json")
    except Exception:
        path = os.path.join(os.path.dirname(os.path.abspath(__file__)),
                            "data", "pinyin.json")
    if os.path.exists(path):
        try:
            with open(path, encoding="utf-8") as f:
                _TABLE = json.load(f)
        except Exception:
            _TABLE = {}
    return _TABLE


def _readings(text):
    """把一段中文转成「每个字的读音列表」。"""
    tbl = _load()
    out = []
    for ch in text:
        r = tbl.get(ch)
        if r:
            out.append(r)
    return out


def codes(text):
    """返回 (全拼, 首字母, 读音序列)。结果缓存。"""
    hit = _CACHE.get(text)
    if hit is not None:
        return hit
    rd = _readings(text)
    full = "".join(r[0] for r in rd)
    ini = "".join(r[0][0] for r in rd)
    val = (full, ini, rd)
    if len(_CACHE) < 20000:
        _CACHE[text] = val
    return val


def _dp_contains(q, readings):
    """在「每字多读音」的序列里，找是否存在一段拼起来等于 q 的前缀串。"""
    n = len(readings)
    m = len(q)

    def dfs(i, pos):
        if pos == m:
            return True
        if i >= n:
            return False
        for r in readings[i]:
            if q.startswith(r, pos) and dfs(i + 1, pos + len(r)):
                return True
        return False

    for start in range(n):
        if dfs(start, 0):
            return True
    return False


def matches(query, text):
    """query 是否命中 text（原文 / 全拼 / 首字母 / 多音字）。"""
    q = (query or "").strip().lower()
    if not q:
        return True
    s = str(text or "")
    if q in s.lower():
        return True
    if not q.isascii() or not q.isalpha():
        return False
    full, ini, rd = codes(s)
    if not rd:
        return False
    if q in full or q in ini:
        return True
    # 多音字：full/ini 只取了每字的第一个读音，这里再用「每个字的所有读音」
    # 做 DP 匹配。全拼和首字母都要做——比如長野城的長有 zhang/chang 两读：
    #   zy / zhangye  命中（zhang）
    #   cy / changye  也要命中（chang）
    if len(rd) <= 12:
        if _dp_contains(q, rd):
            return True
        if _dp_contains(q, [[r[0] for r in rs] for rs in rd]):
            return True
    return False


def hint():
    """给界面用的一句提示。"""
    return "支持拼音 / 首字母 / 多音字（如 zhangfei、zf）"
