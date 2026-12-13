# -*- coding: utf-8 -*-
"""给每名武将的每项属性补上「初始均值」「初始标准差」。

这两项是玩家开局时对该属性的初始观测（正态信念的均值与标准差），
每名武将、每项属性各不相同。

规则：
  - 初始均值：以标准值为中心的正态分布随机取样，标准差 MEAN_JITTER；
    取样后若超出 0~100 则重新取样（截断取样），避免在边界堆成一点。
  - 初始标准差：在 20~30 之间随机取整。
随机数由 (武将 id, 属性名) 决定的固定种子生成，重复运行结果不变。
"""
import json
import os
import random
import zlib

HERE = os.path.dirname(os.path.abspath(__file__))
PATH = os.path.join(HERE, "generals.json")

ATTRS = ["统率", "武力", "智力", "政治", "魅力"]
MEAN_JITTER = 15.0      # 初始均值围绕标准值的采样标准差
SD_MIN, SD_MAX = 20, 30


def make_rng(general_id, attr):
    seed = zlib.crc32(f"{general_id}:{attr}".encode("utf-8"))
    return random.Random(seed)


def initial_observation(general_id, attr, standard):
    rng = make_rng(general_id, attr)
    mean = None
    for _ in range(1000):
        v = rng.gauss(standard, MEAN_JITTER)
        if 0.0 <= v <= 100.0:
            mean = int(round(v))
            break
    if mean is None:
        mean = max(0, min(100, int(round(standard))))
    sd = int(round(rng.uniform(SD_MIN, SD_MAX)))
    return mean, sd


def main():
    data = json.load(open(PATH, encoding="utf-8"))
    diffs, sds, edges = [], [], 0
    for g in data:
        for attr in ATTRS:
            a = g["属性"][attr]
            mean, sd = initial_observation(g["id"], attr, a["标准值"])
            if mean in (0, 100):
                edges += 1
            diffs.append(abs(mean - a["标准值"]))
            sds.append(sd)

            new = {}
            for k, v in a.items():
                if k in ("初始均值", "初始标准差"):
                    continue
                new[k] = v
                if k == "衰减量":
                    new["初始均值"] = mean
                    new["初始标准差"] = sd
            if "初始均值" not in new:
                new["初始均值"] = mean
                new["初始标准差"] = sd
            g["属性"][attr] = new

    with open(PATH, "w", encoding="utf-8", newline="\n") as f:
        json.dump(data, f, ensure_ascii=False, indent=2)
        f.write("\n")

    n = len(diffs)
    print(f"generals={len(data)} attributes={n}")
    print(f"均值与标准值平均偏差={sum(diffs) / n:.1f}  最大偏差={max(diffs)}  落在0或100={edges}")
    print(f"初始标准差范围={min(sds)}~{max(sds)}  平均={sum(sds) / len(sds):.1f}")


if __name__ == "__main__":
    main()
