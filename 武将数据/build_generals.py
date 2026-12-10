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
    dr = base["decay_ratio"] * 2  # decay doubled (v2)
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


def main():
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
    ages = load_ages()

    out = []
    report = Counter()
    missing_age, dup_names, missing_famous, missing_female = [], [], [], []
    for g in generals:
        name = g["name"]
        S = {a: int(g[KEY[a]]) for a in ATTRS}
        rec_list = ages.get(tuple(S[a] for a in ATTRS))
        rec = rec_list[0] if rec_list else None
        if rec is not None and len(rec_list) > 1:
            dup_names.append(name)
        if rec is None or rec["birth"] is None or rec["death"] is None or rec["debut"] is None:
            # no age record matched: fall back to default debut age 18, lifespan unknown
            missing_age.append(name)
            birth = death = debut = None
            debut_age = DEFAULT_DEBUT_AGE
            lifespan = None
            age_source = "default_debut_age_18"
        else:
            birth, death, debut = int(rec["birth"]), int(rec["death"]), int(rec["debut"])
            debut_age = debut - birth
            lifespan = death - birth
            age_source = "xlsx"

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

        out.append({
            "id": g["id"],
            "name": name,
            "年龄数据来源": age_source,
            "出生年": birth,
            "死亡年": death,
            "登场年": debut,
            "登场年龄": debut_age,
            "growth_profile": {
                "类型": profile,
                "主属性": top if profile == "generic" else None,
                "早衰": [a for a in ATTRS if attrs[a] and (
                    (is_female and a in female_attrs) or (short_lived and a in short_attrs))],
            },
            "属性": attrs,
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
