using System.Diagnostics;
using System.Globalization;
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

    public override IReadOnlyList<string> EngineProcessNames => ["aether.exe"];

    public override string? ValidatePrerequisites() =>
        File.Exists(_executablePath) ? null : $"aether не найден: {_executablePath}. Бесплатный WARP недоступен";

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

        var profile = ActiveProfile();

        if (AetherIdentity.HasValidFor(_workDir, profile)
            || _wiring.DetourPort is not { } detour || _wiring.ExitThroughDetour)
            return;

        // Записи для выбранного транспорта нет, а прямой путь к Cloudflare у
        // части провайдеров закрыт. Весь выход через посредника не выбран —
        // значит, регистрируем нужную запись (или пару записей gool/MM) через
        // него одной командой, а движок дальше звонит сам (при выбранной стране
        // --upstream стоит у запуска, и регистрация пройдёт через него без нас).
        await RegisterThroughDetourAsync(profile, detour, cancellationToken);
    }

    /// <summary>Профиль запуска: способ из warp-way.txt, у своего файла WARP — WireGuard.</summary>
    private static Warp.AetherProfile ActiveProfile()
    {
        if (Warp.FileServer() is not null)
            return Warp.Ways[Warp.WireGuardWay];

        return Warp.Ways[Math.Clamp(Warp.ReadWay(), 0, Warp.Ways.Count - 1)];
    }

    /// <summary>Регистрация записи (или пары) WARP через сервер подписки — одна команда и выход.</summary>
    private async Task RegisterThroughDetourAsync(Warp.AetherProfile profile, int detourPort, CancellationToken cancellationToken)
    {
        var upstream = Upstream(detourPort, EngineKeys.Current());
        var target = Warp.RegisterTarget(profile);

        Note($"записи {target} нет — регистрирую её через посредника подписки (127.0.0.1:{detourPort})");

        var code = await RunOnceAsync(["--register", target, "--upstream", upstream], TimeSpan.FromSeconds(120), cancellationToken);

        if (code is 0 && AetherIdentity.HasValidFor(_workDir, profile))
        {
            Note("запись WARP получена через посредника подписки");
            return;
        }

        // Неудача — не повод не запускаться: сеть могла измениться, и прямая
        // регистрация у движка своя. Пусть пробует сам, а честный отказ будет
        // виден по мёртвому выходу, как и прежде.
        Note(code is null
            ? "регистрация через посредника не дождалась ответа — движок зарегистрируется сам"
            : $"регистрация через посредника не вышла (код {code}) — движок зарегистрируется сам");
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

        foreach (var argument in Arguments(profile, settings, _wiring, !Zephyron.Core.Diagnostics.WindowsIpv6.Disabled(),
                     wgPeer: own is null ? null : $"{own.Host}:{own.Port}"))
            start.ArgumentList.Add(argument);

        foreach (var (key, value) in Environment(profile, settings))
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
    public static IReadOnlyList<string> Arguments(Warp.AetherProfile profile, AppSettings settings, AetherWiring wiring, bool ipv6, EngineKeys? keys = null, string? wgPeer = null)
    {
        var args = new List<string>
        {
            "--bind", $"127.0.0.1:{wiring.SocksPort}",
            "--log-level", LogLevel(settings),
        };

        bool tls = profile is Warp.AetherProfile.MasqueH2 or Warp.AetherProfile.MasqueH3
            or Warp.AetherProfile.GoolH2 or Warp.AetherProfile.GoolH3
            or Warp.AetherProfile.MimH2 or Warp.AetherProfile.MimH3;
        bool isWireGuard = profile == Warp.AetherProfile.WireGuard;
        bool isGool = profile is Warp.AetherProfile.GoolH2 or Warp.AetherProfile.GoolH3;
        bool isGoolClassic = profile == Warp.AetherProfile.GoolClassic;
        bool isMim = profile is Warp.AetherProfile.MimH2 or Warp.AetherProfile.MimH3;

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
        // выхода на вкладке (WarpCountryTag → Warp.ExitsThrough).
        string? upstream = null;
        if (wiring.ExitThroughDetour && wiring.DetourPort is { } detour)
        {
            upstream = Upstream(detour, keys ?? EngineKeys.Current());
        }
        else if (NonEmpty(settings.AetherUpstreamProxy) is { } custom && IsUpstreamUrl(custom))
        {
            upstream = custom;
        }

        // Прокси-посредник несёт только TCP, поэтому MASQUE через него идёт по
        // HTTP/2 (как в Se7en-Pro): QUIC поверх цепочки не поднять.
        bool wantsH3 = profile is Warp.AetherProfile.MasqueH3 or Warp.AetherProfile.GoolH3 or Warp.AetherProfile.MimH3;
        bool useH3 = wantsH3 && upstream is null;

        if (tls)
            args.Add(useH3 ? "--h3" : "--h2");

        // TLS-поверхность: 0 — без TLS (WireGuard, классический gool), 1 — HTTP/2, 2 — HTTP/3.
        int tlsSurface = !tls ? 0 : useH3 ? 2 : 1;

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

        // Край в стране (AetherExitLoc): движок держит туннель за ним, из
        // России выбирая страну вручную. Кода страны — две буквы.
        if (ExitLoc(settings) is { } loc)
        {
            args.Add("--exit-loc");
            args.Add(loc);

            if (settings.AetherExitLocSecs > 0)
            {
                args.Add("--exit-loc-secs");
                args.Add(Math.Clamp(settings.AetherExitLocSecs, 10, 3600).ToString(CultureInfo.InvariantCulture));
            }
        }

        if (Noize(settings) is { } noize)
        {
            args.Add("--noize");
            args.Add(noize);
        }

        args.Add(IpChoice(settings.AetherIpVersion, ipv6));

        // Разрез приветствия: у HTTP/2 (и на вызовах WARP API) — замена десинку
        // по секции «Cloudflare WARP API»; QUIC приветствия не видит.
        if (ShouldFragment(profile, settings))
        {
            args.Add("--fragment");
            args.Add("--fragment-size");
            args.Add(FragmentRange(settings.AetherFragmentSize, "16-32"));
            args.Add("--fragment-delay");
            args.Add(FragmentRange(settings.AetherFragmentDelay, "2-10"));
        }

        if (upstream is not null)
        {
            args.Add("--upstream");
            args.Add(upstream);
        }

        AddOptional(args, settings, tlsSurface, isGool);

        // Проверка дата-плоскости края: рукопожатие прошло — не значит,
        // что данные идут; движок сам перепроверяет край и меняет его.
        args.Add("--validate-secs");
        args.Add(ValidateSecs(settings).ToString(CultureInfo.InvariantCulture));

        if (settings.AetherStartupSecs > 0)
        {
            args.Add("--startup-secs");
            args.Add(Math.Clamp(settings.AetherStartupSecs, 5, 600).ToString(CultureInfo.InvariantCulture));
        }

        if (settings.AetherReconnectSecs > 0)
        {
            args.Add("--reconnect-secs");
            args.Add(Math.Clamp(settings.AetherReconnectSecs, 1, 600).ToString(CultureInfo.InvariantCulture));
        }

        // Полноценный WireGuard: клиентский идентификатор записи движок кладёт
        // в каждый пакет сам — то, чего sing-box не умел вовсе.
        if (isWireGuard)
        {
            args.Add("--keepalive");
            args.Add("5");
        }

        // Резолверы движка: свои — как у туннеля, чужие — родные Cloudflare.
        args.Add("--dns");
        args.Add(DnsField(settings));

        // Кэш последних рабочих краёв (AetherCacheEdges): без него каждый
        // запуск — новый скан.
        args.Add(settings.AetherCacheEdges ? "--quick-reconnect" : "--no-quick-reconnect");

        return args;
    }

    /// <summary>
    /// Переменные окружения движка: MTU, срок проверки дата-плоскости, профиль
    /// ресурсов и статистика (в v2.5.0 у MTU и части настроек только они).
    /// </summary>
    public static IReadOnlyDictionary<string, string> Environment(Warp.AetherProfile profile, AppSettings settings)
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

        return env;
    }

    /// <summary>Дополнительные флаги по TLS-поверхности: ECH, SNI, handshake-via, NAT64, TLS и ALPS.</summary>
    private static void AddOptional(List<string> args, AppSettings settings, int tlsSurface, bool isGool)
    {
        if (settings.AetherEch && tlsSurface != 0)
        {
            args.Add("--ech");
            args.Add("auto");

            if (NonEmpty(settings.AetherEchDns) is { } echDns)
            {
                args.Add("--ech-dns");
                args.Add(echDns);
            }

            if (NonEmpty(settings.AetherEchDomain) is { } echDomain)
            {
                args.Add("--ech-domain");
                args.Add(echDomain);
            }
        }

        if (tlsSurface != 0 && NonEmpty(settings.AetherMasqueSni) is { } sni)
        {
            args.Add("--masque-sni");
            args.Add(sni);
        }

        // Помощник рукопожатия — только у HTTP/3: двухбуквенная страна идёт
        // кодом, URL прокси — как записан. С -6 несовместим (справка aether).
        bool ipv6Only = settings.AetherIpVersion?.Trim().ToLowerInvariant() is "6" or "v6" or "ipv6";
        if (tlsSurface == 2 && !ipv6Only && NonEmpty(settings.AetherHandshakeVia) is { } via)
        {
            args.Add("--handshake-via");
            args.Add(via.Contains("://", StringComparison.Ordinal) ? via : via.ToUpperInvariant());
        }

        if (isGool && NonEmpty(settings.AetherGoolNat64) is { } nat64)
        {
            args.Add("--nat64");
            args.Add(Nat64Choice(nat64));
        }

        if (settings.AetherTlsVerify)
            args.Add("--tls-verify");

        if (tlsSurface == 0)
            return;

        if (tlsSurface == 1 && NonEmpty(settings.AetherTlsCiphers) is { } tls12Ciphers)
        {
            args.Add("--tls-ciphers");
            args.Add(tls12Ciphers);
        }

        if (NonEmpty(settings.AetherTls13Ciphers) is { } tls13Ciphers)
        {
            args.Add("--tls13-ciphers");
            args.Add(tls13Ciphers);
        }

        if (tlsSurface == 1 && NonEmpty(settings.AetherTlsGroups) is { } groups)
        {
            args.Add("--tls-groups");
            args.Add(groups);
        }

        if (NonEmpty(settings.AetherTlsKeyShares) is { } shares)
        {
            args.Add("--tls-key-shares");
            args.Add(shares);
        }

        if (NonEmpty(settings.AetherTlsSigalgs) is { } sigalgs)
        {
            args.Add("--tls-sigalgs");
            args.Add(sigalgs);
        }

        var alps = settings.AetherTlsAlps?.Trim().ToLowerInvariant();
        if (alps is "new" or "old")
        {
            args.Add("--tls-alps");
            args.Add(alps);
        }

        if (settings.AetherDisableGrease) args.Add("--disable-grease");
        if (settings.AetherDisableOcspStapling) args.Add("--disable-ocsp-stapling");
        if (settings.AetherDisableSct) args.Add("--disable-sct");
        if (settings.AetherDisableSessionTicket) args.Add("--disable-session-ticket");
        if (settings.AetherDisableExtensionPermutation) args.Add("--disable-extension-permutation");
        if (settings.AetherEnableEchGrease) args.Add("--enable-ech-grease");
    }

    /// <summary>Режим скана из настроек; незнакомое слово — турбо, как было первой фазой.</summary>
    private static string ScanMode(AppSettings settings)
    {
        var mode = settings.AetherScanMode?.Trim().ToLowerInvariant();

        return mode is "turbo" or "balanced" or "thorough" or "verified" or "ironclad" ? mode : "turbo";
    }

    /// <summary>Код страны для края Cloudflare; всё, кроме двух букв, — нет.</summary>
    private static string? ExitLoc(AppSettings settings)
    {
        var loc = settings.AetherExitLoc?.Trim().ToUpperInvariant();

        return loc is { Length: 2 } && loc.All(char.IsLetter) ? loc : null;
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

    private static string Nat64Choice(string value)
    {
        var nat64 = value.Trim();

        if (nat64.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return "auto";

        if (nat64.Equals("off", StringComparison.OrdinalIgnoreCase))
            return "off";

        return nat64.Contains('/') ? nat64 : nat64.ToUpperInvariant();
    }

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
