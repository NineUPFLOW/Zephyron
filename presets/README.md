# Пресеты

Это единственное место, откуда программа берёт пресеты. Что положено сюда,
то и предлагается в меню; чего здесь нет, того для неё не существует.

Пресеты и их формат — из [Zapret GUI](https://wiki.zapret.moe/), автор —
loop-uh, лицензия MIT. Часть лежит здесь без изменений, часть изменена,
Universal V8–V12, V11 Lite и V12 Lite собраны уже в этом проекте из тех же секций. Разбор —
в [docs/THIRD-PARTY.md](../docs/THIRD-PARTY.md).

Zephyron Adaptive (с 15.11) — наш пресет и умолчание у всех: Universal V12 Lite,
где рецепт секции «youtube.com (интерфейс)» подставляет программа: YouTube перестал
открываться — берётся следующий из YouTubeRecipes (рецепт V12 Lite, рецепты Zapret
GUI 2.44, рецепт general Flowseal, MIT) и обход перезапускается. `circular` в секции
по именам сбивал соседние сайты, поэтому смена — в программе. Секции Discord в Adaptive,
Stable и Strict (с 23.11) меняют рецепт сами `circular`: запасной — рецепт general ALT11
Flowseal (MIT), с которым Discord работал у человека, где наши не работали. QUIC YouTube глушится,
браузер уходит на TCP. Секции YouTube и
Discord читают и наши списки (`zy-youtube.txt`, `zy-discord.txt`).

Zephyron Strict (с 16.11) — пресет «Ростелеком» Zapret GUI 2.44 (MIT) без изменений, для строгих провайдеров; на проблемном провайдере пользователя открыл YouTube. Смена рецепта YouTube в нём не работает — рецепты автора. Списки signal.txt,
matrix.txt и simplex.txt, на которые он ссылается, в Zapret GUI не лежат — они наши.

Universal V12 и V12 Lite (с 19.10) — V11 и V11 Lite с секцией «Hetzner TCP»
над IP fallback: сетям Hetzner — наложение приветствия 4pda.to, рецепт
Flowseal (у него — для list-general и ipset-all). Секция и список
`ipset-hetzner.txt` — из пресета Zapret GUI «general 1.10.3».

Старше V8 «Universal» здесь нет: 08.10 по слову владельца убраны V5, V5
(game filter), V5 my, V6, V6 voicefix, V7 и V8 diag. Обновление новые файлы
кладёт, а лишние не стирает — у тех, кто обновился, они остаются на диске.

«Zephyron YouTube» (с 1.8.4) — Zephyron Stable, где узлам видео googlevideo добавлено малое
окно приёма `wssize` (рецепт пресета Zapret GUI «Default + YouTube no QUIC + wssize»). Для тех,
у кого ролик идёт, а потом замирает до перезапуска. QUIC выброшен только к зарубежным узлам видео:
кэш провайдера (GGC) местами отвечает лишь по QUIC.

«white sni (circular)» и «shadow probes (circular)» (с 08.10) нужны модули
lua Zapret GUI от 07.10 и новее (`shadow_probe`, `white_seqovl`, детекторы
`white_*` в `custom_funcs.lua`): со старой установкой Zapret GUI winws2
с ними не поднимется.

С 2.0.0 добавлены пресеты Zapret GUI 2.47–2.51 (MIT) без изменений: «general ALT…»,
«general FAKE TLS AUTO…», «general SIMPLE FAKE…», «Default…», «Gaming», «Dead by Daylight»,
«Ultimate Main Riot + Valorant», «ALL TCP & UDP v2/v3…», «tls records», «slow split»,
«slow disorder». Взяты только те, чьи файлы (bin, списки, функции lua) есть в нашем движке.
«ALL TCP & UDP v1» не взят: в нём нет части фильтра (`--wf-raw-part`), которую меняет
охват захвата, и выбор «Лишь сайты / Всё» на нём не действовал бы.

Установка Zapret больше не читается. У неё две папки и полторы сотни файлов,
почти все — переборные варианты одной стратегии, и решать за человека, какие
из них показать, приходилось нам. Всякий такой выбор оказывался спорным,
а набор к тому же менялся под нами при каждом обновлении Zapret.

## Как добавить

Положить файл `.txt` сюда. Появится в списке при следующем заходе в меню —
перезапускать программу не нужно.

Открыть эту папку из программы: **Пресет Zapret → п**.

## Что внутри пресета

Формат winws2, как его пишет Zapret GUI:

```
# Preset: Universal V6
# BuiltinVersion: 2.26

--lua-init=@lua/zapret-lib.lua     # глобальные ключи
--wf-tcp-out=80,443-65535

--new                              # разделитель секций

--name=youtube.com (интерфейс)
--hostlist=lists/youtube.txt       # путь от корня установки Zapret
--lua-desync=multisplit:pos=2
```

Пути внутри — `lists/`, `lua/`, `bin/` — отсчитываются от корня установки
Zapret, а не от этой папки: рабочим каталогом при запуске winws2 остаётся
именно он. Поэтому списки доменов по-прежнему берутся оттуда, и Zapret нужен,
даже когда пресеты свои.

## Одинаковые названия

Заголовок `# Preset:` уникальным быть не обязан. Два файла с одним заголовком
показываются с именем файла в скобках — иначе между ними не выбрать.
