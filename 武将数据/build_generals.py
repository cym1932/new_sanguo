# -*- coding: utf-8 -*-
"""Generate per-general absolute growth/decay data for Sanguo 11.

Inputs:
  - growth_templates.json (this folder): template coefficients
  - .dsh-pyenv/koei_san_data/san11/general.json : standard values (五围)
  - .dsh-pyenv/koei_san_data/san11/人物.xlsx Sheet1 : birth/death/debut years
Output:
  - generals.json (this folder): absolute values per general, no percentages
"""
import json
import os
import re
import sys
from collections import Counter

import openpyxl

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from name_split import split_name  # noqa: E402
from add_initial_observation import initial_observation  # noqa: E402
from add_hidden_attributes import culture, moral, ambition, courage  # noqa: E402

HERE = os.path.dirname(os.path.abspath(__file__))
SRC = os.path.join(HERE, "..", ".dsh-pyenv", "koei_san_data", "san11")
GENERAL_JSON = os.path.join(SRC, "general.json")
XLSX = os.path.join(SRC, "人物.xlsx")
TEMPLATES = os.path.join(HERE, "growth_templates.json")
OUT = os.path.join(HERE, "generals.json")
REPORT = os.path.join(HERE, "generals_report.txt")

ATTRS = ["统率", "武力", "智力", "政治", "魅力"]
DEFAULT_DEBUT_AGE = 18  # used when no age record matches the general
# general.json key for each attribute
KEY = {"统率": "command", "武力": "mforce", "智力": "intelligence",
       "政治": "politics", "魅力": "charm"}
# xlsx Sheet1 column index (0-based) for each attribute: 统率..魅力 are cols 2..6
XLSX_COL = {"统率": 2, "武力": 3, "智力": 4, "政治": 5, "魅力": 6}


def load_general_json():
    raw = open(GENERAL_JSON, encoding="utf-8-sig").read().strip()
    # tolerate a file whose enclosing brackets are partially missing:
    # strip any outer [ ] and re-wrap the object sequence
    if raw.startswith("["):
        raw = raw[1:]
    if raw.endswith("]"):
        raw = raw[:-1]
    raw = "[" + raw.strip().rstrip(",") + "]"
    return json.loads(raw)


def load_ages():
    """Index xlsx rows by the five standard values (names in the xlsx are
    garbled in the source file, so the stat tuple is the join key)."""
    wb = openpyxl.load_workbook(XLSX, read_only=True)
    ws = wb.worksheets[0]  # first sheet (name is "Sheet1 (2)" in the source file)
    table = {}
    for row in ws.iter_rows(min_row=2, values_only=True):
        if row[2] is None:
            continue
        stats = tuple(int(row[XLSX_COL[a]]) for a in ATTRS)
        table.setdefault(stats, []).append({
            "birth": row[14], "death": row[15], "debut": row[16]})
    return table


CSV = os.path.join(SRC, "..", "人物.csv")  # user-saved CSV sits next to san11/


def load_csv_ages():
    """人物.csv (GBK): 名前,统率,武力,知力,政治,魅力,...,生年,没年,登场,...
    Names are readable here, so this is the primary lookup by name."""
    import csv
    table = {}
    with open(CSV, encoding="gbk", newline="") as f:
        reader = csv.reader(f)
        next(reader)  # header
        for row in reader:
            if len(row) < 16 or not row[0]:
                continue
            name = row[0].strip()
            try:
                # 0 名前 | 1-5 五围 | 13 生年 | 14 没年 | 15 登场
                birth, death = int(row[13]), int(row[14])
            except ValueError:
                continue
            debut = int(row[15]) if row[15].strip().isdigit() else None  # blank 登场 allowed
            table.setdefault(name, []).append({"birth": birth, "death": death, "debut": debut})
    return table


def clamp_int(x):
    return int(round(x))


def compute_attribute(S, base, debut_age, mods):
    """Return absolute values for one attribute."""
    init_ratio = base["init_ratio"]
    peak_ratio = base["peak_ratio"]
    peak_age = base["peak_age"]
    cap_ratio = base["cap_ratio"]
    ds = base["decay_start_age"]
    de = base["decay_end_age"]
    # decay_ratio in growth_templates.json is already the final value (user-tuned);
    # do not double it again here.
    dr = base["decay_ratio"]
    dmult = 1.0

    if mods.get("main"):
        m = mods["main_cfg"]
        init_ratio += m["init_ratio_add"]
        peak_ratio = m["peak_ratio"]
        peak_age += m["peak_age_add"]
        cap_ratio = m["cap_ratio"]
        ds += m["decay_start_age_add"]
        dmult *= m["decay_amount_multiplier"]
    if mods.get("famous"):
        f = mods["famous_cfg"]
        ds += f["decay_start_age_add"]
        dmult *= f["decay_amount_multiplier"]
    if mods.get("early"):
        ds += mods["early_cfg"]["decay_start_age_add"]

    init = clamp_int(S * init_ratio)
    peak = clamp_int(S * peak_ratio)
    if S > 1:
        peak = min(peak, S - 1)  # peak stays strictly below standard value
    peak = max(peak, init)
    if S > 1:
        peak = min(peak, S - 1)  # re-clamp in case init pushed peak up
    init = min(init, peak)
    cap = max(clamp_int(S * cap_ratio), peak)

    if debut_age >= peak_age:
        # already at or past peak when first appearing: no growth phase
        peak_age = debut_age
        init = peak

    ds = max(ds, peak_age)
    de = max(de, ds + 1)
    amount = max(0, clamp_int(S * dr * dmult))

    return {
        "标准值": S,
        "初始值": init,
        "顶峰值": peak,
        "顶峰到达时间": int(peak_age),
        "上限": cap,
        "衰减开始时间": int(ds),
        "衰减结束时间": int(de),
        "衰减量": amount,
    }


INTRO_DIR = os.path.join(HERE, "intro_results")


def load_intro():
    """Merge 字/介绍 results from the sub-agent batch files, keyed by general id."""
    table = {}
    if not os.path.isdir(INTRO_DIR):
        return table
    for fn in sorted(os.listdir(INTRO_DIR)):
        if not fn.endswith(".json"):
            continue
        for item in json.load(open(os.path.join(INTRO_DIR, fn), encoding="utf-8")):
            table[int(item["id"])] = {"字": (item.get("字") or "").strip(),
                                      "介绍": (item.get("介绍") or "").strip()}
    return table


INTRO = {}


def main():
    global INTRO
    INTRO = load_intro()
    tpl = json.load(open(TEMPLATES, encoding="utf-8"))
    generic = tpl["generic"]
    main_cfg = tpl["main_attribute_modifier"]
    early_cfg = tpl["early_decay_modifier"]
    famous_cfg = tpl["famous_modifier"]
    famous = set(tpl["famous_names"])
    female = set(tpl["female_names"])
    lifespan_threshold = early_cfg["lifespan_threshold"]
    short_attrs = set(early_cfg["short_lived_attributes"])
    female_attrs = set(early_cfg["female_attributes"])

    generals = load_general_json()
    ages = load_ages()          # xlsx, keyed by five standard values
    csv_ages = load_csv_ages()  # 人物.csv, keyed by name (primary)

    out = []
    report = Counter()
    missing_age, dup_names, missing_famous, missing_female = [], [], [], []
    for g in generals:
        name = g["name"]
        S = {a: int(g[KEY[a]]) for a in ATTRS}
        # 1) 人物.csv by name  2) xlsx by five standard values  3) default
        rec, age_source = None, None
        if name in csv_ages and len(csv_ages[name]) == 1:
            rec, age_source = csv_ages[name][0], "人物.csv"
        else:
            rec_list = ages.get(tuple(S[a] for a in ATTRS))
            if rec_list and all(rec_list[0][k] is not None for k in ("birth", "death", "debut")):
                rec, age_source = rec_list[0], "人物.xlsx"
                if len(rec_list) > 1:
                    dup_names.append(name)
        if name in csv_ages and len(csv_ages[name]) > 1:
            dup_names.append(name)
        if rec is None:
            # no age record: default debut age 18, birth year and lifespan unknown
            missing_age.append(name)
            birth = debut = None
            debut_age = DEFAULT_DEBUT_AGE
            lifespan = None
            age_source = "default_debut_age_18"
        else:
            birth = int(rec["birth"])
            death = int(rec["death"])
            lifespan = death - birth
            if rec["debut"] is None:
                # birth and death known but 登场 blank: assume debut at default age
                debut_age = DEFAULT_DEBUT_AGE
                debut = birth + DEFAULT_DEBUT_AGE
                age_source = age_source + "(登场缺失，默认18岁)"
            else:
                debut = int(rec["debut"])
                debut_age = debut - birth

        # main attribute = highest standard value; ties resolved by ATTRS order
        top = max(ATTRS, key=lambda a: (S[a], -ATTRS.index(a)))

        is_famous = name in famous
        is_female = name in female
        if name in famous:
            profile = "famous"
        else:
            profile = "generic"
        short_lived = lifespan is not None and lifespan <= lifespan_threshold

        attrs = {}
        for a in ATTRS:
            mods = {"famous": is_famous, "main": (profile == "generic" and a == top),
                    "main_cfg": main_cfg, "famous_cfg": famous_cfg, "early_cfg": early_cfg}
            early = (is_female and a in female_attrs) or (short_lived and a in short_attrs)
            mods["early"] = early
            attrs[a] = compute_attribute(S[a], generic[a], debut_age, mods)
            mean0, sd0 = initial_observation(g["id"], a, S[a])
            attrs[a]["初始均值"] = mean0
            attrs[a]["初始标准差"] = sd0
            if mods["main"]:
                report["main_" + a] += 1
            if early:
                report["early_" + a] += 1

        if is_famous:
            report["famous"] += 1
        else:
            report["generic"] += 1
        if is_female:
            report["female"] += 1
        if short_lived:
            report["short_lived"] += 1

        intro_info = INTRO.get(g["id"], {})
        surname, given = split_name(name)
        # 隐藏属性按最终属性与介绍推导（与 add_hidden_attributes.py 同一套规则）
        view = {"name": name, "介绍": intro_info.get("介绍", ""), "属性": attrs}
        out.append({
            "id": g["id"],
            "name": name,
            "姓": surname,
            "名": given,
            "字": intro_info.get("字", ""),
            "介绍": intro_info.get("介绍", ""),
            "出生年": birth,
            "寿命": lifespan,
            "登场年": debut,
            "登场年龄": debut_age,
            "growth_profile": {
                "类型": profile,
                "主属性": top if profile == "generic" else None,
                "早衰": [a for a in ATTRS if attrs[a] and (
                    (is_female and a in female_attrs) or (short_lived and a in short_attrs))],
            },
            "属性": attrs,
            "隐藏属性": {
                "文化": culture(view),
                "道德": moral(view),
                "野心": ambition(view),
                "勇气": courage(view),
            },
        })

    for n in famous:
        if n not in {g["name"] for g in generals}:
            missing_famous.append(n)
    for n in female:
        if n not in {g["name"] for g in generals}:
            missing_female.append(n)

    json.dump(out, open(OUT, "w", encoding="utf-8"), ensure_ascii=False, indent=2)

    lines = [
        f"total general.json entries: {len(generals)}",
        f"written generals: {len(out)}",
        f"skipped (no age row): {len(missing_age)}",
        f"duplicate names in xlsx: {len(dup_names)}",
        f"famous list missing from data: {missing_famous}",
        f"female list missing from data: {missing_female}",
        "counts: " + json.dumps(dict(report), ensure_ascii=False),
        "skipped names: " + json.dumps(missing_age[:200], ensure_ascii=False),
    ]
    open(REPORT, "w", encoding="utf-8").write("\n".join(lines) + "\n")
    print("ok", len(out))


if __name__ == "__main__":
    sys.exit(main())
