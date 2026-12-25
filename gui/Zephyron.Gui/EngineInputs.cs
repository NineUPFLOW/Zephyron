using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Zephyron.Core;
using Zephyron.Core.Rules;

namespace Zephyron.Gui;

/// <summary>
/// Отпечаток того, по чему работают движки: свои маршруты и настройки, влияющие на них.
/// </summary>
/// <remarks>
/// <para>
/// Предложение «перезапустить движки» прежде снималось проверкой «режим совпадает
/// с работающим» — а после смены маршрута, DNS или пула режим тот же, и метка
/// «Ждёт перезапуска» гасла через три секунды, хотя движки работали по старой
/// настройке (владелец 14.11: «логика какая-то неверная»). И наоборот: вернул
/// настройку как было — предложение висело.
/// </para>
/// <para>
/// Теперь при запуске движков отпечаток записывается (<see cref="Record"/>), а ждать
/// перезапуска есть чего, только пока нынешний отпечаток от него отличается
/// (<see cref="Differs"/>). Окно, вид и то, что движок меняет на лету (сервер выхода,
/// автоподбор сервера), в отпечаток не входят.
/// </para>
/// </remarks>
internal static class EngineInputs
{
    public static string DefaultPath => Path.Combine("runtime", "engine-inputs.txt");

    /// <summary>Поля настроек, которые движки не читают или меняют на лету.</summary>
    private static readonly HashSet<string> NotEngine = new(StringComparer.OrdinalIgnoreCase)
    {
        "WindowMaximized", "OfferDiscordRestart", "LearnDiscordVoice", "AutoInstallUpdates",
        "LearnRobloxServers", "LearnArcRaidersServers", "RouteFolders", "RouteOrder", "MadeFolders",
        "FolderLabels", "PreferredServer", "AutoPickExit", "ServerMemoryDays",
        "MeasureOnStart", "Theme", "ThemeBackgroundShown", "ThemeBlur", "ThemeDimSteps", "TrayBlur",
        "TrayDensity", "UiFont", "UiScale", "AdvancedUi", "CheckForUpdates", "DismissedUpdate", "OnboardingDone",
        "SupportCardHidden", "Animations", "HomeFullWidth", "Effects", "HideOwnAddress", "LoadFailed",
        "VerifyTrafficReset", "GameFilterReset", "TelegramProxyAutoReset", "ProgramRulesRemoved",
        "RemovedProgramRules", "LastRunVersion",
        // Метки одноразовых миграций: сами по себе движки не меняют. LogsEnabled и AutoPickExcluded
        // движок читает (аргументы супервизора, DeadServerTags) — их тут нет намеренно.
        "PresetV11Lite", "PresetV12Lite", "PresetAdaptive", "WarpIsPath",
    };

    /// <summary>Отпечаток нынешних маршрутов и настроек.</summary>
    public static string Current(string? settingsPath = null, string? rulesPath = null)
    {
        return Capture(settingsPath, rulesPath, null);
    }

    private static string Section(string key) => key switch
    {
        "Mode" or "TunnelEnabled" or "DesyncEnabled" => "Режим",
        "PresetName" or "GameFilter" => "Пресет",
        _ when key.Contains("Dns", StringComparison.OrdinalIgnoreCase) => "DNS",
        _ when key.StartsWith("Warp", StringComparison.OrdinalIgnoreCase) => "WARP",
        _ when key.StartsWith("Telegram", StringComparison.OrdinalIgnoreCase) => "Telegram",
        _ when key.StartsWith("Tunnel", StringComparison.OrdinalIgnoreCase) || key.StartsWith("Vpn", StringComparison.OrdinalIgnoreCase) => "VPN",
        _ => "Другие настройки",
    };

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static string Capture(string? settingsPath, string? rulesPath, Dictionary<string, string>? sections)
    {
        var groups = new Dictionary<string, StringBuilder>();
        var text = new StringBuilder();
        var rules = rulesPath ?? UserRulesFile.DefaultPath;

        if (File.Exists(rules))
            text.Append(File.ReadAllText(rules));

        if (sections is not null)
            sections["Маршруты"] = Hash(text.ToString());
        text.Append('\n');

        var settings = settingsPath ?? AppSettings.DefaultPath;

        if (File.Exists(settings) && JsonNode.Parse(File.ReadAllText(settings)) is JsonObject json)
        {
            foreach (var (key, value) in json.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (NotEngine.Contains(key))
                    continue;

                var line = key + "=" + value?.ToJsonString() + "\n";
                text.Append(line);
                if (sections is not null)
                {
                    var group = Section(key);
                    if (!groups.TryGetValue(group, out var fields))
                        groups[group] = fields = new StringBuilder();
                    fields.Append(line);
                }
            }
        }

        if (sections is not null)
            foreach (var group in groups)
                sections[group.Key] = Hash(group.Value.ToString());
        return Hash(text.ToString());
    }

    /// <summary>Записывает отпечаток, по которому движки сейчас поднимаются.</summary>
    public static void Record(string? path = null, string? settingsPath = null, string? rulesPath = null)
    {
        try
        {
            var target = path ?? DefaultPath;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
            var sections = new Dictionary<string, string>();
            var fingerprint = Capture(settingsPath, rulesPath, sections);
            AtomicFile.WriteAllText(target, fingerprint + "\n" + System.Text.Json.JsonSerializer.Serialize(sections));
        }
        catch (Exception)
        {
            // Не записалось — Differs ответит «да», и предложение будет как прежде.
        }
    }

    /// <summary>
    /// Отличаются ли нынешние настройки от тех, с которыми подняты движки;
    /// отпечатка нет (движки подняты прежней версией) — считаем, что отличаются.
    /// </summary>
    public static bool Differs(string? path = null)
    {
        try
        {
            var target = path ?? DefaultPath;
            return !File.Exists(target) || File.ReadLines(target).FirstOrDefault()?.Trim() != Current();
        }
        catch (Exception)
        {
            return true;
        }
    }

    internal static string PendingSummary(string? path = null, string? settingsPath = null, string? rulesPath = null)
    {
        try
        {
            var line = File.ReadLines(path ?? DefaultPath).Skip(1).FirstOrDefault();
            if (line is null)
                return "";
            var saved = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(line);
            if (saved is null)
                return "";
            var current = new Dictionary<string, string>();
            Capture(settingsPath, rulesPath, current);
            string[] names = ["Режим", "Пресет", "Маршруты", "DNS", "WARP", "VPN", "Telegram", "Другие настройки"];
            return string.Join(", ", names.Where(key => current.GetValueOrDefault(key) != saved.GetValueOrDefault(key)));
        }
        catch (Exception)
        {
            return "";
        }
    }
}
