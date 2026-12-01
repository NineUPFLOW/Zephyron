using System.Diagnostics;
using System.IO;
using System.Windows;
using Zephyron.Core;
using Zephyron.Supervisor;

namespace Zephyron.Gui.Views;

/// <summary>«Нашли баг?»: описание, отчёт (<see cref="SupportReport"/>) и страница новой задачи на GitHub.</summary>
public partial class BugWindow : Window
{
    /// <summary>Знаков описания в адресе: кириллица в адресе — 12 знаков на букву, а длинный адрес GitHub не откроет.</summary>
    private const int MaxBodyInUrl = 500;

    public BugWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => Description.Focus();
    }

    /// <summary>Показывает окно над <paramref name="owner"/>; без владельца — по центру экрана.</summary>
    public static void Show(Window? owner)
    {
        owner ??= Application.Current?.Windows.OfType<MainWindow>().FirstOrDefault();

        var window = new BugWindow { Owner = owner };

        if (owner is null)
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        window.ShowDialogDimmed();
    }

    private void OnSave(object sender, RoutedEventArgs e) => _ = MakeReportAsync(send: false);

    private void OnSend(object sender, RoutedEventArgs e) => _ = MakeReportAsync(send: true);

    private async Task MakeReportAsync(bool send)
    {
        SaveButton.IsEnabled = SendButton.IsEnabled = false;
        // Отчёт проверяет сайты вживую — это до полуминуты; без слов казалось, что окно зависло.
        Status.Text = "Создаю отчёт: проверяю сайты и собираю журналы — до минуты…";
        var note = Description.Text;

        try
        {
            var result = await Task.Run(() => SupportReport.Create(MainWindow.Version(), machine: true, note: note));
            var name = Path.GetFileName(result.Path);

            try
            {
                Process.Start("explorer.exe", $"/select,\"{result.Path}\"")?.Dispose();
            }
            catch (Exception)
            {
                // Проводник не открылся — имя названо в строке состояния, файл на месте.
            }

            if (send)
            {
                Links.Open(IssueAddress(note));
                Status.Text = $"Открыл страницу на GitHub. Перетащите в неё файл {name} из папки reports.";
            }
            else
            {
                Status.Text = $"Отчёт сохранён: {name} — в папке reports.";
            }
        }
        catch (Exception ex)
        {
            Status.Text = "Отчёт создать не удалось: " + ex.GetBaseException().Message;
        }
        finally
        {
            SaveButton.IsEnabled = SendButton.IsEnabled = true;
        }
    }

    /// <summary>Новая задача с уже вписанным описанием и версией.</summary>
    internal static string IssueAddress(string description)
    {
        var text = description.Trim();

        if (text.Length > MaxBodyInUrl)
            text = text[..MaxBodyInUrl];

        var body = (text.Length > 0 ? text + "\n\n" : string.Empty) + $"Версия: {MainWindow.Version()}";

        // Заголовок задачи — первая строка описания: без него GitHub открывал пустое поле,
        // и задачи приходили без названия.
        var first = text.Split('\n', 2)[0].Trim();
        var title = first.Length == 0 ? "Ошибка в Zephyron" : first.Length > 80 ? first[..80] + "…" : first;

        return $"{About.Issues}/new?title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(body)}";
    }
}
