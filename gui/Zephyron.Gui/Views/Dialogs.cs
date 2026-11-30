using System.Windows;

namespace Zephyron.Gui.Views;

/// <summary>Единый показ модальных окон: главное окно на это время затемняется.</summary>
internal static class Dialogs
{
    /// <summary>
    /// <see cref="Window.ShowDialog"/> с затемнением главного окна (<see cref="MainWindow.SetScrim"/>).
    /// Главное окно — владелец, если владельца нет и оно открыто; спрятанное в трей не затемняется.
    /// </summary>
    public static bool? ShowDialogDimmed(this Window window)
    {
        var main = window.Owner as MainWindow ?? Application.Current?.Windows.OfType<MainWindow>().FirstOrDefault();

        if (main is not { IsVisible: true } || ReferenceEquals(main, window))
            return window.ShowDialog();

        window.Owner ??= main;
        main.SetScrim(true);

        try
        {
            return window.ShowDialog();
        }
        finally
        {
            main.SetScrim(false);
        }
    }
}
