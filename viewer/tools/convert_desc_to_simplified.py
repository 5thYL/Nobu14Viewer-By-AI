# -*- coding: utf-8 -*-
"""把「描述/效果」类文本统一成简体（名字保持繁体）。

只处理 desc / effects / system 这些说明性字段；
战法名、专长名、成长类型名一律不动。
"""
import json
import sys
import os
_REPO = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))  # 仓库根

sys.stdout.reconfigure(encoding="utf-8", errors="replace")

# 繁体 -> 简体（只列两版不同的字）
T2S = {
    "並": "并", "亂": "乱", "備": "备", "傷": "伤", "內": "内", "則": "则",
    "創": "创", "動": "动", "勞": "劳", "勢": "势", "勵": "励", "圍": "围",
    "執": "执", "壞": "坏", "夾": "夹", "奧": "奥", "奪": "夺", "實": "实",
    "寶": "宝", "將": "将", "對": "对", "島": "岛", "張": "张", "強": "强",
    "從": "从", "復": "复", "態": "态", "懸": "悬", "戰": "战", "揮": "挥",
    "損": "损", "撓": "挠", "擊": "击", "據": "据", "攪": "搅", "敵": "敌",
    "數": "数", "於": "于", "時": "时", "暫": "暂", "會": "会", "東": "东",
    "柵": "栅", "業": "业", "槍": "枪", "標": "标", "欄": "栏", "氣": "气",
    "減": "减", "準": "准", "滯": "滞", "滿": "满", "漸": "渐", "為": "为",
    "烏": "乌", "無": "无", "營": "营", "爾": "尔", "獲": "获", "獵": "猎",
    "環": "环", "當": "当", "發": "发", "眾": "众", "砲": "炮", "確": "确",
    "祕": "秘", "禦": "御", "禮": "礼", "種": "种", "築": "筑", "簞": "箪",
    "糧": "粮", "紅": "红", "統": "统", "經": "经", "緣": "缘", "編": "编",
    "練": "练", "繕": "缮", "續": "续", "義": "义", "臨": "临", "與": "与",
    "興": "兴", "虜": "虏", "號": "号", "蟬": "蝉", "衝": "冲", "裏": "里",
    "裝": "装", "複": "复", "襲": "袭", "觸": "触", "計": "计", "詭": "诡",
    "誌": "志", "誘": "诱", "誠": "诚", "談": "谈", "請": "请", "變": "变",
    "讓": "让", "貫": "贯", "車": "车", "軍": "军", "較": "较", "連": "连",
    "達": "达", "釁": "衅", "釣": "钓", "錢": "钱", "鎖": "锁", "鎮": "镇",
    "鐵": "铁", "長": "长", "門": "门", "閃": "闪", "閉": "闭", "開": "开",
    "間": "间", "陣": "阵", "隊": "队", "雖": "虽", "離": "离", "響": "响",
    "類": "类", "馬": "马", "驗": "验", "鬥": "斗", "鳥": "鸟", "點": "点",
    "齊": "齐", "鬨": "哄", "堀": "堀", "遡": "溯",
}

W = os.path.join(_REPO, r"viewer\data")


def t2s(s):
    if not isinstance(s, str):
        return s
    return "".join(T2S.get(ch, ch) for ch in s)


def conv_file(path, spec):
    """spec: {key: ("scalar"|"list")}"""
    d = json.load(open(path, encoding="utf-8"))
    n = 0

    def walk(obj):
        nonlocal n
        if isinstance(obj, list):
            for x in obj:
                walk(x)
        elif isinstance(obj, dict):
            for k, v in list(obj.items()):
                mode = spec.get(k)
                if mode == "scalar" and isinstance(v, str):
                    nv = t2s(v)
                    if nv != v:
                        obj[k] = nv
                        n += 1
                elif mode == "list" and isinstance(v, list):
                    for i, x in enumerate(v):
                        if isinstance(x, str):
                            nx = t2s(x)
                            if nx != x:
                                v[i] = nx
                                n += 1
                elif isinstance(v, (dict, list)):
                    walk(v)

    walk(d)
    json.dump(d, open(path, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    print("%-22s 转换 %d 处" % (path.split("\\")[-1], n))


conv_file(W + r"\tactics.json", {"desc": "scalar"})
conv_file(W + r"\tactic_effects.json", {"desc": "scalar", "effects": "list",
                                        "system": "scalar"})
conv_file(W + r"\skill_effects.json", {"desc": "scalar"})
conv_file(W + r"\game_data.json", {"desc": "scalar", "short": "scalar"})

# 抽查
print("\n抽查：")
d = json.load(open(W + r"\tactic_effects.json", encoding="utf-8"))
for r in d:
    if r["name"] in ("军神", "雷神", "铁壁"):
        print("  %-6s %s" % (r["name"], "；".join(r.get("effects") or [])[:56]))
s = json.load(open(W + r"\skill_effects.json", encoding="utf-8"))
for r in s:
    if r["name"] in ("軍神", "疾行"):
        print("  %-6s %s" % (r["name"], (r.get("desc") or "")[:40]))
