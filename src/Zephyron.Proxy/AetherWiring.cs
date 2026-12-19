using System.Text;
using System.Text.Json;
using Zephyron.Core;

namespace Zephyron.Proxy;

/// <summary>
/// Проводка движка aether: порт его SOCKS-входа, порт детура и весь ли выход идёт через посредника.
/// </summary>
/// <remarks>
/// <para>
/// Числа собирает окно при сборке конфига туннеля — там выбираются свободные
/// порты и сервер-посредник WARP, — и они же уходят в конфиг sing-box: у
/// WARP-выхода адрес <see cref="SocksPort"/>, у входа <c>warp-detour</c> —
/// <see cref="DetourPort"/>. Служба надзора (<c>AetherService</c>) читает их
/// отсюда, а не пересчитывает выбор посредника сама: источник один, и
/// разъехаться они не могут.
/// </para>
/// <para>
/// Тот же канал-файл, что у остальных (<c>runtime/*.json</c>): записка
/// перезапуска (<c>AetherRestartNote</c>) — рядом. Читается заново на каждый
/// старт службы, так что смена способа подхватывается перезапуском без
/// пересборки конфига.
/// </para>
/// </remarks>
public sealed record AetherWiring(
    int SocksPort,
    int? DetourPort,
    bool ExitThroughDetour,
    int CarrierPort = SingBoxOptions.DefaultAetherCarrierPort)
{
    public static string DefaultPath => Path.Combine("runtime", "aether.json");

    /// <summary>Проводка из файла; файла нет — умолчание: движок на своём порту, без посредника.</summary>
    public static AetherWiring Load(string? path = null)
    {
        var file = Path.GetFullPath(path ?? DefaultPath);

        try
        {
            if (!File.Exists(file))
                return Default;

            using var document = JsonDocument.Parse(File.ReadAllText(file));
            var root = document.RootElement;

            int socks = root.TryGetProperty("SocksPort", out var socksPort)
                && socksPort.ValueKind == JsonValueKind.Number
                && socksPort.TryGetInt32(out var parsed) && parsed is > 0 and <= 65535
                ? parsed
                : SingBoxOptions.DefaultAetherSocksPort;

            // ValueKind обязателен: TryGetInt32 на null бросает InvalidOperationException,
            // а не возвращает false. Из-за этого «DetourPort»: null в проводке ронял
            // запуск aether (журнал: «target element has type 'Null'»).
            int? detour = root.TryGetProperty("DetourPort", out var detourPort)
                && detourPort.ValueKind == JsonValueKind.Number
                && detourPort.TryGetInt32(out var via) && via is > 0 and <= 65535
                ? via
                : null;

            bool exit = root.TryGetProperty("ExitThroughDetour", out var exitThrough) && exitThrough.ValueKind == JsonValueKind.True;

            // Старая проводка поля не знает — порт носителя остаётся умолчанием.
            int carrier = root.TryGetProperty("CarrierPort", out var carrierPort)
                && carrierPort.ValueKind == JsonValueKind.Number
                && carrierPort.TryGetInt32(out var carrierValue) && carrierValue is > 0 and <= 65535
                ? carrierValue
                : SingBoxOptions.DefaultAetherCarrierPort;

            return new AetherWiring(socks, detour, exit, carrier);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return Default;
        }
    }

    /// <summary>Умолчание: свой порт, без посредника — так жил бы WARP без подписки.</summary>
    public static AetherWiring Default => new(SingBoxOptions.DefaultAetherSocksPort, null, false, SingBoxOptions.DefaultAetherCarrierPort);

    /// <summary>Записать файл атомарно: служба читает его при каждом старте.</summary>
    public static void Save(string path, AetherWiring wiring) =>
        AtomicFile.WriteAllText(
            Path.GetFullPath(path),
            JsonSerializer.Serialize(wiring, new JsonSerializerOptions { WriteIndented = true }),
            new UTF8Encoding(false));
}
