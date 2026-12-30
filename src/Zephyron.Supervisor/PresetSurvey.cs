using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using Zephyron.Core;
using Zephyron.Core.Diagnostics;
using Zephyron.Zapret;

namespace Zephyron.Supervisor;

/// <summary>Итог одной проверки адреса.</summary>
public enum PickMark
{
    /// <summary>Открылось вовремя.</summary>
    Ok,

    /// <summary>Открылось, но дольше <see cref="PresetSurvey.SlowAfter"/>.</summary>
    Slow,

    /// <summary>Не открылось или оборвалось.</summary>
    Fail,

    /// <summary>К этому адресу проверка не относится (порт закрыт, страница меньше порога, TLS 1.3 нет в Windows).</summary>
    Skip,
}

/// <summary>Адрес, который проверяется на каждом пресете.</summary>
/// <param name="Group">Раздел в таблице: «Discord», «YouTube», «Из «Маршрутов»».</param>
/// <param name="Title">Как показать; <c>null</c> — само имя.</param>
/// <param name="Big">Путь к файлу больше 24 КБ для проверки обрыва; <c>null</c> — главная страница.</param>
public sealed record PickTarget(string Group, string Host, string? Title = null, string? Big = null)
{
    public string Shown => Title ?? Host;
}

public sealed record PickCheck(PickMark Mark, TimeSpan Took, string? Note = null)
{
    public static PickCheck Skipped(string note) => new(PickMark.Skip, TimeSpan.Zero, note);
}

/// <summary>Четыре проверки одного адреса на одном пресете.</summary>
public sealed record PickRow(PickTarget Target, PickCheck Http, PickCheck Tls12, PickCheck Tls13, PickCheck Cut)
{
    public IReadOnlyList<PickCheck> Checks => [Http, Tls12, Tls13, Cut];

    /// <summary>Проверки с весом: TLS 1.3 — то, чем ходят браузеры и Discord, — весит втрое больше HTTP и TLS 1.2, обрыв — вдвое.</summary>
    /// <remarks>
    /// Замер 11.12 у владельца: на рабочем пресете YouTube и Instagram открываются по TLS 1.3,
    /// а по TLS 1.2 и голому HTTP — нет. Браузеры TLS 1.2 к ним не шлют, и при равных весах
    /// подбор мог бы выбрать пресет хуже для браузера. Без TLS 1.3 в Windows (до Windows 11)
    /// его место занимает TLS 1.2.
    /// </remarks>
    public IEnumerable<(PickCheck Check, double Weight)> Weighted
    {
        get
        {
            bool modern = Tls13.Mark != PickMark.Skip;
            yield return (Http, 0.5);
            yield return (Tls12, modern ? 0.5 : 1.5);
            yield return (Tls13, 1.5);
            yield return (Cut, 1);
        }
    }

    /// <summary>Открывается тем, чем ходит браузер, а падает только старое (HTTP, TLS 1.2).</summary>
    public bool OnlyOldFails =>
        Tls13.Mark is PickMark.Ok or PickMark.Slow && (Http.Mark == PickMark.Fail || Tls12.Mark == PickMark.Fail);
}

/// <summary>Пресет и как он прошёл проверки.</summary>
public sealed record PickResult(string Preset, IReadOnlyList<PickRow> Rows, string? Error = null)
{
    /// <summary>Очки с весами (<see cref="PickRow.Weighted"/>): открылось — вес, медленно — половина, нет — 0.</summary>
    public double Points => Rows.SelectMany(r => r.Weighted)
        .Sum(w => w.Weight * w.Check.Mark switch { PickMark.Ok => 1, PickMark.Slow => 0.5, _ => 0 });

    /// <summary>Сколько очков можно было набрать: пропущенные не в счёт.</summary>
    public double Possible => Rows.SelectMany(r => r.Weighted).Where(w => w.Check.Mark != PickMark.Skip).Sum(w => w.Weight);

    /// <summary>Доля набранного, 0–1.</summary>
    public double Share => Possible == 0 ? 0 : Points / Possible;

    /// <summary>Сколько проверок шло в счёт.</summary>
    public int Counted => Rows.SelectMany(r => r.Checks).Count(c => c.Mark != PickMark.Skip);

    /// <summary>Было ли что измерять: хоть одна проверка пошла в счёт.</summary>
    /// <remarks>
    /// Адресов нет вовсе (DNS промолчал) — проверок не было ни одной, и <see cref="Share"/>
    /// честно равен нулю. Показывать этот ноль как «0 %» и «всё открылось» нельзя:
    /// отчёт 30.12 — 81 пресет «0 %» за 38 с при мёртвом DNS.
    /// </remarks>
    public bool Measured => Counted > 0;

    /// <summary>Сколько из них открылось (медленно — тоже).</summary>
    public int Passed => Rows.SelectMany(r => r.Checks).Count(c => c.Mark is PickMark.Ok or PickMark.Slow);

    public int Failed => Rows.SelectMany(r => r.Checks).Count(c => c.Mark == PickMark.Fail);

    /// <summary>Обрывы на 16–20 КБ: их видно отдельно, это главный враг видео и загрузок.</summary>
    public int Cuts => Rows.Count(r => r.Cut.Mark == PickMark.Fail && r.Tls12.Mark != PickMark.Fail);

    /// <summary>Типичное время ответа открывшихся.</summary>
    public TimeSpan Median
    {
        get
        {
            var times = Rows.SelectMany(r => r.Checks)
                .Where(c => c.Mark is PickMark.Ok or PickMark.Slow)
                .Select(c => c.Took)
                .Order()
                .ToList();

            return times.Count == 0 ? TimeSpan.Zero : times[times.Count / 2];
        }
    }
}

/// <summary>
/// Подбор пресета под сеть: каждый пресет поднимается целиком, и разом проверяются
/// главные адреса — по HTTP, TLS 1.2, TLS 1.3 и на обрыв после 16–20 КБ.
/// </summary>
/// <remarks>
/// <para>
/// Набор адресов и трёх видов запроса — как в проверке пресетов Flowseal (targets.txt:
/// Discord, YouTube, Google, Cloudflare; curl с --http1.1, --tlsv1.2, --tlsv1.3), обрыв на
/// 16–20 КБ — как его «DPI checkers»: провайдеры (ТСПУ) пропускают начало соединения
/// и глушат его после первых 16–20 КБ, и рукопожатие такую поломку не видит. Сверх того —
/// Telegram, Instagram, X, ChatGPT и сайты из «Маршрутов» человека.
/// </para>
/// <para>
/// Быстро потому, что всё про один пресет идёт разом: около 70 соединений за 5–8 секунд,
/// а не сайт за сайтом. Имена спрашиваются один раз до всех пресетов — у DNS, выбранного
/// в программе (<see cref="ChosenDns"/>), и пресеты сравниваются на одних и тех же адресах.
/// </para>
/// </remarks>
public static class PresetSurvey
{
    /// <summary>Дольше — «медленно».</summary>
    public static readonly TimeSpan SlowAfter = TimeSpan.FromSeconds(1.5);

    // Как у проверки Flowseal (curl --connect-timeout 3): рабочий адрес отвечает за доли секунды,
    // а ждать мёртвый дольше — только растягивать подбор.
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(4);

    /// <summary>Порог обрыва и сколько качать, чтобы его перейти.</summary>
    internal const int CutFrom = 16 * 1024, CutEnough = 24 * 1024, CutRead = 64 * 1024;

    private const string Agent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0 Safari/537.36";

    /// <summary>TLS 1.3 у клиента Windows — с Windows 11 и Server 2022; раньше его нет вовсе.</summary>
    public static bool Tls13Supported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348);

    /// <summary>Главные адреса: без них пресет не годится никому.</summary>
    public static IReadOnlyList<PickTarget> Builtin { get; } =
    [
        new("Discord", "discord.com"),
        new("Discord", "gateway.discord.gg"),
        new("Discord", "cdn.discordapp.com"),
        new("Discord", "media.discordapp.net"),
        new("Discord", "voice.discord.gg"),
        new("Discord", "updates.discord.com"),
        new("YouTube", "www.youtube.com"),
        new("YouTube", "i.ytimg.com", Big: "/vi/dQw4w9WgXcQ/maxresdefault.jpg"),
        new("YouTube", "redirector.googlevideo.com", "видео-сервер (googlevideo)"),
        new("YouTube", "manifest.googlevideo.com", "манифест видео"),
        new("Google · Cloudflare", "www.google.com"),
        new("Google · Cloudflare", "www.gstatic.com", Big: "/firebasejs/10.12.0/firebase-app-compat.js"),
        new("Google · Cloudflare", "www.cloudflare.com"),
        new("Google · Cloudflare", "cdnjs.cloudflare.com", Big: "/ajax/libs/jquery/3.7.1/jquery.min.js"),
    ];

    /// <summary>Группа сайтов человека.</summary>
    public const string MineGroup = "Из «Маршрутов»";

    /// <summary>
    /// Сколько адресов проверять разом. Замер 11.12: при всех 23 разом (около 90 соединений)
    /// тяжёлые пресеты (74 секции, 117 тысяч имён) не успевали разобрать пакеты, и рукопожатия
    /// уходили за 1,5 с — пресет выглядел медленным, хотя в браузере он быстрый. По 10 разом —
    /// счёт честный (Adaptive V2 95 %, general ALT 94 %, Adaptive 88 %), а прогон даже быстрее.
    /// </summary>
    public const int Parallel = 10;

    /// <summary>Сколько своих сайтов брать: каждый — ещё четыре соединения на пресет.</summary>
    public const int MineLimit = 4;

    /// <summary>Встроенные адреса и сайты человека без повторов (по зоне второго уровня).</summary>
    /// <param name="mine">Сайты из «Маршрутов», что идут десинком.</param>
    /// <param name="desync">Идёт ли имя десинком у человека; <c>null</c> — не спрашивать.</param>
    /// <remarks>
    /// Владелец 11.12: в подборе — только то, что открывает пресет; идущее через VPN пресет
    /// не касается и подбор только замедляет и путает.
    /// </remarks>
    public static IReadOnlyList<PickTarget> Targets(IEnumerable<string> mine, Func<string, bool>? desync = null)
    {
        var zones = Builtin.Select(t => Zone(t.Host)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Имена сервисов, у которых есть свой адрес в наборе: их сайты из «Маршрутов» уже проверены.
        zones.UnionWith(["youtu.be", "googlevideo.com", "ytimg.com", "discordapp.net", "discord.gg", "telegram.org", "t.me",
            "twitter.com", "twimg.com", "openai.com", "oaistatic.com", "cdninstagram.com", "fbcdn.net"]);

        var extra = mine
            .Select(h => h.Trim().TrimStart('*', '.').ToLowerInvariant())
            .Where(h => h.Contains('.') && !IPAddress.TryParse(h, out _))
            .Where(h => zones.Add(Zone(h)))
            .Take(MineLimit)
            .Select(h => new PickTarget(MineGroup, h));

        return [.. Builtin.Where(t => desync is null || desync(t.Host)), .. extra];
    }

    /// <summary>
    /// Подменяет служебные адреса YouTube настоящими узлами видеопотока,
    /// если они недавно были видны в кэше DNS Windows.
    /// </summary>
    /// <remarks>
    /// <c>redirector.googlevideo.com</c> и <c>manifest.googlevideo.com</c>
    /// отвечают как фронтенды и не доказывают, что браузер получит сегменты.
    /// При пустом кэше сохраняем прежний запасной адрес, чтобы подбор не стал
    /// зависеть от того, открывал ли человек ролик до первого запуска.
    /// </remarks>
    public static IReadOnlyList<PickTarget> WithVideoNodes(
        IEnumerable<PickTarget> targets,
        IEnumerable<string> recentNames,
        Func<string, bool>? include = null)
    {
        var result = targets.ToList();
        var nodes = RecentNodes.VideoNodes(recentNames, count: 3)
            .Where(n => include is null || include(n))
            .ToList();

        if (nodes.Count == 0)
            return result;

        int at = result.FindIndex(t => t.Group == "YouTube"
            && (t.Host.Equals("redirector.googlevideo.com", StringComparison.OrdinalIgnoreCase)
                || t.Host.Equals("manifest.googlevideo.com", StringComparison.OrdinalIgnoreCase)));

        result.RemoveAll(t => t.Group == "YouTube"
            && (t.Host.Equals("redirector.googlevideo.com", StringComparison.OrdinalIgnoreCase)
                || t.Host.Equals("manifest.googlevideo.com", StringComparison.OrdinalIgnoreCase)));

        if (at < 0)
            at = result.Count;

        result.InsertRange(at, nodes.Select(n => new PickTarget("YouTube", n, "видеопоток YouTube")));
        return result;
    }

    /// <summary>Зона второго уровня: «cdn.discordapp.com» → «discordapp.com».</summary>
    internal static string Zone(string host)
    {
        var parts = host.Split('.');
        return parts.Length <= 2 ? host : string.Join('.', parts[^2..]);
    }

    /// <summary>Аргументы winws2 для пресета — те же, что в работе, с настройками страницы «Десинк».</summary>
    public static IReadOnlyList<string> Arguments(string presetFile, AppSettings settings)
    {
        var preset = new PresetReader().Load(presetFile);
        var line = WinwsCommandLine.Build(preset, gameFilter: settings.GameFilter, capture: settings.Capture,
            telegramBridges: settings.TelegramProxy, youTubeWs: settings.YouTubeWs).ToList();

        FakeChoice.Apply(line, Path.GetFileNameWithoutExtension(presetFile), settings.FakeSwaps);
        return line;
    }

    /// <summary>Поднимает пресет и проверяет все адреса разом.</summary>
    public static async Task<PickResult> RunAsync(
        string presetName,
        string presetFile,
        string winws,
        string zapretRoot,
        AppSettings settings,
        IReadOnlyList<(PickTarget Target, IPAddress? Address)> targets,
        bool cut,
        IProgress<PickRow>? progress,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<string> arguments;

        try
        {
            arguments = Arguments(presetFile, settings);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new PickResult(presetName, [], "пресет не прочитался: " + ex.GetBaseException().Message);
        }

        IReadOnlyList<PickRow> rows = [];

        var failed = await RecipeTrial.WithWinwsAsync(winws, zapretRoot, arguments, async () =>
        {
            rows = await CheckAllAsync(targets, cut, progress, cancellationToken);
        }, cancellationToken);

        return failed is null ? new PickResult(presetName, rows) : new PickResult(presetName, [], failed);
    }

    /// <summary>Все адреса и все их проверки разом.</summary>
    public static async Task<IReadOnlyList<PickRow>> CheckAllAsync(
        IReadOnlyList<(PickTarget Target, IPAddress? Address)> targets,
        bool cut,
        IProgress<PickRow>? progress,
        CancellationToken cancellationToken)
    {
        using var gate = new SemaphoreSlim(Parallel);

        var rows = await Task.WhenAll(targets.Select(async t =>
        {
            await gate.WaitAsync(cancellationToken);

            try
            {
                var row = await CheckAsync(t.Target, t.Address, cut, cancellationToken);
                progress?.Report(row);
                return row;
            }
            finally
            {
                gate.Release();
            }
        }));

        return rows;
    }

    public static async Task<PickRow> CheckAsync(PickTarget target, IPAddress? address, bool cut, CancellationToken cancellationToken)
    {
        if (address is null)
        {
            var none = new PickCheck(PickMark.Fail, TimeSpan.Zero, "имя не нашлось");
            return new PickRow(target, none, none, none, cut ? none : PickCheck.Skipped("не проверялось"));
        }

        var http = HttpAsync(target.Host, address, cancellationToken);
        var tls12 = TlsAsync(target.Host, address, SslProtocols.Tls12, cancellationToken);
        var tls13 = Tls13Supported
            ? TlsAsync(target.Host, address, SslProtocols.Tls13, cancellationToken)
            : Task.FromResult(PickCheck.Skipped("TLS 1.3 нет в этой Windows"));
        var cutting = cut ? CutAsync(target.Host, target.Big ?? "/", address, cancellationToken) : Task.FromResult(PickCheck.Skipped("не проверялось"));

        return new PickRow(target, await http, await tls12, await tls13, await cutting);
    }

    /// <summary>Обычный HTTP на 80: провайдер читает имя прямо из запроса.</summary>
    private static async Task<PickCheck> HttpAsync(string host, IPAddress address, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        using var limit = Limit(cancellationToken, CheckTimeout);
        using var tcp = new TcpClient(address.AddressFamily);

        try
        {
            if (await ConnectAsync(tcp, address, 80, limit.Token) is { } refused)
                return refused;

            var stream = tcp.GetStream();
            await stream.WriteAsync(Request(host), limit.Token);

            var head = await ReadHeadAsync(stream, limit.Token);

            return head.StartsWith("HTTP/", StringComparison.Ordinal)
                ? Timed(clock)
                : new PickCheck(PickMark.Fail, clock.Elapsed, head.Length == 0 ? "соединение закрыто без ответа" : "ответ не HTTP");
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return new PickCheck(PickMark.Fail, clock.Elapsed, Why(ex));
        }
    }

    /// <summary>Рукопожатие с выбранной версией TLS и первый ответ сервера.</summary>
    private static async Task<PickCheck> TlsAsync(string host, IPAddress address, SslProtocols protocol, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        using var limit = Limit(cancellationToken, CheckTimeout);

        try
        {
            using var tcp = new TcpClient(address.AddressFamily);

            if (await ConnectAsync(tcp, address, 443, limit.Token) is { } refused)
                return refused.Mark == PickMark.Skip ? refused with { Mark = PickMark.Fail, Note = "порт 443 закрыт" } : refused;

            await using var tls = await HandshakeAsync(tcp, host, protocol, limit.Token);
            await tls.WriteAsync(Request(host), limit.Token);

            var head = await ReadHeadAsync(tls, limit.Token);

            return head.StartsWith("HTTP/", StringComparison.Ordinal)
                ? Timed(clock)
                : new PickCheck(PickMark.Fail, clock.Elapsed, "рукопожатие прошло, ответа нет");
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return new PickCheck(PickMark.Fail, clock.Elapsed, Why(ex));
        }
    }

    /// <summary>
    /// Скачать больше 16–20 КБ. ТСПУ пропускает рукопожатие и первые 16–20 КБ, а дальше
    /// глушит соединение — так ломаются видео и загрузки при «открывающемся» сайте.
    /// </summary>
    private static async Task<PickCheck> CutAsync(string host, string path, IPAddress address, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        using var limit = Limit(cancellationToken, CheckTimeout + TimeSpan.FromSeconds(1));
        int total = 0;
        bool opened = false;

        try
        {
            // Главная часто отвечает перенаправлением в пару сотен байт — по нему обрыв не увидеть:
            // идём за ним, пока оно на то же имя (адрес у него тот же).
            for (int hop = 0; ; hop++)
            {
                total = 0;
                using var tcp = new TcpClient(address.AddressFamily);

                if (await ConnectAsync(tcp, address, 443, limit.Token) is { } refused)
                    return refused with { Mark = PickMark.Fail };

                await using var tls = await HandshakeAsync(tcp, host, SslProtocols.None, limit.Token);
                opened = true;
                await tls.WriteAsync(Request(host, path), limit.Token);

                var buffer = new byte[16 * 1024];
                var head = new StringBuilder();
                bool completed = false;

                while (total < CutRead)
                {
                    // Молчание дольше трёх секунд посреди передачи — это и есть обрыв.
                    using var idle = Limit(limit.Token, TimeSpan.FromSeconds(3));
                    int read = await tls.ReadAsync(buffer, idle.Token);

                    if (read == 0)
                    {
                        completed = true;
                        break;
                    }

                    if (head.Length < 4096)
                        head.Append(Encoding.ASCII.GetString(buffer, 0, Math.Min(read, 4096)));

                    total += read;

                    if (total >= CutEnough)
                        break;
                }

                if (hop < 3 && Redirect(head.ToString(), host) is { } next)
                {
                    path = next;
                    continue;
                }

                return CutVerdict(total, completed, opened, clock.Elapsed);
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return CutVerdict(total, completed: false, opened, clock.Elapsed, Why(ex));
        }
    }

    /// <summary>Путь перенаправления на то же имя; иначе <c>null</c>.</summary>
    internal static string? Redirect(string head, string host)
    {
        var lines = head.Split("\r\n");

        if (lines.Length == 0 || lines[0].Split(' ') is not [_, { } code, ..] || code is not ("301" or "302" or "303" or "307" or "308"))
            return null;

        var location = lines.FirstOrDefault(l => l.StartsWith("Location:", StringComparison.OrdinalIgnoreCase))?[9..].Trim();

        if (string.IsNullOrEmpty(location))
            return null;

        if (location.StartsWith('/') && !location.StartsWith("//", StringComparison.Ordinal))
            return location;

        return Uri.TryCreate(location, UriKind.Absolute, out var uri) && uri.Scheme == "https"
               && string.Equals(uri.Host, host, StringComparison.OrdinalIgnoreCase)
            ? uri.PathAndQuery
            : null;
    }

    /// <summary>Что значит скачанное: порог пройден, страница мала для суждения или обрыв.</summary>
    internal static PickCheck CutVerdict(int total, bool completed, bool opened, TimeSpan took, string? why = null)
    {
        if (total >= CutEnough)
            return new PickCheck(took > SlowAfter * 2 ? PickMark.Slow : PickMark.Ok, took);

        if (completed)
        {
            return total >= CutFrom
                ? new PickCheck(PickMark.Ok, took)
                : PickCheck.Skipped($"страница меньше {CutFrom / 1024} КБ — судить не по чему");
        }

        if (!opened)
            return new PickCheck(PickMark.Fail, took, why ?? "не открылся");

        return new PickCheck(PickMark.Fail, took, total >= 12 * 1024
            ? $"обрыв на {total / 1024} КБ"
            : total > 0 ? $"оборвалось после {Math.Max(1, total / 1024)} КБ" : "после рукопожатия — тишина");
    }

    private static PickCheck Timed(Stopwatch clock) =>
        new(clock.Elapsed > SlowAfter ? PickMark.Slow : PickMark.Ok, clock.Elapsed);

    private static CancellationTokenSource Limit(CancellationToken token, TimeSpan after)
    {
        var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(after);
        return limit;
    }

    /// <summary><c>null</c> — соединились; отказ сразу — порт закрыт (это не блокировка), молчание — провал.</summary>
    private static async Task<PickCheck?> ConnectAsync(TcpClient tcp, IPAddress address, int port, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        using var limit = Limit(cancellationToken, ConnectTimeout);

        try
        {
            await tcp.ConnectAsync(address, port, limit.Token);
            return null;
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused && clock.Elapsed < TimeSpan.FromSeconds(1))
        {
            return PickCheck.Skipped($"порт {port} закрыт");
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return new PickCheck(PickMark.Fail, clock.Elapsed, "нет соединения");
        }
    }

    private static async Task<SslStream> HandshakeAsync(TcpClient tcp, string host, SslProtocols protocol, CancellationToken cancellationToken)
    {
        var tls = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);

        try
        {
            // Сертификат не проверяем: вопрос — дошло ли приветствие, а не чей узел ответил.
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host,
                EnabledSslProtocols = protocol,
                RemoteCertificateValidationCallback = (_, _, _, _) => true,
                ApplicationProtocols = [SslApplicationProtocol.Http11],
            }, cancellationToken);

            return tls;
        }
        catch
        {
            await tls.DisposeAsync();
            throw;
        }
    }

    private static byte[] Request(string host, string path = "/") => Encoding.ASCII.GetBytes(
        $"GET {path} HTTP/1.1\r\nHost: {host}\r\nUser-Agent: {Agent}\r\nAccept: text/html,*/*\r\n"
        + "Accept-Encoding: identity\r\nAccept-Language: ru,en\r\nConnection: close\r\n\r\n");

    /// <summary>Первая строка ответа (до 1 КБ).</summary>
    private static async Task<string> ReadHeadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[1024];
        int total = 0;

        while (total < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken);

            if (read == 0)
                break;

            total += read;

            if (Array.IndexOf(buffer, (byte)'\n', 0, total) >= 0)
                break;
        }

        return Encoding.ASCII.GetString(buffer, 0, total);
    }

    /// <summary>Причина словами — для подсказки у точки в таблице.</summary>
    internal static string Why(Exception ex) => ex switch
    {
        OperationCanceledException => "не дождались ответа",
        AuthenticationException => "рукопожатие TLS не прошло",
        IOException { InnerException: SocketException { SocketErrorCode: SocketError.ConnectionReset } } => "соединение сброшено",
        SocketException { SocketErrorCode: SocketError.ConnectionReset } => "соединение сброшено",
        IOException => "соединение оборвалось",
        _ => ex.GetBaseException().Message,
    };

    /// <summary>Пометка проверки, которая не прошла ни на одном пресете.</summary>
    public const string Nowhere = "ни на одном пресете — пресет тут не поможет (нужен VPN или пин)";

    /// <summary>
    /// Проверки, проваленные на всех пресетах, — вне счёта: их не чинит никакой пресет.
    /// </summary>
    /// <remarks>
    /// Замер 11.12 у владельца: Instagram, Facebook и Telegram в работе идут через VPN или пин,
    /// на время подбора VPN нет — и они падали у всех пяти пресетов, роняя проценты до 40–70 %
    /// и забивая собой строку «что не так». Порядок пресетов от них не меняется, а смысл — да.
    /// Нужно хотя бы два запустившихся пресета: по одному не понять, чья это вина.
    /// </remarks>
    public static IReadOnlyList<PickResult> Common(IReadOnlyCollection<PickResult> results)
    {
        var ran = results.Where(r => r.Error is null && r.Rows.Count > 0).ToList();

        if (ran.Count < 2)
            return results.ToList();

        bool Everywhere(string host, int check) => ran.All(r =>
            r.Rows.FirstOrDefault(x => x.Target.Host == host) is not { } row || row.Checks[check].Mark == PickMark.Fail);

        PickCheck Clear(PickCheck check, string host, int index) =>
            check.Mark == PickMark.Fail && Everywhere(host, index) ? PickCheck.Skipped(Nowhere) : check;

        return results.Select(r => r.Error is not null ? r : r with
        {
            Rows = r.Rows.Select(x => x with
            {
                Http = Clear(x.Http, x.Target.Host, 0),
                Tls12 = Clear(x.Tls12, x.Target.Host, 1),
                Tls13 = Clear(x.Tls13, x.Target.Host, 2),
                Cut = Clear(x.Cut, x.Target.Host, 3),
            }).ToList(),
        }).ToList();
    }

    /// <summary>Лучшие первыми: больше очков, меньше провалов, быстрее.</summary>
    public static IReadOnlyList<PickResult> Rank(IEnumerable<PickResult> results) => results
        .OrderBy(r => r.Error is null ? 0 : 1)
        .ThenByDescending(r => Math.Round(r.Share, 3))
        .ThenBy(r => r.Failed)
        .ThenBy(r => r.Median)
        .ToList();

    /// <summary>Что у пресета не так — одной строкой; всё хорошо — время ответа.</summary>
    public static string Summary(PickResult result)
    {
        if (result.Error is { } error)
            return error;

        // Ни одного адреса не нашлось — измерять было нечего, и «всё открылось»
        // тут было бы ложью (см. PickResult.Measured).
        if (!result.Measured)
            return "нечего измерять: адреса не нашлись";

        var cuts = result.Rows.Where(r => r.Cut.Mark == PickMark.Fail && r.Cut.Note is { } note
            && (note.StartsWith("обрыв", StringComparison.Ordinal) || note.StartsWith("оборвалось", StringComparison.Ordinal)
                || note.StartsWith("после рукопожатия", StringComparison.Ordinal))).ToList();

        if (cuts.Count > 0)
            return $"{Join(cuts.Select(c => c.Target.Shown))}: {cuts[0].Cut.Note}";

        var broken = result.Rows.Where(r => r.Checks.Any(c => c.Mark == PickMark.Fail) && !r.OnlyOldFails).ToList();

        if (broken.Count > 0)
            return $"не открываются: {Join(broken.Select(b => b.Target.Shown))}";

        var old = result.Rows.Where(r => r.OnlyOldFails).ToList();

        if (old.Count > 0)
            return $"только по HTTP и TLS 1.2 не открываются: {Join(old.Select(o => o.Target.Shown))}";

        var slow = result.Rows.Where(r => r.Checks.Any(c => c.Mark == PickMark.Slow)).ToList();

        return slow.Count > 0
            ? $"медленно: {Join(slow.Select(s => s.Target.Shown))}"
            : $"всё открылось · ответ {result.Median.TotalSeconds:0.00} с";
    }

    private static string Join(IEnumerable<string> names)
    {
        var list = names.ToList();
        return list.Count <= 3 ? string.Join(", ", list) : $"{string.Join(", ", list.Take(2))} и ещё {list.Count - 2}";
    }

    /// <summary>Журнал прогона словами — для «reports» и отчёта в поддержку.</summary>
    public static string Describe(IEnumerable<PickResult> results, string dns, IEnumerable<DnsLookup> lookups, string? dnsNote, DateTimeOffset at)
    {
        static string Mark(PickCheck c) => c.Mark switch
        {
            PickMark.Ok => $"да {c.Took.TotalSeconds:0.00}с",
            PickMark.Slow => $"медленно {c.Took.TotalSeconds:0.0}с",
            PickMark.Fail => "нет: " + (c.Note ?? "?"),
            _ => "— " + (c.Note ?? string.Empty),
        };

        var text = new StringBuilder();
        text.AppendLine($"Подбор пресета — {at:dd.MM.yyyy HH:mm}");
        text.AppendLine(new string('=', 78));
        text.AppendLine($"DNS: {dns}{(dnsNote is null ? string.Empty : " — " + dnsNote)}");

        foreach (var lookup in lookups)
            text.AppendLine($"  {lookup.Host} → {lookup.Address?.ToString() ?? "не нашлось"}{(lookup.Pinned ? " (hosts)" : string.Empty)}{(lookup.Stub ? " (заглушка)" : string.Empty)}");

        var all = results.ToList();
        var nowhere = Common(all).SelectMany(r => r.Rows)
            .Where(r => r.Checks.Any(c => c.Note == Nowhere))
            .Select(r => r.Target.Host)
            .Distinct()
            .ToList();

        if (nowhere.Count > 0)
            text.AppendLine($"Не открылось ни на одном пресете (вне счёта): {string.Join(", ", nowhere)}");

        foreach (var result in Rank(Common(all)))
        {
            text.AppendLine();
            text.AppendLine($"{result.Preset}: {result.Share:P0}, открылось {result.Passed} из {result.Counted} — {Summary(result)}");

            foreach (var row in result.Rows)
                text.AppendLine($"  {row.Target.Host,-28} HTTP {Mark(row.Http)} | TLS1.2 {Mark(row.Tls12)} | TLS1.3 {Mark(row.Tls13)} | 16–20КБ {Mark(row.Cut)}");
        }

        return text.ToString();
    }

    /// <summary>Кладёт журнал в <c>reports\preset-survey-…txt</c>; хранятся последние десять.</summary>
    public static string SaveLog(string body, string directory = "reports")
    {
        var path = Path.GetFullPath(Path.Combine(directory, $"preset-survey-{DateTimeOffset.Now:yyyy-MM-dd-HHmmss}.txt"));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, body, new UTF8Encoding(false));

        try
        {
            foreach (var old in new DirectoryInfo(Path.GetDirectoryName(path)!).GetFiles("preset-survey-*.txt")
                         .OrderByDescending(f => f.LastWriteTimeUtc).Skip(10))
            {
                old.Delete();
            }
        }
        catch (IOException)
        {
            // Занятый старый журнал удалится в следующий раз.
        }

        return path;
    }
}
