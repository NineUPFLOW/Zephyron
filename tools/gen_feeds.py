#!/usr/bin/env python3
"""Пересобирает sitemap.xml и index.xml из самих страниц.

Карта сайта и RSS — такие же выходные файлы, как навигация: если их не
пересобирать, новые статьи в них не попадают, а поисковики и читалки видят
устаревшую вики. Даты берутся из <time datetime> страницы.

Запуск: python3 tools/gen_feeds.py [--check]
  --check  только сравнить, ничего не писать (код возврата 1 при расхождении)
"""

from __future__ import annotations

import argparse
import sys
from pathlib import Path
from xml.sax.saxutils import escape

sys.path.insert(0, str(Path(__file__).resolve().parent))

import wiki_nav

SOURCE = "https://nineupflow.github.io/Zephyron/"
RSS_ITEMS = 20


def sitemap_xml(pages: dict[str, dict]) -> str:
    urls = [f"{SOURCE}", f"{SOURCE}index"]
    for slug in sorted(pages):
        urls.append(f"{SOURCE}{slug}")
    lines = ['<?xml version="1.0" encoding="UTF-8"?>',
             '<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">']
    for url in urls:
        slug = url.rstrip("/").rsplit("/", 1)[-1]
        lastmod = ""
        if slug in pages:
            lastmod = f"<lastmod>{pages[slug]['date'].date().isoformat()}</lastmod>"
        lines.append(f"<url><loc>{escape(url)}</loc>{lastmod}</url>")
    lines.append("</urlset>")
    return "\n".join(lines) + "\n"


def rss_xml(pages: dict[str, dict]) -> str:
    latest = sorted(pages.items(), key=lambda kv: kv[1]["date"], reverse=True)[:RSS_ITEMS]
    items = []
    for slug, page in latest:
        link = f"{SOURCE}{slug}"
        items.append(
            "<item>"
            f"<title>{escape(page['title'])}</title>"
            f"<link>{escape(link)}</link>"
            f'<guid isPermaLink="true">{escape(link)}</guid>'
            f"<pubDate>{page['date'].strftime('%a, %d %b %Y %H:%M:%S GMT')}</pubDate>"
            "</item>"
        )
    return "\n".join([
        '<?xml version="1.0" encoding="UTF-8"?>',
        '<rss version="2.0">',
        "<channel>",
        "<title>Zephyron Wiki</title>",
        f"<link>{SOURCE}</link>",
        "<description>Статьи вики Zephyron: обход блокировок, движки, правила.</description>",
        "<language>ru</language>",
        *items,
        "</channel>",
        "</rss>",
    ]) + "\n"


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--root", default=".", help="корень вики")
    ap.add_argument("--check", action="store_true")
    a = ap.parse_args()
    root = Path(a.root).resolve()

    pages = wiki_nav.parse_pages(root)
    outputs = {"sitemap.xml": sitemap_xml(pages), "index.xml": rss_xml(pages)}
    stale = []
    for name, text in outputs.items():
        path = root / name
        if not path.exists() or path.read_text(encoding="utf-8") != text:
            stale.append(name)
            if not a.check:
                path.write_text(text, encoding="utf-8")
    if a.check:
        if stale:
            print(f"устарели: {', '.join(stale)}")
            return 1
        print("карта сайта и RSS свежие")
        return 0
    print(f"страниц: {len(pages)}, обновлено: {', '.join(stale) or 'ничего'}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
