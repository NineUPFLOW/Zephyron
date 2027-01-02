#!/usr/bin/env python3
"""Собирает навигацию по разделам и блок «Недавно обновлено» в опубликованных страницах.

Разделы не придумываются: они читаются из списков на главной странице
(index.html), которые уже сверены с содержимым вики. Даты берутся из <time>
самой страницы. Если страница не попала ни в один раздел, попала дважды или
ссылка ведёт в никуда — скрипт падает, а не публикует неправду.

Запуск: python3 tools/wiki_nav.py [--root .] [--check]
  --check  только проверить, ничего не писать (код возврата 1 при расхождении)
"""

from __future__ import annotations

import argparse
import datetime as dt
import html
import re
import sys
from pathlib import Path

START = "<!-- wnav:start -->"
END = "<!-- wnav:end -->"
RECENT = 6


def unescape(text: str) -> str:
    return html.unescape(re.sub(r"<[^>]+>", "", text)).strip()


def parse_sections(index_html: str) -> list[dict]:
    """Разделы и статьи — из блоков .zrow и списков под заголовками h2."""
    rows = re.findall(
        r'<a class="zrow" href="#([^"]+)"><span class="zd" style="background:(#[0-9a-f]{6})"></span>'
        r'<span class="zn">([^<]+)</span><span class="zc">(\d+)</span></a>',
        index_html,
    )
    if not rows:
        sys.exit("не нашёл разделов на главной: ищу ссылки .zrow")

    sections = []
    for anchor, color, name, count in rows:
        block = re.search(rf'<h2 id="{re.escape(anchor)}">.*?(?=<h2 id="|$)', index_html, re.S)
        if not block:
            sys.exit(f"раздел «{name}»: на главной нет заголовка #{anchor}")
        items = re.findall(r'<li><a href="\./([^"]+)" class="internal[^"]*"[^>]*>(.*?)</a>',
                           block.group(0), re.S)
        if not items:
            sys.exit(f"раздел «{name}»: под заголовком нет ни одной статьи")
        if len(items) != int(count):
            sys.exit(f"раздел «{name}»: в подписи {count} статей, а в списке {len(items)}")
        sections.append({
            "name": name, "color": color, "anchor": anchor,
            "items": [{"slug": slug, "title": unescape(title)} for slug, title in items],
        })
    return sections


def parse_pages(root: Path) -> dict[str, dict]:
    """Дата и заголовок каждой страницы — из её же разметки."""
    pages = {}
    for path in sorted(root.glob("*.html")):
        slug = path.stem
        text = path.read_text(encoding="utf-8")
        if slug in ("index", "404"):
            continue
        time_tag = re.search(r'<time datetime="([^"]+)">([^<]+)</time>', text)
        title = re.search(r'<h1 class="article-title">([^<]+)</h1>', text)
        if not time_tag or not title:
            sys.exit(f"{path.name}: нет даты или заголовка — блок «Недавно обновлено» не собрать")
        pages[slug] = {
            "date": dt.datetime.fromisoformat(time_tag.group(1).replace("Z", "+00:00")),
            "date_text": time_tag.group(2).strip(),
            "title": html.unescape(title.group(1)).strip(),
            "file": path.name,
        }
    return pages


def check_coverage(sections: list[dict], pages: dict[str, dict]) -> None:
    listed = [item["slug"] for section in sections for item in section["items"]]
    duplicates = {slug for slug in listed if listed.count(slug) > 1}
    if duplicates:
        sys.exit(f"страница указана в двух разделах: {', '.join(sorted(duplicates))}")
    missing = sorted(set(pages) - set(listed))
    extra = sorted(set(listed) - set(pages))
    if missing:
        sys.exit(f"страницы вне разделов: {', '.join(missing)}")
    if extra:
        sys.exit(f"ссылки на несуществующие страницы: {', '.join(extra)}")


def render_nav(sections: list[dict], current: str, pages: dict[str, dict]) -> str:
    parts = [START, '<nav class="wnav" aria-label="Разделы вики">']
    for section in sections:
        active_group = any(item["slug"] == current for item in section["items"])
        opened = " open" if active_group or (current == "" and section is sections[0]) else ""
        parts.append(f'<details class="wgrp"{opened}>')
        parts.append(
            '<summary class="wgrp-sum">'
            f'<span class="wdot" style="background:{section["color"]}"></span>'
            f'<span class="wgrp-name">{html.escape(section["name"])}</span>'
            f'<span class="wgrp-count">{len(section["items"])}</span></summary>'
        )
        parts.append('<ul class="wgrp-list">')
        for item in section["items"]:
            cls = ' class="active"' if item["slug"] == current else ""
            title = pages[item["slug"]]["title"]
            parts.append(f'<li><a href="./{item["slug"]}"{cls}>{html.escape(title)}</a></li>')
        parts.append("</ul></details>")
    parts.append("</nav>")
    parts.append(
        "<script>if(!window.__wgrpScroll){window.__wgrpScroll=1;"
        "document.addEventListener('toggle',function(e){"
        "var d=e.target;"
        "if(!d||!d.classList||!d.classList.contains('wgrp')||!d.open)return;"
        "var s=d.querySelector('summary');"
        "if(s)s.scrollIntoView({block:'nearest'});"
        "},true);}</script>"
    )
    parts.append(
        '<a class="wrand" href="./index" data-wrand="1">Случайная статья</a>'
        "<script>if(!window.__wrand){window.__wrand=1;"
        "document.addEventListener('click',function(e){"
        "var a=e.target.closest&&e.target.closest('a[data-wrand]');"
        "if(!a)return;"
        "var here=location.pathname.split('/').pop();"
        "var pool=[].slice.call(document.querySelectorAll('.wgrp-list a[href]'))"
        ".filter(function(l){return l.getAttribute('href').replace('./','')!==here;});"
        "if(!pool.length)return;"
        "e.preventDefault();"
        "location.href=pool[Math.floor(Math.random()*pool.length)].getAttribute('href');"
        "},true);}</script>"
    )
    parts.append(END)
    return "".join(parts)


def render_recent(pages: dict[str, dict], current: str) -> str:
    latest = sorted(pages.items(), key=lambda kv: kv[1]["date"], reverse=True)[:RECENT]
    parts = ['<section class="wrecent" aria-label="Недавно обновлено">',
             '<h2 class="wrecent-h">Недавно обновлено</h2><ul class="wrecent-ul">']
    for slug, page in latest:
        cls = ' class="active"' if slug == current else ""
        parts.append(
            f'<li><a href="./{slug}"{cls}><span class="wrecent-t">{html.escape(page["title"])}</span>'
            f'<span class="wrecent-d">{html.escape(page["date_text"])}</span></a></li>'
        )
    parts.append("</ul></section>")
    return "".join(parts)


def rewrite(path: Path, nav: str, recent: str, crumb: str = "") -> bool:
    text = path.read_text(encoding="utf-8")
    original = text

    text = re.sub(rf"{re.escape(START)}.*?{re.escape(END)}\n?", "", text, flags=re.S)
    text = re.sub(r'<section class="wrecent".*?</section>\n?', "", text, flags=re.S)
    text = text.replace('<a href="./">Home</a>', '<a href="./">Главная</a>')
    if crumb:
        # повторный прогон не должен плодить крошки: старые такие же убираем
        while text.count(crumb) > 1:
            text = text.replace(crumb, "", 1)
        if crumb not in text:
            text = re.sub(r'<div class="breadcrumb-element"><a href>',
                          crumb + '<div class="breadcrumb-element"><a href>', text, count=1)

    content = re.search(r'(<div[^>]*class="explorer-content"[^>]*>)', text)
    if not content:
        sys.exit(f"{path.name}: не нашёл блок проводника")
    text = text[:content.end()] + nav + text[content.end():]

    anchor = '</div></div><div class="center">'
    if text.count(anchor) != 1:
        sys.exit(f"{path.name}: ожидал один конец проводника, нашёл {text.count(anchor)}")
    text = text.replace(anchor, '</div>' + recent + '</div><div class="center">', 1)

    if text != original:
        path.write_text(text, encoding="utf-8")
        return True
    return False


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", default=".")
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    root = Path(args.root).resolve()

    sections = parse_sections((root / "index.html").read_text(encoding="utf-8"))
    pages = parse_pages(root)
    check_coverage(sections, pages)

    total = sum(len(s["items"]) for s in sections)
    print(f"разделов {len(sections)}, статей в разделах {total}, страниц {len(pages)}")

    if args.check:
        stale = [p.name for p in sorted(root.glob("*.html"))
                 if START not in p.read_text(encoding="utf-8") and p.stem not in ("404",)]
        if stale:
            print("навигация не собрана в:", ", ".join(stale))
            return 1
        print("навигация собрана")
        return 0

    section_of = {item["slug"]: section for section in sections for item in section["items"]}

    changed = 0
    for slug, page in pages.items():
        path = root / page["file"]
        nav = render_nav(sections, slug, pages)
        recent = render_recent(pages, slug)
        section = section_of[slug]
        crumb = ('<div class="breadcrumb-element">'
                 f'<a href="./index#{section["anchor"]}">{html.escape(section["name"])}</a>'
                 '<p> ❯ </p></div>')
        if rewrite(path, nav, recent, crumb):
            changed += 1
    # страница 404: навигация без выделенной статьи, дат у неё нет
    err = root / "404.html"
    if err.exists():
        text = err.read_text(encoding="utf-8")
        text = re.sub(rf"{re.escape(START)}.*?{re.escape(END)}\n?", "", text, flags=re.S)
        text = re.sub(r'<section class="wrecent".*?</section>\n?', "", text, flags=re.S)
        content = re.search(r'(<div[^>]*class="explorer-content"[^>]*>)', text)
        if content:
            text = text[:content.end()] + render_nav(sections, "", pages) + text[content.end():]
        if "<base " not in text:
            text = text.replace("</title>", '</title><base href="/Zephyron/"/>', 1)
        err.write_text(text, encoding="utf-8")

    # на главной навигация без выделенной страницы
    home = root / "index.html"
    if rewrite(home, render_nav(sections, "", pages), render_recent(pages, "")):
        changed += 1
    print("обновлено страниц:", changed)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
