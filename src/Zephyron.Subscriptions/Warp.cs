using Zephyron.Core;

namespace Zephyron.Subscriptions;

/// <summary>
/// Бесплатный выход Cloudflare WARP.
/// </summary>
/// <remarks>
/// <para>
/// С 2.1 выход WARP — SOCKS на движок aether: туннель отправляет ему
/// WARP-трафик на петле, а сам движок ходит в Cloudflare MASQUE или
/// WireGuard (<see cref="Ways"/> — профиль запуска, сменяет их сторож
/// запиской надзору, не трогая туннель). Тег выхода прежний, и всё, что
/// сверяется по нему, работает как прежде.
/// </para>
/// <para>
/// Свой файл WARP (WireGuard/AmneziaWG, <c>config/warp.conf</c>) с 2.1 тоже
/// живёт движком: поля файла конвертируются в его запись (AetherIdentity)
/// и профиль запуска — WireGuard со своим узлом. Рукописная история — почему
/// WireGuard не работал в sing-box — сохранена ниже: поле <c>reserved</c>
/// движок 1.14 убрал, и файл без клиентского идентификатора проходит
/// рукопожатие, но не пропускает данные. У aether идентификатор есть
/// (<c>client_id</c>), и файл с ним поднимается; без него загрузка честно
/// отказывается, а не работает вечно «не отвечает».
/// </para>
/// <para>
/// Второй выход, по WireGuard, в sing-box здесь был и убран. Он не мог
/// работать в принципе: Cloudflare кладёт идентификатор записи в поле
/// <c>reserved</c> каждого пакета, а sing-box 1.14 убрал это поле из
/// настройки пира вовсе — в структуре остались адрес, порт, ключи,
/// allowed_ips и keepalive. Проверено на живой сети: рукопожатие проходит,
/// данные не возвращаются ни на 2408, ни на 500, 4500, 1701, 908. В списке
/// он держался вечным «не отвечает», а закреплённый по ошибке — обрывал
/// сеть целиком.
/// </para>
/// </remarks>
public static class Warp
{
    /// <summary>Имя выхода в списке серверов.</summary>
    public const string MasqueTag = "Cloudflare WARP";

    /// <summary>
    /// Домен, у которого движок заводит себе учётную запись.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Туда и только туда упирается весь WARP: пока регистрация не прошла,
    /// выход отвечает «tunnel not initialized» на каждое соединение. Запрос
    /// движок делает сам — <c>POST https://api.cloudflareclient.com/v0a4471/reg</c>, —
    /// и направить его нечем: из всех настроек выход MASQUE принимает только
    /// <c>detour</c> и <c>tls.server_name</c>. Проверено перебором схемы 19.09.2026:
    /// <c>server</c>, <c>server_port</c>, <c>license</c>, <c>fake_packets</c> и <c>tls.utls</c>
    /// движок объявляет незнакомыми полями и отказывается читать конфиг.
    /// </para>
    /// <para>
    /// <b>Десинк этому домену нужен, а не вреден</b> — и это замер, отменяющий
    /// прежнюю догадку. Вечером 19.09 проверены оба положения, с перезапуском
    /// движков между ними:
    /// </para>
    /// <list type="table">
    /// <item><term>секция #6 пресета применяется</term>
    /// <description>рукопожатие проходит, тело ответа не доходит:
    /// «context deadline exceeded … while reading body»</description></item>
    /// <item><term>домен внесён в исключения</term>
    /// <description>рукопожатия нет вовсе: «net/http: TLS handshake
    /// timeout»</description></item>
    /// </list>
    /// <para>
    /// То есть <c>multidisorder</c> из секции «Cloudflare WARP API» проводит
    /// рукопожатие сквозь фильтр, но дальше поток гибнет. Наше же приветствие
    /// — от Windows — проходит домен насквозь в ту же минуту: проба даёт
    /// TCP ок, TLS 1.3, тело получено; <c>GET /</c> отвечает 404 за 43 мс,
    /// <c>POST</c> на сам <c>/reg</c> — 400 за 196 мс.
    /// </para>
    /// <para>
    /// Значит дело в приветствии Go, а позиции разреза в рецепте считаются
    /// от содержимого приветствия — <c>host+2</c>, <c>sld+2</c>, <c>sniext+1</c>. То же
    /// наблюдалось в 0.5.4 на <c>hostfakesplit</c>: открывал домен для schannel
    /// и получал отказ у Go внутри sing-box. Лечится не исключением,
    /// а рецептом, выверенным на приветствии Go.
    /// </para>
    /// </remarks>
    public const string RegistrationHost = "api.cloudflareclient.com";

    /// <summary>
    /// Выходы туннеля: встроенный WARP — SOCKS на движок aether, единый для всех
    /// способов и источников. Своего файла среди них нет: он меняет не выход,
    /// а запись движка (профиль WireGuard, AetherIdentity), и карточка WARP
    /// показывает источник рядом.
    /// </summary>
    /// <remarks>
    /// Подмешиваются, а не образуют свою подписку. Своей быть не может:
    /// конфиг движка собирается по одной ссылке, и WARP отдельной строкой
    /// в списке подписок занимал её место — выбор его выхода отключал рабочий
    /// VPN целиком.
    /// </remarks>
    public static IReadOnlyList<ProxyServer> Exits() => [MasqueServer()];

    /// <summary>Свой файл WARP (WireGuard/AmneziaWG), загруженный в карточке WARP.</summary>
    /// <remarks>
    /// <para>
    /// Это источник WARP, а не ключ VPN: с 2.1 поля файла конвертируются
    /// в запись движка aether (<see cref="SaveFile"/>, AetherIdentity), и движок
    /// работает с ней как со своей — профилем WireGuard со своим узлом.
    /// Выход туннеля от этого не меняется: он и со своим файлом — тот же SOCKS
    /// на движок с именем <see cref="MasqueTag"/>, и всё, что сверяет выход
    /// с WARP, продолжает работать. Без файла — встроенный.
    /// </para>
    /// <para>
    /// Сервер из файла (<see cref="FileServer"/>) нужен карточке — показать
    /// источник и узел движку (<c>--wg-peer</c>, AetherService); в конфиг туннеля
    /// он со 2.1 не попадает.
    /// </para>
    /// </remarks>
    public static string FilePath => Path.Combine("config", "warp.conf");

    /// <summary>Имя файла, как его выбрал человек; рядом с самим файлом.</summary>
    public static string FileNamePath => Path.Combine("config", "warp.name");

    /// <summary>Сервер из своего файла WARP; <c>null</c> — файла нет или он не читается.</summary>
    public static ProxyServer? FileServer(string? path = null)
    {
        try
        {
            path ??= FilePath;

            if (!File.Exists(path))
                return null;

            return Parse(File.ReadAllText(path), out var server, out _) ? server : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Разбирает файл WARP; принимает только WireGuard или AmneziaWG.</summary>
    public static bool Parse(string text, out ProxyServer? server, out string? error)
    {
        server = null;
        var found = KeyImport.FromText(text, MasqueTag);

        if (found.Keys.Count == 0)
        {
            error = found.Problem ?? "в файле нет настроек WireGuard";
            return false;
        }

        if (!ProxyUriParser.TryParse(found.Keys[0], out var parsed, out error) || parsed is null)
            return false;

        if (parsed.Protocol is not (ProxyProtocol.Wireguard))
        {
            error = "это не файл WARP: нужен WireGuard или AmneziaWG (.conf)";
            return false;
        }

        server = parsed with { Tag = MasqueTag };
        return true;
    }

    /// <summary>Сохраняет свой файл WARP; бросает, если он не читается.</summary>
    /// <remarks>
    /// <para>
    /// Файл проверяется дважды. <see cref="Parse"/> смотрит, что это WireGuard
    /// с ключами и адресом; <see cref="AetherIdentity.TryFromWarpConf"/> — что есть
    /// клиентский идентификатор Cloudflare (<c>Reserved</c>/<c>ClientID</c>): без него
    /// рукопожатие проходит, данные — нет (то же поле <c>reserved</c>, из-за которого
    /// WireGuard не работал в sing-box), и отказ здесь честнее вечного
    /// «не отвечает» в карточке.
    /// </para>
    /// <para>
    /// Конвертация пишется рядом с движком — <c>runtime\aether\aether.toml</c>,
    /// атомарно, как и сам файл: движок поднимет запись своим профилем
    /// WireGuard (<c>--warp --wg-peer</c>, AetherService) при первом запуске после загрузки.
    /// </para>
    /// </remarks>
    public static void SaveFile(string sourcePath)
    {
        var text = File.ReadAllText(sourcePath);

        if (!Parse(text, out _, out var error))
            throw new InvalidDataException(error ?? "файл не читается");

        if (!AetherIdentity.TryFromWarpConf(text, out var identity, out var problem))
            throw new InvalidDataException(problem ?? error ?? "файл не читается");

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(FilePath))!);
        WriteAtomic(FilePath, text);
        WriteAtomic(FileNamePath, Path.GetFileName(sourcePath));

        // Запись чужого WARP — в рабочий каталог движка: обрыв записи не
        // оставит полфайла вместо рабочей записи (WriteAtomic).
        Directory.CreateDirectory(AetherIdentity.DefaultDir);
        WriteAtomic(AetherIdentity.DefaultWarpPath, identity!);
    }

    // Подмена файла целиком: оборванная запись не оставит обрубок вместо рабочего файла.
    private static void WriteAtomic(string path, string text)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            Zephyron.Core.AtomicFile.WriteDurable(temp, new System.Text.UTF8Encoding(false).GetBytes(text));
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch (Exception) { }
            throw;
        }
    }

    /// <summary>Убирает свой файл: WARP снова встроенный.</summary>
    /// <remarks>
    /// Вместе с файлом уходит и сконвертированная из него запись движка:
    /// чужая запись без файла — нелепость, движок завёл бы её заново лишь
    /// при нужде, а остался бы работать именно с ней. Свою движок заведёт сам.
    /// </remarks>
    public static void RemoveFile()
    {
        File.Delete(FilePath);
        File.Delete(FileNamePath);
        File.Delete(AetherIdentity.DefaultWarpPath);
    }

    /// <summary>Имя своего файла WARP; <c>null</c> — используется встроенный.</summary>
    public static string? FileName()
    {
        try
        {
            return FileServer() is null ? null : File.Exists(FileNamePath) ? File.ReadAllText(FileNamePath).Trim() : "warp.conf";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Выходы туннеля: только WARP, когда он включён, иначе только подписки.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Одно из двух, а не вместе (владелец, 01.10). До того WARP подмешивался
    /// к серверам подписок запасным: в автоподбор входил, когда живых серверов
    /// подписки не оставалось. Со стороны это читалось плохо — включённый WARP
    /// почти никогда не работал, а выбранный руками соседствовал с подписками,
    /// и надзор при заминке уводил с него на автоподбор подписок.
    /// </para>
    /// <para>
    /// Теперь выключатель WARP — это выбор пути: включён — туннель идёт только
    /// через WARP, подписки на паузе и не запрашиваются; выключен — только
    /// подписки. Сам с одного на другое туннель не переходит: при мёртвом
    /// выходе работает обход, как и прежде.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<ProxyServer> TunnelExits(AppSettings settings, IReadOnlyList<ProxyServer> subscriptions) =>
        settings.WarpEnabled ? Exits() : UsesFallback(settings) ? [.. subscriptions, .. Exits()] : subscriptions;

    /// <summary>
    /// WARP как запасной выход на пути VPN: есть подписка или ключи, путь не WARP, запасной не выключен.
    /// </summary>
    public static bool UsesFallback(AppSettings settings) =>
        !settings.WarpEnabled && settings.WarpFallback && settings.HasSubscriptionExit;

    /// <summary>Подходит ли сервер подписки на роль посредника для MASQUE.</summary>
    public static bool CanCarryWarp(ProxyServer server) =>
        server.IsUsableOutbound && !server.IsEndpoint && !server.IsSelfRegistering;

    /// <summary>
    /// Через какой сервер подписки выход MASQUE дойдёт до Cloudflare; <c>null</c> — напрямую.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Прямое соединение с Cloudflare у части сетей обрывается ещё на рукопожатии,
    /// и движок не может завести себе учётную запись («TLS handshake timeout»).
    /// Через сервер подписки она заводится и ложится в кэш движка.
    /// </para>
    /// <para>
    /// Порядок: сервер, выбранный страной выхода (<see cref="AppSettings.WarpCountryTag"/>),
    /// затем закреплённый на вкладке, затем самый быстрый из не отмеченных мёртвыми,
    /// затем первый годный. Подписки нет — <c>null</c>, и всё остаётся как было.
    /// </para>
    /// </remarks>
    public static ProxyServer? Detour(
        AppSettings settings,
        IReadOnlyList<ProxyServer> subscriptions,
        IReadOnlySet<string> dead,
        IReadOnlyDictionary<string, double> latencies)
    {
        var fit = subscriptions.Where(CanCarryWarp).ToList();

        ProxyServer? Named(string? tag) => string.IsNullOrWhiteSpace(tag)
            ? null
            : fit.FirstOrDefault(s => s.Tag.Equals(tag, StringComparison.OrdinalIgnoreCase));

        return Named(settings.WarpCountryTag)
            ?? Named(settings.PreferredServer)
            ?? fit.Where(s => !dead.Contains(s.Tag))
                .OrderBy(s => latencies.TryGetValue(s.Tag, out var ms) ? ms : double.MaxValue)
                .FirstOrDefault()
            ?? fit.FirstOrDefault();
    }

    /// <summary>
    /// Идёт ли через посредника весь туннель WARP: страна выбрана, и посредник — именно её сервер.
    /// </summary>
    public static bool ExitsThrough(AppSettings settings, ProxyServer? detour) =>
        detour is not null && !string.IsNullOrWhiteSpace(settings.WarpCountryTag)
        && detour.Tag.Equals(settings.WarpCountryTag, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Выход, который ставить в селектор первым: WARP, когда включён он, иначе выбранный сервер подписки.
    /// </summary>
    /// <remarks>
    /// Выбранный сервер подписки в настройках сохраняется и при включённом WARP:
    /// выключили WARP — туннель возвращается туда, где был.
    /// </remarks>
    public static string? PreferredExit(AppSettings settings) =>
        settings.WarpEnabled ? MasqueTag : settings.PreferredServer;

    /// <summary>
    /// Выход MASQUE способом подключения, выбранным сторожем WARP (<see cref="ReadWay"/>).
    /// </summary>
    /// <remarks>
    /// Адрес и порт больше не зависят от способа: выход WARP в конфиге один и
    /// тот же SOCKS-выход на движок aether, а способ — это профиль запуска
    /// самого движка (<see cref="Warp.Ways"/>), который читает
    /// <c>AetherService.BuildStartInfo</c>.
    /// </remarks>
    public static ProxyServer MasqueServer()
    {
        return new()
        {
            Protocol = ProxyProtocol.Masque,
            Tag = MasqueTag,
            Host = "127.0.0.1",
            Port = 21841,
            Credential = string.Empty,
            Security = "tls",
        };
    }

    /// <summary>Профиль запуска движка aether: протокол и транспорт.</summary>
    /// <remarks>
    /// Первая тройка — прежняя лестница способов (её индексы лежат в
    /// <c>runtime\warp-way.txt</c> у существующих установок). Дальше — остальные
    /// транспорты движка по эталону Se7en-Pro: gool поверх MASQUE (H2 и H3),
    /// классический WARP-in-WARP и MASQUE-in-MASQUE (H2 и H3).
    /// </remarks>
    public enum AetherProfile
    {
        /// <summary>MASQUE поверх HTTP/2 — обычный TLS на TCP, как у большинства провайдеров.</summary>
        MasqueH2,

        /// <summary>MASQUE поверх HTTP/3 (QUIC): у кого-то его, наоборот, не режут.</summary>
        MasqueH3,

        /// <summary>WireGuard: движок кладёт клиентский идентификатор в каждый пакет сам.</summary>
        WireGuard,

        /// <summary>Gool: WireGuard внутри MASQUE поверх HTTP/2, выход через NAT64.</summary>
        GoolH2,

        /// <summary>Gool: WireGuard внутри MASQUE поверх HTTP/3.</summary>
        GoolH3,

        /// <summary>Классический WARP-in-WARP: WireGuard внутри WireGuard.</summary>
        GoolClassic,

        /// <summary>MASQUE-in-MASQUE поверх HTTP/2.</summary>
        MimH2,

        /// <summary>MASQUE-in-MASQUE поверх HTTP/3.</summary>
        MimH3,
    }

    /// <summary>
    /// Способы подключения встроенного WARP — по очереди, какой провайдер пропускает.
    /// </summary>
    /// <remarks>
    /// <para>
    /// До 13.12 был один способ — HTTP/2 на узел по умолчанию, и когда провайдер
    /// его резал, ложилось всё, что шло через WARP. Способами стали перебор
    /// адресов и QUIC, а с переводом WARP на движок aether (2.1) способом стал
    /// профиль движка: транспорт MASQUE и WireGuard. Порядок прежний: после
    /// трёх промахов сторож берёт следующий, не больше круга за полчаса.
    /// </para>
    /// <para>
    /// HTTP/2 остался первым: по замеру 23.09 у владельца QUIC до узла не
    /// доходил вовсе, а HTTP/2 давал warp=on за 173–204 мс; WireGuard у
    /// sing-box не работал в принципе — поле <c>reserved</c> движок 1.14 убрал,
    /// и у aether он вернулся своим <c>client_id</c>.
    /// </para>
    /// <para>
    /// Первая тройка нарочно оставлена на своих местах: у кого в
    /// <c>runtime\warp-way.txt</c> записано «2», тот и остаётся на WireGuard.
    /// Остальные транспорты aether (gool, классический WARP-in-WARP,
    /// MASQUE-in-MASQUE) идут следом в лестнице сторожа.
    /// </para>
    /// </remarks>
    public static readonly IReadOnlyList<AetherProfile> Ways =
    [
        AetherProfile.MasqueH2,
        AetherProfile.MasqueH3,
        AetherProfile.WireGuard,
        AetherProfile.GoolH2,
        AetherProfile.GoolH3,
        AetherProfile.GoolClassic,
        AetherProfile.MimH2,
        AetherProfile.MimH3,
    ];

    /// <summary>Профиль способа словами для журнала.</summary>
    public static string DescribeWay(int way) => Ways[Math.Clamp(way, 0, Ways.Count - 1)] switch
    {
        AetherProfile.MasqueH3 => "MASQUE, HTTP/3 (QUIC)",
        AetherProfile.WireGuard => "WireGuard",
        AetherProfile.GoolH2 => "Gool, MASQUE HTTP/2 + WireGuard",
        AetherProfile.GoolH3 => "Gool, MASQUE HTTP/3 + WireGuard",
        AetherProfile.GoolClassic => "Gool Classic (WARP-in-WARP)",
        AetherProfile.MimH2 => "MASQUE-in-MASQUE, HTTP/2",
        AetherProfile.MimH3 => "MASQUE-in-MASQUE, HTTP/3",
        _ => "MASQUE, HTTP/2",
    };

    /// <summary>Что передать движку в <c>--register</c> для профиля: одну запись или
    /// пару, которую движок заводит одной командой.
    /// </summary>
    public static string RegisterTarget(AetherProfile profile) => profile switch
    {
        AetherProfile.WireGuard => "wg",
        AetherProfile.GoolH2 or AetherProfile.GoolH3 => "gool",
        AetherProfile.GoolClassic => "gool-classic",
        AetherProfile.MimH2 or AetherProfile.MimH3 => "mim",
        _ => "masque",
    };

    /// <summary>Обычный WARP: без добавочного носителя.</summary>
    public const string CarrierDirect = "direct";

    /// <summary>Экспериментальные режимы-носители.</summary>
    public const string CarrierTor = "tor";
    public const string CarrierPsiphon = "psiphon";
    public const string CarrierTorReverse = "tor-reverse";
    public const string CarrierPsiphonReverse = "psiphon-reverse";

    /// <summary>Режим-носитель из настроек; незнакомое слово — обычный WARP.</summary>
    public static string NormalizeCarrier(string? mode) => (mode ?? "").Trim().ToLowerInvariant() switch
    {
        CarrierTor => CarrierTor,
        CarrierPsiphon => CarrierPsiphon,
        CarrierTorReverse => CarrierTorReverse,
        CarrierPsiphonReverse => CarrierPsiphonReverse,
        _ => CarrierDirect,
    };

    /// <summary>WARP поднимается через носитель (Tor/Psiphon снаружи).</summary>
    public static bool IsReverseCarrier(string? mode) =>
        NormalizeCarrier(mode) is CarrierTorReverse or CarrierPsiphonReverse;

    /// <summary>Носитель поднимается через WARP (второй SOCKS-выход на той же петле).</summary>
    public static bool IsChainCarrier(string? mode) =>
        NormalizeCarrier(mode) is CarrierTor or CarrierPsiphon;

    /// <summary>Какой носитель у режима; <c>null</c> — обычный WARP.</summary>
    public static string? CarrierKind(string? mode) => NormalizeCarrier(mode) switch
    {
        CarrierTor or CarrierTorReverse => "tor",
        CarrierPsiphon or CarrierPsiphonReverse => "psiphon",
        _ => null,
    };

    /// <summary>Совместим ли транспорт с reverse-режимом: Tor/Psiphon несут только TCP,
    /// поэтому WARP идёт по HTTP/2; WireGuard и классический WARP-in-WARP отказываются.
    /// </summary>
    public static bool CarrierCompatible(AetherProfile profile, string? mode) =>
        !IsReverseCarrier(mode) || profile is not (AetherProfile.WireGuard or AetherProfile.GoolClassic);

    /// <summary>Индексы способов, совместимых с нынешним режимом-носителем.</summary>
    public static IReadOnlyList<int> WaysFor(string? mode) =>
        Enumerable.Range(0, Ways.Count).Where(i => CarrierCompatible(Ways[i], mode)).ToList();

    /// <summary>Следующий совместимый способ по кругу: для сторожа WARP.</summary>
    public static int NextWay(int way, string? mode)
    {
        var allowed = WaysFor(mode);

        foreach (var index in allowed)
        {
            if (index > way)
                return index;
        }

        return allowed[0];
    }

    /// <summary>Страны, где gool ищет NAT64 (--nat64): код и подпись.</summary>
    public static IReadOnlyList<(string Code, string Name)> GoolCountries { get; } =
    [
        ("NL", "Нидерланды"), ("GB", "Великобритания"), ("FI", "Финляндия"), ("US", "США"),
    ];

    /// <summary>Регионы помощника HTTP/3 (--handshake-via): код и подпись.</summary>
    public static IReadOnlyList<(string Code, string Name)> HandshakeRegion { get; } =
    [
        ("DE", "Германия"), ("NL", "Нидерланды"), ("GB", "Великобритания"), ("FR", "Франция"),
        ("SE", "Швеция"), ("FI", "Финляндия"), ("US", "США"), ("CH", "Швейцария"),
        ("AT", "Австрия"), ("PL", "Польша"), ("EE", "Эстония"), ("LV", "Латвия"),
        ("LT", "Литва"), ("TR", "Турция"),
    ];

    /// <summary>Активный способ: свой файл WARP всегда ходит профилем WireGuard.</summary>
    public static int ActiveWay() => FileServer() is null ? ReadWay() : WireGuardWay;

    /// <summary>Номер профиля WireGuard в <see cref="Ways"/>: свой файл WARP ходит только им.</summary>
    /// <remarks>
    /// Способ из <c>warp-way.txt</c> свой файл не выбирает: сторож его не меняет
    /// (файл WireGuard способов не имеет), а узел и запись — из самого файла.
    /// </remarks>
    public static int WireGuardWay { get; } = Ways.ToList().IndexOf(AetherProfile.WireGuard);

    public static string WayPath => Path.Combine("runtime", "warp-way.txt");

    /// <summary>Номер способа; нет файла или мусор — первый.</summary>
    public static int ReadWay(string? path = null)
    {
        try
        {
            return int.TryParse(File.ReadAllText(path ?? WayPath).Trim(), out var way) && way >= 0 && way < Ways.Count ? way : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    public static void WriteWay(int way, string? path = null)
    {
        path ??= WayPath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        AtomicFile.WriteAllText(path, way.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}
