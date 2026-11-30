using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Zephyron.Gui.Views;

/// <summary>
/// Кружок со значком сайта (.logo прототипа): значок из кэша <see cref="SiteIcons"/>, пока его нет — первая буква имени.
/// </summary>
/// <remarks>
/// Значок, которого нет в кэше, запрашивается у самого сайта (по четыре разом на всё приложение).
/// Общий для страниц «Проверка блокировок», «Файл hosts», «Наблюдение», «DNS».
/// </remarks>
public sealed class SiteLogo : Border
{
    public static readonly DependencyProperty HostProperty = DependencyProperty.Register(
        nameof(Host), typeof(string), typeof(SiteLogo), new PropertyMetadata(null, (d, _) => ((SiteLogo)d).Refresh()));

    /// <summary>Спрашивать ли значок у сайта; нет — берётся только то, что уже в кэше.</summary>
    public bool Fetch { get; set; } = true;

    private static readonly SemaphoreSlim Slots = new(4);

    private readonly TextBlock _letter = new()
    {
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private int _generation;

    public SiteLogo()
    {
        Width = Height = 24;
        CornerRadius = new CornerRadius(12);
        Child = _letter;
        SetResourceReference(BackgroundProperty, "AccentSeg");
        VerticalAlignment = VerticalAlignment.Center;
        Unloaded += (_, _) => _generation++;
    }

    public string? Host
    {
        get => (string?)GetValue(HostProperty);
        set => SetValue(HostProperty, value);
    }

    private void Refresh()
    {
        int generation = ++_generation;
        var host = Host?.Trim();

        _letter.Text = string.IsNullOrEmpty(host) ? string.Empty : char.ToUpperInvariant(host[0]).ToString();

        if (string.IsNullOrEmpty(host) || !host.Contains('.') || char.IsDigit(host[^1]))
        {
            Plain();
            return;
        }

        if (SiteIcons.Cached(host) is { } icon)
        {
            Show(icon);
            return;
        }

        Plain();

        if (SiteIcons.Known(host))
            return;

        _ = LoadAsync(new WeakReference<SiteLogo>(this), host, generation);
    }

    /// <summary>Статический и со слабой ссылкой: ждущая сети загрузка не должна держать страницу в памяти.</summary>
    private static async Task LoadAsync(WeakReference<SiteLogo> logo, string host, int generation)
    {
        // Свойства XAML ставятся по очереди: Fetch читается после того, как все они уже стоят.
        await Task.Yield();

        if (!logo.TryGetTarget(out var start) || !start.Fetch)
            return;

        start = null;
        await Slots.WaitAsync();

        try
        {
            var icon = await SiteIcons.ForAsync(host, CancellationToken.None);

            if (icon is not null && logo.TryGetTarget(out var target) && generation == target._generation)
                target.Dispatcher.Invoke(() => target.Show(icon));
        }
        catch (Exception)
        {
            // Значок — украшение: нет его, остаётся буква.
        }
        finally
        {
            Slots.Release();
        }
    }

    private void Show(ImageSource icon)
    {
        _letter.Visibility = Visibility.Collapsed;
        Background = new ImageBrush(icon) { Stretch = Stretch.UniformToFill };
    }

    private void Plain()
    {
        _letter.Visibility = Visibility.Visible;
        SetResourceReference(BackgroundProperty, "AccentSeg");
    }
}
