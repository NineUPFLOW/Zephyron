namespace Zephyron.Subscriptions;

/// <summary>
/// Файлы записи движка aether в его рабочем каталоге: как понять, что запись жива,
/// и как своя запись из файла WARP становится записью движка.
/// </summary>
/// <remarks>
/// <para>
/// Движок aether сам заводит себе запись Cloudflare и хранит её TOML-файлами в
/// рабочем каталоге (<c>runtime\aether</c>). Пока запись жива, он не ходит
/// регистрироваться заново; отсутствующая или битая запись — не повод не
/// запускать движок: при прямой сети он зарегистрируется сам, при закрытой —
/// регистрация уйдёт через вход <c>warp-detour</c> (AetherService).
/// </para>
/// <para>
/// Состав полей и признаки живости сняты с движка v2.5.0 по интеграции
/// Se7en-Pro (<c>Services/Identity/IdentityProvisioner.cs</c>): MASQUE-запись
/// несёт сертификат с ключом и метку его выдачи, WireGuard-запись — только
/// ключи. Формат — в <c>docs/aether.md</c>, §5.3.
/// </para>
/// <para>
/// Свой файл WARP (<c>config\warp.conf</c>, WireGuard/AmneziaWG) с 2.1 тоже
/// живёт записью движка: <see cref="TryFromWarpConf"/> конвертирует его поля
/// в <c>aether.toml</c>, и движок работает с чужой записью как со своей.
/// Отличие — пустые <c>device_id</c>/<c>access_token</c>: токена у чужой записи
/// нет, и валидатор смотрит на ключи и клиентский идентификатор, не на токен.
/// </para>
/// </remarks>
public static class AetherIdentity
{
    /// <summary>Запись MASQUE — то, чем живёт встроенный WARP.</summary>
    public const string MasqueFile = "aether-masque.toml";

    /// <summary>Запись WireGuard — профиль <c>--warp</c>.</summary>
    public const string WarpFile = "aether.toml";

    /// <summary>Вторая запись классического WARP-in-WARP (внутренний хоп).</summary>
    public const string SecondaryFile = "aether-secondary.toml";

    /// <summary>Вторая запись MASQUE-in-MASQUE (внутренний хоп).</summary>
    public const string MasqueSecondaryFile = "aether-masque-secondary.toml";

    /// <summary>Запись WireGuard, которую gool несёт внутри MASQUE.</summary>
    public const string GoolMasqueFile = "aether-masque-gool.toml";

    /// <summary>Рабочий каталог движка при запуске из корня установки.</summary>
    public static string DefaultDir => Path.Combine("runtime", "aether");

    public static string MasquePath(string workDir) => Path.Combine(workDir, MasqueFile);

    public static string WarpPath(string workDir) => Path.Combine(workDir, WarpFile);

    /// <summary>Путь записи WireGuard в рабочем каталоге движка при запуске из корня установки.</summary>
    public static string DefaultWarpPath => Path.Combine(DefaultDir, WarpFile);

    /// <summary>Жива ли запись MASQUE: без неё движок пойдёт регистрироваться.</summary>
    public static bool HasValidMasque(string workDir) => ValidMasque(MasquePath(workDir));

    /// <summary>Жива ли запись WireGuard.</summary>
    public static bool HasValidWarp(string workDir) => ValidWarp(WarpPath(workDir));

    /// <summary>
    /// Полон ли набор записей для профиля: MASQUE — одна, WireGuard — одна,
    /// gool и MASQUE-in-MASQUE — пара, классический WARP-in-WARP — пара WireGuard.
    /// </summary>
    /// <remarks>
    /// Имена файлов — те же, что у aether 2.5.0 и Se7en-Pro (IdentityProvisioner,
    /// GoolLayoutFor): <c>aether-masque.toml</c>, <c>aether-masque-gool.toml</c>,
    /// <c>aether-secondary.toml</c>, <c>aether-masque-secondary.toml</c>.
    /// </remarks>
    public static bool HasValidFor(string workDir, Warp.AetherProfile profile) => profile switch
    {
        Warp.AetherProfile.MasqueH2 or Warp.AetherProfile.MasqueH3 => ValidMasque(MasquePath(workDir)),
        Warp.AetherProfile.WireGuard => ValidWarp(WarpPath(workDir)),
        Warp.AetherProfile.GoolH2 or Warp.AetherProfile.GoolH3 =>
            ValidMasque(MasquePath(workDir)) && ValidWarp(Path.Combine(workDir, GoolMasqueFile)),
        Warp.AetherProfile.GoolClassic =>
            ValidWarp(WarpPath(workDir)) && ValidWarp(Path.Combine(workDir, SecondaryFile)),
        Warp.AetherProfile.MimH2 or Warp.AetherProfile.MimH3 =>
            ValidMasque(MasquePath(workDir)) && ValidMasque(Path.Combine(workDir, MasqueSecondaryFile)),
        _ => false,
    };

    /// <summary>Сведения об одном файле записи — для диагностики и карточки.</summary>
    /// <param name="Name">Имя файла в рабочем каталоге.</param>
    /// <param name="Path">Полный путь.</param>
    /// <param name="Exists">Файл есть на диске.</param>
    /// <param name="Valid">Запись полна и не просрочена.</param>
    /// <param name="Size">Размер файла в байтах.</param>
    /// <param name="Modified">Время изменения.</param>
    /// <param name="IssuedAt">Когда выдан сертификат MASQUE (<c>cert_issued_at</c>); у WireGuard — <c>null</c>.</param>
    /// <param name="ExpiresAt">Ожидаемый конец годности сертификата; <c>null</c> — не известен.</param>
    public sealed record FileInfo(
        string Name,
        string Path,
        bool Exists,
        bool Valid,
        long Size,
        DateTime? Modified,
        DateTimeOffset? IssuedAt,
        DateTimeOffset? ExpiresAt);

    /// <summary>
    /// Осмотреть все известные файлы записей в рабочем каталоге. Ничего не
    /// меняет; отсутствующие файлы тоже попадают в список (чтобы человек видел,
    /// чего именно не хватает выбранному профилю).
    /// </summary>
    public static IReadOnlyList<FileInfo> Inspect(string workDir)
    {
        var names = new (string Name, bool Masque)[]
        {
            (MasqueFile, true),
            (WarpFile, false),
            (GoolMasqueFile, true),
            (SecondaryFile, false),
            (MasqueSecondaryFile, true),
        };

        var result = new List<FileInfo>(names.Length);

        foreach (var (name, masque) in names)
        {
            var path = Path.Combine(workDir, name);
            DateTime? modified = null;
            long size = 0;
            var exists = false;

            try
            {
                var info = new System.IO.FileInfo(path);

                if (info.Exists)
                {
                    exists = true;
                    size = info.Length;
                    modified = info.LastWriteTime;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            DateTimeOffset? issued = null;

            if (exists && masque && TryRead(path, out var text)
                && long.TryParse(FieldValue(text, "cert_issued_at"), out var issuedAt) && issuedAt > 0)
            {
                issued = DateTimeOffset.FromUnixTimeSeconds(issuedAt);
            }

            result.Add(new FileInfo(
                name,
                path,
                exists,
                exists && (masque ? ValidMasque(path) : ValidWarp(path)),
                size,
                modified,
                issued,
                issued?.AddDays(365)));
        }

        return result;
    }

    /// <summary>
    /// Убрать файлы записей, чтобы движок зарегистрировался заново. Кэш краёв
    /// и каталоги Tor/Psiphon не трогаем — они не являются identity. Возвращает
    /// имена удалённых файлов.
    /// </summary>
    public static IReadOnlyList<string> Reset(string workDir)
    {
        var removed = new List<string>();

        foreach (var file in Inspect(workDir))
        {
            if (!file.Exists)
                continue;

            try
            {
                System.IO.File.Delete(file.Path);
                removed.Add(file.Name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return removed;
    }

    private static bool ValidMasque(string path)
    {
        if (!TryRead(path, out var text))
            return false;

        // Сертификат Cloudflare живёт около года, и метка выдачи отличает
        // действующую запись от просроченной: движок сам перевыпускает её,
        // но конфиг, собранный с чужой машины, мог прийти и с будущей меткой.
        if (long.TryParse(FieldValue(text, "cert_issued_at"), out var issuedAt))
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            if (issuedAt == 0 || now < issuedAt || now - issuedAt > 365 * 86400)
                return false;
        }

        return text.Contains("device_id", StringComparison.Ordinal)
            && text.Contains("access_token", StringComparison.Ordinal)
            && text.Contains("BEGIN CERTIFICATE", StringComparison.Ordinal)
            && text.Contains("BEGIN PRIVATE KEY", StringComparison.Ordinal);
    }

    private static bool ValidWarp(string path)
    {
        if (!TryRead(path, out var text))
            return false;

        // Ключи и клиентский идентификатор — то, чем живёт запись; токенов у
        // чужой записи нет, и их отсутствие записью не рушит. Без client_id
        // WireGuard у Cloudflare не работает вовсе — то самое поле, из-за
        // которого выход не работал в sing-box.
        return text.Contains("wg_private_key", StringComparison.Ordinal)
            && text.Contains("wg_peer_public_key", StringComparison.Ordinal)
            && text.Contains("client_id", StringComparison.Ordinal);
    }

    /// <summary>
    /// Свой файл WARP в запись движка: поля WireGuard — в TOML рабочего каталога.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Формат — §5.3 в <c>docs/aether.md</c>: поля <c>[Interface]</c> и <c>[Peer]</c>
    /// файла ложатся в ключи записи, а <c>device_id</c>/<c>access_token</c> у чужой
    /// записи — пустые строки: движок с ними работает как со своей, а валидатор
    /// смотрит на ключи и <c>client_id</c>, не на токен.
    /// </para>
    /// <para>
    /// Без <c>Reserved</c>/<c>ClientID</c> — отказ: идентификатор записи
    /// Cloudflare кладётся в каждый пакет (у sing-box поле <c>reserved</c>), и без
    /// него рукопожатие проходит, а данные — нет. Честный отказ при загрузке
    /// честнее вечного «выход не отвечает» (docs/warp.md).
    /// </para>
    /// </remarks>
    /// <param name="text">Содержимое файла WARP (.conf).</param>
    /// <param name="toml">Запись движка для <c>runtime\aether\aether.toml</c>.</param>
    /// <param name="error">Чем не подошёл файл; <c>null</c>, если подошёл.</param>
    public static bool TryFromWarpConf(string text, out string? toml, out string? error)
    {
        toml = null;

        var face = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var peer = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string>? section = null;

        foreach (var raw in text.Split('\n'))
        {
            // Как wg-quick: всё после «#» — комментарий, в том числе в конце значения.
            var hash = raw.IndexOf('#');
            var line = (hash >= 0 ? raw[..hash] : raw).Trim();

            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';'))
                continue;

            if (line.StartsWith('['))
            {
                section = line.Equals("[Interface]", StringComparison.OrdinalIgnoreCase) ? face
                    : line.Equals("[Peer]", StringComparison.OrdinalIgnoreCase) ? peer
                    : null;
                continue;
            }

            int equals = line.IndexOf('=');

            if (section is null || equals <= 0)
                continue;

            // Значение — всё после первого «=»: в ключах base64 свои «=» на конце.
            section[line[..equals].Trim()] = line[(equals + 1)..].Trim();
        }

        string? Field(Dictionary<string, string> from, string key) =>
            from.TryGetValue(key, out var value) && value.Length > 0 ? value : null;

        var privateKey = Field(face, "PrivateKey");
        var publicKey = Field(peer, "PublicKey");
        var endpoint = Field(peer, "Endpoint");

        if (privateKey is null || publicKey is null || endpoint is null)
        {
            error = "в файле нет настроек WireGuard (ключи и адрес сервера)";
            return false;
        }

        // Клиентский идентификатор Cloudflare: поле reserved движка и то, чего
        // sing-box не умел. В файлах warp+ и wireproxy зовётся и ClientID.
        var clientId = Field(face, "Reserved") ?? Field(peer, "Reserved") ?? Field(face, "ClientID") ?? Field(peer, "ClientID");

        if (clientId is null)
        {
            error = "файл без клиентского идентификатора Cloudflare (Reserved/ClientID): aether его поднять не может";
            return false;
        }

        var ipv4 = new List<string>();
        var ipv6 = new List<string>();

        foreach (var one in (Field(face, "Address") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // Маску движку не нужно: адрес в туннель, не правило маршрута.
            var address = one.Split('/')[0].Trim();

            if (address.Length == 0)
                continue;

            if (address.Contains(':'))
                ipv6.Add(address);
            else
                ipv4.Add(address);
        }

        var lines = new List<string>
        {
            // Чужая запись: токена у неё нет, и пустые строки — норма.
            "device_id = \"\"",
            "access_token = \"\"",
        };

        lines.AddRange(ipv4.Select(a => $"ipv4 = \"{a}\""));
        lines.AddRange(ipv6.Select(a => $"ipv6 = \"{a}\""));
        lines.Add($"wg_private_key = \"{privateKey}\"");
        lines.Add($"wg_peer_public_key = \"{publicKey}\"");
        lines.Add($"client_id = \"{clientId}\"");
        lines.Add("organization = \"\"");
        lines.Add("gateway_proxy = \"\"");
        lines.Add($"assigned_endpoint = \"{endpoint}\"");

        toml = string.Join('\n', lines) + "\n";

        error = null;
        return true;
    }

    private static bool TryRead(string path, out string text)
    {
        text = string.Empty;

        try
        {
            if (!File.Exists(path) || (text = File.ReadAllText(path)).Length < 50)
                return false;

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? FieldValue(string text, string field)
    {
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();

            if (!trimmed.StartsWith(field + " =", StringComparison.Ordinal))
                continue;

            var start = trimmed.IndexOf('=') + 1;

            return trimmed[start..].Trim().Trim('"');
        }

        return null;
    }
}
