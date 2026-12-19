using System.Diagnostics;
using System.Text;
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

        if (AetherIdentity.HasValidMasque(_workDir) || _wiring.DetourPort is not { } detour || _wiring.ExitThroughDetour)
            return;

        // Записи MASQUE нет, а прямой путь к api.cloudflareclient.com у части
        // провайдеров закрыт. Весь выход через посредника не выбран — значит,
        // регистрируем запись через него одной командой и выходим, а дальше
        // движок звонит Cloudflare сам (при выбранной стране --upstream стоит
        // у самого запуска, и регистрация пройдёт через него без нас).
        await RegisterThroughDetourAsync(detour, cancellationToken);
    }

    /// <summary>Регистрация записи WARP через сервер подписки — одна команда и выход.</summary>
    private async Task RegisterThroughDetourAsync(int detourPort, CancellationToken cancellationToken)
    {
        var upstream = Upstream(detourPort, EngineKeys.Current());

        Note($"записи WARP нет — регистрирую её через посредника подписки (127.0.0.1:{detourPort})");

        var code = await RunOnceAsync(["--register", "masque", "--upstream", upstream], TimeSpan.FromSeconds(120), cancellationToken);

        if (code is 0 && AetherIdentity.HasValidMasque(_workDir))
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
        int way = own is null ? Math.Clamp(Warp.ReadWay(), 0, Warp.Ways.Count - 1) : Warp.WireGuardWay;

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

        foreach (var argument in Arguments(Warp.Ways[way], settings, _wiring, !Zephyron.Core.Diagnostics.WindowsIpv6.Disabled(),
                     wgPeer: own is null ? null : $"{own.Host}:{own.Port}"))
            start.ArgumentList.Add(argument);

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
            "--log-level", "info",
        };

        // Режим скана — из настроек (AetherScanMode): турбо закрывает большинство
        // сетей, thorough/verified/ironclad — для живучих режиссёров. Разрез
        // приветствия — то, что раньше делал десинк по секции «Cloudflare WARP API»
        // пресетов: движок умеет сам, и в отличие от десинка режет только своё
        // соединение.
        var scan = ScanMode(settings);

        switch (profile)
        {
            case Warp.AetherProfile.MasqueH3:
                args.Add("--masque");
                args.Add("--h3");
                args.Add("--scan");
                args.Add(scan);
                break;

            case Warp.AetherProfile.WireGuard:
                // Полноценный WireGuard: клиентский идентификатор записи движок
                // кладёт в каждый пакет сам — то, чего sing-box не умел вовсе.
                args.Add("--warp");
                args.Add("--keepalive");
                args.Add("5");

                // Свой узел из файла — вместо скана: запись чужая, и выбор края
                // движку не нужен (Warp.SaveFile → AetherIdentity).
                if (wgPeer is { Length: > 0 } peer)
                {
                    args.Add("--wg-peer");
                    args.Add(peer);
                }
                break;

            default:
                args.Add("--masque");
                args.Add("--h2");
                args.Add("--scan");
                args.Add(scan);

                // Разрез приветствия: QUIC его не видит, а у HTTP/2 это — замена
                // десинку по домену API из пресетов (AetherFragment).
                if (settings.AetherFragment)
                {
                    args.Add("--fragment");
                    args.Add("--fragment-size");
                    args.Add("16-32");
                    args.Add("--fragment-delay");
                    args.Add("2-10");
                }
                break;
        }

        // Резолверы движка: свои — как у туннеля, чужие — родные Cloudflare.
        args.Add("--dns");
        args.Add(DnsField(settings));

        // Проверка дата-плоскости края: рукопожатие прошло — не значит,
        // что данные идут; движок сам перепроверяет край и меняет его.
        args.Add("--validate-secs");
        args.Add("12");

        // Кэш последних рабочих краёв (AetherCacheEdges): без него каждый
        // запуск — новый скан.
        args.Add(settings.AetherCacheEdges ? "--quick-reconnect" : "--no-quick-reconnect");

        args.Add(ipv6 ? "--dual" : "-4");

        // Край в стране (AetherExitLoc): движок держит туннель за ним, из
        // России выбирая страну вручную. Кода страны — две буквы.
        if (ExitLoc(settings) is { } loc)
        {
            args.Add("--exit-loc");
            args.Add(loc);
        }

        // Весь выход через посредника: Cloudflare видит адрес сервера подписки
        // и выпускает в его стране (WarpCountryTag → Warp.ExitsThrough).
        // Без страны движок звонит Cloudflare сам.
        if (wiring.ExitThroughDetour && wiring.DetourPort is { } detour)
        {
            args.Add("--upstream");
            args.Add(Upstream(detour, keys ?? EngineKeys.Current()));
        }

        return args;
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
