#!/usr/bin/env python3
"""Пересобирает машинные выгрузки вики из папки markdown/.

    python3 tools/build_llms.py [--root .]

Пишет два файла в корне выложенного сайта:
    llms-full.txt       — все статьи одним текстом, YAML-заголовки сняты;
    zephyron-wiki-md.zip — архив markdown/ под именем zephyron-wiki/ плюс README.txt.

Запускать после любой правки markdown/*.md, иначе выгрузки расходятся со страницами.
"""
from __future__ import annotations

import argparse
import datetime
import re
import zipfile
from pathlib import Path

SOURCE = "https://nineupflow.github.io/Zephyron/"
PROJECT = "https://github.com/NineUPFLOW/Zephyron"

INDEX_README = """Zephyron Wiki — исходные тексты статей (Markdown)
Собрано: {date}
Источник: {source}
Проект: {project}

Файлы: <slug>.md с YAML-заголовком (title, tags).
index.md — главная страница со списком статей.
"""


def split_front_matter(text: str) -> tuple[str, dict[str, str]]:
    meta: dict[str, str] = {}
    if not text.startswith("---\n"):
        return text, meta
    end = text.find("\n---\n", 3)
    if end == -1:
        return text, meta
    for line in text[4:end].splitlines():
        if ":" in line:
            key, value = line.split(":", 1)
            meta[key.strip()] = value.strip().strip('"')
    return text[end + 5 :].lstrip("\n"), meta


def ordered(md_dir: Path) -> list[Path]:
    files = sorted(md_dir.glob("*.md"), key=lambda p: p.name.lower())
    index = [p for p in files if p.name == "index.md"]
    return index + [p for p in files if p.name != "index.md"]


def build_corpus(md_dir: Path, date: str) -> str:
    parts = [
        "# Zephyron Wiki — полный корпус статей одним файлом",
        "",
        f"Источник: {SOURCE} · собрано {date}",
        f"Статей: {len(list(md_dir.glob('*.md')))}. Разметка Markdown, YAML-заголовки сняты.",
        f"Каждая статья сверена с кодом проекта: {PROJECT}",
        "",
        "---",
        "",
    ]
    for path in ordered(md_dir):
        body, meta = split_front_matter(path.read_text(encoding="utf-8"))
        title = meta.get("title") or re.sub(r"^#\s*", "", body.splitlines()[0]).strip()
        parts.append(f"# {title}")
        parts.append("")
        parts.append(f"<!-- file: {path.name} -->")
        parts.append("")
        parts.append(body.rstrip("\n"))
        parts.append("")
        parts.append("---")
        parts.append("")
    # последний разделитель относится к предыдущей статье — снимаем
    parts = parts[:-2] if parts[-2:] == ["---", ""] else parts
    return "\n".join(parts).rstrip("\n") + "\n"


def build_zip(md_dir: Path, target: Path, date: str) -> None:
    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as zf:
        for path in ordered(md_dir):
            zf.write(path, f"zephyron-wiki/{path.name}")
        zf.writestr(
            "zephyron-wiki/README.txt",
            INDEX_README.format(date=date, source=SOURCE, project=PROJECT),
        )


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--root", default=".", help="корень выложенного сайта (ветка gh-pages)")
    args = ap.parse_args()
    root = Path(args.root).resolve()
    md_dir = root / "markdown"
    if not md_dir.is_dir():
        print(f"нет папки {md_dir}")
        return 1
    date = datetime.date.today().isoformat()
    corpus = build_corpus(md_dir, date)
    (root / "llms-full.txt").write_text(corpus, encoding="utf-8")
    build_zip(md_dir, root / "zephyron-wiki-md.zip", date)
    print(f"llms-full.txt: {len(corpus)} символов, статей {len(list(md_dir.glob('*.md')))}")
    print(f"zephyron-wiki-md.zip: {(root / 'zephyron-wiki-md.zip').stat().st_size} байт")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
