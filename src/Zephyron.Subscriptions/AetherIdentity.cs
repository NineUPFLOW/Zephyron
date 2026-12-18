namespace Zephyron.Subscriptions;

/// <summary>
/// Файлы записи движка aether в его рабочем каталоге: как понять, что запись жива.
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
/// </remarks>
public static class AetherIdentity
{
    /// <summary>Запись MASQUE — то, чем живёт встроенный WARP.</summary>
    public const string MasqueFile = "aether-masque.toml";

    /// <summary>Запись WireGuard — профиль <c>--warp</c>.</summary>
    public const string WarpFile = "aether.toml";

    public static string MasquePath(string workDir) => Path.Combine(workDir, MasqueFile);

    public static string WarpPath(string workDir) => Path.Combine(workDir, WarpFile);

    /// <summary>Жива ли запись MASQUE: без неё движок пойдёт регистрироваться.</summary>
    public static bool HasValidMasque(string workDir) => ValidMasque(MasquePath(workDir));

    /// <summary>Жива ли запись WireGuard.</summary>
    public static bool HasValidWarp(string workDir) => ValidWarp(WarpPath(workDir));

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

        return text.Contains("device_id", StringComparison.Ordinal)
            && text.Contains("access_token", StringComparison.Ordinal)
            && text.Contains("wg_private_key", StringComparison.Ordinal);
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
