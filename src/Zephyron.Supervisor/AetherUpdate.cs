using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Zephyron.Core;
using Zephyron.Core.Updates;
using Zephyron.Proxy;
using Zephyron.Subscriptions;

namespace Zephyron.Supervisor;

/// <summary>Сведения о выпуске ядра aether с GitHub.</summary>
public sealed record AetherReleaseInfo(
    string Tag,
    string Version,
    string ZipUrl,
    long ZipSize,
    string? ZipSha256,
    string? ChecksumUrl,
    string? Notes,
    DateTimeOffset? Published)
{
    /// <summary>Можно ли проверить архив перед установкой.</summary>
    public bool HasChecksum => ZipSha256 is { Length: 64 } || ChecksumUrl is { Length: > 0 };
}

/// <summary>Результат проверки обновления ядра.</summary>
public sealed record AetherUpdateCheck(
    bool UpdateAvailable,
    AetherReleaseInfo? Release,
    string? CurrentVersion,
    string Message);

/// <summary>Результат установки или отката ядра.</summary>
public sealed record AetherUpdateResult(bool Ok, string Message, string? Version = null);

/// <summary>
/// Самообновление движка aether: релиз <c>CluvexStudio/Aether</c>, проверка SHA-256,
/// распаковка в staging, capability-гейт по <c>--help</c> и безопасная замена
/// <c>engines\aether</c> вместе с <c>pt\</c> и <c>LICENSES\</c> (с откатом).
/// </summary>
/// <remarks>
/// Сеть — только по явному действию (кнопка в карточке/CLI). Без контрольной
/// суммы архив не ставится: ядро запускается как процесс с правами программы.
/// </remarks>
public static class AetherUpdate
{
    public const string Repository = "CluvexStudio/Aether";
    public const string DefaultAssetName = "aether-windows-x86_64.zip";

    public static string UpdateRoot(string? root = null) =>
        Path.Combine(Path.GetFullPath(root ?? InstallRoot.AppFolder), "runtime", "aether-update");

    public static string BackupDirectory(string? root = null) =>
        Path.Combine(UpdateRoot(root), "backup");

    public static string StagingDirectory(string? root = null) =>
        Path.Combine(UpdateRoot(root), "stage");

    /// <summary>Есть ли резервная копия прошлого ядра для отката.</summary>
    public static bool CanRollback(string? root = null) =>
        File.Exists(Path.Combine(BackupDirectory(root), "aether.exe"));

    /// <summary>Разобрать ответ GitHub <c>releases/latest</c>; <c>null</c> — не выпуск или нет windows-архива.</summary>
    public static AetherReleaseInfo? ParseLatest(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
                return null;

            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;

            if (string.IsNullOrWhiteSpace(tag))
                return null;

            if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
                return null;

            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                return null;

            string? zipUrl = null;
            string? zipName = null;
            long size = 0;
            string? sha = null;
            string? checksumUrl = null;
            var checksumAssets = new List<(string Name, string Url)>();

            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;

                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
                    continue;

                if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    && (zipUrl is null || name.Equals(DefaultAssetName, StringComparison.OrdinalIgnoreCase))
                    && (name.Contains("windows", StringComparison.OrdinalIgnoreCase)
                        || name.Equals(DefaultAssetName, StringComparison.OrdinalIgnoreCase)))
                {
                    zipUrl = url;
                    zipName = name;
                    size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var parsedSize) ? parsedSize : 0;
                    sha = Digest(asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String
                        ? d.GetString()
                        : null);
                }

                if (name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("SHA256SUMS", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    checksumAssets.Add((name, url));
                }
            }

            if (zipUrl is null || zipName is null)
                return null;

            if (sha is null)
            {
                checksumUrl = checksumAssets
                    .FirstOrDefault(a => a.Name.Equals(zipName + ".sha256", StringComparison.OrdinalIgnoreCase)
                        || a.Name.Contains(zipName, StringComparison.OrdinalIgnoreCase)
                        || a.Name.Contains("windows", StringComparison.OrdinalIgnoreCase))
                    .Url;
            }

            var version = tag.TrimStart('v', 'V');

            return new AetherReleaseInfo(
                tag,
                version,
                zipUrl,
                size,
                sha,
                checksumUrl,
                root.TryGetProperty("body", out var b) ? b.GetString() : null,
                root.TryGetProperty("published_at", out var p) && p.TryGetDateTimeOffset(out var when) ? when : null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>Первый 64-значный hex из текста (<c>file.sha256</c> или <c>SHA256SUMS</c>).</summary>
    public static string? ParseSha256Text(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var match = Regex.Match(text, @"\b[0-9a-fA-F]{64}\b");

        return match.Success ? match.Value.ToLowerInvariant() : null;
    }

    /// <summary>Версия из строки <c>aether 2.5.0</c> или тега; <c>null</c> — номера нет.</summary>
    public static string? ExtractVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var match = Regex.Match(text, @"\d+(?:\.\d+)+(?:[-+][0-9A-Za-z.-]+)?");

        if (!match.Success)
            return null;

        return match.Value.Split('+')[0];
    }

    /// <summary>Проверить последний выпуск ядра через GitHub API.</summary>
    public static async Task<AetherUpdateCheck> CheckAsync(
        string? root = null,
        string? enginePath = null,
        CancellationToken cancellationToken = default,
        HttpClient? http = null)
    {
        var rootDir = Path.GetFullPath(root ?? InstallRoot.AppFolder);
        var engine = enginePath ?? AetherDiagnostics.DefaultEnginePath(rootDir);

        var current = File.Exists(engine)
            ? ExtractVersion(AetherCapabilities.ForEngine(engine, timeout: TimeSpan.FromSeconds(3)).Version)
                ?? ExtractVersion(RunFrameworkVersion(engine))
            : null;

        using var owned = http is null ? CreateHttp() : null;
        var client = http ?? owned!;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.github.com/repos/{Repository}/releases/latest");
            request.Headers.UserAgent.ParseAdd("Zephyron");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");

            using var response = await client.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                // Личный GitHub API мог упереться в лимит — страница релиза тоже годится.
                return await CheckFromPageAsync(client, current, response.StatusCode, cancellationToken);
            }

            var release = ParseLatest(body);

            if (release is null)
                return new AetherUpdateCheck(false, null, current, "в последнем выпуске aether нет архива для Windows");

            bool newer = current is null || UpdateCheck.IsNewer(release.Version, current);

            if (newer)
                newer = current is null || !SameVersion(release.Version, current);

            var checksum = release.HasChecksum ? string.Empty : " (в релизе нет SHA-256 — установить нельзя)";

            return new AetherUpdateCheck(
                newer,
                release,
                current,
                newer
                    ? $"доступно ядро aether {release.Version}{checksum}"
                    : $"ядро aether уже актуально ({current ?? release.Version})");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return new AetherUpdateCheck(false, null, current,
                "не удалось проверить обновление aether: " + ex.GetBaseException().Message);
        }
    }

    /// <summary>
    /// Установить выпуск: скачать, проверить SHA-256 и размер, распаковать, проверить
    /// версию и флаги будущего ядра, заменить <c>engines\aether</c> с бэкапом.
    /// </summary>
    public static async Task<AetherUpdateResult> ApplyAsync(
        AetherReleaseInfo release,
        string? root = null,
        string? enginePath = null,
        AppSettings? settings = null,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default,
        HttpClient? http = null)
    {
        if (!release.HasChecksum)
            return new AetherUpdateResult(false, "в релизе нет SHA-256 — обновление не установлено");

        var rootDir = Path.GetFullPath(root ?? InstallRoot.AppFolder);
        var targetDir = Path.GetDirectoryName(Path.GetFullPath(enginePath ?? AetherDiagnostics.DefaultEnginePath(rootDir)))!;
        var staging = StagingDirectory(rootDir);

        using var owned = http is null ? CreateHttp() : null;
        var client = http ?? owned!;

        try
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);

            Directory.CreateDirectory(staging);
            var archive = Path.Combine(staging, "download.zip");

            await DownloadAsync(client, release.ZipUrl, archive, progress, cancellationToken);

            if (release.ZipSize > 0 && new FileInfo(archive).Length != release.ZipSize)
                return new AetherUpdateResult(false, "скачано не столько байт, сколько заявлено в релизе — обновление отменено");

            var expected = release.ZipSha256;

            if (string.IsNullOrEmpty(expected) && release.ChecksumUrl is { Length: > 0 } checksumUrl)
            {
                var sums = await client.GetStringAsync(checksumUrl, cancellationToken);
                expected = ParseSha256Text(sums);
            }

            if (string.IsNullOrEmpty(expected))
                return new AetherUpdateResult(false, "в релизе нет пригодной контрольной суммы SHA-256 — обновление отменено");

            var actual = await Task.Run(() => Sha256File(archive), cancellationToken);

            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                return new AetherUpdateResult(false, "SHA-256 архива не совпал с релизом — обновление отменено");

            var extract = Path.Combine(staging, "files");
            Directory.CreateDirectory(extract);
            await Task.Run(() => ZipFile.ExtractToDirectory(archive, extract), cancellationToken);

            var unpacked = SingleRoot(extract);
            var stagedExe = FindExecutable(unpacked);

            if (stagedExe is null)
                return new AetherUpdateResult(false, "в архиве нет aether.exe — обновление отменено");

            var caps = AetherCapabilities.ForEngine(stagedExe, refresh: true, timeout: TimeSpan.FromSeconds(5));
            var stagedVersion = ExtractVersion(caps.Version) ?? ExtractVersion(RunFrameworkVersion(stagedExe));

            if (stagedVersion is not null && !SameVersion(stagedVersion, release.Version))
            {
                return new AetherUpdateResult(false,
                    $"архив содержит ядро {stagedVersion}, а выпуск обещает {release.Version} — обновление отменено");
            }

            if (!caps.IsKnown)
                return new AetherUpdateResult(false, "новое ядро не ответило на --help — обновление отменено");

            var settingsNow = settings ?? AppSettings.Load(Path.Combine(rootDir, AppSettings.DefaultPath));
            var active = ActiveProfile(rootDir);
            var required = RequiredFlags(active, settingsNow);
            var missing = required.Where(f => !caps.Supports(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            if (missing.Count > 0)
            {
                return new AetherUpdateResult(false,
                    "новое ядро не поддерживает используемые флаги: " + string.Join(", ", missing)
                    + " — обновление отменено");
            }

            var locked = LockedEngineFiles(targetDir);

            if (locked.Count > 0)
            {
                return new AetherUpdateResult(false,
                    "движок aether запущен (" + string.Join(", ", locked) + ") — остановите движки и повторите обновление");
            }

            var backup = BackupDirectory(rootDir);

            if (Directory.Exists(backup))
                Directory.Delete(backup, recursive: true);

            if (Directory.Exists(targetDir))
                await Task.Run(() => CopyTree(targetDir, backup), cancellationToken);

            var newRoot = Path.GetDirectoryName(stagedExe)!;

            try
            {
                await Task.Run(() =>
                {
                    if (Directory.Exists(targetDir))
                        Directory.Delete(targetDir, recursive: true);

                    CopyTree(newRoot, targetDir);
                }, cancellationToken);
            }
            catch (Exception ex)
            {
                var restored = TryRestore(targetDir, backup);

                return new AetherUpdateResult(false,
                    "не удалось заменить файлы ядра: " + ex.GetBaseException().Message
                    + (restored ? "; прежнее ядро возвращено" : "; откат не удался — бэкап в " + backup));
            }

            AetherDiagnostics.ResetCache();
            AetherCapabilities.ResetCache();

            return new AetherUpdateResult(true, $"ядро aether обновлено до {release.Version}", release.Version);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException
            or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            return new AetherUpdateResult(false, "обновление ядра aether не вышло: " + ex.GetBaseException().Message);
        }
    }

    /// <summary>Вернуть прошлое ядро из бэкапа (если он есть).</summary>
    public static async Task<AetherUpdateResult> RollbackAsync(
        string? root = null,
        string? enginePath = null,
        CancellationToken cancellationToken = default)
    {
        var rootDir = Path.GetFullPath(root ?? InstallRoot.AppFolder);
        var targetDir = Path.GetDirectoryName(Path.GetFullPath(enginePath ?? AetherDiagnostics.DefaultEnginePath(rootDir)))!;
        var backup = BackupDirectory(rootDir);

        if (!File.Exists(Path.Combine(backup, "aether.exe")))
            return new AetherUpdateResult(false, "бэкапа ядра aether нет — откатывать нечего");

        var locked = LockedEngineFiles(targetDir);

        if (locked.Count > 0)
            return new AetherUpdateResult(false, "движок aether запущен (" + string.Join(", ", locked) + ") — остановите движки");

        try
        {
            await Task.Run(() =>
            {
                if (Directory.Exists(targetDir))
                    Directory.Delete(targetDir, recursive: true);

                CopyTree(backup, targetDir);
            }, cancellationToken);

            AetherDiagnostics.ResetCache();
            AetherCapabilities.ResetCache();

            var version = ExtractVersion(
                AetherCapabilities.ForEngine(Path.Combine(targetDir, "aether.exe"), refresh: true).Version);

            return new AetherUpdateResult(true, "прежнее ядро aether возвращено", version);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new AetherUpdateResult(false, "откат ядра aether не вышел: " + ex.GetBaseException().Message);
        }
    }

    /// <summary>
    /// Флаги, которые обязано понимать новое ядро при текущих настройках:
    /// базовые, профиль, носитель и выбранные дополнительно возможности.
    /// </summary>
    public static IReadOnlyList<string> RequiredFlags(Warp.AetherProfile profile, AppSettings settings) =>
        AetherService.Arguments(profile, settings, AetherWiring.Default, ipv6: true)
            .Where(a => a.StartsWith("--", StringComparison.Ordinal))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static Warp.AetherProfile ActiveProfile(string rootDir)
    {
        if (File.Exists(Path.Combine(rootDir, "config", "warp.conf")))
            return Warp.Ways[Warp.WireGuardWay];

        var way = Warp.ReadWay(Path.Combine(rootDir, Warp.WayPath));

        return Warp.Ways[Math.Clamp(way, 0, Warp.Ways.Count - 1)];
    }

    private static async Task<AetherUpdateCheck> CheckFromPageAsync(
        HttpClient client,
        string? current,
        System.Net.HttpStatusCode status,
        CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://github.com/{Repository}/releases/latest");

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (!response.IsSuccessStatusCode || response.RequestMessage?.RequestUri is not { } uri)
            {
                return new AetherUpdateCheck(false, null, current,
                    $"GitHub не ответил на проверку обновления aether ({(int)status})");
            }

            var tag = uri.Segments.LastOrDefault()?.Trim('/');

            if (string.IsNullOrWhiteSpace(tag) || tag.Equals("latest", StringComparison.OrdinalIgnoreCase))
                return new AetherUpdateCheck(false, null, current, "не удалось определить последний выпуск aether");

            var version = tag.TrimStart('v', 'V');
            var zip = $"https://github.com/{Repository}/releases/download/{tag}/{DefaultAssetName}";
            var checksumUrl = zip + ".sha256";
            var release = new AetherReleaseInfo(tag, version, zip, 0, null, checksumUrl, null, null);
            bool newer = current is null || (UpdateCheck.IsNewer(version, current) && !SameVersion(version, current));

            return new AetherUpdateCheck(
                newer,
                release,
                current,
                newer ? $"доступно ядро aether {version}" : $"ядро aether уже актуально ({current ?? version})");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return new AetherUpdateCheck(false, null, current,
                "не удалось проверить обновление aether: " + ex.GetBaseException().Message);
        }
    }

    private static async Task DownloadAsync(
        HttpClient client,
        string url,
        string destination,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("Zephyron");

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength ?? 0;
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var target = File.Create(destination);

        var buffer = new byte[81920];
        long read = 0;
        int n;

        while ((n = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, n), cancellationToken);
            read += n;

            if (total > 0)
                progress?.Report(Math.Clamp((double)read / total, 0, 1));
        }
    }

    private static HttpClient CreateHttp()
    {
        var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true })
        {
            Timeout = TimeSpan.FromMinutes(10),
        };

        client.DefaultRequestHeaders.UserAgent.ParseAdd("Zephyron");
        return client;
    }

    private static string? Digest(string? value)
    {
        if (value is null || !value.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            return null;

        var hex = value["sha256:".Length..].Trim().ToLowerInvariant();

        return hex.Length == 64 && hex.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') ? hex : null;
    }

    private static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);

        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static bool SameVersion(string a, string b)
    {
        var left = a.TrimStart('v', 'V').Split('-', '+')[0].Split('.');
        var right = b.TrimStart('v', 'V').Split('-', '+')[0].Split('.');

        var count = Math.Max(left.Length, right.Length);

        for (int i = 0; i < count; i++)
        {
            int x = i < left.Length && int.TryParse(left[i], out var l) ? l : 0;
            int y = i < right.Length && int.TryParse(right[i], out var r) ? r : 0;

            if (x != y)
                return false;
        }

        return true;
    }

    private static string SingleRoot(string directory)
    {
        var dirs = Directory.GetDirectories(directory);
        var files = Directory.GetFiles(directory);

        return dirs.Length == 1 && files.Length == 0 ? dirs[0] : directory;
    }

    private static string? FindExecutable(string directory) =>
        Directory.EnumerateFiles(directory, "aether.exe", SearchOption.AllDirectories).FirstOrDefault();

    private static IReadOnlyList<string> LockedEngineFiles(string targetDir)
    {
        var locked = new List<string>();

        if (!Directory.Exists(targetDir))
            return locked;

        foreach (var exe in Directory.EnumerateFiles(targetDir, "*.exe", SearchOption.AllDirectories))
        {
            try
            {
                using var _ = File.Open(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                locked.Add(Path.GetRelativePath(targetDir, exe));
            }
        }

        return locked;
    }

    private static void CopyTree(string source, string destination)
    {
        Directory.CreateDirectory(destination);

        foreach (var dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, dir)));

        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(destination, Path.GetRelativePath(source, file)), overwrite: true);
    }

    private static bool TryRestore(string targetDir, string backup)
    {
        try
        {
            if (Directory.Exists(targetDir))
                Directory.Delete(targetDir, recursive: true);

            if (Directory.Exists(backup))
                CopyTree(backup, targetDir);

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Версия от самого файла, если <c>--help</c>/<c>--version</c> не ответили через справку.</summary>
    private static string? RunFrameworkVersion(string engine)
    {
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = engine,
                ArgumentList = { "--version" },
                WorkingDirectory = Path.GetDirectoryName(engine) ?? Environment.CurrentDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });

            if (process is null || !process.WaitForExit(2000))
            {
                try { process?.Kill(entireProcessTree: true); } catch (Exception) { }
                return null;
            }

            return process.StandardOutput.ReadToEnd().Trim();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
