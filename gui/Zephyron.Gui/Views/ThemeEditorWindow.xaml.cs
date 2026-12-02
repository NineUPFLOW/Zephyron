using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Zephyron.Core.Themes;

namespace Zephyron.Gui.Views;

/// <summary>
/// Редактор темы по прототипу: название, фон, акцент, светлая тема; для опытных — текст,
/// прозрачность блоков и каждый остальной цвет окна по отдельности.
/// </summary>
/// <remarks>
/// <para>
/// Ничего не пишет на диск и окно не перекрашивает: правит черновик «Оформления». Каждая правка
/// уходит событием <see cref="Edited"/> — предпросмотр перерисовывается, а на диск тема ложится
/// по «Применить» (ThemeWriter). Встроенная тема не перезаписывается: черновик от неё сохранится копией.
/// </para>
/// <para>
/// От старого редактора (шестнадцать цветов, картинка, укладка на «Обзоре») остались только цвета,
/// которых хватает прототипу; остальные слоты выводятся из фона, текста и акцента.
/// </para>
/// </remarks>
public partial class ThemeEditorWindow : Window
{
    private readonly Theme _from;
    private readonly string? _editing;
    private readonly bool _lightAtStart;

    private ThemeColor _bg, _accent, _text;
    private bool _light;
    private bool _ready;

    /// <summary>Слоты, поправленные «Исправить плохо читаемое» сверх текста и акцента.</summary>
    private Dictionary<string, ThemeColor> _extra = [];

    /// <summary>Тема, которую собрали; <c>null</c> — отменили.</summary>
    public Theme? Result { get; private set; }

    /// <summary>Имя папки правимой своей темы; <c>null</c> — новая (или копия встроенной).</summary>
    public string? EditingId => _editing;

    /// <summary>Правка видна сразу — предпросмотр «Оформления» перерисовывается.</summary>
    public event Action<Theme>? Edited;

    /// <param name="from">Тема, с которой начинаем.</param>
    /// <param name="editing">Имя папки правимой своей темы; <c>null</c> — новая.</param>
    public ThemeEditorWindow(Theme from, string? editing)
    {
        InitializeComponent();
        _previewTimer.Tick += ShowPending;
        Preview.Placeable = true;
        Preview.Placed += OnPreviewPlaced;
        Closed += (_, _) => _previewTimer.Stop();

        // Окно по содержимому, но не выше рабочей области экрана: середина прокручивается.
        MaxHeight = SystemParameters.WorkArea.Height - 40;

        _from = from;
        _editing = editing;
        _bg = from[ThemeSlots.Backdrop];
        _accent = from[ThemeSlots.Accent];
        _text = from[ThemeSlots.Text];
        _light = _lightAtStart = _bg.Luminance > 0.5;

        Title = editing is null ? "Новая тема" : "Править тему";
        NameField.Text = editing is null ? from.Name + " — моя" : from.Name;

        Alpha.Value = Math.Clamp(Math.Round(100 * (1 - from[ThemeSlots.Surface].A / 255.0) / 5) * 5, 0, 40);
        LightSwitch.IsChecked = _light;

        _art = from.Background;
        StartArt();

        _ready = true;
        ShowSwatches();
        Preview.Show(from, ThemeTile.From(new ThemeLoad("draft", string.Empty, from, []), chosen: true, key => (Brush)FindResource(key)));
    }

    private static Color Of(ThemeColor c) => Color.FromArgb(c.A, c.R, c.G, c.B);

    private static ThemeColor Mix(ThemeColor from, ThemeColor to, double share) => new(
        255,
        (byte)Math.Round(from.R + (to.R - from.R) * share),
        (byte)Math.Round(from.G + (to.G - from.G) * share),
        (byte)Math.Round(from.B + (to.B - from.B) * share));

    /// <summary>Цвета, которые правятся по одному сверх фона, акцента и текста.</summary>
    private static readonly (string Slot, string Label)[] Slots =
    [
        (ThemeSlots.Surface, "Карточки"),
        (ThemeSlots.Raised, "Меню и всплывающее"),
        (ThemeSlots.Border, "Рамки"),
        (ThemeSlots.Muted, "Приглушённый текст"),
        (ThemeSlots.Faint, "Бледный текст"),
        (ThemeSlots.Success, "«Работает»"),
        (ThemeSlots.Warn, "Предупреждения"),
        (ThemeSlots.Danger, "Ошибки"),
    ];

    public sealed record SlotRow(string Slot, string Label, Brush Swatch);

    private void ShowSwatches()
    {
        BackdropSwatch.Background = new SolidColorBrush(Of(_bg));
        AccentSwatch.Background = new SolidColorBrush(Of(_accent));
        TextSwatch.Background = new SolidColorBrush(Of(_text));
        AlphaText.Text = $"{Alpha.Value:0} %";

        var colors = Build().Colors;
        SlotRows.ItemsSource = Slots.Select(s => new SlotRow(s.Slot, s.Label, new SolidColorBrush(Of(colors[s.Slot] with { A = 255 })))).ToList();
    }

    private void OnPickSlot(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string slot } || Slots.FirstOrDefault(s => s.Slot == slot) is not { Label: { } label })
            return;

        var picker = new ColorPickerWindow(Build().Colors[slot] with { A = 255 }, label) { Owner = this };

        if (picker.ShowDialogDimmed() != true)
            return;

        var chosen = picker.Chosen with { A = 255 };
        _extra[slot] = chosen;

        // Заливка плашки предупреждения — тем же цветом, что и само предупреждение.
        if (slot == ThemeSlots.Warn)
            _extra[ThemeSlots.WarnFill] = chosen;

        Changed();
    }

    /// <summary>Тема такой, какой она запишется: поверхности следуют за фоном, кнопка и подсветка — за акцентом.</summary>
    private Theme Build()
    {
        var c = new Dictionary<string, ThemeColor>(_from.Colors);

        // Светлая/тёмная основа: её же текст, предупреждения и «закрыто» читаются на своём фоне.
        if (_light != _lightAtStart && ThemeLoader.Load(_light ? "light" : "dark").Theme is { } basis)
        {
            foreach (var slot in ThemeSlots.All)
                c[slot] = basis[slot];
        }

        bool lightChanged = _light != _lightAtStart;

        if (_bg != _from[ThemeSlots.Backdrop] || lightChanged)
        {
            c[ThemeSlots.Backdrop] = _bg;
            c[ThemeSlots.Surface] = Mix(_bg, c[ThemeSlots.Text], 0.04);
            c[ThemeSlots.Raised] = Mix(_bg, c[ThemeSlots.Text], 0.07);
            c[ThemeSlots.Border] = Mix(_bg, c[ThemeSlots.Text], 0.12);
        }

        if (_accent != _from[ThemeSlots.Accent] || lightChanged)
        {
            c[ThemeSlots.Accent] = _accent;
            c[ThemeSlots.AccentFill] = _accent;
            c[ThemeSlots.OnAccent] = ColorMath.ReadableOn(_accent);
            c[ThemeSlots.AccentDim] = Mix(c[ThemeSlots.Backdrop], _accent, 0.25);

            // «Работает» и рамка окна, не заданные отдельно (равны акценту), идут за ним.
            foreach (var follower in ThemeSlots.Optional.Where(s => _from[s] == _from[ThemeSlots.Accent]))
                c[follower] = _accent;
        }

        c[ThemeSlots.Text] = _text;

        foreach (var (slot, color) in _extra)
            c[slot] = color;

        // Прозрачность блоков — плотность стекла под ними (0 % — непрозрачные).
        c[ThemeSlots.Surface] = c[ThemeSlots.Surface] with { A = (byte)Math.Round(255 * (1 - Alpha.Value / 100)) };

        // Укладка картинки: уложена — место и размер; нет — на всё окно, как задумано темой.
        var background = _art is { } art
            ? _placed
                ? art with { HomeX = _homeX, HomeY = _homeY, HomeSize = _homeSize, HomeSide = HomeSide.Center }
                : art with { HomeX = null, HomeY = null, HomeSize = null }
            : null;

        return _from with { Name = NameField.Text.Trim(), Colors = c, Background = background };
    }

    private void Changed()
    {
        if (!_ready)
            return;

        ShowSwatches();

        var theme = Build();
        var failing = ThemeFixer.Failing(theme.Colors);

        Problems.Text = failing.Count == 0
            ? string.Empty
            : "Плохо читается: " + string.Join("; ", failing.Take(2).Select(f => f.Value)) + ". «Исправить плохо читаемое» подберёт цвета.";
        Problems.Visibility = failing.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        // Предпросмотр — через 90 мс после последней правки: ползунок и протяжка картинки дают
        // десятки правок в секунду, а сборка темы не мгновенна.
        _pending = theme;
        _previewTimer.Stop();
        _previewTimer.Start();
        Edited?.Invoke(theme);
    }

    private Theme? _pending;

    private readonly System.Windows.Threading.DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(90) };

    private void ShowPending(object? sender, EventArgs e)
    {
        _previewTimer.Stop();

        if (_pending is { } theme)
            Preview.Show(theme, ThemeTile.From(new ThemeLoad("draft", string.Empty, theme, []), chosen: true, key => (Brush)FindResource(key)));
    }

    private void OnName(object sender, TextChangedEventArgs e) => Changed();

    private void OnAlpha(object sender, RoutedPropertyChangedEventArgs<double> e) => Changed();

    private void OnLight(object sender, RoutedEventArgs e)
    {
        _light = LightSwitch.IsChecked == true;

        // Основа другая — прежние правки текста к ней не относятся.
        _extra = [];

        if (ThemeLoader.Load(_light ? "light" : "dark").Theme is { } basis)
        {
            _text = basis[ThemeSlots.Text];
            _bg = basis[ThemeSlots.Backdrop];
        }

        Changed();
    }

    private void OnPick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string which })
            return;

        var (start, label) = which switch
        {
            "bg" => (_bg, "Фон"),
            "accent" => (_accent, "Акцент"),
            _ => (_text, "Текст"),
        };

        var picker = new ColorPickerWindow(start, label) { Owner = this };

        if (picker.ShowDialogDimmed() != true)
            return;

        var chosen = picker.Chosen with { A = 255 };

        switch (which)
        {
            case "bg":
                _bg = chosen;
                break;
            case "accent":
                _accent = chosen;
                break;
            default:
                _text = chosen;
                break;
        }

        Changed();
    }

    /// <summary>Подстраивает светлоту нечитаемых цветов, не трогая выбранный фон.</summary>
    private void OnFix(object sender, RoutedEventArgs e)
    {
        var fixedColors = ThemeFixer.Fix(Build().Colors);

        _text = fixedColors[ThemeSlots.Text];
        _accent = fixedColors[ThemeSlots.Accent];

        foreach (var slot in new[] { ThemeSlots.Muted, ThemeSlots.Faint, ThemeSlots.Danger, ThemeSlots.Warn, ThemeSlots.WarnFill, ThemeSlots.Success })
            _extra[slot] = fixedColors[slot];

        Changed();
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var name = NameField.Text.Trim();

        if (name.Length == 0)
        {
            Problems.Text = "Введите название.";
            Problems.Visibility = Visibility.Visible;
            return;
        }

        // Нечитаемая тема не применится: чиним сами, чтобы записанное можно было включить.
        if (ThemeFixer.Failing(Build().Colors).Count > 0)
            OnFix(this, e);

        Result = Build();
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;

    // ---------- укладка картинки ----------

    private BitmapSource? _poster;

    /// <summary>Картинка или видео темы — как выбрано в редакторе; <c>null</c> — без картинки.</summary>
    private ThemeBackground? _art;
    private bool _placed;
    private double _homeX = 0.5, _homeY = 0.5, _homeSize = 1;

    /// <summary>Картинка темы для миниатюры; у живого фона (видео) укладки нет — окно его кладёт само.</summary>
    private void StartArt()
    {
        _poster = null;
        ArtPlace.Visibility = Visibility.Collapsed;
        ArtNone.IsEnabled = _art is not null;
        ArtName.Text = _art is null ? "у темы нет картинки"
            : (_art.IsVideo ? "живой фон: " : "картинка: ") + System.IO.Path.GetFileName(_art.Image)
              + (_art.IsVideo ? " — кладётся на всё окно" : string.Empty);

        if (_art is not { IsVideo: false } art)
            return;

        try
        {
            var picture = new BitmapImage();
            picture.BeginInit();
            picture.UriSource = new Uri(art.Image);
            picture.DecodePixelWidth = 960;
            picture.CacheOption = BitmapCacheOption.OnLoad;
            picture.EndInit();
            picture.Freeze();
            _poster = picture;
        }
        catch (Exception)
        {
            return;
        }

        if (art.HomePlaced)
        {
            (_homeX, _homeY, _homeSize, _placed) = (art.HomeX!.Value, art.HomeY!.Value, art.HomeSize!.Value, true);
        }

        ArtPlace.Visibility = Visibility.Visible;
        ShowSize();
    }

    /// <summary>Размер под ползунком — по укладке; не уложена — «на всё окно».</summary>
    private void ShowSize()
    {
        bool was = _ready;
        _ready = false;
        SizeSlider.Value = Math.Clamp(_placed ? _homeSize : Preview.Current().Size, SizeSlider.Minimum, SizeSlider.Maximum);
        _ready = was;
        SizeText.Text = _placed ? $"{_homeSize * 100:0} %" : "на всё окно";
    }

    /// <summary>Картинку переложили в предпросмотре.</summary>
    private void OnPreviewPlaced(double x, double y, double size)
    {
        (_homeX, _homeY, _homeSize, _placed) = (x, y, size, true);
        ShowSize();
        Changed();
    }

    private void OnSize(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready || _poster is null)
            return;

        if (!_placed)
            (_homeX, _homeY, _) = Preview.Current();

        _homeSize = e.NewValue;
        _placed = true;
        Preview.Place((_homeX, _homeY, _homeSize));
        ShowSize();
        Changed();
    }

    private void OnArtReset(object sender, RoutedEventArgs e)
    {
        _placed = false;
        Preview.Place(null);
        ShowSize();
        Changed();
    }

    /// <summary>Картинка или видео темы — любой файл на диске; в тему ляжет копия (ThemeWriter).</summary>
    private void OnPickArt(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            // Иначе диалог меняет рабочую папку, и config/, runtime/ ищутся не там.
            RestoreDirectory = true,
            Title = "Картинка или видео для темы",
            Filter = "Картинка или видео (*.png;*.jpg;*.jpeg;*.mp4)|*.png;*.jpg;*.jpeg;*.mp4",
        };

        if (dialog.ShowDialog(this) != true)
            return;

        _art = new ThemeBackground { Image = dialog.FileName, Dim = _art?.Dim ?? 0.5, Blur = _art?.Blur ?? 24 };
        _placed = false;
        StartArt();
        Changed();
    }

    private void OnNoArt(object sender, RoutedEventArgs e)
    {
        _art = null;
        _placed = false;
        StartArt();
        Changed();
    }
}
