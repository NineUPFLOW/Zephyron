#!/usr/bin/env python3
"""Собирает страницу «Идеи агента» в вики из HTML-журнала агента идей.

    python3 tools/build_ideas_page.py путь/к/ideas.html

Оболочку берём у существующей страницы `Идеи.html`: заголовок, хлебные крошки,
кнопки Markdown и стили Quartz остаются родными.
"""

import datetime
import html
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
TEMPLATE = ROOT / "Идеи.html"
SLUG = "Идеи-агента"


def text(fragment: str) -> str:
    fragment = re.sub(r"<[^>]+>", " ", fragment)
    return re.sub(r"\s+", " ", html.unescape(fragment)).strip()


def parse(source: str) -> list[dict]:
    portions = []
    for sec in re.findall(r"<section[^>]*>.*?</section>", source, re.S):
        kicker = re.search(r'class="kicker">(.*?)</p>', sec, re.S)
        title = re.search(r"<h2[^>]*>(.*?)</h2>", sec, re.S)
        if not title:
            continue
        ideas = []
        chunks = sec.split('<div class="idea">')[1:]
        for chunk in chunks:
            block = chunk.split('</section>')[0]
            name = re.search(r'class="idea-title">(.*?)</span>', block, re.S)
            body = re.findall(r'<p(?![^>]*class="file")[^>]*>(.*?)</p>', block, re.S)
            where = re.search(r'class="file">(.*?)</p>', block, re.S)
            ideas.append({
                "title": text(name.group(1)) if name else "",
                "body": text(" ".join(body)),
                "where": text(where.group(1)) if where else "",
            })
        plain = re.findall(r'<li[^>]*>(.*?)</li>', sec, re.S) if not ideas else []
        portions.append({
            "kicker": text(kicker.group(1)) if kicker else "",
            "title": text(title.group(1)),
            "ideas": ideas,
            "plain": [text(x) for x in plain if text(x)],
        })
    return portions


MONTHS = ["янв.", "февр.", "мар.", "апр.", "мая", "июн.", "июл.", "авг.", "сент.", "окт.", "нояб.", "дек."]


def ru_date(dt: datetime.datetime) -> str:
    return f"{dt.day:02d} {MONTHS[dt.month - 1]} {dt.year} г."


def render(portions: list[dict]) -> tuple[str, int, list[tuple[str, str]]]:
    detailed = sum(len(p["ideas"]) for p in portions)
    short = sum(len(p["plain"]) for p in portions)
    total = detailed + short
    out = ['<p><a href="./" class="internal alias" data-slug="index">← Оглавление</a></p>',
           '<h1 id="идеи-агента">Идеи агента</h1>',
           f'<p>Журнал находок агента идей: {total} идей в {len(portions)} порциях — '
           f'{detailed} с разбором, {short} короткими строками. У разобранных сказано, '
           'что ломается, чем платим и где именно: файл и строки. '
           'Страница собирается из выгрузки агента, а не пишется руками.</p>']
    toc = []
    for num, p in enumerate(portions, 1):
        anchor = f"p{num}"
        short = p["kicker"].split(" · ")[0] if p["kicker"] else f"Порция {num}"
        toc.append((anchor, f'{short} · {p["title"]}'))
        out.append(f'<h2 id="{anchor}">{html.escape(p["title"])}</h2>')
        if p["kicker"]:
            out.append(f'<p><em>{html.escape(p["kicker"])}</em></p>')
        if p["ideas"]:
            out.append("<ol>")
            for idea in p["ideas"]:
                item = f'<li><strong>{html.escape(idea["title"])}</strong> — {html.escape(idea["body"])}'
                if idea["where"]:
                    item += f'<br><code>{html.escape(idea["where"])}</code>'
                out.append(item + "</li>")
            out.append("</ol>")
        if p["plain"]:
            out.append("<ul>")
            for x in p["plain"]:
                head, sep, tail = x.partition(" — ")
                item = f"<strong>{html.escape(head)}</strong>"
                if sep:
                    item += f" — {html.escape(tail)}"
                out.append(f"<li>{item}</li>")
            out.append("</ul>")
    return "\n".join(out), total, toc


def build(shell: str, article: str, total: int, toc: list[tuple[str, str]]) -> str:
    head, rest = shell.split('<article class="popover-hint">', 1)
    _, tail = rest.split("</article>", 1)
    today = datetime.datetime.now()
    minutes = max(1, round(total * 0.35))
    head = head.replace("<title>Идеи · Вики Zephyron</title>", "<title>Идеи агента · Вики Zephyron</title>")
    head = head.replace('content="Идеи · Вики Zephyron"', 'content="Идеи агента · Вики Zephyron"')
    head = head.replace("<a href>Идеи</a>", "<a href>Идеи агента</a>")
    crumb = '<div class="breadcrumb-element"><a href="./index#-о-проекте">О проекте</a><p> ❯ </p></div>'
    if head.count(crumb) > 1:
        head = head.replace(crumb * 2, crumb, 1)
    head = head.replace('<h1 class="article-title">Идеи</h1>', '<h1 class="article-title">Идеи агента</h1>')
    head = re.sub(r'<time datetime="[^"]*">[^<]*</time>',
                  f'<time datetime="{today.strftime("%Y-%m-%dT%H:%M:%S.000Z")}">'
                  f'{ru_date(today)}</time>', head, count=1)
    head = re.sub(r"время чтения ~\d+ мин", f"время чтения ~{minutes} мин", head)
    head = head.replace("markdown/Идеи.md", f"markdown/{SLUG}.md")
    items = "".join(
        f'<li class="depth-0"><a href="#{a}" data-for="{a}">{html.escape(label)}</a></li>'
        for a, label in toc
    )
    head = re.sub(r'(<ul id="list-1" class="toc-content overflow">).*?(</ul>)',
                  lambda m: m.group(1) + items + m.group(2), head, count=1, flags=re.S)
    return head + '<article class="popover-hint">\n' + article + "\n</article>" + tail


def markdown(portions: list[dict]) -> str:
    lines = ["# Идеи агента", ""]
    for p in portions:
        lines += [f"## {p['title']}", "", f"*{p['kicker']}*", ""]
        for i, idea in enumerate(p["ideas"], 1):
            lines.append(f"{i}. **{idea['title']}** — {idea['body']}")
            if idea["where"]:
                lines.append(f"   `{idea['where']}`")
        for x in p["plain"]:
            lines.append(f"- {x}")
        lines.append("")
    return "\n".join(lines)


def main() -> int:
    src = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else "/tmp/hub/INBOX/ideas.html")
    portions = parse(src.read_text(encoding="utf-8"))
    article, total, toc = render(portions)
    page = build(TEMPLATE.read_text(encoding="utf-8"), article, total, toc)
    (ROOT / f"{SLUG}.html").write_text(page, encoding="utf-8")
    md = ROOT / "markdown" / f"{SLUG}.md"
    md.write_text(markdown(portions), encoding="utf-8")
    print(f"порций: {len(portions)}, идей: {total}, страница {len(page)} байт, md {len(md.read_bytes())} байт")
    return 0


if __name__ == "__main__":
    sys.exit(main())
