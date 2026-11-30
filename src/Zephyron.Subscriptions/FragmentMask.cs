using System.Text.Json;

namespace Zephyron.Subscriptions;

/// <summary>
/// Маска <c>fragment</c> для приветствия TLS (<c>finalmask.tcp</c> Xray, параметр <c>fm</c> ссылки).
/// </summary>
/// <remarks>
/// Замер 30.11 на подписке владельца: серверы с такой маской у оператора без неё не отвечают
/// (рукопожатие доходит, трафик нет), с ней — отвечают; клиент Xray режет приветствие сам.
/// Длину и паузу мы не переносим: sing-box подбирает их сам.
/// </remarks>
public static class FragmentMask
{
    /// <summary>Из параметра <c>fm</c> ссылки — JSON вида <c>{"tcp":[{"type":"fragment",...}]}</c>.</summary>
    public static bool InLink(string? fm)
    {
        if (string.IsNullOrWhiteSpace(fm))
            return false;

        try
        {
            using var document = JsonDocument.Parse(fm);
            return Has(document.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Из <c>streamSettings</c> конфига Xray.</summary>
    public static bool InXray(JsonElement stream) =>
        stream.ValueKind == JsonValueKind.Object
        && stream.TryGetProperty("finalmask", out var mask)
        && Has(mask);

    private static bool Has(JsonElement masks) =>
        masks.ValueKind == JsonValueKind.Object
        && masks.TryGetProperty("tcp", out var tcp)
        && tcp.ValueKind == JsonValueKind.Array
        && tcp.EnumerateArray().Any(m =>
            m.ValueKind == JsonValueKind.Object
            && m.TryGetProperty("type", out var type)
            && type.ValueKind == JsonValueKind.String
            && string.Equals(type.GetString(), "fragment", StringComparison.OrdinalIgnoreCase));
}
