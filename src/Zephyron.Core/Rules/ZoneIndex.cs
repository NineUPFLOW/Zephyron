namespace Zephyron.Core.Rules;

/// <summary>
/// Первое по порядку правило, чья зона покрывает имя, — по хвостам имени, а не перебором.
/// </summary>
/// <remarks>
/// <para>
/// Зона покрывает имя, если совпадает с ним или с его хвостом после точки:
/// <c>openai.com</c> покрывает <c>api.openai.com</c>. Прежде щит
/// (<c>HostsFile</c>) и споры правил (<see cref="RouteConflicts"/>) искали
/// такое правило, перебирая подряд все зоны всех правил для каждого имени.
/// На сотне правил это незаметно. С маршрутом «Реестр блокировок РФ»
/// (117 тысяч имён, 15.10) — миллиарды сравнений на каждый запуск движков.
/// </para>
/// <para>
/// Здесь каждая зона помнит первое правило, где она встретилась; имя
/// проверяется само и по своим хвостам, и берётся наименьший номер. Ответ
/// тот же, что у перебора: первое правило, покрывающее имя.
/// </para>
/// </remarks>
public sealed class ZoneIndex
{
    private readonly int[] _heads;
    private readonly int _shortest = int.MaxValue;
    private readonly int _longest;
    private readonly Entry[] _entries;
    private readonly record struct Entry(string Name, int Rule, int Next);

    private int Bucket(ReadOnlySpan<char> name) =>
        (int)((uint)string.GetHashCode(name, StringComparison.OrdinalIgnoreCase) % (uint)_heads.Length);

    internal ZoneIndex(IReadOnlyCollection<string> names)
        : this(names.Select(name => new KeyValuePair<string, int>(name, 0)), names.Count) { }

    private ZoneIndex(IEnumerable<KeyValuePair<string, int>> entries, int count)
    {
        _heads = new int[Math.Max(1, count * 2)];
        _entries = new Entry[count];
        int i = 0;
        foreach (var (name, rule) in entries)
        {
            _shortest = Math.Min(_shortest, name.Length);
            _longest = Math.Max(_longest, name.Length);
            var bucket = Bucket(name);
            _entries[i] = new(name, rule, _heads[bucket]);
            _heads[bucket] = ++i;
        }
    }

    private ZoneIndex(Dictionary<string, int> entries) : this(entries, entries.Count) { }

    /// <param name="zonesByRule">Зоны каждого правила — в порядке вычисления.</param>
    public ZoneIndex(IEnumerable<IEnumerable<string>> zonesByRule) : this(Collect(zonesByRule)) { }

    private static Dictionary<string, int> Collect(IEnumerable<IEnumerable<string>> zonesByRule)
    {
        var first = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int rule = 0;

        foreach (var zones in zonesByRule)
        {
            foreach (var entry in zones)
            {
                var zone = entry.TrimStart('*', '.');

                if (zone.Length > 0)
                    first.TryAdd(zone, rule);
            }

            rule++;
        }
        return first;
    }

    /// <summary>Номер первого правила, покрывающего имя; <c>-1</c> — ни одного.</summary>
    public int First(string name)
    {
        var suffix = name.AsSpan();
        int best = int.MaxValue;
        while (!suffix.IsEmpty && suffix.Length >= _shortest)
        {
            for (int link = suffix.Length <= _longest ? _heads[Bucket(suffix)] : 0; link != 0;)
            {
                ref readonly var entry = ref _entries[link - 1];
                if (suffix.Equals(entry.Name, StringComparison.OrdinalIgnoreCase))
                {
                    if (entry.Rule == 0)
                        return 0;
                    best = Math.Min(best, entry.Rule);
                    break;
                }
                link = entry.Next;
            }

            var dot = suffix.IndexOf('.');
            if (dot < 0)
                break;
            suffix = suffix[(dot + 1)..];
        }
        return best == int.MaxValue ? -1 : best;
    }
}
