using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Zephyron.Core;
using Zephyron.Gui.Views;

namespace Zephyron.Gui;

/// <summary>Кнопка «Поддержать» везде одна: маленькое окно с двумя ссылками (прототип #w-donate).</summary>
internal static class DonateMenu
{
    public static void Show(object sender)
    {
        var owner = sender is DependencyObject d ? Window.GetWindow(d) : null;
        owner ??= Application.Current?.Windows.OfType<MainWindow>().FirstOrDefault();

        var window = new Window
        {
            Title = "Поддержать Zephyron",
            Width = 500,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        window.SetResourceReference(FrameworkElement.StyleProperty, "DialogWindow");

        var note = new TextBlock
        {
            Text = "Zephyron бесплатный. Если он вам помогает — можно поддержать разработку.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 14,
            LineHeight = 21,
        };
        note.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

        var buttons = new UniformGrid { Columns = 2, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(Entry("Tribute", About.Support, new Thickness(0, 0, 5, 0)));
        buttons.Children.Add(Entry("tips.tips", About.SupportTips, new Thickness(5, 0, 0, 0)));

        var body = new StackPanel { Margin = new Thickness(22) };
        body.Children.Add(note);
        body.Children.Add(buttons);

        window.Content = body;
        window.ShowDialogDimmed();
    }

    private static Button Entry(string name, string url, Thickness margin)
    {
        var button = new Button { Content = name, Margin = margin, Height = 44 };
        button.SetResourceReference(FrameworkElement.StyleProperty, "Primary");
        button.Click += (_, _) => Links.Open(url);

        return button;
    }
}
