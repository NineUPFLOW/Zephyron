using System.Net;
using System.Text;

namespace Zephyron.Zapret;

/// <summary>
/// Свой профиль десинка: имена, которым рецепт выбран руками.
/// </summary>
/// <remarks>
/// Нужен затем, что режим <c>desync</c> в правилах до сих пор означал одно —
/// «мимо туннеля». Что с именем сделает winws2, решал пресет, и если имя
/// не попадало ни в один его список, не делалось ничего. Снаружи это
/// неотличимо от неработающего десинка.
/// </remarks>
public sealed record OwnDesyncProfile
{
    public required string Name { get; init; }

    /// <summary>Шаги <c>--lua-desync</c> по порядку, без ключа.</summary>
    public required IReadOnlyList<string> Steps { get; init; }

    /// <summary>Полный путь к списку имён для этого профиля.</summary>
    public required string HostListPath { get; init; }

    /// <summary>
    /// Порты для <c>--filter-tcp</c>; пусто — <see cref="PresetPorts.Default"/>.
    /// </summary>
    /// <remarks>
    /// Берутся у секции пресета, которую профиль подменяет, — см.
    /// <see cref="PresetPorts.ForDomains"/>. Прежде тут стояло зашитое
    /// <c>80,443</c>, и на Discord это значило, что половина его портов
    /// оставалась без обработки вовсе.
    /// </remarks>
    public string? Ports { get; init; }
}

/// <summary>
/// Собирает командную строку winws2 из пресета.
/// </summary>
public static class WinwsCommandLine
{
    /// <summary>
    /// Разворачивает пресет в список аргументов запуска.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Аргументы берутся как есть, включая разделители <c>--new</c>: winws2
    /// разбирает их сам, и полагаться на полноту нашей модели при запуске
    /// нельзя. Незнакомый ключ должен дойти до движка нетронутым, иначе
    /// пресет поедет молча и не так, как задумывал автор.
    /// </para>
    /// <para>
    /// Пути к спискам в пресете относительные (<c>lists/youtube.txt</c>),
    /// поэтому процесс обязан запускаться с рабочим каталогом в корне Zapret.
    /// Переписывать их в абсолютные здесь нельзя: тогда сломается перенос
    /// установки, а winws2 всё равно резолвит их сам.
    /// </para>
    /// </remarks>
    /// <param name="excludeList">
    /// Файл имён, которые десинку трогать нельзя. <c>null</c> либо пустой
    /// путь — ключ не добавляется вовсе, и командная строка остаётся ровно
    /// такой, какой её задумал автор пресета.
    /// </param>
    /// <param name="own">
    /// Свои профили: имена, которым человек выбрал рецепт руками.
    /// </param>
    /// <param name="gameFilter">
    /// Дописать секции game filter (см. <see cref="GameFilter"/>). Выключенный
    /// не меняет в строке ничего — ни секций, ни перехвата.
    /// </param>
    /// <param name="tunnelServers">
    /// Адреса серверов туннеля: их пакеты winws2 не перехватывает вовсе
    /// (см. <see cref="TunnelCapture"/>). Без адресов строка остаётся как была.
    /// </param>
    /// <param name="tunnelFakeRange">
    /// Диапазон подменных адресов туннеля: соединения на них идут в VPN,
    /// и десинк их тоже не перехватывает.
    /// </param>
    /// <param name="udpOff">
    /// Сети, UDP к которым десинк не перехватывает (<see cref="UdpOffDesync"/>).
    /// </param>
    /// <param name="tunAddresses">
    /// Адреса нашего TUN: пакеты по дороге в туннель и из него десинк не видит,
    /// они пройдут через него на выходе из sing-box.
    /// </param>
    /// <param name="capture">
    /// Ширина перехвата поверх пресета (<see cref="PresetCapture"/>). Ставится
    /// до game filter: тот расширяет уже выбранный уровень, а не наоборот.
    /// </param>
    /// <param name="keepList">
    /// Дыры в щите: имена внутри его зон, которым человек оставил десинк
    /// (<see cref="DefaultKeepListPath"/>). Пустой или <c>null</c> — щит как был.
    /// </param>
    /// <param name="lans">
    /// Виртуальные локалки Радмина и Hamachi: десинк их не перехватывает
    /// (<see cref="TunnelCapture"/>). Без сетей строка остаётся как была.
    /// </param>
    /// <param name="warpApi">
    /// WARP — выбранный путь туннеля: регистрация идёт на api.cloudflareclient.com
    /// и доходит только под десинком (замер: узел 104.17.0.1), поэтому имя
    /// покрывается всегда (<see cref="WarpApiProfile"/>).
    /// </param>
    public static IReadOnlyList<string> Build(
        ZapretPreset preset,
        string? excludeList = null,
        IReadOnlyList<OwnDesyncProfile>? own = null,
        bool gameFilter = false,
        IReadOnlyList<IPAddress>? tunnelServers = null,
        string? tunnelFakeRange = null,
        IReadOnlyList<string>? udpOff = null,
        IReadOnlyList<IPAddress>? tunAddresses = null,
        Core.CaptureWidth capture = Core.CaptureWidth.Preset,
        string? keepList = null,
        IReadOnlyList<string>? lans = null,
        bool warpApi = false,
        bool videoWindow = false,
        IReadOnlyList<string>? panelHosts = null,
        string? directList = null,
        string? zapretRoot = null,
        bool telegramBridges = false,
        string? youTubeWs = null)
    {
        // WS даёт окно всем узлам видео сразу — точечное окно (VideoWindow) рядом с ним лишнее.
        bool ws = YouTubeWs.Find(youTubeWs) is not null;
        var arguments = BuildPreset(preset, excludeList, own, keepList, warpApi, videoWindow && !ws, panelHosts, directList, ws ? youTubeWs : null);

        if (telegramBridges)
            arguments.AddRange(TelegramBridgesProfile(preset));

        PresetCapture.Apply(arguments, capture);

        // Полный фильтр пресета (--wf-raw) расширить портами игр нельзя: секции игр не увидели бы
        // ни одного пакета, а окно показывало бы Game Filter включённым. Честно пишем и не добавляем.
        if (gameFilter && !PresetCapture.Applies(arguments))
            Console.WriteLine("Game Filter не применён: у пресета свой полный фильтр перехвата (--wf-raw), порты игр в него не добавить.");
        else if (gameFilter)
            GameFilter.Apply(arguments);

        TunnelCapture.Apply(arguments, tunnelServers, tunnelFakeRange, udpOff, tunAddresses, lans);

        // Таблица соединений winws2 держит установленное TCP 300 с, а запись заводится только по SYN:
        // соединение, помолчавшее 5 минут (Discord, вкладки, WebSocket), из неё выпадает, и каждый
        // его пакет снова ищет профиль — с проверкой времени изменения каждого файла списков (у нас
        // их под сотню). 12 часов для установленного TCP и 5 минут для UDP; заданное пресетом — его.
        if (!arguments.Any(a => a.StartsWith(CtrackTimeoutsKey, StringComparison.OrdinalIgnoreCase)
                || a.Equals("--ctrack-disable", StringComparison.OrdinalIgnoreCase)
                || a.Equals("--ctrack-disable=1", StringComparison.OrdinalIgnoreCase)))
        {
            // Глобальный ключ от места не зависит; ставится за глобальными ключами головы, до первого профиля.
            int first = arguments.FindIndex(a => !GlobalKeys.Any(key => a.StartsWith(key, StringComparison.OrdinalIgnoreCase)));
            arguments.Insert(first < 0 ? arguments.Count : first, CtrackTimeouts);
        }

        // Малое окно с заниженным множителем: пересчёт окна — в каждой секции TCP (VideoWindow.Ramp).
        var beforeRamp = arguments.ToList();
        VideoWindow.Ramp(arguments, zapretRoot is null ? null : ListHasGoogle(zapretRoot));

        // Строка запуска Windows — не длиннее 32 767 символов (14.11: переполнение молча
        // не давало winws2 подняться). Необязательное — исключения «напрямую» — уходит первым.
        if (Length(arguments) > SafeLength && arguments.RemoveAll(a => directList is not null && a == DirectAddresses.Exclude(directList)) > 0)
            Console.WriteLine("Строка winws2 близка к пределу Windows: сети «напрямую» из секций по адресам не исключены.");

        // Всё ещё длиннее: следующее необязательное — пересчёт малого окна по секциям. Без этого
        // winws2 молча не поднимался бы вовсе (аудит 13.12).
        if (Length(arguments) > SafeLength && arguments.Count != beforeRamp.Count)
        {
            var shorter = beforeRamp.Where(a => directList is null || a != DirectAddresses.Exclude(directList)).ToList();

            if (Length(shorter) < Length(arguments))
            {
                arguments = shorter;
                Console.WriteLine("Строка winws2 близка к пределу Windows: пересчёт малого окна по секциям не добавлен.");
            }
        }

        if (Length(arguments) > SafeLength)
            Console.WriteLine($"Строка winws2 — {Length(arguments)} знаков, предел Windows 32 767: winws2 может не запуститься. Выберите пресет короче или отключите лишние свои рецепты.");

        // Окну нужно подтверждение рукопожатия, а оно без данных (VideoWindow).
        if (arguments.Contains(VideoWindow.SynStep) && !VideoWindow.CaptureEmptyAcks(arguments))
            Console.WriteLine("Видео под фильтром: у пресета фильтр перехвата задан файлом, малое окно не встанет.");

        return arguments;
    }

    private static List<string> BuildPreset(
        ZapretPreset preset,
        string? excludeList,
        IReadOnlyList<OwnDesyncProfile>? own,
        string? keepList = null,
        bool warpApi = false,
        bool videoWindow = false,
        IReadOnlyList<string>? panelHosts = null,
        string? directList = null,
        string? youTubeWs = null)
    {
        var arguments = new List<string>();

        // Первый профиль пресета лежит в его голове, до первого --new. Дальше он — обычная секция:
        // после своих профилей, окна видео, WARP и панелей, с той же обработкой, что у остальных.
        // Прежде без щита и WS голова шла как есть первой, и первый профиль пресета забирал
        // пакеты раньше своих рецептов и профиля SYN — у людей без пинов они не срабатывали
        // на именах этого профиля (аудит 13.12).
        var (globals, firstProfile) = SplitGlobals(preset.GlobalArguments);

        if (firstProfile.Count > 0)
            preset = preset with { GlobalArguments = globals, Sections = [PresetReader.BuildSection(firstProfile), .. preset.Sections] };

        // Щит «не трогать» — самым первым профилем, раньше и пресета, и своих
        // рецептов (Shield). До первого --new у пресета лежат вперемешку
        // глобальные ключи и его первый профиль; глобальные от места не зависят,
        // поэтому идут вперёд, а первый профиль — после щита, своим --new.
        // Без щита голова остаётся ровно как в файле.
        bool shielded = HasEntries(excludeList);

        // YouTube WS — раньше всех секций пресета, в том числе первой, что лежит в его голове:
        // первый совпавший профиль забирает пакет себе.
        var ws = youTubeWs is null ? null : Zapret.YouTubeWs.Profile(youTubeWs);

        arguments.AddRange(globals);

        if (shielded)
            arguments.AddRange(Shield(excludeList!, HasEntries(keepList) ? keepList : null));

        // Профиль WS начинается с --new; без щита он первый, и разделитель ему не нужен.
        if (ws is not null)
            arguments.AddRange(shielded ? ws : ws.Skip(1));

        // Без щита и WS первым профилем станет следующий за глобальными ключами — его --new лишний:
        // с ним первым профилем winws2 был бы пустой, без фильтров и рецептов.
        bool leadingNew = !shielded && ws is null;

        // Свои профили идут перед пресетовскими, и это единственное место,
        // где порядок решает всё: winws2 отдаёт пакет первому профилю,
        // чей фильтр совпал, и дальше не смотрит. Стоя после, наш рецепт
        // никогда бы не сработал на именах, которые пресет уже забрал себе
        // под «пропустить» — а это ровно тот случай, ради которого выбор
        // рецепта и заведён.
        // Узлы видео под фильтром (VideoWindow): SYN к сетям Google — раньше и своих рецептов,
        // и секций пресета; ClientHello winws2 отдаёт уже по имени, и шаг слежения стоит в каждом
        // профиле с именами видео — и в своём рецепте (отчёт с Ростелекома 10.11: рецепт
        // «Google (сервисы)» на googlevideo забирал ClientHello у профиля окна).
        if (videoWindow)
        {
            arguments.Insert(0, $"--lua-init=@lua/{VideoWindow.Module}");
            arguments.AddRange(VideoWindow.SynProfile());
        }

        if (youTubeWs is not null)
            arguments.InsertRange(0, Zapret.YouTubeWs.Globals(youTubeWs, arguments));

        foreach (var profile in own ?? [])
        {
            if (profile.Steps.Count == 0 || string.IsNullOrWhiteSpace(profile.HostListPath))
                continue;

            arguments.Add("--new");
            arguments.Add($"--name=Zephyron: {profile.Name}");


            // Порты те же, что у подменяемой секции. Зашитое 80,443 стоило
            // дорого: у Discord секция объявлена на восьми портах, и пять
            // из них — запасные HTTPS у Cloudflare, куда клиент уходит сам,
            // когда сеть ведёт себя плохо. Профиль забирал имя себе, а его
            // трафик на 2053 или 8443 не видел вовсе.
            //
            // Кроме «не трогать»: у него фильтры щита, весь TCP и QUIC. Рецепт
            // чинит то, что чинила бы секция, и её портов ему довольно; pass
            // обещает, что имя не тронет никто, — а соединение на порт вне
            // списка секции и QUIC прошли бы мимо него к пресету.
            if (RecipeCatalog.IsPass(profile.Steps))
            {
                arguments.Add("--filter-tcp=*");
                arguments.Add("--filter-udp=443");
            }
            else
            {
                arguments.Add("--filter-tcp="
                    + (string.IsNullOrWhiteSpace(profile.Ports) ? PresetPorts.Default : profile.Ports));
            }

            // Прямые слэши, а не обратные. winws2 разбирает аргументы по правилам
            // Cygwin (родная сборка с 07.10 их повторяет), и обратный слэш
            // проходит у него как знак экранирования: путь доезжал без
            // разделителей вовсе. Прямые понимают и Windows, и Cygwin.
            arguments.Add($"--hostlist={Forward(profile.HostListPath)}");
            arguments.Add(OutRange);

            // Свой профиль — весь TCP и QUIC, то есть под щитом целиком
            // (NeedsOwnExclude); копия списка нужна, только когда щита нет.
            if (!string.IsNullOrWhiteSpace(excludeList) && !shielded)
                arguments.Add($"--hostlist-exclude={Forward(excludeList)}");

            var steps = profile.Steps.Select(step => $"--lua-desync={step}").ToList();
            arguments.AddRange(videoWindow && ListsVideo(profile.HostListPath) ? VideoWindow.Watched(steps) : steps);
        }

        if (warpApi)
            arguments.AddRange(WarpApiProfile(preset));

        // Панели подписок: многие провайдер режет по имени (13.11: gate.vpnomni.com — TLS молчит,
        // с общим рецептом пресета — 200 за 0,3–0,5 с), а за новыми серверами идут как раз тогда,
        // когда туннель лёг. «Напрямую» человека щит забирает раньше этого профиля.
        if (panelHosts is { Count: > 0 })
            arguments.AddRange(PanelProfile(preset, panelHosts));

        // Видео YouTube — только по TCP: его и мерят проверка с автоподбором. Замер 05.11,
        // новые соединения через десинк: QUIC к зарубежным узлам Google сбоил в 7–12 из 25,
        // TCP к тому же redirector — 0 из 25. Браузер без QUIC сразу идёт по TCP.
        if (preset.Sections.Any(s => s.RawArguments.Any(a => a.Contains("googlevideo", StringComparison.OrdinalIgnoreCase))))
            arguments.AddRange(NoYouTubeQuic);

        foreach (var section in preset.Sections)
        {
            arguments.Add("--new");

            // Сети «напрямую» человека — секциям без имён: они имени не спрашивают (DirectAddresses).
            // Секции по именам закрывает щит; ключ в каждой из ~80 секций переполнял строку
            // запуска сверх предела Windows в 32 767 символов (14.11: winws2 не поднимался).
            if (directList is not null && !FiltersByName(section))
                arguments.Add(DirectAddresses.Exclude(directList));

            // Исключение повторяется в каждой секции намеренно: winws2
            // разбирает --hostlist-exclude в пределах профиля, и один ключ
            // в начале накрыл бы только первый из полутора десятков.
            //
            // Ставится сразу после --new, до аргументов секции: так его
            // не перекроет собственный --hostlist-exclude пресета, если тот
            // однажды появится, — последний в профиле побеждает.
            //
            // Но только там, где секция и сама работает по именам. Исключение
            // по имени в профиле, который отбирает трафик по адресам либо
            // по классификатору L7, означать не может ничего: имени в таких
            // пакетах нет. Зато оно превращает профиль в хостлистовый, а такой
            // ждёт разобранного имени — и пакет без имени может ему уже
            // не достаться. Под это попадают ровно голосовые секции Discord:
            // «Голосовые звонки/чаты» отбирает по stun и discord, «Discord UDP»
            // по ipset, и в обеих имени не бывает никогда.
            //
            // Это и оказалось единственным, чем наш запуск отличался от чужих
            // на том же пресете: 51 лишний ключ и ни одной потерянной строки.
            //
            // И не там, где секцию накрывает щит (NeedsOwnExclude, 03.10).
            // Щит стоит первым и забирает имя раньше любой секции, так что
            // копия списка в ней ничего не решает — а стоит дорого: winws2
            // v1.0.3–1.0.5.2 при каждом поиске профиля проверяет время изменения
            // каждого файла списков у подходящих профилей, под Cygwin это
            // ~0,3 мс на файл, и наша копия удваивала число таких проверок
            // в секциях по именам. Замер 03.10: новое соединение стоило
            // winws2 28–38 мс процессора на V10 и 1,6–2 мс на пресете
            // из семи профилей.
            if (!string.IsNullOrWhiteSpace(excludeList) && FiltersByName(section) && NeedsOwnExclude(section, shielded))
                arguments.Add($"--hostlist-exclude={Forward(excludeList)}");

            var raw = VideoWindow.SparedFromSynData(section.RawArguments);
            arguments.AddRange(videoWindow && VideoWindow.IsVideoSection(raw) ? VideoWindow.Watched(raw) : raw);
        }

        // Страховка последним профилем: приветствие Chrome идёт двумя пакетами, и если имя
        // не собралось, секция по списку доменов пакет пропустит (вики Zapret, 27.10), а адрес
        // виден сразу. Рецепт — той же секции. Кэши у провайдера в список не входят.
        if (preset.Sections.FirstOrDefault(IsVideoTcp) is { } video)
        {
            arguments.Add("--new");
            arguments.Add("--name=Zephyron: googlevideo по адресу");
            arguments.Add("--ipset=lists/ipset-googlevideo.txt");
            var tail = video.RawArguments.Where(a =>
                !a.StartsWith("--name=", StringComparison.Ordinal)
                && !a.StartsWith("--hostlist", StringComparison.Ordinal)).ToList();
            arguments.AddRange(videoWindow ? VideoWindow.Watched(tail) : tail);
        }

        // Глобальные ключи --new не содержат: первый --new — граница перед первым профилем.
        if (leadingNew)
            arguments.Remove("--new");

        return arguments;
    }

    /// <summary>
    /// Проверка списка секции на имена Google для <see cref="VideoWindow.Ramp"/>: путь — от корня
    /// Zapret, как его разрешает winws2. Нет файла или не прочитался — «есть»: лишний шаг
    /// безвреден, пропущенный оставил бы соединение с узлом видео без пересчёта окна.
    /// </summary>
    private static Func<string, bool> ListHasGoogle(string zapretRoot)
    {
        var seen = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        return list =>
        {
            var path = Path.IsPathRooted(list) ? list : Path.Combine(zapretRoot, list.Replace('/', Path.DirectorySeparatorChar));

            if (seen.TryGetValue(path, out bool known))
                return known;

            bool found;

            try
            {
                found = !File.Exists(path)
                    || VideoWindow.HasGoogleName(File.ReadLines(path).Where(l => !l.TrimStart().StartsWith('#')));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                found = true;
            }

            return seen[path] = found;
        };
    }

    /// <summary>Запас до предела строки запуска Windows (32 767): путь к exe и кавычки.</summary>
    public const int SafeLength = 31_000;

    /// <summary>Длина строки запуска: аргументы через пробел, с кавычками там, где есть пробел.</summary>
    public static int Length(IEnumerable<string> arguments) =>
        arguments.Sum(a => a.Length + 1 + (a.Contains(' ') ? 2 : 0));

    private const string WarpApiHost = "api.cloudflareclient.com";

    /// <summary>
    /// Профиль для API регистрации WARP: TLS 443, рецепт — из самого пресета.
    /// </summary>
    /// <remarks>
    /// Стоит перед секциями пресета: иначе имя могла бы забрать чужая секция
    /// раньше. Имя инлайном (<c>--hostlist-domains</c>, один хост), а не списком —
    /// без файла и без лимита хостлиста в 16К у winws2 1.0.7. Рецепт берётся у секции
    /// пресета, уже закрывающей это имя, а если её нет — у первой общей секции TLS
    /// на 443 (по именам, без UDP). Нет ни той, ни другой — профиль не добавляется.
    /// </remarks>
    private static IReadOnlyList<string> WarpApiProfile(ZapretPreset preset)
    {
        static bool Tls443(ZapretSection s) =>
            s.RawArguments.Any(a => a.StartsWith("--filter-tcp=", StringComparison.Ordinal)
                && PresetCapture.Ranges(a["--filter-tcp=".Length..]).Any(r => r.First <= 443 && 443 <= r.Last))
            && !s.RawArguments.Any(a => a.StartsWith("--filter-udp=", StringComparison.Ordinal));

        static List<string> Steps(ZapretSection s) =>
            s.RawArguments.Where(a => a.StartsWith("--lua-desync=", StringComparison.Ordinal)).ToList();

        var section =
            preset.Sections.FirstOrDefault(s => Tls443(s) && Steps(s).Count > 0
                && s.InlineDomains.Any(d => d.Equals(WarpApiHost, StringComparison.OrdinalIgnoreCase)))
            ?? preset.Sections.FirstOrDefault(s => Tls443(s) && Steps(s).Count > 0 && FiltersByName(s)
                && !Steps(s).Any(a => a is "--lua-desync=pass" or "--lua-desync=drop"));

        if (section is null)
            return [];

        return
        [
            "--new",
            "--name=Zephyron: WARP API",
            "--filter-tcp=443",
            $"--hostlist-domains={WarpApiHost}",
            OutRange,
            .. Steps(section),
        ];
    }

    /// <summary>
    /// Мосты прокси Telegram (kwsN.*.co.uk за Cloudflare) — последним профилем, если пресет их не берёт.
    /// </summary>
    /// <remarks>
    /// Медиа Telegram (DC203) идут только через мосты. Свои пресеты берут их секцией (Adaptive, Strict) или
    /// Cloudflare по адресу (Stable), а чужой — нет: отчёт 09.12, Default v5, — 252 таймаута моста из 252,
    /// картинки и видео не грузились. Последним — чтобы не перебить секцию пресета, которая мосты уже берёт;
    /// рецепт — общей секции TLS пресета, как у панелей подписок, иначе — секции мостов из Adaptive.
    /// </remarks>
    private static IReadOnlyList<string> TelegramBridgesProfile(ZapretPreset preset)
    {
        if (preset.Sections.Any(s => s.RawArguments.Any(a => a.Contains("tg-bridges", StringComparison.OrdinalIgnoreCase))))
            return [];

        var steps = WarpApiProfile(preset).Where(a => a.StartsWith("--lua-desync=", StringComparison.Ordinal)).ToList();

        if (steps.Count == 0)
            steps = [TelegramBridgesFake, "--lua-desync=multisplit:pos=1,midsld"];

        return
        [
            "--new",
            "--name=Zephyron: мосты прокси Telegram",
            "--filter-tcp=443",
            "--hostlist=lists/zy-tg-bridges.txt",
            OutRange,
            .. steps,
        ];
    }

    private const string TelegramBridgesFake =
        "--lua-desync=fake:blob=fake_default_tls:tls_mod=rnd,dupsid,sni=ya.ru:tcp_ts=-600000:repeats=6";

    /// <summary>Профиль для панелей подписок: имена инлайном, рецепт — первой общей секции TLS на 443.</summary>
    private static IReadOnlyList<string> PanelProfile(ZapretPreset preset, IReadOnlyList<string> hosts)
    {
        var steps = WarpApiProfile(preset).Where(a => a.StartsWith("--lua-desync=", StringComparison.Ordinal)).ToList();

        if (steps.Count == 0)
            return [];

        return
        [
            "--new",
            "--name=Zephyron: панели подписок",
            "--filter-tcp=443",
            $"--hostlist-domains={string.Join(',', hosts)}",
            OutRange,
            .. steps,
        ];
    }

    /// <summary>Свой рецепт на имена видео: в его списке googlevideo.com или youtube.com.</summary>
    private static bool ListsVideo(string? path)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(path) && File.Exists(path)
                && File.ReadLines(path).Any(l => l.Trim() is var name
                    && (name.Equals("googlevideo.com", StringComparison.OrdinalIgnoreCase) || name.Equals("youtube.com", StringComparison.OrdinalIgnoreCase)));
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static bool IsVideoTcp(ZapretSection section) =>
        section.RawArguments.Any(a => a.StartsWith("--hostlist=", StringComparison.Ordinal) && a.Contains("googlevideo", StringComparison.OrdinalIgnoreCase))
        && section.RawArguments.Any(a => a.StartsWith("--filter-tcp=", StringComparison.Ordinal))
        && !section.RawArguments.Any(a => a.StartsWith("--filter-udp=", StringComparison.Ordinal));

    private static readonly string[] NoYouTubeQuic =
    [
        "--new",
        "--name=Zephyron: YouTube без QUIC",
        "--filter-udp=443",
        "--filter-l7=quic",
        "--hostlist=lists/googlevideo.txt",
        "--hostlist=lists/youtube.txt",
        "--out-range=-n8",
        "--payload=all",
        "--lua-desync=drop",
    ];

    /// <summary>
    /// Профиль-щит: имена «не трогать» проходят мимо всего десинка.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Прежде «напрямую» было только <c>--hostlist-exclude</c> в секциях
    /// по именам. Секции по адресам его не видят, и трафик, выпавший из своей
    /// секции, они подбирали. 23.09 так лёг Valorant (VAL 43): Riot поставили
    /// «напрямую», исключение выключило щит <c>pass</c> секции Riot, а платформа
    /// Riot стоит на Cloudflare 104.18.0.0/16 — целиком в <c>ipset-discord</c>,
    /// и её забрала секция «discord.com (IP fallback)» с поддельными пакетами.
    /// </para>
    /// <para>
    /// Теперь то же, что спасало Riot в пресете, — секция <c>pass</c>, — стоит
    /// первой на весь список «не трогать»: пакет с таким именем забирает она,
    /// и дальше по пресету он не идёт вовсе. Исключения в секциях остаются
    /// запасом. Трафик без имени (игровой UDP по голым адресам) щит не узнаёт —
    /// у него нет имени, — но его и прежде вели секции пресета по адресам.
    /// </para>
    /// <para>
    /// Форма та же, что у секции Riot в пресете, под которой Valorant работал:
    /// список имён, <c>--out-range=-d8</c>, <c>pass</c>. Шире только фильтр —
    /// все порты TCP вместо <c>80,443-65535</c> и QUIC. По справке winws2
    /// заданные вместе фильтры TCP и UDP пропускают оба протокола.
    /// </para>
    /// <para>
    /// Дыры (<paramref name="keepList"/>) — <c>--hostlist-exclude</c> того же
    /// профиля: имя из них щит не берёт, и оно идёт дальше, к своему рецепту
    /// или секции пресета (владелец 03.10, см. HostsFile.CollectShieldHoles).
    /// </para>
    /// </remarks>
    private static IReadOnlyList<string> Shield(string excludeList, string? keepList = null)
    {
        var shield = new List<string>
        {
            "--name=Zephyron: не трогать",
            "--filter-tcp=*",
            "--filter-udp=443",
            $"--hostlist={Forward(excludeList)}",
        };

        if (keepList is not null)
            shield.Add($"--hostlist-exclude={Forward(keepList)}");

        shield.Add(OutRange);
        shield.Add("--lua-desync=pass");

        return shield;
    }

    /// <summary>
    /// Есть ли в списке хоть одно имя.
    /// </summary>
    /// <remarks>
    /// Щит ставится только над непустым списком. Как winws2 обходится
    /// с пустым <c>--hostlist</c>, не проверено, и цена ошибки несоразмерна:
    /// прочти он пустой список как «все имена», <c>pass</c> выключил бы
    /// десинк целиком.
    /// </remarks>
    private static bool HasEntries(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return false;

        try
        {
            return File.ReadLines(path).Any(line =>
                line.Trim() is { Length: > 0 } text && !text.StartsWith('#'));
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>Ключи winws2, общие для всех профилей, — от места в строке не зависят.</summary>
    private const string CtrackTimeoutsKey = "--ctrack-timeouts=";

    /// <summary>Сроки таблицы соединений: SYN, установленное, FIN, UDP — в секундах.</summary>
    public const string CtrackTimeouts = CtrackTimeoutsKey + "60:43200:60:300";

    private static readonly string[] GlobalKeys =
        ["--blob", "--lua-init", "--wf-", "--ipcache-", "--ctrack-", "--debug"];

    /// <summary>
    /// Делит голову пресета (всё до первого --new) на глобальные ключи и первый профиль.
    /// </summary>
    /// <remarks>
    /// Во всех пятнадцати пресетах до первого --new стоят и глобальные
    /// ключи, и первая секция (у V9 — git.zapret.moe). Незнакомый ключ
    /// считается ключом профиля и остаётся при нём на своём месте: так
    /// профиль заведомо не развалится, а глобальный ключ глобален где угодно.
    /// </remarks>
    private static (List<string> Globals, List<string> FirstProfile) SplitGlobals(IReadOnlyList<string> head)
    {
        var globals = new List<string>();
        var profile = new List<string>();

        foreach (var argument in head)
        {
            if (GlobalKeys.Any(key => argument.StartsWith(key, StringComparison.OrdinalIgnoreCase)))
                globals.Add(argument);
            else
                profile.Add(argument);
        }

        return (globals, profile);
    }

    /// <summary>
    /// Отбирает ли секция трафик по именам.
    /// </summary>
    /// <remarks>
    /// Только таким есть смысл передавать список исключений: он написан
    /// именами, и сверять его не с чем там, где имя не участвует в отборе.
    /// Секция без хостлиста берёт трафик по адресам, портам либо
    /// классификатору — и это ровно те случаи, где имени в пакете нет.
    /// </remarks>
    public static bool FiltersByName(ZapretSection section) =>
        section.HostListPaths.Count > 0 || section.InlineDomains.Count > 0;

    /// <summary>
    /// Нужна ли секции своя копия списка «не трогать» — или её трафик целиком под щитом.
    /// </summary>
    /// <remarks>
    /// Щит (<see cref="Shield"/>) берёт весь TCP и UDP 443. Секция, чей трафик
    /// в этих пределах, получает имя только после щита, и копия ей не нужна.
    /// Нужна она там, куда щит не дотягивается, — по UDP вне 443, — и всюду,
    /// когда щита нет вовсе: список был пуст при запуске, а «Сайт не
    /// открывается?» дописывает в него имена на ходу, и winws2 перечитывает
    /// файл сам. Тогда только копии в секциях эти имена и увидят.
    /// </remarks>
    internal static bool NeedsOwnExclude(ZapretSection section, bool shielded)
    {
        if (!shielded)
            return true;

        var udp = string.Join(',', section.RawArguments
            .Where(a => a.StartsWith("--filter-udp=", StringComparison.OrdinalIgnoreCase))
            .Select(a => a["--filter-udp=".Length..]));

        return PresetCapture.Ranges(udp).Any(r => r.First != 443 || r.Last != 443);
    }

    /// <summary>
    /// Насколько глубоко в соединение пускать рецепт.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Из встроенной справки winws2: <c>d</c> — номер исходящего пакета
    /// <i>с данными</i>, поэтому <c>-d8</c> означает «первые девять, считая
    /// с нуля». Рукопожатие TLS укладывается в них с запасом, а дальше идёт
    /// уже полезная нагрузка, которую корёжить незачем.
    /// </para>
    /// <para>
    /// Пропуск этого ключа стоил дорого и выглядел загадочно. Без него рецепт
    /// применяется к каждому исходящему пакету соединения подряд. Домен при
    /// этом открывался в браузере и curl, но sing-box получал от Cloudflare
    /// <c>tls: handshake failure</c> — мгновенно, не по таймауту. То есть
    /// имя было открыто, а пользоваться им движок не мог, и по симптомам
    /// это неотличимо от нерабочего рецепта.
    /// </para>
    /// <para>
    /// Почему именно восемь: столько стоит у профилей пресета, чинящих
    /// рукопожатие TLS. Там, где рецепт из нескольких шагов и ему нужно окно
    /// шире, автор ставит <c>-d10</c> — но это его решение для его секций,
    /// а не общее правило.
    /// </para>
    /// </remarks>
    private const string OutRange = "--out-range=-d8";

    /// <summary>
    /// Тот же ключ для проверки рецептов.
    /// </summary>
    /// <remarks>
    /// Открыт наружу затем, чтобы проверка собирала профиль ровно теми же
    /// ключами, что уйдут в работу. Разойдись они — она мерила бы не то,
    /// что потом применится.
    /// </remarks>
    public static string ProbeOutRange => OutRange;

    /// <summary>Где лежит список имён, которые десинку трогать нельзя.</summary>
    public static string DefaultExcludeListPath => Path.Combine("runtime", "desync-exclude.txt");

    /// <summary>Где лежат дыры в щите: имена внутри его зон, которым оставлен десинк.</summary>
    public static string DefaultKeepListPath => Path.Combine("runtime", "desync-keep.txt");

    /// <summary>Каталог для списков своих профилей.</summary>
    public static string OwnListsDirectory => Path.Combine("runtime", "desync");

    /// <summary>
    /// Раскладывает имена по рецептам и пишет их списки на диск.
    /// </summary>
    /// <remarks>
    /// Файл на рецепт, а не на имя: у winws2 профиль принимает один список,
    /// и десять имён с одним рецептом должны попасть в один профиль, иначе
    /// их стало бы десять — с десятикратным разбором каждого пакета.
    /// </remarks>
    /// <param name="byRecipe">Рецепт (имя и шаги) → имена, которые им чинить.</param>
    public static IReadOnlyList<OwnDesyncProfile> WriteOwnLists(
        IReadOnlyList<(
            string Name,
            IReadOnlyList<string> Steps,
            IReadOnlyList<string> Domains,
            string? Ports)> byRecipe,
        string? directory = null)
    {
        var root = directory ?? OwnListsDirectory;
        var profiles = new List<OwnDesyncProfile>();

        try
        {
            Directory.CreateDirectory(root);

            // Прежние списки убираем: рецепт могли переименовать или снять,
            // и осиротевший файл остался бы лежать. Сам по себе он безвреден —
            // на него никто не сошлётся, — но разбираться в каталоге, где
            // половина файлов ничья, придётся уже человеку.
            foreach (var stale in Directory.EnumerateFiles(root, "*.txt"))
                File.Delete(stale);

            foreach (var (name, steps, domains, ports) in byRecipe)
            {
                if (steps.Count == 0 || domains.Count == 0)
                    continue;

                var path = Path.Combine(root, Sanitize(name) + ".txt");

                WriteAtomic(path, string.Join(Environment.NewLine, domains) + Environment.NewLine);

                profiles.Add(new OwnDesyncProfile
                {
                    Name = name,
                    Steps = steps,
                    HostListPath = Path.GetFullPath(path),
                    Ports = ports,
                });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Не записалось — работаем без своих профилей: пресет остаётся
            // как был. Хуже, чем задумано, но не хуже, чем до этой возможности.
        }

        return profiles;
    }

    /// <summary>
    /// Путь в том виде, в каком его не испортит разбор аргументов winws2.
    /// </summary>
    /// <remarks>
    /// Он разбирает аргументы по правилам Cygwin, где обратный слэш — знак
    /// экранирования; родная сборка с 07.10 повторяет их дословно. Путь
    /// доезжал до движка без разделителей вовсе: <c>C:UsersrogfaProjects…</c>.
    /// Прямые слэши понимают обе стороны.
    /// </remarks>
    public static string Forward(string path) => path.Replace('\\', '/');

    /// <summary>
    /// Создаёт папку над <c>--writable</c> пресета, считая от корня Zapret.
    /// </summary>
    /// <remarks>
    /// <c>--writable=user/winws2</c> — папка, куда lua пишет своё состояние
    /// (пресет Zapret GUI «white sni (circular)» держит там, какой рецепт
    /// у какого сайта сработал). Саму папку winws2 создаёт, а путь до неё
    /// разбирает <c>realpath_any</c>: когда её ещё нет, родитель обязан быть.
    /// В установке Zapret GUI <c>user</c> есть — там его настройки, — а в нашей
    /// поставке нет, и winws2 падал на старте: «bad file 'user/winws2'», код 1
    /// (08.10, сборка 1 версии 0.14.4).
    /// </remarks>
    /// <param name="arguments">Готовая строка запуска.</param>
    /// <param name="zapretRoot">Рабочий каталог winws2 — от него считается путь.</param>
    public static void PrepareWritable(IEnumerable<string> arguments, string zapretRoot)
    {
        const string key = "--writable=";

        foreach (var argument in arguments)
        {
            if (!argument.StartsWith(key, StringComparison.Ordinal))
                continue;

            var dir = argument[key.Length..].Trim().Trim('"');

            if (dir.Length == 0)
                continue;

            try
            {
                var rootFull = Path.GetFullPath(zapretRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                var parent = Path.GetDirectoryName(Path.GetFullPath(Path.Combine(zapretRoot, dir)));

                // Не создаём папок вне корня Zapret, что бы ни стояло в пресете.
                if (!string.IsNullOrEmpty(parent) && (parent + Path.DirectorySeparatorChar).StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                    Directory.CreateDirectory(parent);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // Не вышло — winws2 скажет сам («bad file»), и это будет видно в журнале.
            }
        }
    }

    /// <summary>
    /// Имя рецепта в имя файла — строго латиницей и цифрами.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Осторожность не про файловую систему: Windows приняла бы и кириллицу,
    /// и скобки. Их не принимает winws2: путь проходит через разбор аргументов
    /// по правилам Cygwin (у родной сборки с 07.10 — тех же), где обратный
    /// слэш — знак экранирования.
    /// На имени «googlevideo.com-(CDN-сервера).txt» разбор срабатывал, и до
    /// движка доезжало <c>C:UsersrogfaProjects…</c> — без единого разделителя.
    /// В журнале это выглядело как «cannot access hostlist file», а снаружи —
    /// как неработающий рецепт: профиль есть, список к нему не прицеплен,
    /// имя не совпадает ни с чем.
    /// </para>
    /// <para>
    /// Хвост из восьми знаков — чтобы «Голосовые звонки» и «Голосовые чаты»,
    /// от которых после отсева кириллицы не остаётся ничего, не превратились
    /// в один и тот же файл. Считается от полного имени, поэтому у одного
    /// рецепта он всегда один и тот же.
    /// </para>
    /// </remarks>
    public static string Sanitize(string name)
    {
        var safe = new StringBuilder();

        foreach (char c in name.Trim())
        {
            if (char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')
                safe.Append(c);
            else if (safe.Length > 0 && safe[^1] != '-')
                safe.Append('-');
        }

        var head = safe.ToString().Trim('-', '.');

        // Устойчивый хвост: у одного имени всегда один, у разных — разные.
        uint hash = 2166136261;

        foreach (char c in name)
            hash = (hash ^ c) * 16777619;

        return (head.Length == 0 ? "recipe" : head) + "-" + hash.ToString("x8");
    }

    /// <summary>
    /// Пишет список исключений; <c>null</c> — исключать нечего.
    /// </summary>
    /// <remarks>
    /// Пустой файл не оставляется: winws2 принял бы его молча, а пустой ключ
    /// в командной строке потом читался бы как «исключения настроены» — тогда
    /// как их нет. Отсутствие файла честнее.
    /// </remarks>
    public static string? WriteExcludeList(IReadOnlyList<string> names, string? path = null) =>
        WriteList(names, path ?? DefaultExcludeListPath);

    /// <summary>Пишет дыры в щите; <c>null</c> — дыр нет, и файла тоже.</summary>
    public static string? WriteKeepList(IReadOnlyList<string> names, string? path = null) =>
        WriteList(names, path ?? DefaultKeepListPath);

    // winws2 перечитывает списки по времени изменения: через временный файл рядом,
    // чтобы он не поймал наполовину записанный.
    private static void WriteAtomic(string path, string text)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch (Exception) { }
            throw;
        }
    }

    private static string? WriteList(IReadOnlyList<string> names, string path)
    {
        var target = Path.GetFullPath(path);

        try
        {
            if (names.Count == 0)
            {
                if (File.Exists(target))
                    File.Delete(target);

                return null;
            }

            var directory = Path.GetDirectoryName(target);

            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            WriteAtomic(target, string.Concat(names.Select(n => n + Environment.NewLine)));
            return target;
        }
        catch (Exception)
        {
            // Не записалось — запускаемся без исключений: десинк без них
            // работает как прежде, а отказ от запуска стоил бы дороже.
            return null;
        }
    }

    /// <summary>
    /// Проверяет, что все файлы, на которые ссылается пресет, существуют.
    /// </summary>
    /// <returns>Пути, которых не хватает; пустой список — всё на месте.</returns>
    /// <remarks>
    /// Отсутствующий список winws2 переживает молча, просто не сопоставив
    /// ничего в этой секции. Такую поломку лучше увидеть до запуска.
    /// </remarks>
    public static IReadOnlyList<string> FindMissingFiles(ZapretPreset preset, string zapretRoot)
    {
        var missing = new List<string>();

        foreach (var section in preset.Sections)
        {
            foreach (var relative in section.HostListPaths.Concat(section.IpSetPaths))
            {
                var path = Path.Combine(zapretRoot, relative.Replace('/', Path.DirectorySeparatorChar));

                if (!File.Exists(path))
                    missing.Add(relative);
            }
        }

        return missing;
    }
}
