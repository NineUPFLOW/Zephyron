namespace Zephyron.Core.Themes;

/// <summary>
/// «Случайная тема»: гармоничная палитра из одного оттенка, которая всегда читается.
/// </summary>
/// <remarks>
/// <para>
/// Владелец 01.12: случайная тема должна выглядеть хорошо «без галлюцинаций» — не набор
/// случайных цветов. Поэтому случайны только оттенок, тёмная или светлая основа и сдвиг
/// акцента, а всё остальное выводится по правилам наших тем («Сигнал», «Иней»): фон, карточки
/// и рамки — тот же оттенок с малой насыщенностью и ступенями светлоты, текст почти без
/// цвета, акцент — насыщенный, «сбой» красный, «внимание» янтарный, «работает» зелёный.
/// </para>
/// <para>
/// Читаемость не на совести случая: палитра проходит <see cref="ThemeFixer"/> — тот же, что
/// у кнопки «Поправить» в редакторе, — и пары, не дотянувшие до порога, сдвигаются по светлоте.
/// </para>
/// </remarks>
public static class RandomTheme
{
    /// <summary>Имя по оттенку: самоцветы и пигменты, без «-ая».</summary>
    private static readonly (double Upto, string Name)[] Names =
    [
        (15, "Кармин"), (40, "Янтарь"), (62, "Шафран"), (90, "Олива"), (150, "Малахит"), (175, "Мята"),
        (200, "Бирюза"), (225, "Лазурь"), (250, "Кобальт"), (275, "Индиго"), (300, "Фиалка"),
        (330, "Фуксия"), (360, "Кармин"),
    ];

    /// <param name="random">Источник случайности; тестам — с зерном.</param>
    public static ThemeDraft Create(Random random)
    {
        double hue = random.NextDouble() * 360;
        bool light = random.NextDouble() < 0.3;

        // Акцент — тот же оттенок или соседний: так сочетания не спорят друг с другом.
        double accentHue = (hue + (random.NextDouble() < 0.5 ? 0 : random.NextDouble() * 60 - 30) + 360) % 360;
        double tint = 0.14 + random.NextDouble() * 0.16;

        var colors = light ? Light(hue, accentHue, tint) : Dark(hue, accentHue, tint);
        colors[ThemeSlots.OnAccent] = ColorMath.ReadableOn(colors[ThemeSlots.AccentFill]);

        var name = Names.First(n => accentHue < n.Upto).Name + (light ? " · день" : " · ночь");

        return new ThemeDraft
        {
            Name = name,
            Author = "Zephyron — случайная",
            Colors = ThemeFixer.Fix(colors),
        };
    }

    private static Dictionary<string, ThemeColor> Dark(double hue, double accentHue, double tint)
    {
        var accent = ColorMath.FromHsl(accentHue, 0.78, 0.66);

        return new Dictionary<string, ThemeColor>
        {
            [ThemeSlots.Backdrop] = ColorMath.FromHsl(hue, tint, 0.075),
            [ThemeSlots.Surface] = ColorMath.FromHsl(hue, tint, 0.10),
            [ThemeSlots.Raised] = ColorMath.FromHsl(hue, tint, 0.125),
            [ThemeSlots.Border] = ColorMath.FromHsl(hue, tint * 0.8, 0.19),
            [ThemeSlots.Text] = ColorMath.FromHsl(hue, 0.12, 0.96),
            [ThemeSlots.Muted] = ColorMath.FromHsl(hue, 0.08, 0.64),
            [ThemeSlots.Faint] = ColorMath.FromHsl(hue, 0.06, 0.55),
            [ThemeSlots.Accent] = accent,
            [ThemeSlots.AccentDim] = ColorMath.FromHsl(accentHue, 0.55, 0.20),
            [ThemeSlots.AccentFill] = accent,
            [ThemeSlots.Danger] = ColorMath.FromHsl(2, 0.90, 0.68),
            [ThemeSlots.Warn] = ColorMath.FromHsl(38, 0.95, 0.62),
            [ThemeSlots.WarnFill] = ColorMath.FromHsl(38, 0.95, 0.62),
            [ThemeSlots.Success] = ColorMath.FromHsl(145, 0.55, 0.56),
            [ThemeSlots.Window] = ColorMath.FromHsl(hue, tint, 0.075),
        };
    }

    private static Dictionary<string, ThemeColor> Light(double hue, double accentHue, double tint)
    {
        var accent = ColorMath.FromHsl(accentHue, 0.80, 0.40);

        return new Dictionary<string, ThemeColor>
        {
            [ThemeSlots.Backdrop] = ColorMath.FromHsl(hue, tint + 0.1, 0.94),
            [ThemeSlots.Surface] = ColorMath.FromHsl(hue, tint + 0.2, 0.985),
            [ThemeSlots.Raised] = ColorMath.FromHsl(hue, tint, 0.97),
            [ThemeSlots.Border] = ColorMath.FromHsl(hue, tint, 0.85),
            [ThemeSlots.Text] = ColorMath.FromHsl(hue, 0.25, 0.12),
            [ThemeSlots.Muted] = ColorMath.FromHsl(hue, 0.12, 0.36),
            [ThemeSlots.Faint] = ColorMath.FromHsl(hue, 0.08, 0.46),
            [ThemeSlots.Accent] = accent,
            [ThemeSlots.AccentDim] = ColorMath.FromHsl(accentHue, 0.65, 0.88),
            [ThemeSlots.AccentFill] = accent,
            [ThemeSlots.Danger] = ColorMath.FromHsl(2, 0.75, 0.44),
            [ThemeSlots.Warn] = ColorMath.FromHsl(30, 0.95, 0.36),
            [ThemeSlots.WarnFill] = ColorMath.FromHsl(38, 0.95, 0.55),
            [ThemeSlots.Success] = ColorMath.FromHsl(145, 0.60, 0.34),
            [ThemeSlots.Window] = ColorMath.FromHsl(hue, tint + 0.1, 0.94),
        };
    }
}
