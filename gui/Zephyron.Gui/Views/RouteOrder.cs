namespace Zephyron.Gui.Views;

/// <summary>Чем раскладывать список сервисов («Фильтры» → «Порядок»). Номера совпадают с Tag в RoutesFiltersWindow.</summary>
internal enum RouteOrderBy
{
    /// <summary>Порядок каталога: сверху то, что ломается чаще.</summary>
    Catalog = 0,

    /// <summary>По названию.</summary>
    Name = 1,

    /// <summary>Свои папки, программы и маршруты — сверху, остальное как в каталоге.</summary>
    Own = 2,
}

/// <summary>Раскладка списка маршрутов; чистая функция, проверяется без окна.</summary>
internal static class RouteOrder
{
    public static IReadOnlyList<ServiceRow> Apply(IEnumerable<ServiceRow> rows, RouteOrderBy by) => by switch
    {
        RouteOrderBy.Name =>
            rows.OrderBy(s => s.Shown, StringComparer.CurrentCultureIgnoreCase).ToList(),

        // OrderBy устойчив: внутри каждой группы остаётся порядок каталога.
        RouteOrderBy.Own =>
            rows.OrderBy(s => s.Made || s.Program is not null || s.Parts.Any(p => p.Own) ? 0 : 1).ToList(),

        _ => rows.ToList(),
    };
}
