#!/usr/bin/env python3
"""Публикация вики одной командой.

    python3 tools/publish.py                      # только пересборка индексов
    python3 tools/publish.py --ideas /путь/ideas.html --notes /путь/release-notes.md

Порядок важен: страницы → навигация → поиск → llms и zip → аудит → дрейф
против репозитория (--repo). Забыть шаг нельзя: страница без записи в навигации
не видна, без записи в поиске не находится, а аудит ловит битые ссылки и
расхождения markdown/HTML.
"""

import argparse
import pathlib
import subprocess
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
PYTHON = sys.executable


def run(*args: str) -> str:
    result = subprocess.run([PYTHON, *args], cwd=ROOT, capture_output=True, text=True)
    if result.returncode != 0:
        print(f"✗ {' '.join(args)}\n{result.stdout}{result.stderr}")
        sys.exit(1)
    out = (result.stdout or "").strip()
    print(f"✓ {' '.join(pathlib.Path(a).name for a in args if a.endswith('.py'))}:")
    for line in out.splitlines() or ["готово"]:
        print("   " + line)
    return out


def soft(*args: str) -> bool:
    """Шаг, который не валит публикацию: дрейф в чужом файле — не повод не пускать вики."""
    result = subprocess.run([PYTHON, *args], cwd=ROOT, capture_output=True, text=True)
    for line in (result.stdout + result.stderr).strip().splitlines():
        print("   " + line)
    if result.returncode != 0:
        print("! дрейф: числа выше расходятся — правим FACTS.md или страницу")
        return False
    return True


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--ideas", help="HTML-журнал агента идей")
    ap.add_argument("--notes", help="docs/release-notes.md")
    ap.add_argument("--facts", help="FACTS.md")
    ap.add_argument("--repo", help="клон ветки zephyron: сверить числа с файлами")
    ap.add_argument("--skip-llms", action="store_true")
    a = ap.parse_args()

    if a.ideas:
        run("tools/build_ideas_page.py", a.ideas)
    if a.notes:
        run("tools/build_changelog_page.py", a.notes)
    if a.facts:
        facts = ["tools/build_facts_page.py", a.facts]
        if a.repo:
            facts.append(a.repo)
        run(*facts)
    run("tools/wiki_nav.py")
    run("tools/build_search_index.py")
    if not a.skip_llms:
        run("tools/build_llms.py")
    run("tools/wiki_audit.py")
    if a.repo:
        drift = ["tools/wiki_drift.py", "--repo", a.repo]
        if a.facts:
            drift += ["--facts", a.facts]
        soft(*drift)

    pages = len([p for p in ROOT.glob("*.html") if p.name != "404.html"])
    print(f"\nстраниц в вики: {pages}. Дальше — git add -A и push в gh-pages.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
