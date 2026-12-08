using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Zephyron.Gui.Views;

/// <summary>Строка окна «Сервер для VPN».</summary>
public sealed class PickItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string? Tag { get; init; }

    public string Name { get; init; } = string.Empty;

    /// <summary>Строка для поиска: имя, тег и код страны в нижнем регистре.</summary>
    public string Haystack { get; init; } = string.Empty;

    public BitmapImage? Flag { get; init; }

    public Visibility FlagShown => Flag is null ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Буквы страны, когда флага нет.</summary>
    public string Mark { get; init; } = string.Empty;

    public Visibility MarkShown => Flag is null && Mark.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public string Ping { get; init; } = string.Empty;

    /// <summary>Мелко под именем: «VLESS · TCP · TLS».</summary>
    public string Spec { get; init; } = string.Empty;

    public string? PingTip { get; init; }

    public Visibility PingDotShown { get; init; } = Visibility.Collapsed;

    public Brush PingBrush { get; init; } = Brushes.Gray;

    public Visibility StarShown => Visibility.Visible;

    private bool _favorite;

    public bool Favorite
    {
        get => _favorite;
        set
        {
            _favorite = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }

    public string StarText => Favorite ? "★" : "☆";

    /// <summary>Цвет заполненной звёздочки (.star.on прототипа).</summary>
    internal static readonly Brush StarOn = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xC8, 0x3D)));

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    public Brush StarBrush => Favorite ? StarOn : (Brush)Application.Current.FindResource("Faint");
}

/// <summary>
/// «Сервер для VPN»: поиск и все серверы с задержкой; щелчок выбирает, звёздочка — в «Быструю смену».
/// </summary>
/// <remarks>
/// Окно ничего не пишет само: выбор отдаёт вкладке (<see cref="ChosenTag"/>),
/// а звёздочку переключает функция вкладки — она же держит предел в восемь серверов.
/// </remarks>
public partial class ServerPickerWindow : Window
{
    private readonly Func<string, bool?> _toggleFavorite;
    private readonly ICollectionView _view;

    /// <summary>Выбранный сервер; <c>null</c> — не выбран.</summary>
    public string? ChosenTag { get; private set; }

    /// <param name="items">Серверы списком.</param>
    /// <param name="toggleFavorite">Переключает избранное; вернёт новое состояние, <c>null</c> — нельзя (предел).</param>
    /// <param name="emptyText">Что сказать, когда выбирать не из чего; <c>null</c> — обычное «Ничего не нашлось».</param>
    public ServerPickerWindow(IReadOnlyList<PickItem> items, Func<string, bool?> toggleFavorite, string? emptyText = null)
    {
        InitializeComponent();

        _toggleFavorite = toggleFavorite;
        _view = CollectionViewSource.GetDefaultView(items);
        _view.Filter = Match;
        List.ItemsSource = _view;

        if (items.Count == 0 && emptyText is not null)
        {
            Empty.Text = emptyText;
            Empty.TextWrapping = TextWrapping.Wrap;
            Empty.Visibility = Visibility.Visible;
            Search.Visibility = Visibility.Collapsed;
        }

        Loaded += (_, _) => Search.Focus();
    }

    private bool Match(object item)
    {
        var query = Search?.Text.Trim();

        return string.IsNullOrEmpty(query)
            || ((PickItem)item).Haystack.Contains(query, StringComparison.CurrentCultureIgnoreCase);
    }

    private void OnSearch(object sender, TextChangedEventArgs e)
    {
        _view.Refresh();
        Empty.Visibility = _view.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnPick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PickItem item })
            return;

        ChosenTag = item.Tag;
        DialogResult = true;
    }

    private void OnStar(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PickItem { Tag: { } tag } item })
            return;

        if (_toggleFavorite(tag) is { } now)
            item.Favorite = now;
    }
}
