using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Zephyron.Core;
using Zephyron.Core.Updates;

namespace Zephyron.Gui.Views;

/// <summary>Что подменщику передала программа перед своим закрытием.</summary>
/// <param name="Downloaded">Подпись к шагу «Скачано»: «112 МБ через туннель».</param>
/// <param name="NotesFile">Чейнджлог новой версии (окно «что нового» берёт его с GitHub, поле оставлено для совместимости запуска).</param>
public sealed record ApplyOptions(
    int ProcessId,
    string Source,
    string Target,
    string From,
    string To,
    string Downloaded,
    string? NotesFile)
{
    /// <summary>Разбирает то, что собрал <see cref="UpdateInstaller.ApplierArguments"/>.</summary>
    public static ApplyOptions? Parse(string[] args)
    {
        int at = Array.IndexOf(args, UpdateApplyWindow.Switch);

        if (at < 0 || args.Length < at + 7 || !int.TryParse(args[at + 1], out int processId))
            return null;

        return new ApplyOptions(
            processId,
            args[at + 2],
            args[at + 3],
            args[at + 4],
            args[at + 5],
            args[at + 6],
            args.Length > at + 7 && args[at + 7].Length > 0 ? args[at + 7] : null);
    }
}

/// <summary>
/// Окно подмены файлов — вместо чёрного cmd (прототип #w-updating, #w-upfail).
/// </summary>
/// <remarks>
/// <para>
/// Запущено из копии программы в runtime\update\updater: сама программа
/// к этому времени закрывается, и её exe надо заменить. Работа — в
/// <see cref="UpdateApplier"/>; окно только показывает шаги и даёт выбор,
/// когда что-то не заменилось: повторить, вернуть прежнюю версию или
/// запустить как есть. «Отменить» из прототипа нет: скачивание кончилось ещё
/// в программе, а замену на полпути не бросить — половина новых файлов хуже обеих версий.
/// </para>
/// <para>
/// Тема — встроенная тёмная (<see cref="Themes.ApplyBuiltIn"/>): картинка или видео темы
/// держали бы файлы той самой папки, которую подменяем.
/// </para>
/// </remarks>
public partial class UpdateApplyWindow : Window
{
    /// <summary>Ключ роли подменщика.</summary>
    public const string Switch = UpdateInstaller.ApplierSwitch;

    private static readonly string[] StepTitles =
        ["Скачиваю обновление", "Проверяю, что файл целый", "Ставлю новую версию", "Перезапускаю Zephyron"];

    private enum Mark { Pending, Running, Done, Failed }

    private readonly ApplyOptions _options;
    private readonly UpdateApplier _applier;
    private readonly TextBlock[] _steps = new TextBlock[StepTitles.Length];
    private bool _busy;
    private DispatcherTimer? _closing;

    public UpdateApplyWindow(ApplyOptions options)
    {
        InitializeComponent();
        // Не выше рабочей области: низ с кнопками не уходит под панель задач.
        MaxHeight = SystemParameters.WorkArea.Height - 40;

        _options = options;
        _applier = new UpdateApplier(options.Source, options.Target,
            System.IO.Path.Combine(options.Target, UpdateInstaller.StagingDirectory, "backup"));

        Heading.Text = $"Ставлю версию {options.To}";

        for (int i = 0; i < _steps.Length; i++)
        {
            _steps[i] = new TextBlock { FontSize = 14, Margin = new Thickness(0, 0, 0, 8) };
            Steps.Children.Add(_steps[i]);
            SetStep(i, Mark.Pending);
        }

        // Посреди замены окно не закрывается: половина новых файлов
        // и половина прежних — хуже любой из двух версий.
        Closing += (_, e) =>
        {
            if (_busy)
                e.Cancel = true;
        };

        Loaded += async (_, _) => await Safe(RunAsync);
    }

    /// <summary>
    /// Сбой посреди замены файлов не роняет окно: файлы могут быть заменены наполовину,
    /// и человеку нужен выбор — снова или вернуть прежнюю версию.
    /// </summary>
    private async Task Safe(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            _busy = false;
            ShowError("Обновление прервалось", ex.GetBaseException().Message,
                "Попробуйте снова или верните прежнюю версию.", retry: true, rollBack: true, asIs: false);
        }
    }

    /// <summary>● идёт, ○ ждёт, ✓ готово, ✗ сорвалось — признак не только цветом.</summary>
    private void SetStep(int index, Mark mark)
    {
        var (glyph, brush) = mark switch
        {
            Mark.Done => ("✓", "Ok"),
            Mark.Failed => ("✗", "Danger"),
            Mark.Running => ("●", "Text"),
            _ => ("○", "Faint"),
        };

        _steps[index].Text = $"{glyph} {StepTitles[index]}";
        _steps[index].SetResourceReference(TextBlock.ForegroundProperty, brush);
    }

    private async Task RunAsync()
    {
        _busy = true;

        SetStep(0, Mark.Done);
        SetStep(1, Mark.Done);
        ShowProgress("Жду, пока программа освободит свои файлы");

        bool exited = await UpdateApplier.WaitForExitAsync(_options.ProcessId, TimeSpan.FromMinutes(1), CancellationToken.None);

        if (!exited)
        {
            _busy = false;
            SetStep(2, Mark.Failed);
            ShowError("Программа не остановилась",
                "Zephyron всё ещё работает — заменить его файлы нельзя.",
                "Закройте его через трей («Выход») и нажмите «Попробовать снова». Файлы ещё не тронуты.",
                retry: true, rollBack: false, asIs: false, retryWait: true);
            return;
        }

        await Task.Run(_applier.StopLeftovers);

        await CopyAsync();
    }

    private async Task CopyAsync()
    {
        _busy = true;
        ShowProgress("Копирую новые файлы");
        ShowCount(_applier.Done, _applier.Total);

        // В поток окна явно: Progress берёт контекст при создании, а он бывает
        // пустым, и тогда отчёт шёл бы в пул — мимо окна.
        var progress = new Progress<ApplyProgress>(p =>
            Dispatcher.BeginInvoke(() => ShowCount(p.Done, p.Total)));
        var failure = await Task.Run(() => _applier.CopyAsync(progress, CancellationToken.None));

        _busy = false;

        if (failure is not null)
        {
            SetStep(2, Mark.Failed);

            var who = failure.Lockers.Count > 0
                ? "его держит другая программа: " + string.Join(", ", failure.Lockers.Select(FileLockers.Describe)) + "."
                : failure.Reason;

            ShowError("Не получилось заменить файл",
                $"Не заменился файл {failure.File} — {who}",
                $"Новые файлы уже на месте ({_applier.Done} из {_applier.Total}), этот остался прежним. "
                    + (failure.Lockers.Count > 0
                        ? "Закройте эту программу и нажмите «Попробовать снова»."
                        : $"Нажмите «Попробовать снова»; не поможет — «Вернуть старую версию» ({_options.From})."),
                retry: true, rollBack: _applier.CanRollBack, asIs: true);
            return;
        }

        ShowCount(_applier.Total, _applier.Total);
        SetStep(2, Mark.Done);
        SetStep(3, Mark.Running);

        ShowDone($"Обновлено до {_options.To}", "Открываю программу…");
    }

    private async void OnRetry(object sender, RoutedEventArgs e)
    {
        if (RetryButton.Tag is true)
        {
            RetryButton.Tag = null;
            await Safe(RunAsync);
            return;
        }

        await Safe(CopyAsync);
    }

    private async void OnRollBack(object sender, RoutedEventArgs e) => await Safe(RollBackAsync);

    private async Task RollBackAsync()
    {
        _busy = true;
        ShowProgress($"Возвращаю файлы {_options.From}…");

        int failed = await Task.Run(_applier.RollBack);

        _busy = false;

        if (failed > 0)
        {
            ShowError("Вернулось не всё",
                $"Не вернулось файлов: {failed}. Какие — в журнале.",
                "Перезагрузите Windows и скачайте архив прежней версии с GitHub — это вернёт её целиком.",
                retry: false, rollBack: false, asIs: true);
            return;
        }

        ShowDone($"Возвращена {_options.From}", "Обновление отменено, файлы прежние. Запускаю программу…");
    }

    private void OnAsIs(object sender, RoutedEventArgs e) => LaunchAndClose();

    private void OnOpenNow(object sender, RoutedEventArgs e) => LaunchAndClose();

    private void OnJournal(object sender, RoutedEventArgs e) =>
        Open(System.IO.Path.Combine(_options.Target, UpdateInstaller.LogFile));

    private void ShowPanel(UIElement shown)
    {
        ProgressPanel.Visibility = ProgressPanel == shown ? Visibility.Visible : Visibility.Collapsed;
        ErrorPanel.Visibility = ErrorPanel == shown ? Visibility.Visible : Visibility.Collapsed;
        DonePanel.Visibility = DonePanel == shown ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowProgress(string info)
    {
        SetStep(2, Mark.Running);
        InfoText.Text = info;
        ShowPanel(ProgressPanel);
    }

    private void ShowCount(int done, int total)
    {
        Bar.Maximum = Math.Max(1, total);
        Bar.Value = done;
        CountText.Text = total > 0 ? $"{done} из {total} файлов" : string.Empty;
    }

    private void ShowError(string title, string text, string hint, bool retry, bool rollBack, bool asIs, bool retryWait = false)
    {
        ErrorTitle.Text = title;
        ErrorText.Text = text;
        ErrorHint.Text = hint;

        RetryButton.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
        RetryButton.Tag = retryWait ? true : null;
        RollBackButton.Visibility = rollBack ? Visibility.Visible : Visibility.Collapsed;
        AsIsButton.Visibility = asIs ? Visibility.Visible : Visibility.Collapsed;

        ShowPanel(ErrorPanel);
    }

    private void ShowDone(string title, string text)
    {
        DoneTitle.Text = title;
        DoneText.Text = text;
        ShowPanel(DonePanel);

        // Секунды, чтобы глаз успел прочитать итог; «Открыть сейчас» — не ждать.
        _closing = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _closing.Tick += (_, _) => LaunchAndClose();
        _closing.Start();
    }

    private void LaunchAndClose()
    {
        _closing?.Stop();

        try
        {
            Process.Start(new ProcessStartInfo(System.IO.Path.Combine(_options.Target, "Zephyron.exe"))
            {
                WorkingDirectory = _options.Target,
                UseShellExecute = true,
            })?.Dispose();
        }
        catch (Exception ex)
        {
            ShowError("Программа не стартовала", ex.GetBaseException().Message,
                $"Запустите её сами: {_options.Target}\\Zephyron.exe.", retry: false, rollBack: false, asIs: false);
            return;
        }

        Close();
    }

    private static void Open(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception)
        {
            // Нечем открыть — не повод ронять окно подмены.
        }
    }
}
