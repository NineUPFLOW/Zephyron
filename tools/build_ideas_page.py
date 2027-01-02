#!/usr/bin/env python3
"""Собирает страницу «Идеи агента» из машинной выгрузки агента идей.

    python3 tools/build_ideas_page.py путь/к/ideas.json

Источник — `INBOX/ideas.json` по контракту S-002: порции, в них идеи с полями
`title`, `text`, `refs`, `fix`, `status`. Статус показываем всегда: без него
страница врёт, потому что выданное за новое часто уже сделано.
"""

import html
import json
import pathlib
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import page_shell  # noqa: E402

SLUG = "Идеи-агента"

STATUS = {
    "open": ("открыта", "idea-open"),
    "done_in_code": ("сделана в коде", "idea-done"),
    "rejected": ("отклонена", "idea-no"),
    "dup": ("повтор", "idea-no"),
    "blocked": ("нужен доступ", "idea-wait"),
}


def badge(status: str) -> str:
    label, css = STATUS.get(status, (status or "без статуса", "idea-wait"))
    return f'<span class="idea-status {css}">{html.escape(label)}</span>'


def render(portions: list[dict]) -> tuple[str, int, list[tuple[str, str]]]:
    ideas = [idea for p in portions for idea in p.get("ideas", [])]
    total = len(ideas)
    counts: dict[str, int] = {}
    for idea in ideas:
        counts[idea.get("status") or "—"] = counts.get(idea.get("status") or "—", 0) + 1
    summary = ", ".join(f"{STATUS.get(k, (k, ''))[0]} — {v}" for k, v in sorted(counts.items()))

    out = ['<p><a href="./" class="internal alias" data-slug="index">← Оглавление</a></p>',
           '<h1 id="идеи-агента">Идеи агента</h1>',
           f'<p>Находки агента идей: {total} идей в {len(portions)} порциях. '
           f'Статусы: {html.escape(summary)}. У каждой идеи — файл и строки, '
           'чтобы её можно было проверить, не веря на слово.</p>']
    toc = []
    for num, p in enumerate(portions, 1):
        anchor = f"p{num}"
        head = f'Порция {p.get("id", num)} · {p.get("kind", "")}'.strip(" ·")
        toc.append((anchor, f'{head} · {p.get("title", "")}'))
        out.append(f'<h2 id="{anchor}">{html.escape(p.get("title") or head)}</h2>')
        out.append(f'<p><em>{html.escape(head)} · {html.escape(p.get("sent_at", ""))} МСК</em></p>')
        out.append("<ol>")
        for idea in p.get("ideas", []):
            title = (idea.get("title") or "").lstrip("- ").strip()
            text = (idea.get("text") or "").strip()
            if text.startswith("- "):
                text = text[2:]
            body = text if text and text != title else ""
            item = f'<li>{badge(idea.get("status"))} <strong>{html.escape(title)}</strong>'
            if body:
                item += f' — {html.escape(body)}'
            refs = idea.get("refs") or []
            if refs:
                item += "<br><code>" + html.escape(", ".join(refs)) + "</code>"
            fix = (idea.get("fix") or "").strip()
            if fix:
                item += f'<br>Как починить: {html.escape(fix)}'
            note = (idea.get("done_note") or "").strip()
            if note:
                item += f'<br>Сделано: {html.escape(note)}'
            out.append(item + "</li>")
        out.append("</ol>")
    return "\n".join(out), total, toc


def markdown(portions: list[dict]) -> str:
    lines = ["# Идеи агента", ""]
    for p in portions:
        lines += [f'## {p.get("title", "")}', "",
                  f'*{p.get("kind", "")} · {p.get("sent_at", "")} МСК*', ""]
        for i, idea in enumerate(p.get("ideas", []), 1):
            title = (idea.get("title") or "").lstrip("- ").strip()
            status = STATUS.get(idea.get("status"), (idea.get("status") or "", ""))[0]
            lines.append(f"{i}. **{title}** — _{status}_")
            text = (idea.get("text") or "").strip()
            if text and text != idea.get("title"):
                lines.append(f"   {text}")
            if idea.get("refs"):
                lines.append(f'   `{", ".join(idea["refs"])}`')
            if idea.get("fix"):
                lines.append(f'   Как починить: {idea["fix"]}')
        lines.append("")
    return "\n".join(lines)


def main() -> int:
    src = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else "/tmp/hub/INBOX/ideas.json")
    data = json.loads(src.read_text(encoding="utf-8"))
    portions = data.get("portions") or []
    article, total, toc = render(portions)
    size = page_shell.write("Идеи агента", SLUG, article, toc,
                            minutes=max(1, round(total * 0.35)), markdown=markdown(portions))
    print(f"порций: {len(portions)}, идей: {total}, страница {size} байт")
    return 0


if __name__ == "__main__":
    sys.exit(main())
