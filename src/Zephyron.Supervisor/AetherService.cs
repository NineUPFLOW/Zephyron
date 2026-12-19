using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Zephyron.Core;
using Zephyron.Proxy;
using Zephyron.Subscriptions;

namespace Zephyron.Supervisor;

/// <summary>
/// Движок бесплатного WARP — aether: MASQUE, WireGuard и их связки.
/// </summary>
/// <remarks>
/// <para>
/// С 2.1 встроенный WARP — не клиент Cloudflare внутри sing-box extended, а
/// отдельный процесс под этим надзором. Программа общается с ним одним
/// способом: SOCKS5 на петле, порт из проводки (<see cref="AetherWiring"/>).
/// Туннель sing-box выходит на этот порт своим WARP-выходом, и всё, что
/// сверяется по тегу «Cloudflare WARP», работает как прежде.
/// </para>
/// <para>
/// Запись Cloudflare движок заводит и хранит сам (TOML в рабочем каталоге).
/// При закрытом операторе прямая регистрация не проходит — тогда перед
/// стартом она выполняется через вход <c>warp-detour</c> конфига туннеля,
/// то есть через сервер подписки; для этого служба и поднимается после
/// sing-box. Способ подключения (<see cref="Warp.Ways"/>) — профиль запуска,
/// и смена его сторожем WARP означает перезапуск одной этой службы, а не
/// всех движков разом (<see cref="AetherRestartNote"/>).
/// </para>
/// <para>
/// Готовность — порт: слушающий SOCKS появляется раньше туннеля, а про
/// мёртвый WARP честно говорит сторож выхода sing-box. Скан краёв занимает
/// десятки секунд, и «здоров примерно через полминуты» — то же поведение,
/// что у WARP было всегда (TunnelReadiness).
/// </para>
/// </remarks>
public sealed class AetherService : SupervisedService
{
    private readonly string _executablePath;
    private readonly string _workDir;

    private AetherWiring _wiring = AetherWiring.Default;

    /// <summary>Штамп записки перезапуска: чужие и старые записки не в счёт.</summary>
    private DateTime _noteStamp = AetherRestartNote.Stamp();

    /// <summary>Движок подтвердил данные — «tunnel established» в его выводе.</summary>
    private volatile bool _tunnelUp;

    public AetherService(string executablePath, string workDir)
    {
        _executablePath = Path.GetFullPath(executablePath);
        _workDir = Path.GetFullPath(workDir);
    }

    public override string Name => "aether";

    public override IReadOnlyList<string> EngineProcessNames =>
        ["aether.exe", "psiphon-tunnel-core.exe", "lyrebird.exe", "tor.exe"];

    public override string? ValidatePrerequisites()
    {
        if (!File.Exists(_executablePath))
            return $"aether не найден: {_executablePath}. Бесплатный WARP недоступен";

        // Строгий режим носителя: лучше не поднять WARP с честной причиной,
        // чем молча откатиться на прямой выход, когда человек просил Tor/Psiphon.
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        return CarrierGate(ActiveProfile(), settings, _executablePath);
    }

    protected override async Task BeforeStartAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_workDir);

        // Проводка — на каждый старт: окно пишет её при сборке конфига, и перезапуск
        // службы подхватывает свежий способ без пересборки.
        _wiring = AetherWiring.Load();

        // Свой файл WARP: запись уже есть — она сконвертирована из файла
        // (Warp.SaveFile, AetherIdentity), и регистрировать движку нечего.
        if (Warp.FileServer() is not null)
            return;

        var settings = AppSettings.Load(AppSettings.DefaultPath);
        var profile = ActiveProfile();
        var carrier = Warp.NormalizeCarrier(settings.AetherCarrierMode);

        if (AetherIdentity.HasValidFor(_workDir, profile))
            return;

        // Обратный режим сам поднимает WARP через носитель: его регистрация
        // идёт через тот же носитель (при любом протоколе) и посредника
        // подписки не требует.
        if (Warp.IsReverseCarrier(carrier))
        {
            await RegisterThroughDetourAsync(profile, _wiring.DetourPort, settings, cancellationToken);
            return;
        }

        // Строгий режим носителя проверяется ещё до регистрации — отказ с той же причиной.
        if (CarrierGate(profile, settings, _executablePath) is { } gate)
        {
            Note(gate);
            return;
        }

        if (_wiring.DetourPort is not { } detour || _wiring.ExitThroughDetour)
            return;

        // Записи для выбранного транспорта нет, а прямой путь к Cloudflare у
        // части провайдеров закрыт. Весь выход через посредника не выбран —
        // значит, регистрируем нужную запись (или пару записей gool/MM) через
        // него одной командой, а движок дальше звонит сам (при выбранной стране
        // --upstream стоит у запуска, и регистрация пройдёт через него без нас).
        await RegisterThroughDetourAsync(profile, detour, settings, cancellationToken);
    }

    /// <summary>Профиль запуска: способ из warp-way.txt, у своего файла WARP — WireGuard.</summary>
    private static Warp.AetherProfile ActiveProfile()
    {
        if (Warp.FileServer() is not null)
            return Warp.Ways[Warp.WireGuardWay];

        return Warp.Ways[Math.Clamp(Warp.ReadWay(), 0, Warp.Ways.Count - 1)];
    }

    /// <summary>
    /// Аргументы регистрации записи WARP: через посредника подписки
    /// (<c>--upstream</c>) или, в reverse-режиме, через его носитель при любом
    /// протоколе — туннель отказывает WireGuard/gool-classic, а регистрация нет.
    /// </summary>
    public static IReadOnlyList<string> RegistrationArguments(
        Warp.AetherProfile profile,
        AppSettings settings,
        AetherWiring wiring,
        int? detourPort = null,
        EngineKeys? keys = null,
        string? enginePath = null,
        AetherCapabilities? capabilities = null)
    {
        var target = Warp.RegisterTarget(profile);
        var carrier = Warp.NormalizeCarrier(settings.AetherCarrierMode);
        var args = new List<string> { "--register", target };

        if (Warp.IsReverseCarrier(carrier))
        {
            AddCarrierArgs(args, profile, settings, wiring, enginePath, allowIncompatible: true, capabilities);
        }
        else if (detourPort is { } port)
        {
            args.Add("--upstream");
            args.Add(Upstream(port, keys ?? EngineKeys.Current()));
        }

        return args;
    }

    /// <summary>Регистрация записи (или пары) WARP через посредника подписки или носитель — одна команда и выход.</summary>
    private async Task RegisterThroughDetourAsync(Warp.AetherProfile profile, int? detourPort, AppSettings settings, CancellationToken cancellationToken)
    {
        var target = Warp.RegisterTarget(profile);
        var carrier = Warp.NormalizeCarrier(settings.AetherCarrierMode);
        var reverse = Warp.IsReverseCarrier(carrier);

        if (!reverse && detourPort is null)
            return;

        Note(reverse
            ? $"записи {target} нет — регистрирую её через носитель {CarrierLabel(carrier)}"
            : $"записи {target} нет — регистрирую её через посредника подписки (127.0.0.1:{detourPort})");

        var capabilities = AetherCapabilities.ForEngine(_executablePath);
        var args = RegistrationArguments(profile, settings, _wiring, detourPort, enginePath: _executablePath, capabilities: capabilities);

        var code = await RunOnceAsync(args, TimeSpan.FromSeconds(120), cancellationToken);

        if (code is 0 && AetherIdentity.HasValidFor(_workDir, profile))
        {
            Note(reverse ? "запись WARP получена через носитель" : "запись WARP получена через посредника подписки");
            return;
        }

        // Неудача — не повод не запускаться: сеть могла измениться, и прямая
        // регистрация у движка своя. Пусть пробует сам, а честный отказ будет
        // виден по мёртвому выходу, как и прежде.
        Note(code is null
            ? "регистрация через посредника не дождалась ответа — движок зарегистрируется сам"
            : $"регистрация через посредника не вышла (код {code}) — движок зарегистрируется сам");
    }

    private static string CarrierLabel(string carrier) => carrier switch
    {
        Warp.CarrierTorReverse => "Tor (обратный)",
        Warp.CarrierPsiphonReverse => "Psiphon (обратный)",
        Warp.CarrierTor => "Tor",
        Warp.CarrierPsiphon => "Psiphon",
        _ => "обычный",
    };

    /// <summary>
    /// Гейт строгого режима: причина отказа запуска или <c>null</c>, если запуск возможен.
    /// </summary>
    public static string? CarrierGate(Warp.AetherProfile profile, AppSettings settings, string? enginePath)
    {
        var carrier = Warp.NormalizeCarrier(settings.AetherCarrierMode);

        if (carrier == Warp.CarrierDirect || !settings.AetherCarrierStrict)
            return null;

        if (Warp.IsReverseCarrier(carrier) && !Warp.CarrierCompatible(profile, carrier))
        {
            return $"строгий режим носителя: {CarrierLabel(carrier)} несовместим с профилем "
                + $"«{Warp.DescribeWay(Warp.Ways.ToList().IndexOf(profile))}» — WARP не запущен";
        }

        var capabilities = AetherCapabilities.ForEngine(enginePath);
        var flag = carrier switch
        {
            Warp.CarrierTor => "--tor",
            Warp.CarrierPsiphon => "--psiphon",
            Warp.CarrierTorReverse => "--tor-reverse",
            Warp.CarrierPsiphonReverse => "--psiphon-reverse",
            _ => null,
        };

        if (flag is null || (capabilities.IsKnown && !capabilities.Supports(flag)))
            return $"строгий режим носителя: движок не поддерживает флаг {flag ?? carrier} — WARP не запущен";

        if (Warp.CarrierKind(carrier) == "tor")
        {
            if (TorPluggableTransport(settings, enginePath) is not { } pt || !BinaryAvailable(pt, enginePath))
                return "строгий режим носителя: lyrebird.exe (--tor-pt) не найден — мосты Tor не поднять, WARP не запущен";
        }
        else if (PsiphonBinary(settings, enginePath) is not { } bin || !BinaryAvailable(bin, enginePath))
        {
            return "строгий режим носителя: psiphon-tunnel-core.exe (--psiphon-bin) не найден — Psiphon не поднять, WARP не запущен";
        }

        return null;
    }

    /// <summary>
    /// Есть ли двоичный помощник: абсолютный путь проверяется на диске, относительный —
    /// от рабочего каталога движка. Имя без каталога движок ищет в PATH.
    /// </summary>
    public static bool BinaryAvailable(string configured, string? enginePath)
    {
        try
        {
            if (Path.IsPathRooted(configured))
                return File.Exists(configured);

            // Имя без каталога — движок ищет в PATH; путь с разделителем — от
            // своего каталога (pt/ рядом с aether.exe или рабочий каталог).
            if (!configured.Contains('/') && !configured.Contains('\\'))
                return true;

            var name = configured.IndexOf('=') is >= 0 and var eq ? configured[(eq + 1)..].Trim() : configured;

            if (Path.IsPathRooted(name))
                return File.Exists(name);

            var engineDir = enginePath is null ? null : Path.GetDirectoryName(Path.GetFullPath(enginePath));
            var runtimeDir = Path.Combine(System.Environment.CurrentDirectory, "runtime", "aether");

            return (engineDir is not null && File.Exists(Path.Combine(engineDir, name)))
                || File.Exists(Path.Combine(runtimeDir, name))
                || File.Exists(Path.Combine(System.Environment.CurrentDirectory, name));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>Адрес прокси-посредника: вход warp-detour туннеля, с его же паролем.</summary>
    private static string Upstream(int detourPort, EngineKeys? keys)
    {
        // Пароли служебных входов — из конфига туннеля, они меняются на каждую
        // сборку. Алфавит у них из букв и цифр, так что адрес остаётся адресом.
        return keys is { User.Length: > 0 }
            ? $"socks5://{keys.User}:{keys.Password}@127.0.0.1:{detourPort}"
            : $"socks5://127.0.0.1:{detourPort}";
    }

    protected override ProcessStartInfo BuildStartInfo()
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        // Свой файл WARP ходит только профилем WireGuard, и способ из
        // warp-way.txt его не выбирает: узел и запись — из самого файла,
        // а сторож свой файл не трогает (WarpWatch).
        var own = Warp.FileServer();
        var profile = own is null
            ? Warp.Ways[Math.Clamp(Warp.ReadWay(), 0, Warp.Ways.Count - 1)]
            : Warp.Ways[Warp.WireGuardWay];

        var start = new ProcessStartInfo
        {
            FileName = _executablePath,
            WorkingDirectory = _workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,

            // Журнал движка читает человек, и кодовая страница консоли
            // превращала бы его в кашу — то же, что у остальных движков.
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };

        // Аргументы гейтятся по справке самого движка: после его обновления
        // неподдерживаемый флаг не должен ломать запуск.
        var capabilities = AetherCapabilities.ForEngine(_executablePath);

        foreach (var argument in Arguments(profile, settings, _wiring, !Zephyron.Core.Diagnostics.WindowsIpv6.Disabled(),
                     wgPeer: own is null ? null : $"{own.Host}:{own.Port}", enginePath: _executablePath,
                     capabilities: capabilities))
            start.ArgumentList.Add(argument);

        foreach (var (key, value) in Environment(profile, settings, _wiring, enginePath: _executablePath,
                     capabilities: capabilities))
            start.Environment[key] = value;

        return start;
    }

    /// <summary>
    /// Аргументы запуска движка — отдельно от процесса: проверить их можно без движка.
    /// </summary>
    /// <param name="profile">Способ подключения из <see cref="Warp.Ways"/>.</param>
    /// <param name="settings">Настройки: резолвер движка (DnsServer), режим скана, разрез и кэш краёв.</param>
    /// <param name="wiring">Проводка: порт движка и посредник.</param>
    /// <param name="ipv6">Есть ли IPv6 у адаптеров: сокет одного семейства на машине без него падает.</param>
    /// <param name="keys">Учётка служебного входа посредника; <c>null</c> — из конфига туннеля.</param>
    /// <param name="wgPeer">Узел из своего файла WARP; <c>null</c> — движок выбирает края сам.</param>
    /// <param name="enginePath">Путь к aether.exe: рядом ищутся pt/двоичные носители; <c>null</c> — не искать.</param>
    public static IReadOnlyList<string> Arguments(Warp.AetherProfile profile, AppSettings settings, AetherWiring wiring, bool ipv6, EngineKeys? keys = null, string? wgPeer = null, string? enginePath = null, AetherCapabilities? capabilities = null)
    {
        // Флаг, которого нет в справке движка, не шлём: после обновления ядра
        // необязательная возможность просто отключается, а не роняет запуск.
        bool OK(string flag) => capabilities is null || capabilities.Supports(flag);

        var args = new List<string>
        {
            "--bind", $"127.0.0.1:{wiring.SocksPort}",
            "--log-level", LogLevel(settings),
        };

        bool tls = IsTlsProfile(profile);
        bool isWireGuard = profile == Warp.AetherProfile.WireGuard;
        bool isGool = profile is Warp.AetherProfile.GoolH2 or Warp.AetherProfile.GoolH3;
        bool isGoolClassic = profile == Warp.AetherProfile.GoolClassic;
        bool isMim = profile is Warp.AetherProfile.MimH2 or Warp.AetherProfile.MimH3;

        var carrier = Warp.NormalizeCarrier(settings.AetherCarrierMode);
        var reverse = Warp.IsReverseCarrier(carrier);
        bool carrierCompatible = Warp.CarrierCompatible(profile, carrier);

        args.Add(profile switch
        {
            Warp.AetherProfile.WireGuard => "--warp",
            Warp.AetherProfile.GoolH2 or Warp.AetherProfile.GoolH3 => "--gool",
            Warp.AetherProfile.GoolClassic => "--gool-classic",
            Warp.AetherProfile.MimH2 or Warp.AetherProfile.MimH3 => "--mim",
            _ => "--masque",
        });

        // Вышестоящий прокси: весь выход через посредника подписки или свой
        // --upstream из настроек. Посредник подписки старше: он выбран страной
        // выхода на вкладке (WarpCountryTag → Warp.ExitsThrough). В reverse-
        // режиме WARP идёт через носитель, и upstream движок перекрывает сам.
        string? upstream = null;
        if (!reverse)
        {
            if (wiring.ExitThroughDetour && wiring.DetourPort is { } detour)
            {
                upstream = Upstream(detour, keys ?? EngineKeys.Current());
            }
            else if (NonEmpty(settings.AetherUpstreamProxy) is { } custom && IsUpstreamUrl(custom))
            {
                upstream = custom;
            }
        }

        // Прокси-посредник несёт только TCP, поэтому MASQUE через него идёт по
        // HTTP/2 (как в Se7en-Pro): QUIC поверх цепочки не поднять. Reverse-режим
        // тоже требует HTTP/2: Tor/Psiphon несут только TCP.
        int tlsSurface = TlsSurface(profile, upstream, reverse, carrierCompatible);
        bool useH3 = tlsSurface == 2;

        if (tls)
            args.Add(useH3 ? "--h3" : "--h2");

        // Помощник рукопожатия HTTP/3: страна или прокси; несовместим с H2,
        // reverse, -6 и прокси-URL поверх --upstream.
        var handshakeVia = HandshakeVia(settings, tlsSurface, upstream, carrier);

        // Режим скана — из настроек (AetherScanMode): турбо закрывает большинство
        // сетей, thorough/verified/ironclad — для живучих режиссёров.
        var scan = ScanMode(settings);
        var manual = NonEmpty(settings.AetherManualPeer);
        bool namedHops = false;

        if (isGoolClassic)
        {
            if (NonEmpty(settings.AetherWiwOuterPeer) is { } outer)
            {
                args.Add("--wiw-outer");
                args.Add(outer);
                namedHops = true;
            }
            if (NonEmpty(settings.AetherWiwInnerPeer) is { } inner)
            {
                args.Add("--wiw-inner");
                args.Add(inner);
                namedHops = true;
            }
        }
        else if (isMim)
        {
            if (NonEmpty(settings.AetherMimOuterPeer) is { } outer)
            {
                args.Add("--mim-outer");
                args.Add(outer);
                namedHops = true;
            }
            if (NonEmpty(settings.AetherMimInnerPeer) is { } inner)
            {
                args.Add("--mim-inner");
                args.Add(inner);
                namedHops = true;
            }
        }
        else if (isGool)
        {
            // Внутренний WireGuard-узел gool; внешний MASQUE-край ищет скан
            // (или --peer, если узел задан вручную).
            if (NonEmpty(settings.AetherGoolPeer) is { } goolPeer)
            {
                args.Add("--gool-peer");
                args.Add(goolPeer);
            }
        }

        if (!namedHops)
        {
            // Свой узел из файла WARP — только для WireGuard: запись чужая, и
            // выбор края движку не нужен (Warp.SaveFile → AetherIdentity).
            var peer = isWireGuard ? NonEmpty(wgPeer) ?? manual : manual;

            if (peer is not null)
            {
                args.Add(isWireGuard ? "--wg-peer" : "--peer");
                args.Add(peer);
            }
            else
            {
                args.Add("--scan");
                args.Add(scan);
            }
        }

        // Политика стран выхода (--exit-loc): DE,SE — только эти; !IR,AZ,RU —
        // все, кроме этих. При --handshake-via регионом и без NAT64 политика по
        // умолчанию совпадает с регионом помощника (help v2.5.0).
        if (OK("--exit-loc") && EffectiveExitLoc(profile, settings, handshakeVia) is { } loc)
        {
            args.Add("--exit-loc");
            args.Add(loc);

            if (settings.AetherExitLocSecs > 0 && OK("--exit-loc-secs"))
            {
                args.Add("--exit-loc-secs");
                args.Add(Math.Clamp(settings.AetherExitLocSecs, 10, 3600).ToString(CultureInfo.InvariantCulture));
            }
        }

        if (OK("--noize") && Noize(settings) is { } noize)
        {
            args.Add("--noize");
            args.Add(noize);
        }

        // При --handshake-via движок сам требует IPv4: -6 с ним несовместим.
        args.Add(handshakeVia is null ? IpChoice(settings.AetherIpVersion, ipv6) : "-4");

        // Разрез приветствия: у HTTP/2 (и на вызовах WARP API) — замена десинку
        // по секции «Cloudflare WARP API»; QUIC приветствия не видит.
        if (OK("--fragment") && ShouldFragment(profile, settings))
        {
            args.Add("--fragment");

            if (OK("--fragment-size"))
            {
                args.Add("--fragment-size");
                args.Add(FragmentRange(settings.AetherFragmentSize, "16-32"));
            }

            if (OK("--fragment-delay"))
            {
                args.Add("--fragment-delay");
                args.Add(FragmentRange(settings.AetherFragmentDelay, "2-10"));
            }
        }

        if (upstream is not null)
        {
            args.Add("--upstream");
            args.Add(upstream);
        }

        AddOptional(args, settings, tlsSurface, isGool, handshakeVia, OK);
        AddCarrierArgs(args, profile, settings, wiring, enginePath, allowIncompatible: false, capabilities);

        // Проверка дата-плоскости края: рукопожатие прошло — не значит,
        // что данные идут; движок сам перепроверяет край и меняет его.
        if (OK("--validate-secs"))
        {
            args.Add("--validate-secs");
            args.Add(ValidateSecs(settings).ToString(CultureInfo.InvariantCulture));
        }

        if (settings.AetherStartupSecs > 0 && OK("--startup-secs"))
        {
            args.Add("--startup-secs");
            args.Add(Math.Clamp(settings.AetherStartupSecs, 5, 600).ToString(CultureInfo.InvariantCulture));
        }

        if (settings.AetherReconnectSecs > 0 && OK("--reconnect-secs"))
        {
            args.Add("--reconnect-secs");
            args.Add(Math.Clamp(settings.AetherReconnectSecs, 1, 600).ToString(CultureInfo.InvariantCulture));
        }

        // Полноценный WireGuard: клиентский идентификатор записи движок кладёт
        // в каждый пакет сам — то, чего sing-box не умел вовсе.
        if (isWireGuard && OK("--keepalive"))
        {
            args.Add("--keepalive");
            args.Add("5");
        }

        // Резолверы движка: свои — как у туннеля, чужие — родные Cloudflare.
        if (OK("--dns"))
        {
            args.Add("--dns");
            args.Add(DnsField(settings));
        }

        // Кэш последних рабочих краёв (AetherCacheEdges): без него каждый
        // запуск — новый скан.
        var reconnectFlag = settings.AetherCacheEdges ? "--quick-reconnect" : "--no-quick-reconnect";

        if (OK(reconnectFlag))
            args.Add(reconnectFlag);

        return args;
    }

    /// <summary>
    /// Переменные окружения движка: MTU, срок проверки дата-плоскости, профиль
    /// ресурсов, статистика и настройки, у которых в v2.5.0 есть env-эквивалент.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Environment(Warp.AetherProfile profile, AppSettings settings, AetherWiring? wiring = null, EngineKeys? keys = null, string? enginePath = null, AetherCapabilities? capabilities = null)
    {
        bool masqueCarrying = profile is Warp.AetherProfile.MasqueH2 or Warp.AetherProfile.MasqueH3
            or Warp.AetherProfile.GoolH2 or Warp.AetherProfile.GoolH3
            or Warp.AetherProfile.MimH2 or Warp.AetherProfile.MimH3;

        var mtu = Math.Clamp(settings.AetherMtu <= 0 ? 1280 : settings.AetherMtu, 576, 1380);
        var validate = ValidateSecs(settings).ToString(CultureInfo.InvariantCulture);

        // AETHER_MASQUE_MTU читает v2.5.0 (имя оставлено общим для всех
        // профилей); AETHER_WG_MTU — по образцу Se7en-Pro для WireGuard-ветки.
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["AETHER_MASQUE_MTU"] = mtu.ToString(CultureInfo.InvariantCulture),
            ["AETHER_MASQUE_VALIDATE_SECS"] = validate,
            ["AETHER_WG_VALIDATE_SECS"] = validate,
        };

        if (!masqueCarrying)
            env["AETHER_WG_MTU"] = mtu.ToString(CultureInfo.InvariantCulture);

        var perf = settings.AetherPerfProfile?.Trim().ToLowerInvariant();
        if (perf is "low" or "medium" or "high")
            env["AETHER_PERF_PROFILE"] = perf;

        if (settings.AetherStats)
        {
            env["AETHER_STATS"] = "1";
            env["AETHER_STATS_SECS"] = Math.Clamp(settings.AetherStatsSecs <= 0 ? 60 : settings.AetherStatsSecs, 1, 86400)
                .ToString(CultureInfo.InvariantCulture);
        }

        var carrier = Warp.NormalizeCarrier(settings.AetherCarrierMode);
        bool reverse = Warp.IsReverseCarrier(carrier);
        bool carrierCompatible = Warp.CarrierCompatible(profile, carrier);

        string? upstream = null;
        if (!reverse)
        {
            if (wiring is { ExitThroughDetour: true, DetourPort: { } detour })
                upstream = Upstream(detour, keys ?? EngineKeys.Current());
            else if (NonEmpty(settings.AetherUpstreamProxy) is { } custom && IsUpstreamUrl(custom))
                upstream = custom;
        }

        int tlsSurface = TlsSurface(profile, upstream, reverse, carrierCompatible);
        var handshakeVia = HandshakeVia(settings, tlsSurface, upstream, carrier);

        // Политика стран выхода и частота перепроверки: без явного значения
        // при --handshake-via регионом (и без NAT64) она совпадает с регионом.
        if (EffectiveExitLoc(profile, settings, handshakeVia) is { } loc)
        {
            env["AETHER_EXIT_LOC"] = loc;

            if (settings.AetherExitLocSecs > 0)
                env["AETHER_EXIT_LOC_SECS"] = Math.Clamp(settings.AetherExitLocSecs, 10, 3600)
                    .ToString(CultureInfo.InvariantCulture);
        }

        if (carrier != Warp.CarrierDirect && carrierCompatible)
        {
            var port = wiring?.CarrierPort ?? PreferredCarrierPort(settings);
            var kind = Warp.CarrierKind(carrier);

            if (kind == "tor")
            {
                env["AETHER_TOR"] = "1";
                env["AETHER_TOR_BIND"] = CarrierBind(settings.AetherTorBind, port);

                if (TorPluggableTransport(settings, enginePath) is { } pt)
                    env["AETHER_TOR_PT"] = pt;
            }
            else
            {
                env["AETHER_PSIPHON"] = "1";
                env["AETHER_PSIPHON_BIND"] = CarrierBind(settings.AetherPsiphonBind, port);
                env["AETHER_PSIPHON_MODE"] = PsiphonMode(settings.AetherPsiphonMode);

                if (PsiphonRegion(settings.AetherPsiphonRegion) is { } region)
                    env["AETHER_PSIPHON_REGION"] = region;

                if (PsiphonBinary(settings, enginePath) is { } bin)
                    env["AETHER_PSIPHON_BIN"] = bin;
            }

            if (reverse)
            {
                // Обратный режим сам слушает носитель на --psiphon-bind/--tor-bind;
                // AETHER_UPSTREAM указывает на этот же вход и перекрывает прежний прокси.
                var bind = kind == "psiphon" ? settings.AetherPsiphonBind : settings.AetherTorBind;
                env["AETHER_UPSTREAM"] = CarrierUpstream(bind, port);
            }
        }

        if (wiring is not null)
        {
            env["AETHER_SOCKS"] = $"127.0.0.1:{wiring.SocksPort}";

            if (!reverse && upstream is not null)
                env["AETHER_UPSTREAM"] = upstream;
        }

        return env;
    }

    /// <summary>Дополнительные флаги по TLS-поверхности: ECH, SNI, handshake-via, NAT64, TLS и ALPS.</summary>
    private static void AddOptional(List<string> args, AppSettings settings, int tlsSurface, bool isGool, string? handshakeVia, Func<string, bool> ok)
    {
        if (ok("--ech") && settings.AetherEch && tlsSurface != 0)
        {
            args.Add("--ech");
            args.Add("auto");

            if (ok("--ech-dns") && NonEmpty(settings.AetherEchDns) is { } echDns)
            {
                args.Add("--ech-dns");
                args.Add(echDns);
            }

            if (ok("--ech-domain") && NonEmpty(settings.AetherEchDomain) is { } echDomain)
            {
                args.Add("--ech-domain");
                args.Add(echDomain);
            }
        }

        if (ok("--masque-sni") && tlsSurface != 0 && NonEmpty(settings.AetherMasqueSni) is { } sni)
        {
            args.Add("--masque-sni");
            args.Add(sni);
        }

        // Помощник рукопожатия — только у HTTP/3: двухбуквенная страна идёт
        // кодом, URL прокси — как записан. Несовместимость с H2, -6, reverse
        // и --upstream учтена в HandshakeVia.
        if (ok("--handshake-via") && handshakeVia is { } via)
        {
            args.Add("--handshake-via");
            args.Add(via);
        }

        if (isGool)
        {
            var configured = NonEmpty(settings.AetherGoolNat64);
            var nat64 = configured is null ? null : Nat64Choice(configured);

            // С --handshake-via авто-NAT64 идёт напрямую (help v2.5.0): пишем
            // это явно, чтобы движок не искал NAT64 в стране политики выхода.
            if (handshakeVia is not null && (nat64 is null || nat64 == "auto"))
                nat64 = "off";

            if (nat64 is not null && ok("--nat64"))
            {
                args.Add("--nat64");
                args.Add(nat64);
            }
        }

        if (ok("--tls-verify") && settings.AetherTlsVerify)
            args.Add("--tls-verify");

        if (tlsSurface == 0)
            return;

        if (tlsSurface == 1 && ok("--tls-ciphers") && NonEmpty(settings.AetherTlsCiphers) is { } tls12Ciphers)
        {
            args.Add("--tls-ciphers");
            args.Add(tls12Ciphers);
        }

        if (ok("--tls13-ciphers") && NonEmpty(settings.AetherTls13Ciphers) is { } tls13Ciphers)
        {
            args.Add("--tls13-ciphers");
            args.Add(tls13Ciphers);
        }

        if (tlsSurface == 1 && ok("--tls-groups") && NonEmpty(settings.AetherTlsGroups) is { } groups)
        {
            args.Add("--tls-groups");
            args.Add(groups);
        }

        if (ok("--tls-key-shares") && NonEmpty(settings.AetherTlsKeyShares) is { } shares)
        {
            args.Add("--tls-key-shares");
            args.Add(shares);
        }

        if (ok("--tls-sigalgs") && NonEmpty(settings.AetherTlsSigalgs) is { } sigalgs)
        {
            args.Add("--tls-sigalgs");
            args.Add(sigalgs);
        }

        var alps = settings.AetherTlsAlps?.Trim().ToLowerInvariant();
        if (ok("--tls-alps") && alps is "new" or "old")
        {
            args.Add("--tls-alps");
            args.Add(alps);
        }

        if (ok("--disable-grease") && settings.AetherDisableGrease) args.Add("--disable-grease");
        if (ok("--disable-ocsp-stapling") && settings.AetherDisableOcspStapling) args.Add("--disable-ocsp-stapling");
        if (ok("--disable-sct") && settings.AetherDisableSct) args.Add("--disable-sct");
        if (ok("--disable-session-ticket") && settings.AetherDisableSessionTicket) args.Add("--disable-session-ticket");
        if (ok("--disable-extension-permutation") && settings.AetherDisableExtensionPermutation) args.Add("--disable-extension-permutation");
        if (ok("--enable-ech-grease") && settings.AetherEnableEchGrease) args.Add("--enable-ech-grease");
    }

    /// <summary>Режим скана из настроек; незнакомое слово — турбо, как было первой фазой.</summary>
    private static string ScanMode(AppSettings settings)
    {
        var mode = settings.AetherScanMode?.Trim().ToLowerInvariant();

        return mode is "turbo" or "balanced" or "thorough" or "verified" or "ironclad" ? mode : "turbo";
    }

    /// <summary>
    /// Политика стран выхода (<c>--exit-loc</c>): <c>DE,SE</c> — только эти,
    /// <c>!IR,AZ,RU</c> — все, кроме этих. Незнакомое — нет политики.
    /// </summary>
    public static string? NormalizeExitLoc(string? value)
    {
        var text = value?.Trim();

        if (string.IsNullOrEmpty(text))
            return null;

        bool deny = text[0] == '!';

        if (deny)
            text = text[1..].Trim();

        if (text.Length == 0)
            return null;

        var codes = new List<string>();

        foreach (var part in text.Split(','))
        {
            var code = part.Trim();

            if (code.Length != 2 || !code.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z'))
                return null;

            var upper = code.ToUpperInvariant();

            if (!codes.Contains(upper, StringComparer.Ordinal))
                codes.Add(upper);
        }

        return codes.Count == 0 ? null : (deny ? "!" : "") + string.Join(",", codes);
    }

    private static string? ExitLoc(AppSettings settings) => NormalizeExitLoc(settings.AetherExitLoc);

    /// <summary>
    /// Проверка страны кодом по политике <c>--exit-loc</c>: пустая политика
    /// пропускает всё, <c>!…</c> запрещает перечисленные, список — только их.
    /// </summary>
    public static bool ExitLocAllows(string? policy, string? country)
    {
        var normalized = NormalizeExitLoc(policy);

        if (normalized is null)
            return true;

        var code = (country ?? "").Trim().ToUpperInvariant();

        if (code.Length != 2)
            return false;

        bool deny = normalized[0] == '!';
        var listed = normalized.TrimStart('!').Split(',').Contains(code, StringComparer.Ordinal);

        return deny ? !listed : listed;
    }

    private static bool IsTlsProfile(Warp.AetherProfile profile) => profile is Warp.AetherProfile.MasqueH2
        or Warp.AetherProfile.MasqueH3 or Warp.AetherProfile.GoolH2 or Warp.AetherProfile.GoolH3
        or Warp.AetherProfile.MimH2 or Warp.AetherProfile.MimH3;

    /// <summary>
    /// TLS-поверхность движка: 0 — без TLS (WireGuard, классический gool),
    /// 1 — HTTP/2 (в том числе через upstream и в reverse-режиме), 2 — HTTP/3.
    /// </summary>
    private static int TlsSurface(Warp.AetherProfile profile, string? upstream, bool reverse, bool carrierCompatible)
    {
        if (!IsTlsProfile(profile))
            return 0;

        bool wantsH3 = profile is Warp.AetherProfile.MasqueH3 or Warp.AetherProfile.GoolH3 or Warp.AetherProfile.MimH3;
        bool useH3 = wantsH3 && upstream is null && !(reverse && carrierCompatible);

        return useH3 ? 2 : 1;
    }

    private static string? HandshakeRegionCode(string? handshakeVia)
    {
        var text = handshakeVia?.Trim().ToUpperInvariant();

        return text is { Length: 2 } && text.All(c => c is >= 'A' and <= 'Z') ? text : null;
    }

    /// <summary>
    /// Использует ли профиль NAT64: явный список/страна/префикс — да; <c>off</c> —
    /// нет; пусто/auto — да, пока нет <c>--handshake-via</c> (с ним авто идёт напрямую).
    /// </summary>
    private static bool UsesNat64(Warp.AetherProfile profile, AppSettings settings, string? handshakeVia)
    {
        if (profile is not (Warp.AetherProfile.GoolH2 or Warp.AetherProfile.GoolH3))
            return false;

        var configured = NonEmpty(settings.AetherGoolNat64);

        if (configured is null)
            return handshakeVia is null;

        var choice = Nat64Choice(configured);

        return choice switch
        {
            "off" => false,
            "auto" => handshakeVia is null,
            _ => true,
        };
    }

    /// <summary>
    /// Действующая политика стран выхода: явная из настроек, а при
    /// <c>--handshake-via</c> регионом и без NAT64 — регион помощника
    /// (так движок понимает это сам, help v2.5.0).
    /// </summary>
    private static string? EffectiveExitLoc(Warp.AetherProfile profile, AppSettings settings, string? handshakeVia)
    {
        if (ExitLoc(settings) is { } explicitLoc)
            return explicitLoc;

        if (HandshakeRegionCode(handshakeVia) is { } region && !UsesNat64(profile, settings, handshakeVia))
            return region;

        return null;
    }

    private static bool IsIpv6Only(string? version) =>
        (version ?? "").Trim().ToLowerInvariant() is "6" or "v6" or "ipv6";

    /// <summary>
    /// Значение <c>--handshake-via</c>: только HTTP/3, не reverse, не -6 и не
    /// прокси-URL поверх <c>--upstream</c>.
    /// </summary>
    private static string? HandshakeVia(AppSettings settings, int tlsSurface, string? upstream, string carrier)
    {
        if (tlsSurface != 2 || Warp.IsReverseCarrier(carrier) || IsIpv6Only(settings.AetherIpVersion))
            return null;

        if (NonEmpty(settings.AetherHandshakeVia) is not { } via)
            return null;

        if (via.Contains("://", StringComparison.Ordinal))
            return upstream is null && IsUpstreamUrl(via) ? via : null;

        var code = via.ToUpperInvariant();

        return code.Length == 2 && code.All(c => c is >= 'A' and <= 'Z') ? code : null;
    }

    /// <summary>Режим Psiphon: auto, cdn или direct; прочее — auto.</summary>
    public static string PsiphonMode(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        "cdn" => "cdn",
        "direct" => "direct",
        _ => "auto",
    };

    /// <summary>Регион Psiphon: две буквы или пусто.</summary>
    public static string? PsiphonRegion(string? value)
    {
        var code = (value ?? "").Trim().ToUpperInvariant();

        return code.Length == 2 && code.All(c => c is >= 'A' and <= 'Z') ? code : null;
    }

    /// <summary>Страна/список стран или префикс NAT64 для gool; прочее не передаётся.</summary>
    private static string Nat64Choice(string value)
    {
        var nat64 = value.Trim();

        if (nat64.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return "auto";

        if (nat64.Equals("off", StringComparison.OrdinalIgnoreCase))
            return "off";

        return nat64.Contains('/') ? nat64 : nat64.ToUpperInvariant();
    }

    /// <summary>
    /// Где движок или его помощник будет слушать второй SOCKS-выход: адрес
    /// берётся из настроек (хост), порт — из проводки (единый источник).
    /// </summary>
    public static string CarrierBind(string? configured, int port)
    {
        var host = TryBind(configured, out var configuredHost, out _) ? configuredHost : "127.0.0.1";

        return host.Contains(':') && !host.StartsWith('[') ? $"[{host}]:{port}" : $"{host}:{port}";
    }

    /// <summary>Приватный/локальный адрес с портом для <c>--tor-bind</c>/<c>--psiphon-bind</c>.</summary>
    public static bool IsBind(string? value) => TryBind(value, out _, out _);

    /// <summary>
    /// Адрес вышестоящего SOCKS для reverse-режима: тот же вход носителя,
    /// но с петлёй вместо слушающего «везде» адреса.
    /// </summary>
    public static string CarrierUpstream(string? configured, int port)
    {
        var host = TryBind(configured, out var parsedHost, out _) ? parsedHost : "127.0.0.1";

        if (host == "0.0.0.0")
            host = "127.0.0.1";
        else if (host == "::")
            host = "::1";

        return $"socks5://{(host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host)}:{port}";
    }

    /// <summary>Предпочитаемый порт носителя из настроек (до проверки занятости).</summary>
    public static int PreferredCarrierPort(AppSettings settings)
    {
        var carrier = Warp.NormalizeCarrier(settings.AetherCarrierMode);

        if (carrier == Warp.CarrierDirect)
            return SingBoxOptions.DefaultAetherCarrierPort;

        var bind = Warp.CarrierKind(carrier) == "psiphon" ? settings.AetherPsiphonBind : settings.AetherTorBind;

        return TryBind(bind, out _, out var port) ? port : SingBoxOptions.DefaultAetherCarrierPort;
    }

    private static bool TryBind(string? value, out string host, out int port)
    {
        host = string.Empty;
        port = 0;

        var text = (value ?? string.Empty).Trim();

        if (text.Length == 0)
            return false;

        int colon = text.LastIndexOf(':');

        if (colon <= 0 || colon == text.Length - 1)
            return false;

        host = text[..colon].Trim().Trim('[', ']');
        var parsedPort = text[(colon + 1)..].Trim();

        return host.Length > 0
            && (IPAddress.TryParse(host, out _) || host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            && int.TryParse(parsedPort, NumberStyles.None, CultureInfo.InvariantCulture, out port)
            && port is > 0 and <= 65535;
    }

    /// <summary>
    /// Двоичные файлы носителей из комплекта: <c>pt\&lt;file&gt;</c> рядом с aether.exe.
    /// </summary>
    public static string? BundledBinary(string? enginePath, string fileName)
    {
        if (string.IsNullOrWhiteSpace(enginePath))
            return null;

        var directory = Path.GetDirectoryName(Path.GetFullPath(enginePath));

        if (string.IsNullOrEmpty(directory))
            return null;

        foreach (var candidate in new[]
        {
            Path.Combine(directory, "pt", fileName),
            Path.Combine(directory, fileName),
        })
        {
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    public static string? PsiphonBinary(AppSettings settings, string? enginePath) =>
        NonEmpty(settings.AetherPsiphonBin) ?? BundledBinary(enginePath, "psiphon-tunnel-core.exe");

    public static string? TorPluggableTransport(AppSettings settings, string? enginePath) =>
        NonEmpty(settings.AetherTorPt) ?? BundledBinary(enginePath, "lyrebird.exe");

    /// <summary>Режим мостов Tor (<c>--tor-bridges</c>/<c>--no-tor-bridges</c>): default, bridges, off.</summary>
    public static string NormalizeTorBridgeMode(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        "bridges" or "on" or "always" or "да" => "bridges",
        "off" or "no" or "never" or "нет" => "off",
        _ => "default",
    };

    /// <summary>Строки мостов Tor из настроек: по строке, «;» тоже разделитель; комментарии отбрасываются.</summary>
    public static IReadOnlyList<string> TorBridgeLines(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return [];

        return value
            .Split(['\r', '\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .ToList();
    }

    /// <summary>Источник релеев Tor (<c>--tor-relays</c>): auto, only, off или положительное число; иначе null.</summary>
    public static string? NormalizeTorRelays(string? value)
    {
        var text = (value ?? "").Trim().ToLowerInvariant();

        if (text is "auto" or "only" or "off")
            return text;

        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 0
            ? count.ToString(CultureInfo.InvariantCulture)
            : null;
    }

    /// <summary>Порты релеев Tor (<c>--tor-relay-ports</c>): web или any; иначе null.</summary>
    public static string? NormalizeTorRelayPorts(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        "web" => "web",
        "any" => "any",
        _ => null,
    };

    /// <summary>Список CDN-значений Psiphon: запятые и пробелы — разделители, вывод через запятую.</summary>
    public static string? NormalizePsiphonList(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var parts = value
            .Split([',', ' ', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return parts.Count == 0 ? null : string.Join(",", parts);
    }

    /// <summary>Флаги носителя Tor/Psiphon (включая reverse) для запуска и регистрации.</summary>
    private static void AddCarrierArgs(
        List<string> args,
        Warp.AetherProfile profile,
        AppSettings settings,
        AetherWiring wiring,
        string? enginePath,
        bool allowIncompatible,
        AetherCapabilities? capabilities)
    {
        bool OK(string flag) => capabilities is null || capabilities.Supports(flag);

        var carrier = Warp.NormalizeCarrier(settings.AetherCarrierMode);

        if (carrier == Warp.CarrierDirect)
            return;

        if (!allowIncompatible && !Warp.CarrierCompatible(profile, carrier))
            return;

        var flag = carrier switch
        {
            Warp.CarrierTor => "--tor",
            Warp.CarrierPsiphon => "--psiphon",
            Warp.CarrierTorReverse => "--tor-reverse",
            Warp.CarrierPsiphonReverse => "--psiphon-reverse",
            _ => null,
        };

        if (flag is null || !OK(flag))
            return;

        args.Add(flag);

        if (Warp.CarrierKind(carrier) == "tor")
        {
            if (OK("--tor-bind"))
            {
                args.Add("--tor-bind");
                args.Add(CarrierBind(settings.AetherTorBind, wiring.CarrierPort));
            }

            if (OK("--tor-pt") && TorPluggableTransport(settings, enginePath) is { } pt)
            {
                args.Add("--tor-pt");
                args.Add(pt);
            }

            var bridgeMode = NormalizeTorBridgeMode(settings.AetherTorBridgeMode);

            if (bridgeMode == "bridges" && OK("--tor-bridges"))
            {
                args.Add("--tor-bridges");
            }
            else if (bridgeMode == "off" && OK("--no-tor-bridges"))
            {
                args.Add("--no-tor-bridges");
            }

            if (OK("--tor-bridge"))
            {
                foreach (var line in TorBridgeLines(settings.AetherTorBridgeLines))
                {
                    args.Add("--tor-bridge");
                    args.Add(line);
                }
            }

            if (OK("--tor-bridge-file") && NonEmpty(settings.AetherTorBridgeFile) is { } bridgeFile)
            {
                args.Add("--tor-bridge-file");
                args.Add(bridgeFile);
            }

            if (OK("--tor-relays") && NormalizeTorRelays(settings.AetherTorRelays) is { } relays)
            {
                args.Add("--tor-relays");
                args.Add(relays);
            }

            if (OK("--tor-relay-ports") && NormalizeTorRelayPorts(settings.AetherTorRelayPorts) is { } relayPorts)
            {
                args.Add("--tor-relay-ports");
                args.Add(relayPorts);
            }

            return;
        }

        if (OK("--psiphon-bind"))
        {
            args.Add("--psiphon-bind");
            args.Add(CarrierBind(settings.AetherPsiphonBind, wiring.CarrierPort));
        }

        if (OK("--psiphon-mode"))
        {
            args.Add("--psiphon-mode");
            args.Add(PsiphonMode(settings.AetherPsiphonMode));
        }

        if (OK("--psiphon-region") && PsiphonRegion(settings.AetherPsiphonRegion) is { } region)
        {
            args.Add("--psiphon-region");
            args.Add(region);
        }

        if (OK("--psiphon-bin") && PsiphonBinary(settings, enginePath) is { } bin)
        {
            args.Add("--psiphon-bin");
            args.Add(bin);
        }

        if (OK("--psiphon-cdn-ips") && NormalizePsiphonList(settings.AetherPsiphonCdnIps) is { } cdnIps)
        {
            args.Add("--psiphon-cdn-ips");
            args.Add(cdnIps);
        }

        if (OK("--psiphon-cdn-sni") && NormalizePsiphonList(settings.AetherPsiphonCdnSni) is { } cdnSni)
        {
            args.Add("--psiphon-cdn-sni");
            args.Add(cdnSni);
        }

        if (OK("--psiphon-cdn-sets") && NormalizePsiphonList(settings.AetherPsiphonCdnSets) is { } cdnSets)
        {
            args.Add("--psiphon-cdn-sets");
            args.Add(cdnSets);
        }
    }

    /// <summary>Резолверы движка: выбранный адрес, а рядом — родные Cloudflare.</summary>
    private static string DnsField(AppSettings settings) =>
        System.Net.IPAddress.TryParse(settings.DnsServer, out var dns)
            ? $"udp://{dns},1.1.1.1,1.0.0.1"
            : "1.1.1.1,1.0.0.1";

    private static string LogLevel(AppSettings settings)
    {
        var value = settings.AetherLogLevel?.Trim().ToLowerInvariant();

        return value is "error" or "warn" or "info" or "debug" or "trace" ? value : "info";
    }

    private static string? Noize(AppSettings settings)
    {
        var value = settings.AetherNoize?.Trim().ToLowerInvariant();

        return value is "off" or "light" or "firewall" or "balanced" or "gfw" or "aggressive" ? value : null;
    }

    /// <summary>Версия IP: auto — по IPv6 машины; 4, 6 и dual — явно из настроек.</summary>
    private static string IpChoice(string? version, bool ipv6)
    {
        var value = (version ?? "").Trim().ToLowerInvariant();

        return value switch
        {
            "4" or "v4" or "ipv4" => "-4",
            "6" or "v6" or "ipv6" => "-6",
            "dual" or "both" => "--dual",
            _ => ipv6 ? "--dual" : "-4",
        };
    }

    private static bool ShouldFragment(Warp.AetherProfile profile, AppSettings settings) => profile switch
    {
        Warp.AetherProfile.MasqueH2 or Warp.AetherProfile.MimH2 => settings.AetherFragment,
        Warp.AetherProfile.GoolH2 => settings.AetherFragment || settings.AetherFragmentWireguard,
        Warp.AetherProfile.WireGuard or Warp.AetherProfile.GoolClassic => settings.AetherFragmentWireguard,
        _ => false,
    };

    private static string FragmentRange(string? value, string fallback)
    {
        var range = value?.Trim();

        return !string.IsNullOrEmpty(range) && Regex.IsMatch(range, @"^\d{1,4}(-\d{1,4})?$") ? range : fallback;
    }

    private static int ValidateSecs(AppSettings settings) =>
        settings.AetherValidateSecs <= 0 ? 12 : Math.Clamp(settings.AetherValidateSecs, 1, 300);

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool IsUpstreamUrl(string value)
    {
        foreach (var scheme in new[] { "socks5://", "socks5h://", "http://", "https://" })
        {
            if (value.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)
                && value.Length > scheme.Length && value[scheme.Length] != '/')
                return true;
        }

        return false;
    }

    public override async Task<ServiceCheck> CheckFunctionalAsync(CancellationToken cancellationToken)
    {
        // Порт — признак живого процесса, и только: слушающий SOCKS появляется
        // раньше туннеля, а мёртвый WARP увидит сторож выхода sing-box и
        // перезапустит этот движок по-своему (WarpWatch).
        return await SingBoxRunner.IsPortAcceptingAsync(_wiring.SocksPort, TimeSpan.FromSeconds(2), cancellationToken)
            ? ServiceCheck.Healthy
            : ServiceCheck.Broken;
    }

    /// <summary>Сторож WARP оставил записку — перезапуститься с новым способом.</summary>
    /// <remarks>Спрашивает надзор на каждой проверке, по одной — на записку.</remarks>
    public bool TakeRestartNote()
    {
        if (!AetherRestartNote.TryTake(null, ref _noteStamp, out var reason))
            return false;

        Note($"перезапуск по записке: {reason ?? "смена способа подключения"}");
        return true;
    }

    protected override void Observe(string line)
    {
        // Поднятие туннеля занимает десятки секунд (скан края), и одна строка
        // журнала, что данные подтверждены, экономит разбор «почему выход молчит».
        if (_tunnelUp || !TunnelConfirmed(line))
            return;

        _tunnelUp = true;
        Note("туннель WARP поднят — данные подтверждены");
    }

    /// <summary>Строка вывода движка о подтверждённых данных — по ней виден рабочий туннель.</summary>
    public static bool TunnelConfirmed(string line) =>
        line.Contains("tunnel established", StringComparison.OrdinalIgnoreCase)
        || line.Contains("handshake_confirmed", StringComparison.OrdinalIgnoreCase)
        || line.Contains("tunnel validated", StringComparison.OrdinalIgnoreCase);

    /// <summary>Ошибки запуска aether пишет как clap: «error: …» в первой строке.</summary>
    protected override bool IsFailureLine(string line) =>
        base.IsFailureLine(line) || line.StartsWith("error:", StringComparison.Ordinal);

    /// <summary>
    /// Ctrl+C и пара секунд на выход: движок дописывает кэш последних краёв,
    /// и после Kill следующий запуск начинал бы со скана.
    /// </summary>
    protected override Task<bool> StopGentlyAsync(Process process, CancellationToken cancellationToken) =>
        ConsoleInterrupt.StopAsync(process, TimeSpan.FromSeconds(2), cancellationToken);

    protected override void ForgetRunState() => _tunnelUp = false;

    /// <summary>Разовая команда движка с выводом в общий журнал; код выхода или null — не дождались.</summary>
    private async Task<int?> RunOnceAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo
        {
            FileName = _executablePath,
            WorkingDirectory = _workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        try
        {
            using var process = Process.Start(start);

            if (process is null)
                return null;

            // Вывод команды не пишется в журнал движка: надзор читает только
            // вывод самой службы, а итог регистрации виден по её коду и
            // файлу записи — их и говорит Note ниже.

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linked.CancelAfter(timeout);

            try
            {
                await process.WaitForExitAsync(linked.Token);
                return process.ExitCode;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Затянулась — гасим: брошенная команда регистрации жила бы
                // сама по себе, вне всякого надзора.
                try { process.Kill(entireProcessTree: true); }
                catch (Exception) { }

                return null;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}
