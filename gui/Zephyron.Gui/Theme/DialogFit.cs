using System.Windows;

namespace Zephyron.Gui;

/// <summary>
/// Окно-диалог не больше экрана: размер зажимается в рабочую область (минус поля), а сам диалог
/// встаёт по центру окна-хозяина. Ставится стилем DialogWindow, поэтому действует на все диалоги.
/// </summary>
public static class DialogFit
{
    public static readonly DependencyProperty IsOnProperty = DependencyProperty.RegisterAttached(
        "IsOn", typeof(bool), typeof(DialogFit), new PropertyMetadata(false, OnChanged));

    public static bool GetIsOn(DependencyObject element) => (bool)element.GetValue(IsOnProperty);

    public static void SetIsOn(DependencyObject element, bool value) => element.SetValue(IsOnProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Window window || e.NewValue is not true)
            return;

        var area = SystemParameters.WorkArea;
        window.MaxHeight = Math.Min(window.MaxHeight, area.Height - 40);
        window.MaxWidth = Math.Min(window.MaxWidth, area.Width - 40);
        window.MinHeight = Math.Min(window.MinHeight, window.MaxHeight);
        window.MinWidth = Math.Min(window.MinWidth, window.MaxWidth);
    }
}
