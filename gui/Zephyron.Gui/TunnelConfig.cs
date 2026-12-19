using System.IO;
using Zephyron.Core;
using Zephyron.Core.Rules;
using Zephyron.Proxy;
using Zephyron.Subscriptions;
using Zephyron.Supervisor;
using Zephyron.Zapret;

namespace Zephyron.Gui;

/// <summary>Чем закончилась сборка конфига.</summary>
internal sealed record BuildOutcome(bool Ok, string Message, string? Warning = null);

/// <summary>
/// Собирает конфиг туннеля из настроек, правил и подписки.
/// </summary>
/// <remarks>
/// <para>
/// Без этого окно было несамостоятельным не в смысле удобности, а буквально:
/// оно запускало движки с тем <c>runtime\singbox.json</c>, который лежал на
/// диске, и смена сервера, правки маршрутов и переключение режима доходили
/// до туннеля только после того, как конфиг соберёт консоль. Настройка при
/// этом показывалась новая — расходилось только поведение.
/// </para>
/// <para>
/// Прежде повторяло то, что консольное меню делало перед запуском;
/// консоль удалена 23.09, и эта сборка — единственная.
/// </para>
/// </remarks>
internal static class TunnelConfig
{
    /// <summary>Наш пресет по умолчанию — запас для рецептов, названных по секциям другого пресета.</summary>
    private static readonly Lazy<ZapretPreset?> DefaultPreset = new(() =>
    {
        try
        {
            return ZapretPaths.FindPreset(AppSettings.DefaultPresetName) is { } path ? new PresetReader().Load(path) : null;
        }
        catch (Exception)
        {
            return null;
        }
    });

    public static async Task<BuildOutcome> BuildAsync(
        AppSettings settings,
        CancellationToken cancellationToken)
    {
        // Выхода нет вовсе — ни подписки, ни WARP. Дальше идти незачем:
        // конфиг вышел бы с пустой группой выходов, и движок держал бы TUN,
        // не умея никуда доставить.
        //
        // Смотрим на оба источника, а не на одну ссылку: WARP заведён ровно
        // затем, чтобы работать без подписки, и прежде он в одиночку
        // не поднимался — отказ приходил раньше, чем кто-либо смотрел
        // на выключатель.
        if (!settings.HasTunnelExit)
        {
            return new BuildOutcome(false,
                "Нет ни подписки, ни WARP: заворачивать трафик некуда. "
                + "Добавьте ссылку в разделе «VPN» или включите там бесплатный WARP.");
        }

        try
        {
            var requestedDns = settings;
            var routerDns = RouterDnsConnection.Resolve(settings);
            settings = routerDns.Settings;
            if (routerDns.Warning is not null) Journal.Write("DNS", routerDns.Warning);
            var (ruleSet, zapretRoot) = LoadRules(settings);

            // WARP и подписки — одно из двух (владелец, 01.10; Warp.TunnelExits).
            // При включённом WARP подписки на паузе как путь, но серверы читаем
            // и тогда: через один из них MASQUE регистрируется и выходит
            // в выбранной стране (Warp.Detour).
            IReadOnlyList<ProxyServer> fromSubscription = [];
            int sourceCount = 0, keyCount = 0, reserved = 0;
            IReadOnlyList<PoolPart> deferred = [];

            // Пул (0.9.0): серверы всех подписок в работе, а не одной
            // действующей. Указатель из настроек — на случай, когда список
            // подписок пуст, а ссылку поставила консоль.
            var book = SubscriptionBook.Load();

            // Имена подписок — из них самих (владелец 09.12): здесь, перед сборкой, чтобы метки
            // серверов («Швеция · 1») сменились в настройках и в движке разом.
            var renamed = book.LoadFailed
                ? []
                : book.NameFromSubscriptions(url => SubscriptionPool.Kept(url) is { } kept ? kept.Info.Title ?? string.Empty : null);

            if (renamed.Count > 0)
            {
                book.Save();
                var stored = AppSettings.Load(AppSettings.DefaultPath);

                foreach (var (old, now) in renamed)
                {
                    stored = stored.RenameLabel(old, now);
                    settings = settings.RenameLabel(old, now);
                    Journal.Write("подписка", $"«{old}» теперь «{now}» — имя из самой подписки");
                }

                stored.Save(AppSettings.DefaultPath);
            }

            var sources = book.Pool
                .Select(e => new PoolSource(e.Name, e.Url))
                .ToList();

            if (sources.Count == 0 && !string.IsNullOrWhiteSpace(settings.SubscriptionUrl))
                sources.Add(new PoolSource("Основная", settings.SubscriptionUrl));

            // Отдельные ключи — последним источником пула (0.9.0). Панели
            // с запасом моложе суток запуск не ждёт — их спросят после
            // (SubscriptionPool.StartFromReserveFor, SubscriptionRecheck).
            var pool = await SubscriptionPool.BuildAsync(sources, cancellationToken, keys: book.PoolKeys, deferPanels: true);
            deferred = pool.Parts.Where(p => p.Deferred).ToList();
            fromSubscription = pool.Servers;
            sourceCount = sources.Count;
            keyCount = book.PoolKeys.Count;
            reserved = pool.Parts.Count(p => p.FromReserve);

            // Подписки были, а серверов нет ни от одной, и запаса тоже:
            // собирать не из чего, и сказать надо, почему. Имена подписок,
            // не ссылки: ссылка — пароль.
            // При WARP это не помеха: он работает и без посредника.
            if (!settings.WarpEnabled && (sources.Count > 0 || book.PoolKeys.Count > 0) && fromSubscription.Count == 0)
            {
                return new BuildOutcome(false, "Конфиг не создан: ни подписки, ни ключи не дали серверов: "
                    + string.Join("; ", pool.Parts.Select(p => $"«{p.Source.Name}» — {p.Error ?? "пусто"}")) + ".");
            }

            // Что поставщик сказал заголовками (15.10): перенёс подписку —
            // ссылка в книге новая; срок кончается — напомнить, раз в сутки.
            foreach (var part in pool.Parts.Where(p => p.Info is not null))
            {
                SubscriptionBook.Follow(book, part.Source.Url, part.Info!.NewUrl);
                SubscriptionNotices.RemindExpiry(part.Source.Name, part.Source.Url, part.Info);
            }

            // Кто пришёл из запаса — в журнал: без этого «сервер из вчерашнего
            // списка» было бы нечем объяснить.
            foreach (var part in pool.Parts.Where(p => p.FromReserve || p.Error is not null))
            {
                Journal.Write("подписка", part.FromReserve
                    ? $"«{part.Source.Name}» не ответила{(PhysicalNetwork.Up() ? "" : $" ({PhysicalNetwork.Offline})")} — "
                        + $"серверы из запаса от {part.ReserveAt:dd.MM HH:mm}"
                    : $"«{part.Source.Name}» не прочиталась и запаса нет: {part.Error}");
            }

            foreach (var part in deferred)
            {
                Journal.Write("подписка",
                    $"«{part.Source.Name}»: запуск из запаса от {part.ReserveAt:dd.MM HH:mm}, панель спрошу после запуска");
            }

            var servers = Warp.TunnelExits(settings, fromSubscription);

            var capture = AddressListReader.Expand(ruleSet.CaptureEntries, zapretRoot, out _);

            // hosts бьёт любой резолв, включая наш: прибитый там домен
            // не получит fakeip и уйдёт мимо туннеля, сколько бы правил
            // на него ни стояло.
            var pinned = HostsFile.CollectPinnedProxy(ruleSet, out _);

            var addresses = AddressOverrides.Merge(new Dictionary<string, string>(), AddressOverrides.Load());

            // Кто из серверов заведомо мёртв — по нашим же замерам. Сборка
            // в сеть не ходит и судить о живости не может, поэтому список
            // приносим ей мы.
            var options = new SingBoxOptions();
            var dead = ServerHealthCache.Load().Dead(options.DeadAfterFailures);

            // Посредник для MASQUE: только при включённом WARP и только из подписки.
            var warpDetour = settings.WarpEnabled
                ? Warp.Detour(settings, fromSubscription, dead.ToHashSet(StringComparer.Ordinal),
                    ServerHealthCache.Load().Latencies())
                : null;

            // Без посредника движок регистрирует WARP напрямую, а штатные адреса API
            // у части провайдеров закрыты: прибиваем имя к узлу, который отвечает.

            // Сервер не выбрасывается из конфига из-за неудачного замера (владелец 30.11):
            // замер мог ошибиться — подписка владельца работала в другом клиенте,
            // пока наш пробник считал её мёртвой, — и рабочие серверы пропадали из списка
            // движка. Мёртвые по замерам идут в DeadServerTags: движок их держит,
            // и удачный замер возвращает их сам.

            // Охват TUN следует за десинком, а не за настройкой, и это
            // исправление 21.09.
            //
            // «Только прокси» заведено ради сосуществования с winws2: TUN
            // забирает один диапазон fakeip, и WinDivert видит исходные
            // потоки приложений, а не переоткрытые сокетом sing-box. Пока
            // десинк работает, это необходимо.
            //
            // Без десинка защищать нечего, а режим «всё через туннель» такая
            // настройка ломает начисто: route_address у TUN остаётся списком
            // из fakeip и десятка адресов, ютуб со своим настоящим адресом
            // Google в туннель не попадает вовсе и уходит напрямую. Владелец
            // это и увидел: «на режиме только туннель не работает ютуб» —
            // и был прав, назвав следствие: выключение winws2 оказалось
            // единственным, что режим делал.
            //
            // С 23.09 — по TunnelTakesAll: при игнорируемых исключениях
            // туннель забирает всё и при включённом выключателе десинка.
            //
            // С 29.09 — и не при программе, которую правила ведут в туннель
            // (RuleSet.RoutesProgramIntoTunnel, обсуждение №10): её трафик
            // идёт на адреса, которых в выборочном перехвате нет.
            //
            // С 01.10 по 11.10 полный перехват ради программы не включался
            // при десинке (владелец: весь трафик через движок ломал голос
            // Discord). Но из-за этого правило программы при десинке не работало
            // вовсе, и его сняли (ProgramRulesOff, 04.10). Двойной проход
            // с тех пор закрыт адресами TUN (TunnelCapture), поэтому с 11.10
            // ForcesFullCapture снова верен и при десинке: правило программы
            // заводит её в туннель, как и обещано.
            bool byProgram = ProgramCapture.ForcesFullCapture(ruleSet, settings.NeedsDesync);
            bool narrow = !settings.Engines.TunnelTakesAll && settings.ProxyOnly && !byProgram;

            // Полный перехват только ради программы — игры с маршрутом мимо VPN
            // выводятся из туннеля и идут так же, как без этого правила
            // (ProgramCapture, 30.09). Выбранный человеком режим «всё через
            // туннель» не трогаем: там туннель забирает всё по его решению.
            bool forcedByProgram = !settings.Engines.TunnelTakesAll && settings.ProxyOnly && byProgram;

            var keptOut = forcedByProgram
                ? AddressListReader.Expand(ProgramCapture.KeepOut(ruleSet), zapretRoot, out _)
                : [];

            // Служебные порты движка: занятый или зарезервированный Windows (Hyper-V, WinNAT —
            // «отказано в доступе») меняется на свободный, иначе движок не поднимется вовсе.
            int[] busy = [settings.LocalProxyPort, settings.TelegramProxyPort];
            int clashPort = EnginePorts.Pick(TunnelStatus.DefaultClashPort, settings.ProxyConfigPath, busy);
            int healthPort = EnginePorts.Pick(SingBoxOptions.DefaultHealthPort, settings.ProxyConfigPath, [.. busy, clashPort]);

            // Порты движка aether — тем же порядком, что служебные порты sing-box:
            // занятый или зарезервированный Hyper-V/WinNAT сместится, и оба
            // значения уйдут сразу в два места — в конфиг и в проводку движка
            // (AetherWiring), так что разойтись они не могут.
            int aetherSocksPort = EnginePorts.Pick(SingBoxOptions.DefaultAetherSocksPort, settings.ProxyConfigPath, [.. busy, clashPort, healthPort]);
            int aetherDetourPort = EnginePorts.Pick(SingBoxOptions.DefaultAetherDetourPort, settings.ProxyConfigPath, [.. busy, clashPort, healthPort, aetherSocksPort]);
            int aetherCarrierPort = EnginePorts.Pick(AetherService.PreferredCarrierPort(settings), settings.ProxyConfigPath,
                [.. busy, clashPort, healthPort, aetherSocksPort, aetherDetourPort]);

            // Имена серверов с молчащими адресами — сразу на отвечающий (ServerReach, 09.12).
            var live = await ServerReach.LiveAsync(servers, TimeSpan.FromSeconds(1.5), cancellationToken);

            if (live.Count > 0)
                Journal.Write("движки", $"у серверов есть молчащие адреса, взяты отвечающие: {string.Join(", ", live.Keys)}");

            var engineOptions = new SingBoxOptions
            {
                // Подсеть, не занятая чужими адаптерами (Hyper-V берёт случайную из 172.16/12, отчёт 13.12).
                TunAddress = TunSubnet.Pick(),
                LiveServerAddresses = live,
                Scope = narrow ? TunnelScope.ProxyOnly : TunnelScope.Everything,
                Ipv6 = !Zephyron.Core.Diagnostics.WindowsIpv6.Disabled(),
                DnsServerAddresses = narrow ? SystemResolvers.Discover() : Array.Empty<string>(),
                DnsServer = settings.UseRouterDns ? settings.RouterDnsAddress
                    : settings.DnsCryptActive is not null ? DnsCrypt.Address : settings.DnsServer,
                DnsServerType = settings.UseRouterDns || settings.DnsCryptActive is not null ? "udp" : "https",
                DnsServerPort = settings.DnsCryptActive is not null ? DnsCrypt.Port : null,
                DnsCrypt = settings.DnsCryptActive is not null,
                RouterDns = settings.UseRouterDns,
                RouterDnsInterface = routerDns.Interface?.Name,

                // Имя сертификата и путь — у провайдера из списка выбора.
                // Адрес, вписанный руками, идёт как прежде: без имени.
                DnsServerName = DnsSurvey.ByAddress(settings.DnsServer)?.TlsName,
                DnsServerPath = DnsSurvey.ByAddress(settings.DnsServer)?.DohPath,
                DnsThroughTunnel = !settings.UseRouterDns && settings.DnsCryptActive is null && settings.DnsVia == DnsRoute.Tunnel,
                DnsViaAuto = !settings.UseRouterDns && settings.DnsCryptActive is null && settings.DnsVia == DnsRoute.Auto,

                // Выбранный резолвер замолчит — надзор переведёт имена на запасной
                // (25.10: умер Comss DNS, и при «напрямую» висело всё).
                DnsSpare = DnsSpare.For(settings.DnsServer),

                // Все подписки из книги, а не одна действующая: переключаются
                // на другую как раз тогда, когда выход текущей лёг.
                PanelHosts = SubscriptionHosts.From(
                    [settings.SubscriptionUrl, .. SubscriptionBook.Load().Entries.Select(e => e.Url)]),
                PreferredServerTag = Warp.PreferredExit(settings),
                WarpDetour = warpDetour,
                WarpExitThroughDetour = Warp.ExitsThrough(settings, warpDetour),
                AetherSocksPort = aetherSocksPort,
                AetherDetourPort = aetherDetourPort,
                AetherCarrierPort = aetherCarrierPort,

                // Без «Selective Routing» и при WARP пулов нет — их маршруты
                // идут в пул по умолчанию.
                Pools = settings.EnginePools,

                // «Игнорировать исключения» сюда больше не передаётся:
                // с 23.09 она отменяет все прямые правила, а не одно
                // российское, и делает это режимом — ProxyStrict, где
                // правил нет вовсе. См. EngineChoice.Mode.
                ForeignExitsOnly = settings.ForeignExitsOnly,

                // Вход проверки — всегда, а не только под «Проверку прохода
                // трафика». Через него же идут замер скорости через туннель
                // и проверка блокировок через туннель, а проверка прохода
                // по умолчанию выключена. До 0.10.3 у большинства замер
                // «через туннель» падал с «конечный компьютер отверг запрос»
                // (жалоба 01.10): стучаться было не во что. Стучится ли
                // в него сам супервизор, решает по-прежнему VerifyTraffic
                // (SupervisorHost), — лишний вход ему не мешает.
                HealthInbound = true,
                HealthPort = healthPort,
                ClashApiListen = $"127.0.0.1:{clashPort}",

                // Новые пароли служебных входов на каждую сборку: окно, zy
                // и сторож читают их из этого же конфига (EngineKeys.Current).
                Keys = EngineKeys.Generate(),

                CaptureAddresses = capture,
                DesyncAddresses = keptOut,
                PinnedProxyAddresses = pinned.Addresses,
                PinnedProxyNames = pinned.Names,
                AddressOverrides = addresses,

                // Мёртвые — мимо автоподбора, но в селекторе остаются:
                // закрепить такой сервер руками законное желание, он мог
                // подняться между нашими замерами.
                // И убранные человеком, и отвечающие через раз (ServerHealth.Flaky):
                // в селекторе они остаются, выбрать руками можно, а автоподбор
                // на них не садится.
                //
                // Мигающие — по выключателю «Сначала стабильные» (01.10), по
                // умолчанию включённому: с 29.09 они выводились всегда.
                DeadServerTags = dead
                    .Concat(settings.AutoPickExcluded)
                    .Concat(settings.StableFirst ? ServerHealthCache.Load().Flaky() : [])
                    .ToHashSet(StringComparer.Ordinal),

                // Проверка серверов — как настроил человек (AppSettings).
                LatencyTestInterval = $"{Math.Max(1, settings.FullCheckMinutes)}m",

                // Адрес проверки — один на всех (Ping, 07.10): прежде автоподбор
                // движка ходил на https://www.gstatic.com, а сторож и замер вкладки —
                // на http://cp.cloudflare.com.
                LatencyTestUrl = Ping.UrlOf(settings),
                TlsFragment = settings.TlsFragment,
                StoreFakeIp = settings.FakeIpMemory,
                AutoPickPerEntry = Math.Max(0, settings.AutoPickPerEntry),
                KnownLatency = ServerHealthCache.Load().Latencies(),
            };

            var result = new SingBoxConfigCompiler().Compile(ruleSet, servers, engineOptions);

            SingBoxConfigCompiler.WriteToFile(settings.ProxyConfigPath, result.Json);
            RouterDnsBuildState.Save(settings.ProxyConfigPath, requestedDns, routerDns.Warning);

            // Проводка движка aether — рядом с конфигом, той же сборкой: порт его
            // SOCKS, порт посредника (null — посредника в конфиге нет) и весь ли
            // выход идёт через него. Надзор читает файл на каждом старте движка.
            AetherWiring.Save(AetherWiring.DefaultPath, new AetherWiring(
                engineOptions.AetherSocksPort,
                SingBoxConfigCompiler.WarpDetourWired(engineOptions, servers) ? engineOptions.AetherDetourPort : null,
                engineOptions.WarpExitThroughDetour,
                engineOptions.AetherCarrierPort));

            var note = settings.WarpEnabled
                ? "Конфиг создан: туннель через WARP, подписки приостановлены"
                : $"Конфиг собран: {result.UsedServers.Count} серверов"
                    + (sourceCount > 1 ? $" из {sourceCount} подписок" : string.Empty)
                    + (keyCount > 0 ? $" и {keyCount} ключей" : string.Empty);

            if (reserved > 0)
                note += $", {reserved} из запаса — " + (PhysicalNetwork.Up() ? "панель молчит" : "сеть недоступна");

            // Про молчащих говорим вслух: иначе почему сервер не открывает сайты, не видно нигде.
            if (dead.Count > 0)
                note += $", {dead.Count} не ответили на замер";

            if (result.SkippedServers.Count > 0)
                note += $", {result.SkippedServers.Count} пропущено";

            // Не ждём: запуск идёт следом и не должен стоять за панелью.
            if (deferred.Count > 0)
                _ = SubscriptionRecheck.RunAsync(deferred);

            return new BuildOutcome(true, note + ".", routerDns.Warning);
        }
        catch (Exception ex)
        {
            return new BuildOutcome(false, "Конфиг не создан: " + ex.GetBaseException().Message);
        }
    }

    /// <summary>
    /// Собирает конфиг движка, который при одном десинке только отвечает на DNS.
    /// </summary>
    /// <remarks>
    /// Когда — <see cref="AppSettings.NeedsDnsEngine"/>, как — <see cref="DnsEngine"/>.
    /// Пишется в тот же файл, что конфиг туннеля: при одном десинке тот
    /// не нужен, а следующий запуск с туннелем соберёт его заново.
    /// </remarks>
    public static BuildOutcome BuildDnsOnly(AppSettings settings)
    {
        try
        {
            var requestedDns = settings;
            var routerDns = RouterDnsConnection.Resolve(settings);
            settings = routerDns.Settings;
            if (routerDns.Warning is not null) Journal.Write("DNS", routerDns.Warning);
            var resolvers = SystemResolvers.Discover();

            // Без адресов резолверов движку нечего ловить: TUN поднялся бы
            // впустую, а Windows спрашивала бы мимо него.
            if (resolvers.Count == 0)
                return new BuildOutcome(false, "DNS через движок не поднят: резолверы Windows не нашлись.");

            var addresses = AddressOverrides.Merge(new Dictionary<string, string>(), AddressOverrides.Load());
            int clashPort = EnginePorts.Pick(TunnelStatus.DefaultClashPort, settings.ProxyConfigPath, [settings.LocalProxyPort, settings.TelegramProxyPort]);
            var result = DnsEngine.Compile(settings, resolvers, addresses, EngineKeys.Generate(), routerDns.Interface?.Name, $"127.0.0.1:{clashPort}");

            SingBoxConfigCompiler.WriteToFile(settings.ProxyConfigPath, result.Json);
            RouterDnsBuildState.Save(settings.ProxyConfigPath, requestedDns, routerDns.Warning);

            return new BuildOutcome(true, settings.UseRouterDns
                ? $"DNS через движок: UDP/53 к роутеру {settings.RouterDnsAddress} через LAN."
                : $"DNS через движок: запросы Windows к {string.Join(", ", resolvers)} уходят на {settings.DnsServer} по DoH.", routerDns.Warning);
        }
        catch (Exception ex)
        {
            return new BuildOutcome(false, "DNS через движок не запущен: " + ex.GetBaseException().Message);
        }
    }

    /// <summary>Правила так, как их увидят движки, — общим кодом с zy.</summary>
    private static (RuleSet RuleSet, string? ZapretRoot) LoadRules(AppSettings settings)
    {
        var (engine, zapretRoot) = RuleSetExpander.LoadFor(settings);

        return (engine.RuleSet, zapretRoot);
    }

    /// <summary>
    /// Пишет winws2 его списки: исключения и свои рецепты.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Отдельно от сборки конфига туннеля, и это исправление 23.09 (issue #1).
    /// Прежде списки писались внутри <see cref="BuildAsync"/>, а её зовут
    /// только при поднимаемом туннеле. С одним десинком winws2 получал
    /// вчерашний список исключений или никакого: «напрямую» у Twitch
    /// до него не доходило, и перезапуск ничего не менял.
    /// </para>
    /// <para>
    /// Имена, которые десинку трогать нельзя: прибитые в hosts и поставленные
    /// на «напрямую», а с туннелем — ещё и «через VPN» (с 07.11 без туннеля
    /// такие имена идут напрямую и получают десинк). Пин — выбранный руками
    /// адрес, а десинк судит по имени и про подмену не знает: он применяет
    /// к постороннему узлу рецепт, выверенный на настоящей сети доставки,
    /// и рвёт рукопожатие. Кроме пинов на адрес самого сервиса — у них
    /// пометка HostsEditor.DesyncMark, и десинк им нужен (замер 06.10).
    /// </para>
    /// <para>
    /// Домен регистрации WARP сюда НЕ добавляется, и это решение по замеру,
    /// а не недосмотр: без десинка его рукопожатие не проходит вовсе.
    /// См. Warp.RegistrationHost.
    /// </para>
    /// </remarks>
    public static BuildOutcome WriteDesyncLists(AppSettings settings)
    {
        try
        {
            var (ruleSet, zapretRoot) = LoadRules(settings);

            // Туннель считается поднятым, только если он вправду поднимется:
            // выключатель без выхода TUN не даёт, и «через VPN» тогда тоже
            // идёт напрямую.
            var described = HostsFile.DescribeDesyncExclusions(ruleSet, tunnelUp: settings.NeedsProxy);
            var excluded = described.Select(each => each.Name).ToList();

            WinwsCommandLine.WriteExcludeList(excluded);

            // Дыры в щите: имена внутри его зон, которым человек выбрал десинк
            // (HostsFile.CollectShieldHoles). Пишется всегда — снятый выбор
            // иначе остался бы дырой из вчерашнего файла.
            WinwsCommandLine.WriteKeepList(HostsFile.CollectShieldHoles(ruleSet, described));

            // Имена, которым рецепт выбран руками, уходят в свои профили
            // winws2. Без этого «десинк» в маршрутах означал только «мимо
            // туннеля»: что сделать с именем, решал пресет, а не попавшему
            // ни в один его список не делалось ничего.
            WriteOwnDesync(ruleSet, zapretRoot);

            // Игровой UDP Riot — из перехвата winws2, если его часть не на «десинке».
            UdpOffDesync.Write(UdpOffDesync.Choose(new RuleEngine(ruleSet), zapretRoot));

            // Сети, поставленные человеком «напрямую», — мимо всех секций winws2 (жалоба 13.11, HoN).
            // Имена «напрямую» — их адресами: секции по адресам имени на SYN не видят (arena.ai, 08.12).
            var userEntries = UserRulesFile.Load().Entries;
            using var doh = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            DirectAddresses.Write([.. DirectAddresses.Choose(userEntries, zapretRoot),
                .. DirectAddresses.Resolve(DirectAddresses.Names(userEntries), TimeSpan.FromSeconds(3),
                    (name, token) => DohResolver.ResolveAllAsync(name, doh, token))]);

            // Секции пресета по адресам, чья часть в «Маршрутах» выключена.
            AddressSectionsOff.Write(AddressSectionsOff.Choose(UserRulesFile.Load()));

            return new BuildOutcome(true, $"Десинк не тронет имён: {excluded.Count}.");
        }
        catch (Exception ex)
        {
            return new BuildOutcome(false, "Списки десинка не созданы: " + ex.GetBaseException().Message);
        }
    }

    /// <summary>
    /// Имена одного правила: само имя либо всё содержимое его списка.
    /// </summary>
    /// <remarks>
    /// Списки к этому моменту уже развёрнуты <c>RuleSetExpander</c>'ом, так
    /// что читать файл заново не нужно. Звёздочка снимается: в списках Zapret
    /// записи — это зоны, и winws2 понимает их так же, без маски.
    /// </remarks>
    private static IEnumerable<string> Names(RoutingRule rule)
    {
        var values = rule.Match == MatchKind.HostList
            ? rule.HostListDomains
            : [rule.Value];

        return values.Select(v => v.StartsWith("*.", StringComparison.Ordinal) ? v[2..] : v);
    }

    /// <summary>
    /// Раскладывает имена с выбранным рецептом по профилям winws2.
    /// </summary>
    /// <remarks>
    /// Пишется всегда, в том числе пустым: снятый рецепт иначе продолжал бы
    /// применяться из вчерашнего файла, и снять его было бы нечем.
    /// </remarks>
    private static void WriteOwnDesync(RuleSet ruleSet, string? zapretRoot)
    {
        try
        {
            // И одиночные имена, и списки: у сервиса рецепт нужен чаще, чем
            // у своего домена, — там десятки имён, и когда пресет их не
            // открывает, разбирать руками не в чем.
            var chosen = ruleSet.Rules
                .Where(r => r.Mode == RoutingMode.Desync
                    && r.Match is MatchKind.Domain or MatchKind.HostList
                    && !string.IsNullOrWhiteSpace(r.Recipe))
                .ToList();

            if (chosen.Count == 0)
            {
                OwnDesyncLists.Write([]);
                return;
            }

            // Пресет может быть не выбран вовсе — тогда десинк не запускается
            // и чинить имя нечем; правило при этом остаётся, просто без рецепта.
            var presetPath = AppSettings.Load(AppSettings.DefaultPath).PresetName is { } name
                ? ZapretPaths.FindPreset(name)
                : null;

            if (presetPath is null)
            {
                OwnDesyncLists.Write([]);
                return;
            }

            var preset = new PresetReader().Load(presetPath);

            // Приёмы, которые умеет движок, — чтобы отличить рецепт,
            // требующий неподключённого модуля, от исправного.
            IReadOnlyDictionary<string, string>? providers = null;

            try
            {
                if (ZapretPaths.Discover() is { } paths)
                    providers = LuaModules.Providers(LuaModules.Scan(paths.LuaDirectory));
            }
            catch (Exception)
            {
                // Не прочиталось — проверять нечем, и объявлять нехватку,
                // которую не проверяли, нельзя. Останется прежнее поведение.
            }

            var groups = chosen
                .GroupBy(r => r.Recipe!, StringComparer.OrdinalIgnoreCase)
                .Select(group =>
                {
                    // По обоим источникам: рецепт мог быть выбран из каталога,
                    // и в пресете его нет по построению. Пока искали только
                    // там, выбранный из каталога молча не применялся вовсе —
                    // профиль не создавался, а в маршрутах стояло
                    // «десинк: tls-multisplit-sni — нет в пресете».
                    var recipe = RecipeResolver.Find(preset, group.Key, providers);

                    // Рецепт выбран по имени секции другого пресета («Google (сервисы)»
                    // из Universal), а пресет сменили: берём его шаги из нашего пресета
                    // по умолчанию, а не оставляем имена без десинка (16.11).
                    if (!recipe.Found && DefaultPreset.Value is { } fallback)
                        recipe = RecipeResolver.Find(fallback, group.Key, providers);

                    var domains = (IReadOnlyList<string>)group
                        .SelectMany(Names)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    // Ненайденный рецепт — это молча неприменённая настройка:
                    // пустой набор шагов, профиль без шагов не выпускается,
                    // а в меню по-прежнему написано «десинк: hostfakesplit_multi».
                    // Так пропал голос Discord, и заметить это было нечем.
                    if (!recipe.Found)
                    {
                        Note($"рецепт «{group.Key}» не найден ни в пресете «{preset.Name}», "
                            + $"ни в каталоге — профиль не создан, имён затронуто {domains.Count}");
                    }

                    // Беда особого рода, и дороже предыдущей. Шаги известны,
                    // но приём объявлен в модуле, которого пресет не подключает:
                    // winws2 на такое отвечает «desync function does not exist»
                    // и не поднимается вовсе — то есть один рецепт оставляет
                    // без десинка все имена разом.
                    //
                    // Поэтому профиль не выпускается, а не выпускается сломанным.
                    else if (recipe.MissingModules.Count > 0)
                    {
                        Note($"рецепт «{group.Key}» требует модулей, которых пресет "
                            + $"«{preset.Name}» не подключает: {string.Join(", ", recipe.MissingModules)}. "
                            + "Профиль не создан — иначе winws2 не запустился бы вовсе. "
                            + "Подключить их можно на вкладке «Десинк».");
                    }

                    return (
                        Name: group.Key,
                        Steps: recipe.MissingModules.Count > 0 ? [] : recipe.Steps,
                        Domains: domains,

                        // Порты берутся у секции, которую профиль подменяет.
                        // Свой профиль стоит первым и забирает имя себе,
                        // а значит обязан покрывать то же, что покрыла бы она.
                        Ports: (string?)PresetPorts.ForDomains(preset, zapretRoot, domains));
                })
                .ToList();

            OwnDesyncLists.Write(WinwsCommandLine.WriteOwnLists(groups));
        }
        catch (Exception)
        {
            // Своя настройка не должна мешать сборке конфига: без неё
            // всё работает ровно так, как работало до неё.
            OwnDesyncLists.Write([]);
        }
    }

    private static void Note(string message) => Journal.Write("конфиг", message);
}
