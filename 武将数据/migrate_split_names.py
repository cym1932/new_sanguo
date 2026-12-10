# -*- coding: utf-8 -*-
"""One-time (idempotent) migration: insert 姓/名 right after "name" in generals.json.

Everything else in each record is kept as-is, so manual edits (字, 介绍, values)
are not overwritten. The full "name" field is kept unchanged.
"""
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from name_split import split_name  # noqa: E402

PATH = os.path.join(HERE, "generals.json")


def main():
    data = json.load(open(PATH, encoding="utf-8"))
    new = []
    for rec in data:
        surname, given = split_name(rec.get("name", ""))
        out = {}
        for k, v in rec.items():
            if k in ("姓", "名"):
                continue  # drop old values, re-inserted below
            out[k] = v
            if k == "name":
                out["姓"] = surname
                out["名"] = given
        if "姓" not in out:  # no "name" key (should not happen)
            out["姓"] = surname
            out["名"] = given
        new.append(out)
    with open(PATH, "w", encoding="utf-8", newline="\n") as f:
        json.dump(new, f, ensure_ascii=False, indent=2)
        f.write("\n")
    print("migrated", len(new))


if __name__ == "__main__":
    main()
