using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Zephyron.Subscriptions;

/// <summary>
/// Что умеет конкретный двоичный файл aether: его флаги из <c>--help</c> и версия.
/// </summary>
/// <remarks>
/// <para>
/// Движок обновляется отдельно от Zephyron, а флаги у него живут своей жизнью:
/// новая версия может убрать старый флаг или переименовать его. Поэтому перед
/// сборкой аргументов имеет смысл спросить сам бинарник (<c>aether --help</c>),
/// а не слать вслепую всё, что знает наша версия интеграции.
/// </para>
/// <para>
/// Ответ кэшируется по пути, времени изменения и размеру файла: проверка
/// занимает десятки миллисекунд и делается один раз на версию движка.
/// Проброс <c>--help</c> — локальный процесс без сети и без регистрации.
/// </para>
/// </remarks>
public sealed class AetherCapabilities
{
    private static readonly Regex Flag = new(@"--[a-z0-9][a-z0-9-]*", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex VersionNumber = new(@"\d+\.\d+(?:\.\d+)?(?:[-+][0-9A-Za-z.-]+)?", RegexOptions.Compiled);
    private static readonly object Sync = new();
    private static readonly Dictionary<string, CacheEntry> Cache = new(StringComparer.OrdinalIgnoreCase);

    private sealed record CacheEntry(DateTime WriteTimeUtc, long Length, AetherCapabilities Value);

    private AetherCapabilities(IReadOnlySet<string> flags, string? version)
    {
        Flags = flags;
        Version = version;
        IsKnown = true;
    }

    private AetherCapabilities()
    {
        Flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Version = null;
        IsKnown = false;
    }

    /// <summary>Движок не ответил на <c>--help</c>: считаем известными все флаги, как до проверки.</summary>
    public static AetherCapabilities Unknown { get; } = new();

    /// <summary>Список флагов <c>--…</c> из справки; <c>IsKnown = false</c>, если справки нет.</summary>
    public bool IsKnown { get; }

    /// <summary>Флаги, найденные в справке (без учёта регистра).</summary>
    public IReadOnlySet<string> Flags { get; }

    /// <summary>Версия из <c>--version</c>, если бинарник её назвал.</summary>
    public string? Version { get; }

    /// <summary>Поддерживает ли движок флаг; неизвестный движок не гейтится.</summary>
    public bool Supports(string flag) => !IsKnown || Flags.Contains(flag);

    /// <summary>Флаги из готового списка аргументов, которых нет в справке движка.</summary>
    public IReadOnlyList<string> Unsupported(IEnumerable<string> arguments)
    {
        if (!IsKnown)
            return [];

        return arguments
            .Where(a => a.StartsWith("--", StringComparison.Ordinal))
            .Where(a => !Flags.Contains(a))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Разобрать вывод <c>aether --help</c>; только флаги, без описаний.</summary>
    public static AetherCapabilities Parse(string? helpText, string? version = null)
    {
        if (string.IsNullOrWhiteSpace(helpText))
            return Unknown;

        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match match in Flag.Matches(helpText))
            flags.Add(match.Value);

        return flags.Count == 0 ? Unknown : new AetherCapabilities(flags, version);
    }

    /// <summary>Версия движка из вывода <c>aether --version</c>; первая строка с номером.</summary>
    public static string? ParseVersion(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return null;

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();

            if (line.Length == 0)
                continue;

            var match = VersionNumber.Match(line);

            if (match.Success)
                return line.Length <= 80 ? line : match.Value;
        }

        return null;
    }

    /// <summary>
    /// Спросить движок о его флагах и версии. Файла нет или процесс не ответил
    /// за <paramref name="timeout"/> — <see cref="Unknown"/> (не гейтим аргументы).
    /// </summary>
    public static AetherCapabilities ForEngine(string? enginePath, bool refresh = false, TimeSpan? timeout = null)
    {
        if (string.IsNullOrWhiteSpace(enginePath))
            return Unknown;

        string full;

        try
        {
            full = Path.GetFullPath(enginePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Unknown;
        }

        FileInfo info;

        try
        {
            info = new FileInfo(full);

            if (!info.Exists)
                return Unknown;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Unknown;
        }

        lock (Sync)
        {
            if (!refresh && Cache.TryGetValue(full, out var cached)
                && cached.WriteTimeUtc == info.LastWriteTimeUtc
                && cached.Length == info.Length)
                return cached.Value;
        }

        var wait = timeout ?? TimeSpan.FromSeconds(4);
        var help = Run(full, "--help", wait);

        if (string.IsNullOrWhiteSpace(help))
            return Unknown;

        var version = ParseVersion(Run(full, "--version", wait));
        var parsed = Parse(help, version);

        if (parsed.IsKnown)
        {
            lock (Sync)
                Cache[full] = new CacheEntry(info.LastWriteTimeUtc, info.Length, parsed);
        }

        return parsed;
    }

    /// <summary>Сбросить кэш — нужно тестам и после обновления файла на диске.</summary>
    public static void ResetCache()
    {
        lock (Sync)
            Cache.Clear();
    }

    private static string? Run(string path, string argument, TimeSpan timeout)
    {
        try
        {
            var start = new ProcessStartInfo
            {
                FileName = path,
                WorkingDirectory = Path.GetDirectoryName(path) ?? Environment.CurrentDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };

            start.ArgumentList.Add(argument);

            using var process = Process.Start(start);

            if (process is null)
                return null;

            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            var limit = (int)Math.Max(100, timeout.TotalMilliseconds);

            if (!process.WaitForExit(limit))
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception) { }
                return null;
            }

            if (!Task.WaitAll([stdout, stderr], limit))
                return null;

            var text = stdout.Result;

            if (string.IsNullOrWhiteSpace(text))
                text = stderr.Result;

            return text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }
    }
}
