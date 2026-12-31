using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Zephyron.Core;
using Zephyron.Core.Updates;
using Zephyron.Supervisor;

namespace Zephyron.Gui.Views;

/// <summary>
/// Карточка «Вышла версия X» на «Обзоре» и установка обновления.
/// </summary>
/// <remarks>
/// Карточка видна, только когда <see cref="UpdateNotice"/> предлагает версию
/// (<see cref="Offer"/>). «Не сейчас» прячет её до следующей версии, «Что изменилось»
/// открывает окно обновления. Установка одна — <see cref="Install"/>.
/// </remarks>
public partial class UpdatePanel : UserControl
{
    /// <summary>Найденное обновление; <c>null</c> — ставить нечего.</summary>
    private ReleaseInfo? _release;

    public UpdatePanel()
    {
        InitializeComponent();
    }

    /// <summary>Показывает карточку, если версию стоит предложить; иначе прячет.</summary>
    public void Offer(AppSettings settings)
    {
        var release = UpdateNotice.Available;

        if (!UpdateNotice.ShouldOffer(release, settings))
        {
            Visibility = Visibility.Collapsed;
            return;
        }

        _release = release;
        Title.Text = "Вышла версия " + release!.Version.TrimStart('v', 'V');

        var highlights = UpdateNotice.Highlights(release.Notes);
        What.Text = highlights.Count > 0 ? string.Join(" · ", highlights) + "." : "Сейчас стоит " + UpdateCheck.Current + ".";
        ChecksumNote.Visibility = release.ChecksumUnavailable ? Visibility.Visible : Visibility.Collapsed;

        // Без суммы установщик откажется (UpdateInstaller.StageAsync): кнопка не обещает того, чего не будет.
        InstallButton.IsEnabled = !release.ChecksumUnavailable;
        Visibility = Visibility.Visible;
    }

    /// <summary>Установка с карточки, из окна обновления и из заголовка окна — одна и та же.</summary>
    /// <param name="askFirst">
    /// <c>false</c> — из окна «Доступно обновление»: «Обновить» там и есть
    /// согласие, а что произойдёт, сказано в его «Подробностях».
    /// </param>
    /// <summary>Ставит выбранную версию — и прошлую (откат из окна версий).</summary>
    public void Install(ReleaseInfo release, bool askFirst)
    {
        _release = release;
        Install(askFirst);
    }

    public void Install(bool askFirst = true)
    {
        if (_release is null && UpdateNotice.Available is { } found)
            _release = found;

        // Карточку могли скрыть («Не сейчас») — ход закачки пишется в неё, и его должно быть видно.
        Visibility = Visibility.Visible;

        _ = InstallAsync(askFirst);
    }

    private void OnInstall(object sender, RoutedEventArgs e) => Install();

    private void OnNotes(object sender, RoutedEventArgs e)
    {
        // Окно обновления (владелец, 06.10): примечания всех пропущенных версий, а не страница выпуска.
        if (UpdateNotice.Available is { } release)
            (Window.GetWindow(this) as MainWindow)?.ShowUpdateWindow(release);
    }

    /// <summary>«Не сейчас»: об этой версии больше не напоминать до следующей.</summary>
    private void OnLater(object sender, RoutedEventArgs e)
    {
        if (UpdateNotice.Available is { } release)
        {
            try
            {
                (AppSettings.Load(AppSettings.DefaultPath) with { DismissedUpdate = release.Version })
                    .Save(AppSettings.DefaultPath);
            }
            catch (Exception)
            {
                // Не сохранилось — напомним при следующем запуске, беды в том нет.
            }
        }

        Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// Ход обновления — строкой под кнопками: закачка идёт там, куда человек смотрит,
    /// вместе с ошибками вроде 404 и 503 (отзыв на 0.8.1, 25.09).
    /// </summary>
    private void Say(string text, bool failed = false)
    {
        UpdateValue.Text = text;

        if (failed)
            UpdateValue.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
        else
            UpdateValue.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

        BringIntoView();
    }

    /// <summary>
    /// Вход в туннель для закачки — если туннель поднят и ему есть куда вести.
    /// </summary>
    /// <remarks>
    /// Вход проверки движка (health-in) ведёт в селектор выхода первым
    /// правилом. В «Десинке» движок туннеля поднят только ради DNS, и такой
    /// вход вёл бы напрямую — поэтому смотрим, нужен ли туннель настройкам.
    /// Пароль входа — из конфига работающего движка; нет его — без туннеля.
    /// </remarks>
    private static System.Net.IWebProxy? TunnelForDownload()
    {
        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);

            if (!settings.NeedsProxy || !settings.HasTunnelExit || !EngineControl.IsRunning)
                return null;

            return Proxy.EngineKeys.Current()?.Proxy(Proxy.EnginePorts.CurrentHealthPort());
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Закачка идёт — на всю программу, а не на карточку.</summary>
    private static bool _installing;
    private UpdateProgressWindow? _progressWindow;

    /// <summary>Отменяет закачку перед закрытием главного окна.</summary>
    internal void ReleaseForClose()
    {
        try { _progressWindow?.Close(); } catch (Exception) { }
        _progressWindow = null;
    }

    /// <summary>
    /// Скачивает обновление и передаёт подмену внешнему сценарию.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Движки останавливаются до подмены, а не после. С 0.5.0 супервизор — это та же
    /// программа с ключом, и пока он работает, Windows держит её файл: подмена
    /// сорвалась бы на самом главном файле, а сценарий сообщил бы об этом уже
    /// после того, как окно закрылось.
    /// Но после закачки, а не до неё (04.10): закачка идёт с обходом,
    /// а без обхода человек остаётся на секунды подмены.
    /// </para>
    /// <para>
    /// Подменяет внешний сценарий, потому что заменить нужно и себя. Кто-то
    /// обязан пережить наше завершение, и это не костыль, а единственный
    /// вариант.
    /// </para>
    /// </remarks>
    private async Task InstallAsync(bool askFirst)
    {
        // Второе «Обновить» запускало вторую закачку, и проценты двух писали в одну строку.
        if (_release is null || _installing)
            return;

        _installing = true;

        try
        {
            await InstallCoreAsync(askFirst);
        }
        finally
        {
            _installing = false;
        }
    }

    private async Task InstallCoreAsync(bool askFirst)
    {
        if (_release is null)
            return;


        if (askFirst)
        {
            var answer = ConfirmDialog.Show(
                $"Обновить до {_release.Version}?\n\n"
                + "Сперва скачается архив — десинк в это время работает. Потом движки "
                + "остановятся, программа закроется, "
                + "файлы заменятся и она откроется снова.\n\n"
                + "Настройки, свои маршруты и подставленные адреса сохранятся.",
                "Zephyron",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No);

            if (answer != MessageBoxResult.Yes)
                return;
        }

        InstallButton.IsEnabled = false;

        bool wasRunning = false;
        UpdateProgressWindow? window = null;
        MainWindow? scrimmed = null;

        try
        {
            // Качаем при работающих движках, гасим — только перед подменой.
            // До 04.10 движки гасились первыми, и архив в 110 МБ шёл голой
            // сетью без десинка и туннеля: у Максима (Telegram) за 5–10 минут —
            // 2 %, и всё это время обхода не было. Теперь без обхода человек
            // остаётся на секунды подмены, а не на время закачки.
            string via = string.Empty;

            bool staging = true;

            // Закачка — в окне со счётом МБ, скоростью и шагами (прототип #w-updating).
            var owner = Window.GetWindow(this) as MainWindow;
            if (UpdateInstaller.BackUpSettings(UpdateCheck.Current) is { } copy)
                Journal.Write("обновление", "копия настроек перед обновлением: " + copy);

            var shown = window = _progressWindow = new UpdateProgressWindow(_release.Version, _release.ArchiveSize) { Owner = owner };
            owner?.SetScrim(true);
            scrimmed = owner;
            shown.Show();

            var progress = new Progress<double>(fraction =>
            {
                // Отчёт приходит в поток окна с опозданием — после конца закачки он затёр бы «Останавливаю…».
                if (!staging)
                    return;

                shown.Report(fraction);
                InstallButton.Content = $"{fraction * 100:0} %";
            });

            var note = new Progress<string>(_ => via = " через туннель");

            // Сверка SHA-256 и распаковка 100+ МБ синхронны: в потоке окна они вешали его на секунды.
            var tunnel = TunnelForDownload();
            var release = _release;
            var plan = await Task.Run(() => UpdateInstaller.StageAsync(release, progress, shown.Token, tunnel, note));

            staging = false;
            shown.Report(1);
            shown.SetStep(2);

            // Без движков у человека может не быть DNS: новая версия поднимает их сама.
            if (SupervisorState.Load(SupervisorState.DefaultPath)?.IsSupervisorAlive() == true)
            {
                wasRunning = true;
                File.WriteAllText(App.RestartEnginesMark, string.Empty);
            }

            Say("Останавливаю движки…");
            await EngineControl.StopAsync("обновление программы", CancellationToken.None);

            var installedAt = Path.GetFullPath(".");
            var script = UpdateInstaller.WriteApplyScript(plan, installedAt);

            // Что дописано руками в наши списки, переносится в новые — сказать
            // об этом сейчас: после подмены окна, которое могло бы сказать, нет.
            var carried = plan.CarriedLists.Count == 0
                ? string.Empty
                : " Ваши дописки в списки перенесены: "
                    + string.Join(", ", plan.CarriedLists.Select(c => $"{c.Key} — {c.Value}")) + ".";

            Say($"Скачано {plan.Files} файлов.{carried} Закрываюсь для подмены…");

            // Окно сейчас закроется, и строка выше проживёт секунду — в журнале она останется.
            if (carried.Length > 0)
                Journal.Write("обновление", $"{_release.Version}:{carried}");

            // Окно подмены — копией самой программы (UpdateApplier, 12.10);
            // не вышло (рабочая сборка, нет места) — прежний сценарий cmd.
            if (!StartApplier(plan, installedAt, via))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = script,
                    // Пути — аргументами, а не текстом сценария: он в ASCII,
                    // и кириллица в пути становилась вопросами (12.10).
                    Arguments = UpdateInstaller.ApplyArguments(Environment.ProcessId, plan, installedAt),
                    UseShellExecute = true,
                })?.Dispose();
            }

            shown.SetStep(3);
            App.Exiting = true;
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            window?.Close();
            window = null;

            if (ex is OperationCanceledException)
                Say("Обновление отменено.");
            else
                Say("Обновить не получилось: " + ex.GetBaseException().Message, failed: true);

            InstallButton.Content = "Установить";

            InstallButton.IsEnabled = true;

            // Подмена не началась, программа остаётся — метка не нужна, а обход надо вернуть.
            if (wasRunning)
            {
                try
                {
                    File.Delete(App.RestartEnginesMark);
                    await EngineControl.StartAsync("обновление не удалось", CancellationToken.None);
                }
                catch (Exception)
                {
                    // Не вышло вернуть — человек увидит это по статусу движков.
                }
            }
        }
        finally
        {
            if (ReferenceEquals(_progressWindow, window))
                _progressWindow = null;
            scrimmed?.SetScrim(false);
        }
    }

    /// <summary>
    /// Запускает окно подмены — копию программы с ключом подмены.
    /// </summary>
    /// <returns><c>false</c> — копией не обойтись, нужен сценарий cmd.</returns>
    /// <remarks>
    /// Без оболочки: копия наследует права администратора этого окна — ей
    /// гасить драйвер и писать в Program Files. Пути — списком аргументов,
    /// кириллица доходит как есть.
    /// </remarks>
    private bool StartApplier(UpdatePlan plan, string installedAt, string via)
    {
        try
        {
            var copy = UpdateInstaller.PrepareApplier(Environment.ProcessPath, installedAt);

            if (copy is null || _release is null)
                return false;

            string? notes = null;

            if (!string.IsNullOrWhiteSpace(_release.Notes))
            {
                notes = Path.Combine(installedAt, UpdateInstaller.StagingDirectory, "notes.md");
                File.WriteAllText(notes, _release.Notes);
            }

            var size = _release.ArchiveSize > 0 ? $"{_release.ArchiveSize / 1048576.0:0} МБ" : "Файл архива";
            var downloaded = size + (via.Length > 0 ? via : " напрямую");

            var start = new ProcessStartInfo(copy)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(copy)!,
            };

            foreach (var argument in UpdateInstaller.ApplierArguments(
                Environment.ProcessId, plan, installedAt, UpdateCheck.Current, _release.Version, downloaded, notes))
            {
                start.ArgumentList.Add(argument);
            }

            using var started = Process.Start(start);
            return started is not null;
        }
        catch (Exception ex)
        {
            Journal.Write("обновление", "окно подмены не запустилось, иду сценарием: " + ex.GetBaseException().Message);
            return false;
        }
    }
}
