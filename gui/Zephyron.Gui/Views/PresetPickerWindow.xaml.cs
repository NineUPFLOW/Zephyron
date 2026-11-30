using System.IO;
using System.Windows;
using System.Windows.Controls;
using Zephyron.Core;
using Zephyron.Zapret;

namespace Zephyron.Gui.Views;

/// <summary>Строка окна «Пресет десинка».</summary>
public sealed record PresetPick(string Name, string Note, bool Chosen)
{
    /// <summary>Имя строки для экранного диктора и UI Automation (иначе — служебная запись типа).</summary>
    public override string ToString() => Name;

    public Visibility MarkShown => Chosen ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>
/// «Пресет десинка»: поиск и список пресетов в порядке «Десинка» (<see cref="PresetNewness"/>).
/// </summary>
/// <remarks>Окно ничего не пишет: выбранное имя отдаёт в <see cref="Chosen"/>, запись и предложение перезапуска — за вызвавшим.</remarks>
public partial class PresetPickerWindow : Window
{
    private readonly IReadOnlyList<PresetPick> _all;

    /// <summary>Выбранный пресет; <c>null</c> — окно закрыли без выбора.</summary>
    public string? Chosen { get; private set; }

    public PresetPickerWindow()
    {
        InitializeComponent();

        var current = AppSettings.Load(AppSettings.DefaultPath).PresetName;

        try
        {
            _all = PresetNewness.Order(
                    new PresetReader().Read(ZapretPaths.PresetFiles),
                    preset => Path.GetFileNameWithoutExtension(preset.FilePath),
                    preset => preset.BuiltinVersion)
                .Select(preset => Path.GetFileNameWithoutExtension(preset.FilePath))
                .Select(name => new PresetPick(name, PresetRow.Describe(name),
                    string.Equals(name, current, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _all = [];
        }

        Show(string.Empty);
        Loaded += (_, _) => Search.Focus();
    }

    private void Show(string query)
    {
        var found = _all.Where(p => p.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();

        List.ItemsSource = found;
        Empty.Visibility = found.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSearch(object sender, TextChangedEventArgs e) => Show(Search.Text.Trim());

    private void OnPick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PresetPick pick })
            return;

        Chosen = pick.Name;
        DialogResult = true;
    }
}
