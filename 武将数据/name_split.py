# -*- coding: utf-8 -*-
"""Split a full Chinese name into surname (姓) and given name (名).

Rules:
  - Compound surnames (复姓) in COMPOUND_SURNAMES are matched first.
  - Otherwise the first character is the surname, for 2+ character names.
  - Names listed in NO_SURNAME (non-Han or titles, e.g. 小乔, 祝融) get an empty 姓,
    and the whole string becomes 名.
  - One-character names get an empty 姓.
The split only sets the two fields; the full name 'name' is never changed.
"""

COMPOUND_SURNAMES = [
    "司马", "诸葛", "夏侯", "公孙", "上官", "皇甫", "令狐", "东方", "西门", "南宫",
    "鲜于", "长孙", "慕容", "独孤", "宇文", "尉迟", "呼延", "钟离", "轩辕", "澹台",
    "太史", "公冶", "公羊", "申屠", "左丘", "百里", "乐正", "淳于",
]

NO_SURNAME = {
    "小乔", "大乔", "祝融", "兀突骨", "花鬘", "带来洞主", "朵思大王", "金环三结",
    "蔡氏", "邹氏", "糜氏", "吴国太", "徐氏", "木鹿大王",
}


def split_name(full: str):
    """Return (姓, 名) for a full name."""
    if not full:
        return "", ""
    if full in NO_SURNAME or len(full) == 1:
        return "", full
    for surname in COMPOUND_SURNAMES:
        if full.startswith(surname) and len(full) > len(surname):
            return surname, full[len(surname):]
    return full[0], full[1:]
