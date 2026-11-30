using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Xunit;
using Zephyron.Core;
using Zephyron.Core.Themes;

namespace Zephyron.Gui.Tests;

/// <summary>
/// Основа переноса прототипа: шрифт Onest, общий отсвет карточки, новые стили и их ключи.
/// </summary>
public sealed class PrototypeFoundationTests
{
    /// <summary>Папка themes репозитория: из неё читаются theme.json, как их читает программа.</summary>
    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Zephyron.sln")))
                return Path.Combine(directory.FullName, "themes");

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("themes");
    }

    private static readonly Uri Fonts = new("pack://application:,,,/Zephyron;component/Assets/Fonts/");

    /// <summary>Вшитый шрифт находится по pack-адресу и называется «Onest».</summary>
    [Fact]
    public void OnestIsEmbeddedAndResolves()
    {
        Sta.Run(() =>
        {
            Assert.Contains(System.Windows.Media.Fonts.GetFontFamilies(Fonts),
                f => f.FamilyNames.Values.Contains("Onest"));

            var family = Themes.Bundled("Onest, Segoe UI");
            var face = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

            // Вес 400 есть всегда; у переменного файла остальные веса WPF может не выбрать — это допустимо.
            Assert.True(face.TryGetGlyphTypeface(out var glyphs));
            Assert.Contains("Onest", glyphs.Win32FamilyNames.Values.Concat(glyphs.FamilyNames.Values));

            // Кириллица в файле есть (иначе подпись упала бы на Segoe UI).
            Assert.True(glyphs.CharacterToGlyphMap.ContainsKey('Ж'));
        });
    }

    /// <summary>Шрифт темы «как в теме» — Onest: так задано и в запасной палитре, и в theme.json.</summary>
    [Fact]
    public void ThemeFontIsOnestInBothPlaces()
    {
        Sta.Run(() =>
        {
            var fromXaml = (FontFamily)Application.Current.FindResource("UiFont");
            var face = new Typeface(fromXaml, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

            Assert.True(face.TryGetGlyphTypeface(out var glyphs));
            Assert.Contains("Onest", glyphs.FamilyNames.Values);

            var theme = ThemeLoader.Load("dark", Root()).Theme!;
            Assert.Equal("Onest, Segoe UI", theme.Fonts.Ui);

            var built = Themes.Build(theme, [], Appearance.Default);
            var ui = (FontFamily)built["UiFont"];
            Assert.True(new Typeface(ui, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal)
                .TryGetGlyphTypeface(out var built400));
            Assert.Contains("Onest", built400.FamilyNames.Values);
        });
    }

    /// <summary>Отсвет карточки один на тему, замороженный, с параметрами прототипа.</summary>
    [Fact]
    public void CardGlowIsFrozenAndShared()
    {
        Sta.Run(() =>
        {
            var theme = ThemeLoader.Load("dark", Root()).Theme!;
            var built = Themes.Build(theme, [], Appearance.Default);

            foreach (var glow in new[] { (RadialGradientBrush)built["CardGlow"], (RadialGradientBrush)Application.Current.FindResource("CardGlow") })
            {
                Assert.True(glow.IsFrozen);
                Assert.Equal(new Point(0, 0), glow.Center);
                Assert.Equal(new Point(0, 0), glow.GradientOrigin);
                Assert.Equal(1.2, glow.RadiusX);
                Assert.Equal(1.4, glow.RadiusY);
                Assert.Equal(0.45, glow.GradientStops[1].Offset);
                Assert.Equal(0, glow.GradientStops[1].Color.A);
            }

            Assert.Equal(0x26, ((RadialGradientBrush)built["CardGlow"]).GradientStops[0].Color.A);
        });
    }

    /// <summary>Каждый ключ прототипа есть и в собранной теме, и в обеих запасных палитрах.</summary>
    [Fact]
    public void PrototypeKeysExistEverywhere()
    {
        Sta.Run(() =>
        {
            string[] keys =
            [
                "Divider", "Chip", "FieldFill", "FieldEdge", "AccentWash", "AccentSeg", "AccentEdge", "PrimaryFill",
                "PrimaryEdge", "PowerFill", "PowerEdge", "PowerOnEdge", "Ok", "OkSoft", "OkLine", "CardGlow",
            ];

            foreach (var id in new[] { "dark", "light" })
            {
                var built = Themes.Build(ThemeLoader.Load(id, Root()).Theme!, [], Appearance.Default);

                foreach (var key in keys)
                    Assert.True(built.Contains(key), $"{id}: нет {key}");
            }

            foreach (var name in new[] { "Palette", "Light" })
            {
                var xaml = new ResourceDictionary { Source = new Uri($"pack://application:,,,/Zephyron;component/Theme/{name}.xaml", UriKind.Absolute) };

                foreach (var key in keys)
                    Assert.True(xaml.Contains(key), $"{name}: нет {key}");
            }
        });
    }

    /// <summary>Новые стили прототипа находятся, собираются и измеряются.</summary>
    [Fact]
    public void NewPrototypeStylesMeasure()
    {
        Sta.Run(() =>
        {
            object Res(string key) => Application.Current.FindResource(key);

            var panel = new StackPanel();

            panel.Children.Add(new HeaderedContentControl { Style = (Style)Res("CardBox"), Header = "Состояние", Content = new TextBlock { Text = "тело" } });
            panel.Children.Add(new Expander { Style = (Style)Res("CardFold"), Header = "Сворачиваемая", Content = new TextBlock { Text = "тело" }, IsExpanded = true });
            panel.Children.Add(new RadioButton { Style = (Style)Res("NavItem"), Content = "Обзор", IsChecked = true });
            panel.Children.Add(new ToggleButton { Style = (Style)Res("PowerButton"), Content = "Обход выключен" });
            panel.Children.Add(new ToggleButton { Style = (Style)Res("PowerButton"), Content = "Обход включён", IsChecked = true });
            panel.Children.Add(new Button { Style = (Style)Res("PowerMore") });
            panel.Children.Add(new RadioButton { Style = (Style)Res("Segment"), Content = "Простой", IsChecked = true });
            panel.Children.Add(new RadioButton { Style = (Style)Res("Option"), Content = "Вариант" });
            panel.Children.Add(new RadioButton { Style = (Style)Res("ModeSegment"), Content = "Режим" });
            panel.Children.Add(new HeaderedContentControl { Style = (Style)Res("Row"), Header = "Подпись", Content = "значение" });
            panel.Children.Add(new Button { Style = (Style)Res("SmallButton"), Content = "Малая" });
            panel.Children.Add(new Button { Style = (Style)Res("SmallPrimary"), Content = "Малая главная" });
            panel.Children.Add(new Button { Style = (Style)Res("Drop"), Content = "Адаптивный" });
            panel.Children.Add(new Border { Style = (Style)Res("Field"), Child = new TextBlock { Text = "поле" } });

            foreach (var name in new[] { "Pill", "PillAcc", "PillOk", "PillBad", "PillWarn", "Tag", "TagAcc" })
                panel.Children.Add(new ContentControl { Style = (Style)Res(name), Content = name });

            panel.Measure(new Size(760, 3000));
            panel.Arrange(new Rect(panel.DesiredSize));

            // Размеры прототипа: кнопка обхода 250×50, пункт меню 310×50, поле 38.
            var power = panel.Children.OfType<ToggleButton>().First(t => t is not RadioButton);
            Assert.Equal(250, power.DesiredSize.Width);
            Assert.Equal(50, power.DesiredSize.Height);

            var nav = panel.Children.OfType<RadioButton>().First();
            Assert.Equal(310, nav.DesiredSize.Width);
            Assert.Equal(50, nav.DesiredSize.Height);
            var field = new TextBox { Text = "x", Style = (Style)Application.Current.FindResource(typeof(TextBox)) };
            field.Measure(new Size(300, 300));
            Assert.Equal(38, field.DesiredSize.Height);
        });
    }

    /// <summary>Окно-диалог прототипа показывается без рамки Windows и без прозрачности.</summary>
    [Fact]
    public void DialogWindowStyleBuilds()
    {
        Sta.Run(() =>
        {
            var window = new Window
            {
                Style = (Style)Application.Current.FindResource("DialogWindow"),
                Title = "Окно",
                Width = 400,
                Height = 300,
                ShowActivated = false,
                Content = new TextBlock { Text = "тело" },
            };

            window.Show();

            try
            {
                Assert.Equal(WindowStyle.None, window.WindowStyle);
                Assert.False(window.AllowsTransparency);
                Assert.Equal(46, System.Windows.Shell.WindowChrome.GetWindowChrome(window).CaptionHeight);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>«Простой» — по умолчанию: ключ на верхнем уровне приложения, а не в словаре темы.</summary>
    [Fact]
    public void AdvVisibleLivesAtTheTopOfTheApplication()
    {
        Sta.Run(() =>
        {
            Assert.IsType<Visibility>(Application.Current.Resources["AdvVisible"]);
            Assert.DoesNotContain(Application.Current.Resources.MergedDictionaries, d => d.Contains("AdvVisible"));
        });
    }

    /// <summary>Скругления и размеры прототипа не разошлись с документом (см. DesignTokensTests).</summary>
    [Fact]
    public void PrototypeRadiiAreInPlace()
    {
        Sta.Run(() =>
        {
            Assert.Equal(new CornerRadius(15), (CornerRadius)Application.Current.FindResource("RXL"));
            Assert.Equal(new CornerRadius(10), (CornerRadius)Application.Current.FindResource("RLg"));
            Assert.Equal(new CornerRadius(8), (CornerRadius)Application.Current.FindResource("RMd"));
            Assert.Equal(new CornerRadius(6), (CornerRadius)Application.Current.FindResource("RSm"));
        });
    }
}
