using System.Windows.Media;
using Zephyron.Gui.Views;
using Xunit;

namespace Zephyron.Gui.Tests;

/// <summary>
/// Раскладка списка маршрутов, в том числе по методу.
/// </summary>
/// <remarks>
/// Просьба владельца 21.09. Порядок каталога отвечает на «что ломается
/// чаще», алфавит — на «где тут Zoom», а метод на третий вопрос: «что
/// у меня вообще идёт через VPN». Перебирать ради него семьдесят строк
/// и читать подпись у каждой — ровно та работа, которую делают за человека.
/// </remarks>
public sealed class RouteOrderTests
{
    private static PartRow Part(int choice) => new()
    {
        Key = "hostlist|список",
        Title = "часть",
        Detail = "часть",
        Mode = "режим",
        Color = Brushes.Transparent,
        Choice = choice,
        Applied = choice,
        CanRoute = true,
        CanPin = true,
        Letter = "Ч",
    };

    private static ServiceRow Service(string name, params int[] choices) =>
        new(name, choices.Select(Part).ToList());

    /// <summary>0 — напрямую, 1 — десинк, 2 — через VPN.</summary>
    private static readonly ServiceRow[] Rows =
    [
        Service("Ябло", 2),
        Service("Апельсин", 1),
        Service("Банан", 0),
        Service("Вишня", 2),
    ];

    [Fact]
    public void The_catalogue_order_is_left_alone()
    {
        // Сверху то, что ломается чаще, — порядок не случаен и трогать
        // его без просьбы нельзя.
        var order = RouteOrder.Apply(Rows, RouteOrderBy.Catalog);

        Assert.Equal(Rows.Select(r => r.Name), order.Select(r => r.Name));
    }

    [Fact]
    public void By_name_is_by_name()
    {
        var order = RouteOrder.Apply(Rows, RouteOrderBy.Name);

        Assert.Equal(["Апельсин", "Банан", "Вишня", "Ябло"], order.Select(r => r.Name));
    }

    [Fact]
    public void Own_routes_go_first_and_the_rest_keep_catalogue_order()
    {
        var mine = new ServiceRow("Моя", [Part(0) with { Own = true }]);
        var order = RouteOrder.Apply([Rows[0], mine, Rows[1]], RouteOrderBy.Own);

        Assert.Equal(["Моя", "Ябло", "Апельсин"], order.Select(r => r.Name));
    }

    [Fact]
    public void The_filter_dialog_and_the_enum_agree()
    {
        // Tag пунктов окна «Фильтры» — номера перечисления.
        Assert.Equal(0, (int)RouteOrderBy.Catalog);
        Assert.Equal(1, (int)RouteOrderBy.Name);
        Assert.Equal(2, (int)RouteOrderBy.Own);
    }
}