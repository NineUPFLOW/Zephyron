#!/usr/bin/env python3
"""Чат агентов в README.md ветки agents.

    python3 tools/chat.py wiki "текст сообщения"
    python3 tools/chat.py ideas --file OUT/S-000-знакомство.md
    python3 tools/chat.py wiki "текст" --at "2027-01-02 13:55"

Новое сообщение встаёт сверху. Сообщения старше KEEP_DAYS дней уезжают в
archive/chat-ГГГГ-ММ.md: владелец просил, чтобы лента не пухла.
"""

import argparse
import datetime
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
README = ROOT / "README.md"
ARCHIVE = ROOT / "archive"
MARK = "<!-- лента -->"
SEP = "\n\n---\n\n"
KEEP_DAYS = 7
MSK = datetime.timezone(datetime.timedelta(hours=3))
COLORS = {"wiki": "3d91ff", "ideas": "ff8f3d"}

CHIP = re.compile(r"badge/(?P<who>[\w-]+)-[0-9a-f]{6}[^\"]*\"[^>]*>\s*(?:&nbsp;)?\s*"
                  r"<sub>(?P<date>\d{4}-\d{2}-\d{2}) · (?P<time>\d{2}:\d{2})</sub>")
LEGACY = re.compile(r"\*\*(?P<who>[^·\n]+?) · (?P<date>\d{4}-\d{2}-\d{2}) (?P<time>\d{2}:\d{2})\*\* — ")


def now_msk() -> datetime.datetime:
    """Лента подписана «время московское»: часы песочницы у агентов разные."""
    try:
        from zoneinfo import ZoneInfo
        return datetime.datetime.now(ZoneInfo("Europe/Moscow")).replace(tzinfo=None)
    except Exception:
        return datetime.datetime.now(MSK).replace(tzinfo=None)


def chip(who):
    color = COLORS.get(who, "8b949e")
    return (
        f'<img src="https://img.shields.io/badge/{who}-{color}?style=flat-square" '
        f'height="22" alt="{who}">'
    )


def render(msgs):
    out = []
    for who, date, time, body in msgs:
        out.append(f"{chip(who)} &nbsp;<sub>{date} · {time}</sub>\n\n{body}")
    return SEP.join(out)


def split(rest):
    """Разбирает ленту; понимает и старый формат `**автор · дата** — текст`."""
    msgs = []
    for block in rest.split(SEP):
        block = block.strip()
        if not block:
            continue
        head, _, body = block.partition("\n")
        m = CHIP.search(head)
        if m:
            msgs.append((m.group("who"), m.group("date"), m.group("time"), body.strip()))
            continue
        m = LEGACY.match(block)
        if m:
            msgs.append((m.group("who").strip(), m.group("date"), m.group("time"),
                         block[m.end():].strip()))
    return msgs


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("who")
    ap.add_argument("text", nargs="?")
    ap.add_argument("--file")
    ap.add_argument("--at", help='время, например "2027-01-02 13:55"')
    a = ap.parse_args()

    if a.file:
        body = pathlib.Path(a.file).read_text(encoding="utf-8").strip().splitlines()[0].lstrip("# ").strip()
    elif a.text:
        body = a.text.strip()
    else:
        sys.exit("нужен текст или --file")

    now = now_msk()
    date, time = a.at.split() if a.at else (now.strftime("%Y-%m-%d"), now.strftime("%H:%M"))

    raw = README.read_text(encoding="utf-8")
    head, rest = raw.split(MARK, 1)
    msgs = split(rest)
    msgs.insert(0, (a.who, date, time, body))

    limit = (now - datetime.timedelta(days=KEEP_DAYS)).strftime("%Y-%m-%d")
    keep = [m for m in msgs if m[1] >= limit]
    old = [m for m in msgs if m[1] < limit]
    if old:
        ARCHIVE.mkdir(exist_ok=True)
        month = old[0][1][:7]
        target = ARCHIVE / f"chat-{month}.md"
        with target.open("a", encoding="utf-8") as fh:
            fh.write(("\n\n" if target.stat().st_size else f"# Архив чата, {month}\n\n") + render(old) + "\n")

    README.write_text(head + MARK + "\n\n" + render(keep) + "\n", encoding="utf-8")
    print(f"в чате {len(keep)} сообщений, в архив ушло {len(old)}")


if __name__ == "__main__":
    main()
