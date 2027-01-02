#!/usr/bin/env python3
"""Страница «Числа проекта» из FACTS.md.

    python3 tools/build_facts_page.py /путь/FACTS.md

Один источник правды: таблица и примечания переносятся как есть. Если число
поменялось в FACTS.md, страница меняется вместе с ним — расходиться им негде.
"""

import html
import pathlib
import re
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import page_shell  # noqa: E402

SLUG = "Числа-проекта"


def inline(text: str) -> str:
    text = html.escape(text)
    text = re.sub(r"\*\*(.+?)\*\*", r"<strong>\1</strong>", text)
    return re.sub(r"`([^`]+)`", r"<code>\1</code>", text)


def parse(md: str) -> tuple[list[list[str]], list[str]]:
    rows, notes, in_table = [], [], False
    for line in md.splitlines():
        stripped = line.strip()
        if stripped.startswith("|"):
            cells = [c.strip() for c in stripped.strip("|").split("|")]
            if all(set(c) <= set("-: ") for c in cells):
                continue
            rows.append(cells)
            in_table = True
            continue
        if stripped.startswith("#") or not stripped:
            in_table = False
            continue
        if not in_table and not stripped.startswith("Источник правды") and not stripped.startswith("Нет данных"):
            notes.append(stripped)
    return rows, notes


def render(rows: list[list[str]], notes: list[str]) -> tuple[str, list[tuple[str, str]]]:
    head, *body = rows
    out = ['<p><a href="./" class="internal alias" data-slug="index">← Оглавление</a></p>',
           '<h1 id="числа-проекта">Числа проекта</h1>',
           '<p>Цифры, на которые опирается вики. Каждая взята из файла репозитория, '
           'а не из памяти: у каждой в таблице указано, откуда она. '
           'Страница собирается из <code>FACTS.md</code> — расходиться им негде.</p>',
           '<table><thead><tr>' + "".join(f"<th>{inline(c)}</th>" for c in head) + "</tr></thead><tbody>"]
    for row in body:
        out.append("<tr>" + "".join(f"<td>{inline(c)}</td>" for c in row) + "</tr>")
    out.append("</tbody></table>")
    for note in notes:
        out.append(f"<p>{inline(note)}</p>")
    return "\n".join(out), [("числа-проекта", "Числа проекта")]


def markdown(rows: list[list[str]], notes: list[str]) -> str:
    lines = ["# Числа проекта", ""]
    head, *body = rows
    lines += ["| " + " | ".join(head) + " |", "| " + " | ".join("---" for _ in head) + " |"]
    lines += ["| " + " | ".join(r) + " |" for r in body]
    lines += [""] + notes
    return "\n".join(lines)


def actual_counts() -> dict[str, int]:
    """Что на сайте на самом деле — чтобы отставший FACTS было видно, а не слышно."""
    root = pathlib.Path(__file__).resolve().parent.parent
    pages = len([p for p in root.glob("*.html") if p.name != "404.html"])
    index = (root / "index.html").read_text(encoding="utf-8")
    sections = len(re.findall(r'<a class="zrow" href="#', index))
    return {"статей": pages, "разделов": sections}


def check(rows: list[list[str]]) -> list[str]:
    real, warns = actual_counts(), []
    for row in rows[1:]:
        what = row[0].lower()
        for key, value in real.items():
            if key[:-2] in what or key in what:
                try:
                    stated = int(re.sub(r"\D", "", row[1]) or 0)
                except ValueError:
                    continue
                if stated and stated != value:
                    warns.append(f"FACTS: {row[0]} — {stated}, а на сайте {value}")
                    row[1] = f"{row[1]} (на сайте сейчас {value})"
    return warns


def main() -> int:
    src = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else "/tmp/FACTS.md")
    rows, notes = parse(src.read_text(encoding="utf-8"))
    for warn in check(rows):
        print("! " + warn)
    if not rows:
        sys.exit("в FACTS.md не нашлось таблицы")
    article, toc = render(rows, notes)
    size = page_shell.write("Числа проекта", SLUG, article, toc, minutes=2, markdown=markdown(rows, notes))
    print(f"строк таблицы: {len(rows) - 1}, примечаний: {len(notes)}, страница {size} байт")
    return 0


if __name__ == "__main__":
    sys.exit(main())
