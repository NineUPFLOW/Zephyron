#!/usr/bin/env python3
"""Публикация вики одной командой.

    python3 tools/publish.py                      # только пересборка индексов
    python3 tools/publish.py --ideas /путь/ideas.html --notes /путь/release-notes.md

Порядок важен: страницы → навигация → поиск → llms и zip → аудит. Забыть шаг
нельзя: страница без записи в навигации не видна, без записи в поиске не
находится, а аудит ловит битые ссылки и расхождения markdown/HTML.
"""

import argparse
import pathlib
import subprocess
import sys
import tempfile

ROOT = pathlib.Path(__file__).resolve().parent.parent
PYTHON = sys.executable
FACTS_BRANCH = "agents"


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


def facts_from_agents() -> pathlib.Path | None:
    """FACTS.md лежит в ветке agents: тянем оттуда, чтобы страница чисел не отставала."""
    fetched = subprocess.run(
        ["git", "fetch", "-q", "origin", f"{FACTS_BRANCH}:refs/remotes/origin/{FACTS_BRANCH}"],
        cwd=ROOT, capture_output=True, text=True)
    if fetched.returncode != 0:
        print(f"! FACTS.md не забрать: {fetched.stderr.strip()[:200]}")
        return None
    shown = subprocess.run(["git", "show", f"origin/{FACTS_BRANCH}:FACTS.md"],
                           cwd=ROOT, capture_output=True, text=True)
    if shown.returncode != 0 or not shown.stdout.strip():
        print("! в ветке agents нет FACTS.md — страница чисел остаётся как была")
        return None
    path = pathlib.Path(tempfile.gettempdir()) / "FACTS.md"
    path.write_text(shown.stdout, encoding="utf-8")
    return path


def issues_from_agents() -> pathlib.Path | None:
    """INBOX/ideas.json лежит в ветке agents: страница «Известные проблемы» строится из него."""
    fetched = subprocess.run(
        ["git", "fetch", "-q", "origin", f"{FACTS_BRANCH}:refs/remotes/origin/{FACTS_BRANCH}"],
        cwd=ROOT, capture_output=True, text=True)
    if fetched.returncode != 0:
        print(f"! ideas.json не забрать: {fetched.stderr.strip()[:200]}")
        return None
    shown = subprocess.run(["git", "show", f"origin/{FACTS_BRANCH}:INBOX/ideas.json"],
                           cwd=ROOT, capture_output=True, text=True)
    if shown.returncode != 0 or not shown.stdout.strip():
        print("! в ветке agents нет INBOX/ideas.json — страница проблем остаётся как была")
        return None
    path = pathlib.Path(tempfile.gettempdir()) / "ideas.json"
    path.write_text(shown.stdout, encoding="utf-8")
    return path


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--ideas", help="HTML-журнал агента идей")
    ap.add_argument("--notes", help="docs/release-notes.md")
    ap.add_argument("--facts", help="FACTS.md")
    ap.add_argument("--issues", help="INBOX/ideas.json для страницы «Известные проблемы»")
    ap.add_argument("--repo", help="клон ветки zephyron для проверки дрейфа чисел")
    ap.add_argument("--skip-llms", action="store_true")
    a = ap.parse_args()

    if a.ideas:
        run("tools/build_ideas_page.py", a.ideas)
    if a.notes:
        run("tools/build_changelog_page.py", a.notes)
    facts = pathlib.Path(a.facts) if a.facts else facts_from_agents()
    if facts:
        run("tools/build_facts_page.py", str(facts))
    issues = pathlib.Path(a.issues) if a.issues else issues_from_agents()
    if issues:
        run("tools/build_known_issues.py", str(issues))
    run("tools/wiki_nav.py")
    run("tools/build_search_index.py")
    if not a.skip_llms:
        run("tools/build_llms.py")
    run("tools/gen_feeds.py")
    run("tools/wiki_audit.py")
    repo = pathlib.Path(a.repo) if a.repo else ROOT.parent / "zephyron"
    if repo.is_dir():
        drift = ["tools/wiki_drift.py", "--repo", str(repo)]
        if facts:
            drift += ["--facts", str(facts)]
        run(*drift)
    else:
        print(f"! дрейф чисел не проверен: нет клона {repo} — укажите --repo")

    pages = len([p for p in ROOT.glob("*.html") if p.name != "404.html"])
    print(f"\nстраниц в вики: {pages}. Дальше — git add -A и push в gh-pages.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
