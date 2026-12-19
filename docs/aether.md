# WARP на движке Aether — план перевода

План замены встроенного WARP на полноценный движок [Aether](https://github.com/CluvexStudio/Aether).
Дата плана: 19.12.2026. Опорный выпуск движка: **v2.5.0** (12.12.2026,
`aether-windows-x86_64.zip`, есть парный `.sha256` и общий `SHA256SUMS.txt`).

> **Статус.** Ядро перевода — этапы 0–5 и 9 (первая фаза) — реализованы в этой
> же ветке; 19.12 доделана вторая: этап 6 (свой `warp.conf` через aether —
> конвертация в запись движка с честным отказом без `Reserved`/`ClientID`),
> этап 7 (настройки движка в файле — `AetherScanMode`/`AetherFragment`/
> `AetherCacheEdges`/`AetherExitLoc` в `AppSettings`, сборка аргументов —
> `AetherService.Arguments`) и поставка этапа 0 (build.cmd/pack.cmd кладут
> `engines\aether`, деинсталлятор гасит движок, THIRD-PARTY и «О программе» —
> компонент AGPL v3). Механика ниже описана как построено.
> Этап 7 доделан целиком: строка движка в «Диагностике» (Doctor.Engines),
> отпечаток aether.exe в отчёте поддержки (SupportReport), настройки движка
> в карточке WARP (скан, разрез, кэш краёв, край Cloudflare), подпись источника
> («встроенный (aether)», VpnView) и живой способ на плашке транспорта
> (StatusView); строка Aether в таблице компонентов README и запись раздела
> 19.12 в QA_STATE.md. Этап 10 (самообновление ядра) реализован в усилении
> 19.12 (§5.7: `AetherUpdate`, кнопки в карточке и `zy aether update`);
> ручная приёмка (чек-лист §7) — по установке движка в `tools\`.
>
> **Расширение 19.12 (по эталону Se7en-Pro, по запросу владельца).**
> Транспорты движка расширены с трёх до восьми профилей (`Warp.AetherProfile`):
> MASQUE H2/H3, WireGuard, gool H2/H3, классический gool (`--gool-classic`,
> WARP-in-WARP), MASQUE-in-MASQUE H2/H3 (`--mim`). Транспорт выбирается
> человеком в карточке WARP (прежнее «не делать» из этапа 7 отменено явным
> запросом) и по-прежнему перебирается сторожем; свой `warp.conf` остаётся
> WireGuard. `AetherService` собирает для каждого профиля свой протокол,
> флаги и цель `--register <masque|wg|gool|gool-classic|mim>`, а новые
> настройки движка (шум, IP-версия, MTU, размер/задержка фрагментов, SNI,
> handshake-via, NAT64, свои узлы и посредник, ECH, TLS, ECH-GREASE,
> validate/startup/reconnect, журнал, профиль ресурсов, статистика)
> читаются из `AppSettings` и правятся в карточке WARP. Подробности — §5.6.
>
> **19.12: страны выхода и носители Tor/Psiphon.** Кнопка страны выхода
> зависит от транспорта: gool — `--nat64` (NL/GB/FI/US, `auto`/`off`), H3 —
> `--handshake-via` регионом через Psiphon-помощник; у остальных — политика
> `--exit-loc` или посредник подписки. В `tools\aether\pt\` из официального
> архива v2.5.0 положены `lyrebird.exe` и `psiphon-tunnel-core.exe` (лицензии —
> в `tools\aether\LICENSES\`). Добавлены режимы `--tor`/`--psiphon` (цепочка:
> WARP на `--bind`, второй выход на `--tor-bind`/`--psiphon-bind`) и
> `--tor-reverse`/`--psiphon-reverse` (WARP через носитель по HTTP/2, регистрация
> через носитель при любом протоколе); порт носителя — `AetherCarrierPort`
> (21843) в `AetherWiring`; помощники исключены из TUN-обхода, kill switch и
> очистки деинсталлятора. Живая проверка Tor/Psiphon на сети владельца — вручную.

Референс-интеграция, откуда снят весь интерфейс движка: [KNG7-P/Se7en-Pro](https://github.com/KNG7-P/Se7en-Pro),
каталоги `Se7enPro/Services/Aether/`, `Se7enPro/Services/Identity/`, `Se7enPro/Services/CoreUpdateService.cs`.
Список файлов-референсов — в §5.5.

---

## 1. Что заменяем и почему

Бесплатный WARP сегодня — не отдельный движок, а встроенный клиент Cloudflare в изменённой
сборке sing-box (`1.14.3-extended-2.7.3`, [shtorm-7/sing-box-extended](https://github.com/shtorm-7/sing-box-extended)):
выход MASQUE с тегом `Cloudflare WARP` в общем конфиге туннеля. Регистрацию движок делает сам
(`POST https://api.cloudflareclient.com/v0a4471/reg`), способов подключения три (`Warp.Ways`:
HTTP/2 на имя, HTTP/2 на 162.159.198.2:8443, QUIC), и на этом возможности кончаются:

- **WireGuard-выход не работает в принципе.** Cloudflare кладёт идентификатор записи в поле
  `reserved` каждого пакета, а sing-box 1.14 убрал это поле из настройки пира. История —
  замечание в `src/Zephyron.Subscriptions/Warp.cs`.
- **Регистрация неуправляема.** Из всех настроек выход MASQUE принимает только `detour` и
  `tls.server_name`; направить её нечем, выручает только десинк winws2 по домену
  (`Warp.RegistrationHost`, секция «Cloudflare WARP API» пресетов).
- **Узел один на способ.** Провайдер, режущий 162.159.198.2, роняет способ целиком
  (отчёт 13.12), перебор адресов вручную не масштабируется.
- **Нет ни разреза ClientHello, ни ECH, ни выбора страны края, ни двойных туннелей.**

Aether — это клиент WARP/MASQUE, собранный ровно под такие сети: автопоиск рабочих краёв
Cloudflare со сканом (`--scan turbo|balanced|thorough|verified|ironclad`), MASQUE поверх
HTTP/3 и HTTP/2, WireGuard (полноценный, со своим `client_id`), WireGuard-в-MASQUE (`--gool`,
выход за границей через NAT64), MASQUE-в-MASQUE (`--mim`), разрез TLS-приветствия
(`--fragment`), ECH, шум (`--noize`), цепочка через чужой прокси (`--upstream`), локальный
SOCKS5 без авторизации. Регистрацию выполняет сам (включая отдельную команду `--register`),
identity хранит в TOML-файлах рабочего каталога.

Замена даёт: четыре протокола вместо одного, устойчивость к порезке узлов (скан вместо трёх
способов), управляемую регистрацию (в т.ч. через сервер подписки), и снимает зависимость
бесплатного WARP от конкретной сборки sing-box extended.

## 2. Решение одной страницей

**Aether становится вторым движком надзора.** sing-box остаётся туннелем: TUN-инбаунд,
правила, DNS, Clash API, автоподбор, kill switch — всё как было. Меняется только выход WARP:
вместо `masque`-исходящего в конфиге sing-box появляется `socks`-исходящий с тем же тегом
`Cloudflare WARP`, указывающий на локальный SOCKS5 движка aether.

```text
сегодня:   TUN ──> [sing-box: masque-выход «Cloudflare WARP» ──> Cloudflare]

потом:     TUN ──> [sing-box: socks-выход «Cloudflare WARP»] ──> 127.0.0.1:21841
                                                              └─ [aether: --masque | --warp | ...] ──> Cloudflare
```

Принципы:

1. **Тег не меняется** — `Warp.MasqueTag = "Cloudflare WARP"` остаётся именем выхода.
   Всё, что сверяется по тегу (ExitHistory, TunnelStatus, ServerHealthCache, TunnelBypass,
   автоподбор, вкладка VPN), продолжает работать без правок.
2. **`Warp.Ways` меняет смысл со сменой механики**: способ подключения — это теперь
   профиль запуска aether (MASQUE/H2, MASQUE/H3, WireGuard), файл `runtime/warp-way.txt`
   и порядок смены сторожем — прежние.
3. **Регистрация и «страна через сервер подписки»** переводятся с `profile.detour` движка
   sing-box на `--upstream` движка aether: в конфиге появляется служебный петлевой
   socks-инбаунд `warp-detour`, привязанный правилом к скрытому выходу `warp-via`
   (сервер-посредник выбирается как сегодня — `Warp.Detour`).
4. **Свой файл WARP (`config/warp.conf`)** в первой фазе не трогаем: он и дальше
   компилируется в wireguard-исходящий sing-box, как сейчас. Перевод его на aether —
   отдельный этап 6 с конвертацией identity.
5. **Поставка** — как у sing-box: `tools\aether\aether.exe` при сборке уезжает в
   `engines\aether\aether.exe`. Движок AGPL-3: в дистрибутиве отдельным бинарником
   (агрегация), с записью в `About` и `docs/THIRD-PARTY.md`.

Что НЕ меняется: десинк и пресеты (секции «Cloudflare WARP API» остаются — они про прямой
проход к CF), измерение выхода и `WarpReach`, автоподбор, обход при мёртвом выходе,
настройки подписок, DNS-лестница.

## 3. Словарь соответствий

| Сегодня (sing-box extended) | Потом (aether) |
| --- | --- |
| `masque`-исходящий, саморегистрация в кэше движка | процесс `aether.exe`, SOCKS5 `127.0.0.1:<aetherPort>`, identity в `runtime\aether\*.toml` |
| `Warp.Ways`: h2/443 по имени, h2/8443 по IP, quic/443 | профили: `--masque --h2 --scan turbo`, `--masque --h3 --scan turbo`, `--warp` |
| `WarpRegistrationHost` + десинк домена | aether сам режет приветствие (`--fragment`) и регистрируется; десинк остаётся как подстраховка |
| `WarpDetour` → `profile.detour` (регистрация через сервер) | `aether --register masque --upstream socks5://127.0.0.1:<detourPort>` перед стартом |
| `WarpExitThroughDetour` → `detour` выхода (весь туннель) | aether c `--upstream socks5://127.0.0.1:<detourPort>` на каждый запуск |
| `WarpRegistrationEdges` (адреса API для прямой регистрации) | не нужен: скан и `--upstream`; ветку удалить |
| смена способа = перезапуск всех движков | перезапуск только aether: socks-выход в конфиге один и тот же |
| WireGuard-выход невозможен (`reserved`) | `--warp` работает, `client_id` кладётся aether'ом |

## 4. Этапы

Каждый этап — самостоятельный коммит: код + тесты + запись в `docs/release-notes.md`
не нужна (это один релиз), но описание в `QA_STATE.md` по итогам ручной проверки — нужно.

### Этап 0. Поставка движка (сборка и дистрибутив)

Никакого кода — только сборка и учёт.

1. `tools\` — положить `aether.exe` из `aether-windows-x86_64.zip` выпуска v2.5.0
   в `tools\aether\aether.exe` (каталог, не архив рядом). В `tools/README.md` — раздел
   «откуда берётся»: выпуск CluvexStudio/Aether, сверка по `.sha256`-файлу выпуска.
2. `build.cmd` — рядом с блоком поиска sing-box (комментарий про незакреплённое имя
   каталога) добавить такой же `dir /s /b "%ROOT%tools\aether.exe"` → `AETHER_DIR`,
   и копирование в стенд (`engines\aether\`), как для sing-box.
3. `pack.cmd` — то же в дистрибутив (строка `set "ENGINES=%STAGE%\engines"` уже есть,
   добавить копию рядом с sing-box; размер ~26 МБ — упомянуть в `tools/README.md`).
4. `dist-template/uninstall.cmd` — добавить `aether.exe` в список имён процессов
   `$names='winws2.exe','sing-box.exe',...` (гасим свои по пути в корне установки).
5. `docs/THIRD-PARTY.md` — раздел «Aether»: `engines/aether/aether.exe`, лицензия
   **AGPL-3.0** (файл `LICENSE` репозитория CluvexStudio/Aether), ссылка на исходники,
   примечание: отдельный процесс, не линкуется, исходники доступны по ссылке.
6. `src/Zephyron.Core/About.cs` — в `Components` добавить
   `new("Aether", "WARP: MASQUE, WireGuard, gool", "AGPL v3", "https://github.com/CluvexStudio/Aether")`
   (текст — в стиле соседних строк). Компонентная таблица README — туда же.

Приёмка этапа: `build.cmd` и `pack.cmd` на чистой машине кладут оба движка; деинсталлятор
гасит aether; «О программе» показывает компонент.

### Этап 1. Служба AetherService (src/Zephyron.Supervisor)

Новый файл `src/Zephyron.Supervisor/AetherService.cs` — наследник `SupervisedService`
(базовый класс — там же, `SupervisedService.cs`; образец реализации с нестандартным
процессом — `TgWsProxyService` в `TgWsProxyService.cs`).

Поля и свойства:

- `Name => "aether"` (по имени строка появится в «Главной» рядом с движками — `EngineLoad`
  берёт службы из состояния надзора, правок там не нужно);
- `EngineProcessNames => ["aether.exe"]`;
- конструктор: `(string executablePath, int socksPort, string workDir, int way,
  bool exitThroughDetour, int detourPort, AppSettings settings)`;
- `OutputLogPath => runtime\aether.log` — ставит вызывающий, как у sing-box.

`BuildStartInfo()` — собрать командную строку по профилю (полный словарь флагов — §5.1):

```text
aether.exe
  --bind 127.0.0.1:<socksPort>
  --log-level info
  <профиль способа из Warp.Ways — этап 2>
  --scan turbo                 (MASQUE-профили; WireGuard — без скана)
  --dns <резолверы из настроек DNS, как их собирает компилятор>
  --validate-secs 12
  --quick-reconnect            (кэш последних рабочих краёв; выкл — --no-quick-reconnect)
  [-4|-6|--dual]               (по настройке IPv6)
  [--upstream socks5://127.0.0.1:<detourPort>]   (exitThroughDetour)
```

Рабочий каталог — `runtime\aether` (создать при старте; там aether держит
`aether-masque.toml`, `aether.toml`, кэш `*-lastconn.toml`). Порты детура и движка —
константы с пробной привязкой (см. этап 3, п. 4): перед стартом проверить, что порт
свободен, иначе — свободный от ОС, и это же значение ушло в конфиг sing-box.

Готовность и жизнь:

- `CheckFunctionalAsync` — по образцу «порт принимает соединения» из
  `SingBoxRunner.IsPortAcceptingAsync`: SOCKS-порт жив → Healthy; процесс умер →
  перезапуск базовым механизмом надзора (RestartCount растёт сам).
- Вывод процесса читать построчно (stdout; у aether логи идут туда, `--log-level info`)
  и писать в `OutputLogPath`, попутно ловя маркеры (§5.4): `tunnel established` /
  `handshake_confirmed` — туннель поднят (можно погреть проверку выхода сторожем
  sing-box); `socks5 server listening` — слушает, но туннель ещё вяжется. Для
  надзора достаточно порт-чекера; маркеры — в журнал.
- `BeforeStartAsync` — проверка identity (§5.3, функции-валидаторы в новом
  `AetherIdentity`): если файла нет и задан детур (`Warp.Detour(...) is { } via`), один
  раз запустить `aether --register masque --upstream socks5://127.0.0.1:<detourPort>`
  и дождаться выхода (образец — `RunAetherRegisterCommandAsync` в Se7en-Pro,
  §5.5). Если файла нет и детура нет — ничего: aether зарегистрируется сам при
  первом запуске (прямая сеть). Неудача регистрации не отменяет старт.
- `OnStopped` — ничего внешнего aether не оставляет (TUN он не поднимает в socks-режиме).

### Этап 2. Warp.cs: способы → профили aether (src/Zephyron.Subscriptions)

Файл `src/Zephyron.Subscriptions/Warp.cs`, правки:

1. `Ways` — заменить тройку `(Transport, Host, Port)` на профили запуска. Жить там же,
   читает их `WarpWatch` (индекс) и новый `AetherService` (флаги):

```csharp
public enum AetherProfile { MasqueH2, MasqueH3, WireGuard }

public static readonly IReadOnlyList<AetherProfile> Ways =
    [AetherProfile.MasqueH2, AetherProfile.MasqueH3, AetherProfile.WireGuard];
```

2. `DescribeWay(int)` — слова для журнала: «MASQUE, HTTP/2», «MASQUE, HTTP/3 (QUIC)»,
   «WireGuard». Формат сообщений WarpWatch («способ подключения {n} из {N}»)
   не менять.
3. `MasqueServer(int way)` — оставить (тег, протокол `ProxyProtocol.Masque`), но смысл
   сужается: из неё компилятор теперь берёт только тег и признак «выход есть»
   (адрес/порт/transport ей больше не нужны — см. этап 3). `IsSelfRegistering` у
   ProxyServer остаётся: это по-прежнему признак «выход WARP».
4. `ReadWay/WriteWay/WayPath` — без изменений (`runtime/warp-way.txt`).
5. Заметку класса переписать: история MASQUE-способов остаётся как замер, к механике
   он больше не относится.

### Этап 3. Компилятор конфига sing-box (src/Zephyron.Proxy/SingBoxConfigCompiler.cs)

1. **Выход WARP.** В `BuildOutbound` ветка `ProxyProtocol.Masque` (сейчас — `type:
   "masque"`, `use_http2`, `address`, `port`) выпускает socks-исходящий:

```json
{
  "type": "socks",
  "tag": "<как был — Warp.MasqueTag>",
  "server": "127.0.0.1",
  "server_port": 21841,
  "version": "5",
  "udp": true
}
```

   Порт — новое поле `SingBoxOptions.AetherSocksPort` (по умолчанию 21841). UDP нужен:
   aether несёт WARP-трафик целиком, включая дейтаграммы (у Se7en UDP у socks-пира aether
   включён — `MihomoConfigBuilder.SupportsSocksUdp`).

2. **Порядок старта.** `supervisor` поднимает aether **после** sing-box (этап 4):
   SOCKS-выход туннеля набирается при первом соединении, и мёртвый порт ничему
   не мешает, а вот регистрация записи через вход `warp-detour` требует уже
   слушающий туннель. Пока aether вяжет туннель (скан края), проверки честно
   пишут «выход не отвечает» — как сегодня с WARP («здоров становится примерно
   через полминуты», `TunnelReadiness`).

3. **Скрытый выход `warp-via`** — блок `options.WarpDetour is { ... }` (строки ~1613–1626)
   оставить как есть: он строит исходящий-посредник. Но вместо оборачивания MASQUE
   (`profile.detour` / `detour`) добавить **инбаунд и правило**:

```json
"inbounds": [{
  "type": "socks", "tag": "warp-detour",
  "listen": "127.0.0.1", "listen_port": 21842
}],
"route": { "rules": [{ "inbound": ["warp-detour"], "outbound": "warp-via" }] }
```

   Инбаунд появляется в конфиге только при живом `WarpDetour` (как и `warp-via`).
   Порт — `SingBoxOptions.AetherDetourPort` (21842), с пробной привязкой по образцу
   `health-in`: занят/запрещён (winnat, Hyper-V) — берётся свободный от ОС. Оба
   фактических порта окно кладёт рядом с конфигом в проводку — `runtime/aether.json`
   (`AetherWiring`): порт SOCKS движка, порт детура и «весь выход через посредника».
   Служба надзора читает её на каждом старте, и разойтись числа не могут: источник
   один.

4. **Поля-флаги.** `WarpExitThroughDetour` остаётся и теперь означает «aether с
   `--upstream`» (окно кладёт его в ту же проводку). Вход `warp-detour` — с паролем
   служебных входов (`EngineKeys`), как `health-in`: он ведёт к чужому серверу, и
   открытым отдавал бы его адрес перебору портов петли. `WarpRegistrationEdges` и
   ветку `WarpRegistrationTag` удалить вместе с резолвером-таблицей: адреса API
   больше не выбираем. Поле `WarpDetour` и логика выбора посредника
   (`Warp.Detour`, `Warp.ExitsThrough`) — без изменений.

5. **`LocalProxyInbound.Reserved`** — добавить 21841, 21842, чтобы локальный прокси
   Telegram на них не сел. Проверку `PortAllowed` это подхватит само.

6. Прежние комментарии про «узел движок выбирает сам» и замеры 23.09–13.12 не стирать —
   переписать абзац: замеры относятся к sing-box-клиенту, ушли вместе с ним.

### Этап 4. Подъём служб (gui/Zephyron.Gui/SupervisorHost.cs)

В метод, собирающий `services` (сейчас `new SingBoxService(...)` около строки 556–615):

1. Найти движок: `Path.Combine(InstallRoot.AppFolder, "engines", "aether", "aether.exe")`
   (образец — `Engines.FindSingBox` / `StartupSweep`). Нет файла и путь WARP включён —
   запись в журнал и отказ запуска с внятной строкой (как «sing-box.exe не найден»).
2. При `settings.WarpEnabled && Warp.FileServer() is null` — **после** создания
   SingBoxService добавить:

```csharp
services.Add(new AetherService(aetherExe, Path.Combine("runtime", "aether"))
{
    OutputLogPath = Path.Combine("runtime", "aether.log"),
});
```

   Порядок в списке = порядок старта: sing-box первым (вход `warp-detour` для
   регистрации должен слушать), aether следом. Способ подключения (`warp-way.txt`)
   и проводку служба читает сама при каждом старте — в конструкторе их не носить.
   Нет `aether.exe` при включённом WARP — отказ запуска с внятной строкой, как
   с «sing-box.exe не найден».
3. `preferredExit`/`fallbackExit` у SingBoxService не меняются — теги те же.
4. Остановка: базовый надзор гасит службы сам; процессы в `ProcessJob` уходят вместе
   с супервизором. В `StartupSweep` добавить подчистку осиротевшего `aether.exe`
   по пути установки (там же, где sing-box).

### Этап 5. Сторож WARP (gui/Zephyron.Gui/WarpWatch.cs)

Механика сохраняется: три промаха подряд на одном способе → следующий способ, пауза
3 минуты, не больше круга за полчаса (`Due(...)` не трогать). Меняется исполнитель:

- сегодня: `Warp.WriteWay(next)` + `EngineControl.RestartAsync(...)` — перезапуск
  **всех** движков;
- потом: `Warp.WriteWay(next)` + записка `runtime\aether-restart.txt`
  (`AetherRestartNote`, по образцу `ExitPin` — штамп, чтобы повторный опрос не
  взял одну записку дважды). Надзор спрашивает движок на каждой проверке
  (`AetherService.TakeRestartNote()`), и тот перезапускается сам — способ и
  проводку он перечитывает при старте. Соединения sing-box и десинка не
  рвутся — это главная победа этапа.

`WarpReach` (провайдер режет WARP по истории замеров) и измерения выхода через
`ServerHealthCache` остаются: они меряют выход через туннель, а туннель теперь
проксирует через aether — для измерения это прозрачно.

### Этап 6. Свой файл warp.conf (перевод на aether, вторая фаза)

Сегодня файл (`config/warp.conf`, WireGuard/AmneziaWG, `Warp.FileServer`) компилируется
в wireguard-исходящий sing-box с тем же тегом — в первой фазе перевода **не трогаем**
(эта ветка продолжает работать как раньше, замечание про `reserved` — в силе, файл без
клиентского идентификатора проходит рукопожатие и не пропускает данные).

Перевод — отдельным коммитом, с честным отказом:

1. Новый `src/Zephyron.Subscriptions/AetherIdentity.cs`: валидаторы
   (`IsValidMasqueToml`, `IsValidWarpToml` — по образцу Se7en, §5.3) и конвертер
   `FromWarpConf(string text)`:

```text
[Interface] PrivateKey  → wg_private_key
[Interface] Address     → ipv4, ipv6
[Peer] PublicKey        → wg_peer_public_key
[Peer] Endpoint         → assigned_endpoint
Reserved / ClientID     → client_id     (3 байта; в warp-файлах warp+/wireproxy)
```

2. Нет `Reserved`/`ClientID` — отказ с объяснением в карточке: «файл без клиентского
   идентификатора Cloudflare: aether его поднять не может» (та же причина, по которой
   WireGuard-выход не работал в sing-box — честнее вечного «не отвечает»).
3. Конвертация пишет `runtime\aether\aether.toml` и запускает профиль `--warp`
   (без `--scan`, с `--wg-peer <Endpoint>`), aether работает от чужой записи как от
   своей. `device_id`/`access_token` для чужой записи — пустые строки, валидатор
   такие файлы пропускает (проверять ключи и `client_id`, не токен).
4. Карточка WARP (`VpnView`, строки загрузки/удаления файла ~2234–2258) показывает
   источник как сегодня: «встроенный (aether)» / «свой файл».

### Этап 7. Окно и настройки

1. `src/Zephyron.Core/AppSettings.cs` — новые поля (все с безопасным умолчанием,
   миграция по образцу `WarpAsPath` — разовая, с версией схемы). Вторая фаза:
   сейчас режим скана, разрез и кэш краёв — константы в `AetherService.Arguments`
   (turbo, включён, включён), поля `AetherExitLoc` нет вовсе:

```csharp
public string AetherScanMode { get; init; } = "turbo";   // turbo|balanced|thorough|verified|ironclad
public bool AetherFragment { get; init; } = true;        // разрез приветствия на H2
public bool AetherCacheEdges { get; init; } = true;      // --quick-reconnect
public string? AetherExitLoc { get; init; }              // край Cloudflare (--exit-loc), необязательно
```

   `AetherScanMode` и `AetherFragment` подхватывает `AetherService.BuildStartInfo`
   (скан подставляется вместо жёсткого `turbo`; фрагмент — `--fragment
   --fragment-size 16-32 --fragment-delay 2-10` для H2-профиля).

2. Карточка WARP (`gui/Zephyron.Gui/Views/VpnView.xaml`, блок `ShowWarp` ~1801):
   подпись движка у источника («встроенный (aether)») и живой способ на плашке
   транспорта — отложено во вторую фазу, тексты карточки пока не тронуты.
   Выбор способа человеком — не делать (как и сейчас, способ выбирает сторож).
3. `Doctor.cs` (`Engines()`) — проверка `engines\aether\aether.exe` по образцу
   sing-box: файл есть, версия в журнале. `SupportReport.cs` — отпечаток файла
   (`Fingerprint`), строка рядом с sing-box.

### Этап 8. Учёт вокруг движения трафика

1. `src/Zephyron.Core/Connections/WatchContext.cs` — `EngineProcesses`
   (`{"sing-box.exe"}`) дополнить `"aether.exe"`: соединения движка правилами
   десинка не судятся.
2. `KillSwitch.cs` — найти exemptions для sing-box (исходящие движка фильтр
   пропускает) и добавить aether.exe тем же порядком: движок WARP обязан ходить
   наружу при включённом kill switch, иначе WARP-путь умирает вместе с фильтром.
3. `presets/*/lists/ipset-warp.txt` и секции «Cloudflare WARP API» — без изменений:
   диапазоны Cloudflare (162.159.192.0/24, 162.159.198.x и др.) и домен API у aether
   те же.

### Этап 9. Тесты (tests/Zephyron.Core.Tests)

Существующие: `SingBoxConfigCompilerTests`, `WarpTests`, `SingBoxSubscriptionTests`
— обновить под новый вид выхода (MASQUE → socks-объект с тегом, портами и `udp`),
профили Ways, удалённые `WarpRegistrationEdges`.

Новые:

1. `AetherServiceArgsTests` — `BuildStartInfo` по профилям: три способа, скан/фрагмент
   из настроек, `--upstream` при `exitThroughDetour`, порт из `--bind`.
2. `AetherIdentityTests` — валидаторы TOML (полный/пустой/чужой файл), конвертер
   `FromWarpConf` (файл с Reserved и без — отказ), запись атомарна.
3. `AetherRestartTests` — заметка перезапуска: штамп, повтор, чужая заметка не съедена.
4. Компилятор: инбаунд `warp-detour` и правило появляются только при детуре; порт
   резервируется (в `Reserved` локального прокси).

Прогон всех тестов — `dotnet test` (как сегодня; конфиг-тесты, где нужен настоящий
`sing-box check`, находят движок в `tools\` — тот же поиск добавить для `aether.exe`,
если проверяется `aether --help`).

### Этап 10 (вслед, не в этом релизе). Самообновление ядра aether

По образцу `CoreUpdateService` Se7en-Pro: манифест выпуска CluvexStudio/Aether,
zip-ассет `aether-windows-x86_64.zip`, сверка SHA-256, стейджинг в
`engines\aether\aether.exe` с удержанием прав администратора (ReplaceTarget с
откатом). Логика обновления самого Zephyron уже умеет «не даунгрейдить ядро» —
взять оттуда принцип. Отдельный PR после обкатки этапов 0–9.

## 5. Справочник интеграции

### 5.1. Командная строка aether v2.5.0 (сводка)

Полный список — `aether --help`. Используемые в плане:

| Флаг | Значение |
| --- | --- |
| `--bind 127.0.0.1:<port>` | локальный SOCKS5 (без авторизации — только петля!) |
| `--http-proxy 127.0.0.1:<port>` | парный HTTP-прокси (нам не нужен, не задаём) |
| `--log-level info` | журнал в stdout |
| `--masque` / `--warp` | протокол: MASQUE / WireGuard (в 2.5.0 эквивалент — `--protocol masque` / `--protocol warp`) |
| `--h2` / `--h3` | транспорт MASQUE (TLS/QUIC) |
| `--scan turbo\|balanced\|thorough\|verified\|ironclad` | автопоиск края Cloudflare |
| `--peer <ip:port>` / `--wg-peer <ip:port>` | свой узел вместо скана (MASQUE / WG) |
| `--upstream socks5://127.0.0.1:<port>` | все соединения через чужой прокси |
| `--fragment --fragment-size 16-32 --fragment-delay 2-10` | разрез TLS-приветствия (H2) |
| `--quick-reconnect` / `--no-quick-reconnect` | кэш последних рабочих краёв |
| `--validate-secs 12` | проверка дата-плоскости края |
| `--dns <список через запятую>` | резолверы движка |
| `-4` / `-6` / `--dual` | версия IP |
| `--exit-loc <spec>` | политика стран выхода: `DE,SE` — только эти, `!IR,AZ,RU` — все, кроме перечисленных |
| `--keepalive 5` | keepalive WG (профиль `--warp`) |
| `--register wg\|masque\|gool\|gool-classic\|mim\|all` | зарегистрировать identity и выйти |
| `--gool`, `--gool-classic`, `--mim` | gool (WireGuard в MASQUE, H2/H3), классический WARP-in-WARP, MASQUE-in-MASQUE |
| `--nat64 auto\|off\|CC[,CC]\|/96-префикс` | как gool достигает WireGuard-хопа: `auto` ищет публичный NAT64 в NL/GB/FI/US, который принимает `--exit-loc`, и при отсутствии ответа или с `--handshake-via` идёт напрямую; край/список/префикс задают свой; `off` — всегда напрямую |
| `--tor`, `--psiphon` | цепочка внутри WARP: WARP остаётся на `--bind`, второй SOCKS-выход носителя — на `--tor-bind`/`--psiphon-bind`; работает на любом транспорте |
| `--tor-reverse`, `--psiphon-reverse` | обратный режим: WARP поднимается через Tor/Psiphon по HTTP/2; `--wg` и `--gool-classic` отвергаются; `--register` идёт через носитель при любом протоколе |
| `--tor-bind <addr>`, `--psiphon-bind <addr>` | адреса второго SOCKS-входа (умолчания `127.0.0.1:1820` и `127.0.0.1:1821`; фактический порт — из проводки) |
| `--psiphon-mode auto\|cdn\|direct`, `--psiphon-region <CC>`, `--psiphon-bin <path>` | форма Psiphon, страна выхода Psiphon, свой `psiphon-tunnel-core.exe` |
| `--tor-pt [name=]<path>` | плагин транспорта для мостов Tor (по умолчанию `lyrebird.exe` из `pt/` рядом с `aether.exe`) |
| `--noize off\|light\|firewall\|balanced\|gfw\|aggressive` | шумовой профиль; пусто/auto — умолчание движка |
| `-4` / `-6` / `--dual` / `--ip v4\|v6\|both` | версия IP (настройка `AetherIpVersion`, auto — по IPv6 машины) |
| `--gool-peer`, `--nat64 auto\|off\|CC[,CC]\|/96` | внутренний узел gool и способ выхода через NAT64 |
| `--wiw-outer`, `--wiw-inner` | хопы классического WARP-in-WARP (отменяют скан) |
| `--mim-outer`, `--mim-inner` | хопы MASQUE-in-MASQUE (отменяют скан) |
| `--fragment-size <a-b>`, `--fragment-delay <a-b>` | размер и задержка фрагментов TLS-приветствия (H2 и WireGuard) |
| `--startup-secs`, `--reconnect-secs`, `--exit-loc-secs` | дедлайн запуска, пауза переподключения, перепроверка края |
| `--ech auto`, `--ech-dns`, `--ech-domain` | ECH (только TLS-профили; `--disable-grease`, `--disable-ocsp-stapling`, `--disable-sct`, `--disable-session-ticket`, `--disable-extension-permutation`, `--enable-ech-grease`) |
| `--tls-verify`, `--tls-ciphers`, `--tls13-ciphers`, `--tls-groups`, `--tls-key-shares`, `--tls-sigalgs`, `--tls-alps new\|old` | проверка сертификатов и порядок TLS (TLS 1.2-списки — только H2) |
| `--handshake-via <CC\|url>` | помощник HTTP/3-рукопожатия: только MASQUE/gool/mim H3, принуждает IPv4 (не с `-6`, `--h2` и reverse); прокси-URL не сочетается с `--upstream`; при регионе и без NAT64 `--exit-loc` по умолчанию равен региону |
| `--perf low\|medium\|high`, `--stats`, `--stats-secs`, `--log-level` | профиль ресурсов, статистика в журнал, уровень журнала |

Все перечисленные флаги сверены с `aether --help` выпуска v2.5.0 (полный
вывод — `C:\Temp\opencode\aether-help.txt` при работе; в репозитории не
хранится). Флаги, которых нет в справке конкретной сборки (будущий этап 10
обновления ядра), движок отверг бы как неизвестные — перед обновлением
ядра гейтить по `AetherCapabilities` (как в Se7en-Pro); сейчас поставка
закреплена на v2.5.0.

### 5.2. Переменные окружения

`AETHER_MASQUE_MTU` (MTU туннеля; в v2.5.0 буквально читается это имя),
`AETHER_WG_MTU` (дополнительно для WireGuard-профилей — по образцу Se7en-Pro),
`AETHER_MASQUE_VALIDATE_SECS`, `AETHER_WG_VALIDATE_SECS`, `AETHER_PERF_PROFILE`
(low/medium/high), `AETHER_STATS=1`, `AETHER_STATS_SECS` (статистика в журнал).
Для режимов и выбора выхода `AetherService.Environment` дополнительно выставляет
`AETHER_SOCKS` (`127.0.0.1:<SocksPort>`), `AETHER_UPSTREAM` (посредник подписки,
свой прокси или, в reverse-режиме, вход носителя), `AETHER_EXIT_LOC` /
`AETHER_EXIT_LOC_SECS` (политика и период перепроверки; при `--handshake-via`
регионом и без NAT64 — регион помощника), `AETHER_TOR=1` / `AETHER_TOR_BIND` /
`AETHER_TOR_PT` и `AETHER_PSIPHON=1` / `AETHER_PSIPHON_BIND` /
`AETHER_PSIPHON_MODE` / `AETHER_PSIPHON_REGION` / `AETHER_PSIPHON_BIN`.
Переменные выставляет `AetherService.Environment(profile, settings, wiring, keys)`
в `BuildStartInfo()`; `AETHER_MASQUE_SNI` и fragment-переменные дублируются
флагами `--masque-sni`, `--fragment`, `--fragment-size`, `--fragment-delay`,
поэтому отдельно не задаются. MTU, validate, perf и stats вынесены в
настройки; умолчания — 1280, 12 с, auto, выкл.

### 5.3. Файлы identity (рабочий каталог `runtime\aether`)

`aether-masque.toml` — запись MASQUE (то, чем живёт встроенный WARP):

```toml
device_id = "…"
access_token = "…"
cert_pem = "-----BEGIN CERTIFICATE-----…"
key_pem = "<PEM закрытого ключа записи>"
cert_issued_at = 1765000000
ipv4 = "172.16.0.2"
ipv6 = "2606:4700:110:…"
wg_private_key = "<b64>"
wg_peer_public_key = "<b64>"
client_id = "<b64 3 байта>"
organization = ""
gateway_proxy = ""
assigned_endpoint = "162.159.192.1:2408"
```

Валидность MASQUE-записи: есть `device_id`, `access_token`, сертификат и ключ,
`cert_issued_at` не в будущем и моложе ~года. `aether.toml` — WireGuard-запись
(без `cert_*`). `*-lastconn.toml` — кэш последних краёв (гасить при смене способа не
нужно, aether сам игнорирует чужие).

### 5.4. Маркеры журнала (stdout, для чтения службой)

`socks5 server listening` — SOCKS-порт слушается; `using cloudflare edge <ip>` — выбран
край; `MASQUE transport: <t> to …` — транспорт; `candidate ok` — скан нашёл узел;
`selected MASQUE gateway <ip>` / `selected WireGuard endpoint <ip>` — лучший узел;
`tls established` — рукопожатие; `connect-ip status: 200` — туннель запрошен;
`tunnel established` / `handshake_confirmed` — данные подтверждены; `tunnel validated` —
дата-плоскость проверена; `cached … no longer answers` — кэш устарел, скан заново.

### 5.5. Референсы в Se7en-Pro (что откуда снято)

- `Se7enPro/Services/Aether/AetherEngine.cs` — сборка аргументов, `StdinPrimer`,
  разбор строк журнала, `ReadyTimeout` по режиму скана;
- `Se7enPro/Services/Aether/AetherExtras.cs` — `--upstream`-аргументы, lastconn-кэш,
  гейтинг необязательных флагов;
- `Se7enPro/Services/Aether/AetherCapabilities.cs` — проба `--help` и `--version`
  с кэшем (для будущего гейтинга);
- `Se7enPro/Services/Identity/IdentityProvisioner.cs` — формат TOML (§5.3), валидаторы,
  `aether --register … --upstream …` перед стартом;
- `Se7enPro/Services/CoreUpdateService.cs` — обновление ядра с SHA-256 (этап 10).

### 5.6. Расширенные транспорты и настройки (19.12, эталон Se7en-Pro)

**Профили (`Warp.AetherProfile`, порядок `Warp.Ways`).** Индексы 0–2
сохранены прежними (у существующих установок `runtime\warp-way.txt` не
сбивается), новые транспорты добавлены следом и входят в круг сторожа:

| # | Профиль | Флаги запуска | `--register` | Записи identity (`runtime\aether`) |
| --- | --- | --- | --- | --- |
| 0 | `MasqueH2` | `--masque --h2` | `masque` | `aether-masque.toml` |
| 1 | `MasqueH3` | `--masque --h3` | `masque` | `aether-masque.toml` |
| 2 | `WireGuard` | `--warp --keepalive 5` | `wg` | `aether.toml` |
| 3 | `GoolH2` | `--gool --h2` | `gool` | `aether-masque.toml` + `aether-masque-gool.toml` |
| 4 | `GoolH3` | `--gool --h3` | `gool` | `aether-masque.toml` + `aether-masque-gool.toml` |
| 5 | `GoolClassic` | `--gool-classic` | `gool-classic` | `aether.toml` + `aether-secondary.toml` |
| 6 | `MimH2` | `--mim --h2` | `mim` | `aether-masque.toml` + `aether-masque-secondary.toml` |
| 7 | `MimH3` | `--mim --h3` | `mim` | `aether-masque.toml` + `aether-masque-secondary.toml` |

- Свой `warp.conf` (`Warp.FileServer() is not null`) всегда идёт профилем
  `WireGuard`: выбор транспорта в карточке для него недоступен, узел и
  запись — из файла (`--wg-peer <Endpoint>`), сторож его не трогает.
- Перед стартом `AetherService.BeforeStartAsync` проверяет
  `AetherIdentity.HasValidFor(workDir, profile)` и при отсутствии полного
  набора записей регистрирует нужную цель через посредника подписки:
  `aether --register <target> --upstream socks5://127.0.0.1:<detourPort>`
  (одна команда заводит и пару записей для gool/mim/gool-classic).
- При вышестоящем прокси (посредник подписки или свой `--upstream` из
  настроек) H3-профили принудительно идут по HTTP/2: прокси несёт только TCP.
- `Warp.ActiveWay()` — живой профиль для подписей: у своего файла
  `WireGuard`, иначе `Warp.ReadWay()`.
- Выбор транспорта человеком в карточке WARP: меню «Транспорт» пишет
  `runtime\warp-way.txt` и оставляет записку `AetherRestartNote` — надзор
  перезапускает только движок aether, не трогая sing-box и десинк. Сторож
  `WarpWatch` по-прежнему меняет способ после трёх промахов подряд.
- **Петля в полном перехвате.** В `route.rules` конфига sing-box сразу после
  `sniff` стоит правило `process_name: ["aether.exe"] → direct`: в режиме
  «всё через VPN» без десинка соединения самого движка к Cloudflare иначе
  попадают в TUN и возвращаются в его же SOCKS-выход, туннель не поднимается,
  а регистрация gool-classic/mim не проходит. `direct` привязан к физическому
  интерфейсу (`auto_detect_interface`), поэтому петля рвётся. Правило не
  относится к маршрутизации трафика TUN — тесты порядка DoH-отказа и входа
  проверки его пропускают.
- **Живая проверка 19.12 (полный TUN, WARP включён, сторонний туннель
  отключён).** Записи всех профилей в `runtime\aether` движок завёл сам:
  `aether-masque.toml` (H2/H3), `aether.toml` (WireGuard),
  `aether-masque-gool.toml` (gool), `aether-secondary.toml` (gool-classic),
  `aether-masque-secondary.toml` (mim). Поднялись и дали `warp=on` шесть
  профилей: MASQUE H2/H3, gool H2/H3, MASQUE-in-MASQUE H2/H3. Прямой
  WireGuard и классический WARP-in-WARP (`--warp`, `--gool-classic`) на этой
  сети не находят UDP-узел Cloudflare: движок перебирает все профили шума и
  пишет `scan deadline reached with no endpoint` (на принудительном
  `--wg-peer` — `verify timeout`), standalone без приложения так же — сеть
  режет прямой WireGuard. Это не ошибка интеграции; `--gool` работает, потому
  что несёт WireGuard внутри MASQUE. Сторож WARP меняет способ после трёх
  промахов.

**Настройки в `AppSettings` (старые файлы читаются умолчаниями).**

- Общие: `AetherScanMode` (turbo/balanced/thorough/verified/ironclad),
  `AetherNoize` (auto/off/light/firewall/balanced/gfw/aggressive; auto — флаг
  не передаётся), `AetherIpVersion` (auto/4/6/dual), `AetherMtu` (576–1380,
  умолчание 1280), `AetherCacheEdges`, `AetherFragment` (H2 и gool H2),
  `AetherFragmentWireguard` (WireGuard и классический gool), `AetherFragmentSize`
  (умолчание `16-32`), `AetherFragmentDelay` (`2-10`), `AetherExitLoc` (политика
  стран выхода `--exit-loc`: `DE,SE` — только эти, `!IR,AZ,RU` — все, кроме
  перечисленных; пусто — без проверки), `AetherExitLocSecs`, `AetherValidateSecs`
  (1–300, 12), `AetherStartupSecs`, `AetherReconnectSecs`, `AetherLogLevel`
  (error/warn/info/debug/trace), `AetherPerfProfile` (auto/low/medium/high),
  `AetherStats`, `AetherStatsSecs`.
- TLS и MASQUE: `AetherMasqueSni`, `AetherHandshakeVia`, `AetherEch`,
  `AetherEchDns`, `AetherEchDomain`, `AetherTlsVerify`, `AetherTlsCiphers`,
  `AetherTls13Ciphers`, `AetherTlsGroups`, `AetherTlsSigalgs`,
  `AetherTlsKeyShares`, `AetherTlsAlps` (new/old), `AetherDisableGrease`,
  `AetherDisableOcspStapling`, `AetherDisableSct`, `AetherDisableSessionTicket`,
  `AetherDisableExtensionPermutation`, `AetherEnableEchGrease`.
  `--handshake-via` передаётся только MASQUE/gool/mim H3, принуждает `-4`,
  не работает с `-6`, `--h2`, reverse и с прокси-URL поверх `--upstream`;
  его регион по умолчанию становится `--exit-loc`, пока не задан свой NAT64
  (край/список/префикс), а `--nat64 auto`/пусто с помощником идут в `off`
  (напрямую). TLS 1.2-списки (`--tls-ciphers`, `--tls-groups`) — только на HTTP/2.
- Свои узлы и посредник: `AetherManualPeer` (`--peer`, а для WireGuard
  `--wg-peer`), `AetherGoolPeer` (`--gool-peer`), `AetherGoolNat64` (`--nat64`;
  auto/off сохраняют регистр, список стран — верхний), `AetherWiwOuterPeer` /
  `AetherWiwInnerPeer` (`--wiw-outer`/`--wiw-inner`), `AetherMimOuterPeer` /
  `AetherMimInnerPeer` (`--mim-outer`/`--mim-inner`), `AetherUpstreamProxy`
  (`--upstream`, только `socks5://`, `socks5h://`, `http://`, `https://`).
  Заданный узел заменяет `--scan`; у своего файла WARP узел важнее ручного.
- Режимы-носители Tor/Psiphon: `AetherCarrierMode` (`direct`/`tor`/`psiphon`/
  `tor-reverse`/`psiphon-reverse`), `AetherTorBind` (`127.0.0.1:1820`),
  `AetherPsiphonBind` (`127.0.0.1:1821`), `AetherPsiphonMode` (`auto`/`cdn`/
  `direct`), `AetherPsiphonRegion` (две буквы), `AetherPsiphonBin`, `AetherTorPt`.

**Режимы Tor/Psiphon и выбор страны (19.12).**

- **Цепочка** (`--tor`/`--psiphon`) работает на любом транспорте: основной
  `--bind` остаётся WARP-выходом (`AetherSocksPort`), а второй SOCKS-выход
  носителя слушает на `--tor-bind`/`--psiphon-bind`. Компилятор sing-box больше
  не перенаправляет WARP-выход на порт носителя: `AetherCarrierPort` нужен
  только для выдачи свободного порта и проводки.
- **Обратный режим** (`--tor-reverse`/`--psiphon-reverse`) поднимает WARP через
  носитель: TLS-профили принудительно идут по HTTP/2 (`--h2`), `WireGuard` и
  классический `--gool-classic` отвергаются (обёртка не передаёт им флаги
  носителя, окно предупреждает; свой файл WARP всегда WireGuard, поэтому
  reverse к нему не применяется). Регистрация (`--register`) в reverse-режиме
  идёт через носитель при любом протоколе, включая `wg` и `gool-classic`, и не
  требует посредника подписки. Свой `--upstream` и посредник подписки в reverse
  не используются; `AETHER_UPSTREAM` указывает на вход носителя
  (`socks5://<host>:<CarrierPort>`), `--handshake-via` отключён.
- **Адреса и бинарники.** Настройки хранят хост и желаемый порт
  `--tor-bind`/`--psiphon-bind`, фактический порт при запуске берётся из
  `AetherWiring.CarrierPort`, который `TunnelConfig` выбирает через
  `EnginePorts.Pick(AetherService.PreferredCarrierPort(settings), …)`
  (занятый сдвигается; в `runtime\aether.json` поле читается со старых файлов
  умолчанием `21843`). Бинд проверяется как IP или `localhost` плюс порт
  1–65535. `AetherPsiphonBin` (`--psiphon-bin`) и `AetherTorPt` (`--tor-pt`)
  перекрывают поиск в `pt\` рядом с `aether.exe`, затем рядом с ним и в `PATH`.
  В официальном архиве v2.5.0 уже лежат `pt\lyrebird.exe` и
  `pt\psiphon-tunnel-core.exe`; `build.cmd`/`pack.cmd` копируют `tools\aether\`
  целиком вместе с `pt\` и `LICENSES\`.
- **Процессы и TUN.** Помощники `psiphon-tunnel-core.exe`, `lyrebird.exe` и
  `tor.exe` добавлены в `AetherService.EngineProcessNames`, `WatchContext`,
  `SupervisorHost` (исключение kill switch), правило TUN-обхода sing-box и
  список остановки деинсталлятора — их трафик не должен заворачиваться в TUN
  или резаться фильтром.
- **Выбор страны в карточке.** «Страна выхода» зависит от транспорта: у gool —
  `--nat64` (`auto`, `off` или страны NL/GB/FI/US), у H3 —
  `--handshake-via` регионом (только если найден `psiphon-tunnel-core.exe`, нет
  reverse, вышестоящего прокси/посредника и `-6`; иначе кнопка недоступна с
  причиной в предупреждении). Посредник подписки вынесен в отдельную кнопку
  «Посредник WARP»; в reverse он отключён. Поле «Страны выхода (--exit-loc)»
  принимает полную политику (`DE,SE`, `!IR,AZ,RU`), проверяется
  `AetherService.NormalizeExitLoc` и восстанавливается при ошибке. Кнопка
  «Режим Tor/Psiphon» выбирает `AetherCarrierMode`, при reverse несовместимый
  транспорт автоматически переводится на следующий совместимый
  (`Warp.WaysFor`/`Warp.NextWay`), а несовместимости, отсутствие бинарников и
  игнорируемые handshake/upstream показываются предупреждением под кнопкой.

**Карточка WARP (`VpnView.xaml`).** Вместо строки «Движок» — кнопка
«Транспорт» с меню совместимых с режимом профилей (кроме своего файла; в
reverse WireGuard и классический gool скрыты). Ниже — «Скан краёв»,
«Шум (noize)», «IP-версия», «Резать TLS-приветствие», «Фрагменты: размер и
задержка», «Резать приветствие WireGuard», «Помнить рабочие края», «Страны
выхода (--exit-loc)» (политика и период перепроверки), «MTU», «MASQUE SNI»,
«Handshake via»; в свёрнутых разделах «Свои узлы и посредник» (включая
«Посредник WARP»), «Tor и Psiphon (эксперимент)» (режим, привязки, форма и
регион Psiphon, свои `--tor-pt`/`--psiphon-bin`) и «TLS, ECH и
производительность». Правка сохраняет `AppSettings` и оставляет записку
перезапуска aether. Поля проверяются на месте: диапазоны (MTU, секунды,
размеры фрагментов), формат прокси, политика стран и адреса привязки; при
ошибке значение восстанавливается, а причина пишется в строку состояния.

**Усиление интеграции (19.12.2026).** Отдельные части усиления, не меняющие
формат существующих настроек (новые поля имеют умолчания):

- **Capabilities движка.** `AetherCapabilities.ForEngine` один раз на версию
  файла (кэш по пути, времени изменения и размеру) запускает `aether --help` и
  `aether --version` без сети и разбирает флаги/версию. `AetherService.Arguments`,
  `Environment` и `RegistrationArguments` через `OK(flag)` не передают
  необязательный флаг, которого нет в справке: после обновления ядра
  возможность отключается, а не роняет запуск. Неизвестный движок (справка не
  ответила) не гейтится. `AetherDiagnostics` показывает число отброшенных
  флагов.
- **Фактический выход.** `AetherEgress.CheckAsync` ходит через SOCKS движка
  (`AetherSocksPort`) на `https://www.cloudflare.com/cdn-cgi/trace`, разбирает
  `ip/loc/colo/warp` и сверяет страну с `--exit-loc` через `ExitLocAllows`.
  `CheckAllAsync` дополнительно проверяет второй SOCKS-выход носителя
  (`AetherCarrierPort`) для цепочки Tor/Psiphon, а для Psiphon — регион.
  Сеть — только по кнопке «Проверить выход WARP»/«Проверить выход носителя»
  или `zy aether check`; при старте запросов нет.
- **Строгий режим носителя.** `AetherCarrierStrict` (по умолчанию `false`,
  старые файлы ведут себя как раньше). При включённом режиме
  `AetherService.CarrierGate` до регистрации и старта отказывает с причиной,
  если reverse несовместим с профилем, движок не знает флаг носителя или не
  найден `lyrebird.exe`/`psiphon-tunnel-core.exe`; отказ виден в
  `ValidatePrerequisites`, карточке WARP, `Doctor.Engines` и диагностике вместо
  тихого прямого выхода.
- **Опции Tor/Psiphon.** Новые поля `AppSettings`: `AetherTorBridgeMode`
  (`default`/`bridges` → `--tor-bridges`/`off` → `--no-tor-bridges`),
  `AetherTorBridgeLines` (`--tor-bridge` на каждую строку, `;`/перенос,
  `#`-комментарии пропускаются), `AetherTorBridgeFile` (`--tor-bridge-file`),
  `AetherTorRelays` (`--tor-relays`: `auto`/`only`/`off`/число),
  `AetherTorRelayPorts` (`--tor-relay-ports`: `web`/`any`),
  `AetherPsiphonCdnIps`/`AetherPsiphonCdnSni`/`AetherPsiphonCdnSets`
  (`--psiphon-cdn-*`, списки через запятую/пробел/`;`, дубли убираются).
  Аргументы проходят общий capability-гейт; поля есть в свёрнутой секции
  «Tor и Psiphon» карточки.
- **Пресеты стран выхода.** Кнопка «Пресет» рядом с полем политики
  `--exit-loc` предлагает «Без проверки», `!IR,AZ,RU`, `!RU,BY,IR,KP`,
  `DE,SE`, NAT64-страны gool `NL,GB,FI,US` и список Европы; значение
  нормализуется и сохраняется тем же путём, что ручной ввод.
- **Диагностика и обслуживание.** `AetherDiagnostics.Capture/Text` (секция
  «Диагностика и обслуживание aether» в карточке, `Doctor.Engines`,
  `SupportReport.Live` → `aether.txt`, `zy aether info`) показывает версию,
  SHA-256 и размер `aether.exe`, профиль, режим и гейт носителя, реальные
  аргументы и окружение с маскировкой логинов/паролей (`***@`) и секретов,
  порты и их прослушивание, помощников `pt/`, осмотр записей
  `AetherIdentity.Inspect` (валидность, срок сертификата) и хвост
  `runtime\aether.log` (12 строк, `LogSecrets.Scrub`). `AetherIdentity.Reset`
  удаляет пять файлов записей; кнопка «Сбросить регистрацию» и
  `zy aether reset` при своём `config\warp.conf` отказывают с пояснением.
  `SupportReport` также кладёт `aether.log` в список журналов.
- **Обновление ядра.** `AetherUpdate` спрашивает
  `api.github.com/repos/CluvexStudio/Aether/releases/latest` (при отказе API —
  страницу `releases/latest`), берёт `aether-windows-x86_64.zip`, SHA-256 из
  поля `digest` (`sha256:…`) или из парного `.sha256`/`SHA256SUMS`-ассета.
  Без контрольной суммы установка отклоняется. `ApplyAsync` скачивает в
  `runtime\aether-update`, сверяет размер и SHA-256, распаковывает, требует
  ответа нового `aether.exe` на `--help`/`--version`, проверяет, что ядро
  понимает все флаги текущих `Arguments` (`RequiredFlags`), отказывает при
  запущенных `*.exe` в `engines\aether`, делает бэкап в
  `runtime\aether-update\backup` и заменяет `engines\aether` целиком (с `pt\`
  и `LICENSES\`), откатываясь при ошибке копирования. `RollbackAsync`
  возвращает бэкап. В карточке — кнопки «Проверить обновление ядра»,
  «Обновить ядро» и «Откатить ядро»; на время замены движки останавливаются
  `EngineControl.StopAsync` и поднимаются обратно.
- **CLI.** `zy aether info|check|reset|update [--check]|rollback` вызывает те же
  библиотеки без GUI; `info/reset` без сети, `check/update` — только по явной
  команде.
- **Упаковка без дублей.** Если `sing-box.exe`/`tg-ws-proxy.exe` лежат прямо в
  `tools\` (flat-раскладка), `build.cmd`/`pack.cmd` копируют только нужные
  файлы движка (`sing-box.exe`, `wintun.dll`, `libcronet.dll`, `LICENSE` или
  `tg-ws-proxy.exe`), а не весь `tools\` с `aether\`, `zy\` и другими
  движками. Для вложенного каталога выпуска поведение прежнее (robocopy /E).
  Это убрало раздувание архива примерно на 220 МБ дублей.
- **Тесты.** `tests\Zephyron.Core.Tests\AetherHardeningTests.cs` покрывает
  разбор справки/версии, гейт флагов, строгий режим, нормализацию и аргументы
  Tor/Psiphon, разбор трассировки и проверку политики, `Inspect`/`Reset`,
  маскировку и диагностику, разбор/проверку/отказы обновления и соответствие
  `RequiredFlags` реальным аргументам.

## 6. Риски и развязки

1. **AGPL-3 движка.** Отдельный процесс, без линковки и без общих структур — агрегация.
   Обязательство: исходники по ссылке (THIRD-PARTY, About). Не класть код aether в
   репозиторий и не линковать его библиотекой — тогда AGPL не расползается на Zephyron.
2. **Порядок готовности.** SOCKS-порт aether слушает раньше туннеля; «Главной» это
   видно как живой движок и мёртвый выход — то же поведение, что сегодня при WARP
   (TunnelReadiness: здоров «примерно через полминуты»). Проверка прохода трафика
   (VerifyTraffic) уже учитывает такой случай.
3. **Порты.** 21841/21842/21843 выбраны вне служебных (9090, 21090, 2080/21080) —
   это SOCKS WARP, вход-посредник и второй выход носителя; занятый порт сдвигается
   при сборке, фактический пишется в конфиг и `runtime\aether.json`, откуда его
   читает служба. Адреса носителей (`--tor-bind`/`--psiphon-bind`) хранят хост в
   настройках, а порт берут из той же проводки; winnat-машина (Hyper-V) резервирует
   случайные диапазоны, поэтому пробная привязка обязательна для всех трёх.
4. **UDP.** SOCKS-выход sing-box с `udp: true`; aether поддерживает дейтаграммы
   (замер Se7en: WireGuard через aether UDP несёт). Если у оператора UDP душится —
   профиль MASQUE/H2 это и закрывает.
5. **Регистрация за закрытым оператором.** Прямая не прошла — `--register` через
   детур-сервер подписки (этап 1, BeforeStartAsync). Если и детура нет — WARP честно
   не поднимается, как сегодня; десинк по домену API остаётся подстраховкой.
6. **Стоп/сон.** aether в `ProcessJob` супервизора, осиротевшие экземпляры чистит
   StartupSweep (этап 4, п. 4). TUN он не поднимает — риска «осиротевший адаптер» нет.
7. **Нагрузка.** aether однопроцессный, socks-режим без TUN; EngineLoad покажет его
   строкой «aether» — сравнение с winws2 (доля ядра) станет видно сразу.
8. **Откат.** Ветка компилятора держит всё новое за `WarpEnabled && FileServer() is
   null`; при выключенном WARP конфиг байт-в-байт прежний. Полный откат — вернуть
   ветку MASQUE в `BuildOutbound` (один коммит, тесты не отпускают регрессию).

## 7. Чек-лист приёмки

- [ ] Сборка `build.cmd`/`pack.cmd` кладёт оба движка; деинсталлятор гасит оба.
- [ ] WARP включён, свежая установка: регистрация прошла, выход `warp=on`
      (`cloudflare.com/cdn-cgi/trace`), «Главная» показывает выход «Cloudflare WARP».
- [ ] Все три способа поднимаются; сторож меняет способ после трёх промахов, sing-box
      при этом не перезапускается (соединения не рвутся).
- [ ] Страна выхода: выбран сервер подписки в `WarpCountryTag` — трассировка видит
      страну сервера; без страны — страну края.
- [ ] Регистрация на закрытом операторе: проходит через детур-сервер подписки
      (журнал aether: `identity ready`), без детура — честный отказ в карточке.
- [ ] Свой файл `warp.conf` (первая фаза): работает как раньше через sing-box;
      вторая фаза — с `Reserved` поднимается aether, без — отказ с пояснением.
- [ ] Kill switch включён: WARP-путь жив, фильтр не душит aether.
- [ ] Локальный прокси Telegram не садится на 21841/21842; winnat-машина (Hyper-V)
      собирает конфиг на других портах и работает.
- [ ] Тесты: `dotnet test` зелёный, новые файлы этапа 9 на месте.
- [ ] «О программе», THIRD-PARTY, отчёт поддержки: aether с версией и отпечатком.

---

*История вопроса — docs/warp.md и замечания в `src/Zephyron.Subscriptions/Warp.cs`
(замеры 23.09–13.12 относятся к sing-box-клиенту WARP и с его уходом становятся
архивом). Идея «WARP поверх MASQUE» из docs/ideas.md, п. 9 — в aether это `--gool`,
кандидат на включение после обкатки.*
