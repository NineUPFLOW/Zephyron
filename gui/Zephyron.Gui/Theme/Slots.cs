using System.Windows;
using System.Windows.Media;

namespace Zephyron.Gui;

/// <summary>
/// Дополнительные места в шаблонах прототипа (CardBox, NavItem, PowerButton, Row): значок, значение справа
/// и «правый слот» шапки карточки. Шаблон читает их через TemplateBinding; своего поведения у них нет.
/// </summary>
public static class Slots
{
    /// <summary>Значок геометрией (Theme/Icons.xaml, ключи Ico…), рисуется 20×20 цветом подписи.</summary>
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached(
        "Icon", typeof(Geometry), typeof(Slots), new PropertyMetadata(null));

    public static Geometry? GetIcon(DependencyObject element) => (Geometry?)element.GetValue(IconProperty);

    public static void SetIcon(DependencyObject element, Geometry? value) => element.SetValue(IconProperty, value);

    /// <summary>Значение справа от подписи пункта меню («Вкл», «32 маршрута», «Защищён»).</summary>
    public static readonly DependencyProperty ValueProperty = DependencyProperty.RegisterAttached(
        "Value", typeof(object), typeof(Slots), new PropertyMetadata(null));

    public static object? GetValue(DependencyObject element) => element.GetValue(ValueProperty);

    public static void SetValue(DependencyObject element, object? value) => element.SetValue(ValueProperty, value);

    /// <summary>Правый край шапки карточки: бледная подпись, кнопка питания, переключатель.</summary>
    public static readonly DependencyProperty RightProperty = DependencyProperty.RegisterAttached(
        "Right", typeof(object), typeof(Slots), new PropertyMetadata(null));

    public static object? GetRight(DependencyObject element) => element.GetValue(RightProperty);

    public static void SetRight(DependencyObject element, object? value) => element.SetValue(RightProperty, value);


}
