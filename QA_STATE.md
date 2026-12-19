# Zephyron — состояние QA (живое тестирование)

Обновляется по ходу проверки. Отметки: [x] проверено вживую и работает, [!] найден баг (см. «Баги»), [~] проверено частично, [ ] не проверено.
Живая установка — отдельная папка программы на машине владельца (окно — самый крупный процесс Zephyron; супервизор держит движки).

## Архитектура (кратко)
- GUI `gui\Zephyron.Gui` — WPF, code-behind (ViewModel нет): Views\*.xaml(.cs), MainWindow (меню, кнопка обхода, режим), TrayIcon/TrayMenu.
- Движки — `EngineControl` (запуск/стоп/перезапуск, смена выхода) → `SupervisorHost` → супервизор `src\Zephyron.Supervisor` (winws2, sing-box, tg-ws-proxy, dnscrypt; сторож туннеля, журнал `runtime\supervisor.log`, состояние `runtime\supervisor.state.json`).
- Настройки — `src\Zephyron.Core\AppSettings` (`config\zephyron.json`), подписки — `SubscriptionBook`, маршруты — `src\Zephyron.Core\Rules` (НЕ переписывать).
- Конфиг туннеля — `gui\TunnelConfig.cs` + `src\Zephyron.Proxy\SingBoxConfigCompiler.cs`; DNS — `DnsPath`, DNSCrypt.

## Проверено (30.11)
- Память: 120 быстрых переключений страниц — утечки нет (WS 394 МБ, потоки возвращаются к 33).
- Сайты (curl, Гибрид): YouTube, Discord (+gateway), Telegram, Instagram, Facebook, rutracker, LinkedIn, ChatGPT, Claude, GitHub, Cloudflare, Speedtest, ya.ru, Госуслуги — открываются. x.com — открывается без VPN (рабочий адрес).
- VPN: серверы с маской фрагментации подключаются (10 из 24 через туннель); смена выхода на ходу; задержки в списке.
- Процессы: без дублей и сирот; state.json совпадает с процессами.

## Проверено вживую (продолжение, 30.11 вечер)
- Кнопка обхода: выкл — все движки стоят, «Включить обход»; TG Proxy при «Держать включённым» поднимается сам через ~1 с; вкл — движки новые, YouTube/Discord 200.
- Меню режима: Гибрид → Десинк (winws2 + DNS-движок без выхода + dnscrypt + TG) → Гибрид; сайты 200.
- Сохранение настроек: «Проверять обновления при запуске» выкл → перезапуск окна → выкл; возвращено. «Записывать журнал» → предложение перезапуска; возвращено.
- Инструмент: свой скрипт UI Automation (texts/buttons/click/press/shot/size).

## Баги — найдено и исправлено
- Крестик в шапке всех диалогов не закрывал (нет CommandBinding) — App.OnStartup.
- Нет размытия (blur 0 в теме) — themes\dark\theme.json.
- «direct» вместо «Мимо VPN»; «вне подбора» у серверов; служебные разделители подписки показывались серверами.
- Подписка: игнорировалась маска фрагментации, серверы выкидывались из конфига по неудачному замеру.
- «Куда пойдёт» врал про DNS (DnsPath.Match).
- «Проверка блокировок»: «туннель не пропускает ничего» по одной неудачной пробе — TunnelStatus.StateAsync (2 адреса).
- Обзор: строки «окно: поток окна был занят» в «Последних событиях» — RecentEvents.

- TG Proxy: выключатель (Обзор и вкладка TG) показывал «выключено», а прокси работал до ручного перезапуска — EngineControl.ApplyTelegramProxyAsync (перезапуск сам). Живую проверку повторить после установки.
- Карточки Обзора: питание VPN выкл/вкл — проверено, режим меняется правильно.

- VPN: смена сервера кнопкой «Выбрать» — движок переключается на ходу (clash selector, exit-pin), интернет идёт; возвращено на Польшу.
- Доступность: у всех серверов кнопки назывались одинаково «Выбрать» — скрытое имя «Выбрать <сервер>» (видимый текст тот же); строки списков читались как «ServerRow { Tag = … }» — ToString у записей строк.

- Десинк: «Выбрать пресет Stable» → настройка записана, панель «Перезапустить сейчас» честно говорит про перезапуск → перезапуск поднял winws2 со Stable (597 арг.), YouTube/Discord 200 → возвращён Adaptive.
- Наблюдение: «Запустить» — соединения появляются с верным путём (t.me/telegram.org → туннель по правилам владельца, ya.ru → напрямую по ipset-ru, Google → десинк); «Остановить», «Стереть список» работают.

- DNS: у вариантов способа не было имён, «Использовать»×8 и «Включить»×2 неразличимы — имена добавлены (DnsView.xaml). Живое переключение способа — после установки.

- Адаптация окна (исполнитель): меню сворачивается в полосу значков < 1280, ужимается по высоте, колонки/полосы прокрутки по ширине своей колонки, диалоги в пределах экрана; разворот после запуска (WindowPlacement) починен. Вживую: 1100×760 Маршруты — ок.
- TG-выключатель после установки: выкл — процесс и порт 1443 пропадают, вкл — возвращаются (перезапуск сам) — ок.
- DNS: «Автоматически» сохраняется и честно предлагает перезапуск; возврат на DNSCrypt — ок.
- Доступность: повторный обход — безымянных почти нет (остались стандартные PageUp/PageDown полос прокрутки), строки и кнопки строк названы по своим данным.
- Итоговая установка 30.11 ~22:55: движки работают, YouTube/Discord/x.com/t.me — 200.

- Узкое меню (полоса значков), по замечанию владельца: значки по центру, выбранный — заливка + короткая черта, точка статуса в углу значка, черты между группами и перед низом, низ столбиком; у «Диагностики» свой значок (не жук «Нашли баг?»). Найдено и исправлено: в простом режиме полоса прокручивалась и низ уезжал (MinHeight 670), в продвинутом 1100×700 «Нашли баг?» обрезался. Проверено снимками: простой 1100×820 и 1100×700, продвинутый 1100×820 и 1100×700, развёрнутое окно (полное меню). Тесты 341.
- Инструмент: переключать режим только настоящим щелчком (press) — UIA-выбор не вызывает обработчик.

- 01.12: по слову владельца боковое меню больше не меняется при изменении окна (всегда полное 350 px, как в референсе); полоса значков и ужимание по высоте удалены вместе с кодом и стилями (Slots.Compact/Tight, токены WNavCompact/NavHeightTight/NavHeightCompactTight). У «Диагностики» оставлен свой значок. Проверено: 1000×700 продвинутый — полное меню, при низком окне меню прокручивается; тесты 341.

## 01.12 — по умолчанию всё открывается
- X/Twitter: включено закрепление адресов (без VPN); в каталог добавлены twitter.com, www.twitter.com. x.com 200, twitter.com 301.
- Notion (DPI по TLS), Patreon (отказ по стране), WhatsApp (DPI по TLS, закреплению нужен IPv6): маршрут «через VPN» — крайний случай, проверено zy fix.
- Бледный текст #6E6E6E → #868686: 4,5:1 на фоне и карточках.
- Принятый риск: автозапуск с правами из папки пользователя (запрет записи сломал бы правку списков и переносной запуск).

## 06.12 — выпуск 2.0.1, проверено вживую
- Запуск: «Обход работает» через ~5 с после супервизора (было ~30 с — состояние писалось после всех движков).
- Правила программ: добавление из запущенных, автопополнение доменов, «Через VPN» (домены программы — выход PL, остальное — RU), удаление с откатом файлов байт в байт. Правила по процессу проверены отдельной копией sing-box на localhost: имя, путь, три параллельных процесса, дочерний процесс.
- Свои маршруты: выключение обхода снимает маршруты TUN, включение возвращает; падение sing-box — перезапуск без дублей маршрутов.
- Обновление на отдельной копии: стабильный канал не предлагает пре-релиз; бета 1.9.9 → 2.0.0 (скачано, сверено, установлено, перезапуск, настройки и правила на месте); откат 2.0.0 → 1.8.4.
- Каждый флажок «Настроек» и «Маршруты → Параметры»: записывается и возвращается; автозапуск создаёт и удаляет задачу планировщика; пины X выкл/вкл — hosts как был.
- «Обзор»: питание VPN и TG Proxy выкл/вкл; «Десинк»: Adaptive → Stable → Adaptive; DNS «Проверить все»; тема и возврат; обновление подписки.
- WARP: регистрация и туннель (`warp=on`, выход Москва); сайты Telegram через WARP не открываются (выход в РФ) — ожидаемо; возвращено «VPN по подписке».
- Сервисы (curl, Гибрид): Discord (сайт, API, CDN), YouTube (сайт, картинки, static), Telegram (клиент через TG Proxy), Steam, Twitch, GitHub, Google — отвечают. Instagram — без VPN через пин «Instagram».
- Исправлено: вердикты проверки блокировок (пин раньше VPN, голый 403, TLS закрыт по адресу), код 1058 не урезает перехват, TG Proxy судит по части «Приложение», ссылка «только для Happ» объясняется, пустой список программы не «не нашёлся».
- Не проверено: голос Discord (нет клиента), сон/пробуждение и смена Wi-Fi/Ethernet (оборвут связь), чистая Windows (нет виртуальной машины), кнопки записи в «Файл hosts» (пины claude.ai владельца не трогать).

## 19.12 — WARP на движке Aether: вторая фаза
- WARP переведён со встроенного MASQUE-выхода sing-box на отдельный движок aether (`engines\aether\aether.exe`, v2.5.0): SOCKS-выход «Cloudflare WARP», профили `--masque --h2`, `--masque --h3`, `--warp`; регистрация через вход `warp-detour` и сервер подписки.
- Свой `warp.conf` конвертируется в запись `runtime\aether\aether.toml`; файл без `Reserved`/`ClientID` отклоняется с объяснением в карточке.
- Настройки движка: `AetherScanMode`, `AetherFragment`, `AetherCacheEdges`, `AetherExitLoc` — правятся в карточке WARP («Скан краёв», «Резать TLS-приветствие», «Помнить рабочие края», «Край Cloudflare»), там же показан живой способ подключения. Смена способа сторожем перезапускает только aether (записка `runtime\aether-restart.txt`), sing-box не перезапускается.
- Исправлено: `AetherWiring.Load` падал на `"DetourPort": null` (`TryGetInt32` на null бросает исключение) — из-за этого aether не запускался; добавлена проверка `ValueKind == Number` и тест.
- Поставка: `build.cmd`/`pack.cmd` кладут `engines\aether`, деинсталлятор гасит `aether.exe`; «О программе», `docs\THIRD-PARTY.md`, строка Aether в README, «Диагностика» (файл и версия), отчёт поддержки (отпечаток), карточка WARP («встроенный (aether)»), плашка транспорта на «Обзоре» (живой способ).
- Расширение 19.12: восемь транспортов (`Warp.AetherProfile`: MASQUE H2/H3, WireGuard, gool H2/H3, gool-classic, MASQUE-in-MASQUE H2/H3), настройки движка в карточке WARP, выбор транспорта меню «Транспорт» с запиской перезапуска одного aether. Записи профилей движок заводит сам (`runtime\aether`: masque, masque-gool, warp, secondary, masque-secondary).
- Найдено и исправлено: в полном TUN (`ProxyAll`, без десинка) соединения `aether.exe` попадали в TUN и возвращались в его же SOCKS-выход — петля, туннель не поднимался, регистрация gool-classic/mim не проходила. В `SingBoxConfigCompiler` добавлено правило `process_name: aether.exe → direct` сразу после `sniff`. Тесты: Core 2907/2907, GUI 390/390, `build.cmd` Build 9.
- Живая проверка в полном TUN с включённым WARP (сторонний туннель отключён): `warp=on` у MASQUE H2/H3, gool H2/H3, MASQUE-in-MASQUE H2/H3. Прямой WireGuard и gool-classic на этой сети не поднимаются: прямой UDP WireGuard до Cloudflare не проходит (движок перебирает профили шума до `scan deadline reached with no endpoint`, на `--wg-peer` — `verify timeout`; standalone без приложения так же). `--gool` работает, потому что несёт WireGuard внутри MASQUE; сторож WARP меняет способ после трёх промахов.
- Проверено: `dotnet test` — все тесты зелёные. Живая приёмка по чек-листу `docs/aether.md` §7 (установка с движком в `tools\`) — отдельно.

## Баги — открыты
- Переключение страницы держит окно 300–670 мс (журнал окна) — после адаптации окна → оптимизация.

## Баги — закрыты после 01.12
- Первое знакомство в узком окне обрезалось — исправлено в 2.0.0.
- Меню трея на маленьком экране выходило за край — исправлено в 2.0.1.

## Осталось проверить вживую
- Голос Discord и стримы (нужен клиент и звонок).
- Сон и пробуждение, смена Wi-Fi/Ethernet, запуск на чистой Windows — на отдельной машине.
- Быстрые повторные нажатия кнопки обхода и меню режима.

## Карта элементов (из разметки: обработчик — элемент «подпись»)

### MainWindow.xaml (31)
- [x] OnBug — Button «Нашли баг?»
- [x] OnCloseWindow — Button «Закрыть в трей»
- [ ] OnDonate — Button «Поддержать»
- [x] OnMaximize — Button «Развернуть»
- [ ] OnMinimize — Button «Свернуть»
- [x] OnMode — RadioButton «Гибрид»
- [x] OnMode — RadioButton «Десинк»
- [ ] OnMode — RadioButton «Туннель»
- [x] OnPower — ToggleButton «Включить обход»
- [x] OnPowerMore — Button «Режим работы»
- [ ] OnQuit — Button «Выйти из программы»
- [ ] OnRestart — Button «Перезапустить обход»
- [x] OnSection — RadioButton «DNS»
- [x] OnSection — RadioButton «TG Proxy»
- [x] OnSection — RadioButton «VPN»
- [x] OnSection — RadioButton «Десинк»
- [x] OnSection — RadioButton «Диагностика»
- [x] OnSection — RadioButton «Маршруты»
- [x] OnSection — RadioButton «Наблюдение»
- [x] OnSection — RadioButton «Настройки»
- [x] OnSection — RadioButton «Обзор»
- [x] OnSection — RadioButton «Оформление»
- [x] OnSection — RadioButton «Проверка блокировок»
- [x] OnSection — RadioButton «Файл hosts»
- [ ] OnTelegram — Button «Telegram»
- [ ] OnToastLater — Button «Не сейчас»
- [ ] OnToastRestart — Button «Перезапустить сейчас»
- [ ] OnUiMode — RadioButton «Продвинутый»
- [ ] OnUiMode — RadioButton «Простой»
- [ ] OnUpdateBar — Button «Доступно обновление»
- [ ] OnUpdateBar — Button «Загрузить обновление»

### TrayMenu.xaml (13)
- [ ] OnCheck — Button «Что заблокировано?»
- [ ] OnExit — Button «Сервер: открыть VPN»
- [ ] OnKeyDown — Window «WidthAndHeight»
- [ ] OnMode — Button «Гибрид — по маршрутам»
- [ ] OnMode — Button «Десинк — без VPN»
- [ ] OnMode — Button «Туннель — всё через VPN»
- [ ] OnModeDrop — Button «Режим работы»
- [ ] OnMore — Button «Выход»
- [ ] OnQuitKeep — Button «Закрыть окно, обход продолжит работу»
- [ ] OnQuitStop — Button «Выйти и выключить обход»
- [ ] OnRestart — Button «Перезапустить обход»
- [ ] OnShowWindow — Button «Открыть Zephyron»
- [ ] OnToggle — Button

### AppearanceView.xaml (24)
- [ ] OnAnimations — ToggleButton «Анимация окон»
- [ ] OnArt — ToggleButton «Картинка на фоне»
- [ ] OnBlur — ToggleButton «Размытие под карточками и меню»
- [ ] OnClearArt — Button «Как в теме»
- [ ] OnCreateTheme — Button «Новая тема»
- [ ] OnDeleteTheme — Button «Удалить»
- [ ] OnDim — RadioButton «Значительно темнее»
- [ ] OnDim — RadioButton «Как задумал автор»
- [ ] OnDim — RadioButton «Чуть темнее»
- [ ] OnEditTheme — Button «Править»
- [ ] OnEffects — RadioButton
- [ ] OnExportTheme — Button «Сохранить в файл…»
- [ ] OnFit — RadioButton «Мозаикой»
- [ ] OnFit — RadioButton «На всё окно»
- [ ] OnFit — RadioButton «Целиком»
- [ ] OnFontMenu — Button «Шрифт»
- [ ] OnImportTheme — Button «Взять из файла…»
- [ ] OnPickArt — Button «Своя картинка…»
- [ ] OnScaleMenu — Button «Масштаб»
- [ ] OnTheme — Button
- [ ] OnThemesFolder — Button «Каталог тем»
- [ ] OnTrayAlpha — Slider «Прозрачность подложки меню в трее»
- [ ] OnTrayBlur — ToggleButton «Размытие за меню»
- [ ] OnWide — ToggleButton «Карточки на всю ширину окна»

### AutoPickWindow.xaml (19)
- [ ] OnAllowExit — ToggleButton «Если иначе никак — пускать через VPN»
- [ ] OnCheck — Button «Проверка после»
- [ ] OnClose — Button «Закрыть окно»
- [ ] OnEngines — Button «Запустить движки»
- [ ] OnFilter — RadioButton «Будет изменено»
- [ ] OnFilter — RadioButton «Все»
- [ ] OnFilter — RadioButton «Не помогло»
- [ ] OnFilter — RadioButton «Пропущено»
- [ ] OnPickSite — Button «Подобрать для сайта»
- [ ] OnRestore — Button «Вернуть»
- [ ] OnSavePreset — Button «Сохранить как пресет»
- [ ] OnShowAll — Button «Раскрыть все»
- [ ] OnShowLast — Button «Показать результаты»
- [ ] OnSiteKey — TextBox «Свой сайт: вставьте ссылку или домен, например htt»
- [ ] OnStart — Button «Запустить»
- [ ] OnStop — Button «Стоп»
- [ ] OnUndo — Button «Вернуть всё»
- [ ] OnUndoLast — Button «Вернуть всё»
- [ ] OnWrite — Button «Записать и применить»

### BugWindow.xaml (2)
- [ ] OnSave — Button «Только сохранить отчёт»
- [ ] OnSend — Button «Отправить»

### CheckView.xaml (9)
- [ ] OnAddress — TextBox «Сайт или адрес»
- [ ] OnFixRow — Button
- [ ] OnPickService — Button «Сервис для проверки»
- [ ] OnPill — ToggleButton
- [ ] OnRun — Button «Проверить»
- [ ] OnScope — RadioButton «Быстрая»
- [ ] OnScope — RadioButton «Один сервис»
- [ ] OnScope — RadioButton «Полная»
- [ ] OnStop — Button «Остановить»

### ColorPickerWindow.xaml (9)
- [ ] OnCancel — Button «Не менять»
- [ ] OnFieldKey — TextBox «Зелёный»
- [ ] OnFieldKey — TextBox «Красный»
- [ ] OnFieldKey — TextBox «Насыщенность»
- [ ] OnFieldKey — TextBox «Оттенок»
- [ ] OnFieldKey — TextBox «Светлота»
- [ ] OnFieldKey — TextBox «Синий»
- [ ] OnFieldKey — TextBox «Цвет в формате HEX»
- [ ] OnSave — Button «Принять»

### ConfirmDialog.xaml (2)
- [ ] OnNo — Button
- [ ] OnYes — Button

### DesyncView.xaml (11)
- [ ] OnAutoPick — Button «Подобрать под мою сеть»
- [ ] OnCapture — RadioButton «Всё»
- [ ] OnCapture — RadioButton «Как в пресете»
- [ ] OnCapture — RadioButton «Лишь сайты»
- [ ] OnChoose — Button «Выбрать»
- [ ] OnGameFilter — ToggleButton «Game Filter»
- [ ] OnOpenFolder — Button «Показать папку»
- [ ] OnOpenPreset — Button «Править в редакторе»
- [ ] OnPickFakes — Button «Подделки…»
- [ ] OnRowMore — Button «Ещё»
- [ ] OnSearch — TextBox «найти пресет…»

### DnsView.xaml (17)
- [ ] OnAddOwn — Button «Проверить, затем добавить»
- [ ] OnChoose — Button
- [ ] OnCryptChoose — Button
- [ ] OnCryptMeasure — Button «Замерить»
- [ ] OnModeAuto — RadioButton
- [ ] OnModeCrypt — RadioButton
- [ ] OnModeRouter — RadioButton
- [ ] OnMore — Button
- [ ] OnRemoveOwn — Button «Убрать»
- [ ] OnRouterDnsIpKey — TextBox «Адрес роутера»
- [ ] OnRouterDnsTest — Button «Опросить роутер»
- [ ] OnServerFilter — RadioButton «Без рекламы»
- [ ] OnServerFilter — RadioButton «Все»
- [ ] OnServerFilter — RadioButton «Для семьи»
- [ ] OnServerFilter — RadioButton «Работают»
- [ ] OnSurvey — Button «Проверить все»
- [ ] OnVia — RadioButton

### DoctorView.xaml (7)
- [ ] OnAsk — Button «Узнать»
- [ ] OnHostKey — TextBox «Сайт или домен»
- [ ] OnLineAction — Button
- [ ] OnReport — Button «Создать отчёт»
- [ ] OnRun — Button «Проверить снова»
- [ ] OnTab — RadioButton «Журнал»
- [ ] OnTab — RadioButton «Проверки»

### FakePickerWindow.xaml (3)
- [ ] OnCancel — Button «Не сохранять»
- [ ] OnSave — Button «Сохранить выбор»
- [ ] OnSearch — TextBox «Поиск секции»

### FolderNameWindow.xaml (3)
- [ ] OnCancel — Button «Не создавать»
- [ ] OnCreate — Button «Сделать»
- [ ] OnKey — TextBox «Имя папки»

### HostsView.xaml (19)
- [ ] OnAddPin — Button «Добавить»
- [ ] OnAutoRepin — ToggleButton «Заменять нерабочие адреса автоматически»
- [ ] OnCheck — Button «Проверить доступность»
- [ ] OnDeleteSelected — Button «Удалить»
- [ ] OnDisableSelected — Button «Выключить»
- [ ] OnEnableSelected — Button «Включить»
- [ ] OnListTab — RadioButton «Список строк»
- [ ] OnMore — Button «Показать все»
- [ ] OnNewKey — TextBox «IP-адрес»
- [ ] OnNewKey — TextBox «Сайт»
- [ ] OnOneTab — RadioButton «Одна строка»
- [ ] OnOpen — Button «Открыть в Блокноте»
- [ ] OnOpen — Button «Открыть файл»
- [ ] OnOpenFolder — Button «Показать папку»
- [ ] OnRemoveRepeats — Button
- [ ] OnRowMenu — Button
- [ ] OnRowTick — CheckBox
- [ ] OnSearch — TextBox «найти запись по имени или адресу»
- [ ] OnToggle — ToggleButton

### ListNameWindow.xaml (3)
- [ ] OnCancel — Button «Не создавать»
- [ ] OnCreate — Button «Сделать»
- [ ] OnKey — TextBox «Имя списка»

### LogView.xaml (7)
- [ ] OnCopy — Button «Копировать»
- [ ] OnFilter — RadioButton «Всё»
- [ ] OnFilter — RadioButton «Только ошибки»
- [ ] OnSource — RadioButton «VPN»
- [ ] OnSource — RadioButton «Все»
- [ ] OnSource — RadioButton «Обход»
- [ ] OnSource — RadioButton «Программа»

### MoreView.xaml (26)
- [ ] OnAutoUpdateCheck — CheckBox «Ставить обновления автоматически»
- [ ] OnAutostart — CheckBox «Запускать Zephyron при старте системы»
- [ ] OnBackupLoad — Button «Выбрать»
- [ ] OnBackupSave — Button «Сохранить»
- [x] OnBug — Button «Написать»
- [x] OnBug — Button «Нашли баг?»
- [ ] OnCheckUpdates — Button «Проверить»
- [ ] OnClean — Button «Удалить»
- [ ] OnDonate — Button «Поддержать»
- [ ] OnExclude — Button «Исключить»
- [ ] OnForgetRoutes — Button «Забыть»
- [ ] OnLink — Button «GitHub»
- [ ] OnLink — Button «Код»
- [ ] OnLink — Button «Открыть»
- [ ] OnLink — Button «Страница»
- [x] OnLogsCheck — CheckBox «Записывать журнал работы»
- [ ] OnOpen — Button «Открыть»
- [ ] OnOpenDoctor — Button «Диагностика»
- [ ] OnResetNetwork — Button «Сбросить»
- [ ] OnResetSettings — Button «Сбросить»
- [ ] OnRestartOnboarding — Button «Запустить»
- [ ] OnSearch — TextBox «Поиск по настройкам»
- [ ] OnUiMode — RadioButton «Продвинутый»
- [ ] OnUiMode — RadioButton «Простой»
- [x] OnUpdatesCheck — CheckBox «Проверять обновления при запуске»
- [ ] OnVersionAction — Button

### OnboardingView.xaml (7)
- [ ] OnBack — Button «Назад»
- [ ] OnCheckAddress — Button «Проверить адрес»
- [ ] OnCheckKey — TextBox «discord.com»
- [ ] OnNext — Button «Приступим»
- [ ] OnSkip — Button «Пропустить настройку»
- [ ] OnTheme — Button
- [ ] OnUiPicked — RadioButton

### PasswordDialog.xaml (1)
- [ ] OnOk — Button «Продолжить»

### PathWindow.xaml (2)
- [ ] OnCancel — Button «Отмена»
- [ ] OnDone — Button «Применить»

### PinWindow.xaml (8)
- [ ] OnBack — Button «Вернуться»
- [ ] OnClose — Button «Закрыть окно»
- [ ] OnMode — Button
- [ ] OnPickChanged — RadioButton
- [ ] OnPin — Button
- [ ] OnPinChosen — Button «Прибить выбранное»
- [ ] OnSource — Button
- [ ] OnUnpin — Button

### PresetNameWindow.xaml (3)
- [ ] OnCancel — Button «Не сохранять»
- [ ] OnConfirm — Button
- [ ] OnKey — TextBox «Название пресета»

### PresetPickerWindow.xaml (2)
- [ ] OnPick — Button
- [ ] OnSearch — TextBox «найти пресет»

### ProgramPickerWindow.xaml (3)
- [ ] OnCancel — Button «Не выбирать»
- [ ] OnPick — Button
- [ ] OnSearch — TextBox «Поиск программы»

### RecipeWindow.xaml (5)
- [ ] OnCancel — Button «Отменить»
- [ ] OnPick — Button «выбрать»
- [ ] OnPreset — Button «По пресету»
- [ ] OnStop — Button «Прекратить»
- [ ] OnTest — Button «Проверить каждый»

### RouteListWindow.xaml (8)
- [ ] OnAdd — Button «Добавить»
- [ ] OnCancel — Button «Не добавлять»
- [ ] OnChanged — RadioButton «Десинк»
- [ ] OnChanged — RadioButton «Напрямую»
- [ ] OnChanged — RadioButton «Через VPN»
- [ ] OnChanged — TextBox «7tv.app&#x0a;7tv.io&#x0a;203.0.113.0/24»
- [ ] OnChanged — TextBox «по желанию, например Twitch»
- [ ] OnChanged — ToggleButton

### RoutesFiltersWindow.xaml (9)
- [ ] OnDone — Button «Готово»
- [ ] OnOff — ToggleButton «Показывать выключенные»
- [ ] OnOrder — RadioButton «Как в каталоге»
- [ ] OnOrder — RadioButton «Мои сверху»
- [ ] OnOrder — RadioButton «По алфавиту»
- [ ] OnPath — RadioButton «Все»
- [ ] OnPath — RadioButton «Десинк»
- [ ] OnPath — RadioButton «Напрямую»
- [ ] OnPath — RadioButton «Через VPN»

### RoutesSettingsWindow.xaml (10)
- [ ] OnClearDiscord — Button «Очистить»
- [ ] OnClose — Button «Готово»
- [ ] OnExport — Button «Выгрузить в файл»
- [ ] OnGuard — ToggleButton «Обходить узлы видео YouTube, которые не отвечают»
- [ ] OnImport — Button «Загрузить из файла…»
- [ ] OnLearn — ToggleButton «Запоминать адреса голосовых серверов»
- [ ] OnLearnArc — ToggleButton «ARC Raiders: запоминать адреса серверов»
- [ ] OnLearnRoblox — ToggleButton «Roblox: запоминать адреса игровых серверов»
- [ ] OnRestart — ToggleButton «Предлагать перезапустить Discord»
- [ ] OnSolution — ToggleButton

### RoutesView.xaml (17)
- [ ] OnAddIntoFolder — Button «добавить маршрут в эту папку»
- [ ] OnAddOwn — Button «Добавить»
- [ ] OnAddProgram — Button «Новое правило»
- [ ] OnAutoFill — ToggleButton «Автодобавление»
- [ ] OnAutoPick — Button «Автоподбор»
- [ ] OnFilters — Button «Фильтры»
- [ ] OnFolder — Button
- [ ] OnFolderMore — Button «Действия с папкой»
- [ ] OnFolderRoute — Button «Путь для всех частей»
- [ ] OnOpenList — Button «Список»
- [ ] OnOrderToggle — Button
- [ ] OnRecipe — Button «Рецепт»
- [ ] OnRouteMenu — Button
- [ ] OnRouteMore — Button «Ещё»
- [ ] OnSearch — TextBox «начните вводить сайт, программу или маршрут...»
- [x] OnSettings — Button «Параметры»
- [ ] OnWatch — Button «Наблюдение»

### ServerPickerWindow.xaml (3)
- [ ] OnPick — Button
- [ ] OnSearch — TextBox «найти сервер или страну»
- [ ] OnStar — Button «В быструю смену»

### StatusView.xaml (11)
- [ ] OnCaptureMenu — Button «—»
- [ ] OnGameFilter — ToggleButton «Game Filter»
- [ ] OnPresetMenu — Button «—»
- [ ] OnServerMenu — Button «—»
- [ ] OnStar — Button «★ Звезда»
- [ ] OnSupport — Button «Поддержать»
- [ ] OnSupportHide — Button «Скрыть и больше не показывать»
- [ ] OnTelegram — Button «Новости»
- [ ] OnTgAddress — Button «Скопировать ссылку для Telegram»
- [ ] OnTgAlways — ToggleButton «Держать включенным»
- [ ] OnTgAuto — ToggleButton «Подбирать мосты автоматически»

### SubscriptionAddWindow.xaml (6)
- [ ] OnAdd — Button «Добавить»
- [ ] OnCancel — Button «Отмена»
- [ ] OnFromClipboard — Button «Из буфера обмена»
- [ ] OnFromFile — Button «Из файла или QR-картинки…»
- [ ] OnKind — RadioButton «Ключи»
- [ ] OnKind — RadioButton «Подписка (ссылка)»

### SubscriptionEditWindow.xaml (2)
- [ ] OnCancel — Button «Не менять»
- [ ] OnSave — Button «Сохранить»

### TargetPicker.xaml (3)
- [ ] OnAccept — Button «Выбрать»
- [ ] OnCancel — Button «Не проверять»
- [ ] OnServiceChosen — ListBox «Сервисы»

### TgProxyView.xaml (11)
- [ ] OnAlways — ToggleButton «Держать прокси включённым»
- [ ] OnAutoTune — ToggleButton «Подбирать мосты автоматически»
- [ ] OnCfWait — Button «Сколько ждать Cloudflare»
- [ ] OnConnect — Button «Подключить в Telegram»
- [ ] OnCopy — Button «Скопировать ссылку»
- [ ] OnDirectMain — ToggleButton «Напрямую к DC2 и DC4»
- [ ] OnDirectOther — ToggleButton «Напрямую к DC1, DC3 и DC5»
- [ ] OnTune — Button «Проверить сейчас»
- [ ] OnWorker — Button «Запомнить»
- [ ] OnWorkerClear — Button «Удалить свой мост»
- [ ] OnWorkerCode — Button «Скопировать код моста»

### ThemeEditorWindow.xaml (9)
- [ ] OnAlpha — Slider «Прозрачность блоков»
- [ ] OnCancel — Button «Отмена»
- [ ] OnFix — Button «Исправить плохо читаемое»
- [ ] OnLight — ToggleButton «Светлая тема»
- [ ] OnName — TextBox «Название темы»
- [ ] OnPick — Button «Цвет акцента»
- [ ] OnPick — Button «Цвет текста»
- [ ] OnPick — Button «Цвет фона»
- [ ] OnSave — Button «Сохранить»

### TunnelSettingsWindow.xaml (19)
- [ ] OnCheckSetting — ComboBox
- [ ] OnClearMemory — Button «Стереть»
- [ ] OnClose — Button «Готово»
- [ ] OnDeadPool — ToggleButton «Если в группе никто не отвечает — идти через общий»
- [ ] OnFakeIpMemory — ToggleButton «Помнить подставные адреса после перезапуска»
- [ ] OnFragment — ComboBox
- [ ] OnHideVpn — ToggleButton «Скрывать VPN от российских приложений»
- [ ] OnKillDirect — RadioButton «Пускать напрямую»
- [ ] OnKillStop — RadioButton «Не пускать сайты напрямую»
- [x] OnMeasureOnStart — ToggleButton «Замерять серверы при запуске»
- [ ] OnPingChoice — ComboBox
- [ ] OnPingOwn — Button «Запомнить»
- [ ] OnPingOwnKey — TextBox «http://адрес/generate_204»
- [ ] OnRefreshNoLive — ToggleButton «Перечитывать подписку, если живых серверов не оста»
- [ ] OnReplace — ToggleButton «Если сервер замолчал — сменить на другой сам»
- [ ] OnRussian — ToggleButton «Всё через VPN, без исключений»
- [ ] OnSelective — ToggleButton «Группы серверов»
- [ ] OnStable — ToggleButton «Стабильные серверы выше в списке»
- [ ] OnVerify — ToggleButton «Проверять, что VPN пропускает трафик»

### UpdateApplyWindow.xaml (5)
- [ ] OnAsIs — Button «Запустить в таком виде»
- [ ] OnJournal — Button «Открыть журнал»
- [ ] OnOpenNow — Button «Открыть сейчас»
- [ ] OnRetry — Button «Попробовать снова»
- [ ] OnRollBack — Button «Вернуть старую версию»

### UpdatePanel.xaml (3)
- [ ] OnInstall — Button «Установить»
- [ ] OnLater — Button «Не сейчас»
- [ ] OnNotes — Button «Что изменилось»

### UpdateProgressWindow.xaml (1)
- [ ] OnCancel — Button «Отменить»

### UpdateWindow.xaml (3)
- [ ] OnInstall — Button «Обновить сейчас»
- [ ] OnLater — Button «Позже»
- [ ] OnSkip — Button «Пропустить эту версию»

### VpnView.xaml (23)
- [ ] OnAddToggle — Button «Добавить»
- [ ] OnCheckWarp — Button «Замерить WARP»
- [ ] OnChoose — Button «Выбрать»
- [ ] OnFolder — Button «Раскрыть или свернуть подписку»
- [x] OnMeasure — Button «Замерить все»
- [ ] OnMore — Button «Ещё»
- [ ] OnMoreServers — Button
- [ ] OnNewPool — Button «Создать группу»
- [ ] OnPickPath — RadioButton «VPN по подписке»
- [ ] OnPickPath — RadioButton «WARP — если VPN нет»
- [ ] OnPoolFolder — Button «Раскрыть или свернуть группу»
- [ ] OnPoolMore — Button «Ещё»
- [ ] OnPoolServerRemove — Button «убрать»
- [ ] OnQuick — Button
- [ ] OnRefreshOne — Button «Обновить»
- [ ] OnServerMenu — Button «Ещё»
- [x] OnSettings — Button «Параметры»
- [ ] OnShowAll — Button «Раскрыть все»
- [ ] OnStar — Button «В быструю смену»
- [ ] OnSubSearch — TextBox «найти сервер или страну»
- [ ] OnWarpCountryMenu — Button «Страна выхода WARP»
- [ ] OnWarpFile — Button «Свой файл WARP…»
- [ ] OnWarpFileRemove — Button «Вернуть встроенный»

### WatchView.xaml (10)
- [ ] OnClear — Button «Стереть список»
- [ ] OnDetailsClose — Button «Свернуть»
- [ ] OnPower — Button «Запустить»
- [ ] OnProcessClear — Button «Показать все программы»
- [ ] OnRoute — RadioButton «Все»
- [ ] OnRoute — RadioButton «Десинк»
- [ ] OnRoute — RadioButton «Напрямую»
- [ ] OnRoute — RadioButton «Через VPN»
- [ ] OnRowMenu — Button
- [ ] OnSearch — TextBox «поиск по сайту или программе»

### WhatsNewWindow.xaml (2)
- [ ] OnAll — Button «Все изменения»
- [ ] OnOk — Button «Понятно»