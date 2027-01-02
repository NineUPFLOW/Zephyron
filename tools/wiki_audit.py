#!/usr/bin/env python3
"""Deterministic checks for the Zephyron wiki (gh-pages branch, prebuilt Quartz output).

The wiki is served as static HTML: there is no Quartz source tree here, so every
check reads the published files. Run from the repository root:

    python3 tools/wiki_audit.py [--root .]

Exit code 0 - no findings, 1 - findings printed. Nothing is ever modified.
"""
from __future__ import annotations

import argparse
import re
import sys
from collections import defaultdict
from html import unescape
from pathlib import Path
from urllib.parse import unquote, urlparse

# example.com is the reserved domain used on purpose in config examples, so it is not a placeholder here.
PLACEHOLDERS = ("lorem ipsum", "TODO", "FIXME", "вставить текст")
Screenshot_hints = re.compile(r"на скриншот|скриншот[а-я]* (программы|вкладки|экрана)|скриншоты (программы|ниже|выше)", re.I)


def strip_tags(s: str) -> str:
    return unescape(re.sub(r"<[^>]+>", "", s)).strip()


def local_target(href: str) -> str | None:
    href = href.strip()
    if not href or href.startswith(("#", "mailto:", "tel:", "javascript:")):
        return None
    parsed = urlparse(href)
    if parsed.scheme or parsed.netloc:
        return None
    return unquote(parsed.path).lstrip("/")


def audit(root: Path) -> list[str]:
    problems: list[str] = []
    # 404.html is Quartz's own page with absolute /Zephyron/ paths, not wiki content.
    pages = sorted(p for p in root.glob("*.html") if p.name != "404.html")
    if not pages:
        return ["нет ни одной страницы *.html в корне"]

    for page in pages:
        html = page.read_text(encoding="utf-8")
        name = page.name

        if "<h1" not in html:
            problems.append(f"{name}: нет заголовка h1")
        title = re.search(r"<title>(.*?)</title>", html, re.S)
        if not title or not strip_tags(title.group(1)):
            problems.append(f"{name}: пустой <title>")

        art = re.search(r"<article[^>]*>(.*?)</article>", html, re.S)
        body = art.group(1) if art else ""
        words = len(re.findall(r"[А-Яа-яЁёA-Za-z]{2,}", strip_tags(body)))
        if words < 100:
            problems.append(f"{name}: мало текста ({words} слов)")

        for href in re.findall(r'href="([^"]+)"', html):
            target = local_target(href)
            if not target or target.startswith("img/"):
                continue
            candidates = [target, target + ".html", target.rstrip("/") + "/index.html"]
            if not any((root / c).exists() for c in candidates):
                problems.append(f"{name}: битая ссылка {href}")

        for src in re.findall(r'<img[^>]+src="([^"]+)"', html):
            target = local_target(src)
            if target and not (root / target).exists():
                problems.append(f"{name}: нет картинки {src}")

        if 'data-donate' not in html:
            problems.append(f"{name}: в подвале нет кнопки поддержки")
        if 'id="theme-picker-menu"' not in html:
            problems.append(f"{name}: нет меню тем")

        text = strip_tags(body)
        for word in PLACEHOLDERS:
            if word.lower() in text.lower():
                problems.append(f"{name}: в тексте заглушка «{word}»")
        for m in Screenshot_hints.finditer(text):
            problems.append(f"{name}: текст ссылается на скриншот — «{text[max(0, m.start() - 30):m.end() + 30].strip()}»")

    md_dir = root / "markdown"
    if not md_dir.is_dir():
        problems.append("нет папки markdown — кнопки «Markdown» и архив отдают 404")
    else:
        md_files = sorted(md_dir.glob("*.md"))
        stems = {p.stem for p in md_files}
        for page in pages:
            stem = "index" if page.name == "index.html" else page.stem
            if stem not in stems:
                problems.append(f"markdown: нет копии для {page.name} ({stem}.md)")
        for md in md_files:
            text = md.read_text(encoding="utf-8")
            if md.name != "index.md" and not re.search(r"^#\s", text, re.M):
                problems.append(f"markdown/{md.name}: нет заголовка h1")
            if text.count("```") % 2:
                problems.append(f"markdown/{md.name}: незакрытый блок кода")
            for href in re.findall(r"\]\(([^)]+)\)", text):
                target = local_target(href)
                if not target or target.startswith("img/"):
                    if target and not (root / target).exists():
                        problems.append(f"markdown/{md.name}: нет картинки {href}")
                    continue
                if not (md_dir / (target + ".md")).exists() and not (root / target).exists():
                    problems.append(f"markdown/{md.name}: битая ссылка {href}")

    # «Обратные ссылки» в готовом HTML статичны: блок обязан совпадать с ссылками из статей.
    titles: dict[str, str] = {}
    for page in pages:
        stem = "index" if page.name == "index.html" else page.stem
        head = re.search(r'<h1 class="article-title">([^<]*)</h1>', page.read_text(encoding="utf-8"))
        titles[stem] = head.group(1).strip() if head else stem

    incoming: dict[str, set[str]] = defaultdict(set)
    for page in pages:
        stem = "index" if page.name == "index.html" else page.stem
        art = re.search(r"<article[^>]*>(.*?)</article>", page.read_text(encoding="utf-8"), re.S)
        for href in re.findall(r'href="\./([^"#]*)"', art.group(1) if art else ""):
            incoming[href or "index"].add(stem)

    for page in pages:
        stem = "index" if page.name == "index.html" else page.stem
        html = page.read_text(encoding="utf-8")
        block = re.search(r'<div class="backlinks">.*?<ul id="list-2" class="overflow">(.*?)</ul>', html, re.S)
        if not block:
            problems.append(f"{page.name}: нет блока «Обратные ссылки»")
            continue
        got = [g or "index" for g in re.findall(r'<li><a href="\./([^"]*)" class="internal">', block.group(1))]
        want = sorted((s for s in incoming.get(stem, ()) if s != stem), key=lambda s: titles.get(s, s))
        if got != want:
            missing = [s for s in want if s not in got]
            extra = [s for s in got if s not in want]
            problems.append(
                f"{page.name}: обратные ссылки расходятся со статьями — не хватает {missing}, лишние {extra}"
            )

    css = (root / "index.css")
    if css.exists():
        text = css.read_text(encoding="utf-8")
        if "--tp-wall" not in text:
            problems.append("index.css: пропал блок фонов тем")
    else:
        problems.append("index.css отсутствует")
    js = (root / "prescript.js")
    if js.exists():
        text = js.read_text(encoding="utf-8")
        if "zd-overlay" not in text:
            problems.append("prescript.js: пропало окно поддержки")
    else:
        problems.append("prescript.js отсутствует")
    return problems


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--root", default=".", help="корень выложенного сайта (ветка gh-pages)")
    args = ap.parse_args()
    root = Path(args.root).resolve()
    problems = audit(root)
    if not problems:
        print("проверка вики: замечаний нет")
        return 0
    by_page: dict[str, list[str]] = defaultdict(list)
    for p in problems:
        by_page[p.split(":", 1)[0]].append(p)
    for key in sorted(by_page):
        print(f"\n{key}:")
        for item in by_page[key]:
            print("  -", item.split(":", 1)[1].strip())
    print(f"\nвсего замечаний: {len(problems)}")
    return 1


if __name__ == "__main__":
    sys.exit(main())
