#!/usr/bin/env python3
"""Сообщение владельцу в Telegram.

    python3 tools/tg.py "текст"            # отправить
    python3 tools/tg.py --dry-run "текст"  # показать, что уйдёт

Токен берётся из секрета `TG` (или `TELEGRAM_BOT_TOKEN`, или файла `~/.tg_token`),
чат — из `TG_CHAT`
(или `TELEGRAM_CHAT_ID`). Если чат не задан, скрипт ищет последний чат, который
писал боту, и запоминает его в .tg_chat (файл вне git). Токен не печатается
никогда: в выводе только имя бота и номер чата.
"""

import argparse
import json
import os
import pathlib
import sys
import urllib.parse
import urllib.request

API = "https://api.telegram.org/bot{token}/{method}"
CACHE = pathlib.Path(__file__).resolve().parent.parent / ".tg_chat"


TOKEN_FILE = pathlib.Path.home() / ".tg_token"
CONF = pathlib.Path(__file__).resolve().parent / "tg.conf"


def conf(key: str) -> str:
    """Значения из tools/tg.conf: чат и тема форума, без секретов."""
    if not CONF.exists():
        return ""
    try:
        return str(json.loads(CONF.read_text(encoding="utf-8")).get(key) or "")
    except (ValueError, OSError):
        return ""


def token() -> str:
    value = os.environ.get("TG") or os.environ.get("TELEGRAM_BOT_TOKEN") or ""
    if not value and TOKEN_FILE.exists():
        value = TOKEN_FILE.read_text(encoding="utf-8")
    if not value:
        sys.exit("нет секрета TG (или TELEGRAM_BOT_TOKEN) и нет файла ~/.tg_token")
    return value.strip()


def call(tok: str, method: str, fields: dict | None = None) -> dict:
    data = urllib.parse.urlencode(fields or {}).encode()
    request = urllib.request.Request(API.format(token=tok, method=method), data=data)
    try:
        with urllib.request.urlopen(request, timeout=30) as response:
            return json.load(response)
    except urllib.error.HTTPError as error:
        # Описание от Telegram — без адреса запроса: в нём токен.
        try:
            return json.load(error)
        except ValueError:
            return {"ok": False, "description": f"HTTP {error.code}"}


def chat_id(tok: str) -> str:
    known = os.environ.get("TG_CHAT") or os.environ.get("TELEGRAM_CHAT_ID") or conf("chat")
    if known:
        return known
    if CACHE.exists():
        return CACHE.read_text(encoding="utf-8").strip()
    answer = call(tok, "getUpdates", {"limit": 10})
    for update in reversed(answer.get("result") or []):
        message = update.get("message") or update.get("channel_post") or {}
        found = (message.get("chat") or {}).get("id")
        if found:
            CACHE.write_text(str(found), encoding="utf-8")
            return str(found)
    sys.exit("не знаю, куда писать: напишите боту любое сообщение или задайте TG_CHAT")


def via_actions(text: str) -> int:
    """Отправка через GitHub Actions, когда токена в песочнице нет.

    Кладём текст в OUTBOX/tg и пушим: workflow `tg-report.yml` заберёт файл,
    отправит его в Telegram и удалит. Токен остаётся только в секретах GitHub.
    """
    import subprocess
    import time

    root = pathlib.Path(__file__).resolve().parent.parent
    outbox = root / "OUTBOX" / "tg"
    outbox.mkdir(parents=True, exist_ok=True)
    name = time.strftime("%Y-%m-%d-%H%M%S") + ".txt"
    (outbox / name).write_text(text, encoding="utf-8")
    subprocess.run(["git", "-C", str(root), "add", str(outbox / name)], check=True)
    subprocess.run(["git", "-C", str(root), "commit", "-q", "-m",
                    f"телеграм: в отправку {name}\n\nCo-authored-by: openhands <openhands@all-hands.dev>"],
                   check=True)
    # Ветка общая: workflow дописывает свои коммиты, поэтому сначала подтягиваем.
    subprocess.run(["git", "-C", str(root), "pull", "-q", "--rebase", "origin", "agents"],
                   check=True, capture_output=True)
    subprocess.run(["git", "-C", str(root), "push", "origin", "HEAD"], check=True,
                   capture_output=True)
    print(f"положено в OUTBOX/tg/{name} и запушено — отправит workflow tg-report")
    return 0


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("text")
    ap.add_argument("--dry-run", action="store_true")
    ap.add_argument("--thread", default=os.environ.get("TG_THREAD")
                    or os.environ.get("TELEGRAM_THREAD_ID") or conf("thread"),
                    help="номер темы в форуме; без него общая тема часто закрыта")
    a = ap.parse_args()

    have_token = bool(os.environ.get("TG") or os.environ.get("TELEGRAM_BOT_TOKEN")
                      or TOKEN_FILE.exists())
    if not have_token:
        if a.dry_run:
            print(f"через Actions в чат {conf('chat')}, тема {a.thread or '—'}: {a.text[:120]}")
            return 0
        return via_actions(a.text)

    tok = token()
    me = call(tok, "getMe")
    if not me.get("ok"):
        print(f"Telegram не принял токен ({me.get('description')}) — отправляю через Actions")
        return via_actions(a.text)
    bot = me["result"].get("username")
    chat = chat_id(tok)
    fields = {"chat_id": chat, "text": a.text, "disable_web_page_preview": "true"}
    if a.thread:
        fields["message_thread_id"] = a.thread
    if a.dry_run:
        print(f"бот @{bot} → чат {chat}, тема {a.thread or '—'}: {a.text[:120]}")
        return 0
    answer = call(tok, "sendMessage", fields)
    if not answer.get("ok"):
        hint = ""
        if answer.get("description", "").startswith("Bad Request: TOPIC_CLOSED"):
            hint = " — общая тема форума закрыта, нужен номер темы (--thread)"
        sys.exit(f"не отправилось: {answer.get('description')}{hint}")
    print(f"отправлено @{bot} в чат {chat}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
