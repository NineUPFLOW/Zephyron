using System.Windows;
using System.Windows.Input;

namespace Zephyron.Gui.Views;

/// <summary>Спрашивает название папки: новой или переименованной.</summary>
public partial class FolderNameWindow : Window
{
    /// <summary>Длина названия: шапка папки — одна строка.</summary>
    public const int MaxLength = 40;

    /// <summary>Название; <c>null</c> — отказались.</summary>
    public string? Chosen { get; private set; }

    private readonly IReadOnlyCollection<string> _reserved;

    private readonly bool _pool;

    private readonly IReadOnlyList<(string Name, string Shown)> _existing;

    /// <param name="head">Заголовок окна.</param>
    /// <param name="reserved">
    /// Занятые имена. Программы — всегда: их папки только «Домены» и «Адреса»,
    /// и папка с тем же именем слилась бы с программой.
    /// </param>
    /// <param name="initial">Что стоит в поле сразу — у переименования прежнее имя.</param>
    /// <param name="action">Подпись кнопки.</param>
    /// <param name="pool">Имя пула серверов, а не папки маршрутов: у пула свои пояснения.</param>
    /// <param name="existing">Папки, куда можно положить сразу: имя и подпись. Пусто — только новая.</param>
    public FolderNameWindow(string head, IReadOnlyCollection<string> reserved, string? initial = null, string action = "Сделать",
        bool pool = false, IReadOnlyList<(string Name, string Shown)>? existing = null)
    {
        InitializeComponent();
        _reserved = reserved;
        _pool = pool;
        _existing = existing ?? [];

        Head.Text = head;
        NameBox.Text = initial ?? string.Empty;
        Confirm.Content = action;

        if (existing is { Count: > 0 })
        {
            ExistingBlock.Visibility = Visibility.Visible;
            NameLabel.Text = "Или новая папка";

            foreach (var (name, shown) in existing)
            {
                var button = new System.Windows.Controls.Button
                {
                    Content = shown,
                    Style = (Style)FindResource("SmallButton"),
                    Margin = new Thickness(0, 0, 8, 8),
                };

                System.Windows.Automation.AutomationProperties.SetName(button, "В папку " + shown);
                button.Click += (_, _) =>
                {
                    Chosen = name;
                    DialogResult = true;
                };

                Existing.Children.Add(button);
            }
        }

        if (pool)
        {
            Title = "Группа серверов";
            Note.Text = "Группа — это папка с серверами из любых подписок. Маршрут «через VPN», направленный в группу, идёт только через её серверы.";
            NameLabel.Text = "Название группы";
            NameBox.SetValue(Hint.TextProperty, "например, Россия");
        }

        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    private void OnKey(object sender, KeyEventArgs e) => Problem.Visibility = Visibility.Collapsed;

    private void OnCreate(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();

        if (name.Length == 0 || name.Length > MaxLength)
        {
            Problem.Text = $"Название — от одного до {MaxLength} знаков.";
            Problem.Visibility = Visibility.Visible;
            return;
        }

        // Набрал имя уже существующей папки — значит, в неё.
        if (_existing.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(f.Shown, name, StringComparison.OrdinalIgnoreCase)) is { Name: not null } same)
        {
            Chosen = same.Name;
            DialogResult = true;
            return;
        }

        if (_reserved.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            Problem.Text = _pool
                ? $"«{name}» уже занято: такая группа уже есть."
                : $"«{name}» уже занято: такая папка или программа уже есть.";
            Problem.Visibility = Visibility.Visible;
            return;
        }

        Chosen = name;
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
