using System.Globalization;
using System.Text.RegularExpressions;

namespace Zephyron.Supervisor;

/// <summary>
/// Пути прокси Telegram, которые не отвечают, — по его журналу: «…CF WS DC2 failed on
/// kws2.x.co.uk», «…CF WS DC1 timed out on …», «…DC2 CF proxy failed (all configured domains)».
/// </summary>
/// <remarks>
/// Считались только ответы 503 — перегрузка общих доменов Cloudflare. Отчёт 30.12 показал
/// другую беду: мосты не отвечали вовсе (таймауты и «хост недоступен», тысячи строк), прокси
/// при этом «Healthy», потому что жив процесс, и «Диагностика» молчала: Telegram не работал
/// двадцать минут, а сказать человеку было нечего.
/// </remarks>
public static partial class TgWsProxyHealth
{
    [GeneratedRegex(@"(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d+)?Z)\s+WARN\s+\S+\s+CF WS .*HTTP 503")]
    private static partial Regex Cf503Line();

    [GeneratedRegex(@"(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d+)?Z)\s+WARN\s+\S+\s+.*CF proxy failed \(all configured domains\)")]
    private static partial Regex AllConfiguredLine();

    [GeneratedRegex(@"(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d+)?Z)")]
    private static partial Regex Stamp();

    /// <summary>Ответов 503 по CF WS за последнее <paramref name="window"/>; журнала нет — 0.</summary>
    public static int RecentCf503(TimeSpan window, string? logPath = null, DateTimeOffset? now = null) =>
        Recent(window, logPath, now, Cf503Line().IsMatch);

    /// <summary>Отказов путей к Telegram за окно: таймауты, обрывы и недоступные мосты, не только 503.</summary>
    public static int RecentBridgeFailures(TimeSpan window, string? logPath = null, DateTimeOffset? now = null) =>
        Recent(window, logPath, now, IsBridgeFailure);

    /// <summary>Сколько раз прокси исчерпал весь настроенный список мостов.</summary>
    public static int RecentAllConfigured(TimeSpan window, string? logPath = null, DateTimeOffset? now = null)
    {
        var path = logPath ?? Path.Combine("runtime", "tg-ws-proxy.log");

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            const int tail = 512 * 1024;
            if (stream.Length > tail)
                stream.Seek(-tail, SeekOrigin.End);

            using var reader = new StreamReader(stream);
            return CountAllConfigured(reader.ReadToEnd().Split('\n'), window, now ?? DateTimeOffset.UtcNow);
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>
    /// Строка журнала — отказ пути к Telegram: домен Cloudflare не ответил, оборвался или
    /// недоступен, либо не открылся ни один из настроенных.
    /// </summary>
    /// <remarks>
    /// Обрыв прямого пути (<c>kws2.web.telegram.org</c>) считается тоже: для человека это тот же
    /// «Telegram не подключается», а прокси уходит на мосты — молчат и они, разбираться не с чем.
    /// </remarks>
    internal static bool IsBridgeFailure(string line) =>
        line.Contains("WARN", StringComparison.Ordinal)
        && ((line.Contains("CF WS ", StringComparison.Ordinal)
             && (line.Contains(" failed ", StringComparison.Ordinal) || line.Contains(" timed out ", StringComparison.Ordinal)))
            || line.Contains("CF proxy failed", StringComparison.Ordinal));

    private static int Recent(TimeSpan window, string? logPath, DateTimeOffset? now, Func<string, bool> matches)
    {
        var path = logPath ?? Path.Combine("runtime", "tg-ws-proxy.log");

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

            // Хвост хватает: окно — минуты, а журнал пишется строка на сбой.
            const int Tail = 512 * 1024;

            if (stream.Length > Tail)
                stream.Seek(-Tail, SeekOrigin.End);

            using var reader = new StreamReader(stream);

            return Count(reader.ReadToEnd().Split('\n'), window, now ?? DateTimeOffset.UtcNow, matches);
        }
        catch (Exception)
        {
            return 0;
        }
    }

    internal static int Count(IEnumerable<string> lines, TimeSpan window, DateTimeOffset now) =>
        Count(lines, window, now, Cf503Line().IsMatch);

    internal static int Count(IEnumerable<string> lines, TimeSpan window, DateTimeOffset now, Func<string, bool> matches)
    {
        int n = 0;

        foreach (var line in lines)
        {
            if (!matches(line))
                continue;

            var m = Stamp().Match(line);

            if (m.Success && DateTimeOffset.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at)
                && now - at <= window && at <= now.AddMinutes(1))
            {
                n++;
            }
        }

        return n;
    }

    internal static int CountAllConfigured(IEnumerable<string> lines, TimeSpan window, DateTimeOffset now)
    {
        int n = 0;

        foreach (var line in lines)
        {
            var m = AllConfiguredLine().Match(line);
            if (m.Success && DateTimeOffset.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at)
                && now - at <= window && at <= now.AddMinutes(1))
            {
                n++;
            }
        }

        return n;
    }
}
