using System.Text.RegularExpressions;

namespace Zephyron.Core;

/// <summary>Имя подписки — из неё самой; своё имя человека не трогается.</summary>
/// <remarks>
/// Владелец 09.12: «название должно браться из самой подписки», с возможностью переименовать. Подписки
/// назывались «1», «2», «Подписка 3» — по ним не понять, чьи серверы.
/// </remarks>
public static partial class SubscriptionNaming
{
    /// <summary>Метка подписки в имени сервера: «Швеция · 1» (SubscriptionPool.Tag).</summary>
    public const string Label = " · ";

    /// <summary>Длиннее не бывает: имя стоит в меню, на карточках и в метке серверов.</summary>
    public const int MaxLength = 40;

    /// <summary>Имя, данное программой, а не человеком: такое можно заменить именем из подписки.</summary>
    public static bool IsAuto(string? name) =>
        name is null || AutoName().IsMatch(name.Trim());

    /// <summary>Имя из заголовка подписки (profile-title), без него — адрес панели.</summary>
    public static string? FromSubscription(string? title, string? url)
    {
        var text = string.Join(' ', (title ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        if (text.Length == 0 && Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && uri.Host.Length > 0)
            text = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;

        return text.Length == 0 ? null : text.Length > MaxLength ? text[..MaxLength] : text;
    }

    /// <summary>Новые имена: своё остаётся, остальным — из подписки; занятое получает номер.</summary>
    public static IReadOnlyList<string> Plan(IReadOnlyList<(string Name, bool Own, string? Proposed)> entries)
    {
        var result = entries.Select(e => e.Name).ToList();
        var taken = new HashSet<string>(entries.Where(e => e.Own || e.Proposed is null).Select(e => e.Name), StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i].Own || entries[i].Proposed is not { } proposed)
                continue;

            var name = proposed;

            for (int n = 2; !taken.Add(name); n++)
                name = $"{proposed} {n}";

            result[i] = name;
        }

        return result;
    }

    [GeneratedRegex(@"^(\d+|Подписка \d+|Основная|Из прежней версии)$", RegexOptions.CultureInvariant)]
    private static partial Regex AutoName();
}
