using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Zephyron.Core;
using Zephyron.Core.Themes;

namespace Zephyron.Gui;

/// <summary>Чем кончилось применение темы.</summary>
public sealed record ThemeApplied(string Id, bool Ok, IReadOnlyList<string> Problems);

/// <summary>
/// Применяет тему: подменяет словарь палитры на собранный из <c>theme.json</c>.
/// </summary>
/// <remarks>
/// <para>
/// Стили про тему не знают: они берут кисти и шрифты по ключам через
/// DynamicResource. Поэтому тема из файла — это тот же словарь с теми же
/// ключами, только собранный в коде, а не прочитанный из XAML.
/// </para>
/// <para>
/// Palette.xaml и Light.xaml остаются запасом: если папки тем нет или
/// тема не прошла проверку, применяется встроенный XAML того же имени.
/// Их значения совпадают с themes\dark и themes\light — это сторожит тест.
/// </para>
/// </remarks>
public static class Themes
{
    // Полным адресом ресурса, а не относительным путём: относительный
    // находится только из самой программы, а из тестов и чужих сборок —
    // нет (найдено 24.09 тестом окон редактора).
    private const string DarkPath = "pack://application:,,,/Zephyron;component/Theme/Palette.xaml";
    private const string LightPath = "pack://application:,,,/Zephyron;component/Theme/Light.xaml";

    public const string DefaultId = "dark";

    /// <summary>Применённая сейчас тема.</summary>
    public static string Current { get; private set; } = DefaultId;

    /// <summary>Применённая тема просит «Обзор» на всю ширину (<see cref="Theme.HomeFullWidth"/>).</summary>
    public static bool WideHome { get; private set; }

    /// <summary>
    /// Применяет тему по имени папки; при отказе — встроенную из XAML.
    /// </summary>
    /// <summary>
    /// Встроенная тёмная палитра без картинок и видео — для окна подмены.
    /// </summary>
    /// <remarks>
    /// Тема человека держит свой фон: картинку — пока читается, видео
    /// «Рыбки» — всё время показа. Окно подмены заменяет файлы той самой
    /// папки, и открытый им background.mp4 не дал бы его заменить.
    /// </remarks>
    public static void ApplyBuiltIn()
    {
        var builtIn = new ResourceDictionary { Source = new Uri(DarkPath, UriKind.Absolute) };
        builtIn["UiScaleTransform"] = Scale(1);

        Swap(builtIn);
        Glass.Set(null, System.Windows.Media.Stretch.UniformToFill);
        BackdropVideo.Take(builtIn);
        Current = DefaultId;
    }

    public static ThemeApplied Apply(string? id, AppSettings? settings = null)
    {
        var wanted = string.IsNullOrWhiteSpace(id) ? DefaultId : id.Trim();
        var look = Appearance.From(settings ?? AppSettings.Load(AppSettings.DefaultPath));

        ThemeLoad load;

        try
        {
            load = ThemeLoader.Load(wanted);
        }
        catch (Exception ex)
        {
            load = new ThemeLoad(wanted, string.Empty, null, [ex.GetBaseException().Message]);
        }

        var problems = new List<string>(load.Problems);

        if (load.Theme is { } theme && problems.Count == 0)
        {
            try
            {
                var dictionary = Build(theme, problems, look);

                if (problems.Count == 0)
                {
                    Swap(dictionary);
                    Glass.Set(dictionary["GlassImage"] as ImageSource, System.Windows.Media.Stretch.UniformToFill);
                    BackdropVideo.Take(dictionary);
                    Current = wanted;
                    WideHome = theme.HomeFullWidth;
                    return new ThemeApplied(wanted, true, []);
                }

                BackdropVideo.Discard(dictionary);
            }
            catch (Exception ex)
            {
                problems.Add("не собралась: " + ex.GetBaseException().Message);
            }
        }

        if (problems.Count == 0)
            problems.Add("темы нет в папке themes");

        // Тема не применилась — остаётся встроенная, ближайшая по смыслу:
        // светлая, если просили её или подложка темы светлая, иначе тёмная.
        var fallback = wanted == "light" || load.Theme?.Colors[ThemeSlots.Backdrop].Luminance > 0.5
            ? LightPath
            : DarkPath;

        var builtIn = new ResourceDictionary { Source = new Uri(fallback, UriKind.Absolute) };

        // Масштаб — настройка человека, а не темы: переживает и отказ темы.
        builtIn["UiScaleTransform"] = Scale(look.Scale);

        Swap(builtIn);
        Glass.Set(null, System.Windows.Media.Stretch.UniformToFill);
        BackdropVideo.Take(builtIn);
        Current = fallback == LightPath ? "light" : DefaultId;
        WideHome = false;

        return new ThemeApplied(wanted, false, problems);
    }

    /// <summary>
    /// Показывает тему, которой ещё нет на диске, — для редактора.
    /// </summary>
    /// <remarks>
    /// Правка в редакторе видна сразу (владелец, 24.09: «изменения должны
    /// сразу применяться»). Нечитаемую не показываем: окно редактора красится
    /// теми же ресурсами, и нечитаемая тема сделала бы нечитаемым и его —
    /// вместе с кнопкой, которой её чинить. Остаётся последняя читаемая,
    /// а причина возвращается словами.
    /// </remarks>
    public static IReadOnlyList<string> Preview(Theme theme, AppSettings? settings = null)
    {
        var problems = ThemeContrast.Check(theme).Select(f => "не читается: " + f).ToList();

        if (problems.Count > 0)
            return problems;

        try
        {
            var dictionary = Build(theme, problems, Appearance.From(settings ?? AppSettings.Load(AppSettings.DefaultPath)));

            if (problems.Count == 0)
            {
                Swap(dictionary);
                Glass.Set(dictionary["GlassImage"] as ImageSource, System.Windows.Media.Stretch.UniformToFill);
                BackdropVideo.Take(dictionary);
            }
            else
            {
                BackdropVideo.Discard(dictionary);
            }
        }
        catch (Exception ex)
        {
            problems.Add("не собралась: " + ex.GetBaseException().Message);
        }

        return problems;
    }

    /// <summary>Словарь с теми же ключами, что в Palette.xaml.</summary>
    internal static ResourceDictionary Build(Theme theme, List<string> problems, Appearance? appearance = null)
    {
        var look = appearance ?? Appearance.Default;
        var dictionary = new ResourceDictionary();

        foreach (var slot in ThemeSlots.All)
        {
            var key = ThemeSlots.ResourceKey(slot);
            var color = ToColor(theme[slot]);

            dictionary[key + "Color"] = color;
            dictionary[key] = Frozen(new SolidColorBrush(color));
        }

        Derive(dictionary, theme);

        // Шрифт человека — один на всю программу (владелец, 24.09: «лучше
        // было бы, если бы на всю программу был один шрифт»): интерфейс,
        // заголовки и данные. «Как в теме» — шрифты темы, как задумано.
        if (look.Font is { } font)
        {
            var family = Bundled(font);
            dictionary["UiFont"] = family;
            dictionary["MonoFont"] = family;
            dictionary["DisplayFont"] = family;
        }
        else
        {
            dictionary["UiFont"] = Font(theme, theme.Fonts.Ui);
            dictionary["MonoFont"] = Font(theme, theme.Fonts.Mono);
            dictionary["DisplayFont"] = Font(theme, theme.Fonts.Display);
        }
        dictionary["UiScaleTransform"] = Scale(look.Scale);

        dictionary["GlassImage"] = null;

        // Сетка и свечения фона — только на сплошной подложке: поверх
        // картинки темы они спорили бы с ней.
        dictionary["Decor"] = theme.Background is not null && look.Background ? 0.0 : 0.6;

        if (theme.Background is { } background && look.Background)
        {
            // Настройка «темнее» прибавляет к задуманному, но не убавляет:
            // затемнение — то, чем тема проходит проверку читаемости.
            // Шаг — доля пути от затемнения темы к почти чёрному, а не прибавка: у темы с 0,9 «чуть темнее»
            // и «значительно темнее» упирались в один потолок 0,95 и были одним и тем же (владелец 02.12).
            double dim = background.Dim + (Appearance.DimCeiling - background.Dim) * Math.Clamp(look.DimSteps, 0, 2) / 2.0 * (background.Dim < Appearance.DimCeiling ? 1 : 0);

            // Живой фон (07.10) картинки не имеет: он играет кистью, и стекла
            // под ним нет — карточки полупрозрачные прямо поверх (владелец:
            // «стекло не надо, пусть только прозрачность будет»).
            BitmapSource? image = background.IsVideo ? null : Load(background.Image, decodeWidth: 2560);

            // Контраст на картинке: заголовки и меню стоят прямо на ней.
            // Меряется по уменьшенной копии — нужны края яркости, а не детали.
            // У видео — по кадру, который показывает проводник (VideoPoster);
            // кадра нет — мерить не по чему, и проверка по картинке пропускается.
            // У видео заодно ищутся чёрные полосы по краям кадра: фон и арт
            // показывают его без них (Letterbox), и яркость мерится без них же.
            var content = new Rect(0, 0, 1, 1);
            BitmapSource? sample;

            if (background.IsVideo)
            {
                sample = VideoPoster.Load(background.Image, size: 240);

                if (sample is not null)
                {
                    content = VideoPoster.Content(sample);
                    sample = VideoPoster.Crop(sample, content);
                }
            }
            else
            {
                sample = Load(background.Image, decodeWidth: 96);
            }

            (double Darkest, double Lightest)? range = sample is null
                ? null
                : LuminanceRange(sample, theme[ThemeSlots.Backdrop], dim);

            if (range is { } measured)
            {
                foreach (var failure in ThemeContrast.Check(theme, measured))
                    problems.Add("не читается: " + failure);
            }

            if (image is not null)
            {
                dictionary["BackdropImage"] = Frozen(Stretch(new ImageBrush(image), background.Fit, new Size(image.Width, image.Height)));

                // Та же картинка для колонки справа на «Обзоре» (макет владельца
                // 30.09: «арт сбоку»). Во всё окно персонаж, стоящий по центру
                // картинки, оказывался под карточками; в своей колонке он стоит
                // по центру её. Заполнением, а не вписыванием: колонка узкая
                // и высокая, и вписанная картинка вышла бы полоской посередине.
                dictionary["SideArt"] = Frozen(new ImageBrush(image) { Stretch = System.Windows.Media.Stretch.UniformToFill });
            }
            else
            {
                // Кисть с видео в словарь не кладётся: WPF замораживает его
                // содержимое, а проигрыватель не замораживается (сборка 1,
                // 07.10 — падение). Здесь фон прозрачный, а видео лежит
                // описанием; слою фона и колонке арта его ставит BackdropVideo,
                // когда тема легла (Take).
                dictionary[BackdropVideo.Key] = BackdropVideo.Create(background.Image, background.Fit, content);
                dictionary["BackdropImage"] = Frozen(new SolidColorBrush(Colors.Transparent));
                dictionary["SideArt"] = Frozen(new SolidColorBrush(Colors.Transparent));
            }

            dictionary["BackdropDim"] = dim;

            // Картинка на «Обзоре», уложенная руками, и градиент под ней
            // (SideArtLayout, владелец 15.10: «всё остальное заливается градиентом»).
            if (background.HomePlaced)
            {
                dictionary[HomePlacement.Key] = new HomePlacement(background.HomeX!.Value, background.HomeY!.Value, background.HomeSize!.Value, background.HomeSide);
                dictionary[HomePlacement.GroundKey] = Frozen(HomePlacement.Ground(sample, theme[ThemeSlots.Backdrop]));
            }

            // Разделы прозрачные: под ними тот же фон, что под всем окном
            // (владелец, 23.09: «давай попробуем и под боковым меню»).
            dictionary["Chrome"] = Frozen(new SolidColorBrush(Colors.Transparent));

            var surface = theme[ThemeSlots.Surface];

            if (image is not null && look.Blur && background.Blur > 0)
            {
                var (glass, alpha, reads) = RenderGlass(image, theme, dim, background.Blur * GlassBlur / LegacyBlur);

                // Уплотнение помогает, только когда оттенок стекла тёмный
                // под светлый текст (или наоборот). Светлое стекло под светлый
                // текст от уплотнения только хуже — такое называется прямо,
                // а не остаётся молча нечитаемым.
                if (!reads)
                    problems.Add("не читается: текст на стекле под карточками — оттенок surface слишком близок к тексту; "
                        + "выключите размытие или возьмите surface темнее");

                dictionary["GlassImage"] = glass;

                // Пока стекло не легло (элемент ещё не в окне), меню —
                // плашкой той же плотности, что стекло.
                dictionary["RailFill"] = Frozen(new SolidColorBrush(ToColor(surface with { A = (byte)Math.Round(alpha * 255) })));
            }
            else
            {
                // Подложка меню без размытия (владелец, 23.09: «шрифт
                // становится слишком незаметен, стоит сделать подложку»).
                // Не прозрачнее карточек и не меньше 85 %: пункты меню —
                // тонкий текст, и картинка под ним рябит.
                var plate = surface with { A = Math.Max(surface.A, (byte)217) };
                dictionary["RailFill"] = Frozen(new SolidColorBrush(ToColor(plate)));

                // Полупрозрачные карточки стоят прямо на картинке: текст
                // на них сверяется с её краями под затемнением.
                if (!surface.Opaque && range is { } under)
                    CheckOver(theme, surface, under, "карточка над картинкой", problems);
            }
        }
        else
        {
            dictionary["BackdropImage"] = Frozen(new SolidColorBrush(Colors.Transparent));
            dictionary["SideArt"] = Frozen(new SolidColorBrush(Colors.Transparent));
            dictionary["BackdropDim"] = 1.0;

            // Разделы прозрачные и на сплошной подложке: под ними сетка
            // и свечения фона окна (Decor). Подложку рисует само окно.
            dictionary["Chrome"] = Frozen(new SolidColorBrush(Colors.Transparent));

            // Верхнее меню — плашка поверхности, почти непрозрачная: под ним
            // прокручивается содержимое раздела.
            var surface = theme[ThemeSlots.Surface];
            dictionary["RailFill"] = Frozen(new SolidColorBrush(ToColor(surface with { A = Math.Min(surface.A, (byte)230) })));
        }

        return dictionary;
    }

    /// <summary>
    /// Доли прозрачности производных кистей — те же, что записаны в Palette.xaml
    /// (тёмная ветка) и Light.xaml (светлая).
    /// </summary>
    /// <remarks>
    /// Раздельные: одна и та же доля текста даёт на белом заметно более бледную
    /// рамку, чем на графите, и светлой теме нужны более плотные линии.
    /// </remarks>
    private readonly record struct Alphas(byte Soft, byte Line, byte StateSoft, byte DangerLine, byte WarnLine, byte Wash, byte WashHover, byte LineStrong,
        byte Field, byte RimTop, byte RimBottom, byte Divider, byte Chip, byte FieldFill, byte FieldEdge, byte Glow, byte PowerEdge);

    private static readonly Alphas DarkAlphas = new(0x1F, 0x59, 0x1A, 0x57, 0x4D, 0x06, 0x0F, 0x2E, 0x8C, 0x26, 0x0D, 0x0D, 0x0D, 0x0D, 0x26, 0x26, 0x26);
    private static readonly Alphas LightAlphas = new(0x1A, 0x59, 0x14, 0x66, 0x66, 0x08, 0x10, 0x38, 0xB3, 0x1F, 0x14, 0x17, 0x0D, 0x10, 0x40, 0x1F, 0x33);

    /// <summary>
    /// Размытие стекла в CSS прототипа — blur(12.5px). Радиус из темы (по умолчанию 24)
    /// приводится к нему пропорционально: 24 → 12.5, остальное — в той же доле.
    /// </summary>
    internal const double GlassBlur = 12.5;
    private const double LegacyBlur = 24;

    /// <summary>Затемнение под модальным слоем: подложка темы при 70 %.</summary>
    private const byte ScrimAlpha = 0xB3;

    /// <summary>
    /// Полупрозрачные подложки и рамки из цветов состояния темы.
    /// </summary>
    /// <remarks>
    /// Считаются, а не задаются в theme.json: тема художника о них не знает,
    /// и требовать с неё ещё восемь цветов значило бы сломать все чужие темы.
    /// Включённое светится своим цветом — у каждой темы своим.
    /// </remarks>
    private static void Derive(ResourceDictionary dictionary, Theme theme)
    {
        bool light = theme[ThemeSlots.Backdrop].Luminance > 0.5;
        var alpha = light ? LightAlphas : DarkAlphas;

        SolidColorBrush Tint(string slot, byte a) =>
            Frozen(new SolidColorBrush(ToColor(theme[slot] with { A = a })));

        dictionary["AccentSoft"] = Tint(ThemeSlots.Accent, alpha.Soft);
        dictionary["AccentLine"] = Tint(ThemeSlots.Accent, alpha.Line);
        dictionary["DangerSoft"] = Tint(ThemeSlots.Danger, alpha.StateSoft);
        dictionary["DangerLine"] = Tint(ThemeSlots.Danger, alpha.DangerLine);
        dictionary["WarnSoft"] = Tint(ThemeSlots.Warn, alpha.StateSoft);
        dictionary["WarnLine"] = Tint(ThemeSlots.Warn, alpha.WarnLine);
        dictionary["Wash"] = Tint(ThemeSlots.Text, alpha.Wash);
        dictionary["WashHover"] = Tint(ThemeSlots.Text, alpha.WashHover);
        dictionary["LineStrong"] = Tint(ThemeSlots.Text, alpha.LineStrong);
        dictionary["CardRim"] = Rim(theme[ThemeSlots.Text], alpha.RimTop, alpha.RimBottom);

        // Ключи прототипа (Palette.xaml, «Прототип»): линии, плашки, поля, выбранное, кнопки, отсвет карточки.
        dictionary["Divider"] = Tint(ThemeSlots.Text, alpha.Divider);
        dictionary["Chip"] = Tint(ThemeSlots.Text, alpha.Chip);
        dictionary["FieldFill"] = Tint(ThemeSlots.Accent, alpha.FieldFill);
        dictionary["FieldEdge"] = Tint(ThemeSlots.Accent, alpha.FieldEdge);
        dictionary["AccentWash"] = Tint(ThemeSlots.Accent, 0x14);
        dictionary["AccentSeg"] = Tint(ThemeSlots.Accent, 0x33);
        dictionary["AccentEdge"] = Tint(ThemeSlots.Accent, 0x99);
        dictionary["PrimaryEdge"] = Tint(ThemeSlots.Accent, 0x66);
        dictionary["PrimaryFill"] = Shared(theme[ThemeSlots.Accent], 0x59, theme[ThemeSlots.Accent], 0x2E);
        dictionary["PowerFill"] = Shared(theme[ThemeSlots.Accent], 0x40, new ThemeColor(255, 115, 115, 115), 0x40);
        dictionary["PowerEdge"] = Tint(ThemeSlots.Accent, alpha.PowerEdge);
        dictionary["PowerOnEdge"] = Tint(ThemeSlots.Accent, 0x59);

        var ok = light ? new ThemeColor(255, 0x0A, 0x7A, 0x4F) : new ThemeColor(255, 0x3C, 0xCF, 0x7A);
        dictionary["Ok"] = Frozen(new SolidColorBrush(ToColor(ok)));
        dictionary["OkSoft"] = Frozen(new SolidColorBrush(ToColor(ok with { A = alpha.StateSoft })));
        dictionary["OkLine"] = Frozen(new SolidColorBrush(ToColor(ok with { A = light ? (byte)0x66 : (byte)0x4D })));

        // Отсвет карточки: акцент от левого верхнего угла, гаснет к 45 %. Один замороженный
        // экземпляр на тему — все карточки берут его из ресурсов, а не плодят свои кисти.
        dictionary["CardGlow"] = CardGlow(theme[ThemeSlots.Accent], alpha.Glow);

        // Рамка поля — приглушённым, плотнее остальных линий: граница ввода
        // должна отличаться от фона не меньше чем втрое (WCAG 1.4.11).
        dictionary["FieldLine"] = Tint(ThemeSlots.Muted, alpha.Field);
        dictionary["Scrim"] = Tint(ThemeSlots.Backdrop, ScrimAlpha);
        dictionary["CardBase"] = Tint(ThemeSlots.Backdrop, 0x99);

        // Второй акцент — для сетевых данных, чтобы «приём» не путался
        // с «выбрано». Тон +60° от акцента; насыщенность и светлота зажаты,
        // чтобы он читался (4.5:1) на любой подложке, а у голубого акцента
        // не выходил зелёным, как Success.
        var accent = theme[ThemeSlots.Accent];
        var (h, sat, lightness) = ColorMath.ToHsl(accent);
        sat = Math.Min(sat, 0.85);
        lightness = light ? Math.Min(lightness, 0.45) : Math.Max(lightness, 0.74);
        var second = ColorMath.FromHsl(h + 60, sat, lightness);
        double backdrop = theme[ThemeSlots.Backdrop].Luminance;

        // HSL-светлота — не яркость: жёлто-зелёный при 0.45 на светлой подложке
        // даёт < 4.5:1. Досдвигаем светлоту от подложки, пока не прочтётся.
        for (int step = 0; step < 50 && ThemeContrast.Ratio(second.Luminance, backdrop) < 4.5; step++)
        {
            lightness = Math.Clamp(lightness + (light ? -0.02 : 0.02), 0, 1);
            second = ColorMath.FromHsl(h + 60, sat, lightness);
        }

        dictionary["Accent2Color"] = ToColor(second);
        dictionary["Accent2"] = Frozen(new SolidColorBrush(ToColor(second)));
        dictionary["AccentGradient"] = FillGradient(theme[ThemeSlots.AccentFill], theme[ThemeSlots.OnAccent]);
        dictionary["AccentFlow"] = Gradient(accent, second, new Point(1, 0));

        // «Работает» — свой слот, отдельный от акцента (по умолчанию зелёный).
        var success = theme[ThemeSlots.Success];

        dictionary["SuccessColor"] = ToColor(success);
        dictionary["Success"] = Frozen(new SolidColorBrush(ToColor(success)));
        dictionary["SuccessSoft"] = Frozen(new SolidColorBrush(ToColor(success with { A = alpha.StateSoft })));
        dictionary["SuccessLine"] = Frozen(new SolidColorBrush(ToColor(success with { A = alpha.DangerLine })));
    }

    /// <summary>Горизонтальный градиент из двух цветов с прозрачностью — заливки кнопок.</summary>
    private static Brush Shared(ThemeColor start, byte startAlpha, ThemeColor end, byte endAlpha)
    {
        var brush = new LinearGradientBrush(ToColor(start with { A = startAlpha }), ToColor(end with { A = endAlpha }), new Point(0, 0), new Point(1, 0));
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// Радиальный отсвет карточки (.card в прототипе): центр и начало в левом верхнем углу,
    /// радиусы 1.2 × 1.4 от размера карточки, акцент до 45 %, дальше — прозрачно.
    /// </summary>
    internal static RadialGradientBrush CardGlow(ThemeColor accent, byte alpha)
    {
        var glow = new RadialGradientBrush
        {
            GradientOrigin = new Point(0, 0),
            Center = new Point(0, 0),
            RadiusX = 1.2,
            RadiusY = 1.4,
        };

        glow.GradientStops.Add(new GradientStop(ToColor(accent with { A = alpha }), 0));
        glow.GradientStops.Add(new GradientStop(ToColor(accent with { A = 0 }), 0.45));
        glow.Freeze();

        return glow;
    }

    private static Brush Gradient(ThemeColor from, ThemeColor to, Point end)
    {
        var brush = new LinearGradientBrush(ToColor(from), ToColor(to), new Point(0, 0), end);
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// Заливка главной кнопки: вертикаль, уходящая «от подписи». Тёмная подпись —
    /// верх светлее заливки, низ сама заливка; светлая — верх заливка, низ темнее.
    /// Так подпись не теряет контраст ни в одной точке кнопки.
    /// </summary>
    internal static Brush FillGradient(ThemeColor fill, ThemeColor ink)
    {
        var (h, s, l) = ColorMath.ToHsl(fill);
        bool darkInk = ink.Luminance < fill.Luminance;
        var shifted = ColorMath.FromHsl(h, s, darkInk ? l + 0.05 : l - 0.05);

        return darkInk ? Gradient(shifted, fill, new Point(0, 1)) : Gradient(fill, shifted, new Point(0, 1));
    }

    /// <summary>
    /// Рамка карточки: волосяная кромка цвета текста, ярче сверху и гаснет вниз.
    /// Без акцента и диагонали — цвет в рамке несут данные, а не поверхность.
    /// </summary>
    internal static Brush Rim(ThemeColor text, byte top, byte bottom)
    {
        var rim = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        rim.GradientStops.Add(new GradientStop(ToColor(text with { A = top }), 0));
        rim.GradientStops.Add(new GradientStop(ToColor(text with { A = bottom }), 1));
        rim.Freeze();
        return rim;
    }

    /// <summary>
    /// Размытая копия фона под затемнением, с оттенком карточки поверх.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Считается один раз при применении темы; карточки берут из неё кусок
    /// под собой (<see cref="Glass"/>). Размывать на лету при каждой
    /// перерисовке WPF не тянет.
    /// </para>
    /// <para>
    /// Плотность оттенка подбирается проверкой, а не на глаз: начинается
    /// с прозрачности карточки из темы и растёт, пока текст, пояснения
    /// и цвета состояния не станут читаться на самом светлом и самом тёмном
    /// месте стекла. Стекло, на котором не прочесть подпись, хуже
    /// непрозрачной карточки.
    /// </para>
    /// </remarks>
    private static (BitmapSource Glass, double Alpha, bool Reads) RenderGlass(BitmapSource image, Theme theme, double dim, double blur)
    {
        var surface = theme[ThemeSlots.Surface];
        double start = surface.Opaque ? 0.7 : surface.A / 255.0;

        BitmapSource glass = image;
        double alpha = start;
        bool reads = false;

        foreach (var candidate in new[] { start, 0.8, 0.88, 0.95 }.Where(a => a >= start))
        {
            alpha = candidate;
            glass = RenderLayer(image, theme, dim, blur, surface with { A = (byte)Math.Round(alpha * 255) });

            var range = LuminanceRange(new TransformedBitmap(glass, new ScaleTransform(0.1, 0.1)), theme[ThemeSlots.Backdrop], 0);

            if (GlassReads(theme, range))
            {
                reads = true;
                break;
            }
        }

        return (glass, alpha, reads);
    }

    private static bool GlassReads(Theme theme, (double Darkest, double Lightest) range)
    {
        foreach (var slot in new[] { ThemeSlots.Text, ThemeSlots.Muted, ThemeSlots.Accent, ThemeSlots.Danger, ThemeSlots.Warn })
        {
            double l = theme[slot].Luminance;

            if (Math.Min(ThemeContrast.Ratio(l, range.Darkest), ThemeContrast.Ratio(l, range.Lightest)) < ThemeContrast.Text)
                return false;
        }

        return true;
    }

    private static BitmapSource RenderLayer(BitmapSource image, Theme theme, double dim, double blur, ThemeColor tint)
    {
        const double width = 1280;
        double height = Math.Round(width * image.PixelHeight / Math.Max(1, image.PixelWidth));

        var backdrop = new SolidColorBrush(ToColor(theme[ThemeSlots.Backdrop]));

        var root = new System.Windows.Controls.Grid { Width = width, Height = height, Background = backdrop };

        // Картинка шире холста на радиус: края размытия иначе тянут
        // к прозрачному и дают тёмную рамку по краю окна.
        root.Children.Add(new System.Windows.Controls.Image
        {
            Source = image,
            Stretch = System.Windows.Media.Stretch.Fill,
            Margin = new Thickness(-blur),
            Effect = new System.Windows.Media.Effects.BlurEffect
            {
                Radius = blur,
                KernelType = System.Windows.Media.Effects.KernelType.Gaussian,
                RenderingBias = System.Windows.Media.Effects.RenderingBias.Quality,
            },
        });

        root.Children.Add(new System.Windows.Shapes.Rectangle { Fill = backdrop, Opacity = dim });
        root.Children.Add(new System.Windows.Shapes.Rectangle { Fill = new SolidColorBrush(ToColor(tint)) });

        var size = new Size(width, height);
        root.Measure(size);
        root.Arrange(new Rect(size));
        root.UpdateLayout();

        var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        bitmap.Freeze();

        return bitmap;
    }

    /// <summary>
    /// Полупрозрачный слой над картинкой: читается ли на нём текст.
    /// </summary>
    /// <remarks>
    /// Смешение считается в линейной яркости — приближение, но с запасом
    /// в пользу строгости не ошибается настолько, чтобы пропустить
    /// нечитаемое: крайние участки берутся по процентилям, а не средние.
    /// </remarks>
    private static void CheckOver(Theme theme, ThemeColor layer, (double Darkest, double Lightest) range, string what, List<string> problems)
    {
        double a = layer.A / 255.0;
        double ls = (layer with { A = 255 }).Luminance;
        var under = (Darkest: a * ls + (1 - a) * range.Darkest, Lightest: a * ls + (1 - a) * range.Lightest);

        foreach (var slot in new[] { ThemeSlots.Text, ThemeSlots.Muted })
        {
            double l = theme[slot].Luminance;
            double worst = Math.Min(ThemeContrast.Ratio(l, under.Darkest), ThemeContrast.Ratio(l, under.Lightest));

            if (worst < ThemeContrast.Text)
                problems.Add($"не читается: {slot} на слое «{what}»: {worst:0.00}:1, нужно 4.5:1 — сделайте surface плотнее");
        }
    }

    /// <summary>
    /// Шрифт темы: из её папки, если файлы есть, иначе системный.
    /// </summary>
    /// <remarks>
    /// Файл ищется по имени семейства внутри его папки («./fonts/#Имя»),
    /// а системное имя стоит запасом: не нашёлся файл — будет Segoe UI,
    /// а не квадраты вместо букв.
    /// </remarks>
    private static FontFamily Font(Theme theme, string names)
    {
        if (theme.Fonts.Files.Count == 0)
            return Bundled(names);

        var folder = new Uri(theme.Folder.TrimEnd('\\') + "\\");

        var local = theme.Fonts.Files
            .Select(file => Path.GetRelativePath(theme.Folder, Path.GetDirectoryName(file)!).Replace('\\', '/'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .SelectMany(dir => names.Split(',').Select(n => $"./{(dir == "." ? string.Empty : dir + "/")}#{n.Trim()}"));

        return new FontFamily(folder, string.Join(", ", local.Append(names).Append("Segoe UI")));
    }

    /// <summary>Каталог с вшитым шрифтом Onest (OFL); у него одно семейство — «Onest».</summary>
    private static readonly Uri FontsFolder = new("pack://application:,,,/Zephyron;component/Assets/Fonts/");

    /// <summary>
    /// Список шрифтов, в котором «Onest» означает вшитый файл, а не установленный в системе.
    /// </summary>
    /// <remarks>Остальные имена — системные, как есть: они и есть запасные (Segoe UI).</remarks>
    internal static FontFamily Bundled(string names)
    {
        var list = names.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        if (!list.Any(n => n.Equals("Onest", StringComparison.OrdinalIgnoreCase)))
            return new FontFamily(names);

        return new FontFamily(FontsFolder, string.Join(", ",
            list.Select(n => n.Equals("Onest", StringComparison.OrdinalIgnoreCase) ? "./#Onest" : n)));
    }

    private static BitmapImage Load(string path, int decodeWidth)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri(path);

        // Под размер окна, а не целиком: обои 4K в полном размере —
        // сотня мегабайт памяти ради картинки, которую видно в 1080 точек.
        image.DecodePixelWidth = decodeWidth;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();

        return image;
    }

    internal static TileBrush Stretch(TileBrush brush, BackgroundFit fit, Size size)
    {
        switch (fit)
        {
            case BackgroundFit.Contain:
                brush.Stretch = System.Windows.Media.Stretch.Uniform;
                break;

            case BackgroundFit.Tile:
                brush.Stretch = System.Windows.Media.Stretch.None;
                brush.TileMode = TileMode.Tile;
                brush.ViewportUnits = BrushMappingMode.Absolute;
                brush.Viewport = new Rect(0, 0, size.Width, size.Height);
                break;

            default:
                brush.Stretch = System.Windows.Media.Stretch.UniformToFill;
                break;
        }

        return brush;
    }

    /// <summary>
    /// Яркость самого тёмного и самого светлого места картинки под затемнением.
    /// </summary>
    /// <remarks>
    /// По второму и девяносто восьмому процентилю, а не по крайним точкам:
    /// один белый пиксель в углу не должен забраковать тему, текст над ним
    /// всё равно не стоит.
    /// </remarks>
    internal static (double Darkest, double Lightest) LuminanceRange(BitmapSource image, ThemeColor backdrop, double dim)
    {
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        int stride = converted.PixelWidth * 4;
        var pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);

        var shade = backdrop with { A = (byte)Math.Round(dim * 255) };
        var values = new List<double>(pixels.Length / 4);

        for (int i = 0; i + 3 < pixels.Length; i += 4)
        {
            var pixel = new ThemeColor(255, pixels[i + 2], pixels[i + 1], pixels[i]);
            values.Add(shade.Over(pixel).Luminance);
        }

        if (values.Count == 0)
            return (backdrop.Luminance, backdrop.Luminance);

        values.Sort();

        return (values[(int)(values.Count * 0.02)], values[Math.Min(values.Count - 1, (int)(values.Count * 0.98))]);
    }

    /// <summary>Подменяет словарь палитры — узнаётся по ключу, а не по месту.</summary>
    private static void Swap(ResourceDictionary dictionary)
    {
        var application = Application.Current;

        if (application is null)
            return;

        var merged = application.Resources.MergedDictionaries;

        // По ключу, а не по индексу: словари могут переставить, и подмена
        // по месту однажды заменила бы стили.
        for (int i = 0; i < merged.Count; i++)
        {
            if (merged[i].Contains("BackdropColor"))
            {
                merged[i] = dictionary;
                TitleBar.RefreshAll();
                Swapped?.Invoke();
                return;
            }
        }

        merged.Insert(0, dictionary);
        TitleBar.RefreshAll();
        Swapped?.Invoke();
    }

    /// <summary>Ресурсы темы сменились: окно перекладывает то, что считается кодом (картинку, уложенную руками).</summary>
    public static event Action? Swapped;

    private static Color ToColor(ThemeColor color) => Color.FromArgb(color.A, color.R, color.G, color.B);

    private static ScaleTransform Scale(double scale) => Frozen(new ScaleTransform(scale, scale));

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}

/// <summary>
/// Что человек хочет видеть из задуманного темой: фон, стекло, затемнение.
/// </summary>
public sealed record Appearance(bool Background, bool Blur, int DimSteps,
    string? Font = null, double Scale = 1.0)
{
    /// <summary>Ступени масштаба окна — как в Telegram.</summary>
    public static IReadOnlyList<double> Scales { get; } = [0.9, 1.0, 1.1, 1.25, 1.5];

    /// <summary>На сколько темнее за одну ступень «темнее».</summary>
    public const double DimStep = 0.12;

    /// <summary>Самое тёмное притемнение («значительно темнее»): картинка ещё угадывается.</summary>
    public const double DimCeiling = 0.97;

    public static Appearance Default { get; } = new(true, true, 0);

    public static Appearance From(AppSettings settings) =>
        new(settings.ThemeBackgroundShown, settings.ThemeBlur, Math.Clamp(settings.ThemeDimSteps, 0, 2),
            Blank(settings.UiFont), Math.Clamp(settings.UiScale, 0.8, 1.75));

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
