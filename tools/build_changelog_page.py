#!/usr/bin/env python3
"""Собирает страницу «История версий» из docs/release-notes.md.

    python3 tools/build_changelog_page.py /путь/release-notes.md

Заметки о выпусках живут в репозитории кода; страница повторяет их слово в слово,
меняется только разметка — чтобы не было двух правд о том, что вышло.
"""

import html
import pathlib
import re
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import page_shell  # noqa: E402

SLUG = "История-версий"
VERSION = re.compile(r"^\d+\.\d+\.\d+$")


def inline(text: str) -> str:
    text = html.escape(text)
    text = re.sub(r"\*\*(.+?)\*\*", r"<strong>\1</strong>", text)
    return re.sub(r"`([^`]+)`", r"<code>\1</code>", text)


def parse(md: str) -> list[dict]:
    versions: list[dict] = []
    current: dict | None = None
    block: list[str] = []
    kind = "p"

    def flush() -> None:
        nonlocal block
        if current is not None and block:
            current["blocks"].append((kind, [inline(x) for x in block]))
        block = []

    for line in md.splitlines():
        stripped = line.strip()
        if stripped.startswith("## "):
            flush()
            title = stripped[3:].strip()
            if VERSION.match(title):
                current = {"version": title, "blocks": []}
                versions.append(current)
                kind = "p"
            else:
                kind = "h3"
                block = [title]
                flush()
            continue
        if stripped.startswith("### "):
            flush()
            kind = "h3"
            block = [stripped[4:].strip()]
            flush()
            kind = "p"
            continue
        if stripped.startswith("# "):
            flush()
            continue
        if stripped.startswith("- "):
            if kind != "ul":
                flush()
                kind = "ul"
            block.append(stripped[2:].strip())
            continue
        if not stripped:
            flush()
            kind = "p"
            continue
        if kind == "ul":
            block[-1] += " " + stripped
        else:
            block.append(stripped)
    flush()
    return versions


def render(versions: list[dict]) -> tuple[str, list[tuple[str, str]]]:
    out = ['<p><a href="./" class="internal alias" data-slug="index">← Оглавление</a></p>',
           '<h1 id="история-версий">История версий</h1>',
           f'<p>Что менялось от выпуска к выпуску — {len(versions)} версий, '
           'от свежей к первой. Текст тот же, что в заметках о выпусках репозитория: '
           'страница собирается из них, а не пересказывает.</p>']
    toc = []
    for v in versions:
        anchor = "v" + v["version"].replace(".", "-")
        toc.append((anchor, v["version"]))
        out.append(f'<h2 id="{anchor}">{v["version"]}</h2>')
        for kind, items in v["blocks"]:
            if kind == "h3":
                out.append(f"<h3>{items[0]}</h3>")
            elif kind == "ul":
                out.append("<ul>" + "".join(f"<li>{x}</li>" for x in items) + "</ul>")
            else:
                out.append("<p>" + " ".join(items) + "</p>")
    return "\n".join(out), toc


def markdown(versions: list[dict]) -> str:
    lines = ["# История версий", ""]
    for v in versions:
        lines += [f"## {v['version']}", ""]
        for kind, items in v["blocks"]:
            if kind == "h3":
                lines += [f"### {items[0]}", ""]
            elif kind == "ul":
                lines += [f"- {x}" for x in items] + [""]
            else:
                lines += [" ".join(items), ""]
    return "\n".join(lines)


def main() -> int:
    src = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else "/tmp/release-notes.md")
    versions = parse(src.read_text(encoding="utf-8"))
    if not versions:
        sys.exit("в заметках не нашлось ни одной версии")
    article, toc = render(versions)
    size = page_shell.write("История версий", SLUG, article, toc, minutes=len(versions) * 2,
                            markdown=markdown(versions))
    print(f"версий: {len(versions)} ({versions[0]['version']} → {versions[-1]['version']}), "
          f"страница {size} байт")
    return 0


if __name__ == "__main__":
    sys.exit(main())
