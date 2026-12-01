using Zephyron.Core.Rules;

namespace Zephyron.Proxy;

/// <summary>
/// Что делать с пином, которому не нашлось живой замены.
/// </summary>
/// <remarks>
/// Отчёт пользователя 29.11: Instagram стоял «напрямую» на пине посредника, посредник
/// перестал отдавать адреса — и сайт так и остался мёртвым: «напрямую» без пина
/// провайдер режет. Владелец 01.12: автозамена никогда не оставляет сайт «напрямую».
/// Мёртвые строки снимаются из hosts (имя снова получает настоящий адрес), а маршрут
/// «напрямую», державшийся на этом пине, переходит на десинк — путь без VPN.
/// </remarks>
public static class PinFallback
{
    /// <summary>Снимает мёртвые пины и переводит их маршруты «напрямую» на десинк.</summary>
    /// <returns>Какие маршруты переведены — словами; пусто — маршруты не менялись.</returns>
    public static IReadOnlyList<string> Apply(IReadOnlyCollection<string> dead, string? hostsPath = null, string? rulesPath = null)
    {
        if (dead.Count == 0)
            return [];

        var deadNames = new HashSet<string>(dead, StringComparer.OrdinalIgnoreCase);
        // Снимаются только пины маршрутов с пометкой «пин посредника»: прочие строки блока
        // (пины, прибитые человеком без маршрута) — его решение, их не трогаем.
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var moved = new List<string>();
        var file = UserRulesFile.Load(rulesPath);

        foreach (var entry in file.Entries
                     .Where(e => !e.Off && e.Special == SpecialRoute.RelayPin && e.PinHosts is { Count: > 0 } hosts && hosts.Keys.Any(deadNames.Contains))
                     .ToList())
        {
            // Снимается весь пин сервиса, а не одно имя: половина имён на пине, половина
            // на десинке — сервис открывался бы через раз.
            names.UnionWith(entry.PinHosts!.Keys);

            if (entry.Mode == RoutingMode.Direct)
            {
                file.Set(entry.Match, entry.Value, RoutingMode.Desync);
                moved.Add((entry.Match == MatchKind.HostList
                    ? Path.GetFileNameWithoutExtension(entry.Value)
                    : DomainInput.Display(entry.Value.TrimStart('*', '.'))) + " → десинк");
            }
            else
            {
                file.SetSpecial(entry.Match, entry.Value, entry.Mode, special: null);
            }
        }

        if (names.Count == 0)
            return [];

        // Сперва hosts: маршрут без пина без живого адреса не открыл бы ничего, а пин без маршрута безвреден.
        HostsEditor.Unpin(names, hostsPath);
        file.Save();

        return moved;
    }
}
