using System.Windows;
using Zephyron.Core;
using Zephyron.Core.Updates;

namespace Zephyron.Gui.Views;

/// <summary>«Zephyron обновлён до X»: что нового в запущенной версии. Показывается один раз после обновления.</summary>
public partial class WhatsNewWindow : Window
{
    private readonly string _version;

    public WhatsNewWindow(string version)
    {
        InitializeComponent();

        _version = version;
        Heading.Text = $"Zephyron обновлён до {version}";

        // Примечания берутся у GitHub: пока не пришли, окно без списка — «Все изменения» ведёт на страницу выпуска.
        Loaded += async (_, _) =>
        {
            try
            {
                var all = await UpdateCheck.ReleasesAsync(CancellationToken.None);
                var release = all.FirstOrDefault(r => string.Equals(r.Version, version, StringComparison.OrdinalIgnoreCase));

                if (release is null || !IsLoaded)
                    return;

                Notes.Children.Clear();
                UpdateWindow.Fill(Notes, ReleaseNotesText.Sections(release.Notes));
            }
            catch (Exception)
            {
                // Нет сети — список просто не появится.
            }
        };
    }

    /// <summary>
    /// Показывает окно, если версия сменилась с прошлого запуска (<see cref="UpdateGreeting"/>).
    /// Прошлый запуск запоминается всегда — иначе следующий запуск той же версии принял бы её за новую.
    /// </summary>
    public static void ShowIfDue(Window owner)
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);
        var current = UpdateCheck.Current;
        bool due = UpdateGreeting.Due(settings, current);

        if (settings.LastRunVersion != current)
            UpdateGreeting.Seen(settings, current).Save(AppSettings.DefaultPath);

        if (!due)
            return;

        Journal.Write("окно", $"уведомление после обновления до {current}");
        new WhatsNewWindow(current) { Owner = owner }.ShowDialogDimmed();
    }

    private void OnAll(object sender, RoutedEventArgs e) =>
        Links.Open($"{About.Repository}/releases/tag/v{_version}");

    private void OnOk(object sender, RoutedEventArgs e) => Close();
}
