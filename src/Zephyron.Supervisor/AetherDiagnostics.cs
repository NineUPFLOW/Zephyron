using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Zephyron.Core;
using Zephyron.Proxy;
using Zephyron.Subscriptions;

namespace Zephyron.Supervisor;

/// <summary>Состояние двоичного помощника носителя: путь, откуда взят и есть ли он.</summary>
public sealed record AetherHelperStatus(string Name, string? Path, bool Bundled, bool Exists);

/// <summary>Снимок всего, что нужно для разбора работы aether (без секретов).</summary>
public sealed record AetherDiagnosticsReport(
    string EnginePath,
    bool EngineExists,
    long EngineSize,
    string? Sha256,
    string? Version,
    bool CapabilitiesKnown,
    int UnsupportedCount,
    Warp.AetherProfile Profile,
    string ProfileLabel,
    string CarrierMode,
    string CarrierLabel,
    bool StrictCarrier,
    string? CarrierGate,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment,
    AetherWiring Wiring,
    bool SocksListening,
    bool CarrierListening,
    IReadOnlyList<AetherHelperStatus> Helpers,
    IReadOnlyList<AetherIdentity.FileInfo> Identity,
    string LogPath,
    string? LogTail,
    DateTime CapturedAt)
{
    /// <summary>Строки для карточки, Doctor, SupportReport и <c>zy aether</c>.</summary>
    public IReadOnlyList<string> Lines()
    {
        var lines = new List<string>();

        if (!EngineExists)
            lines.Add($"aether не найден: {EnginePath}");
        else
            lines.Add($"aether.exe: {EngineSize.ToString("N0", CultureInfo.InvariantCulture)} Б"
                + (Sha256 is { Length: >= 16 } hash ? $", SHA-256 {hash[..16].ToLowerInvariant()}…" : ", SHA-256 не прочитан")
                + (Version is { Length: > 0 } version ? $", версия {version}" : ", версия не названа"));

        lines.Add($"способ: {ProfileLabel}; носитель: {CarrierLabel}"
            + (StrictCarrier ? " (строгий режим)" : string.Empty));

        if (CarrierGate is { Length: > 0 } gate)
            lines.Add("строгий режим: " + gate);

        if (UnsupportedCount > 0)
            lines.Add($"справка движка не знает {UnsupportedCount} флаг(ов) из текущих настроек — они не переданы");

        lines.Add("аргументы: " + (Arguments.Count == 0 ? "нет" : string.Join(' ', Arguments)));
        lines.Add("окружение: " + (Environment.Count == 0
            ? "нет"
            : string.Join(", ", Environment.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                .Select(p => $"{p.Key}={p.Value}"))));

        var socks = $"127.0.0.1:{Wiring.SocksPort} " + (SocksListening ? "слушает" : "не отвечает");
        var carrier = Warp.CarrierKind(CarrierMode) is null
            ? string.Empty
            : $"; носитель 127.0.0.1:{Wiring.CarrierPort} " + (CarrierListening ? "слушает" : "не отвечает");
        var detour = Wiring.DetourPort is { } detourPort
            ? $"; посредник 127.0.0.1:{detourPort}" + (Wiring.ExitThroughDetour ? " (весь выход)" : string.Empty)
            : string.Empty;

        lines.Add($"порты: SOCKS {socks}{carrier}{detour}");

        foreach (var helper in Helpers)
        {
            var state = helper.Path is null
                ? "не найден"
                : helper.Exists
                    ? (helper.Bundled ? "из pt/" : "свой путь")
                    : "файл не найден";
            lines.Add($"помощник {helper.Name}: {state}" + (helper.Path is { Length: > 0 } path && !helper.Bundled ? $" ({path})" : string.Empty));
        }

        var valid = Identity.Where(f => f.Exists && f.Valid).ToList();

        if (valid.Count == 0)
        {
            lines.Add("записи WARP: валидных нет — движок зарегистрируется заново");
        }
        else
        {
            lines.Add("записи WARP: " + string.Join("; ", valid.Select(f =>
                f.Name + (f.ExpiresAt is { } expires
                    ? $", до {expires.ToLocalTime():dd.MM.yyyy}"
                    : string.Empty))));
        }

        var bad = Identity.Where(f => f.Exists && !f.Valid).ToList();

        if (bad.Count > 0)
            lines.Add("испорченные записи: " + string.Join(", ", bad.Select(f => f.Name)));

        if (LogTail is { Length: > 0 } tail)
        {
            lines.Add("хвост журнала " + LogPath + ":");
            lines.Add(tail);
        }
        else
        {
            lines.Add("журнал " + LogPath + ": пока пуст");
        }

        return lines;
    }
}

/// <summary>
/// Диагностика движка aether: версия/хэш, профиль, реальные аргументы и порты,
/// помощники Tor/Psiphon, записи WARP и хвост журнала.
/// </summary>
/// <remarks>
/// Ничего не запускает на сети: только файлы, локальный порт-чек и (если
/// файл изменился) <c>--help</c>/<c>--version</c> с коротким таймаутом.
/// Секреты в аргументах и окружении маскируются.
/// </remarks>
public static class AetherDiagnostics
{
    private static readonly Regex UrlCredentials = new(
        @"(://)[^/@\s]+@",
        RegexOptions.Compiled);

    private static readonly Regex FlagValue = new(
        @"(?<flag>--[a-z0-9][a-z0-9-]*)=(?<value>\S+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly object EngineLock = new();
    private static readonly Dictionary<string, EngineCacheEntry> EngineCache = new(StringComparer.OrdinalIgnoreCase);

    private sealed record EngineCacheEntry(DateTime WriteTimeUtc, long Length, string? Sha256, string? Version, bool Known);

    /// <summary>Путь к движку по умолчанию в корне установки.</summary>
    public static string DefaultEnginePath(string? root = null) =>
        Path.Combine(Path.GetFullPath(root ?? InstallRoot.AppFolder), "engines", "aether", "aether.exe");

    /// <summary>Рабочий каталог записей и кэша движка.</summary>
    public static string DefaultWorkDir(string? root = null) =>
        Path.Combine(Path.GetFullPath(root ?? InstallRoot.AppFolder), "runtime", "aether");

    /// <summary>Журнал движка.</summary>
    public static string DefaultLogPath(string? root = null) =>
        Path.Combine(Path.GetFullPath(root ?? InstallRoot.AppFolder), "runtime", "aether.log");

    /// <summary>Собрать снимок состояния; <paramref name="probe"/> — читать справку движка и проверять порты.</summary>
    public static AetherDiagnosticsReport Capture(
        AppSettings settings,
        string? root = null,
        string? enginePath = null,
        bool probe = true)
    {
        var rootDir = Path.GetFullPath(root ?? InstallRoot.AppFolder);
        var engine = enginePath ?? DefaultEnginePath(rootDir);

        if (!File.Exists(engine) && enginePath is null)
        {
            var dev = Path.Combine(rootDir, "tools", "aether", "aether.exe");

            if (File.Exists(dev))
                engine = dev;
        }

        var engineExists = File.Exists(engine);
        long size = 0;
        string? sha = null;
        string? version = null;
        bool known = false;

        if (engineExists)
            (size, sha, version, known) = EngineInfo(engine, probe);

        var wiring = AetherWiring.Load(Path.Combine(rootDir, AetherWiring.DefaultPath));
        var warpFile = File.Exists(Path.Combine(rootDir, "config", "warp.conf"));
        int way = Warp.ReadWay(Path.Combine(rootDir, Warp.WayPath));
        var profile = warpFile ? Warp.Ways[Warp.WireGuardWay] : Warp.Ways[Math.Clamp(way, 0, Warp.Ways.Count - 1)];
        var profileLabel = warpFile
            ? "WireGuard (свой файл WARP)"
            : $"{Warp.DescribeWay(way)} ({Math.Clamp(way, 0, Warp.Ways.Count - 1) + 1} из {Warp.Ways.Count})";

        var carrier = Warp.NormalizeCarrier(settings.AetherCarrierMode);
        var capabilities = probe && engineExists ? AetherCapabilities.ForEngine(engine) : AetherCapabilities.Unknown;

        var args = AetherService.Arguments(profile, settings, wiring, !Zephyron.Core.Diagnostics.WindowsIpv6.Disabled(),
            enginePath: engine, capabilities: capabilities);
        var maskedArgs = MaskArguments(args).ToList();

        var env = AetherService.Environment(profile, settings, wiring, enginePath: engine, capabilities: capabilities);
        var maskedEnv = env.ToDictionary(p => p.Key, p => MaskSecrets(p.Value), StringComparer.OrdinalIgnoreCase);

        int unsupported = capabilities.Unsupported(args).Count;
        var helpers = HelperStatus(settings, engine);

        var identity = AetherIdentity.Inspect(Path.Combine(rootDir, "runtime", "aether"));
        bool socksUp = probe && engineExists && IsListening(wiring.SocksPort);
        bool carrierUp = probe && engineExists && carrier != Warp.CarrierDirect && IsListening(wiring.CarrierPort);
        var logPath = Path.Combine(rootDir, "runtime", "aether.log");
        var tail = Tail(logPath, 12);

        return new AetherDiagnosticsReport(
            engine,
            engineExists,
            size,
            sha,
            version,
            known,
            unsupported,
            profile,
            profileLabel,
            carrier,
            CarrierName(carrier),
            settings.AetherCarrierStrict,
            CarrierGateText(profile, settings, engine),
            maskedArgs,
            maskedEnv,
            wiring,
            socksUp,
            carrierUp,
            helpers,
            identity,
            logPath,
            tail,
            DateTime.Now);
    }

    /// <summary>Снимок одной многострочной строкой — для Doctor, карточки и SupportReport.</summary>
    public static string Text(AppSettings settings, string? root = null, string? enginePath = null, bool probe = true) =>
        string.Join(Environment.NewLine, Capture(settings, root, enginePath, probe).Lines());

    /// <summary>Передать причины строгого режима наружу без запуска движка.</summary>
    public static string? Gate(AppSettings settings, string? root = null, string? enginePath = null)
    {
        var rootDir = Path.GetFullPath(root ?? InstallRoot.AppFolder);
        var engine = enginePath ?? DefaultEnginePath(rootDir);

        if (!File.Exists(engine))
            return null;

        var warpFile = File.Exists(Path.Combine(rootDir, "config", "warp.conf"));
        int way = Warp.ReadWay(Path.Combine(rootDir, Warp.WayPath));
        var profile = warpFile ? Warp.Ways[Warp.WireGuardWay] : Warp.Ways[Math.Clamp(way, 0, Warp.Ways.Count - 1)];

        return CarrierGateText(profile, settings, engine);
    }

    private static string? CarrierGateText(Warp.AetherProfile profile, AppSettings settings, string engine)
    {
        if (Warp.NormalizeCarrier(settings.AetherCarrierMode) == Warp.CarrierDirect || !settings.AetherCarrierStrict)
            return null;

        // Тот же гейт, что у службы: расхождение текста здесь и в отказе запуска
        // только запутало бы — поэтому зовём общий метод.
        return AetherService.CarrierGate(profile, settings, engine);
    }

    private static IReadOnlyList<AetherHelperStatus> HelperStatus(AppSettings settings, string engine)
    {
        var result = new List<AetherHelperStatus>();

        foreach (var (name, configured, binary) in new[]
        {
            ("lyrebird.exe", settings.AetherTorPt, AetherService.TorPluggableTransport(settings, engine)),
            ("psiphon-tunnel-core.exe", settings.AetherPsiphonBin, AetherService.PsiphonBinary(settings, engine)),
        })
        {
            var bundled = binary is not null
                && !string.IsNullOrWhiteSpace(engine)
                && Path.GetFullPath(binary).StartsWith(Path.GetDirectoryName(Path.GetFullPath(engine)) ?? "", StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(binary).Equals(name, StringComparison.OrdinalIgnoreCase);

            if (binary is null)
            {
                result.Add(new(name, null, false, false));
                continue;
            }

            var exists = AetherService.BinaryAvailable(binary, engine);

            result.Add(new(name, binary, bundled, exists));
        }

        return result;
    }

    private static (long Size, string? Sha256, string? Version, bool Known) EngineInfo(string engine, bool probe)
    {
        try
        {
            var info = new FileInfo(engine);

            if (!info.Exists)
                return (0, null, null, false);

            lock (EngineLock)
            {
                if (EngineCache.TryGetValue(info.FullName, out var cached)
                    && cached.WriteTimeUtc == info.LastWriteTimeUtc
                    && cached.Length == info.Length)
                {
                    return (info.Length, cached.Sha256, cached.Version, cached.Known);
                }
            }

            string? sha;

            using (var stream = File.OpenRead(info.FullName))
                sha = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();

            var caps = probe ? AetherCapabilities.ForEngine(info.FullName) : AetherCapabilities.Unknown;

            lock (EngineLock)
            {
                EngineCache[info.FullName] = new EngineCacheEntry(
                    info.LastWriteTimeUtc, info.Length, sha, caps.Version, caps.IsKnown);
            }

            return (info.Length, sha, caps.Version, caps.IsKnown);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (0, null, null, false);
        }
    }

    /// <summary>Сбросить кэш отпечатков (после обновления движка или в тестах).</summary>
    public static void ResetCache()
    {
        lock (EngineLock)
            EngineCache.Clear();
    }

    /// <summary>Скрыть логин/пароль в URL и ключи/секреты в значениях аргументов.</summary>
    public static string MaskSecrets(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var masked = UrlCredentials.Replace(value, "$1***@");

        // Ключи и пароли в виде key=value — общий чистильщик журналов. Ссылку
        // прокси целиком он не трогает: логин/пароль уже скрыты выше, а порт
        // посредника полезен в диагностике.
        return masked.Contains("://", StringComparison.Ordinal) ? masked : LogSecrets.Scrub(masked);
    }

    /// <summary>Аргументы движка для показа: значения секретных флагов маскируются.</summary>
    public static IEnumerable<string> MaskArguments(IEnumerable<string> arguments)
    {
        var list = arguments.ToList();

        for (int i = 0; i < list.Count; i++)
        {
            var item = list[i];

            if (string.Equals(item, "--upstream", StringComparison.OrdinalIgnoreCase))
            {
                yield return item;

                if (i + 1 < list.Count)
                {
                    i++;
                    yield return MaskSecrets(list[i]);
                }

                continue;
            }

            yield return FlagValue.Replace(item, m =>
                m.Groups["flag"].Value.Equals("--upstream", StringComparison.OrdinalIgnoreCase)
                    ? m.Groups["flag"].Value + "=" + MaskSecrets(m.Groups["value"].Value)
                    : m.Value);
        }
    }

    /// <summary>Слушает ли локальный TCP-порт (короткая проба, не сеть).</summary>
    public static bool IsListening(int port)
    {
        if (port is <= 0 or > 65535)
            return false;

        try
        {
            using var client = new TcpClient();

            return client.ConnectAsync(IPAddress.Loopback, port).Wait(TimeSpan.FromMilliseconds(200))
                && client.Connected;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Последние строки файла журнала; нет файла — <c>null</c>.</summary>
    public static string? Tail(string path, int count = 12)
    {
        try
        {
            if (!File.Exists(path) || count <= 0)
                return null;

            var lines = new Queue<string>(count + 1);

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);

            while (reader.ReadLine() is { } line)
            {
                if (lines.Count == count)
                    lines.Dequeue();

                lines.Enqueue(LogSecrets.Scrub(line));
            }

            return lines.Count == 0 ? null : string.Join(Environment.NewLine, lines);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string CarrierName(string carrier) => carrier switch
    {
        Warp.CarrierTor => "Tor внутри WARP",
        Warp.CarrierPsiphon => "Psiphon внутри WARP",
        Warp.CarrierTorReverse => "WARP через Tor (обратный)",
        Warp.CarrierPsiphonReverse => "WARP через Psiphon (обратный)",
        _ => "обычный WARP",
    };
}
