#!/usr/bin/env python3
"""Оболочка страницы вики: берёт готовую страницу Quartz и подменяет содержимое.

Сайт статический, исходников Quartz нет, поэтому новая страница собирается из
существующей: стили, поиск, кнопки Markdown и подвал остаются родными.
"""

import datetime
import html
import pathlib
import re

ROOT = pathlib.Path(__file__).resolve().parent.parent
TEMPLATE = ROOT / "Идеи.html"
MONTHS = ["янв.", "февр.", "мар.", "апр.", "мая", "июн.", "июл.", "авг.", "сент.", "окт.", "нояб.", "дек."]


def ru_date(dt: datetime.datetime) -> str:
    return f"{dt.day:02d} {MONTHS[dt.month - 1]} {dt.year} г."


def build(title: str, slug: str, article: str, toc: list[tuple[str, str]], minutes: int) -> str:
    shell = TEMPLATE.read_text(encoding="utf-8")
    head, rest = shell.split('<article class="popover-hint">', 1)
    _, tail = rest.split("</article>", 1)

    head = head.replace("<title>Идеи · Вики Zephyron</title>", f"<title>{title} · Вики Zephyron</title>")
    head = head.replace('content="Идеи · Вики Zephyron"', f'content="{title} · Вики Zephyron"')
    head = head.replace("<a href>Идеи</a>", f"<a href>{title}</a>")
    head = head.replace('<h1 class="article-title">Идеи</h1>', f'<h1 class="article-title">{title}</h1>')
    crumbs = re.findall(r'<div class="breadcrumb-element">.*?</div>', head, re.S)
    if len(crumbs) > 3:
        head = head.replace(crumbs[1], "", 1)
    head = re.sub(r'<time datetime="[^"]*">[^<]*</time>',
                  f'<time datetime="{datetime.datetime.now().strftime("%Y-%m-%dT%H:%M:%S.000Z")}">'
                  f'{ru_date(datetime.datetime.now())}</time>', head, count=1)
    head = re.sub(r"время чтения ~\d+ мин", f"время чтения ~{minutes} мин", head)
    head = head.replace("markdown/Идеи.md", f"markdown/{slug}.md")
    page = head + '<article class="popover-hint">\n' + article + "\n</article>" + tail
    items = "".join(f'<li class="depth-0"><a href="#{a}" data-for="{a}">{html.escape(label)}</a></li>'
                    for a, label in toc)
    return re.sub(r'(<ul id="list-1" class="toc-content overflow">).*?(</ul>)',
                  lambda m: m.group(1) + items + m.group(2), page, count=1, flags=re.S)


def write(title: str, slug: str, article: str, toc: list[tuple[str, str]], minutes: int,
          markdown: str) -> int:
    page = build(title, slug, article, toc, minutes)
    (ROOT / f"{slug}.html").write_text(page, encoding="utf-8")
    (ROOT / "markdown" / f"{slug}.md").write_text(markdown, encoding="utf-8")
    return len(page)
