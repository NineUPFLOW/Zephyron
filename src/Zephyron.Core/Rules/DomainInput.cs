namespace Zephyron.Core.Rules;

/// <summary>
/// Имя сайта из того, что человек вписал в поле: ссылки, имени со звёздочкой, с косой.
/// </summary>
/// <remarks>
/// Жило в окне, в добавлении своего домена. С 23.09 поле «Свой домен»
/// и поиск в «Маршрутах» — одно поле, и один и тот же текст надо и искать,
/// и узнавать как имя для добавления; разбор должен быть один.
/// </remarks>
public static class DomainInput
{
    /// <summary>
    /// Имя сайта в нижнем регистре; <c>null</c> — на имя не похоже.
    /// </summary>
    /// <remarks>
    /// Из адреса берётся только имя: люди вставляют ссылку целиком, и правило
    /// на «https://example.com/page» не совпало бы ни с чем. Имя без точки —
    /// это поиск («дискорд», «youtube»), а не сайт.
    /// </remarks>
    public static string? Normalize(string? text)
    {
        // Адрес и подсеть — не имя (AddressInput): «45.82.160.0/24» прежде
        // проходило сюда именем «45.82.160.0», без маски.
        if (AddressInput.Normalize(text) is not null)
            return null;

        var raw = (text ?? string.Empty).Trim().Trim('/').ToLowerInvariant();

        int scheme = raw.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
            raw = raw[(scheme + 3)..];

        raw = raw.Split('/')[0].Split('?')[0].TrimStart('*', '.');

        // Порт в ссылке — не часть имени.
        int colon = raw.LastIndexOf(':');
        if (colon > 0 && raw[(colon + 1)..].All(char.IsDigit))
            raw = raw[..colon];

        // Корневая точка («example.com.») — тот же сайт; вторая подряд — уже не имя.
        if (raw.EndsWith('.'))
            raw = raw[..^1];

        if (raw.Length == 0 || !raw.Contains('.') || raw.EndsWith('.') || raw.Any(char.IsWhiteSpace))
            return null;

        // Правила и движок сравнивают punycode: «пример.рф» иначе не совпал бы ни с чем.
        if (raw.Any(c => c > 127))
        {
            try
            {
                raw = new System.Globalization.IdnMapping().GetAscii(raw);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        // Последняя часть из цифр — адрес или его обрывок («144.76», ссылка на IP), а не имя:
        // правило «*.144.76.194.29» не совпадало ни с чем (владелец 15.11).
        if (raw[(raw.LastIndexOf('.') + 1)..].All(char.IsDigit))
            return null;

        return raw;
    }

    /// <summary>
    /// Имя для показа человеку: «xn--e1afmkfd.xn--p1ai» → «пример.рф». Правила и движок
    /// держат punycode, а читать его человек не может. Не разобралось — как есть.
    /// </summary>
    public static string Display(string name)
    {
        if (!name.Contains("xn--", StringComparison.OrdinalIgnoreCase))
            return name;

        // Звёздочка и ведущая точка — не часть имени для IdnMapping.
        int start = 0;
        while (start < name.Length && name[start] is '*' or '.')
            start++;

        try
        {
            return name[..start] + new System.Globalization.IdnMapping().GetUnicode(name[start..]);
        }
        catch (ArgumentException)
        {
            return name;
        }
    }
}
