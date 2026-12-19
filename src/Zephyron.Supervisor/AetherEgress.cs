using System.Net;
using Zephyron.Core;
using Zephyron.Proxy;
using Zephyron.Subscriptions;

namespace Zephyron.Supervisor;

/// <summary>Разобранный ответ <c>cloudflare.com/cdn-cgi/trace</c>.</summary>
public sealed record AetherTrace(string Ip, string Loc, string Colo, bool Warp, string Raw)
{
    public string Country => Loc.ToUpperInvariant();
}

/// <summary>Результат проверки выхода через SOCKS-порт движка.</summary>
/// <param name="Trace">Разобранная трассировка; <c>null</c> — не дошли.</param>
/// <param name="Error">Почему не вышло; <c>null</c> — ответ получен.</param>
/// <param name="Allowed">Политика <c>--exit-loc</c> пуста — <c>null</c>; иначе прошла ли страна.</param>
public sealed record AetherEgressResult(AetherTrace? Trace, string? Error, bool? Allowed)
{
    public bool Ok => Trace is not null && Error is null;
}

/// <summary>Проверка обоих выходов: самого WARP и, если выбран, носителя Tor/Psiphon.</summary>
public sealed record AetherEgressPair(
    AetherEgressResult Warp,
    AetherEgressResult? Carrier,
    string? CarrierPolicy,
    string CarrierLabel)
{
    public bool Ok => Warp.Ok && (Carrier?.Ok ?? true);
}

/// <summary>
/// Проверка фактического выхода WARP/носителя через уже поднятый SOCKS-порт
/// движка: запрос к <c>cloudflare.com/cdn-cgi/trace</c> и разбор страны.
/// </summary>
/// <remarks>
/// Политика <c>--exit-loc</c> проверяется самим движком, но человеку нужно
/// видеть, куда он вышел на самом деле, и сравнить это с выбранной политикой.
/// Проверка выполняется только по явному действию пользователя (кнопка в
/// карточке/CLI): никакого сетевого трафика при старте программа не создаёт.
/// </remarks>
public static class AetherEgress
{
    public const string TraceUrl = "https://www.cloudflare.com/cdn-cgi/trace";

    /// <summary>Разобрать <c>key=value</c> строки трассировки; без <c>ip</c> и <c>loc</c> — <c>null</c>.</summary>
    public static AetherTrace? ParseTrace(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();

            if (line.Length == 0)
                continue;

            int equals = line.IndexOf('=');

            if (equals <= 0)
                continue;

            fields[line[..equals].Trim()] = line[(equals + 1)..].Trim();
        }

        var ip = fields.GetValueOrDefault("ip") ?? string.Empty;
        var loc = fields.GetValueOrDefault("loc") ?? string.Empty;

        if (ip.Length == 0 || loc.Length == 0)
            return null;

        var warp = fields.TryGetValue("warp", out var warpValue)
            && warpValue.Equals("on", StringComparison.OrdinalIgnoreCase);

        return new AetherTrace(ip, loc, fields.GetValueOrDefault("colo") ?? string.Empty, warp, text);
    }

    /// <summary>
    /// Сходить за трассировкой через SOCKS5 на петле и сверить страну с политикой.
    /// </summary>
    /// <param name="socksPort">Порт SOCKS-входа движка (обычно <c>AetherWiring.SocksPort</c>).</param>
    /// <param name="policy">Политика <c>--exit-loc</c>; пусто — без сверки.</param>
    /// <param name="handler">Готовый обработчик (для тестов); <c>null</c> — SOCKS5 на 127.0.0.1.</param>
    public static async Task<AetherEgressResult> CheckAsync(
        int socksPort,
        string? policy = null,
        CancellationToken cancellationToken = default,
        HttpMessageHandler? handler = null,
        string? url = null,
        TimeSpan? timeout = null)
    {
        if (socksPort is <= 0 or > 65535)
            return new AetherEgressResult(null, $"недопустимый SOCKS-порт {socksPort}", null);

        using var owned = handler is null
            ? new SocketsHttpHandler
            {
                Proxy = new WebProxy($"socks5://127.0.0.1:{socksPort}"),
                UseProxy = true,
                ConnectTimeout = TimeSpan.FromSeconds(8),
            }
            : null;

        using var http = new HttpClient(handler ?? owned!, disposeHandler: false)
        {
            Timeout = timeout ?? TimeSpan.FromSeconds(15),
        };

        http.DefaultRequestHeaders.UserAgent.ParseAdd("Zephyron");

        try
        {
            using var response = await http.GetAsync(url ?? TraceUrl, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
                return new AetherEgressResult(null, $"трассировка ответила {(int)response.StatusCode}", null);

            var trace = ParseTrace(body);

            if (trace is null)
                return new AetherEgressResult(null, "ответ трассировки без ip/loc", null);

            var normalized = AetherService.NormalizeExitLoc(policy);
            bool? allowed = normalized is null ? null : AetherService.ExitLocAllows(normalized, trace.Loc);

            return new AetherEgressResult(trace, null, allowed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException)
        {
            return new AetherEgressResult(null, $"нет ответа через SOCKS 127.0.0.1:{socksPort}: {ex.GetBaseException().Message}", null);
        }
    }

    /// <summary>
    /// Проверить WARP (SOCKS движка) и, если выбран носитель, второй выход носителя
    /// (SOCKS носителя). Политика WARP — <c>--exit-loc</c>, политика носителя —
    /// регион Psiphon, если задан.
    /// </summary>
    public static async Task<AetherEgressPair> CheckAllAsync(
        AppSettings settings,
        AetherWiring wiring,
        CancellationToken cancellationToken = default,
        HttpMessageHandler? handler = null,
        string? url = null,
        TimeSpan? timeout = null)
    {
        var carrier = Warp.NormalizeCarrier(settings.AetherCarrierMode);
        var label = carrier switch
        {
            Warp.CarrierTor => "Тор",
            Warp.CarrierPsiphon => "Psiphon",
            Warp.CarrierTorReverse => "Tor (обратный)",
            Warp.CarrierPsiphonReverse => "Psiphon (обратный)",
            _ => "обычный WARP",
        };

        var warpPolicy = AetherService.NormalizeExitLoc(settings.AetherExitLoc);
        var warp = await CheckAsync(wiring.SocksPort, warpPolicy, cancellationToken, handler, url, timeout);

        if (!Warp.IsChainCarrier(carrier))
            return new AetherEgressPair(warp, null, null, label);

        var carrierPolicy = Warp.CarrierKind(carrier) == "psiphon"
            ? AetherService.PsiphonRegion(settings.AetherPsiphonRegion)
            : null;
        var second = await CheckAsync(wiring.CarrierPort, carrierPolicy, cancellationToken, handler, url, timeout);

        return new AetherEgressPair(warp, second, carrierPolicy, label);
    }

    /// <summary>Строки для карточки/CLI: WARP и (если есть) выход носителя.</summary>
    public static IReadOnlyList<string> Describe(AetherEgressPair pair)
    {
        var lines = new List<string> { "WARP: " + Describe(pair.Warp) };

        if (pair.Carrier is not null)
            lines.Add($"Носитель ({pair.CarrierLabel}): " + Describe(pair.Carrier));

        return lines;
    }

    /// <summary>Короткая строка для карточки/CLI: страна, IP, colo, warp и вердикт политики.</summary>
    public static string Describe(AetherEgressResult result)
    {
        if (result.Trace is not { } trace)
            return result.Error ?? "нет ответа";

        var text = $"выход {trace.Country} ({trace.Ip})"
            + (trace.Colo.Length > 0 ? $", colo {trace.Colo}" : string.Empty)
            + $", warp={(trace.Warp ? "on" : "off")}";

        return result.Allowed switch
        {
            true => text + " — политика --exit-loc соблюдена",
            false => text + " — страна НЕ входит в политику --exit-loc",
            _ => text,
        };
    }
}
