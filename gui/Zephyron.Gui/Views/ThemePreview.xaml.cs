using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Zephyron.Core;
using Zephyron.Core.Themes;

namespace Zephyron.Gui.Views;

/// <summary>Предпросмотр темы настоящими элементами окна, перекрашенными её ресурсами.</summary>
/// <remarks>
/// В редакторе (<see cref="Placeable"/>) картинку темы укладывают прямо здесь (владелец 02.12: «это должно
/// быть прям в предпросмотре»): тянуть — двигать, колесо — размер. Расчёт тот же, что у окна
/// (<see cref="SideArtLayout"/>, <see cref="HomePlacement"/>), а предпросмотр — в пропорциях развёрнутого окна.
/// </remarks>
public partial class ThemePreview : UserControl
{
    private Theme? _shown;
    private string? _imagePath;
    private BitmapSource? _image;
    private (double X, double Y, double Size)? _place;
    private double _dim = 1;

    /// <summary>Картинку переложили: доли окна (центр) и размер — как в теме (HomeX, HomeY, HomeSize).</summary>
    public event Action<double, double, double>? Placed;

    public ThemePreview()
    {
        InitializeComponent();

        // Значения у пунктов меню — как в окне («Вкл» акцентом, число маршрутов).
        foreach (var (item, text) in new[] { (NavVpn, "Вкл"), (NavDesync, "Вкл"), (NavRoutes, "49 маршрутов") })
        {
            var label = new TextBlock { Text = text, FontSize = 16 };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            Slots.SetValue(item, label);
        }

        Lanes.Show(HomeState.Running, HomeState.Running, HomeState.Running);
    }

    /// <summary>Укладка картинки мышью: включается редактором.</summary>
    public bool Placeable { get; set; }

    /// <summary>Показывает тему: её цвета, шрифты и фон; <paramref name="tile"/> — кадр живого фона (у видео).</summary>
    public void Show(Theme? theme, ThemeTile? tile)
    {
        if (theme is null || ReferenceEquals(theme, _shown))
            return;

        _shown = theme;

        try
        {
            // Без стекла: размытие картинки под карточками — самое тяжёлое в сборке темы, и с ним
            // ползунок прозрачности в редакторе дёргался (владелец 02.12). Прозрачность блоков видна и так.
            var problems = new List<string>();
            var look = Appearance.From(AppSettings.Load(AppSettings.DefaultPath)) with { Blur = false };
            var dictionary = Themes.Build(theme, problems, look);

            // Живой фон предпросмотру не нужен: кадр берётся из плитки, а плеер, собранный Build, освобождается.
            BackdropVideo.Discard(dictionary);
            Holder.Resources = dictionary;
        }
        catch (Exception)
        {
            // Тема не собралась — предпросмотр остаётся прежним; почему, скажет выбор темы.
        }

        var art = theme.Background;
        _dim = art?.Dim ?? 1;

        if (art is { IsVideo: false })
        {
            if (art.Image != _imagePath)
            {
                _imagePath = art.Image;
                _image = Load(art.Image);
            }

            _place = art.HomePlaced ? (art.HomeX!.Value, art.HomeY!.Value, art.HomeSize!.Value) : null;
        }
        else
        {
            _imagePath = null;
            _image = art is not null && tile?.Image is ImageBrush { ImageSource: BitmapSource poster } ? poster : null;
            _place = null;
        }

        Grip.Visibility = Placeable && art is { IsVideo: false } && _image is not null ? Visibility.Visible : Visibility.Collapsed;
        Lay();
    }

    private static BitmapSource? Load(string path)
    {
        try
        {
            var picture = new BitmapImage();
            picture.BeginInit();
            picture.UriSource = new Uri(path);
            picture.DecodePixelWidth = 1280;
            picture.CacheOption = BitmapCacheOption.OnLoad;
            picture.EndInit();
            picture.Freeze();
            return picture;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private double Aspect => _image is { PixelWidth: > 0, PixelHeight: > 0 } p ? (double)p.PixelWidth / p.PixelHeight : 1;

    /// <summary>Где картинка: уложенная — по укладке, иначе на всё окно (заполнением).</summary>
    private Rect Where()
    {
        double w = Holder.Width, h = Holder.Height;
        var (left, top, width, height) = _place is { } p
            ? SideArtLayout.Place(w, h, Aspect, p.X, p.Y, p.Size)
            : SideArtLayout.Fit(w, h, w / 2, Aspect);

        return new Rect(left, top, width, height);
    }

    /// <summary>Раскладывает картинку, градиент под ней и затемнение — как окно (MainWindow.ShowPlacedArt).</summary>
    private void Lay()
    {
        if (_image is null)
        {
            Art.Fill = Ground.Fill = null;
            Art.OpacityMask = null;
            ArtDim.Opacity = 1;
            return;
        }

        var place = Where();
        var backdrop = Holder.Resources["BackdropColor"] is Color c ? new ThemeColor(255, c.R, c.G, c.B) : new ThemeColor(255, 23, 23, 23);

        // Протяжка зовёт это десятки раз в секунду: кисти и маска создаются раз на картинку и только
        // сдвигаются, а градиент (средний цвет по всем точкам картинки) считается раз на картинку и фон.
        if (_brush?.ImageSource != _image)
        {
            _brush = new ImageBrush(_image) { Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.Absolute };
            _mask = null;
            _ground = null;
        }

        _brush.Viewport = place;
        Art.Fill = _brush;

        if (_place is null)
        {
            Ground.Fill = null;
            Art.OpacityMask = null;
        }
        else
        {
            if (_ground is null || _groundFor != backdrop)
            {
                _ground = HomePlacement.Ground(_image, backdrop);
                _groundFor = backdrop;
            }

            _mask ??= (TileBrush)HomePlacement.Feather(place);
            _mask.Viewport = place;
            Ground.Fill = _ground;
            Art.OpacityMask = _mask;
        }

        ArtDim.Opacity = _dim;
    }

    private ImageBrush? _brush;
    private TileBrush? _mask;
    private Brush? _ground;
    private ThemeColor _groundFor;

    /// <summary>Укладка задана снаружи (ползунок размера, «На весь экран»).</summary>
    public void Place((double X, double Y, double Size)? place)
    {
        _place = place;
        Lay();
    }

    /// <summary>Текущее место картинки долями окна — чтобы первая протяжка начиналась без прыжка.</summary>
    public (double X, double Y, double Size) Current()
    {
        if (_place is { } p)
            return p;

        var r = Where();
        var (x, y, size) = SideArtLayout.Measure(Holder.Width, Holder.Height, (r.Left, r.Top, r.Width, r.Height));
        return (Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1), Math.Clamp(size, SideArtLayout.MinSize, SideArtLayout.MaxSize));
    }

    private bool _dragging;
    private Point _from;
    private (double X, double Y) _start;

    private void OnGripDown(object sender, MouseButtonEventArgs e)
    {
        var p = Current();
        _place = p;
        _dragging = true;
        _from = e.GetPosition(Holder);
        _start = (p.X, p.Y);
        Grip.CaptureMouse();
        e.Handled = true;
    }

    private void OnGripMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || _place is not { } p)
            return;

        var shift = e.GetPosition(Holder) - _from;
        var moved = (Math.Clamp(_start.X + shift.X / Holder.Width, 0, 1), Math.Clamp(_start.Y + shift.Y / Holder.Height, 0, 1), p.Size);
        _place = moved;
        Lay();
        Placed?.Invoke(moved.Item1, moved.Item2, moved.Item3);
    }

    private void OnGripUp(object sender, MouseButtonEventArgs e)
    {
        _dragging = false;
        Grip.ReleaseMouseCapture();
    }

    private void OnGripWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        var p = Current();
        var size = Math.Clamp(p.Size * Math.Pow(1.1, e.Delta / 120.0), SideArtLayout.MinSize, SideArtLayout.MaxSize);
        _place = (p.X, p.Y, size);
        Lay();
        Placed?.Invoke(p.X, p.Y, size);
    }
}
