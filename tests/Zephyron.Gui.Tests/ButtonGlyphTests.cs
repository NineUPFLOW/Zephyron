using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Xunit;

namespace Zephyron.Gui.Tests;

/// <summary>
/// Значок и стрелка меню в шаблоне кнопки (ButtonGlyph) — «Наблюдение» 10.10.
/// </summary>
public sealed class ButtonGlyphTests
{
    [Theory]
    [InlineData("Ghost")]
    [InlineData("Primary")]
    public void TheIconStandsBeforeTheCaptionInTheButtonsColour(string style) => Sta.Run(() =>
    {
        var button = Make(style, "Очистить");
        ButtonGlyph.SetLead(button, "");
        Lay(button);

        var lead = (TextBlock)button.Template.FindName("LeadGlyph", button);

        Assert.Equal(Visibility.Visible, lead.Visibility);
        Assert.Equal("", lead.Text);
        Assert.Equal(((SolidColorBrush)button.Foreground).Color, ((SolidColorBrush)lead.Foreground).Color);
    });

    [Fact]
    public void WithoutAnIconAButtonLooksAsBefore() => Sta.Run(() =>
    {
        var button = Make("Ghost", "Скопировать ссылку");
        Lay(button);

        Assert.Equal(Visibility.Collapsed, ((TextBlock)button.Template.FindName("LeadGlyph", button)).Visibility);
        Assert.Equal(Visibility.Collapsed, ((FrameworkElement)button.Template.FindName("MenuArrow", button)).Visibility);
    });

    [Fact]
    public void AMenuButtonShowsTheArrow() => Sta.Run(() =>
    {
        var button = Make("Ghost", "Программа: все");
        ButtonGlyph.SetMenu(button, true);
        Lay(button);

        Assert.Equal(Visibility.Visible, ((FrameworkElement)button.Template.FindName("MenuArrow", button)).Visibility);
    });

    private static Button Make(string style, string caption) => new()
    {
        Style = (Style)Application.Current.FindResource(style),
        Content = caption,
    };

    private static void Lay(Button button)
    {
        button.Measure(new Size(400, 100));
        button.Arrange(new Rect(0, 0, 400, 100));
    }
}
