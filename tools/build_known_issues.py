#!/usr/bin/env python3
"""Собирает страницу «Известные проблемы» из машинной выгрузки агента идей.

    python3 tools/build_known_issues.py путь/к/ideas.json

Источник — `INBOX/ideas.json` (контракт S-002, сверка I-007: у каждой идеи
`verified_at` и `sources` с `file:line`). На страницу попадают только дефекты —
список дефектов задан явно, чтобы улучшательские идеи (темы, анимации,
рефакторинг) не выдали за сломанное. Группировка — по модулю из `refs`,
ничьих оценок сверху. Полные разборы — на странице «Идеи агента».
"""

import html
import json
import pathlib
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import page_shell  # noqa: E402

SLUG = "Известные-проблемы"

# Дефекты: id идеи -> без группировки, группа выводится из refs.
DEFECTS = [
    "p1#1", "p1#2", "p1#3", "p1#4",
    "p2#1", "p2#2", "p2#3", "p2#4",
    "p3#1", "p3#2",
    "p4#1", "p4#2", "p4#3",
    "p5#1", "p5#2", "p5#3",
    "p6#1", "p6#2", "p6#3",
    "p7#1", "p7#2", "p7#3",
    "p8#1", "p8#2",
    "p9#1", "p9#2", "p9#3",
    "p11#1", "p11#3",
    "p13#1",
    "p14#1", "p14#2", "p14#3",
    "p15#1", "p15#3",
    "p16#1", "p16#2", "p16#3",
    "p17#2", "p17#3", "p17#7",
]
# Уже исправлено — показываем отдельным блоком, чтобы страница не врала.
FIXED = ["p11#2", "p15#2"]

MODULES = [
    ("core", "Ядро: настройки, копии, обновления", "Zephyron.Core"),
    ("supervisor", "Супервизор: службы, замеры, журналы", "Zephyron.Supervisor"),
    ("proxy", "Прокси и разбор подписок", "Zephyron.Proxy"),
    ("subscriptions", "Разбор подписок", "Zephyron.Subscriptions"),
    ("gui", "Интерфейс", "gui"),
    ("misc", "Поставляемое и документация", ""),
]


def module_of(refs: list[str]) -> str:
    for _, _, marker in MODULES:
        if marker and any(marker in r for r in refs):
            return marker
    return ""


def group_key(refs: list[str]) -> str:
    m = module_of(refs)
    for key, _, marker in MODULES:
        if marker and m == marker:
            return key
    return "misc"


def item_html(idea: dict, show_fix: bool = True) -> str:
    title = (idea.get("title") or "").lstrip("- ").strip()
    text = (idea.get("text") or "").strip()
    if text.startswith("- "):
        text = text[2:]
    if text == title:
        text = ""
    refs = idea.get("refs") or []
    srcs = idea.get("sources") or []
    out = [f"<li><strong>{html.escape(title)}</strong>"]
    if text:
        out.append(f" — {html.escape(text)}")
    where = ", ".join(refs) if refs else ""
    if srcs:
        where = ", ".join(srcs) if isinstance(srcs, list) else str(srcs)
    if where:
        out.append(f'<br><code>{html.escape(where)}</code>')
    fix = (idea.get("fix") or "").strip()
    if fix and show_fix and fix not in text:
        out.append(f'<br>Как починить: {html.escape(fix)}')
    out.append("</li>")
    return "".join(out)


def render(portions: list[dict]) -> tuple[str, list[tuple[str, str]]]:
    by_id = {}
    for p in portions:
        for idea in p.get("ideas", []):
            by_id[f"p{p['id']}#{idea['n']}"] = idea

    missing = [i for i in DEFECTS + FIXED if i not in by_id]
    if missing:
        raise SystemExit(f"в ideas.json нет идей: {', '.join(missing)}")

    defects = [by_id[i] for i in DEFECTS]
    fixed = [by_id[i] for i in FIXED]

    groups: dict[str, list[dict]] = {}
    for idea in defects:
        groups.setdefault(group_key(idea.get("refs") or []), []).append(idea)

    total = len(defects)
    out = ['<p><a href="./" class="internal alias" data-slug="index">← Оглавление</a></p>',
           '<h1 id="известные-проблемы">Известные проблемы</h1>',
           f'<p>Что в программе Zephyron сейчас работает не так: {total} подтверждённых '
           'дефектов и 2 уже исправленных. Источник — находки агента идей, каждая сверена '
           'с исходниками ветки <code>zephyron</code> (сверка I-007, 2027-01-02): у проблемы '
           'стоит файл и строки, где она живёт, — можно проверить, не веря на слово. '
           'Полные разборы с рассуждениями — на странице '
           '<a href="./Идеи-агента" class="internal" data-slug="Идеи-агента">Идеи агента</a>.</p>']

    toc = []
    for key, name, _ in MODULES:
        items = groups.get(key)
        if not items:
            continue
        anchor = f"m-{key}"
        toc.append((anchor, f"{name} · {len(items)}"))
        out.append(f'<h2 id="{anchor}">{html.escape(name)} — {len(items)}</h2>')
        out.append("<ul>")
        for idea in sorted(items, key=lambda i: (i.get("refs") or [""])[0]):
            out.append(item_html(idea))
        out.append("</ul>")

    anchor = "m-fixed"
    toc.append((anchor, "Уже исправлено · 2"))
    out.append(f'<h2 id="{anchor}">Уже исправлено — {len(fixed)}</h2>')
    out.append("<ul>")
    for idea in fixed:
        title = (idea.get("title") or "").lstrip("- ").strip()
        note = (idea.get("done_note") or "").strip()
        body = f"<li><strong>{html.escape(title)}</strong>"
        if note:
            body += f" — {html.escape(note)}"
        refs = idea.get("refs") or []
        if refs:
            body += f'<br><code>{html.escape(", ".join(refs))}</code>'
        out.append(body + "</li>")
    out.append("</ul>")
    out.append('<p><em>Страница собирается скриптом из <code>INBOX/ideas.json</code> '
               '(<code>tools/build_known_issues.py</code>), статусы — на дату сверки выше. '
               'Нашли что-то из списка у себя — это не вы, это известное.</em></p>')
    return "\n".join(out), toc


def markdown(defects: list[dict], fixed: list[dict]) -> str:
    lines = ["# Известные проблемы", "",
             f"Подтверждённых дефектов: {len(defects)}. Уже исправлено: {len(fixed)}. "
             "Источник — идеи агента, сверенные с кодом (I-007).", ""]
    for idea in defects:
        title = (idea.get("title") or "").lstrip("- ").strip()
        lines.append(f"## {title}")
        text = (idea.get("text") or "").strip()
        if text and text != title:
            lines += ["", text]
        if idea.get("refs"):
            lines += ["", f"`{', '.join(idea['refs'])}`"]
        lines.append("")
    lines += ["## Уже исправлено", ""]
    for idea in fixed:
        note = (idea.get("done_note") or "").strip()
        lines.append(f"- **{(idea.get('title') or '').strip()}** — {note}")
    return "\n".join(lines) + "\n"


def main() -> int:
    src = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else "/tmp/hub/INBOX/ideas.json")
    data = json.loads(src.read_text(encoding="utf-8"))
    portions = data.get("portions") or []
    article, toc = render(portions)
    by_id = {f"p{p['id']}#{i['n']}": i for p in portions for i in p.get("ideas", [])}
    defects = [by_id[i] for i in DEFECTS]
    fixed = [by_id[i] for i in FIXED]
    size = page_shell.write("Известные проблемы", SLUG, article, toc,
                            minutes=max(1, round(len(defects) * 0.3)),
                            markdown=markdown(defects, fixed))
    print(f"дефектов: {len(defects)}, исправлено: {len(fixed)}, страница {size} байт")
    return 0


if __name__ == "__main__":
    sys.exit(main())
