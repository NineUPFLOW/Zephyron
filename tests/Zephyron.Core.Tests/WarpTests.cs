using System.Diagnostics;
using System.Text.Json;
using Zephyron.Core.Rules;
using Zephyron.Proxy;
using Zephyron.Subscriptions;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>
/// Бесплатный WARP: один выход, MASQUE.
/// </summary>
/// <remarks>
/// Второй выход, по WireGuard, отсюда убран вместе со всей обвязкой —
/// заведением ключей, регистрацией в Cloudflare и хранением записи. Работать
/// он не мог: Cloudflare кладёт идентификатор записи в поле <c>reserved</c>
/// каждого пакета, а sing-box 1.14 убрал это поле из настройки пира вовсе.
/// Проверено на живой сети: рукопожатие проходит, данные не возвращаются
/// ни на одном из пяти портов.
/// </remarks>
public partial class WarpTests
{
    /// <summary>
    /// Выход WARP — SOCKS на движок aether: не в sing-box, как было, а на петле.
    /// Тег тот же, что раньше, — по нему работают выбор выхода и сторож.
    /// UDP нужен: движок несёт WARP-трафик целиком, включая дейтаграммы.
    /// </summary>
    [Fact]
    public void WarpExitIsSocksOnTheAetherEngine()
    {
        var outbound = Compile(Warp.MasqueServer())
            .GetProperty("outbounds").EnumerateArray()
            .First(o => o.GetProperty("tag").GetString() == Warp.MasqueTag);

        Assert.Equal("socks", outbound.GetProperty("type").GetString());
        Assert.Equal("127.0.0.1", outbound.GetProperty("server").GetString());
        Assert.Equal(SingBoxOptions.DefaultAetherSocksPort, outbound.GetProperty("server_port").GetInt32());
        Assert.Equal("5", outbound.GetProperty("version").GetString());
        Assert.Contains("udp", outbound.GetProperty("network").EnumerateArray().Select(n => n.GetString()));
    }

    /// <summary>
    /// Порт WARP-выхода — из проводки: при занятом умолчании сборка берёт
    /// свободный, и у движения и у надзора он один.
    /// </summary>
    [Fact]
    public void WarpExitPortFollowsTheWiring()
    {
        var outbound = Compile(new SingBoxOptions { AetherSocksPort = 21850 }, Warp.MasqueServer())
            .GetProperty("outbounds").EnumerateArray()
            .First(o => o.GetProperty("tag").GetString() == Warp.MasqueTag);

        Assert.Equal(21850, outbound.GetProperty("server_port").GetInt32());
    }

    /// <summary>
    /// Все способы подключения — один и тот же выход в конфиге: способ — это
    /// профиль запуска движка aether (AetherService.Arguments), и смена его
    /// перезапускает один движок, не пересобирая туннель.
    /// </summary>
    [Fact]
    public void EveryWaySharesOneWarpExit()
    {
        for (var way = 0; way < Warp.Ways.Count; way++)
        {
            var outbound = Compile(Warp.MasqueServer())
                .GetProperty("outbounds").EnumerateArray()
                .First(o => o.GetProperty("tag").GetString() == Warp.MasqueTag);

            Assert.Equal("socks", outbound.GetProperty("type").GetString());
            Assert.Equal(SingBoxOptions.DefaultAetherSocksPort, outbound.GetProperty("server_port").GetInt32());
        }
    }

    [Fact]
    public void The_way_is_remembered_and_garbage_means_the_first()
    {
        var path = Path.Combine(Path.GetTempPath(), $"zy-warp-way-{Guid.NewGuid():N}.txt");

        try
        {
            Assert.Equal(0, Warp.ReadWay(path));

            Warp.WriteWay(2, path);
            Assert.Equal(2, Warp.ReadWay(path));
            Assert.Equal("WireGuard", Warp.DescribeWay(2));
            Assert.Equal("MASQUE, HTTP/3 (QUIC)", Warp.DescribeWay(1));

            File.WriteAllText(path, "9");
            Assert.Equal(0, Warp.ReadWay(path));

            File.WriteAllText(path, "мусор");
            Assert.Equal(0, Warp.ReadWay(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Даже когда адрес выяснен заранее, в WARP-выход его подставлять нельзя:
    /// выход — SOCKS на петлю движка, и чужой адрес превратил бы его в выход
    /// на произвольный прокси.
    /// </summary>
    [Fact]
    public void ResolvedAddressIsNotPinnedIntoWarpExit()
    {
        var json = new SingBoxConfigCompiler()
            .CompileProbeConfig(Warp.MasqueServer(), 21080, null, "warn", "104.16.24.84");

        var outbound = JsonDocument.Parse(json).RootElement
            .GetProperty("outbounds").EnumerateArray()
            .First(o => o.GetProperty("tag").GetString() == "probe-out");

        Assert.Equal("127.0.0.1", outbound.GetProperty("server").GetString());
        Assert.Equal(SingBoxOptions.DefaultAetherSocksPort, outbound.GetProperty("server_port").GetInt32());
    }

    /// <summary>
    /// Кэш движка включается только вместе с MASQUE: в нём лежит учётная
    /// запись, которую движок заводит себе сам, и без кэша он регистрировался
    /// бы заново при каждом запуске.
    /// </summary>
    [Fact]
    public void EngineCacheAppearsOnlyWithMasque()
    {
        var withMasque = Compile(Warp.MasqueServer()).GetProperty("experimental");

        Assert.True(withMasque.TryGetProperty("cache_file", out var cache));
        Assert.True(cache.GetProperty("enabled").GetBoolean());

        // Учётной записи Cloudflare здесь больше нет: с 2.1 её ведёт движок
        // aether в своём рабочем каталоге. Кэш остаётся ради памяти
        // подставных адресов и выбора в селекторе.
        Assert.False(cache.TryGetProperty("store_masque_config", out _));

        // Полным путём, и это не придирка: относительный решается от текущего
        // каталога движка, где runtime может не существовать вовсе. Движок
        // его не создаёт, а падает на старте — вместе со всем туннелем.
        var path = cache.GetProperty("path").GetString()!;

        Assert.True(Path.IsPathFullyQualified(path), $"путь к кэшу не полный: {path}");
        Assert.True(Directory.Exists(Path.GetDirectoryName(path)), "каталог кэша не заведён");

        var withoutMasque = Compile(Ordinary()).GetProperty("experimental");

        Assert.False(withoutMasque.TryGetProperty("cache_file", out _));
    }

    /// <summary>
    /// Память подставных адресов включает кэш и без MASQUE — с полем
    /// <c>store_fakeip</c>, но без <c>store_masque_config</c>: учётной записи
    /// Cloudflare у подписки нет, и хранить там нечего.
    /// </summary>
    /// <remarks>
    /// Замер 20.10: после перезапуска движка github.com получал другой
    /// подставной адрес (198.18.0.7 → 198.18.0.5), а соединение на старый —
    /// отказ. Поле <c>store_fakeip</c> движок 1.14.3 принимает (проверка
    /// <c>sing-box check</c> в этом же тесте); <c>store_selected</c> он не
    /// знает — выбор в селекторе хранится всегда.
    /// </remarks>
    [Fact]
    public void FakeIpMemoryTurnsOnTheEngineCache()
    {
        var options = new SingBoxOptions { StoreFakeIp = true };

        var root = Compile(options, Ordinary());
        var cache = root.GetProperty("experimental").GetProperty("cache_file");

        Assert.True(cache.GetProperty("enabled").GetBoolean());
        Assert.True(cache.GetProperty("store_fakeip").GetBoolean());
        Assert.False(cache.TryGetProperty("store_masque_config", out _));
        Assert.True(Path.IsPathFullyQualified(cache.GetProperty("path").GetString()!));

        var (ok, said) = SingBoxCheck.Run(root.GetRawText());
        Assert.True(ok, said);

        // С WARP — то же поле: у движка туннеля записи Cloudflare больше нет,
        // кэш держит только таблицу адресов.
        var both = Compile(options, Warp.MasqueServer()).GetProperty("experimental").GetProperty("cache_file");

        Assert.True(both.GetProperty("store_fakeip").GetBoolean());
        Assert.False(both.TryGetProperty("store_masque_config", out _));
    }

    /// <summary>
    /// WARP — запасной выход: в селекторе он есть всегда, а в автоподборе —
    /// только когда живых серверов подписки нет.
    /// </summary>
    /// <remarks>
    /// Прежде он стоял в автоподборе наравне с ними, в расчёте, что они
    /// быстрее. Замер 23.09: одиночный запрос через WARP — 147 мс, через
    /// серверы подписки — 220–265, и автоподбор брал его. А под нагрузкой
    /// он держит одно-два соединения: Telegram висел на бесконечном
    /// подключении.
    /// </remarks>
    [Fact]
    public void WarpIsOnlyAReserveInAutoLatency()
    {
        var root = Compile(Ordinary(), Warp.MasqueServer());

        Assert.Contains(Warp.MasqueTag, Members(root, "auto"));
        Assert.Contains("NL", Members(root, "auto"));

        Assert.Equal(["NL"], Members(root, "auto-latency"));
    }

    /// <summary>
    /// Все серверы подписки отмечены мёртвыми — WARP в автоподбор всё равно не входит:
    /// на него переводит надзор (владелец, 08.11), а urltest остаётся над серверами VPN.
    /// </summary>
    [Fact]
    public void AllSubscriptionServersDeadKeepsWarpOutOfAutoLatency()
    {
        var root = Compile(new SingBoxOptions { DeadServerTags = new HashSet<string> { "NL" } },
            Ordinary(), Warp.MasqueServer());

        Assert.Equal(["NL"], Members(root, "auto-latency"));
        Assert.Contains(Warp.MasqueTag, Members(root, "auto"));
    }

    [Fact]
    public void FallbackWarpFollowsPathAndSubscription()
    {
        var withKeys = new AppSettings { SubscriptionUrl = "https://x.example/sub", WarpFallback = true };
        Assert.False(Warp.UsesFallback(withKeys with { WarpFallback = new AppSettings().WarpFallback }));

        Assert.True(Warp.UsesFallback(withKeys));
        Assert.False(Warp.UsesFallback(withKeys with { WarpFallback = false }));
        Assert.False(Warp.UsesFallback(withKeys with { WarpEnabled = true }));
        Assert.False(Warp.UsesFallback(new AppSettings()));

        Assert.Equal(["NL", Warp.MasqueTag], Warp.TunnelExits(withKeys, [Ordinary()]).Select(s => s.Tag));
        Assert.Equal(["NL"], Warp.TunnelExits(withKeys with { WarpFallback = false }, [Ordinary()]).Select(s => s.Tag));
        Assert.Equal([Warp.MasqueTag], Warp.TunnelExits(withKeys with { WarpEnabled = true }, [Ordinary()]).Select(s => s.Tag));
    }

    /// <summary>
    /// 08.11: WARP из своего файла (WireGuard) стоял в автоподборе наравне с VPN — прогрев надзора
    /// ставил его, и назад не возвращало. Запасной — запасной, чем бы ни был.
    /// </summary>
    [Fact]
    public void FileWarpIsOnlyAReserveInAutoLatency()
    {
        Assert.True(Warp.Parse("""
            [Interface]
            PrivateKey = AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=
            Address = 172.16.0.2

            [Peer]
            PublicKey = AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=
            AllowedIPs = 0.0.0.0/0
            Endpoint = 162.159.192.1:2408
            """, out var file, out _));

        var root = Compile(Ordinary(), file!);

        Assert.Equal(["NL"], Members(root, "auto-latency"));
        Assert.Contains(Warp.MasqueTag, Members(root, "auto"));

        // Путь WARP: он один — он и в автоподборе.
        Assert.Equal([Warp.MasqueTag], Members(Compile(file!), "auto-latency"));
    }

    /// <summary>Перебор по одному не ставит запасной WARP и закреплённого, порядок — по замерам.</summary>
    [Fact]
    public void PickOrderSkipsFallbackAndExcept()
    {
        var known = new Dictionary<string, double> { [Warp.MasqueTag] = 120, ["SE"] = 147, ["FI"] = 130 };

        Assert.Equal(["FI", "SE", "NEW"],
            Supervisor.SingBoxService.PickOrder(["SE", Warp.MasqueTag, "NEW", "FI"], known, except: null, fallback: Warp.MasqueTag));
        Assert.Equal(["SE", "NEW"],
            Supervisor.SingBoxService.PickOrder(["SE", Warp.MasqueTag, "NEW", "FI"], known, except: "FI", fallback: Warp.MasqueTag));

        // Без запасного (путь WARP) WARP — обычный участник.
        Assert.Equal([Warp.MasqueTag, "FI"],
            Supervisor.SingBoxService.PickOrder([Warp.MasqueTag, "FI"], known, except: null, fallback: null));
    }

    [Fact]
    public void ExitsOnlyEscalateToWarpOnceThenBypass()
    {
        Assert.True(TunnelBypass.GoesToWarp(BypassAction.Engage, hasWarp: true, onWarp: false));
        Assert.False(TunnelBypass.GoesToWarp(BypassAction.Engage, hasWarp: true, onWarp: true));
        Assert.False(TunnelBypass.GoesToWarp(BypassAction.Engage, hasWarp: false, onWarp: false));
        Assert.False(TunnelBypass.GoesToWarp(BypassAction.Release, hasWarp: true, onWarp: false));
    }

    /// <summary>
    /// «Только зарубежные»: WARP — домашний выход (замер 01.10: loc=RU, colo=DME),
    /// и запасным его не берут. Выбрать руками по-прежнему можно — селектор знает его.
    /// </summary>
    [Fact]
    public void ForeignExitsOnlyLeavesWarpOutOfAutoLatency()
    {
        var root = Compile(new SingBoxOptions { ForeignExitsOnly = true, DeadServerTags = new HashSet<string> { "NL" } },
            Ordinary(), Warp.MasqueServer());

        Assert.Equal(["NL"], Members(root, "auto-latency"));
        Assert.Contains(Warp.MasqueTag, Members(root, "auto"));

        // Не до пустоты: кроме WARP, выходов нет — он и остаётся.
        Assert.Equal([Warp.MasqueTag],
            Members(Compile(new SingBoxOptions { ForeignExitsOnly = true }, Warp.MasqueServer()), "auto-latency"));
    }

    /// <summary>Без подписки WARP и есть автоподбор.</summary>
    [Fact]
    public void WarpAloneFillsAutoLatency()
    {
        var root = Compile(Warp.MasqueServer());

        Assert.Equal([Warp.MasqueTag], Members(root, "auto-latency"));
    }

    private static List<string?> Members(JsonElement root, string group) =>
        root.GetProperty("outbounds").EnumerateArray()
            .First(o => o.GetProperty("tag").GetString() == group)
            .GetProperty("outbounds").EnumerateArray()
            .Select(m => m.GetString())
            .ToList();

    /// <summary>
    /// MASQUE не замеряется отдельным пробником, и это его свойство, а не
    /// сбой: запись движок держит в кэше работающего экземпляра, а файл занят
    /// им же. Меряет его сам движок через Clash API.
    /// </summary>
    [Fact]
    public void MasqueIsNotMeasurableByTheProbe()
    {
        Assert.False(Warp.MasqueServer().IsMeasurable);
        Assert.True(Warp.MasqueServer().IsSelfRegistering);
        Assert.True(Ordinary().IsMeasurable);
    }

    /// <summary>Выход ровно один, и ключей он не требует.</summary>
    [Fact]
    public void OnlyMasqueRemains()
    {
        Assert.Equal([Warp.MasqueTag], Warp.Exits().Select(s => s.Tag));
        Assert.Empty(Warp.MasqueServer().Credential);
    }

    /// <summary>
    /// Сквозная проверка настоящим движком. Пропускается, если его нет:
    /// в репозитории он не хранится.
    /// </summary>
    [Fact]
    public void ConfigWithWarpPassesSingBoxCheck()
    {
        var singBox = FindSingBox();
        if (singBox is null)
            return;

        var engine = RuleSetLoader.Load("""
            mode: selective
            rules:
              - match: domain
                value: "*.rutracker.org"
                mode: proxy
                server: "auto"
            """);

        var result = new SingBoxConfigCompiler().Compile(
            engine.RuleSet,
            [Ordinary(), Warp.MasqueServer()],
            new SingBoxOptions());

        var path = Path.Combine(Path.GetTempPath(), $"zephyron-warp-check-{Guid.NewGuid():N}.json");

        try
        {
            SingBoxConfigCompiler.WriteToFile(path, result.Json);

            var process = Process.Start(new ProcessStartInfo
            {
                FileName = singBox,
                ArgumentList = { "check", "-c", path },
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            })!;

            var stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();

            Assert.True(process.ExitCode == 0, $"sing-box check не пройден: {stderr}");
        }
        finally
        {
            File.Delete(path);
            File.Delete(SingBoxConfigCompiler.StampPathFor(path));
        }
    }

    private static ProxyServer Ordinary() => new()
    {
        Protocol = ProxyProtocol.Hysteria2,
        Tag = "NL",
        Host = "nl.example.com",
        Port = 4443,
        Credential = "PLACEHOLDER",
        Security = "tls",
    };

    private static ProxyServer Vless(string tag, string host = "203.0.113.5") => new()
    {
        Protocol = ProxyProtocol.Vless,
        Tag = tag,
        Host = host,
        Port = 443,
        Credential = "11111111-1111-1111-1111-111111111111",
    };

    /// <summary>
    /// Посредник WARP — скрытый выход за служебным входом: сам есть в конфиге,
    /// правило ведёт с входа warp-detour на него, а в селекторе, автоподборе
    /// и пулах его нет. Сам WARP-выход ничего об этом не знает — движок
    /// aether звонит через вход сам (--upstream, проводка).
    /// </summary>
    [Fact]
    public void DetourIsHiddenOutboundBehindTheWarpInbound()
    {
        var config = Compile(
            new SingBoxOptions { WarpDetour = Vless("🇪🇪 Эстония", "198.51.100.7"), Keys = EngineKeys.Generate() },
            Warp.MasqueServer());

        var outbounds = config.GetProperty("outbounds").EnumerateArray().ToList();
        var warp = outbounds.First(o => o.GetProperty("tag").GetString() == Warp.MasqueTag);

        // Выход WARP ничего о посреднике не знает: он — SOCKS на движок aether.
        Assert.False(warp.TryGetProperty("profile", out _));
        Assert.False(warp.TryGetProperty("detour", out _));

        var hidden = outbounds.Single(o => o.GetProperty("tag").GetString() == SingBoxOptions.WarpDetourTag);
        Assert.Equal("vless", hidden.GetProperty("type").GetString());
        Assert.Equal("198.51.100.7", hidden.GetProperty("server").GetString());

        foreach (var group in outbounds.Where(o => o.TryGetProperty("outbounds", out _)))
            Assert.DoesNotContain(group.GetProperty("outbounds").EnumerateArray(), m => m.GetString() == SingBoxOptions.WarpDetourTag);

        // Вход — только петля, с паролем служебных входов: он ведёт к чужому
        // серверу, и открытым отдавал бы его адрес перебору портов.
        var inbound = config.GetProperty("inbounds").EnumerateArray()
            .Single(i => i.GetProperty("tag").GetString() == SingBoxOptions.WarpDetourInboundTag);

        Assert.Equal("socks", inbound.GetProperty("type").GetString());
        Assert.Equal("127.0.0.1", inbound.GetProperty("listen").GetString());
        Assert.Equal(SingBoxOptions.DefaultAetherDetourPort, inbound.GetProperty("listen_port").GetInt32());

        // С паролем, как health-in: вход ведёт к чужому серверу.
        var users = inbound.GetProperty("users").EnumerateArray().ToList();
        Assert.Single(users);
        Assert.StartsWith("zy-", users[0].GetProperty("username").GetString());

        // Правило ведёт с входа на скрытый выход, мимо общих правил.
        var rule = config.GetProperty("route").GetProperty("rules").EnumerateArray()
            .Single(r => r.TryGetProperty("inbound", out _));

        Assert.Equal(SingBoxOptions.WarpDetourInboundTag, rule.GetProperty("inbound").EnumerateArray().First().GetString());
        Assert.Equal(SingBoxOptions.WarpDetourTag, rule.GetProperty("outbound").GetString());
    }

    /// <summary>
    /// Страна выбрана — конфиг тот же, что без неё: «весь туннель через
    /// посредника» решает движок aether своим <c>--upstream</c> (проводка),
    /// а не detour у WARP-выхода.
    /// </summary>
    [Fact]
    public void CountryLeavesConfigToTheEngineUpstream()
    {
        var config = Compile(
                new SingBoxOptions { WarpDetour = Vless("🇪🇪 Эстония"), WarpExitThroughDetour = true },
                Warp.MasqueServer())
            .GetProperty("outbounds").EnumerateArray()
            .First(o => o.GetProperty("tag").GetString() == Warp.MasqueTag);

        Assert.False(config.TryGetProperty("detour", out _));
        Assert.False(config.TryGetProperty("profile", out _));

        var estonia = Vless("🇪🇪 Эстония");
        Assert.True(Warp.ExitsThrough(new AppSettings { WarpCountryTag = "🇪🇪 эстония" }, estonia));
        Assert.False(Warp.ExitsThrough(new AppSettings(), estonia));
        Assert.False(Warp.ExitsThrough(new AppSettings { WarpCountryTag = "DE" }, estonia));
        Assert.False(Warp.ExitsThrough(new AppSettings { WarpCountryTag = "DE" }, null));
    }

    /// <summary>
    /// Соединения движка aether идут мимо TUN: иначе в полном перехвате они
    /// попадают в TUN и возвращаются в его же SOCKS-выход — петля.
    /// Правило стоит раньше перехвата DNS.
    /// </summary>
    [Fact]
    public void AetherBypassesTunnelToAvoidLoop()
    {
        var config = Compile(Warp.MasqueServer());
        var rules = config.GetProperty("route").GetProperty("rules").EnumerateArray().ToList();

        var bypass = rules.FindIndex(r =>
            r.TryGetProperty("process_name", out var names)
            && names.EnumerateArray().Any(n => n.GetString() == "aether.exe")
            && r.TryGetProperty("outbound", out var outbound)
            && outbound.GetString() == "direct");

        Assert.True(bypass >= 0, "нет правила process_name=aether.exe → direct");

        var hijack = rules.FindIndex(r =>
            r.TryGetProperty("protocol", out var p) && p.GetString() == "dns"
            && r.TryGetProperty("action", out var a) && a.GetString() == "hijack-dns");

        if (hijack >= 0)
            Assert.True(bypass < hijack, "правило aether.exe должно стоять раньше hijack-dns");
    }

    /// <summary>Без посредника конфиг прежний: ни скрытого выхода, ни служебного входа.</summary>
    [Fact]
    public void NoDetourLeavesConfigAsBefore()
    {
        var config = Compile(Warp.MasqueServer());

        var outbounds = config.GetProperty("outbounds").EnumerateArray().ToList();

        Assert.DoesNotContain(outbounds, o => o.GetProperty("tag").GetString() == SingBoxOptions.WarpDetourTag);
        Assert.DoesNotContain(config.GetProperty("inbounds").EnumerateArray(),
            i => i.GetProperty("tag").GetString() == SingBoxOptions.WarpDetourInboundTag);
    }

    /// <summary>Посредник без выхода WARP в конфиге никуда не попадает.</summary>
    [Fact]
    public void DetourWithoutMasqueIsIgnored()
    {
        var config = Compile(new SingBoxOptions { WarpDetour = Vless("DE") }, Vless("NL", "198.51.100.9"));

        var outbounds = config.GetProperty("outbounds").EnumerateArray().ToList();

        Assert.DoesNotContain(outbounds, o => o.GetProperty("tag").GetString() == SingBoxOptions.WarpDetourTag);
        Assert.DoesNotContain(config.GetProperty("inbounds").EnumerateArray(),
            i => i.GetProperty("tag").GetString() == SingBoxOptions.WarpDetourInboundTag);
    }

    /// <summary>Адрес посредника виден десинку так же, как адреса серверов туннеля.</summary>
    [Fact]
    public void DetourAddressIsListedAmongTunnelEndpoints()
    {
        var json = new SingBoxConfigCompiler().Compile(
            RuleSetLoader.Load("mode: selective\nrules: []\n").RuleSet,
            [Warp.MasqueServer()],
            new SingBoxOptions { WarpDetour = Vless("DE", "198.51.100.7") }).Json;

        var path = Path.Combine(Path.GetTempPath(), $"warp-detour-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);

        try
        {
            Assert.Contains(System.Net.IPAddress.Parse("198.51.100.7"), TunnelEndpoints.Read(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static readonly IReadOnlySet<string> NoDead = new HashSet<string>();
    private static readonly IReadOnlyDictionary<string, double> NoSpeed = new Dictionary<string, double>();

    [Fact]
    public void DetourPrefersCountryThenPinnedThenFastestAlive()
    {
        ProxyServer[] subs = [Vless("A"), Vless("B"), Vless("C")];
        var speed = new Dictionary<string, double> { ["A"] = 90, ["B"] = 40, ["C"] = 10 };
        var dead = new HashSet<string> { "C" };

        Assert.Equal("C", Warp.Detour(new AppSettings { WarpCountryTag = "C", PreferredServer = "B" }, subs, dead, speed)!.Tag);
        Assert.Equal("A", Warp.Detour(new AppSettings { PreferredServer = "a" }, subs, dead, speed)!.Tag);
        Assert.Equal("B", Warp.Detour(new AppSettings(), subs, dead, speed)!.Tag);
        Assert.Equal("A", Warp.Detour(new AppSettings(), subs, NoDead, new Dictionary<string, double> { ["A"] = 1 })!.Tag);
    }

    [Fact]
    public void DetourFallsBackToFirstFitWhenAllDeadAndSkipsUnfit()
    {
        var wireguard = Vless("WG") with { Protocol = ProxyProtocol.Wireguard };
        ProxyServer[] subs = [Warp.MasqueServer(), wireguard, Vless("A"), Vless("B")];

        Assert.Equal("A", Warp.Detour(new AppSettings(), subs, new HashSet<string> { "A", "B" }, NoSpeed)!.Tag);
        Assert.Null(Warp.Detour(new AppSettings(), [], NoDead, NoSpeed));
        Assert.Null(Warp.Detour(new AppSettings(), [Warp.MasqueServer()], NoDead, NoSpeed));

        // Сервер, выбранный страной, исчез из подписки, — берём общий порядок.
        Assert.Equal("A", Warp.Detour(new AppSettings { WarpCountryTag = "gone" }, subs, NoDead, NoSpeed)!.Tag);
    }

    [Fact]
    public void TraceVerdictComparesCountryAndNeedsWarp()
    {
        var ee = WarpTrace.Parse("fl=1\nip=203.0.113.7\nloc=ee\ncolo=TLL\nwarp=on\n");
        var plain = WarpTrace.Parse("loc=EE\nwarp=off\n");

        Assert.Equal(new WarpExit("EE", true, "TLL"), ee);
        Assert.Null(plain.Colo);
        Assert.Equal(WarpExitVerdict.Match, WarpTrace.Judge(ee, "EE"));
        Assert.Equal(WarpExitVerdict.Match, WarpTrace.Judge(ee, null));
        Assert.Equal(WarpExitVerdict.Mismatch, WarpTrace.Judge(ee, "DE"));
        Assert.Equal(WarpExitVerdict.Down, WarpTrace.Judge(plain, "EE"));
        Assert.Equal(WarpExitVerdict.Down, WarpTrace.Judge(null, null));
    }

    /// <summary>Порт носителя не подменяет основной WARP-выход: цепочка добавляет второй SOCKS.</summary>
    [Fact]
    public void CarrierPortDoesNotChangeWarpExitPort()
    {
        var outbound = Compile(new SingBoxOptions { AetherSocksPort = 21850, AetherCarrierPort = 1820 },
                Warp.MasqueServer())
            .GetProperty("outbounds").EnumerateArray()
            .First(o => o.GetProperty("tag").GetString() == Warp.MasqueTag);

        Assert.Equal(21850, outbound.GetProperty("server_port").GetInt32());
    }

    /// <summary>Режимы-носители: какие способы с ними совместимы и как сторож идёт дальше.</summary>
    [Fact]
    public void CarrierModesFilterCompatibleWaysAndAdvance()
    {
        Assert.Equal(Warp.CarrierDirect, Warp.NormalizeCarrier(null));
        Assert.Equal(Warp.CarrierDirect, Warp.NormalizeCarrier("неизвестный"));
        Assert.Equal(Warp.CarrierTor, Warp.NormalizeCarrier(" TOR "));
        Assert.Equal(Warp.CarrierPsiphon, Warp.NormalizeCarrier("Psiphon"));
        Assert.Equal(Warp.CarrierTorReverse, Warp.NormalizeCarrier("tor-reverse"));
        Assert.Equal(Warp.CarrierPsiphonReverse, Warp.NormalizeCarrier("psiphon-reverse"));

        Assert.True(Warp.IsReverseCarrier(Warp.CarrierTorReverse));
        Assert.True(Warp.IsReverseCarrier(Warp.CarrierPsiphonReverse));
        Assert.False(Warp.IsReverseCarrier(Warp.CarrierTor));
        Assert.False(Warp.IsReverseCarrier(Warp.CarrierDirect));

        Assert.True(Warp.IsChainCarrier(Warp.CarrierTor));
        Assert.True(Warp.IsChainCarrier(Warp.CarrierPsiphon));
        Assert.False(Warp.IsChainCarrier(Warp.CarrierTorReverse));
        Assert.False(Warp.IsChainCarrier(Warp.CarrierDirect));

        Assert.Equal("tor", Warp.CarrierKind(Warp.CarrierTor));
        Assert.Equal("tor", Warp.CarrierKind(Warp.CarrierTorReverse));
        Assert.Equal("psiphon", Warp.CarrierKind(Warp.CarrierPsiphon));
        Assert.Equal("psiphon", Warp.CarrierKind(Warp.CarrierPsiphonReverse));
        Assert.Null(Warp.CarrierKind(Warp.CarrierDirect));

        // Цепочка внутри WARP допустима на любом транспорте, reverse — только HTTP/2-профили.
        for (var i = 0; i < Warp.Ways.Count; i++)
        {
            Assert.True(Warp.CarrierCompatible(Warp.Ways[i], Warp.CarrierTor));
            Assert.True(Warp.CarrierCompatible(Warp.Ways[i], Warp.CarrierDirect));

            bool expected = Warp.Ways[i] is not (Warp.AetherProfile.WireGuard or Warp.AetherProfile.GoolClassic);
            Assert.Equal(expected, Warp.CarrierCompatible(Warp.Ways[i], Warp.CarrierTorReverse));
            Assert.Equal(expected, Warp.CarrierCompatible(Warp.Ways[i], Warp.CarrierPsiphonReverse));
        }

        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7], Warp.WaysFor(Warp.CarrierDirect));
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7], Warp.WaysFor(Warp.CarrierTor));
        Assert.Equal([0, 1, 3, 4, 6, 7], Warp.WaysFor(Warp.CarrierTorReverse));
        Assert.Equal([0, 1, 3, 4, 6, 7], Warp.WaysFor(Warp.CarrierPsiphonReverse));

        Assert.Equal(1, Warp.NextWay(0, Warp.CarrierTorReverse));
        Assert.Equal(3, Warp.NextWay(1, Warp.CarrierTorReverse));
        Assert.Equal(3, Warp.NextWay(2, Warp.CarrierTorReverse));
        Assert.Equal(6, Warp.NextWay(4, Warp.CarrierTorReverse));
        Assert.Equal(6, Warp.NextWay(5, Warp.CarrierTorReverse));
        Assert.Equal(0, Warp.NextWay(7, Warp.CarrierTorReverse));
        Assert.Equal(1, Warp.NextWay(0, Warp.CarrierDirect));
        Assert.Equal(0, Warp.NextWay(7, Warp.CarrierDirect));

        Assert.Equal(["NL", "GB", "FI", "US"], Warp.GoolCountries.Select(c => c.Code).ToArray());
        Assert.Contains(Warp.HandshakeRegion, c => c.Code == "DE");
        Assert.Equal(Warp.HandshakeRegion.Count, Warp.HandshakeRegion.Select(c => c.Code).Distinct().Count());
    }

    /// <summary>Настройка страны: сохраняется, а у старых настроек без поля — «как есть».</summary>
    [Fact]
    public void CountrySettingRoundTripsAndOldFilesReadAsNone()
    {
        var path = Path.Combine(Path.GetTempPath(), $"warp-country-{Guid.NewGuid():N}.json");

        try
        {
            new AppSettings { WarpEnabled = true, WarpCountryTag = "🇪🇪 Эстония" }.Save(path);
            Assert.Equal("🇪🇪 Эстония", AppSettings.Load(path).WarpCountryTag);

            File.WriteAllText(path, "{\"WarpEnabled\": true}");
            Assert.Null(AppSettings.Load(path).WarpCountryTag);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static JsonElement Compile(params ProxyServer[] servers) =>
        Compile(new SingBoxOptions(), servers);

    private static JsonElement Compile(SingBoxOptions options, params ProxyServer[] servers)
    {
        var engine = RuleSetLoader.Load("""
            mode: selective
            rules:
              - match: domain
                value: "*.rutracker.org"
                mode: proxy
                server: "auto"
            """);

        var result = new SingBoxConfigCompiler().Compile(engine.RuleSet, servers, options);

        return JsonDocument.Parse(result.Json).RootElement.Clone();
    }

    private static string? FindSingBox()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var tools = Path.Combine(directory.FullName, "tools");

            if (Directory.Exists(tools))
            {
                var found = Directory
                    .EnumerateFiles(tools, "sing-box.exe", SearchOption.AllDirectories)
                    .FirstOrDefault();

                if (found is not null)
                    return found;
            }

            directory = directory.Parent;
        }

        return null;
    }
}
