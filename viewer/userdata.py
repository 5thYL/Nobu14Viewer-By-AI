# -*- coding: utf-8 -*-
"""用户数据持久化：武将标记、配队内容。

存放位置优先用 exe/脚本同目录（便携），不可写时回退到用户目录。
文件名：nobu14viewer_userdata.json
"""

import json
import os
import sys

if sys.stdout is not None:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")


def _app_dir():
    """程序所在目录（exe 为 exe 目录，脚本为脚本目录）。"""
    if getattr(sys, "frozen", False):
        return os.path.dirname(os.path.abspath(sys.executable))
    return os.path.dirname(os.path.abspath(__file__))


def _fallback_dir():
    d = os.path.join(os.path.expanduser("~"), ".nobu14viewer")
    os.makedirs(d, exist_ok=True)
    return d


def data_path():
    """返回用户数据文件路径（同目录优先，不可写则回退用户目录）。"""
    p = os.path.join(_app_dir(), "nobu14viewer_userdata.json")
    try:
        # 试探可写
        if os.path.exists(p):
            if os.access(p, os.W_OK):
                return p
        else:
            with open(p, "a", encoding="utf-8"):
                pass
            return p
    except Exception:
        pass
    return os.path.join(_fallback_dir(), "nobu14viewer_userdata.json")


DEFAULT = {
    "marked": [],          # 已标记武将的 idx 列表
    "teams": [{"name": "配队 1", "members": [],
                "deployed": False}],                # 配队列表（已部署=部署导入隐藏）
    "active_team": 0,      # 当前选中的配队索引
    "player_cid": None,    # 用户手动指定的「我的军团」ID（记住后优先使用）
    "frontline_castles": [],  # 已标为「前线」的城池 idx 列表
    "rear_castles": [],       # 已标为「后方」的城池 idx 列表（与前线互斥）
    "deployments": {},     # 城池 idx -> 部署成员 idx 列表（本地计划）
}


def load():
    p = data_path()
    if not os.path.exists(p):
        return json.loads(json.dumps(DEFAULT))
    try:
        with open(p, encoding="utf-8") as f:
            d = json.load(f)
    except Exception:
        return json.loads(json.dumps(DEFAULT))
    for k, v in DEFAULT.items():
        d.setdefault(k, json.loads(json.dumps(v)))
    if not isinstance(d.get("teams"), list) or not d["teams"]:
        d["teams"] = json.loads(json.dumps(DEFAULT["teams"]))
    return d


def save(d):
    p = data_path()
    tmp = p + ".tmp"
    try:
        with open(tmp, "w", encoding="utf-8") as f:
            json.dump(d, f, ensure_ascii=False, indent=1)
        os.replace(tmp, p)
        return True
    except Exception:
        try:
            if os.path.exists(tmp):
                os.remove(tmp)
        except Exception:
            pass
        return False


if __name__ == "__main__":
    print("data path:", data_path())
    d = load()
    print("marked:", len(d["marked"]), " teams:", len(d["teams"]))
