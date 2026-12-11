# Пресеты

Это единственное место, откуда программа берёт пресеты. Что положено сюда,
то и предлагается в меню; чего здесь нет, того для неё не существует.

Пресеты и их формат — из [Zapret GUI](https://wiki.zapret.moe/), автор —
loop-uh, лицензия MIT. Часть лежит здесь без изменений, часть изменена,
Universal V8–V13, V11 Lite, V12 Lite и V13 Lite собраны уже в этом проекте из тех же секций. Разбор —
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

Zephyron Mix (с 09.12) — Adaptive, где YouTube открывается парой рецептов Default v5 Zapret GUI (MIT):
страницам — fake с приветствием max.ru и multidisorder, видеосерверам — multisplit. Для провайдеров,
где на Adaptive YouTube «хромает», а на Default v5 работает (отчёт с Башинформсвязи). Смены рецепта нет:
у него свои рецепты.

Zephyron Adaptive V2 (с 11.12) — Adaptive, где TCP-секции сайтов открываются одним приёмом:
подделка приветствия Google и разрез с подделками (fake tls_google + fakedsplit, repeats=6, tcp_ts=-600000 — как в секциях general ALT).
Подбор пресета 11.12 у владельца: V2 — 95 %, general ALT — 94 %, Adaptive — 88 %; Instagram, Facebook и Twitch
открываются без VPN. Исключения, UDP и голос, мосты Telegram, WARP, Microsoft Store — как в Adaptive. Собран
из Adaptive заменой строк --payload/--lua-desync в 54 TCP-секциях, прочее не тронуто.

Zephyron Strict (с 16.11) — пресет «Ростелеком» Zapret GUI 2.44 (MIT) без изменений, для строгих провайдеров; на проблемном провайдере пользователя открыл YouTube. Смена рецепта YouTube в нём не работает — рецепты автора. Списки signal.txt,
matrix.txt и simplex.txt, на которые он ссылается, в Zapret GUI не лежат — они наши.

Universal V12 и V12 Lite (с 19.10) — V11 и V11 Lite с секцией «Hetzner TCP»
над IP fallback: сетям Hetzner — наложение приветствия 4pda.to, рецепт
Flowseal (у него — для list-general и ipset-all). Секция и список
`ipset-hetzner.txt` — из пресета Zapret GUI «general 1.10.3».

Universal V13 и V13 Lite (с 08.12) — V12 и V12 Lite, где Twitter/X идёт наложением приветствия
4pda.to по адресам X и по именам (x.com и t.co переехали на Cloudflare), Discord по HTTP/3
(картинки, CDN) — своей секцией QUIC по имени выше «Discord UDP», а сетям зарубежных узлов
видео Google (74.125.0.0/16, 173.194.0.0/16) не подделывается SYN: их фильтр такой SYN не пропускает.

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

«general … (2.0)» (с 11.12) — стратегии zapret-discord-youtube 2.0.0 Flowseal (MIT) как есть: шаблоны
(`--template`/`--import`) развёрнуты в каждую секцию, пути — наши (lists/, bin/, lua/), секции game filter убраны
(у нас свой GameFilter), к голове добавлены lua-init и подделки нашего «general ALT» (на них держатся свои рецепты)
и его `--wf-raw-part`. Подделки, которых нет в vendor, — из config/blobs (zy-…), quic-upgrade.lua — config/lua.
Замер 11.12 у владельца: «general ALT (2.0)» — 100 % за 2,2 с (старый «general ALT» — 99 % за 5,1 с).

С 2.0.0 добавлены пресеты Zapret GUI 2.47–2.51 (MIT) без изменений: «general ALT…»,
«general FAKE TLS AUTO…», «general SIMPLE FAKE…», «Default…», «Gaming», «Dead by Daylight»,
«Ultimate Main Riot + Valorant», «ALL TCP & UDP v2/v3…», «tls records», «slow split»,
«slow disorder». Взяты только те, чьи файлы (bin, списки, функции lua) есть в нашем движке.
«ALL TCP & UDP v1» не взят: в нём нет части фильтра (`--wf-raw-part`), которую меняет
охват захвата, и выбор «Лишь сайты / Всё» на нём не действовал бы.

Одно изменение всё же сделано (аудит 05.12): в «general…», «slow…», «tls records» и «Default v3»
секции «на всё» — фильтр портов без своего списка («Все сайты (айпи)», «Все сайты UDP») —
перенесены в конец. winws2 берёт первую подошедшую секцию, и они стояли выше Discord: его TCP
и голос уходили чужой стратегией, поэтому «general ALT11» не открывал Discord там, где одноимённый
.bat Flowseal открывал. Порядок сторожит тест PresetOrderTests. Имя «ALT11» у Flowseal и здесь
одно, а наборы разные: этот — из Zapret GUI.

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
