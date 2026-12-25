using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Zephyron.Core;
using Zephyron.Core.Rules;
using Zephyron.Core.Updates;
using Zephyron.Supervisor;

namespace Zephyron.Gui.Views;

/// <summary>
/// «Настройки»: режим окна, обновления, общие действия, каталоги и сведения о программе.
/// </summary>
/// <remarks>
/// Класс и тег раздела («more») остались от «Ещё». Ответы действий — коротким сообщением
/// внизу окна (<see cref="MainWindow.Notify"/>), а не строкой на странице.
/// </remarks>
public partial class MoreView : UserControl
{
    private readonly List<(HeaderedContentControl Section, List<HeaderedContentControl> Rows)> _index = [];

    public MoreView()
    {
        InitializeComponent();

        ShowAbout();

        Loaded += (_, _) =>
        {
            App.AdvancedChanged += OnAdvancedChanged;
            Reload();
        };

        // Событие статическое: ушедший раздел отписывается, иначе окно держало бы его вечно.
        Unloaded += (_, _) => App.AdvancedChanged -= OnAdvancedChanged;
    }

    private void Say(string text)
    {
        if (text.Length > 0)
            (Window.GetWindow(this) as MainWindow)?.Notify(text);
    }

    private static bool Confirm(Window? owner, string title, string note, string yes) =>
        ConfirmDialog.Ask(owner, title, note, yes, "Отмена", danger: true, defaultNo: true);

    private bool Confirm(string title, string note, string yes) => Confirm(Window.GetWindow(this), title, note, yes);

    // ---------- режим окна ----------

    private void OnUiMode(object sender, RoutedEventArgs e) => App.SetAdvanced(ReferenceEquals(sender, UiAdvanced));

    // Событие приходит из потока того окна, что переключило режим; вью другого окна (или уже закрытого) зовём через её поток.
    private void OnAdvancedChanged(bool advanced)
    {
        if (Dispatcher.CheckAccess())
            ShowMode(advanced);
        else
            Dispatcher.BeginInvoke(() => ShowMode(advanced));
    }

    private void ShowMode(bool advanced)
    {
        UiSimple.IsChecked = !advanced;
        UiAdvanced.IsChecked = advanced;

        UiNote.Text = advanced
            ? "Видны все настройки, служебные папки и подробности для опытных."
            : "Видно только то, что нужно каждый день. Тонкие настройки — в продвинутом режиме.";
    }

    // ---------- поиск ----------

    private void BuildIndex()
    {
        _index.Clear();

        foreach (var section in Sections.Children.OfType<HeaderedContentControl>())
            _index.Add((section, Rows(section).ToList()));
    }

    private static IEnumerable<HeaderedContentControl> Rows(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            if (child is HeaderedContentControl { Header: string } row)
                yield return row;

            foreach (var inner in Rows(child))
                yield return inner;
        }
    }

    private void OnSearch(object sender, TextChangedEventArgs e)
    {
        if (_index.Count == 0)
            BuildIndex();

        var query = Search.Text.Trim();

        foreach (var (section, rows) in _index)
        {
            bool titleHit = query.Length > 0 && Has(section.Header as string, query);
            int shown = 0;

            foreach (var row in rows)
            {
                bool show = query.Length == 0 || titleHit || Has(row.Header as string, query);

                row.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

                if (!show)
                    continue;

                shown++;

                // Найденное внутри свёрнутого раздела раскрываем, иначе поиск «не находит».
                if (query.Length > 0)
                {
                    for (var up = LogicalTreeHelper.GetParent(row); up is not null; up = LogicalTreeHelper.GetParent(up))
                    {
                        if (up is Expander expander)
                            expander.IsExpanded = true;
                    }
                }
            }

            section.Visibility = query.Length == 0 || shown > 0 || titleHit ? Visibility.Visible : Visibility.Collapsed;
        }

        static bool Has(string? text, string query) =>
            text?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true;
    }

    // ---------- первое знакомство ----------

    /// <summary>
    /// Открывает мастер первого запуска заново.
    /// </summary>
    /// <remarks>
    /// Только просит окно показать мастер — ничего из настроенного не трогает и отметку «пройден»
    /// не снимает: иначе мастер встречал бы при каждом следующем запуске (07.10).
    /// </remarks>
    private void OnRestartOnboarding(object sender, RoutedEventArgs e)
    {
        try
        {
            (Window.GetWindow(this) as MainWindow)?.RestartOnboarding();
        }
        catch (Exception ex)
        {
            Say("Мастер открыть не удалось: " + ex.GetBaseException().Message);
        }
    }

    private void Reload()
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        ShowMode(settings.AdvancedUi);
        ShowUpdates(settings);
        ShowRoutes();
        ShowAutostart();
        StartDefenderCheck();
        ShowVersion();
    }

    // ---------- антивирус ----------

    /// <summary>Спрашивает Defender в стороне: <c>Get-MpPreference</c> поднимает PowerShell и отвечает секунду-полторы.</summary>
    private void StartDefenderCheck()
    {
        DefenderButton.Content = "Проверяю…";
        DefenderButton.IsEnabled = false;

        var path = Path.GetFullPath(".");
        var dispatcher = Dispatcher;

        // Слабо: ушли из раздела раньше ответа PowerShell — вопрос не держит раздел в памяти.
        var weak = new WeakReference<MoreView>(this);

        _ = Task.Run(() =>
        {
            bool excluded = IsExcluded(path);

            dispatcher.Invoke(() =>
            {
                if (weak.TryGetTarget(out var view))
                    view.ShowDefender(excluded);
            });
        });
    }

    private void ShowDefender(bool excluded)
    {
        DefenderButton.Content = excluded ? "Исключена" : "Исключить";
        DefenderButton.IsEnabled = !excluded;
    }

    private void OnExclude(object sender, RoutedEventArgs e)
    {
        var path = Path.GetFullPath(".");

        DefenderButton.IsEnabled = false;
        DefenderButton.Content = "Прошу Defender…";

        _ = Task.Run(() =>
        {
            int code = Run(
                "powershell",
                $"-NoProfile -Command \"Add-MpPreference -ExclusionPath '{path.Replace("'", "''")}'\"");

            // Проверяем делом, а не кодом возврата: при включённой защите
            // от изменений команда проходит и не делает ничего.
            bool excluded = IsExcluded(path);

            Dispatcher.Invoke(() =>
            {
                ShowDefender(excluded);

                Say(excluded
                    ? "Папка программы добавлена в исключения Защитника"
                    : code == 0
                        ? "Команда прошла, а исключение не появилось — включена защита от изменений. "
                          + "Добавьте вручную: Безопасность Windows → Защита от вирусов → Исключения."
                        : $"Не получилось, код {code}.");
            });
        });
    }

    private static bool IsExcluded(string path)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "powershell",
                Arguments = "-NoProfile -Command \"(Get-MpPreference).ExclusionPath -join [char]10\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            });

            if (process is null)
                return false;

            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(10_000);

            return output.Split('\n').Any(line => string.Equals(
                line.Trim().TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception)
        {
            // Defender может быть выключен, подменён другим антивирусом или
            // не отвечать вовсе. Ни один из случаев не повод не открыть раздел.
            return false;
        }
    }

    // ---------- автозапуск ----------

    private async void ShowAutostart()
    {
        AutostartCheck.IsEnabled = false;
        try
        {
            var state = await Task.Run(() => Autostart.Check());
            AutostartCheck.IsEnabled = true;
            AutostartCheck.IsChecked = state.Enabled;
            if (!string.IsNullOrEmpty(state.Message)) Say(state.Message);
        }
        catch (Exception ex)
        {
            AutostartCheck.IsEnabled = false;
            Say("Планировщик не ответил: " + ex.GetBaseException().Message);
        }
    }

    /// <summary>Задача поднимает эту же программу в трей (тот же код, что у мастера первого запуска).</summary>
    private async void OnAutostart(object sender, RoutedEventArgs e)
    {
        bool want = AutostartCheck.IsChecked == true;

        // schtasks — внешний процесс: на потоке окна он вешал бы интерфейс.
        AutostartCheck.IsEnabled = false;

        try
        {
            var (ok, output) = await Task.Run(() => want ? Autostart.TurnOn() : Autostart.TurnOff());

            if (!ok)
                Say((want ? "Автозапуск не создался: " : "Автозапуск не убрался: ") + output);

            var state = await Task.Run(() => Autostart.Check());
            AutostartCheck.IsEnabled = true;
            AutostartCheck.IsChecked = state.Enabled;
            if (!string.IsNullOrEmpty(state.Message)) Say(state.Message);
        }
        catch (Exception ex)
        {
            Say("Планировщик отклонил запрос: " + ex.GetBaseException().Message);
            AutostartCheck.IsChecked = !want;
        }
        finally
        {
            AutostartCheck.IsEnabled = true;
        }
    }

    // ---------- маршруты, копия настроек ----------

    private void ShowRoutes()
    {
        try
        {
            var count = UserRulesFile.Load(UserRulesFile.DefaultPath).Entries.Count;

            ForgetRoutesButton.IsEnabled = count > 0;
            ForgetRoutesButton.ToolTip = count == 0 ? "Своих маршрутов нет" : $"Своих маршрутов: {count}";
        }
        catch (Exception)
        {
            // Файл не читается — забывать нечего: кнопка остаётся недоступной.
            ForgetRoutesButton.IsEnabled = false;
        }
    }

    /// <summary>
    /// Работает ли супервизор прямо сейчас.
    /// </summary>
    /// <remarks>
    /// Стереть рабочие файлы под живым супервизором значит потерять след
    /// запущенных процессов: остановить их станет нечем, а следующий запуск
    /// упрётся в занятый драйвер и осиротевший TUN.
    /// </remarks>
    private static bool EnginesRunning()
    {
        var state = SupervisorState.Load(SupervisorState.DefaultPath);

        return state is not null && state.IsSupervisorAlive();
    }

    /// <summary>Копия настроек под паролем: ключи подписок внутри, поэтому открытой не бывает.</summary>
    private async void OnBackupSave(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            // Иначе диалог меняет рабочую папку, и config/, runtime/, engines/ ищутся не там.
            RestoreDirectory = true,
            Title = "Куда сохранить копию настроек",
            FileName = "zephyron-backup" + SettingsBackup.Extension,
            Filter = "Копия настроек Zephyron (*.zybackup)|*.zybackup",
        };

        if (dialog.ShowDialog() != true)
            return;

        var cloud = CloudFolder.Of(Path.GetDirectoryName(Path.GetFullPath(dialog.FileName)) ?? dialog.FileName);

        if (cloud is not null && !ConfirmDialog.Ask(Window.GetWindow(this), "Папка синхронизации",
                $"Папка принадлежит {cloud}: файл уйдёт в облако. В копии ключи подписок и серверов; она зашифрована паролем, но потеряете пароль — не откроете, а слабый пароль можно подобрать. Сохранить сюда?",
                "Сохранить", "Отмена", defaultNo: true))
        {
            return;
        }

        var password = PasswordDialog.Ask(Window.GetWindow(this), "Копия настроек",
            $"В копию войдут подписки, маршруты, тема и настройки. Файл закрыт паролем — без него копию не открыть. Не короче {SettingsBackup.MinPassword} знаков.",
            confirm: true, SettingsBackup.MinPassword);

        if (password is null)
            return;

        BackupSave.IsEnabled = BackupLoad.IsEnabled = false;
        Say("Шифрую копию…");

        try
        {
            await Task.Run(() => SettingsBackup.Export(dialog.FileName, password));
            Say($"Копия сохранена: {Path.GetFileName(dialog.FileName)}");
        }
        catch (Exception ex)
        {
            Say("Сохранить копию не удалось: " + ex.GetBaseException().Message);
        }
        finally
        {
            BackupSave.IsEnabled = BackupLoad.IsEnabled = true;
        }
    }

    private async void OnBackupLoad(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            // Иначе диалог меняет рабочую папку, и config/, runtime/, engines/ ищутся не там.
            RestoreDirectory = true,
            Title = "Откуда восстановить настройки",
            Filter = "Копия настроек Zephyron (*.zybackup)|*.zybackup|Все файлы|*.*",
        };

        if (dialog.ShowDialog() != true)
            return;

        var running = EnginesRunning();

        if (!ConfirmDialog.Ask(Window.GetWindow(this), "Восстановить настройки?",
                "Текущие настройки, маршруты, подписки и свои списки будут заменены содержимым копии. Прежние файлы сохранятся в runtime/backups. Пины особых маршрутов из копии встанут в hosts."
                + (running ? " Движки перезапустятся с настройками из копии, окно программы откроется заново."
                    : " Окно программы откроется заново."),
                "Восстановить", "Отмена", danger: true, defaultNo: true))
        {
            return;
        }

        var password = PasswordDialog.Ask(Window.GetWindow(this), "Пароль копии", "Тот, что вводили при сохранении.",
            confirm: false, SettingsBackup.MinPassword);

        if (password is null)
            return;

        BackupSave.IsEnabled = BackupLoad.IsEnabled = false;
        Say("Открываю копию…");
        bool stopped = false;

        try
        {
            // Сначала пароль и целость: неверный пароль не должен гасить движки.
            var opened = await Task.Run(() => SettingsBackup.Read(dialog.FileName, password));

            if (running)
            {
                await EngineControl.StopAsync("восстановление копии настроек", CancellationToken.None);
                stopped = true;
            }

            var restored = await Task.Run(() => SettingsBackup.Apply(opened));

            // Пины особых маршрутов — в hosts, как при загрузке набора маршрутов.
            int pinned = 0;
            string? pinProblem = null;

            try
            {
                foreach (var group in RulesShare.Pins(UserRulesFile.Load().Entries).GroupBy(p => p.Desync))
                {
                    var result = Zephyron.Proxy.HostsEditor.Pin(
                        group.ToDictionary(p => p.Name, p => p.Address, StringComparer.OrdinalIgnoreCase),
                        note: group.Key ? $"копия настроек {Zephyron.Proxy.HostsEditor.DesyncMark}" : "копия настроек");
                    pinned += result.Reverted is null ? group.Count() : 0;
                }

                if (pinned > 0)
                    _ = Zephyron.Proxy.HostsEditor.FlushDnsAsync();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                pinProblem = ex.GetBaseException().Message;
            }

            Journal.Write("настройки", $"восстановлено из копии: {restored.Files.Count} файлов, прежние — в {restored.BackupDir}"
                + (pinProblem is null ? string.Empty : "; пины в hosts не встали: " + pinProblem));

            // Движки — уже по восстановленным настройкам; окно читает их заново
            // только при запуске, поэтому программа перезапускается сама.
            if (running)
            {
                var started = await EngineControl.StartAsync("восстановление копии настроек", CancellationToken.None);

                if (!started.Ok)
                {
                    Say("Копия восстановлена, но движки не запустились: " + started.Message);
                    return;
                }
            }

            App.Relaunch();
        }
        catch (SettingsBackup.BadBackupException ex)
        {
            Say(ex.Message);
        }
        catch (Exception ex)
        {
            var text = "Восстановить не удалось: " + ex.GetBaseException().Message
                + (stopped ? " Часть файлов могла замениться, прежние — в runtime/backups. Движки запускаю снова." : string.Empty);

            // Остановили ради записи — не оставляем человека без обхода.
            if (stopped)
            {
                try
                {
                    var started = await EngineControl.StartAsync("восстановление копии не удалось", CancellationToken.None);

                    if (!started.Ok)
                        text += " Запустить не удалось: " + started.Message;
                }
                catch (Exception restartEx)
                {
                    text += " Запустить не удалось: " + restartEx.GetBaseException().Message;
                }
            }

            Say(text);
        }
        finally
        {
            BackupSave.IsEnabled = BackupLoad.IsEnabled = true;
        }
    }

    /// <summary>
    /// Отодвигает файл в сторону вместо удаления.
    /// </summary>
    /// <remarks>
    /// Настройки и маршруты набираются руками и месяцами, а кнопка стоит
    /// в разделе, куда заходят посмотреть версию. Копия не стоит ничего
    /// и однажды окупается целиком.
    /// </remarks>
    private static void SetAside(string path)
    {
        if (!File.Exists(path))
            return;

        var backup = path + ".bak";

        // Затираем предыдущую копию: две правки подряд означают, что
        // разбираются прямо сейчас, и интересна последняя.
        if (File.Exists(backup))
            File.Delete(backup);

        File.Move(path, backup);
    }

    // ---------- обновления, журнал ----------

    private void ShowUpdates(AppSettings settings)
    {
        UpdatesCheck.IsChecked = settings.CheckForUpdates;
        AutoUpdateCheck.IsChecked = settings.AutoInstallUpdates;
        BetaCheck.IsChecked = settings.PreReleases;
        LogsCheck.IsChecked = settings.LogsEnabled;
    }

    private void Change(Func<AppSettings, AppSettings> change, string saved)
    {
        try
        {
            var next = change(AppSettings.Load(AppSettings.DefaultPath));

            next.Save(AppSettings.DefaultPath);
            ShowUpdates(next);
            Say(saved);
        }
        catch (Exception ex)
        {
            Say("Не записалось: " + ex.GetBaseException().Message);
            ShowUpdates(AppSettings.Load(AppSettings.DefaultPath));
        }
    }

    private void OnUpdatesCheck(object sender, RoutedEventArgs e)
    {
        bool on = UpdatesCheck.IsChecked == true;

        // Движкам безразлично: читается окном при его запуске.
        Change(s => s with { CheckForUpdates = on },
            on ? "Обновления будут проверяться при запуске" : "При запуске обновления не проверяются");
    }

    private void OnBetaCheck(object sender, RoutedEventArgs e)
    {
        bool on = BetaCheck.IsChecked == true;

        Change(s => s with { PreReleases = on },
            on ? "Будут предлагаться и бета-версии" : "Только стабильные версии. Вернуться с беты — «Вернуть прошлую версию»");
    }

    /// <summary>Окно версий: там прошлую можно выбрать и вернуть (UpdateWindow).</summary>
    private async void OnRollback(object sender, RoutedEventArgs e)
    {
        var button = sender as UIElement;

        if (button is not null)
            button.IsEnabled = false;

        try
        {
            var current = (await UpdateCheck.ReleasesAsync(CancellationToken.None))
                .FirstOrDefault(r => string.Equals(r.Version, UpdateCheck.Current, StringComparison.OrdinalIgnoreCase));

            var latest = await UpdateCheck.LatestAsync(CancellationToken.None, AppSettings.Load(AppSettings.DefaultPath).PreReleases);

            if ((latest ?? current) is { } shown)
                (Window.GetWindow(this) as MainWindow)?.ShowUpdateWindow(shown);
            else
                Say("Список версий получить не удалось: GitHub не ответил");
        }
        catch (Exception ex)
        {
            Say("Список версий получить не удалось: " + ex.GetBaseException().Message);
        }
        finally
        {
            if (button is not null)
                button.IsEnabled = true;
        }
    }

    private void OnAutoUpdateCheck(object sender, RoutedEventArgs e)
    {
        bool on = AutoUpdateCheck.IsChecked == true;

        Change(s => s with { AutoInstallUpdates = on },
            on ? "Найденное при запуске обновление поставится само" : "Обновление будет предлагаться окном");
    }

    /// <summary>«Записывать журнал»: движки читают настройку при запуске — отсюда и предложение перезапустить.</summary>
    private void OnLogsCheck(object sender, RoutedEventArgs e)
    {
        bool on = LogsCheck.IsChecked == true;

        Change(s => s with { LogsEnabled = on }, string.Empty);
        this.Offer(on ? "Запись журнала включена" : "Запись журнала выключена");
    }

    // ---------- сброс и уборка ----------

    private void OnResetSettings(object sender, RoutedEventArgs e)
    {
        if (EnginesRunning())
        {
            Say("Сначала выключите обход: под ним лежит состояние, и без него его будет нечем остановить.");

            return;
        }

        if (!Confirm("Вернуть заводские настройки?",
            "Режим, пресет, выбранный сервер и свои маршруты будут забыты, рабочие файлы удалены. "
            + "Ссылка подписки останется: её выдаёт поставщик, и восстановить её программа не может. "
            + "Прежние настройки и маршруты лягут рядом с расширением .bak.",
            "Сбросить"))
        {
            return;
        }

        try
        {
            var old = AppSettings.Load(AppSettings.DefaultPath);

            // Не прочитались — Fresh вместо них стёр бы ссылку подписки.
            if (old.LoadFailed)
            {
                Say("Настройки не читаются (файл занят?) — сброс отменён.");

                return;
            }

            var subscription = old.SubscriptionUrl;
            bool keys = SubscriptionBook.Load().PoolKeys.Count > 0;

            // Fresh включает WARP, а он ставит подписки на паузу: с ссылкой или ключами выход — они.
            var fresh = AppSettings.Fresh with
            {
                SubscriptionUrl = subscription,
                KeysEnabled = keys,
                WarpEnabled = string.IsNullOrWhiteSpace(subscription) && !keys,
            };

            // Runtime первым: он единственный, что не откатить, и если занят —
            // настройки с маршрутами ещё на месте. backups — копии до восстановления, их не трогаем.
            if (Directory.Exists("runtime"))
            {
                foreach (var entry in new DirectoryInfo("runtime").EnumerateFileSystemInfos())
                {
                    if (entry.Name.Equals("backups", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (entry is DirectoryInfo folder)
                        folder.Delete(recursive: true);
                    else
                        entry.Delete();
                }
            }

            try
            {
                SetAside(AppSettings.DefaultPath);
                SetAside(UserRulesFile.DefaultPath);

                fresh.Save(AppSettings.DefaultPath);
            }
            catch
            {
                // Отложенное возвращаем, чтобы не остаться без файлов.
                foreach (var path in new[] { AppSettings.DefaultPath, UserRulesFile.DefaultPath })
                {
                    try
                    {
                        if (!File.Exists(path) && File.Exists(path + ".bak"))
                            File.Move(path + ".bak", path);
                    }
                    catch (Exception)
                    {
                    }
                }

                throw;
            }

            // Как при запуске: тема, масштаб и шрифт — заводские, движение пересчитано, мастер — заново.
            Themes.Apply(fresh.Theme, fresh);
            Motion.Refresh();
            App.SetAdvanced(fresh.AdvancedUi);

            Reload();
            Say("Настройки сброшены, подписка осталась. Прежние сохранены рядом с расширением .bak.");
            (Window.GetWindow(this) as MainWindow)?.RestartOnboarding();
        }
        catch (Exception ex)
        {
            Say("Не получилось: " + ex.GetBaseException().Message);
        }
    }

    private void OnForgetRoutes(object sender, RoutedEventArgs e)
    {
        if (!Confirm("Забыть свои маршруты?",
            "Выборы «напрямую», «десинк» и «через VPN», сделанные руками, будут сняты — решать станут общие правила. "
            + "Прежний файл ляжет рядом с расширением .bak.",
            "Забыть"))
        {
            return;
        }

        try
        {
            SetAside(UserRulesFile.DefaultPath);

            ShowRoutes();
            Say("Свои маршруты забыты. Прежний файл лежит рядом с расширением .bak.");

            // В отличие от сброса настроек, здесь движки могли остаться
            // работать — и работают они по прежним маршрутам, пока их
            // не перезапустить.
            this.Offer("выбор по сайтам");
        }
        catch (Exception ex)
        {
            Say("Не получилось: " + ex.GetBaseException().Message);
        }
    }

    /// <summary>
    /// Убирает журналы и конфиги прошлых запусков.
    /// </summary>
    /// <remarks>
    /// Повторяет отбор консольной команды clean: удаляются только json и log,
    /// действующий конфиг остаётся. Без него не запуститься, а собрать заново
    /// можно лишь с подпиской под рукой.
    /// </remarks>
    private void OnClean(object sender, RoutedEventArgs e)
    {
        if (EnginesRunning())
        {
            Say("Обход работает и держит эти файлы. Сначала выключите его.");
            return;
        }

        if (!Confirm("Удалить рабочие файлы?",
            "Журналы и конфиги от прошлых запусков. В собранных конфигах лежат пароли серверов открытым текстом — "
            + "держать прошлогодние незачем. Действующий конфиг остаётся.",
            "Удалить"))
        {
            return;
        }

        try
        {
            const string runtime = "runtime";

            if (!Directory.Exists(runtime))
            {
                Say("Убирать нечего: рабочих файлов пока нет.");
                return;
            }

            var keep = Path.GetFullPath(Path.Combine(runtime, "singbox.json"));

            var removed = 0;
            var busy = 0;
            long freed = 0;

            foreach (var file in Directory.EnumerateFiles(runtime, "*", SearchOption.AllDirectories))
            {
                if (string.Equals(Path.GetFullPath(file), keep, StringComparison.OrdinalIgnoreCase))
                    continue;

                var extension = Path.GetExtension(file);

                bool removable = extension is ".json" or ".log"
                    || Path.GetFileName(file).Contains(".log.", StringComparison.OrdinalIgnoreCase);

                if (!removable)
                    continue;

                try
                {
                    long size = new FileInfo(file).Length;
                    File.Delete(file);

                    removed++;
                    freed += size;
                }
                catch (Exception)
                {
                    // Один занятый файл не повод бросать уборку на половине.
                    busy++;
                }
            }

            Say($"Удалено файлов: {removed}, освобождено {freed / 1024.0:0.#} КБ"
                + (busy > 0 ? $", не удалось убрать: {busy} (заняты)." : "."));
        }
        catch (Exception ex)
        {
            Say("Не получилось: " + ex.GetBaseException().Message);
        }
    }

    private void OnResetNetwork(object sender, RoutedEventArgs e)
    {
        if (!Confirm("Сбросить сетевые настройки Windows?",
            "Поможет, если интернет пропал после другого VPN или экспериментов с DNS. "
            + "Потребуется перезагрузка компьютера: без неё сеть останется в переходном состоянии.",
            "Сбросить"))
        {
            return;
        }

        ResetNetworkButton.IsEnabled = false;
        Say("Сбрасываю сетевые настройки…");

        _ = Task.Run(() =>
        {
            string? failed = null;

            foreach (var arguments in new[] { "int ip reset", "winsock reset" })
            {
                int code = Run("netsh", arguments);

                if (code != 0)
                {
                    failed = code == TimedOut
                        ? "netsh не ответил за 30 с"
                        : $"netsh {arguments} завершился с кодом {code}. "
                          + "Обычно это значит, что не хватило прав администратора.";

                    break;
                }
            }

            Dispatcher.Invoke(() =>
            {
                ResetNetworkButton.IsEnabled = true;

                Say(failed ?? "Сетевые настройки сброшены — перезагрузите компьютер");
            });
        });
    }

    private const int TimedOut = -2;

    private static int Run(string file, string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = file,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
            });

            if (process is null)
                return -1;

            return process.WaitForExit(30_000) ? process.ExitCode : TimedOut;
        }
        catch (Exception)
        {
            return -1;
        }
    }

    // ---------- о программе ----------

    private void ShowAbout()
    {
        RepositoryLink.Tag = About.Repository;
        DiscussionsLink.Tag = About.Discussions;
        TelegramLink.Tag = About.Telegram;

        // Список приходит из About в библиотеке: его сверяет с THIRD-PARTY.md тест.
        Components.ItemsSource = About.Components;

        ShowVersion();
    }

    private void ShowVersion()
    {
        VersionName.Text = $"Zephyron {UpdateCheck.Current}";

        if (UpdateNotice.Available is { } release && UpdateCheck.IsNewer(release.Version, UpdateCheck.Current))
        {
            VersionState.Text = $"Есть новая версия {release.Version}";
            VersionButton.Content = "Обновить";
        }
        else
        {
            VersionState.Text = "Последняя версия";
            VersionButton.Content = "Что нового";
        }
    }

    private void OnVersionAction(object sender, RoutedEventArgs e)
    {
        if (UpdateNotice.Available is { } release && UpdateCheck.IsNewer(release.Version, UpdateCheck.Current))
            (Window.GetWindow(this) as MainWindow)?.ShowUpdateWindow(release);
        else
            Links.Open(UpdateNotice.Available is { } known ? UpdateNotice.PageOf(known) : About.Repository + "/releases");
    }

    /// <summary>Спрашивает GitHub (даже когда проверка при запуске выключена: человек спросил сам) и запоминает ответ.</summary>
    private async void OnCheckUpdates(object sender, RoutedEventArgs e)
    {
        CheckButton.IsEnabled = false;
        CheckButton.Content = "Проверяю…";

        try
        {
            var release = await UpdateCheck.LatestAsync(CancellationToken.None, AppSettings.Load(AppSettings.DefaultPath).PreReleases);

            UpdateNotice.Remember(release);
            ShowVersion();

            Say(release is null
                ? "Узнать не удалось: GitHub не ответил"
                : UpdateCheck.IsNewer(release.Version, UpdateCheck.Current)
                    ? $"Есть новая версия {release.Version}"
                    : "У вас последняя версия");
        }
        catch (Exception ex)
        {
            Say("Узнать не удалось: " + ex.GetBaseException().Message);
        }
        finally
        {
            CheckButton.Content = "Проверить";
            CheckButton.IsEnabled = true;
        }
    }

    private void OnDonate(object sender, RoutedEventArgs e) => DonateMenu.Show(sender);

    private void OnBug(object sender, RoutedEventArgs e) => BugWindow.Show(Window.GetWindow(this));

    private void OnOpenDoctor(object sender, RoutedEventArgs e) =>
        (Window.GetWindow(this) as MainWindow)?.GoTo("doctor");

    private void OnLink(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string url })
            return;

        Links.Open(url);
    }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string folder })
            return;

        var target = Path.GetFullPath(folder);

        if (!Directory.Exists(target))
        {
            Say("Папки пока нет — она появится вместе с первым файлом.");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Say("Открыть не удалось: " + ex.GetBaseException().Message);
        }
    }
}
