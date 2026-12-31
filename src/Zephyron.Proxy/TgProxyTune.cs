using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Zephyron.Core;

namespace Zephyron.Proxy;

/// <summary>Рабочий домен Cloudflare для прокси Telegram, его время ответа и адрес Cloudflare, через который ответил.</summary>
public sealed record TgBridge(string Domain, int Ms, string? Edge = null);

/// <summary>Итог автонастройки прокси Telegram.</summary>
/// <param name="Direct">Прямой путь к DC2 и DC4 (149.154.167.220) отвечает переходом на WebSocket.</param>
/// <param name="Bridges">Домены Cloudflare, ответившие переходом, — быстрые первыми.</param>
/// <param name="Tried">Сколько доменов проверено.</param>
public sealed record TgProxyTuning(DateTimeOffset At, bool Direct, int? DirectMs, IReadOnlyList<TgBridge> Bridges, int Tried)
{
    /// <summary>Адреса Cloudflare, через которые мосты ответили, — быстрые первыми.</summary>
    public IReadOnlyList<string> Edges =>
        Bridges.Where(b => b.Edge is not null).Select(b => b.Edge!).Distinct(StringComparer.Ordinal).Take(TgProxyTune.Keep).ToList();
}

/// <summary>
/// Автонастройка прокси Telegram: какие пути к Telegram сейчас живы.
/// </summary>
/// <remarks>
/// <para>
/// Прокси (<c>--default-domains</c>) сам скачивает общий список доменов Flowseal
/// и перебирает его по порядку. Замер 03.11 у владельца: из 20 доменов 16
/// отвечают на переход к <c>kws2.&lt;домен&gt;/apiws</c> кодом 503 (рейтлимит
/// Cloudflare, Flowseal на ntc.party 22.10), первые тринадцать в списке —
/// мёртвые; переход прошёл у havegreatday, pomogite, fixtelega и onedaychamp
/// за 130–176 мс. Прямой путь к 149.154.167.220 (kws2 и kws4.web.telegram.org) —
/// 101 за 410–473 мс, а выключен он был по умолчанию: у кого адрес закрыт,
/// первое соединение ждало бы таймаут.
/// </para>
/// <para>
/// Поэтому проверяем тем же, что делает прокси, — переходом на WebSocket, а не
/// одним TCP, как Zapret-Zen: соединение встаёт и у домена, отвечающего 503.
/// Прямой путь включается, только если ответил; рабочие домены идут первыми
/// ключом <c>--cf-domain</c>, а общий список остаётся за ними запасом — прокси
/// ставит <c>--cf-domain</c> перед списком <c>--default-domains</c> (проверено
/// на 2.6.0: в шапке запуска сперва свои, затем 20 общих).
/// </para>
/// <para>
/// Проба идёт обычным сокетом и системным DNS — как ходит сам прокси, и через
/// десинк, если он поднят. Перед каждым запуском прокси и кнопкой на вкладке,
/// а не раз в сутки: живые домены меняются за минуты. 03.11 у владельца в 16:00
/// живы были 4 из 20 (havegreatday, pomogite, fixtelega, onedaychamp), в 16:20 —
/// 8 из 20, и первым встал pclead, двадцатью минутами раньше отвечавший 503.
/// Проверка — 20 рукопожатий с Cloudflare и одно с Telegram, 2,6 с.
/// Не ответило ничего — берётся прошлый итог: это скорее сеть, чем Telegram.
/// </para>
/// </remarks>
public static class TgProxyTune
{
    /// <summary>Сколько рабочих доменов ставить первыми.</summary>
    public const int Keep = 5;

    /// <summary>Где лежит итог.</summary>
    public static string StatePath => Path.Combine("runtime", "tg-proxy-tune.json");

    /// <summary>Прямой адрес DC2 и DC4 — тот же, что <see cref="TgWsProxy.DirectMain"/>.</summary>
    private const string DirectAddress = "149.154.167.220";

    /// <summary>Список Flowseal и его зеркало (jsDelivr) — тем, у кого закрыт raw.githubusercontent.com.</summary>
    private static readonly string[] ListUrls =
    [
        "https://raw.githubusercontent.com/Flowseal/tg-ws-proxy/main/.github/cfproxy-domains.txt",
        "https://cdn.jsdelivr.net/gh/Flowseal/tg-ws-proxy@main/.github/cfproxy-domains.txt",
    ];

    /// <summary>
    /// Минимальный запасной набор мостов, когда оба источника списка не разрешаются
    /// или временно недоступны. Прокси содержит тот же резервный набор, поэтому
    /// автоподбор должен проверять его, а не считать список пустым.
    /// </summary>
    internal static readonly string[] FallbackDomains =
    [
        "havegreatday.co.uk",
        "pyatdesyatdva.co.uk",
        "sadnews.co.uk",
        "nothingthere.co.uk",
        "stopblocking.co.uk",
    ];

    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(4);

    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>
    /// Домен общего списка в настоящий вид. Flowseal пишет их сдвигом букв:
    /// у <c>имя.com</c> каждая буква сдвинута на число букв имени, а настоящая
    /// зона — <c>.co.uk</c>. Так их читает и сам прокси — в шапке они <c>.co.uk</c>.
    /// </summary>
    public static string Decode(string line)
    {
        var name = line.Trim().ToLowerInvariant();

        if (!name.EndsWith(".com", StringComparison.Ordinal))
            return name;

        var prefix = name[..^4];
        int letters = prefix.Count(char.IsAsciiLetter);

        var plain = new string(prefix.Select(c => char.IsAsciiLetterLower(c)
            ? (char)('a' + (((c - 'a' - letters) % 26) + 26) % 26)
            : c).ToArray());

        return plain + ".co.uk";
    }

    /// <summary>Итог прошлой проверки; <c>null</c> — её не было или файл испорчен.</summary>
    public static TgProxyTuning? Load(string? path = null)
    {
        try
        {
            return JsonSerializer.Deserialize<TgProxyTuning>(File.ReadAllText(path ?? StatePath), Json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static void Save(TgProxyTuning tuning, string? path = null)
    {
        var target = path ?? StatePath;

        if (Path.GetDirectoryName(target) is { Length: > 0 } dir)
            Directory.CreateDirectory(dir);

        File.WriteAllText(target, JsonSerializer.Serialize(tuning, Json));
    }

    /// <summary>Пути прокси с учётом автонастройки: она включена — решает замер сейчас.</summary>
    /// <remarks>
    /// Не ответило ничего — прошлый итог; его нет и проверка не удалась — пути
    /// из настроек, как без автонастройки.
    /// </remarks>
    public static async Task<TgWsProxyRoutes> RoutesAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        var manual = TgWsProxyRoutes.From(settings);

        if (!settings.TelegramProxyAuto)
            return manual;

        var tuning = Load();

        // Свежий итог не перемериваем: перезапуски надзора шли бы с десятками проверок каждый.
        if (tuning is not null && DateTimeOffset.Now - tuning.At < TimeSpan.FromMinutes(30))
            return Apply(manual, tuning);

        try
        {
            // Прокси ждёт этого перед стартом. Было 8 с, а полный замер у владельца 10.11 шёл 9,1 с:
            // он обрывался всякий раз, итог не сохранялся, и прокси оставался на одном общем домене
            // с ответами 503. 20 с — один раз в полчаса, дальше берётся сохранённый итог.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(20));
            var fresh = await RunAsync(limit.Token);

            // Ни одного ответа — скорее сеть, чем Telegram: прежний итог честнее.
            if (fresh.Direct || fresh.Bridges.Count > 0 || tuning is null)
            {
                Save(fresh);
                tuning = fresh;
            }
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Не вышло — остаётся прежний итог или настройки.
        }

        return Apply(manual, tuning);
    }

    /// <summary>Пути из настроек, поправленные итогом проверки.</summary>
    public static TgWsProxyRoutes Apply(TgWsProxyRoutes manual, TgProxyTuning? tuning) =>
        tuning is null
            ? manual
            : manual with
            {
                DirectMain = tuning.Direct,
                CfDomains = tuning.Bridges.Take(Keep).Select(b => b.Domain).ToList(),
                CfIps = tuning.Edges,
            };

    /// <summary>Итог словами — для вкладки и журнала.</summary>
    public static string Describe(TgProxyTuning? tuning)
    {
        if (tuning is null)
            return "Ещё не проверялось.";

        var direct = tuning.Direct ? $"отвечает, {tuning.DirectMs} мс" : "не отвечает";
        var bridges = tuning.Bridges.Count == 0
            ? $"живых доменов Cloudflare нет из {tuning.Tried}"
            : $"живых доменов Cloudflare {tuning.Bridges.Count} из {tuning.Tried}, первый — {tuning.Bridges[0].Domain} ({tuning.Bridges[0].Ms} мс)";

        return $"Проверено {tuning.At.ToLocalTime():dd.MM HH:mm}: прямой путь к DC2 и DC4 {direct}; {bridges}.";
    }

    /// <summary>Проверяет прямой путь и общий список доменов.</summary>
    public static async Task<TgProxyTuning> RunAsync(CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken);

        try
        {
            var domains = await DomainsAsync(cancellationToken);

            var direct = ProbeDirectAsync(cancellationToken);

            var bridges = await BridgesAsync(domains, null, cancellationToken);

            // Если DNS дал только часть списка, повторяем именно недостающие домены
            // через два известных адреса Cloudflare. Раньше запасной путь включался
            // только при нуле и терял рабочие мосты, когда DNS отвечал частично.
            if (bridges.Count < Math.Max(1, domains.Count / 2))
            {
                var tried = new HashSet<string>(bridges.Select(b => b.Domain), StringComparer.Ordinal);

                foreach (var edge in KnownEdges.Take(2))
                {
                    var missing = domains.Where(d => !tried.Contains(d)).ToList();
                    if (missing.Count == 0)
                        break;

                    var extra = await BridgesAsync(missing, IPAddress.Parse(edge), cancellationToken);
                    bridges = Merge(bridges, extra);
                    tried = bridges.Select(b => b.Domain).ToHashSet(StringComparer.Ordinal);

                    if (bridges.Count >= domains.Count / 2)
                        break;
                }
            }

            var directMs = await direct;

            return new TgProxyTuning(DateTimeOffset.Now, directMs is not null, directMs, bridges, domains.Count);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Адреса Cloudflare на случай, когда DNS дал только закрытые. Замер 23.11 (Билайн):
    /// pclead, havegreatday и fixtelega отвечают переходом на всех четырёх.
    /// </summary>
    internal static readonly string[] KnownEdges = ["104.16.0.1", "188.114.96.1", "104.18.0.1", "188.114.98.1"];

    internal static List<TgBridge> Merge(IEnumerable<TgBridge> first, IEnumerable<TgBridge> second) =>
        first.Concat(second)
            .GroupBy(b => b.Domain, StringComparer.Ordinal)
            .Select(g => g.OrderBy(b => b.Ms).First())
            .OrderBy(b => b.Ms)
            .ToList();

    /// <summary>Мосты, ответившие переходом, — быстрые первыми.</summary>
    /// <param name="edge"><c>null</c> — каждый адрес, что даёт DNS; иначе только этот адрес Cloudflare.</param>
    private static async Task<List<TgBridge>> BridgesAsync(IReadOnlyList<string> domains, IPAddress? edge, CancellationToken cancellationToken)
    {
        using var slots = new SemaphoreSlim(6);

        var probes = await Task.WhenAll(domains.Select(async domain =>
        {
            await slots.WaitAsync(cancellationToken);

            try
            {
                // Сначала kws2, затем kws4 — главные DC у Telegram Desktop.
                return await BridgeAsync(domain, $"kws2.{domain}", edge, cancellationToken)
                       ?? await BridgeAsync(domain, $"kws4.{domain}", edge, cancellationToken);
            }
            finally
            {
                slots.Release();
            }
        }));

        return probes.OfType<TgBridge>().OrderBy(b => b.Ms).ToList();
    }

    /// <summary>
    /// Переход через каждый адрес имени разом, быстрейший ответивший. Прежде брался первый адрес
    /// из DNS: у Cloudflare их два, и закрытым первым мост считался мёртвым, хотя второй отвечал
    /// (отчёт 23.11: после смены DNS в системе нашлось 15 живых мостов вместо нуля).
    /// </summary>
    private static async Task<TgBridge?> BridgeAsync(string domain, string host, IPAddress? edge, CancellationToken cancellationToken)
    {
        IReadOnlyList<IPAddress> addresses;

        try
        {
            addresses = edge is not null
                ? [edge]
                : await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        var answers = await Task.WhenAll(addresses.Select(async address =>
            (Address: address, Ms: await UpgradeAsync(address.ToString(), host, cancellationToken))));

        return answers.Where(a => a.Ms is not null).OrderBy(a => a.Ms).Select(a => new TgBridge(domain, a.Ms!.Value, a.Address.ToString())).FirstOrDefault();
    }

    /// <summary>Общий список Flowseal; не скачался — домены прошлой проверки.</summary>
    private static async Task<IReadOnlyList<string>> DomainsAsync(CancellationToken cancellationToken)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Zephyron");

        foreach (var url in ListUrls)
        {
            try
            {
                var text = await http.GetStringAsync(url, cancellationToken);
                var list = Parse(text);

                if (list.Count >= 3)
                    return list;
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Следующее зеркало.
            }
        }

        var saved = Load()?.Bridges.Select(b => b.Domain).Where(d => d.Contains('.')).ToList();
        return saved is { Count: > 0 } ? saved : FallbackDomains;
    }

    /// <summary>Строки списка — в домены, без пустых, заметок и повторов.</summary>
    public static IReadOnlyList<string> Parse(string text) =>
        text.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(Decode)
            .Where(d => d.Contains('.'))
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>Сколько раз подряд прямой путь должен ответить.</summary>
    private const int DirectRounds = 3;

    /// <summary>
    /// Прямой путь: переход на WebSocket к kws2 и kws4.web.telegram.org на адрес DC, трижды.
    /// </summary>
    /// <remarks>
    /// Отчёт 10.12 (AyuGram, «The proxy you are using is not configured correctly»): провайдер
    /// через раз рвал kws2, прокси уходил на запасной kws2-1 — адрес для медиа, — и основной
    /// сеанс получал −444 «bad dc_id», после чего Telegram выключал прокси. Оба случая в его логе
    /// совпали с такими переходами. Хватало одного ответа, и рвущийся путь считался рабочим;
    /// у мостов запасного -1 нет, так что при неровном прямом пути надёжнее они.
    /// </remarks>
    private static async Task<int?> ProbeDirectAsync(CancellationToken cancellationToken)
    {
        var answers = new List<int?>();

        for (int round = 0; round < DirectRounds; round++)
        {
            var both = await Task.WhenAll(
                UpgradeAsync(DirectAddress, "kws2.web.telegram.org", cancellationToken),
                UpgradeAsync(DirectAddress, "kws4.web.telegram.org", cancellationToken));

            answers.AddRange(both);

            if (Steady(both) is null)
                break;
        }

        return Steady(answers);
    }

    /// <summary>Время прямого пути, если ответили все попытки, — худшее из них; иначе <c>null</c>.</summary>
    internal static int? Steady(IReadOnlyCollection<int?> answers) =>
        answers.Count > 0 && answers.All(a => a is not null) ? answers.Max() : null;

    /// <summary>
    /// Переход на WebSocket к <c>/apiws</c>, как у прокси; время до ответа 101 или <c>null</c>.
    /// </summary>
    /// <param name="address"><c>null</c> — адрес по имени через системный DNS.</param>
    internal static async Task<int?> UpgradeAsync(string? address, string host, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(ProbeTimeout);

        var clock = Stopwatch.StartNew();

        try
        {
            var target = address is not null
                ? IPAddress.Parse(address)
                : (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, limit.Token)).FirstOrDefault();

            if (target is null)
                return null;

            using var client = new TcpClient(AddressFamily.InterNetwork);
            await client.ConnectAsync(target, 443, limit.Token);

            // Сертификат не сверяется — так и у прокси к доменам Cloudflare
            // (у них свой); судим только по ответу 101.
            using var ssl = new SslStream(client.GetStream(), false, (_, _, _, _) => true);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host,
                ApplicationProtocols = [SslApplicationProtocol.Http11],
            }, limit.Token);

            var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
            var request = Encoding.ASCII.GetBytes(
                $"GET /apiws HTTP/1.1\r\nHost: {host}\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n"
                + $"Sec-WebSocket-Key: {key}\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Protocol: binary\r\n\r\n");

            await ssl.WriteAsync(request, limit.Token);

            var buffer = new byte[512];
            int read = await ssl.ReadAsync(buffer, limit.Token);
            var head = Encoding.ASCII.GetString(buffer, 0, read);

            return head.StartsWith("HTTP/1.1 101", StringComparison.Ordinal)
                ? (int)clock.ElapsedMilliseconds
                : null;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}
