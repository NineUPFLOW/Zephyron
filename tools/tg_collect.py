#!/usr/bin/env python3
"""Собирает сообщения из группы Zephyron в очередь разбора.

    python3 tools/tg_collect.py            # забрать новое
    python3 tools/tg_collect.py --dry-run  # показать, не записывая

Что делает: читает апдейты бота, отбирает сообщения людей (не ботов) из нашей
группы, складывает их в `INBOX/tg/messages.jsonl` и помечает как «баг», если в
тексте есть слова про поломку. Позиция чтения хранится в `INBOX/tg/offset.json`
и коммитится вместе с очередью: песочница у каждого прогона новая, файл — нет.

Бот видит в группе только команды и упоминания, пока он не админ или пока в
@BotFather не выключен privacy mode. Если сообщений нет — причина чаще всего эта.
"""

import argparse
import json
import os
import pathlib
import re
import sys
import urllib.parse
import urllib.request

ROOT = pathlib.Path(__file__).resolve().parent.parent
QUEUE = ROOT / "INBOX" / "tg" / "messages.jsonl"
OFFSET = ROOT / "INBOX" / "tg" / "offset.json"
TOKEN_FILE = pathlib.Path.home() / ".tg_token"
OWN_BOT = 9087375111          # @grfnh_bot
ANONYMOUS_ADMIN = 1087968824  # GroupAnonymousBot — так пишет админ «от имени группы»

BUG_WORDS = re.compile(
    r"\b(баг|ошибк|не работает|не запуска|падает|краш|вылет|зависа|"
    r"сломал|глюч|не грузит|не подключа|отвалива|не открыва|тормоз|"
    r"error|exception|crash|bug|failed|fail)\w*", re.I)


def token() -> str:
    value = os.environ.get("TG") or os.environ.get("TELEGRAM_BOT_TOKEN") or ""
    if not value and TOKEN_FILE.exists():
        value = TOKEN_FILE.read_text(encoding="utf-8")
    if not value:
        sys.exit("нет секрета TG и нет файла ~/.tg_token")
    return value.strip()


def conf(key: str) -> str:
    path = ROOT / "tools" / "tg.conf"
    if not path.exists():
        return ""
    try:
        return str(json.loads(path.read_text(encoding="utf-8")).get(key) or "")
    except (ValueError, OSError):
        return ""


def call(tok: str, method: str, **fields) -> dict:
    data = urllib.parse.urlencode(fields).encode()
    request = urllib.request.Request(f"https://api.telegram.org/bot{tok}/{method}", data=data)
    try:
        with urllib.request.urlopen(request, timeout=30) as response:
            return json.load(response)
    except urllib.error.HTTPError as error:
        try:
            return json.load(error)
        except ValueError:
            return {"ok": False, "description": f"HTTP {error.code}"}


def offset() -> int:
    if OFFSET.exists():
        try:
            return int(json.loads(OFFSET.read_text(encoding="utf-8")).get("offset") or 0)
        except (ValueError, OSError):
            return 0
    return 0


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--dry-run", action="store_true")
    a = ap.parse_args()

    tok = token()
    chat = conf("chat")
    seen = offset()
    answer = call(tok, "getUpdates", offset=seen, limit=100,
                  allowed_updates=json.dumps(["message", "channel_post"]))
    if not answer.get("ok"):
        sys.exit(f"Telegram: {answer.get('description')}")

    updates = answer.get("result") or []
    fresh, last = [], seen
    for update in updates:
        last = max(last, int(update.get("update_id", 0)) + 1)
        message = update.get("message") or update.get("channel_post") or {}
        sender = message.get("from") or {}
        # Анонимный админ пишет как «бот» GroupAnonymousBot — это человек,
        # поэтому отбрасываем только нашего бота и прочих ботов по id.
        if sender.get("id") in (OWN_BOT, ANONYMOUS_ADMIN):
            if sender.get("id") == OWN_BOT:
                continue
        if chat and str((message.get("chat") or {}).get("id")) != chat:
            continue
        text = (message.get("text") or message.get("caption") or "").strip()
        if not text:
            continue
        fresh.append({
            "date": message.get("date"),
            "thread": message.get("message_thread_id"),
            "message_id": message.get("message_id"),
            "author": ("анонимный админ" if sender.get("id") == ANONYMOUS_ADMIN
                       else sender.get("username") or sender.get("first_name") or "—"),
            "text": text,
            "bug": bool(BUG_WORDS.search(text)),
        })

    bugs = [m for m in fresh if m["bug"]]
    print(f"апдейтов: {len(updates)}, новых сообщений: {len(fresh)}, похоже на баг: {len(bugs)}")
    for m in fresh:
        mark = "БАГ " if m["bug"] else "    "
        print(f'{mark}{m["author"]}: {m["text"][:90]}')
    if a.dry_run or not fresh:
        return 0

    QUEUE.parent.mkdir(parents=True, exist_ok=True)
    with QUEUE.open("a", encoding="utf-8") as out:
        for m in fresh:
            out.write(json.dumps(m, ensure_ascii=False) + "\n")
    OFFSET.write_text(json.dumps({"offset": last}, ensure_ascii=False), encoding="utf-8")
    print(f"записано в {QUEUE.relative_to(ROOT)}, позиция {last}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
