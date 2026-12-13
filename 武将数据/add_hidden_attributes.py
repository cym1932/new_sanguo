# -*- coding: utf-8 -*-
"""给每名武将补上四项隐藏属性：文化、道德、野心、勇气（0~5 的固定值）。

取值口径（按用户给定锚点）：
  文化  0 文盲（王平）／1 武夫（典韦）／2 普通武将／3 普通文官／4 有文才（周瑜）／5 文人（陈琳）
  道德  0 乱臣贼子（李傕、郭汜）／1 叛主（吕布）／2 普通或有争议（曹操）／3 较高／4 有明显正面事迹／5 正人君子（刘备）
  野心  0 不出仕（司马徽、华佗）／1 普通人／2 较高官职／3 有抱负的地方官／4 一方诸侯／5 争霸（曹操、袁绍）
  勇气  0 投降派／1 普通人／2 文官／3 武将／4 有勇武之名（关羽）／5 莽夫（张飞）

做法：先按属性与传记关键词推导，再用名人表覆盖。
"""
import json
import os
import re

HERE = os.path.dirname(os.path.abspath(__file__))
PATH = os.path.join(HERE, "generals.json")
ATTRS = ["统率", "武力", "智力", "政治", "魅力"]
HIDDEN = ["文化", "道德", "野心", "勇气"]

# ---------------- 名人校准表 ----------------

CULTURE_FIX = {
    # 5：文人、名士
    "陈琳": 5, "孔融": 5, "祢衡": 5, "王粲": 5, "曹植": 5, "蔡邕": 5, "杨修": 5,
    "秦宓": 5, "郤正": 5, "管宁": 5, "蔡文姬": 5, "张松": 5, "谯周": 5, "马良": 5,
    # 0：文盲
    "王平": 0,
    # 1：武夫
    "典韦": 1, "许褚": 1, "周仓": 1, "胡车儿": 1, "吕布": 1, "华雄": 1,
    # 4：文才出众
    "周瑜": 4, "诸葛亮": 4, "司马懿": 4, "陆逊": 4, "鲁肃": 4, "法正": 4,
    "庞统": 4, "荀彧": 4, "郭嘉": 4, "贾诩": 4, "姜维": 4, "邓艾": 4,
}

MORAL_FIX = {
    # 0：乱臣贼子
    "李傕": 0, "郭汜": 0, "董卓": 0, "张角": 0, "张宝": 0, "张梁": 0,
    "牛辅": 0, "董旻": 0, "笮融": 0,
    # 1：叛主、卖主
    "吕布": 1, "孟达": 1, "张松": 1, "许攸": 1, "郭图": 1, "逢纪": 1,
    "张绣": 1, "谯周": 1, "黄皓": 1, "岑昏": 1, "严白虎": 1,
    # 4：有明显正面事迹
    "关羽": 4, "赵云": 4, "张飞": 4, "鲁肃": 4, "张辽": 4, "徐晃": 4,
    "黄忠": 4, "庞德": 4, "太史慈": 4, "甘宁": 4, "周泰": 4, "姜维": 4,
    "荀彧": 4, "陆逊": 4, "田畴": 4, "高顺": 4, "审配": 4, "沮授": 4,
    "田丰": 4, "张任": 4,
    # 5：正人君子
    "刘备": 5, "诸葛亮": 5, "关羽": 5,
    # 3：较高
    "曹操": 2, "孙权": 2, "曹仁": 3, "夏侯惇": 3, "程普": 3, "韩当": 3,
    "张昭": 3, "顾雍": 3, "蒋琬": 3, "费祎": 3, "董允": 3, "诸葛瑾": 3,
}

AMBITION_FIX = {
    # 0：不出仕
    "田畴": 0,
    # 2：较高官职
    "荀彧": 2, "陈群": 2, "钟繇": 2, "华歆": 2, "王朗": 2, "张昭": 2,
    "顾雍": 2, "蒋琬": 2, "费祎": 2, "董允": 2, "诸葛瑾": 2, "鲁肃": 2,
    # 3：地方官、有抱负
    "孙坚": 3, "陶谦": 3, "孔融": 3, "张绣": 3, "张燕": 3, "严白虎": 3,
    # 4：一方诸侯
    "刘表": 4, "刘璋": 4, "刘焉": 4, "公孙瓒": 4, "马腾": 4, "韩遂": 4,
    "张鲁": 4, "孟获": 4, "孙策": 4, "刘度": 4, "赵范": 4, "金旋": 4,
    "韩玄": 4, "刘贤": 4, "刘繇": 4, "张任": 3,
    # 5：争霸、造反
    "曹操": 5, "袁绍": 5, "董卓": 5, "袁术": 5, "吕布": 5, "刘备": 5,
    "孙权": 5, "司马懿": 5, "张角": 5, "张宝": 5, "张梁": 5,
}

COURAGE_FIX = {
    # 0：投降派
    "张松": 0, "谯周": 0, "孟达": 0, "于禁": 0, "黄权": 0, "许攸": 0,
    "刘琮": 0, "张鲁": 0, "蔡瑁": 0, "张允": 0,
    # 5：莽夫
    "张飞": 5, "许褚": 5, "典韦": 5, "吕布": 5, "马超": 5, "华雄": 5,
    "颜良": 5, "文丑": 5, "夏侯惇": 5,
    # 4：勇武之名
    "关羽": 4, "赵云": 4, "张辽": 4, "甘宁": 4, "太史慈": 4, "黄忠": 4,
    "庞德": 4, "周泰": 4, "魏延": 4, "姜维": 4, "周瑜": 4, "孙策": 4,
    "张郃": 4, "徐晃": 4, "夏侯渊": 4, "曹仁": 4, "乐进": 4, "高顺": 4,
    "张任": 4, "审配": 3, "沮授": 3, "田丰": 3,
}

# ---------------- 推导规则 ----------------

def culture(g):
    n, s = g["name"], g["属性"]
    if n in CULTURE_FIX:
        return CULTURE_FIX[n]
    zhi, zheng, wu = s["智力"]["标准值"], s["政治"]["标准值"], s["武力"]["标准值"]
    if zhi >= 90 and zheng >= 80:
        return 4
    if zhi >= 80:
        return 3
    if zhi >= 65:
        return 3 if zheng >= 60 else 2
    if wu >= 85 and zhi < 50:
        return 1
    return 2 if zhi >= 45 else 1


def moral(g):
    n, s = g["name"], g["属性"]
    if n in MORAL_FIX:
        return MORAL_FIX[n]
    bio, mei = g.get("介绍", ""), s["魅力"]["标准值"]
    if mei < 55 and any(k in bio for k in ("残暴", "暴虐", "弑", "叛", "奸佞")):
        return 1
    if mei >= 85 and any(k in bio for k in ("仁", "清廉", "贤", "忠义")):
        return 3
    return 2


def ambition(g):
    n, s = g["name"], g["属性"]
    if n in AMBITION_FIX:
        return AMBITION_FIX[n]
    zheng, tong = s["政治"]["标准值"], s["统率"]["标准值"]
    if zheng >= 85 or tong >= 90:
        return 2
    if zheng >= 75:
        return 2
    return 1


def courage(g):
    n, s = g["name"], g["属性"]
    if n in COURAGE_FIX:
        return COURAGE_FIX[n]
    wu, zheng = s["武力"]["标准值"], s["政治"]["标准值"]
    if wu >= 85:
        return 4
    if wu >= 60:
        return 3
    if zheng >= 70:
        return 2
    return 1


def main():
    data = json.load(open(PATH, encoding="utf-8"))
    names = {g["name"] for g in data}
    missing = []
    for table in (CULTURE_FIX, MORAL_FIX, AMBITION_FIX, COURAGE_FIX):
        for n in table:
            if n not in names:
                missing.append(n)

    stats = {k: {} for k in HIDDEN}
    for g in data:
        hidden = {
            "文化": culture(g),
            "道德": moral(g),
            "野心": ambition(g),
            "勇气": courage(g),
        }
        for k, v in hidden.items():
            stats[k][v] = stats[k].get(v, 0) + 1

        new = {}
        for k, v in g.items():
            if k == "隐藏属性":
                continue
            new[k] = v
        new["隐藏属性"] = hidden
        g.clear()
        g.update(new)

    with open(PATH, "w", encoding="utf-8", newline="\n") as f:
        json.dump(data, f, ensure_ascii=False, indent=2)
        f.write("\n")

    print(f"generals={len(data)}")
    for k in HIDDEN:
        dist = " ".join(f"{v}→{stats[k].get(v, 0)}" for v in range(6))
        print(f"  {k}: {dist}")
    if missing:
        print("校准表中不存在的名字:", ", ".join(missing))


if __name__ == "__main__":
    main()
