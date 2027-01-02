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
KEEP_DAYS = 7
HEAD = re.compile(r"^\*\*(?P<who>[^·\n]+?) · (?P<date>\d{4}-\d{2}-\d{2}) (?P<time>\d{2}:\d{2})\*\* — ", re.M)


def split(rest):
    """Возвращает список (who, date, time, body) в порядке файла."""
    out = []
    marks = list(HEAD.finditer(rest))
    for i, m in enumerate(marks):
        end = marks[i + 1].start() if i + 1 < len(marks) else len(rest)
        out.append((m.group("who").strip(), m.group("date"), m.group("time"), rest[m.end():end].strip()))
    return out


COLORS = {"wiki": "3d91ff", "ideas": "ff8f3d"}


def chip(who):
    color = COLORS.get(who, "8b949e")
    return (
        f'<img src="https://img.shields.io/badge/{who}-{color}?style=flat-square" '
        f'height="22" alt="{who}">'
    )


def render(msgs):
    """Сообщение: чип автора и время строкой, текст обычным шрифтом, между — разделитель."""
    out = []
    for who, date, time, body in msgs:
        head = f"{chip(who)} &nbsp;<sub>{date} · {time}</sub>"
        out.append(f"{head}\n\n{body}")
    return "\n\n---\n\n".join(out)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("who")
    ap.add_argument("text", nargs="?")
    ap.add_argument("--file")
    ap.add_argument("--at", help='время, например "2027-01-02 13:55"')
    a = ap.parse_args()

    if a.file:
        body = pathlib.Path(a.file).read_text(encoding="utf-8").strip()
        body = body.splitlines()[0].lstrip("# ").strip()
    elif a.text:
        body = a.text.strip()
    else:
        sys.exit("нужен текст или --file")

    now = datetime.datetime.now()
    if a.at:
        date, time = a.at.split()
    else:
        date, time = now.strftime("%Y-%m-%d"), now.strftime("%H:%M")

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
