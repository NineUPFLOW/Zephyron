#!/usr/bin/env python3
"""Собирает страницу «Идеи агента» в вики из HTML-журнала агента идей.

    python3 tools/build_ideas_page.py путь/к/ideas.html

Оболочку берём у существующей страницы `Идеи.html`: заголовок, хлебные крошки,
кнопки Markdown и стили Quartz остаются родными.
"""

import html
import pathlib
import re
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import page_shell  # noqa: E402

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
    size = page_shell.write("Идеи агента", SLUG, article, toc, minutes=max(1, round(total * 0.35)),
                            markdown=markdown(portions))
    print(f"порций: {len(portions)}, идей: {total}, страница {size} байт")
    return 0


if __name__ == "__main__":
    sys.exit(main())
