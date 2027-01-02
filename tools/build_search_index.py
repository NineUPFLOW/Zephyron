#!/usr/bin/env python3
"""Дописывает в static/contentIndex.json страницы, которых там нет.

Поиск на сайте читает этот файл: страница, которой в нём нет, не находится
поиском, хотя открывается по прямой ссылке. Существующие записи не трогаем —
их собрал Quartz, и текст там из исходного markdown.
"""

import html
import json
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
INDEX = ROOT / "static" / "contentIndex.json"


def text_of(article: str) -> str:
    body = re.sub(r"<(script|style)[^>]*>.*?</\1>", " ", article, flags=re.S)
    body = re.sub(r"</(p|h[1-6]|li|div|tr)>", "\n", body)
    body = re.sub(r"<br\s*/?>", "\n", body)
    body = re.sub(r"<[^>]+>", " ", body)
    body = html.unescape(body)
    lines = [re.sub(r"\s+", " ", line).strip() for line in body.splitlines()]
    return "\n".join(line for line in lines if line)


def page_entry(path: pathlib.Path) -> dict | None:
    raw = path.read_text(encoding="utf-8")
    article = re.search(r'<article class="popover-hint">(.*?)</article>', raw, re.S)
    title = re.search(r'<h1 class="article-title">(.*?)</h1>', raw, re.S)
    if not article or not title:
        return None
    links = sorted({href[2:].split("#")[0] for href in re.findall(r'href="\./([^"]+)"', article.group(1))
                    if href[2:].split("#")[0]})
    return {
        "slug": path.stem,
        "filePath": f"{path.stem}.md",
        "title": html.unescape(re.sub(r"<[^>]+>", "", title.group(1))).strip(),
        "links": links,
        "tags": [],
        "content": text_of(article.group(1)),
    }


def main() -> int:
    index = json.loads(INDEX.read_text(encoding="utf-8")) if INDEX.exists() else {}
    pages = sorted(p for p in ROOT.glob("*.html") if p.name != "404.html")
    added, refreshed = [], []
    for path in pages:
        entry = page_entry(path)
        if not entry:
            continue
        old = index.get(entry["slug"])
        if old is None:
            index[entry["slug"]] = entry
            added.append(entry["slug"])
        elif old.get("title") != entry["title"]:
            old["title"] = entry["title"]
            refreshed.append(entry["slug"])
    INDEX.write_text(json.dumps(index, ensure_ascii=False, sort_keys=True, separators=(",", ":")),
                     encoding="utf-8")
    print(f"страниц {len(pages)}, в индексе {len(index)}; добавлено: {added or '—'}; "
          f"заголовки обновлены: {refreshed or '—'}")
    missing = [p.stem for p in pages if p.stem not in index]
    if missing:
        print("всё ещё нет в индексе:", missing)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
