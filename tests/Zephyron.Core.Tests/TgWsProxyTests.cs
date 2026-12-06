using Zephyron.Core;
using Zephyron.Supervisor;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>
/// Прокси для Telegram Desktop — tg-ws-proxy-rs третьим движком (вкладка «TG Proxy», 07.10).
/// </summary>
public sealed class TgWsProxyTests
{
    /// <summary>По этому адресу судим о части «Приложение»: он должен лежать в её подсетях (06.12).</summary>
    [Fact]
    public void The_app_probe_address_is_in_the_telegram_app_subnets()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "config", "lists", "ipset-telegram.txt")))
            dir = dir.Parent;

        var address = System.Net.IPAddress.Parse(TgWsProxy.AppAddress);
        var subnets = File.ReadLines(Path.Combine(dir!.FullName, "config", "lists", "ipset-telegram.txt"))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(System.Net.IPNetwork.Parse);

        Assert.Contains(subnets, n => n.Contains(address));
    }

    [Fact]
    public void SecretIsThirtyTwoHexDigitsAndFresh()
    {
        var one = TgWsProxy.NewSecret();

        Assert.True(TgWsProxy.IsSecret(one));
        Assert.Equal(32, one.Length);
        Assert.NotEqual(one, TgWsProxy.NewSecret());

        Assert.False(TgWsProxy.IsSecret(null));
        Assert.False(TgWsProxy.IsSecret("dd" + one));
        Assert.False(TgWsProxy.IsSecret(new string('z', 32)));
    }

    [Fact]
    public void LinkPointsAtThisMachineInPaddedMode()
    {
        var secret = new string('a', 32);

        Assert.Equal($"tg://proxy?server=127.0.0.1&port=1443&secret=dd{secret}", TgWsProxy.Link(1443, secret));
    }

    [Fact]
    public void ArgumentsKeepTheProxyOnThisMachine()
    {
        var arguments = TgWsProxy.Arguments(1443);

        // Без --host прокси слушает все адреса, если видит локальную сеть;
        // без --link-ip в ссылку попадал адрес нашего TUN (замер 07.10).
        Assert.Equal("127.0.0.1", arguments[arguments.ToList().IndexOf("--host") + 1]);
        Assert.Equal("127.0.0.1", arguments[arguments.ToList().IndexOf("--link-ip") + 1]);
        Assert.Equal("1443", arguments[arguments.ToList().IndexOf("--port") + 1]);

        // Медиа (DC203) без доменов за Cloudflare не грузилось — тот же замер.
        Assert.Contains("--default-domains", arguments);
        Assert.DoesNotContain("--secret", arguments);
    }

    /// <summary>Все значения ключа: «--dc-ip 2:… --dc-ip 4:…» → [2:…, 4:…].</summary>
    private static List<string> Values(IReadOnlyList<string> arguments, string key) =>
        [.. arguments.Select((a, i) => (a, i)).Where(p => p.a == key).Select(p => arguments[p.i + 1])];

    /// <summary>
    /// --default-domains снимает у прокси прямые адреса по умолчанию; задаём их
    /// явно только выключателем — по умолчанию он выключен (владелец 21.10).
    /// </summary>
    [Fact]
    public void DirectPathToDc2AndDc4IsOffByDefault()
    {
        var arguments = TgWsProxy.Arguments(1443);

        Assert.Empty(Values(arguments, "--dc-ip"));
        Assert.Contains("--default-domains", arguments);
        Assert.DoesNotContain("--cf-connect-timeout", arguments);

        // Так же и из настроек, записанных до этих выключателей.
        Assert.Equal(new TgWsProxyRoutes(), TgWsProxyRoutes.From(new AppSettings()));
    }

    [Fact]
    public void RoutesFromTheTabBecomeKeys()
    {
        var main = TgWsProxy.Arguments(1443, new TgWsProxyRoutes(DirectMain: true));
        Assert.Equal(["2:149.154.167.220", "4:149.154.167.220"], Values(main, "--dc-ip"));
        Assert.Contains("--default-domains", main);

        var all = TgWsProxy.Arguments(1443, new TgWsProxyRoutes(DirectMain: true, DirectOther: true));
        Assert.Equal(
            ["2:149.154.167.220", "4:149.154.167.220", "1:149.154.174.100", "3:149.154.174.100", "5:149.154.170.100"],
            Values(all, "--dc-ip"));

        var quick = TgWsProxy.Arguments(1443, new TgWsProxyRoutes(CfConnectTimeout: 3));
        Assert.Equal(["3"], Values(quick, "--cf-connect-timeout"));

        // Мусор в настройках — ожидание прокси по умолчанию, а не ключ, на котором он упадёт.
        Assert.DoesNotContain("--cf-connect-timeout", TgWsProxy.Arguments(1443, new TgWsProxyRoutes(CfConnectTimeout: 0)));
        Assert.DoesNotContain("--cf-connect-timeout", TgWsProxy.Arguments(1443, new TgWsProxyRoutes(CfConnectTimeout: 600)));
    }

    [Fact]
    public void RouteSettingsSurviveTheSettingsFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"zephyron-tgroutes-{Guid.NewGuid():N}.json");

        try
        {
            File.WriteAllText(path, """{ "TelegramProxy": true }""");
            var old = AppSettings.Load(path);
            Assert.False(old.TelegramProxyDirect);
            Assert.False(old.TelegramProxyDirectOther);
            Assert.Equal(TgWsProxy.DefaultCfConnectTimeout, old.TelegramProxyCfTimeout);

            (old with { TelegramProxyDirect = true, TelegramProxyDirectOther = true, TelegramProxyCfTimeout = 3 }).Save(path);
            var read = AppSettings.Load(path);

            Assert.Equal(new TgWsProxyRoutes(true, true, 3), TgWsProxyRoutes.From(read));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ServiceRefusesWithoutExecutableOrSecret()
    {
        var missing = new TgWsProxyService(@"C:\нет\tg-ws-proxy.exe", 1443, TgWsProxy.NewSecret(), ".");
        Assert.Contains("не найден", missing.ValidatePrerequisites());

        var here = typeof(TgWsProxyTests).Assembly.Location;
        var noSecret = new TgWsProxyService(here, 1443, "", ".");
        Assert.Contains("секрета", noSecret.ValidatePrerequisites());

        Assert.Null(new TgWsProxyService(here, 1443, TgWsProxy.NewSecret(), ".").ValidatePrerequisites());
    }

    [Fact]
    public void ReportHidesTheSecret()
    {
        var secret = TgWsProxy.NewSecret();
        var log = $"INFO server:   Secret:        {secret}\nINFO server:     tg://proxy?server=127.0.0.1&port=1443&secret=dd{secret}";

        var redacted = SupportReport.Redact(log, []);

        Assert.DoesNotContain(secret, redacted);
        // Строку «Secret: …» закрывает и общее правило полей-ключей (KeyField).
        Assert.DoesNotContain("Secret:        " + secret[..4], redacted);
        Assert.Contains("tg://proxy?server=127.0.0.1&port=1443&secret=", redacted);
    }

    [Fact]
    public void DoctorNamesWhatIsMissing()
    {
        var settings = new AppSettings { TelegramProxy = true, TelegramProxySecret = TgWsProxy.NewSecret() };

        var noFile = Assert.Single(Doctor.TelegramProxy(settings, executable: @"C:\нет\tg-ws-proxy.exe"));
        Assert.Equal(DoctorLevel.Bad, noFile.Level);

        var here = typeof(TgWsProxyTests).Assembly.Location;

        var noSecret = Assert.Single(Doctor.TelegramProxy(settings with { TelegramProxySecret = null }, executable: here));
        Assert.Equal(DoctorLevel.Bad, noSecret.Level);

        // Движки стоят — прокси поднимется с ними, жаловаться не на что.
        var stopped = new SupervisorState { SupervisorProcessId = -1, StartedAt = DateTimeOffset.Now, Services = [] };
        Assert.Equal(DoctorLevel.Ok, Assert.Single(Doctor.TelegramProxy(settings, executable: here, state: stopped)).Level);
    }

    /// <summary>
    /// «Всегда» (с 0.15.2): прокси держит окно, своим файлом состояния, и надзор
    /// движков его не знает. До 20.10 «Диагностика» при живом прокси звала
    /// перезапускать движки.
    /// </summary>
    [Fact]
    public void DoctorSeesTheProxyTheWindowHolds()
    {
        var settings = new AppSettings { TelegramProxy = true, TelegramProxyAlways = true, TelegramProxySecret = TgWsProxy.NewSecret() };
        var here = typeof(TgWsProxyTests).Assembly.Location;
        var proxy = new ServiceState { Name = TgWsProxyService.ServiceName, Health = ServiceHealth.Healthy };

        // Движки работают без прокси (так и задумано), прокси у окна — живой и здоровый.
        var engines = new SupervisorState { SupervisorProcessId = Environment.ProcessId, StartedAt = DateTimeOffset.Now, Services = [] };
        var window = new SupervisorState { SupervisorProcessId = Environment.ProcessId, StartedAt = DateTimeOffset.Now, Services = [proxy] };

        var held = Assert.Single(Doctor.TelegramProxy(settings, executable: here, state: engines, kept: window));
        Assert.Equal(DoctorLevel.Ok, held.Level);
        Assert.Contains("Работает", held.Text);

        // Окно закрыто — прокси поднимется вместе с ним, а не с движками.
        var gone = window with { SupervisorProcessId = -1 };
        var later = Assert.Single(Doctor.TelegramProxy(settings, executable: here, state: engines, kept: gone));
        Assert.Equal(DoctorLevel.Ok, later.Level);
        Assert.Contains("окном", later.Text);

        // Надзор, поднятый до включения «всегда», держит свой — тоже в счёт.
        var byEngines = engines with { Services = [proxy] };
        Assert.Equal(DoctorLevel.Ok, Assert.Single(Doctor.TelegramProxy(settings, executable: here, state: byEngines, kept: gone)).Level);

        // Без «всегда» прежняя проверка: движки без прокси — оговорка.
        var withEngines = settings with { TelegramProxyAlways = false };
        Assert.Equal(DoctorLevel.Warn, Assert.Single(Doctor.TelegramProxy(withEngines, executable: here, state: engines, kept: window)).Level);
    }

    /// <summary>
    /// Окно не поднимает свой прокси, пока его держит надзор движков: ни посреди
    /// их запуска (файла состояния ещё нет), ни при окне, открытом заново поверх
    /// движков, оставленных при выходе (26.11). Без движков — держит окно.
    /// </summary>
    [Fact]
    public void TheWindowLeavesTheProxyToRunningEngines()
    {
        var settings = new AppSettings { TelegramProxy = true, TelegramProxyAlways = true, TelegramProxySecret = TgWsProxy.NewSecret() };
        var proxy = new ServiceState { Name = TgWsProxyService.ServiceName, Health = ServiceHealth.Healthy };
        var withProxy = new SupervisorState { SupervisorProcessId = Environment.ProcessId, StartedAt = DateTimeOffset.Now, Services = [proxy] };
        var without = withProxy with { Services = [] };

        // Движки поднимаются — порт их.
        Assert.True(TgWsProxyKeeper.EnginesHoldIt(settings, starting: true, enginesUp: false, state: null));
        // Надзор жив, файла состояния ещё нет — верим настройке.
        Assert.True(TgWsProxyKeeper.EnginesHoldIt(settings, starting: false, enginesUp: true, state: null));
        // Окно открыто заново поверх оставленных движков.
        Assert.True(TgWsProxyKeeper.EnginesHoldIt(settings, starting: false, enginesUp: true, state: withProxy));
        // Надзор прежней версии без прокси — держит окно.
        Assert.False(TgWsProxyKeeper.EnginesHoldIt(settings, starting: false, enginesUp: true, state: without));
        // Движки стоят — держит окно.
        Assert.False(TgWsProxyKeeper.EnginesHoldIt(settings, starting: false, enginesUp: false, state: withProxy));
        // Прокси выключен — никому.
        Assert.False(TgWsProxyKeeper.EnginesHoldIt(settings with { TelegramProxy = false }, starting: true, enginesUp: true, state: null));
    }

    /// <summary>
    /// Секрет — при первом включении и навсегда: Telegram помнит прокси с ним.
    /// Так включают и вкладка «TG Proxy», и мастер (07.10).
    /// </summary>
    [Fact]
    public void TheSecretIsMadeOnceAndKept()
    {
        var on = TgWsProxy.Switch(new AppSettings(), on: true);

        Assert.True(on.TelegramProxy);
        Assert.True(TgWsProxy.IsSecret(on.TelegramProxySecret));

        var off = TgWsProxy.Switch(on, on: false);
        var again = TgWsProxy.Switch(off, on: true);

        Assert.False(off.TelegramProxy);
        Assert.Equal(on.TelegramProxySecret, off.TelegramProxySecret);
        Assert.Equal(on.TelegramProxySecret, again.TelegramProxySecret);

        // Выключенный ни разу не включённый секрета не заводит.
        Assert.Null(TgWsProxy.Switch(new AppSettings(), on: false).TelegramProxySecret);
    }

    /// <summary>Первый запуск включает прокси — и с секретом, иначе он не поднимается (отчёт 23.11).</summary>
    [Fact]
    public void FreshSettingsCarryASecret()
    {
        Assert.True(AppSettings.Fresh.TelegramProxy);
        Assert.True(TgWsProxy.IsSecret(AppSettings.Fresh.TelegramProxySecret));
    }

    [Fact]
    public void TheProxyIsNotNeededOnlyWhenTelegramGoesViaTheTunnel()
    {
        var desync = Rules.WorkModes.Choose(new AppSettings { SubscriptionUrl = "https://x.example/s" }, Rules.WorkMode.Desync);
        var hybrid = Rules.WorkModes.Choose(desync, Rules.WorkMode.Route);
        var tunnel = Rules.WorkModes.Choose(desync, Rules.WorkMode.Tunnel);

        Assert.Contains("не подключится", TgWsProxy.Explain(desync, Rules.RoutingMode.Proxy));
        Assert.Contains("не подключится", TgWsProxy.Explain(hybrid, Rules.RoutingMode.Desync));
        Assert.Contains("не нужен", TgWsProxy.Explain(hybrid, Rules.RoutingMode.Proxy));
        Assert.Contains("не нужен", TgWsProxy.Explain(tunnel, Rules.RoutingMode.Desync));
        Assert.DoesNotContain("мимо VPN", TgWsProxy.Explain(tunnel, Rules.RoutingMode.Direct));
        Assert.False(TgWsProxy.ViaTunnel(tunnel, Rules.RoutingMode.Direct));
    }
}
