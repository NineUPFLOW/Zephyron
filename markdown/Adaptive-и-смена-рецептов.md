---
title: Adaptive и смена рецептов
---

[← Оглавление](index)

# 🎯 Zephyron Adaptive и смена рецептов

По умолчанию стоит **Zephyron Adaptive V2**: тот же Adaptive, но TCP-секции сайтов открываются одним приёмом. Если провайдер начинает резать YouTube — страницу, превью или само видео, — программа сама берёт следующий рецепт и перезапускает обход. Если не помог ни один, она один раз включает **Zephyron Strict** — пресет для провайдеров, которые режут строже обычного (например, Ростелеком). Вернуть прежний можно в разделе [«Десинк»](Десинк). Там же **Zephyron Stable** и **Zephyron YouTube** — для видео, которое начинает идти, а потом замирает, — и пресеты Zapret GUI, Universal и сообщества; их список и семейства разобраны в статье [Пресеты](Пресеты)

## Как устроен Adaptive

Zephyron Adaptive (с 15.11) — Universal V12 Lite, где рецепт секции «youtube.com (интерфейс)» подставляет программа. YouTube перестал открываться — берётся следующий из YouTubeRecipes (рецепт V12 Lite, рецепты Zapret GUI 2.44, рецепт general Flowseal, MIT) и обход перезапускается. `circular` в секции по именам сбивал соседние сайты, поэтому смена — в программе

Секции Discord в Adaptive, Stable и Strict меняют рецепт сами `circular`: запасной — рецепт general ALT11 Flowseal (MIT), с которым Discord работал у человека, где наши не работали. QUIC YouTube глушится, браузер уходит на TCP. Секции YouTube и Discord читают и наши списки (`zy-youtube.txt`, `zy-discord.txt`)

## Остальные пресеты Zephyron

- **Zephyron Mix (с 09.12)** — Adaptive, где YouTube открывается парой рецептов Default v5 Zapret GUI (MIT): страницам — fake с приветствием max.ru и multidisorder, видеосерверам — multisplit. Для провайдеров, где на Adaptive YouTube «хромает», а на Default v5 работает (отчёт с Башинформсвязи). Смены рецепта нет: у него свои рецепты
- **Zephyron Adaptive V2 (с 11.12, умолчание с 13.12)** — Adaptive, где TCP-секции сайтов открываются одним приёмом: подделка приветствия Google и разрез с подделками (fake tls_google + fakedsplit, repeats=6, tcp_ts=-600000 — как в секциях general ALT). Подбор пресета 11.12 у владельца: V2 — 95 %, general ALT — 94 %, Adaptive — 88 %; Instagram, Facebook и Twitch открываются без VPN. Собран из Adaptive заменой строк --payload/--lua-desync в 54 TCP-секциях, прочее не тронуто
- **Zephyron Strict (с 16.11)** — пресет «Ростелеком» Zapret GUI 2.44 (MIT) без изменений, для строгих провайдеров; на проблемном провайдере пользователя открыл YouTube. Смена рецепта YouTube в нём не работает — рецепты автора. Списки signal.txt, matrix.txt и simplex.txt, на которые он ссылается, в Zapret GUI не лежат — они наши
- **«Zephyron YouTube» (с 1.8.4)** — Zephyron Stable, где узлам видео googlevideo добавлено малое окно приёма (рецепт пресета Zapret GUI «Default + YouTube no QUIC + wssize»). Для тех, у кого ролик идёт, а потом замирает до перезапуска. QUIC выброшен только к зарубежным узлам видео: кэш провайдера (GGC) местами отвечает лишь по QUIC

## Пресеты Zapret GUI и сообщества

«white sni (circular)» и «shadow probes (circular)» (с 08.10) нужны модули lua Zapret GUI от 07.10 и новее (`shadow_probe`, `white_seqovl`, детекторы `white_*` в `custom_funcs.lua`): со старой установкой Zapret GUI winws2 с ними не поднимется

«general … (2.0)» (с 11.12) — стратегии zapret-discord-youtube 2.0.0 Flowseal (MIT) как есть: шаблоны (`--template`/`--import`) развёрнуты в каждую секцию, пути — наши (lists/, bin/, lua/), секции game filter убраны

Старше V8 «Universal» здесь нет: 08.10 по слову владельца убраны V5, V5 (game filter), V5 my, V6, V6 voicefix, V7 и V8 diag. Обновление новые файлы кладёт, а лишние не стирает — у тех, кто обновился, они остаются на диске

Узлы видео под фильтром, малое окно приёма и запись в файл `hosts` разобраны в статье [YouTube: узлы видео под фильтром](YouTube-узлы-видео)