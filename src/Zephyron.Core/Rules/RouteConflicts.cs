namespace Zephyron.Core.Rules;

/// <summary>Одно правило перекрывает другое, и они расходятся в маршруте.</summary>
public sealed record RouteConflict
{
    /// <summary>Правило, которое срабатывает.</summary>
    public required RoutingRule Winner { get; init; }

    /// <summary>Правило, до которого дело не доходит.</summary>
    public required RoutingRule Loser { get; init; }

    /// <summary>Любое из спорных имён — чтобы было видно, о чём речь.</summary>
    public required string Example { get; init; }

    /// <summary>Сколько имён проигравшего перекрыто.</summary>
    public required int Names { get; init; }

    /// <summary>Перекрыто целиком — проигравшее правило не действует вовсе.</summary>
    public required bool Entirely { get; init; }

    public string Difference => Winner.Mode != Loser.Mode ? "разные режимы"
        : Winner.Mode == RoutingMode.Proxy ? "разные серверы" : "разные рецепты";
}

/// <summary>
/// Ищет правила, спорящие об одном и том же имени.
/// </summary>
/// <remarks>
/// <para>
/// Молчаливая поломка, и найдена она на живом случае. В базовом наборе стоят
/// четыре правила — <c>*.chatgpt.com</c>, <c>*.openai.com</c>,
/// <c>*.oaistatic.com</c>, <c>*.oaiusercontent.com</c>, — все в туннель.
/// А в пользовательском слое лежит правило на список <c>chatgpt.txt</c>,
/// в котором те же четыре имени, и оно ведёт напрямую. Пользовательский слой
/// проверяется раньше, поэтому четыре заводских правила мертвы, и узнать
/// об этом было неоткуда: в файле они есть, в меню значатся, а не работают.
/// </para>
/// <para>
/// Спором считается не всякое перекрытие, а только расхождение в маршруте.
/// Правило на зону и правило на её поддомен с одинаковым режимом друг другу
/// не мешают — второе просто лишнее, и говорить о нём как о поломке значило бы
/// приучить пропускать этот раздел.
/// </para>
/// <para>
/// Сравниваются только правила по именам: домен с доменом, домен со списком,
/// список со списком. Правило по адресу с правилом по имени не спорит —
/// они отвечают на разные вопросы и срабатывают при разных сведениях
/// о соединении.
/// </para>
/// </remarks>
public static class RouteConflicts
{
    /// <summary>
    /// Возвращает порядок с более узкими правилами перед перекрывающими их.
    /// Исходный набор не меняется, одинаковый порядок сохраняется.
    /// </summary>
    public static IReadOnlyList<RoutingRule> RecommendedOrder(RuleSet ruleSet)
    {
        var result = ruleSet.Rules.ToList();

        foreach (var conflict in Find(ruleSet))
        {
            int winner = result.IndexOf(conflict.Winner);
            int loser = result.IndexOf(conflict.Loser);

            if (winner < 0 || loser < 0 || loser < winner)
                continue;

            result.RemoveAt(loser);
            winner = result.IndexOf(conflict.Winner);
            result.Insert(winner, conflict.Loser);
        }

        return result;
    }

    public static IReadOnlyList<RouteConflict> Find(RuleSet ruleSet)
    {
        // Порядок здесь тот же, в котором правила и вычисляются: RuleEngine.Build
        // уже разложил их по приоритету класса и по слою. Полагаться на него
        // обязательно — спор решается именно очерёдностью, и своя сортировка
        // отвечала бы на вопрос про другой движок.
        // Реестр блокировок и российские зоны (15.10) — мимо: перечень на
        // 117 тысяч имён и нижний слой «если ничто не решило» перекрыты всем,
        // что выше, по замыслу, и спором это не назвать. Владелец: «можно их
        // просто не высчитывать, как было и до этого».
        var byName = ruleSet.Rules
            .Where(r => r.Enabled && r.Match is MatchKind.Domain or MatchKind.HostList)
            .Where(r => r.Source != RuleSource.Fallback && !Services.ServiceCatalog.IsBulk(r.Value))
            .Select(rule => (Rule: rule, Zones: Zones(rule).ToList()))
            .Where(pair => pair.Zones.Count > 0)
            .ToList();

        var found = new List<RouteConflict>();

        // Первое правило, покрывающее зону, — словарём зон, а не перебором
        // всех зон всех правил выше (ZoneIndex): с реестром блокировок
        // (117 тысяч имён, 15.10) перебор шёл бы минутами.
        var index = new ZoneIndex(byName.Select(pair => pair.Zones));

        for (int loser = 1; loser < byName.Count; loser++)
        {
            var shadowed = new List<(string Name, RoutingRule By)>();

            foreach (var zone in byName[loser].Zones)
            {
                int winner = index.First(zone);

                if (winner < 0 || winner >= loser)
                    continue;

                // Первое совпавшее и решает: дальше по списку до этого
                // имени дело уже не дойдёт, и правило, стоящее третьим,
                // проигрывает не нам, а второму.
                if (DifferentDestination(byName[winner].Rule, byName[loser].Rule)
                    && !Overrides(byName[winner].Rule, byName[loser].Rule))
                {
                    shadowed.Add((zone, byName[winner].Rule));
                }
            }

            foreach (var group in shadowed.GroupBy(s => s.By))
            {
                found.Add(new RouteConflict
                {
                    Winner = group.Key,
                    Loser = byName[loser].Rule,
                    Example = group.First().Name,
                    Names = group.Count(),
                    Entirely = shadowed.Count == byName[loser].Zones.Count,
                });
            }
        }

        return found;
    }

    private static bool DifferentDestination(RoutingRule first, RoutingRule second)
    {
        if (first.Mode != second.Mode)
            return true;

        static string Server(string? value) =>
            string.IsNullOrWhiteSpace(value) || value.Equals("auto", StringComparison.OrdinalIgnoreCase) ? "auto" : value;

        return first.Mode switch
        {
            RoutingMode.Proxy => !string.Equals(Server(first.Server), Server(second.Server), StringComparison.Ordinal),
            RoutingMode.Desync => !string.Equals(first.Recipe, second.Recipe, StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    /// <summary>
    /// Выбор человека поверх заводского правила на тот же список или домен — не спор.
    /// </summary>
    /// <remarks>
    /// Так и задумано: «Маршруты» пишут свой путь сервису, а заводское правило
    /// остаётся умолчанием под ним. 14.10 карточка звала спором github.txt
    /// «через VPN» (выбор владельца) против заводского github.txt «десинк, pass»,
    /// и рядом с настоящими поломками это приучало раздел пропускать.
    /// </remarks>
    private static bool Overrides(RoutingRule winner, RoutingRule loser) =>
        winner.Source == RuleSource.User
        && loser.Source == RuleSource.Base
        && winner.Match == loser.Match
        && string.Equals(winner.Value.TrimStart('*', '.'), loser.Value.TrimStart('*', '.'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Зоны, на которые правило распространяется.</summary>
    /// <remarks>
    /// Звёздочка и точка снимаются: <c>*.chatgpt.com</c> и <c>chatgpt.com</c> —
    /// одна и та же зона, и сравнивать их как разные строки значило бы
    /// не найти самый частый вид спора.
    /// </remarks>
    private static IEnumerable<string> Zones(RoutingRule rule) => rule.Match switch
    {
        MatchKind.Domain => [rule.Value.TrimStart('*', '.')],
        MatchKind.HostList => rule.HostListDomains.Select(d => d.TrimStart('*', '.')),
        _ => [],
    };
}
