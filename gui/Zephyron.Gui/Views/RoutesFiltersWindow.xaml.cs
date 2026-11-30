using System.Windows;
using System.Windows.Controls;

namespace Zephyron.Gui.Views;

/// <summary>
/// «Фильтры» маршрутов: путь, порядок, показ выключенных. Выбор применяется страницей по закрытии.
/// </summary>
internal sealed partial class RoutesFiltersWindow : Window
{
    /// <summary>Отбор по пути: <c>null</c> — все, иначе <see cref="PartRow.Applied"/> (0 напрямую, 1 десинк, 2 VPN).</summary>
    public int? Route { get; private set; }

    public RouteOrderBy Order { get; private set; }

    public bool ShowOff { get; private set; }

    public RoutesFiltersWindow(int? route, RouteOrderBy order, bool showOff)
    {
        InitializeComponent();

        (Route, Order, ShowOff) = (route, order, showOff);

        (route switch { 0 => PathDirect, 1 => PathDesync, 2 => PathVpn, _ => PathAll }).IsChecked = true;
        (order switch { RouteOrderBy.Name => OrderName, RouteOrderBy.Own => OrderOwn, _ => OrderCatalog }).IsChecked = true;
        Off.IsChecked = showOff;
    }

    private void OnPath(object sender, RoutedEventArgs e) =>
        Route = sender is FrameworkElement { Tag: string tag } && int.TryParse(tag, out var route) ? route : null;

    private void OnOrder(object sender, RoutedEventArgs e) =>
        Order = sender is FrameworkElement { Tag: string tag } && Enum.TryParse<RouteOrderBy>(tag, out var order) ? order : RouteOrderBy.Catalog;

    private void OnOff(object sender, RoutedEventArgs e) => ShowOff = Off.IsChecked == true;

    private void OnDone(object sender, RoutedEventArgs e) => Close();
}
