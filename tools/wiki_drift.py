#!/usr/bin/env python3
"""Аудит дрейфа: числа на сайте и в FACTS.md против файлов репозитория.

    python3 tools/wiki_drift.py --repo ../zephyron
    python3 tools/wiki_drift.py --repo ../zephyron --facts ../zephyron/FACTS.md

Каждое расхождение печатается с файлом и строкой — видно, что именно править,
а не «где-то в вики не то число». Код возврата 2 — дрейф есть, 0 — сходится.
"""

import argparse
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent


def lines_of(path: pathlib.Path):
    return path.read_text(encoding="utf-8").splitlines()


def find(path: pathlib.Path, pattern: str):
    """Первое совпадение шаблона: (номер строки, строка, группа)."""
    for number, line in enumerate(lines_of(path), 1):
        m = re.search(pattern, line)
        if m:
            return number, line.strip(), m.group(1).strip()
    return None


def facts_table(path: pathlib.Path) -> dict:
    """Строки таблицы FACTS.md: ключ в нижнем регистре → (значение, номер строки)."""
    rows = {}
    for number, line in enumerate(lines_of(path), 1):
        stripped = line.strip()
        if not stripped.startswith("|"):
            continue
        cells = [c.strip() for c in stripped.strip("|").split("|")]
        if len(cells) < 2 or all(set(c) <= set("-: ") for c in cells):
            continue
        rows.setdefault(cells[0].lower(), (cells[1], number))
    return rows


def count(path: pathlib.Path, pattern: str):
    """Число строк по шаблону: (сколько, первая строка, последняя строка)."""
    hits = [(n, line.strip()) for n, line in enumerate(lines_of(path), 1)
            if re.match(pattern, line)]
    if not hits:
        return 0, None, None
    return len(hits), hits[0], hits[-1]


def site_counts() -> tuple[int, int]:
    pages = len([p for p in ROOT.glob("*.html") if p.name != "404.html"])
    index = (ROOT / "index.html").read_text(encoding="utf-8")
    return pages, len(re.findall(r'<a class="zrow" href="#', index))


def stated(value: str):
    m = re.match(r"\s*(\d+)", value)
    return int(m.group(1)) if m else None


def repo_numbers(repo: pathlib.Path) -> dict:
    """Числа из клона zephyron: ключ в нижнем регистре → (сколько, откуда).

    Только то, что считается однозначно: пронумерованные разделы, разделы,
    файлы. Методики вроде «прогон тестов» сюда не годятся — их сверяют руками.
    """
    numbers = {}
    ideas = repo / "docs/ideas.md"
    if ideas.exists():
        numbers["идей"] = (count(ideas, r"##\s+\d+\.")[0], "docs/ideas.md")
    roadmap = repo / "docs/roadmap.md"
    if roadmap.exists():
        numbers["пунктов"] = (count(roadmap, r"##\s+")[0], "docs/roadmap.md")
    config = repo / "config"
    if config.is_dir():
        numbers["пресет"] = (len([p for p in config.glob("*") if p.is_file()]), "config/")
    themes = repo / "themes"
    if themes.is_dir():
        numbers["тем"] = (len(list(themes.glob("*/theme.json"))), "themes/*/theme.json")
    return numbers


def check_version(repo: pathlib.Path, facts: dict, report: list) -> None:
    props = repo / "Directory.Build.props"
    found = find(props, r"<Version>([^<]+)</Version>") if props.exists() else None
    if not found:
        report.append(("?", "версия", f"{props} не найден — сверить нечем"))
        return
    number, _, version = found
    where = f"Directory.Build.props:{number}"
    row = facts.get("версия")
    if row and row[0] != version:
        report.append(("✗", "версия",
                       f"FACTS.md:{row[1]} — «{row[0]}», а {where} — «{version}»"))
    else:
        report.append(("✓", "версия", f"{version} ({where})"))
    page = ROOT / "Дорожная-карта-и-релизы.html"
    if page.exists():
        claim = re.search(r"Последний выпуск:\s*([0-9.]+)", page.read_text(encoding="utf-8"))
        if claim and claim.group(1) != version:
            report.append(("✗", "последний выпуск на сайте",
                           f"Дорожная-карта-и-релизы.html — «{claim.group(1)}», "
                           f"а {where} — «{version}»"))


def check_notes(repo: pathlib.Path, facts: dict, report: list) -> None:
    notes = repo / "docs/release-notes.md"
    found = find(notes, r"^##\s+(\d+\.\d+\.\d+)") if notes.exists() else None
    if not found:
        report.append(("?", "заметки о выпусках", f"{notes} не найден — сверить нечем"))
        return
    number, _, latest = found
    row = facts.get("версия")
    if row and row[0] != latest:
        report.append(("✗", "свежий выпуск",
                       f"FACTS.md:{row[1]} — «{row[0]}», а docs/release-notes.md:{number} — "
                       f"«{latest}»"))
    else:
        report.append(("✓", "свежий выпуск", f"{latest} (docs/release-notes.md:{number})"))


def check_list(repo: pathlib.Path, facts: dict, report: list, key: str,
               rel: str, pattern: str) -> None:
    path = repo / rel
    row = facts.get(key)
    if not path.exists() or not row:
        report.append(("?", key, f"{rel} или строка FACTS не найдены"))
        return
    total, first, last = count(path, pattern)
    where = f"{rel}:{first[0]}–{last[0]}" if first else rel
    if stated(row[0]) != total:
        report.append(("✗", key, f"FACTS.md:{row[1]} — «{row[0]}», а в {rel} {total} "
                                 f"({where})"))
    else:
        report.append(("✓", key, f"{total} ({where})"))


def check_files(repo: pathlib.Path, facts: dict, report: list, key: str,
                rel: str, pattern: str, note: str) -> None:
    row = facts.get(key)
    folder = repo / rel
    if not folder.exists() or not row:
        report.append(("?", key, f"{rel} или строка FACTS не найдены"))
        return
    total = (len(list(folder.glob(pattern))) if "/" in pattern
             else len([p for p in folder.glob(pattern) if p.is_file()]))
    if stated(row[0]) != total:
        report.append(("✗", key, f"FACTS.md:{row[1]} — «{row[0]}», а в {rel} {total} "
                                 f"({note})"))
    else:
        report.append(("✓", key, f"{total} ({rel}, {note})"))


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--repo", required=True, help="клон ветки zephyron")
    ap.add_argument("--facts", help="FACTS.md (по умолчанию <repo>/FACTS.md)")
    a = ap.parse_args()

    repo = pathlib.Path(a.repo).resolve()
    if not repo.is_dir():
        sys.exit(f"нет каталога {repo}")
    facts_path = pathlib.Path(a.facts) if a.facts else repo / "FACTS.md"
    facts = facts_table(facts_path) if facts_path.exists() else {}
    if not facts:
        print(f"! {facts_path} не найден или в нём нет таблицы — проверяю только сайт")

    report: list = []
    check_version(repo, facts, report)
    check_notes(repo, facts, report)
    check_list(repo, facts, report, "идей в `docs/ideas.md`", "docs/ideas.md", r"##\s+\d+\.")
    check_list(repo, facts, report, "пунктов в `docs/roadmap.md`", "docs/roadmap.md", r"##\s+")
    check_files(repo, facts, report, "пресеты", "config", "*",
                "файлов в корне")
    check_files(repo, facts, report, "темы окна", "themes", "*/theme.json", "файлов theme.json")

    pages, sections = site_counts()
    for key, actual in (("статей в вики", pages), ("разделов в вики", sections)):
        row = facts.get(key)
        if not row:
            report.append(("?", key, "строки в FACTS.md нет"))
        elif stated(row[0]) != actual:
            report.append(("✗", key, f"FACTS.md:{row[1]} — «{row[0]}», а на сайте {actual}"))
        else:
            report.append(("✓", key, f"{actual} (сборка gh-pages)"))

    bad = [r for r in report if r[0] in "✗?"]
    for mark, what, text in report:
        print(f"{mark} {what}: {text}")
    print(f"\nпроверок {len(report)}, расхождений {len(bad)}")
    return 2 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
