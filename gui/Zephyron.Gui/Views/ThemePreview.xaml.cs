using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Zephyron.Core;
using Zephyron.Core.Themes;

namespace Zephyron.Gui.Views;

/// <summary>Предпросмотр темы настоящими элементами окна, перекрашенными её ресурсами.</summary>
public partial class ThemePreview : UserControl
{
    private Theme? _shown;

    public ThemePreview()
    {
        InitializeComponent();

        // Значения у пунктов меню — как в окне («Вкл» акцентом, «49» у маршрутов).
        foreach (var (item, text, on) in new[] { (NavVpn, "Вкл", true), (NavDesync, "Вкл", true), (NavRoutes, "49 маршрутов", true) })
        {
            var label = new TextBlock { Text = text, FontSize = 16 };
            label.SetResourceReference(TextBlock.ForegroundProperty, on ? "Accent" : "Faint");
            Slots.SetValue(item, label);
        }

        Lanes.Show(HomeState.Running, HomeState.Running, HomeState.Running);
    }

    /// <summary>Показывает тему: её цвета, шрифты и фон; <paramref name="tile"/> — картинка фона (у видео — кадр).</summary>
    public void Show(Theme? theme, ThemeTile? tile)
    {
        if (theme is null || ReferenceEquals(theme, _shown))
            return;

        _shown = theme;

        try
        {
            var problems = new List<string>();
            var dictionary = Themes.Build(theme, problems, Appearance.From(AppSettings.Load(AppSettings.DefaultPath)));

            // Живой фон предпросмотру не нужен: кадр берётся из плитки, а плеер, собранный Build, освобождается.
            BackdropVideo.Discard(dictionary);

            Holder.Resources = dictionary;
        }
        catch (Exception)
        {
            // Тема не собралась — предпросмотр остаётся прежним; почему, скажет выбор темы.
        }

        Art.Fill = tile?.Image;
        ArtDim.Opacity = tile?.Image is null ? 1 : tile.Dim;
    }
}
