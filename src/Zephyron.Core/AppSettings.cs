using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Zephyron.Core.Rules;

namespace Zephyron.Core;

/// <summary>
/// Выбор пользователя: что запускать и как.
/// </summary>
/// <remarks>
/// Появились ради меню. До него режим жил в файле правил, а пресет и сервер —
/// в аргументах командной строки, и запомнить выбор между запусками было негде.
/// Здесь же лежит то, что человек выбирает руками; сами правила остаются
/// в своём YAML и этим файлом не переписываются.
/// </remarks>
public sealed record AppSettings
{
    /// <summary>Ссылка на подписку.</summary>
    public string? SubscriptionUrl { get; init; }

    /// <summary>
    /// Базовый файл правил. Поверх него накладывается пользовательский слой
    /// из <see cref="Rules.UserRulesFile.DefaultPath"/>.
    /// </summary>
    /// <remarks>
    /// По умолчанию — рабочий <c>rules.yaml</c>, а не <c>rules.example.yaml</c>.
    /// Ссылка на пример однажды уже стоила поломки: конфиг пересобрался
    /// из примера, и Telegram потерял маршрут через VPN.
    /// </remarks>
    public string RulesPath { get; init; } = Path.Combine("config", "rules.yaml");

    /// <summary>
    /// Режим работы. Перекрывает значение из файла правил.
    /// </summary>
    /// <remarks>
    /// Перекрытие, а не правка YAML: файл правил пишет человек, там комментарии
    /// и порядок строк, и лезть в него из меню значит рано или поздно его испортить.
    /// </remarks>
    public OperatingMode Mode { get; init; } = OperatingMode.Selective;

    /// <summary>
    /// Поднимать ли winws2; <c>null</c> — выводится из режима.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Допускает пустоту намеренно, и это устройство перехода. У людей
    /// в настройках записан режим и больше ничего; прочитав пустое поле
    /// как «выключено», мы сняли бы им десинк молча — при том, что они
    /// ничего не просили.
    /// </para>
    /// <para>
    /// Пустое значит «не задавали», и тогда ответ берётся у режима.
    /// Заполняется оно при первом же щелчке по выключателю, и с этого
    /// мгновения решает уже оно.
    /// </para>
    /// </remarks>
    public bool? DesyncEnabled { get; init; }

    /// <summary>Поднимать ли туннель; <c>null</c> — выводится из режима.</summary>
    public bool? TunnelEnabled { get; init; }

    /// <summary>
    /// Отправлять в туннель всё, включая «напрямую» и «десинк».
    /// </summary>
    /// <remarks>
    /// <para>
    /// См. <see cref="EngineChoice.IgnoreExclusions"/>. До 23.09 отменяла
    /// одно правило, на российские сети; ключ в файле остался прежним,
    /// чтобы записанный выбор не пропал при обновлении.
    /// </para>
    /// <para>
    /// Допускает пустоту наравне с прочими тремя, и это выяснилось
    /// проверкой. Прежний режим «без исключений» означал в точности эту
    /// настройку, и у того, кто им пользовался, поле не записано — а
    /// прочитанное как «выключено» вернуло бы ему российские сети
    /// напрямую, молча изменив поведение.
    /// </para>
    /// </remarks>
    [JsonPropertyName("IgnoreRussianExclusions")]
    public bool? IgnoreExclusions { get; init; }

    /// <summary>
    /// Что поднято, двумя выключателями.
    /// </summary>
    /// <remarks>
    /// Задумка владельца 21.09: вместо одного поля с пятью значениями —
    /// два выключателя движков и охват туннеля. Прежний режим остаётся
    /// и выводится отсюда: на его языке говорят конфиг движка, отчёты
    /// и правила, и переводить их все разом значило бы менять полпрограммы
    /// одной правкой.
    ///
    /// В файл не пишется: собирается из <see cref="DesyncEnabled"/>,
    /// <see cref="TunnelEnabled"/> и <see cref="IgnoreExclusions"/>, а при
    /// чтении выводится заново. Прежде блок «Engines» ложился в zephyron.json
    /// вместе с вычисляемыми TunnelTakesAll, DesyncRuns и прочими — и читался
    /// как второе, спорящее с первым место тех же настроек.
    /// </remarks>
    [JsonIgnore]
    public EngineChoice Engines
    {
        get
        {
            var fromMode = EngineChoice.FromMode(Mode);

            return new EngineChoice
            {
                Desync = DesyncEnabled ?? fromMode.Desync,
                Tunnel = TunnelEnabled ?? fromMode.Tunnel,
                IgnoreExclusions = IgnoreExclusions ?? fromMode.IgnoreExclusions,
            };
        }
    }

    /// <summary>
    /// Записывает выбор — и выключатели, и выведенный из них режим.
    /// </summary>
    /// <remarks>
    /// Режим пишется тоже, а не только выключатели. Его читают конфиг
    /// движка, отчёты и консоль, и оставленный отставшим он развёл бы
    /// показания: окно говорило бы одно, движок делал другое.
    /// </remarks>
    public AppSettings With(EngineChoice choice) => this with
    {
        Mode = choice.Mode,
        DesyncEnabled = choice.Desync,
        TunnelEnabled = choice.Tunnel,
        IgnoreExclusions = choice.IgnoreExclusions,
    };

    /// <summary>Название пресета Zapret; <c>null</c> — не запускать десинк.</summary>
    /// <remarks>
    /// <para>
    /// По умолчанию — Universal V12 Lite: он идёт в сборке и покрывает больше всего
    /// случаев. Пустое значение означало бы, что при первом запуске десинк
    /// молча не работает, а человек об этом узнаёт по неоткрывающимся сайтам.
    /// Если такого пресета нет, обзор состояния скажет об этом прямо.
    /// </para>
    /// <para>
    /// Был V8, стал V9: тот же набор плюс семь секций с рецептами, которые
    /// владелец подобрал вручную и проверил на живой сети — Valheim,
    /// Instagram, Facebook, SoundCloud, Speedtest, Medium, VirusTotal.
    /// Прежде они жили переопределениями в rules.user.yaml и терялись
    /// при сбросе настроек; теперь это часть пресета.
    /// </para>
    /// <para>
    /// Был V9, стал V10: те же секции, но имена в них идут списками.
    /// В V9 они стояли строкой <c>--hostlist-domains</c>, а она поддоменов
    /// не покрывает, и www.facebook.com проходил мимо своей секции.
    /// Плюс GitHub и приложение Bluesky, которым рецепт выбран после V9.
    /// </para>
    /// <para>
    /// Был V10, стал V11 Lite (владелец, 03.10) — по замерам того же дня.
    /// UDP в winws2 — только QUIC, голос Discord и AnyDesk: всё прочее под
    /// перехватом платило winws2 за каждый новый поток, игры в том числе.
    /// «discord.com (IP fallback)» стоит последней — её подделка SYN нужна
    /// сайтам Cloudflare, а ClientHello достаётся их секциям по именам; и своя
    /// секция для Cloudflare 8.6.112.x. На 14 нейтральных сайтах — 31 удачное
    /// рукопожатие из 42 против 12–18 у V10; полная проверка блокировок —
    /// 149 имён из 153.
    /// </para>
    /// <para>
    /// Был V11 Lite, стал V12 Lite (владелец, 19.10): тот же пресет и секция
    /// «Hetzner TCP» над IP fallback. Провайдер пускает к иностранному хостингу
    /// только «белые» имена; замер 19.10 на V12 Lite, A/B/A профилем pass:
    /// ответ API 7tv в 112 КБ — 10 из 10 с секцией, 0 из 5 без неё;
    /// www.hetzner.com и docs.hetzner.com — 4 из 4 и 0 из 2, nextcloud.com —
    /// 4 из 4 и 1 из 2; keys.openpgp.org, forum.syncthing.net и framagit.org
    /// открываются и так, с секцией — тоже (12 из 12).
    /// </para>
    /// <para>
    /// Смена касается только новых установок. Настройки переживают обновление
    /// намеренно — в них работа человека, — поэтому у тех, кто уже запускался,
    /// останется прежний выбор, и меняется он в меню. Исключения — разовые
    /// переводы по слову владельца: всех на V11 Lite (<see cref="PresetOnce"/>,
    /// 03.10), с V11 Lite на V12 Lite (<see cref="LiteToV12Once"/>, 19.10)
    /// и с V12 Lite на Zephyron Adaptive (<see cref="AdaptiveOnce"/>, 15.11).
    /// </para>
    /// <para>
    /// Был V12 Lite, стал Zephyron Adaptive (владелец, 15.11): тот же пресет,
    /// но YouTube сам меняет рецепт, когда провайдер начинает резать прежний
    /// (circular, как в z2k и Zapret GUI 2.44), а QUIC YouTube, не прошедший
    /// с подделкой, глушится — браузер уходит на TCP. Провайдеры меняют правила
    /// для YouTube по нескольку раз за день, а один рецепт этого не переживает.
    /// </para>
    /// </remarks>
    // null = «не запускать»: без Never он пропадал при записи и читался как умолчание.
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? PresetName { get; init; } = DefaultPresetName;

    public const string DefaultPresetName = "Zephyron Adaptive V2";

    /// <summary>Прежнее умолчание (15.11–13.12): в нём одном сторож YouTube меняет рецепт.</summary>
    public const string AdaptivePresetName = "Zephyron Adaptive";

    /// <summary>Тег сервера либо <c>null</c> для автоподбора по задержке.</summary>
    public string? PreferredServer { get; init; }

    public string ProxyConfigPath { get; init; } = Path.Combine("runtime", "singbox.json");

    /// <summary>Заводить в туннель только трафик прокси.</summary>
    public bool ProxyOnly { get; init; } = true;

    /// <summary>Проверять не только порт, но и реальный проход трафика.</summary>
    public bool VerifyTraffic { get; init; } = true;

    /// <summary>Включена ли проверка прохода разовым переводом (09.11); <c>null</c> — ещё нет.</summary>
    public bool? VerifyTrafficReset { get; init; }

    /// <summary>Окно было развёрнуто на весь экран — так и открыть в следующий раз.</summary>
    public bool WindowMaximized { get; init; }

    /// <summary>
    /// Как движок туннеля спрашивает имена: напрямую, через туннель или сам решает.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Через туннель запрос от прочего трафика неотличим, и перекрыть его
    /// отдельно нельзя — в августе 2026 несколько российских операторов
    /// перекрывали прямой DoH. Цена — зависимость от туннеля: 30.09 у владельца
    /// при «через туннель» заминка выхода клала DNS всей машины.
    /// </para>
    /// <para>
    /// «Авто» — по умолчанию с 05.10 (владелец): через туннель, пока он
    /// пропускает трафик, и напрямую, пока он не прогрет или мёртв. Решает
    /// надзор переключателем пути DNS в движке (SingBoxService). Прежний
    /// выключатель «через туннель» (<c>DnsThroughTunnel</c>) не читается:
    /// у всех, кто обновился, стоит «авто».
    /// </para>
    /// <para>
    /// Без туннеля («Десинк») «авто» значит «напрямую»: поднимать движок
    /// ради одного DNS (<see cref="NeedsDnsEngine"/>) — только по прямому
    /// выбору «через туннель».
    /// </para>
    /// </remarks>
    public DnsRoute DnsVia { get; init; } = DnsRoute.Auto;


    /// <summary>Апстрим DNS; адресом, не именем.</summary>
    /// <remarks>
    /// 8.8.4.4, а не 8.8.8.8: с 3 июля многие операторы закрыли 8.8.8.8
    /// по TCP — DoH и DoT, — а 8.8.4.4 оставили (вики Zapret GUI). Туннель
    /// ходит к апстриму именно по DoH, и там, где закрыто, он оставался
    /// без имён. У владельца 27.09 отвечают оба, 200 за 80 мс, так что
    /// смена ничего не стоит и там, где блокировки нет.
    /// </remarks>
    public string DnsServer { get; init; } = GoogleDns;

    /// <summary>
    /// Сама раз в 6 часов менять мёртвые пины к посредникам на живые и следовать
    /// за посредником, переехавшим на новый прокси (<c>PinRefresh</c>).
    /// </summary>
    /// <remarks>
    /// Включено по умолчанию: замена идёт с проверкой — только на второй промах
    /// подряд, при живой сети и на адрес, который сам ответил. Пин на живой адрес
    /// посредника остаётся как есть, пока посредник сам его отдаёт. Кнопка «Проверить»
    /// на вкладке DNS работает и при выключенной автозамене.
    /// </remarks>
    public bool AutoRepin { get; init; } = true;
    /// <summary>Для PBR роутер должен получить реальные DNS-запросы, а не только прямой трафик сайта.</summary>
    public bool UseRouterDns { get; init; }
    public string RouterDnsAddress { get; init; } = "192.168.1.1";

    /// <summary>
    /// Шифрованный DNS через dnscrypt-proxy (<see cref="Zephyron.Core.DnsCrypt"/>): ключ режима;
    /// <c>null</c> — выключено (резолвер по DoH из <see cref="DnsServer"/>). DNS роутера сильнее.
    /// </summary>
    public string? DnsCrypt { get; init; }

    /// <summary>Режим dnscrypt-proxy, если он действует: выбран и не перебит DNS роутера.</summary>
    [JsonIgnore]
    public DnsCryptMode? DnsCryptActive => UseRouterDns ? null : Zephyron.Core.DnsCrypt.Parse(DnsCrypt);

    /// <summary>Адрес Google, который работает по DoH и там, где 8.8.8.8 закрыт.</summary>
    public const string GoogleDns = "8.8.4.4";

    /// <summary>Адрес Mullvad, убранного из резолверов 10.10: DoH у владельца не отвечал.</summary>
    internal const string MullvadDns = "194.242.2.2";

    /// <summary>
    /// Выбирать апстрим самому — быстрейший по DoH после каждого обзора.
    /// </summary>
    /// <remarks>
    /// Отзыв пользователя 25.09: резолвер при знакомстве не выбирается,
    /// а подобрать его по задержке из места человека — дело программы.
    /// Выбор руками автовыбор выключает: иначе следующий обзор молча
    /// отменил бы решение человека.
    /// </remarks>
    public bool DnsAuto { get; init; }

    /// <summary>Перечитать подписку только после того, как штатный сторож не нашёл живых выходов.</summary>
    public bool RefreshSubscriptionWhenNoLiveExits { get; init; }

    /// <summary>
    /// Game filter поверх пресета: десинк начала соединений игр.
    /// </summary>
    /// <remarks>
    /// Выключен по умолчанию: экспериментальный, перенесён с Flowseal
    /// по просьбе пользователя 25.09. Выключенный не меняет в запуске
    /// winws2 ничего. См. Zephyron.Zapret.GameFilter.
    /// </remarks>
    public bool GameFilter { get; init; }

    /// <summary>
    /// Ширина перехвата десинка поверх пресета — см. <see cref="CaptureWidth"/>.
    /// </summary>
    /// <remarks>
    /// Настройка — по слову владельца 03.10. По умолчанию — как в пресете:
    /// кто её не трогал, у того запуск winws2 тот же, что был. Game filter,
    /// если включён, расширяет перехват поверх выбранного уровня.
    /// </remarks>
    public CaptureWidth Capture { get; init; }

    /// <summary>
    /// Вести журнал супервизора.
    /// </summary>
    /// <remarks>
    /// По умолчанию включён, и выключать его стоит с осторожностью: без
    /// журнала разбор сбоя сводится к догадкам. Выключатель заведён для тех,
    /// кого смущает рост файла — winws2 пишет строку на соединение.
    /// </remarks>
    public bool LogsEnabled { get; init; } = true;

    /// <summary>
    /// Предлагать перезапуск Discord после смены маршрута.
    /// </summary>
    /// <remarks>
    /// Discord запоминает голосовые серверы на сеанс, и до перезапуска ходит
    /// по-старому. Само собой это не делается никогда: перезапуск посреди
    /// звонка хуже задержки с применением.
    /// </remarks>
    public bool OfferDiscordRestart { get; init; }

    /// <summary>
    /// Дописывать адреса звука из журнала Discord в список голоса (<see cref="Services.DiscordVoiceLearn"/>).
    /// </summary>
    /// <remarks>
    /// Включено по умолчанию (владелец, 04.10: «сделать эту настройку
    /// переключаемой»). Действует только пока голос стоит «через VPN» —
    /// выключают те, кто хочет держать список руками.
    /// </remarks>
    public bool LearnDiscordVoice { get; init; } = true;

    /// <summary>
    /// Ставить найденное при запуске обновление само, без окна «Доступно обновление».
    /// </summary>
    /// <remarks>
    /// Владелец 14.11: автообновление по умолчанию. В старых файлах поля нет — читается выключенным,
    /// прежних пользователей не трогаем; новым его включает мастер первого запуска. «Пропустить
    /// версию» сильнее: пропущенная не ставится.
    /// </remarks>
    public bool AutoInstallUpdates { get; init; }

    /// <summary>
    /// Бета-канал: предлагать и предварительные версии. По умолчанию выключен — обычному
    /// человеку бета сама не приходит (аудит 05.12: каналов Stable и Pre-release не было).
    /// </summary>
    public bool PreReleases { get; init; }

    /// <summary>
    /// Как мерить пинг серверов: <c>false</c> — TCP, время до самого сервера (как в v2rayN);
    /// <c>true</c> — через VPN, время ответа сайта через сервер (прошлый способ). Владелец 06.12: «и тот, и этот».
    /// </summary>
    public bool PingThroughVpn { get; init; }

    /// <summary>Порядок серверов в подписках: 0 — как в подписке, 1 — по пингу, 2 — по имени.</summary>
    public int ServerSort { get; init; }

    /// <summary>Отключать узлы видео YouTube, которые фильтр режет по адресу (VideoNodeGuard): плеер сразу берёт другой.</summary>
    public bool GuardVideoNodes { get; init; } = true;

    /// <summary>
    /// «YouTube WS»: малое окно всем соединениям к серверам видео (<c>ws-disorder</c>,
    /// <c>ws-disorder2</c>, <c>ws-fake</c>); <c>null</c> — выключено. Чинит видео, которое
    /// не грузится, ценой скорости (Zapret.YouTubeWs).
    /// </summary>
    public string? YouTubeWs { get; init; }

    /// <summary>
    /// Дописывать адреса игровых серверов Roblox из его журнала в список части
    /// «Игровые серверы (адреса)» (<see cref="Services.RobloxServerLearn"/>).
    /// </summary>
    /// <remarks>
    /// Владелец 21.10: «по аналогии с дискордом сделаем автопополнение адресов
    /// серверов роблокс». Включено по умолчанию, как у Discord: действует, только
    /// пока часть стоит «через VPN», и выключают те, кто держит список руками.
    /// </remarks>
    public bool LearnRobloxServers { get; init; } = true;

    /// <summary>
    /// Дописывать сети серверов ARC Raiders из соединений игры в список части
    /// «Игровые серверы (адреса)» (<see cref="Services.GameServerLearn"/>).
    /// </summary>
    /// <remarks>
    /// Владелец 21.10, после обсуждения №32. Включено по умолчанию, как у Roblox:
    /// действует, только пока часть стоит «через VPN» и игра запущена.
    /// </remarks>
    public bool LearnArcRaidersServers { get; init; } = true;

    /// <summary>
    /// Подделки, выбранные у секций пресета в «Десинке» (<c>FakeChoice</c>); пусто — всё как в пресете.
    /// </summary>
    public IReadOnlyList<FakeSwap> FakeSwaps { get; init; } = [];

    /// <summary>Программы в «Маршрутах» — папки из двух списков (<see cref="Rules.ProgramRoutes"/>, 13.10).</summary>
    public IReadOnlyList<Rules.ProgramRoute> ProgramRoutes { get; init; } = [];

    /// <summary>
    /// Куда человек переложил маршрут: ключ строки «Маршрутов» → папка;
    /// пустая строка — вне папки (<see cref="Services.RouteFolders"/>, 13.10).
    /// </summary>
    public IReadOnlyDictionary<string, string> RouteFolders { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// Порядок маршрутов «Маршрутов», оставленный перетаскиванием: ключи строк
    /// (<see cref="Services.RouteFolders"/>, 13.10). Пусто — порядок каталога.
    /// </summary>
    public IReadOnlyList<string> RouteOrder { get; init; } = [];

    /// <summary>Папки, заведённые человеком кнопкой «Добавить папку», — и пустыми не исчезают.</summary>
    public IReadOnlyList<string> MadeFolders { get; init; } = [];

    /// <summary>Переименованные папки: прежнее имя → имя на экране.</summary>
    /// <remarks>
    /// Имя папки — её ключ в перекладке (<see cref="RouteFolders"/>), и
    /// переименование его не трогает: иначе пришлось бы переписывать каждую
    /// перекладку в неё, а папка каталога («Discord») и вовсе не наша.
    /// </remarks>
    public IReadOnlyDictionary<string, string> FolderLabels { get; init; } = new Dictionary<string, string>();

    /// <summary>Поднимать прокси для Telegram Desktop вместе с движками (<see cref="TgWsProxy"/>).</summary>
    /// <remarks>Выключен по умолчанию: Telegram надо ещё подключить к нему ссылкой.</remarks>
    public bool TelegramProxy { get; init; }

    /// <summary>Порт прокси Telegram на 127.0.0.1.</summary>
    public int TelegramProxyPort { get; init; } = TgWsProxy.DefaultPort;

    /// <summary>
    /// Секрет прокси Telegram — один на всё время, иначе после каждого
    /// перезапуска Telegram пришлось бы подключать заново.
    /// </summary>
    /// <remarks>Ключом к чему-то внешнему не служит: прокси слушает только эту машину.</remarks>
    public string? TelegramProxySecret { get; init; }

    /// <summary>
    /// Держать прокси Telegram и без движков — пока открыто окно, в том числе в трее.
    /// </summary>
    /// <remarks>
    /// Владелец 12.10: «где настройка держать тг вс прокси включенным даже без
    /// движков? она должна быть на вкладке тг прокси». Тогда прокси поднимает
    /// само окно (TgWsProxyKeeper), а надзор движков его не трогает — иначе два
    /// прокси дрались бы за один порт. Без десинка соединения прокси у части
    /// провайдеров режет DPI — вкладка об этом говорит.
    /// </remarks>
    public bool TelegramProxyAlways { get; init; }

    /// <summary>Прокси Telegram ходит к DC2 и DC4 напрямую (<see cref="TgWsProxy.DirectMain"/>).</summary>
    /// <remarks>
    /// Без прямых адресов весь Telegram идёт через домены Cloudflare общего
    /// списка, и 21.10 они почти все отвечали 503 (см. <see cref="TgWsProxy.Arguments"/>);
    /// с ними — 149.154.167.220 у владельца отвечал за 101–112 мс. Но выключено
    /// по умолчанию (владелец 21.10, в тот же день: «эту настройку по умолчанию
    /// выкл»): у кого закрыт сам 149.154.167.220, первое соединение ждало бы
    /// таймаут, а не уходило сразу в Cloudflare. Включают на вкладке «TG Proxy».
    /// </remarks>
    public bool TelegramProxyDirect { get; init; }

    /// <summary>
    /// Автонастройка прокси Telegram (<c>TgProxyTune</c>): прямой путь к DC2 и DC4
    /// и порядок доменов Cloudflare решает замер, а не <see cref="TelegramProxyDirect"/>.
    /// </summary>
    /// <remarks>
    /// Включена по умолчанию с 1.4.6: без неё прокси ходит только общим доменом Cloudflare,
    /// а тот 10.11 отвечал 503 на DC2 через раз («TG Proxy стал плохо работать»), когда живых
    /// мостов было 20 из 20. Замер не дольше 20 с и держится полчаса (<c>TgProxyTune</c>).
    /// </remarks>
    public bool TelegramProxyAuto { get; init; } = true;

    /// <summary>Автоподбор мостов включён разовым переводом (10.11); <c>null</c> — ещё нет.</summary>
    public bool? TelegramProxyAutoReset { get; init; }

    /// <summary>Прокси Telegram ходит к DC1, DC3 и DC5 напрямую (<see cref="TgWsProxy.DirectOther"/>).</summary>
    /// <remarks>Выключено по умолчанию: адреса отвечают по TLS, а настоящие соединения через них не проверены (21.10).</remarks>
    public bool TelegramProxyDirectOther { get; init; }

    /// <summary>Сколько прокси ждёт один домен Cloudflare, секунды; у самого прокси — 10.</summary>
    public int TelegramProxyCfTimeout { get; init; } = TgWsProxy.DefaultCfConnectTimeout;

    /// <summary>
    /// Kill switch в режиме «Туннель»: пока туннель не работает, трафик мимо
    /// него не уходит (KillSwitch в надзоре). Выключен по умолчанию.
    /// </summary>
    public bool KillSwitch { get; init; }

    /// <summary>Свой воркер Cloudflare для прокси Telegram (<see cref="TgWsProxy.WorkerHost"/>); пусто — нет.</summary>
    public string? TelegramProxyWorker { get; init; }

    /// <summary>
    /// Держать автоподбор сервера подальше от отечественных выходов.
    /// </summary>
    /// <remarks>
    /// Включено по умолчанию. Автоподбор идёт по задержке и потому всегда
    /// сползает на ближайший сервер — свой же, — а через него не работает
    /// ровно то, ради чего туннель обычно и нужен: сервисы, закрывающиеся
    /// от страны. Выбрать отечественный вручную это не мешает.
    /// </remarks>
    public bool ForeignExitsOnly { get; init; } = true;

    /// <summary>
    /// Сначала стабильные: мигающие серверы (ServerHealth.Flaky) — мимо автоподбора
    /// и после стабильных в ленте и при сортировке.
    /// </summary>
    /// <remarks>
    /// Владелец 01.10: «нестабильные — это те, которые через раз работают».
    /// С 29.09 такие выводились из автоподбора всегда; теперь это выключатель
    /// на вкладке VPN, включённый по умолчанию — то есть прежнее поведение.
    /// </remarks>
    public bool StableFirst { get; init; } = true;

    /// <summary>
    /// Прятать VPN от российских приложений: имена, по которым они узнают
    /// свой адрес, — всегда напрямую (<see cref="Rules.VpnHiding"/>).
    /// </summary>
    /// <remarks>
    /// Выключено по умолчанию: в режиме «всё через VPN» человек, проверяя
    /// туннель на ifconfig.me, увидел бы домашний адрес и решил бы, что VPN
    /// не работает.
    /// </remarks>
    public bool HideVpnFromRussianApps { get; init; }

    /// <summary>
    /// Туннель через Cloudflare WARP вместо подписок (с 01.10 — выбор пути).
    /// </summary>
    /// <remarks>
    /// <para>
    /// До 01.10 WARP подмешивался к серверам подписок запасным. Владелец
    /// 01.10 развёл их: включённый WARP ставит подписки на паузу, и туннель
    /// идёт только через него (Warp.TunnelExits). Старые настройки переводятся
    /// один раз — см. <see cref="WarpIsPath"/>.
    /// </para>
    /// <para>
    /// Выключен по умолчанию: WARP выпускает трафик в ближайшем городе
    /// Cloudflare, из России — в Москве. От блокировок оператора он спасает,
    /// от отказов по стране — нет.
    /// </para>
    /// </remarks>
    public bool WarpEnabled { get; init; }

    /// <summary>На пути VPN держать WARP запасным выходом; по умолчанию выключено.</summary>
    /// <remarks>Включается только в файле настроек.</remarks>
    // Владелец 08.11, уточнение: «WARP лишь замена тем, у кого нет подписки VPN» —
    // с подпиской туннель идёт только через неё, запасной WARP по умолчанию выключен.
    public bool WarpFallback { get; init; }

    /// <summary>
    /// Автоподбор может увести сайт в туннель как последнее средство — после прямого, пресета, рецептов и пина.
    /// </summary>
    /// <remarks>Включено по умолчанию; явно сохранённое «выключено» остаётся.</remarks>
    public bool AutoPickExit { get; init; } = true;

    /// <summary>
    /// Страна выхода WARP: тег сервера подписки, через который туннель WARP
    /// выходит к Cloudflare; <c>null</c> или пусто — «как есть», из России.
    /// </summary>
    /// <remarks>
    /// Cloudflare определяет страну по адресу, с которого пришло соединение,
    /// поэтому выход меняется вместе с сервером. Старые настройки поля не
    /// содержат — читаются как «как есть».
    /// </remarks>
    public string? WarpCountryTag { get; init; }

    /// <summary>
    /// Режим скана краёв Cloudflare движком aether: turbo, balanced,
    /// thorough, verified или ironclad.
    /// </summary>
    /// <remarks>
    /// Турбо закрывает большинство сетей и потому по умолчанию; незнакомое
    /// слово из правленого файла читается как турбо (AetherService.ScanMode).
    /// Старые настройки поля не содержат — читается турбо, как было константой
    /// первой фазы.
    /// </remarks>
    public string AetherScanMode { get; init; } = "turbo";

    /// <summary>Разрез TLS-приветствия у HTTP/2-профиля движка aether; включён по умолчанию.</summary>
    /// <remarks>
    /// То, что раньше делал десинк по секции «Cloudflare WARP API» пресетов:
    /// движок режет своё приветствие сам. QUIC-профилю не нужно — приветствия
    /// там не видно.
    /// </remarks>
    public bool AetherFragment { get; init; } = true;

    /// <summary>Кэш последних рабочих краёв Cloudflare у движка aether; включён по умолчанию.</summary>
    /// <remarks>Без него каждый запуск движка начинался бы новым сканом.</remarks>
    public bool AetherCacheEdges { get; init; } = true;

    /// <summary>Край Cloudflare в стране для движка aether (<c>--exit-loc</c>); <c>null</c> — ближайший.</summary>
    /// <remarks>
    /// Две буквы кода страны; всё остальное читается как «ближайший». Старые
    /// настройки поля не содержат — читается как «ближайший».
    /// </remarks>
    public string? AetherExitLoc { get; init; }

    /// <summary>Шумовой профиль движка aether (<c>--noize</c>): auto — родной для протокола.</summary>
    /// <remarks>
    /// off, light, firewall, balanced, gfw, aggressive. Пустое и незнакомое
    /// слово — auto: флаг не передаётся, движок берёт своё умолчание
    /// (firewall для MASQUE, balanced для WireGuard и gool).
    /// </remarks>
    public string AetherNoize { get; init; } = "auto";

    /// <summary>Версия IP для скана и соединений движка: auto — по IPv6 машины, 4, 6 или dual.</summary>
    public string AetherIpVersion { get; init; } = "auto";

    /// <summary>MTU туннеля движка aether (AETHER_MASQUE_MTU / AETHER_WG_MTU), 576–1380; умолчание 1280.</summary>
    public int AetherMtu { get; init; } = 1280;

    /// <summary>Размер фрагментов TLS-приветствия (<c>--fragment-size</c>), байты или диапазон.</summary>
    public string AetherFragmentSize { get; init; } = "16-32";

    /// <summary>Задержка между фрагментами TLS-приветствия (<c>--fragment-delay</c>), мс или диапазон.</summary>
    public string AetherFragmentDelay { get; init; } = "2-10";

    /// <summary>Разрез TLS-приветствия у WireGuard и классического WARP-in-WARP (<c>--fragment</c>).</summary>
    public bool AetherFragmentWireguard { get; init; }

    /// <summary>Сколько секунд движок ждёт подтверждения дата-плоскости (<c>--validate-secs</c>), 1–300.</summary>
    public int AetherValidateSecs { get; init; } = 12;

    /// <summary>Общий дедлайн запуска MASQUE (<c>--startup-secs</c>); 0 — умолчание движка.</summary>
    public int AetherStartupSecs { get; init; }

    /// <summary>Пауза перед переподключением после обрыва (<c>--reconnect-secs</c>); 0 — умолчание движка.</summary>
    public int AetherReconnectSecs { get; init; }

    /// <summary>Как часто движок перепроверяет страну выхода (<c>--exit-loc-secs</c>); 0 — умолчание движка.</summary>
    public int AetherExitLocSecs { get; init; }

    /// <summary>Имена TLS-приветствия MASQUE (<c>--masque-sni</c>); пусто — авто движка.</summary>
    public string AetherMasqueSni { get; init; } = "";

    /// <summary>Помощник для HTTP/3-рукопожатия (<c>--handshake-via</c>): код страны или URL прокси.</summary>
    public string AetherHandshakeVia { get; init; } = "";

    /// <summary>Внутренний WireGuard-узел gool (<c>--gool-peer</c>); пусто — из регистрации.</summary>
    public string AetherGoolPeer { get; init; } = "";

    /// <summary>NAT64 для gool (<c>--nat64</c>): auto, off, страна/список стран или префикс /96.</summary>
    public string AetherGoolNat64 { get; init; } = "";

    /// <summary>Свой узел MASQUE/WireGuard вручную (<c>--peer</c> / <c>--wg-peer</c>), ip:port.</summary>
    public string AetherManualPeer { get; init; } = "";

    /// <summary>Внешний хоп классического WARP-in-WARP (<c>--wiw-outer</c>), ip:port.</summary>
    public string AetherWiwOuterPeer { get; init; } = "";

    /// <summary>Внутренний хоп классического WARP-in-WARP (<c>--wiw-inner</c>), ip:port.</summary>
    public string AetherWiwInnerPeer { get; init; } = "";

    /// <summary>Внешний хоп MASQUE-in-MASQUE (<c>--mim-outer</c>), ip:port.</summary>
    public string AetherMimOuterPeer { get; init; } = "";

    /// <summary>Внутренний хоп MASQUE-in-MASQUE (<c>--mim-inner</c>), ip:port.</summary>
    public string AetherMimInnerPeer { get; init; } = "";

    /// <summary>Свой вышестоящий прокси для движка (<c>--upstream</c>), socks5:// или http(s)://.</summary>
    public string AetherUpstreamProxy { get; init; } = "";

    /// <summary>Включить Encrypted Client Hello в движке aether (<c>--ech auto</c>).</summary>
    public bool AetherEch { get; init; }

    /// <summary>Резолвер для поиска ключа ECH (<c>--ech-dns</c>); пусто — умолчание движка.</summary>
    public string AetherEchDns { get; init; } = "";

    /// <summary>Домен, чей ключ ECH берётся (<c>--ech-domain</c>); пусто — умолчание движка.</summary>
    public string AetherEchDomain { get; init; } = "";

    /// <summary>Проверять сертификаты по системным корням (<c>--tls-verify</c>).</summary>
    public bool AetherTlsVerify { get; init; }

    /// <summary>TLS 1.2 cipher suites движка (<c>--tls-ciphers</c>, только HTTP/2).</summary>
    public string AetherTlsCiphers { get; init; } = "";

    /// <summary>TLS 1.3 cipher suites движка (<c>--tls13-ciphers</c>).</summary>
    public string AetherTls13Ciphers { get; init; } = "";

    /// <summary>Порядок TLS-групп движка (<c>--tls-groups</c>, только HTTP/2).</summary>
    public string AetherTlsGroups { get; init; } = "";

    /// <summary>Порядок алгоритмов подписи TLS (<c>--tls-sigalgs</c>).</summary>
    public string AetherTlsSigalgs { get; init; } = "";

    /// <summary>Группы с обменом ключами (<c>--tls-key-shares</c>).</summary>
    public string AetherTlsKeyShares { get; init; } = "";

    /// <summary>ALPS: new или old (<c>--tls-alps</c>); пусто — не предлагать.</summary>
    public string AetherTlsAlps { get; init; } = "";

    /// <summary>Убрать GREASE-значения из TLS-приветствия (<c>--disable-grease</c>).</summary>
    public bool AetherDisableGrease { get; init; }

    /// <summary>Убрать OCSP stapling (<c>--disable-ocsp-stapling</c>).</summary>
    public bool AetherDisableOcspStapling { get; init; }

    /// <summary>Убрать SCT (<c>--disable-sct</c>).</summary>
    public bool AetherDisableSct { get; init; }

    /// <summary>Убрать session_ticket (<c>--disable-session-ticket</c>).</summary>
    public bool AetherDisableSessionTicket { get; init; }

    /// <summary>Не перемешивать расширения TLS (<c>--disable-extension-permutation</c>).</summary>
    public bool AetherDisableExtensionPermutation { get; init; }

    /// <summary>Слать GREASE ECH без ключа (<c>--enable-ech-grease</c>).</summary>
    public bool AetherEnableEchGrease { get; init; }

    /// <summary>Уровень журнала движка aether: error, warn, info, debug или trace.</summary>
    public string AetherLogLevel { get; init; } = "info";

    /// <summary>Профиль ресурсов движка (<c>--perf</c>): auto, low, medium или high.</summary>
    public string AetherPerfProfile { get; init; } = "auto";

    /// <summary>Писать в журнал объём и время работы туннеля (<c>--stats</c>).</summary>
    public bool AetherStats { get; init; }

    /// <summary>Как часто писать строку статистики, секунды (<c>--stats-secs</c>).</summary>
    public int AetherStatsSecs { get; init; } = 60;

    /// <summary>
    /// Экспериментальный режим-носитель движка aether (<c>--tor</c>/<c>--psiphon</c> и reverse).
    /// </summary>
    /// <remarks>
    /// direct — обычный WARP; tor/psiphon — WARP несёт Tor/Psiphon внутри и отдаёт
    /// второй SOCKS-выход на <see cref="AetherTorBind"/>/<see cref="AetherPsiphonBind"/>;
    /// tor-reverse/psiphon-reverse — сам WARP поднимается через Tor/Psiphon. Reverse
    /// работает только по HTTP/2 и не со всеми транспортами (Warp.CarrierCompatible).
    /// Пустое и незнакомое значение — direct.
    /// </remarks>
    public string AetherCarrierMode { get; init; } = "direct";

    /// <summary>Форма Psiphon (<c>--psiphon-mode</c>): auto, cdn или direct.</summary>
    public string AetherPsiphonMode { get; init; } = "auto";

    /// <summary>Страна выхода Psiphon (<c>--psiphon-region</c>): две буквы или пусто.</summary>
    public string AetherPsiphonRegion { get; init; } = "";

    /// <summary>Адрес SOCKS-входа Tor (<c>--tor-bind</c>); порт уточняется проводкой.</summary>
    public string AetherTorBind { get; init; } = "127.0.0.1:1820";

    /// <summary>Адрес SOCKS-входа Psiphon (<c>--psiphon-bind</c>); порт уточняется проводкой.</summary>
    public string AetherPsiphonBind { get; init; } = "127.0.0.1:1821";

    /// <summary>Свой <c>psiphon-tunnel-core.exe</c> (<c>--psiphon-bin</c>); пусто — из pt/ или PATH.</summary>
    public string AetherPsiphonBin { get; init; } = "";

    /// <summary>Свой транспорт для мостов Tor (<c>--tor-pt [name=]path</c>); пусто — из pt/.</summary>
    public string AetherTorPt { get; init; } = "";

    /// <summary>
    /// Строгий режим носителя: если выбранный Tor/Psiphon несовместим с
    /// профилем или не найден его бинарник — движок не запускается с понятной
    /// причиной, вместо тихого отката на прямой WARP.
    /// </summary>
    public bool AetherCarrierStrict { get; init; }

    /// <summary>Мосты Tor (<c>--tor-bridges</c>/<c>--no-tor-bridges</c>): default — решает движок, bridges — сразу мосты, off — никогда.</summary>
    public string AetherTorBridgeMode { get; init; } = "default";

    /// <summary>Свои строки мостов Tor (<c>--tor-bridge</c>), по строке или через <c>;</c>; пусто — не задавать.</summary>
    public string AetherTorBridgeLines { get; init; } = "";

    /// <summary>Файл мостов Tor (<c>--tor-bridge-file</c>), по строке на мост; пусто — не задавать.</summary>
    public string AetherTorBridgeFile { get; init; } = "";

    /// <summary>Откуда брать релеи Tor (<c>--tor-relays</c>): auto, only, off или число; пусто — умолчание движка.</summary>
    public string AetherTorRelays { get; init; } = "";

    /// <summary>Порты релеев Tor (<c>--tor-relay-ports</c>): web или any; пусто — умолчание движка.</summary>
    public string AetherTorRelayPorts { get; init; } = "";

    /// <summary>Свои CDN-адреса Psiphon (<c>--psiphon-cdn-ips</c>), через запятую или пробел; пусто — встроенные.</summary>
    public string AetherPsiphonCdnIps { get; init; } = "";

    /// <summary>Свои SNI CDN-краёв Psiphon (<c>--psiphon-cdn-sni</c>); пусто — не задавать.</summary>
    public string AetherPsiphonCdnSni { get; init; } = "";

    /// <summary>Наборы CDN-краёв Psiphon (<c>--psiphon-cdn-sets</c>); пусто — все встроенные.</summary>
    public string AetherPsiphonCdnSets { get; init; } = "";

    /// <summary>
    /// Уводить трафик мимо туннеля, когда его выходы перестали отвечать.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Жалоба владельца 20.09: «при падении серверов сделать так, чтоб вся
    /// остальная сеть не страдала». Движок при мёртвой подписке жив и трафик
    /// исправно принимает — а наружу тот не выходит; в режиме «всё через VPN»
    /// это вся сеть целиком. Обход переключает группу выбора на прямой выход
    /// и возвращает обратно, как только выход оживёт.
    /// </para>
    /// <para>
    /// <b>Это компромисс, а не бесплатное улучшение.</b> Трафик, который
    /// просили вести через туннель, пойдёт мимо — открыто и с домашнего
    /// адреса. Для обхода блокировок цена приемлема: закрытый сайт просто
    /// останется закрытым. Для скрытности — нет, и потому настройка есть.
    /// </para>
    /// <para>
    /// Включён по умолчанию, потому что беда, от которой он спасает, у людей
    /// случается, а скрытность программа и так нигде не обещает: она про
    /// обход блокировок. Срабатывание говорится вслух — в журнале и
    /// в состоянии, — а не делается тихо.
    /// </para>
    /// </remarks>
    public bool BypassWhenTunnelDead { get; init; } = true;

    /// <summary>
    /// Как часто сторож проверяет подключённый сервер, секунды; 0 — не проверять.
    /// </summary>
    /// <remarks>
    /// Проверка — одно соединение через выход, который держит движок. Настройки
    /// проверки вынесены по слову владельца 28.09: «пусть каждый сам настраивает».
    /// Продавцы разные: одни держат нагрузку, другие (Trust, один вход на все
    /// страны) закрывают вход от частых проверок.
    /// </remarks>
    public int ExitCheckSeconds { get; init; } = 30;

    /// <summary>Как часто движок перемеряет все серверы автоподбора, минуты.</summary>
    /// <remarks>
    /// Этот замер бьёт по всем участникам разом. Было раз в минуту, 28.09 стало
    /// пять: 16 серверов Trust на одном входе получали пачку в 16 соединений.
    /// </remarks>
    public int FullCheckMinutes { get; init; } = 5;

    /// <summary>
    /// «Замерить все» само при запуске программы — серверы подписок в работе и ключи.
    /// </summary>
    /// <remarks>
    /// Владелец 07.10: «добавь возможность включить это в настройках впн». Без
    /// него серверы в списке вкладки VPN показывали прошлые замеры, пока кнопку
    /// не нажмут: движок при запуске меряет только участников автоподбора,
    /// а после прогрева не меряет вовсе. Выключено по умолчанию — замер стоит
    /// трафика и запросов к продавцам.
    /// </remarks>
    public bool MeasureOnStart { get; init; }

    /// <summary>Адрес проверки серверов; <c>null</c> — Cloudflare (<see cref="Ping"/>).</summary>
    public string? PingUrl { get; init; }

    /// <summary>
    /// Сколько секунд замер ждёт ответа сервера, прежде чем счесть его неработающим (<see cref="Ping.TimeoutOf"/>).
    /// </summary>
    /// <remarks>
    /// Владелец 07.10: «какой потолок проверки неработающего сервера? давай
    /// в настройки добавим возможность выбирать». По умолчанию 5 — сколько
    /// и было у замера через движок. Сторожа не касается: он ждёт 3 с,
    /// и от этого зависит, как быстро туннель уйдёт с мёртвого сервера.
    /// </remarks>
    public int PingTimeoutSeconds { get; init; } = 5;

    /// <summary>
    /// Проверки серверов старше стольких дней забываются; 0 — не забывать.
    /// </summary>
    /// <remarks>
    /// Владелец 07.10, по умолчанию неделя. Память — задержки и исходы последних
    /// проверок: по ней сервер становится «нестабильным» и уходит из автоподбора
    /// и, починившись, сам оттуда почти не выбирается. Забываются проверки
    /// по одной, не вся память (Zephyron.Proxy.ServerMemory).
    /// </remarks>
    public int ServerMemoryDays { get; init; } = 7;

    /// <summary>Фрагментация рукопожатия TLS с сервером (<see cref="Core.TlsFragment"/>).</summary>
    public TlsFragment TlsFragment { get; init; }

    /// <summary>
    /// Помнить подставные адреса между перезапусками движка: таблица
    /// «fakeip → имя» хранится в файле кэша sing-box.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Именам «через VPN» движок отдаёт подставные адреса из 198.18.0.0/15
    /// по порядку обращения и с TTL 600 с, а при перезапуске раздаёт заново.
    /// Замер 20.10: github.com до перезапуска — 198.18.0.7, после — 198.18.0.5,
    /// а соединение на старый адрес получает отказ. Кэш DNS Windows надзор
    /// сбрасывает сам, но у браузера кэш имён свой, и в минуты после
    /// перезапуска часть сайтов «через VPN» у него не открывается.
    /// </para>
    /// <para>
    /// Включено по умолчанию; выключатель — в настройках туннеля (владелец
    /// 20.10: «сделай, только чтобы это можно было выключить в настройках
    /// VPN, потом сравним работу»). Цена: файл кэша хранит и выбор
    /// в селекторе — надзор при подъёме ставит его на место сам
    /// (<c>SupervisedService.OnReadyAsync</c>).
    /// </para>
    /// </remarks>
    public bool FakeIpMemory { get; init; } = true;

    /// <summary>Локальный прокси для отдельных программ (SOCKS5 и HTTP на 127.0.0.1), через выход туннеля.</summary>
    public bool LocalProxy { get; init; }

    /// <summary>Порт локального прокси.</summary>
    public int LocalProxyPort { get; init; } = 2080;

    /// <summary>Сколько серверов с одного входа (адрес:порт) берёт автоподбор; 0 — всех.</summary>
    public int AutoPickPerEntry { get; init; } = 2;

    /// <summary>
    /// Серверы, которые человек убрал из автоподбора; выбрать их руками можно по-прежнему.
    /// </summary>
    /// <remarks>
    /// Владелец 29.09: ОБС у SecureWay отвечают через раз на домашней сети
    /// (замер: 2–3 из 5) и сбивают автоподбор, а на мобильной, вероятно, нужны.
    /// </remarks>
    public IReadOnlyList<string> AutoPickExcluded { get; init; } = Array.Empty<string>();

    /// <summary>
    /// Избранные серверы (звёздочка в списке подписок): только они стоят в «Быстрой смене»
    /// на вкладке VPN, до восьми. Теги те же, что у <see cref="PreferredServer"/>.
    /// </summary>
    public IReadOnlyList<string> FavoriteServers { get; init; } = Array.Empty<string>();

    /// <summary>
    /// Пулы серверов, заведённые человеком (<see cref="Core.ServerPools"/>, 19.10).
    /// </summary>
    /// <remarks>
    /// Пула по умолчанию здесь нет: он — все серверы, и закрепление у него
    /// прежнее (<see cref="PreferredServer"/>). Пусто — у человека один пул,
    /// как до пулов.
    /// </remarks>
    public IReadOnlyList<ServerPool> Pools { get; init; } = [];

    /// <summary>
    /// «Включить Selective Routing» — пулы серверов действуют и видны на вкладке VPN;
    /// <c>null</c> — настройки старше 21.10.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Владелец 21.10: «сделай поле пулов серверов отдельной настройкой
    /// вкладки впн». Пулы нужны немногим, а блок их стоял над подписками
    /// у всех. Выключено — блока нет, «В пул» из меню сервера пропадает,
    /// окно пути маршрута пулов не предлагает, а движок их не берёт: маршруты
    /// в пулы идут в пул по умолчанию. Сами пулы и ссылки маршрутов на них
    /// не стираются и с включением возвращаются.
    /// </para>
    /// <para>
    /// По умолчанию выключено. У кого пулы уже есть (с 1.0.0-pre.1), при
    /// чтении — включено (<see cref="SelectiveRoutingOnce"/>): иначе
    /// обновление молча увело бы их маршруты из пулов.
    /// </para>
    /// </remarks>
    public bool? SelectiveRouting { get; init; }

    /// <summary>
    /// Пулы, которые берёт движок: без «Selective Routing» и при WARP — никаких.
    /// </summary>
    /// <remarks>
    /// При WARP подписки на паузе, и пулам вести некуда — их маршруты идут
    /// в пул по умолчанию, то есть в WARP.
    /// </remarks>
    [JsonIgnore]
    public IReadOnlyList<ServerPool> EnginePools => SelectiveRouting == true && !WarpEnabled ? Pools : [];

    /// <summary>
    /// Пул без живых серверов уводит свои маршруты в пул по умолчанию; иначе — ждёт.
    /// </summary>
    /// <remarks>
    /// Выбор владельца 19.10 — настройкой. По умолчанию уводить: пул заводят
    /// ради страны или скорости, но молчащий пул — это сайты, которые
    /// не открываются вовсе. Кому страна важнее, выключит. Уведённые
    /// возвращаются, как только пул ответит.
    /// </remarks>
    public bool DeadPoolToDefault { get; init; } = true;

    /// <summary>
    /// Тема окна — имя папки в <c>themes\</c>: <c>dark</c>, <c>light</c> или чужая.
    /// </summary>
    /// <remarks>
    /// Строкой, а не логическим полем: тем может стать больше двух, и тогда
    /// <c>LightTheme: false</c> пришлось бы читать как «какая-то из
    /// остальных». Так и вышло 23.09 с темами художников — прежние значения
    /// <c>dark</c> и <c>light</c> остались именами встроенных папок.
    /// Неизвестная или непрошедшая проверку тема — тёмная.
    /// </remarks>
    public string? Theme { get; init; }

    /// <summary>
    /// Показывать картинку фона темы.
    /// </summary>
    /// <remarks>
    /// Настройки оформления — у человека, а не в теме (владелец, 23.09:
    /// «добавь настройки оформления, по типу размытие вкл/выкл»). Тема
    /// говорит, как задумано; здесь — что из задуманного он хочет видеть.
    /// </remarks>
    public bool ThemeBackgroundShown { get; init; } = true;

    /// <summary>Матовое стекло под карточками и меню, если у темы есть фон.</summary>
    public bool ThemeBlur { get; init; } = true;

    /// <summary>
    /// Насколько темнее задуманного затемнять фон: 0, 1 или 2 ступени.
    /// </summary>
    /// <remarks>
    /// Только темнее, не светлее: затемнение — то, чем тема проходит
    /// проверку читаемости, и ослабить его значило бы пустить нечитаемый
    /// текст в обход проверки.
    /// </remarks>
    public int ThemeDimSteps { get; init; }

    /// <summary>
    /// Размытие под меню трея: снимок экрана под ним, размытый.
    /// </summary>
    /// <remarks>
    /// Выключенное — меню прозрачно ровно настолько, насколько задано
    /// <see cref="TrayDensity"/>: сквозь него видно то, что под ним.
    /// Владелец 24.09: «добавь в настройки оформления вид трея».
    /// </remarks>
    public bool TrayBlur { get; init; } = true;

    /// <summary>
    /// Плотность подложки меню трея в процентах: 100 — сплошная.
    /// </summary>
    /// <remarks>
    /// Шестьдесят по умолчанию — близко к тому, что владелец видел
    /// и одобрил 24.09: размытое заметно, текст читается.
    /// </remarks>
    public int TrayDensity { get; init; } = 60;

    /// <summary>
    /// Шрифт всей программы поверх темы; <c>null</c> — шрифты темы.
    /// </summary>
    /// <remarks>
    /// Один на всё — интерфейс, заголовки и данные (владелец, 24.09: «лучше
    /// было бы, если бы на всю программу был один шрифт»). Прежних было
    /// два, и шрифт данных не менялся вовсе. Цена известна: не моноширинный
    /// шрифт не держит цифры столбиком, адреса в таблицах чуть гуляют.
    /// </remarks>
    public string? UiFont { get; init; }

    /// <summary>
    /// Масштаб окна: 1 — как задумано, 1.25 — на четверть крупнее.
    /// </summary>
    /// <remarks>
    /// Масштабом всего окна, а не размером шрифта: подписи вшиты в разметку
    /// десятками разных кеглей, и крупнее ставший текст в неизменных
    /// карточках вылезал бы за края. Так же устроен «масштаб» в Telegram.
    /// </remarks>
    public double UiScale { get; init; } = 1.0;

    /// <summary>Проверять наличие новой версии при запуске.</summary>
    /// <remarks>
    /// Только проверять. Установка — отдельное действие с отдельным согласием:
    /// подменять работающий обход молча нельзя.
    /// </remarks>
    public bool CheckForUpdates { get; init; } = true;

    /// <summary>
    /// Версия, о которой сказали «не сейчас»: карточка на «Обзоре» о ней
    /// больше не напоминает, о следующей — напомнит.
    /// </summary>
    public string? DismissedUpdate { get; init; }

    /// <summary>
    /// Сценарий первого запуска показан и закрыт.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Без этого поля программа не могла бы отличить человека, который
    /// впервые открыл окно, от того, кто уже всё настроил и просто зашёл
    /// на «Обзор». Файла настроек ещё нет — значение по умолчанию
    /// <c>false</c>, и мастер показывается.
    /// </para>
    /// <para>
    /// Ставится и при пропуске мастера, не только при его завершении:
    /// «пропустить» — тоже решение, и показывать мастер второй раз человеку,
    /// который его уже закрыл, значит не уважать этот выбор.
    /// </para>
    /// </remarks>
    public bool OnboardingDone { get; init; }

    /// <summary>Спрятана ли на «Обзоре» просьба о звезде на GitHub и канале (01.10).</summary>
    public bool SupportCardHidden { get; init; }

    /// <summary>Анимации окна: смена разделов, появление карточек, уведомления, схема мастера.</summary>
    /// <remarks>
    /// Включены по умолчанию (владелец, 28.09: «добавим анимаций по всей
    /// программе, с возможностью их выключить»). Выключенные в самой Windows
    /// отключают их тоже, что бы здесь ни стояло.
    /// </remarks>
    public bool Animations { get; init; } = true;

    /// <summary>«Главная» на всю ширину окна, без колонки под арт темы.</summary>
    /// <remarks>
    /// Владелец 01.10: «для тех, кто сидит с базовыми темами». Содержимое
    /// «Главной» не шире 940 точек, а справа колонка под картинку темы;
    /// у тем без картинки она стоит пустой. Выключено по умолчанию — вид
    /// по макету 30.09 остаётся прежним.
    /// </remarks>
    public bool HomeFullWidth { get; init; }

    /// <summary>Продвинутый вид окна: показывает служебные разделы и поля. По умолчанию — простой.</summary>
    public bool AdvancedUi { get; init; }

    /// <summary>Профиль эффектов окна: частицы, искры, сияние, ореолы.</summary>
    /// <remarks>
    /// <c>null</c> — выбирает окно по видеокарте: на программной отрисовке
    /// (старые ПК) «Лёгкий», иначе «Сбалансированный». Выключенные «Анимации»
    /// гасят все эффекты, что бы здесь ни стояло.
    /// </remarks>
    [JsonConverter(typeof(LenientEffectsConverter))]
    public EffectsProfile? Effects { get; init; }

    /// <summary>Прятать ли свой адрес на странице «Замер скорости» (владелец, 25.10).</summary>
    /// <remarks>
    /// В журналы и отчёты адрес не попадает никогда (<see cref="OwnAddress"/>); здесь —
    /// только показ на экране, чтобы спрятать его, например, на трансляции.
    /// </remarks>
    public bool HideOwnAddress { get; init; }

    /// <summary>
    /// Неизвестный профиль («Ultra» из будущей версии, ручная правка) читается как «авто»:
    /// иначе весь файл счёлся бы нечитаемым и следующее сохранение стёрло бы настройки.
    /// </summary>
    private sealed class LenientEffectsConverter : JsonConverter<EffectsProfile?>
    {
        public override bool HandleNull => true;

        public override EffectsProfile? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String
                && Enum.TryParse<EffectsProfile>(reader.GetString(), ignoreCase: true, out var named)
                && Enum.IsDefined(named))
                return named;

            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var number)
                && Enum.IsDefined((EffectsProfile)number))
                return (EffectsProfile)number;

            reader.Skip(); // объект/массив — пропустить целиком, остальное уже прочитано
            return null;
        }

        public override void Write(Utf8JsonWriter writer, EffectsProfile? value, JsonSerializerOptions options)
        {
            if (value is { } profile)
                writer.WriteStringValue(profile.ToString());
            else
                writer.WriteNullValue();
        }
    }

    public static string DefaultPath => Path.Combine("config", "zephyron.json");

    // Один секрет на процесс: пока файла нет, все читающие должны видеть один и тот же.
    private static readonly Lazy<string> FreshSecret = new(TgWsProxy.NewSecret);

    /// <summary>Выставляется, когда значение enum не распознано: <see cref="Options"/> не присваивает такое свойство.</summary>
    [ThreadStatic]
    private static bool enumSkipped;

    /// <summary>
    /// Неизвестное имя enum (файл новее программы или правка руками) не должно делать
    /// «испорченным» весь файл: свойство остаётся со значением по умолчанию.
    /// </summary>
    private sealed class LenientEnumConverter : JsonConverterFactory
    {
        private static readonly JsonStringEnumConverter Inner = new();

        public override bool CanConvert(Type typeToConvert) => Inner.CanConvert(typeToConvert);

        public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(typeof(Wrapper<>).MakeGenericType(type), Inner.CreateConverter(type, options))!;

        private sealed class Wrapper<T>(JsonConverter inner) : JsonConverter<T> where T : struct, Enum
        {
            private readonly JsonConverter<T> inner = (JsonConverter<T>)inner;

            public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                var copy = reader;

                try
                {
                    var value = inner.Read(ref copy, typeToConvert, options);
                    reader = copy;
                    return value;
                }
                catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
                {
                    reader.Skip(); // объект/массив — целиком; у строки и числа Skip ничего не двигает
                    enumSkipped = true;
                    return default;
                }
            }

            public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
                inner.Write(writer, value, options);
        }
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new LenientEnumConverter() },
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                static info =>
                {
                    foreach (var prop in info.Properties)
                    {
                        if (prop.Set is not { } set || prop.CustomConverter is not null
                            || !(Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType).IsEnum)
                            continue;

                        prop.Set = (o, v) =>
                        {
                            if (enumSkipped) enumSkipped = false;
                            else set(o, v);
                        };
                    }
                },
            },
        },
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>Как прошло чтение настроек.</summary>
    public enum ReadResult
    {
        /// <summary>Прочитаны.</summary>
        Read,

        /// <summary>Файла нет — свежая установка.</summary>
        Missing,

        /// <summary>Файл есть, но не прочитался: занят либо испорчен.</summary>
        Unreadable,
    }

    /// <summary>Файл занят и не прочитался: <see cref="Save"/> ничего не пишет, чтобы не стереть его значениями по умолчанию.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool LoadFailed { get; init; }

    public static AppSettings Load(string? path = null) => TryLoad(path, out _);

    /// <summary>
    /// Настройки и то, как они прочитались.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Нужно тем, кому «файла нет» и «файл не прочитался» — разные ответы.
    /// Владелец 30.09: «почему у меня уже второй раз программа первого запуска
    /// появляется». Мастер показывался, когда <see cref="OnboardingDone"/>
    /// читалось как false, а читалось оно так всякий раз, когда чтение
    /// не удавалось: вместо настроек возвращались значения по умолчанию.
    /// Чем именно не удалось чтение у владельца, не установлено — в журнале
    /// причина не писалась.
    /// </para>
    /// <para>
    /// Занятый файл — не испорченный: окно, надзор и zy читают и пишут его
    /// из разных процессов. Такое чтение повторяется несколько раз с короткой
    /// паузой, прежде чем сдаться.
    /// </para>
    /// </remarks>
    /// <summary>
    /// Имя выхода WARP — то же, что <c>Warp.MasqueTag</c>: библиотека настроек
    /// о подписках не знает, а сверить выбор с ним надо здесь.
    /// </summary>
    private const string WarpTag = "Cloudflare WARP";

    /// <summary>
    /// Переведён ли WARP в «выбор пути» (01.10); <c>null</c> — настройки старше.
    /// </summary>
    public bool? WarpIsPath { get; init; }

    /// <summary>
    /// Разовый перевод WARP из запасного в выбор пути (01.10).
    /// </summary>
    /// <remarks>
    /// <para>
    /// До 01.10 включённый WARP подмешивался к подпискам запасным; с 01.10 он
    /// ставит их на паузу. Прочитанный как есть, старый выключатель увёл бы
    /// в WARP целиком каждого, кто включал его запасным, — молча, с выходом
    /// в Москве вместо его серверов.
    /// </para>
    /// <para>
    /// Поэтому один раз: WARP был выбран сервером — он и есть путь, а выбор
    /// снимается (с выключением WARP туннель вернётся к автоподбору подписок);
    /// включён лишь запасным — выключается. Дальше выключатель значит то,
    /// что значит.
    /// </para>
    /// </remarks>
    private static AppSettings WarpAsPath(AppSettings read)
    {
        if (read.WarpIsPath == true)
            return read;

        bool chosen = read.PreferredServer == WarpTag;

        return read with
        {
            WarpEnabled = chosen || (read.WarpEnabled && !read.HasSubscriptionExit),
            PreferredServer = chosen ? null : read.PreferredServer,
            WarpIsPath = true,
        };
    }

    /// <summary>
    /// Выключен ли game filter разовым переводом (01.10); <c>null</c> — настройки старше.
    /// </summary>
    public bool? GameFilterReset { get; init; }

    /// <summary>
    /// Разовое выключение game filter у всех (владелец, 01.10).
    /// </summary>
    /// <remarks>
    /// Выключен по умолчанию он был и прежде, но включали его многие —
    /// советом из обсуждений, — и забывали. Цена измерена: при включённом
    /// десинк подделывал начало игрового UDP Valorant по сетям Riot из
    /// ipset-all (30.09), и под подозрением пинг Genshin (обсуждение #12).
    /// Один раз: включивший его после перевода сохраняет и отметку,
    /// и выключатель дальше значит то, что значит.
    /// </remarks>
    private static AppSettings GameFilterOnce(AppSettings read) =>
        read.GameFilterReset == true ? read : read with { GameFilter = false, GameFilterReset = true };

    /// <summary>
    /// Переведён ли пресет на Universal V11 Lite разовым переводом (03.10); <c>null</c> — настройки старше.
    /// </summary>
    public bool? PresetV11Lite { get; init; }

    /// <summary>
    /// Разовый перевод всех на Universal V11 Lite (владелец, 03.10).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Умолчание сменилось в тот же день (см. <see cref="PresetName"/>), но оно
    /// касается только новых установок, а замеры того дня — у всех: на V10
    /// игровой UDP платил winws2 за каждый новый поток, а сайты Cloudflare
    /// забирала по адресу секция IP fallback.
    /// </para>
    /// <para>
    /// Переводится всякий выбранный пресет. «Не запускать десинк»
    /// (<c>null</c>) остаётся как был: перевод молча включил бы десинк тому,
    /// кто его выключил. Один раз: выбравший после перевода другой пресет
    /// его и сохраняет.
    /// </para>
    /// <para>
    /// Переводит на нынешнее умолчание: с 19.10 настройки старше 03.10
    /// встают сразу на V12 Lite.
    /// </para>
    /// </remarks>
    private static AppSettings PresetOnce(AppSettings read) =>
        read.PresetV11Lite == true
            ? read
            : read with
            {
                PresetName = read.PresetName is null ? null : DefaultPresetName,
                PresetV11Lite = true,
            };

    /// <summary>
    /// Переведён ли V11 Lite на Universal V12 Lite разовым переводом (19.10); <c>null</c> — настройки старше.
    /// </summary>
    public bool? PresetV12Lite { get; init; }

    /// <summary>
    /// Разовый перевод с Universal V11 Lite на V12 Lite (владелец, 19.10).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Владелец: «переводи разово всех с V11 Lite на V12 Lite — как перевод
    /// 03.10, остальные пресеты не трогай». V12 Lite — тот же V11 Lite
    /// и секция «Hetzner TCP» (замер — у <see cref="PresetName"/>), а на
    /// V11 Lite стоит почти всякий: он был умолчанием и целью перевода 03.10.
    /// </para>
    /// <para>
    /// В отличие от 03.10 переводится только V11 Lite: выбравший другой пресет
    /// выбрал его сам. Один раз: вернувшийся после перевода на V11 Lite
    /// на нём и остаётся.
    /// </para>
    /// </remarks>
    /// <summary>
    /// Переведён ли V12 Lite на Zephyron Adaptive разовым переводом (15.11); <c>null</c> — настройки старше.
    /// </summary>
    public bool? PresetAdaptive { get; init; }

    /// <summary>
    /// Разовый перевод всех на Zephyron Adaptive (владелец, 15.11: «по умолчанию должен
    /// быть у всех»). Выключенный десинк остаётся выключенным; вернувшийся после
    /// перевода на свой пресет на нём и остаётся.
    /// </summary>
    private static AppSettings AdaptiveOnce(AppSettings read) =>
        read.PresetAdaptive == true
            ? read
            : read with
            {
                PresetName = read.PresetName is null ? null : DefaultPresetName,
                PresetAdaptive = true,
            };

    /// <summary>
    /// Переведён ли Zephyron Adaptive на Adaptive V2 разовым переводом (13.12); <c>null</c> — настройки старше.
    /// </summary>
    public bool? PresetAdaptiveV2 { get; init; }

    /// <summary>
    /// Разовый перевод с Zephyron Adaptive на Adaptive V2 (владелец, 13.12: «по умолчанию теперь
    /// новый пресет»). Подбор пресета: V2 открыл 95 % проверок, Adaptive — 88 %. Переводится только
    /// стоявший на прежнем умолчании; вернувшийся после перевода на Adaptive на нём и остаётся.
    /// </summary>
    private static AppSettings AdaptiveV2Once(AppSettings read) =>
        read.PresetAdaptiveV2 == true
            ? read
            : read with
            {
                PresetName = string.Equals(read.PresetName, AdaptivePresetName, StringComparison.OrdinalIgnoreCase)
                    ? DefaultPresetName
                    : read.PresetName,
                PresetAdaptiveV2 = true,
            };

    private static AppSettings LiteToV12Once(AppSettings read) =>
        read.PresetV12Lite == true
            ? read
            : read with
            {
                PresetName = string.Equals(read.PresetName, "Universal V11 Lite", StringComparison.OrdinalIgnoreCase)
                    ? "Universal V12 Lite"
                    : read.PresetName,
                PresetV12Lite = true,
            };

    /// <summary>
    /// «Selective Routing» для настроек старше 21.10: включён, если пулы уже заведены.
    /// </summary>
    /// <remarks>
    /// Отметки разового перевода не нужно: прочитанное значение пишется
    /// первым же сохранением, и дальше выключатель значит то, что значит.
    /// </remarks>
    /// <summary>
    /// «Проверка прохода трафика» — по умолчанию вкладывается всем: без неё мёртвый туннель
    /// с живым процессом не замечается. Выбор «нет» от «не выбирал» в файле не отличить, поэтому раз для всех.
    /// </summary>
    private static AppSettings VerifyTrafficOnce(AppSettings read) =>
        read.VerifyTrafficReset == true ? read : read with { VerifyTraffic = true, VerifyTrafficReset = true };

    /// <summary>Автоподбор мостов Telegram — раз для всех, как проверка прохода: «нет» от «не выбирал» в файле не отличить.</summary>
    private static AppSettings TelegramProxyAutoOnce(AppSettings read) =>
        read.TelegramProxyAutoReset == true ? read : read with { TelegramProxyAuto = true, TelegramProxyAutoReset = true };

    /// <summary>
    /// Теги серверов в настройках — без хвоста описания (<see cref="ServerDescription"/>): записанные
    /// прежде с хвостом не нашлись бы, и закрепление ушло бы в автоподбор. Второй раз снимать нечего.
    /// </summary>
    private static AppSettings WithoutServerDescriptions(AppSettings read)
    {
        static string? Clean(string? tag) => tag is null ? null : ServerDescription.Strip(tag);

        return read with
        {
            PreferredServer = Clean(read.PreferredServer),
            AutoPickExcluded = [.. read.AutoPickExcluded.Select(ServerDescription.Strip).Distinct()],
            FavoriteServers = [.. read.FavoriteServers.Select(ServerDescription.Strip).Distinct()],
            Pools = [.. read.Pools.Select(p => p with
            {
                Servers = [.. p.Servers.Select(ServerDescription.Strip).Distinct()],
                Preferred = Clean(p.Preferred),
                Held = Clean(p.Held),
            })],
        };
    }

    private static AppSettings SelectiveRoutingOnce(AppSettings read) =>
        read.SelectiveRouting is null ? read with { SelectiveRouting = read.Pools.Count > 0 } : read;

    /// <summary>
    /// Сняты ли правила по программе разовым переводом (04.10, <see cref="Rules.ProgramRulesOff"/>); <c>null</c> — ещё нет.
    /// </summary>
    public bool? ProgramRulesRemoved { get; init; }

    /// <summary>
    /// Какие правила по программе сняты — словами, «Diablo IV.exe → VPN»:
    /// чтобы предложить вернуть их (11.10, <see cref="Rules.ProgramRulesOff.Restore"/>).
    /// </summary>
    public IReadOnlyList<string>? RemovedProgramRules { get; init; }

    /// <summary>
    /// Версия программы, запущенная последней, — для уведомления после обновления (03.10).
    /// </summary>
    /// <remarks>
    /// Без сборки, одни три числа (<see cref="Updates.UpdateCheck.Current"/>): своя
    /// пересборка обновлением не считается. Решение — в <see cref="Updates.UpdateGreeting"/>.
    /// </remarks>
    public string? LastRunVersion { get; init; }

    /// <summary>
    /// Настройки с нуля — с отметками разовых переводов.
    /// </summary>
    /// <remarks>
    /// Без отметок первое сохранение таких настроек выглядело бы старым файлом,
    /// и следующее чтение перевело бы их ещё раз: включённый человеком game
    /// filter молча выключился бы.
    /// </remarks>
    /// <remarks>
    /// Первый запуск (владелец 08.11: «чтобы всё работало сразу у всех»): «Гибрид» — десинк
    /// для всего, что он чинит, и туннель только маршрутам, которые закрыты по адресу;
    /// выход — встроенный WARP, он не требует подписки; Telegram — через свой прокси.
    /// DNS «авто» сам переходит на DoH, если оператор подменяет имена.
    /// </remarks>
    public static AppSettings Fresh => new()
    {
        WarpIsPath = true,
        WarpEnabled = true,
        TelegramProxy = true,
        // Без секрета прокси не поднимается (отчёт 23.11: пять перезапусков сразу после мастера).
        TelegramProxySecret = FreshSecret.Value,
        GameFilterReset = true,
        VerifyTrafficReset = true,
        TelegramProxyAutoReset = true,
        PresetV11Lite = true,
        PresetV12Lite = true,
        PresetAdaptive = true,
        PresetAdaptiveV2 = true,
    };

    /// <summary>Есть ли выход кроме WARP: подписка или отдельные ключи.</summary>
    [JsonIgnore]
    public bool HasSubscriptionExit => !string.IsNullOrWhiteSpace(SubscriptionUrl) || KeysEnabled;

    /// <summary>Окончание копии прежней исправной записи настроек.</summary>
    public const string LastGood = ".last";

    public static AppSettings TryLoad(string? path, out ReadResult result)
    {
        var target = path ?? DefaultPath;

        if (!File.Exists(target))
        {
            result = ReadResult.Missing;
            return Fresh;
        }

        string? text = null;

        for (int attempt = 0; attempt < 5 && text is null; attempt++)
        {
            try
            {
                text = File.ReadAllText(target);
            }
            catch (IOException)
            {
                Thread.Sleep(60);
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(60);
            }
        }

        if (text is null)
        {
            result = ReadResult.Unreadable;
            return Fresh with { LoadFailed = true };
        }

        try
        {
            // Флаг мог остаться от прошлого чтения, оборванного ошибкой JSON.
            enumSkipped = false;
            var read = DeserializeRepairing(text, out bool repaired)
                ?? throw new JsonException("пустой файл настроек");

            // Поле не того типа выброшено, прочее прочитано; исходник — в копию, как у испорченного.
            if (repaired)
                KeepBad(target);

            result = ReadResult.Read;

            // Режим сводится к выключателям при каждом чтении. 0.7.0 писала
            // «выборочный» рядом с включённым «игнорировать исключения»:
            // тогда настройка режима не меняла. С 23.09 меняет, и прочитанный
            // как есть записанный режим развёл бы окно и движок — окно
            // показывало бы «всё в туннель», а конфиг собирался бы по книге.
            //
            // 8.8.8.8 переводится на 8.8.4.4: это тот же Google с тем же
            // сертификатом, а записан он почти у всех потому, что стоял
            // по умолчанию, а не потому, что выбран. Без перевода смена
            // умолчания 27.09 досталась бы только новым установкам.
            //
            // Mullvad тоже: его убрали из списка 10.10, и выбравший его
            // остался бы с DoH на адрес без имени для сертификата — туннель
            // без имён.
            return WithoutServerDescriptions(TelegramProxyAutoOnce(VerifyTrafficOnce(SelectiveRoutingOnce(AdaptiveV2Once(AdaptiveOnce(LiteToV12Once(PresetOnce(GameFilterOnce(WarpAsPath(read with
            {
                Mode = read.Engines.Mode,
                DnsServer = read.DnsServer is "8.8.8.8" or MullvadDns ? GoogleDns : read.DnsServer,
            }))))))))));
        }
        catch (Exception)
        {
            // Испорченный файл настроек не повод не запуститься: берём значения
            // по умолчанию. Копия нужна, чтобы следующее сохранение не стёрло
            // подписку человека без следа.
            bool kept = KeepBad(target);

            // Есть прежняя исправная запись — берём её: сохранение тут же вернёт основной файл.
            if (!target.EndsWith(LastGood, StringComparison.Ordinal)
                && File.Exists(target + LastGood)
                && TryLoad(target + LastGood, out var previous) is var restored
                && previous == ReadResult.Read)
            {
                result = ReadResult.Read;
                return restored;
            }

            // Копия снята — сохранение лечит файл; не снялась — запись запрещена (LoadFailed),
            // иначе следующее сохранение стёрло бы подписку человека без следа.
            result = ReadResult.Unreadable;
            return kept ? Fresh : Fresh with { LoadFailed = true };
        }
    }

    /// <summary>Копия файла рядом (.bad-…), один раз на содержимое: каждое чтение испорченного плодило копии.</summary>
    private static bool KeepBad(string target)
    {
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(target))!;
            var bytes = File.ReadAllBytes(target);
            var same = Directory.EnumerateFiles(dir, Path.GetFileName(target) + ".bad-*")
                .Any(f => new FileInfo(f).Length == bytes.Length && File.ReadAllBytes(f).AsSpan().SequenceEqual(bytes));

            if (!same)
                File.WriteAllBytes(target + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), bytes);

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Читает настройки; поле не того типа (правка руками, чужая версия) выбрасывается, остальные остаются.
    /// </summary>
    /// <remarks>
    /// Аудит обновления 09.12: одно такое поле сбрасывало к заводским все — подписку, выбранный сервер, группы.
    /// Сломанный JSON (не разбирается вовсе) так не чинится и идёт прежним путём.
    /// </remarks>
    private static AppSettings? DeserializeRepairing(string text, out bool repaired)
    {
        repaired = false;
        System.Text.Json.Nodes.JsonObject? root = null;

        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return root is null
                    ? JsonSerializer.Deserialize<AppSettings>(text, Options)
                    : root.Deserialize<AppSettings>(Options);
            }
            catch (JsonException ex) when (attempt < 10 && TopProperty(ex.Path) is { } bad)
            {
                root ??= System.Text.Json.Nodes.JsonNode.Parse(text) as System.Text.Json.Nodes.JsonObject;

                if (root is null || !root.Remove(bad))
                    throw;

                repaired = true;
            }
        }
    }

    /// <summary>Имя поля верхнего уровня из пути ошибки: «$.Pools[0].Servers» → «Pools».</summary>
    private static string? TopProperty(string? path)
    {
        if (path is null || !path.StartsWith("$.", StringComparison.Ordinal) || path.Length < 3)
            return null;

        var rest = path[2..];
        int end = rest.IndexOfAny(['.', '[']);
        return end < 0 ? rest : rest[..end];
    }

    /// <summary>
    /// Записывает настройки целиком и разом.
    /// </summary>
    /// <remarks>
    /// Через временный файл и подмену: прежняя запись поверх открытого файла
    /// сперва обрезала его до нуля, и чтение из другого процесса в это мгновение
    /// получало пустоту — то есть настройки по умолчанию, вплоть до мастера
    /// первого запуска (30.09). Подмена файла на Windows падает, пока его держит
    /// читающий, — поэтому несколько попыток.
    /// </remarks>
    public void Save(string? path = null)
    {
        // Не прочитанные настройки — это значения по умолчанию; запись стёрла бы файл человека.
        if (LoadFailed)
            return;

        var target = path ?? DefaultPath;
        var directory = Path.GetDirectoryName(target);

        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        // Уникальное имя: два процесса не должны писать в один временный файл.
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            AtomicFile.WriteDurable(temp, new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(this, Options)));

            // Прежняя исправная запись — рядом (.last): файл, испорченный сбоем диска или питания,
            // читается из неё, а не сбрасывается к умолчаниям вместе с подпиской (аудит 13.12).
            try
            {
                if (new FileInfo(target) is { Exists: true, Length: > 2 })
                    File.Copy(target, target + LastGood, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(temp, target, overwrite: true);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 9)
                {
                    Thread.Sleep(50);
                }
            }
        }
        catch
        {
            try { File.Delete(temp); } catch (Exception) { }
            throw;
        }
    }

    /// <remarks>
    /// <para>
    /// Имена — те же, что в окне с 04.10 (<see cref="WorkModes"/>). До 06.10
    /// здесь стояли прежние пять («выборочно», «всё через VPN, кроме РФ»), и
    /// отчёт владельца 06.10 называл один режим двумя языками: сводка —
    /// «Гибрид», «Диагностика» и проверка блокировок — «выборочно».
    /// </para>
    /// <para>
    /// Режим с туннелем без выхода называется тем, чем он на деле и является.
    /// Иначе выходит обман в одну строку: человек читает «Гибрид», ждёт, что
    /// часть имён пойдёт через VPN, а туннеля нет вовсе — и не понимает,
    /// почему правило «через VPN» ничего не меняет.
    /// </para>
    /// </remarks>
    public string DescribeMode()
    {
        var engines = Engines;

        if (WorkModes.Of(engines) is not { } mode)
            return "выключено";

        var name = WorkModes.Name(mode);

        if (engines.Tunnel && !HasTunnelExit)
            return engines.Desync ? $"{name} — VPN не задан, работает только десинк" : $"{name} — VPN не задан";

        return engines.Tunnel && engines.IgnoreExclusions ? $"{name} без исключений" : name;
    }

    /// <summary>Нужен ли в этом режиме туннель.</summary>
    /// <remarks>
    /// <para>
    /// Поднимать sing-box там, где он никуда не ведёт, значит без причины
    /// держать TUN и путать поиск неисправностей: адаптер есть, маршруты
    /// стоят, а трафик через них не идёт.
    /// </para>
    /// <para>
    /// Не сохраняется: выводится из режима. Попав в файл, такое поле выглядит
    /// настройкой — его правят, а оно не действует, потому что при чтении
    /// пересчитывается заново.
    /// </para>
    /// </remarks>
    /// <remarks>
    /// Выключатель спрашивается первым, и это исправление 21.09. Он тогда
    /// только появился, а здесь по-прежнему спрашивался режим — и туннель
    /// поднимался бы при погашенном выключателе, потому что режим при этом
    /// остаётся «выборочным». Щелчок не делал ничего, и узнать об этом
    /// можно было бы только по живому TUN.
    /// </remarks>
    [JsonIgnore]
    public bool NeedsProxy => Engines.Tunnel && Mode switch
    {
        // Выборочный без выхода — это просто десинк, и поднимать ради него
        // TUN незачем. В этом режиме всё и так идёт мимо туннеля, кроме
        // выведенных в него правилами; без подписки выводить некуда,
        // и правила «через VPN» молча не срабатывают — ровно как если бы
        // человек выбрал «только десинк» руками.
        //
        // Прежде здесь смотрели на один режим, и без подписки не поднималось
        // НИЧЕГО: сборка конфига отвечала «Подписка не задана», запуск
        // отказывался, и десинк не получал своего шанса. Программа без
        // подписки выглядела нерабочей целиком, хотя половина её работы
        // подписки не требует вовсе.
        OperatingMode.Selective => HasTunnelExit,

        // А вот «всё через VPN» без выхода молча превратилось бы в «ничего
        // через VPN» — то есть в обратное обещанному, и трафик, который
        // человек просил спрятать, пошёл бы открыто. Здесь отказ громче
        // и честнее: пусть сборка конфига скажет, чего не хватает.
        OperatingMode.ProxyAll or OperatingMode.ProxyStrict => true,

        _ => false,
    };

    /// <summary>
    /// Есть ли куда заворачивать трафик.
    /// </summary>
    /// <remarks>
    /// WARP считается выходом наравне с подпиской: он и заведён затем, чтобы
    /// работать, когда подписки нет. Прежде сборка конфига отказывалась
    /// при пустой ссылке, не глядя на выключатель, и включённый WARP
    /// в одиночку не поднимался вовсе.
    /// </remarks>
    [JsonIgnore]
    public bool HasTunnelExit => !string.IsNullOrWhiteSpace(SubscriptionUrl) || WarpEnabled || KeysEnabled;

    /// <summary>
    /// Есть ли отдельные ключи в работе (0.9.0).
    /// </summary>
    /// <remarks>
    /// Сами ключи — в subscriptions.json рядом со ссылками: это пароли,
    /// и в настройках им не место. Здесь только признак, чтобы с одними
    /// ключами, без подписки и WARP, программа не решала, что выхода нет.
    /// Ставит его окно (SubscriptionBook); консоль ключей не читает.
    /// </remarks>
    public bool KeysEnabled { get; init; }

    /// <summary>
    /// Нужен ли десинк.
    /// </summary>
    /// <remarks>
    /// <para>
    /// По выключателю, а не по режиму, и это исправление 21.09. Прежде
    /// здесь стояло «режим не выключен и пресет задан», и выключенный
    /// десинк поднимался бы как ни в чём не бывало: режимом «туннель
    /// без десинка» оказывается ProxyAll, а условие пропускало его
    /// насквозь.
    /// </para>
    /// <para>
    /// Глубже причина в том, что сочетаний четыре, а режимов пять, и одно
    /// из сочетаний режимом не выражается вовсе — «туннель по маршрутам
    /// без десинка». Спрашивать режим о том, чего он не знает, значит
    /// получать неверный ответ молча.
    /// </para>
    /// </remarks>
    /// <remarks>
    /// С 23.09 — по <see cref="EngineChoice.DesyncRuns"/>: при игнорируемых
    /// исключениях всё уходит в туннель, и у десинка работы нет.
    /// </remarks>
    [JsonIgnore]
    public bool NeedsDesync => Engines.DesyncRuns && PresetName is not null;

    /// <summary>
    /// Поднимать ли движок туннеля ради одного DNS — при десинке без туннеля.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Замер 03.10 у владельца: открытый DNS (UDP/53) к 8.8.4.4 и 1.0.0.1
    /// подменяется — <c>whoami.akamai.net</c> отвечает 193.232.93.x, а
    /// www.youtube.com и rutracker.org получают NXDOMAIN с флагом aa (по вики
    /// Zapret GUI — DNAT ТСПУ на резолверы НСДИ, с августа 2026). Без туннеля
    /// имена разрешает сама Windows, и десинку тогда нечего чинить: имя
    /// не разрешилось.
    /// </para>
    /// <para>
    /// Владелец 03.10: пробовать, если DNS стоит «через туннель». Туннеля здесь
    /// нет, поэтому «через туннель» значит «через движок»: sing-box ловит
    /// запросы Windows к её же резолверам в узком TUN и спрашивает выбранный
    /// резолвер по DoH напрямую. Выхода VPN в таком конфиге нет, системный
    /// DNS не трогается. По умолчанию выключено вместе с «через туннель».
    /// </para>
    /// </remarks>
    [JsonIgnore]
    public bool NeedsDnsEngine => !NeedsProxy && NeedsDesync && (UseRouterDns || DnsCryptActive is not null || DnsVia == DnsRoute.Tunnel);

    /// <summary>Метка подписки в именах серверов сменилась: выбранный, избранные, исключённые и группы — на новую.</summary>
    public AppSettings RenameLabel(string oldName, string newName)
    {
        string Move(string tag) => tag.EndsWith(SubscriptionNaming.Label + oldName, StringComparison.Ordinal)
            ? tag[..^oldName.Length] + newName
            : tag;

        return this with
        {
            PreferredServer = PreferredServer is null ? null : Move(PreferredServer),
            FavoriteServers = [.. FavoriteServers.Select(Move)],
            AutoPickExcluded = [.. AutoPickExcluded.Select(Move)],
            Pools = [.. Pools.Select(p => p with
            {
                Servers = [.. p.Servers.Select(Move)],
                Preferred = p.Preferred is null ? null : Move(p.Preferred),
                Held = p.Held is null ? null : Move(p.Held),
            })],
        };
    }

    public string DescribeServer() => PreferredServer ?? "авто (по задержке)";

    public string DescribePreset() => PresetName ?? "не запускать";
}

/// <summary>Сколько эффектов рисует окно: от полного набора до минимума для старых ПК.</summary>
public enum EffectsProfile
{
    /// <summary>Частицы погуще, 30 кадров/с, искры.</summary>
    Full,

    /// <summary>Частиц вдвое меньше, 20 кадров/с.</summary>
    Balanced,

    /// <summary>Без частиц, искр, дрейфа сияния и ореолов — неподвижный фон.</summary>
    Lite,
}
