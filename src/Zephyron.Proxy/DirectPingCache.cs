using System.Text.Json;

namespace Zephyron.Proxy;

/// <summary>Последние TCP-замеры до VPN-серверов.</summary>
/// <remarks>Хранится отдельно от проверок через туннель, чтобы страницы показывали один и тот же замер.</remarks>
public sealed class DirectPingCache
{
    public sealed record Entry(string Tag, double? LatencyMs, DateTimeOffset CheckedAt);

    private readonly Dictionary<string, Entry> _entries;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private DirectPingCache(Dictionary<string, Entry> entries) => _entries = entries;

    public static string DefaultPath => Path.Combine("runtime", "server-direct-ping.json");

    public static DirectPingCache Load(string? path = null)
    {
        try
        {
            var list = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(path ?? DefaultPath), Json);
            return new(list?.Where(e => !string.IsNullOrWhiteSpace(e.Tag))
                .ToDictionary(e => e.Tag, StringComparer.Ordinal) ?? new(StringComparer.Ordinal));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new(new(StringComparer.Ordinal));
        }
    }

    public Entry? Find(string tag, TimeSpan maxAge)
    {
        if (!_entries.TryGetValue(tag, out var entry) || DateTimeOffset.Now - entry.CheckedAt > maxAge)
            return null;
        return entry;
    }

    public void Reload(string? path = null)
    {
        _entries.Clear();
        foreach (var (tag, entry) in Load(path)._entries)
            _entries[tag] = entry;
    }

    public void Set(IEnumerable<KeyValuePair<string, double?>> values, DateTimeOffset? checkedAt = null)
    {
        var at = checkedAt ?? DateTimeOffset.Now;
        foreach (var (tag, latency) in values)
            _entries[tag] = new Entry(tag, latency, at);
    }

    public void Save(string? path = null)
    {
        var target = path ?? DefaultPath;
        var dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        var temp = target + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_entries.Values.OrderBy(e => e.Tag), Json));
        File.Move(temp, target, true);
    }
}
