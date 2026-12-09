using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Zephyron.Core;
using Zephyron.Proxy;
using Zephyron.Supervisor;

namespace Zephyron.Gui.Views;

/// <summary>
/// Вкладка «TG Proxy»: прокси для Telegram Desktop (<see cref="TgWsProxy"/>).
/// </summary>
/// <remarks>
/// Выключатель пишет настройку и предлагает перезапуск движков: прокси — служба
/// надзора, и поднимается вместе с ними. Секрет заводится при первом включении
/// и дальше не меняется — иначе Telegram пришлось бы подключать заново.
/// </remarks>
public partial class TgProxyView : UserControl
{
    private readonly ToggleButton Enabled;
    private readonly ContentControl StatePill;

    public TgProxyView()
    {
        InitializeComponent();

        // Правый край шапки: плашка и переключатель. Из кода — свойство-элемент Slots.Right в XAML не собирается.
        Enabled = new ToggleButton { Style = (Style)FindResource("Switch") };
        Enabled.Click += OnEnabled;
        System.Windows.Automation.AutomationProperties.SetName(Enabled, "Прокси Telegram");
        StatePill = new ContentControl { Style = (Style)FindResource("Pill"), Margin = new Thickness(0, 0, 12, 0) };
        Slots.SetRight(MainCard, new StackPanel { Orientation = Orientation.Horizontal, Children = { StatePill, Enabled } });

        StatusLook.Attach(StatusBox, Status, StatusMark);
        Loaded += (_, _) => ShowState();
    }

    private void ShowState()
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        Enabled.IsChecked = settings.TelegramProxy;
        PortText.Text = settings.TelegramProxyPort.ToString(System.Globalization.CultureInfo.InvariantCulture);

        bool ready = settings.TelegramProxy && TgWsProxy.IsSecret(settings.TelegramProxySecret);
        ConnectButton.IsEnabled = ready;
        CopyButton.IsEnabled = ready;
        LinkCopy.IsEnabled = ready;

        ShowLook(Describe(settings));

        AutoTune.IsChecked = settings.TelegramProxyAuto;
        if (!_tuning)
            ShowBridges();

        Always.IsChecked = settings.TelegramProxyAlways;
        Always.IsEnabled = settings.TelegramProxy;

        DirectMain.IsChecked = settings.TelegramProxyDirect;
        DirectOther.IsChecked = settings.TelegramProxyDirectOther;
        CfWait.Content = Seconds(TgWsProxy.CfTimeout(settings.TelegramProxyCfTimeout));
        if (!WorkerBox.IsKeyboardFocused)
            WorkerBox.Text = settings.TelegramProxyWorker ?? string.Empty;

        // Без десинка прокси молча не работает: его соединения к Telegram
        // и доменам за Cloudflare режет DPI (жалоба пользователя 11.10).
        // Но если Telegram идёт через VPN, соединения прокси уходят в него
        // и десинк им не нужен — тогда предупреждение было бы неверным.
        bool viaTunnel = TgWsProxy.ViaTunnel(settings, RouteWhy.ModeOf(TgWsProxy.AppAddress, settings));

        ViaTunnelNote.Visibility = viaTunnel ? Visibility.Visible : Visibility.Collapsed;
        DesyncWarning.Visibility = settings.TelegramProxy && !settings.NeedsDesync && !viaTunnel
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private static string Seconds(int n) => n switch { 3 => "3 секунды", 5 => "5 секунд", _ => $"{n} секунд" };

    /// <summary>«Работают N из M» и «Проверено …» — по итогу последней проверки мостов.</summary>
    private void ShowBridges()
    {
        var tuning = TgProxyTune.Load();

        BridgesText.Text = tuning is null ? "—" : $"{tuning.Bridges.Count} из {tuning.Tried}";
        BridgesTime.Text = tuning is null ? "ещё не проверялось" : When(tuning.At.ToLocalTime());
    }

    private static string When(DateTimeOffset at) =>
        (at.Date == DateTime.Today ? "сегодня" : at.ToString("dd.MM")) + " в " + at.ToString("HH:mm");

    private enum Tone { Good, Wait, Bad, Off }

    /// <summary>Что с прокси: слово на плашке и фраза под заголовком.</summary>
    private sealed record Look(Tone Tone, string Word, string Line);

    /// <summary>Что с прокси сейчас — по настройке, наличию файла и состоянию надзора.</summary>
    /// <remarks>
    /// «Работает» — когда прокси слушает порт (так его проверяет и надзор,
    /// <see cref="TgWsProxyService"/>): доходит ли Telegram, отсюда не видно.
    /// </remarks>
    private static Look Describe(AppSettings settings)
    {
        // Telegram в VPN — «без VPN» неправда, и строкой ниже стоит «уже идёт через VPN» (06.12 обе сразу).
        string Works = TgWsProxy.ViaTunnel(settings, RouteWhy.ModeOf(TgWsProxy.AppAddress, settings))
            ? "Прокси работает на этом компьютере."
            : "Telegram открывается без VPN: прокси работает на этом компьютере.";

        if (!File.Exists(TgWsProxy.Executable()))
            return new Look(Tone.Bad, "нет файла", "Файла прокси нет в папке программы — переустановите её.");

        if (!settings.TelegramProxy)
            return new Look(Tone.Off, "выключен", "Включите прокси, и Telegram откроется без VPN.");

        // Держит окно само (TgWsProxyKeeper) — движков нет, а «всегда» включено.
        if (settings.TelegramProxyAlways && TgWsProxyKeeper.Running)
            return new Look(Tone.Good, "работает", Works);

        var state = SupervisorState.Load(SupervisorState.DefaultPath);

        if (state is null || !state.IsSupervisorAlive())
        {
            return settings.TelegramProxyAlways
                ? new Look(Tone.Wait, "запускается", "Прокси запускается — подождите несколько секунд.")
                : new Look(Tone.Off, "ждёт обход", "Прокси включён и заработает, когда включится обход.");
        }

        var service = state.Services.FirstOrDefault(s => s.Name == TgWsProxyService.ServiceName);

        if (service is null)
            return new Look(Tone.Wait, "нужен перезапуск", "Прокси включён, но обход запущен без него — перезапустите обход.");

        return service.Health switch
        {
            ServiceHealth.Healthy => new Look(Tone.Good, "работает", Works),
            ServiceHealth.Degraded => new Look(Tone.Wait, "не отвечает", "Прокси запущен, но не отвечает."),
            // Живой супервизор с «остановленной» службой — он ещё поднимает её: состояние пишется после каждого движка.
            ServiceHealth.Stopped => new Look(Tone.Wait, "запускается", "Прокси подбирает мосты — обычно до 20 секунд."),
            _ => new Look(Tone.Bad, "не работает", "Прокси не удалось запустить."),
        };
    }

    /// <summary>Плашка (стиль по тону) и фраза состояния.</summary>
    private void ShowLook(Look look)
    {
        StatePill.SetResourceReference(StyleProperty, look.Tone switch
        {
            Tone.Good => "PillOk",
            Tone.Wait => "PillWarn",
            Tone.Bad => "PillBad",
            _ => "Pill",
        });
        StatePill.Content = look.Word;
        StateText.Text = look.Line;
    }

    /// <summary>
    /// «Держать включённым»: прокси переезжает из надзора движков
    /// в само окно (<see cref="TgWsProxyKeeper"/>) или обратно.
    /// </summary>
    private void OnAlways(object sender, RoutedEventArgs e)
    {
        bool on = Always.IsChecked == true;

        try
        {
            (AppSettings.Load(AppSettings.DefaultPath) with { TelegramProxyAlways = on }).Save(AppSettings.DefaultPath);

            // Пока движки работают, прокси держат они при любой настройке (иначе выход из окна
            // гасил прокси вместе с окном); окно поднимает свой, только когда движков нет.
            EngineControl.SyncTelegramProxy();

            Status.Text = on
                ? "Прокси будет работать и без обхода, пока открыта программа."
                : "Прокси работает только вместе с обходом.";
        }
        catch (Exception ex)
        {
            Status.Text = "Не записалось: " + ex.GetBaseException().Message;
        }

        ShowState();

        // Прокси окна поднимается в пуле — строка состояния догонит его через секунду.
        _ = Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(1500);
            ShowLook(Describe(AppSettings.Load(AppSettings.DefaultPath)));
        });
    }

    private bool _tuning;

    /// <summary>«Проверить сейчас»: замер прямого пути и доменов Cloudflare, лучшие встают первыми.</summary>
    private async void OnTune(object sender, RoutedEventArgs e)
    {
        _tuning = true;
        TuneButton.IsEnabled = false;
        BridgesTime.Text = "проверяю…";

        try
        {
            var tuning = await Task.Run(() => TgProxyTune.RunAsync(CancellationToken.None));
            TgProxyTune.Save(tuning);

            // Прокси окна читает итог при запуске: перезапускаем, чтобы он подействовал.
            if (AppSettings.Load(AppSettings.DefaultPath).TelegramProxyAuto)
                SaveRoutes(s => s, "Мосты подобраны.");
        }
        catch (Exception ex)
        {
            Status.Text = "Проверить мосты не удалось: " + ex.GetBaseException().Message;
        }
        finally
        {
            _tuning = false;
            TuneButton.IsEnabled = true;
            ShowBridges();
        }
    }

    private void OnAutoTune(object sender, RoutedEventArgs e)
    {
        bool on = AutoTune.IsChecked == true;
        SaveRoutes(s => s with { TelegramProxyAuto = on },
            on ? "Мосты подбираются перед каждым запуском прокси." : "Мосты — по ручным путям.");
    }

    private void OnDirectMain(object sender, RoutedEventArgs e)
    {
        bool on = DirectMain.IsChecked == true;
        SaveRoutes(s => s with { TelegramProxyDirect = on },
            on ? "DC2 и DC4: напрямую." : "DC2 и DC4: только через Cloudflare.");
    }

    private void OnDirectOther(object sender, RoutedEventArgs e)
    {
        bool on = DirectOther.IsChecked == true;
        SaveRoutes(s => s with { TelegramProxyDirectOther = on },
            on ? "DC1, DC3 и DC5: напрямую, в пробном режиме." : "DC1, DC3 и DC5: через Cloudflare.");
    }

    private void OnCfWait(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = CfWait, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };

        foreach (var seconds in new[] { 3, 5, 10 })
        {
            var item = new MenuItem { Header = Seconds(seconds) };
            item.Click += (_, _) =>
            {
                if (TgWsProxy.CfTimeout(AppSettings.Load(AppSettings.DefaultPath).TelegramProxyCfTimeout) != seconds)
                    SaveRoutes(s => s with { TelegramProxyCfTimeout = seconds }, $"Домен Cloudflare прокси ждёт {seconds} с.");
            };
            menu.Items.Add(item);
        }

        menu.IsOpen = true;
    }

    private void OnWorker(object sender, RoutedEventArgs e)
    {
        var text = WorkerBox.Text.Trim();
        var host = TgWsProxy.WorkerHost(text);

        if (text.Length > 0 && host is null)
        {
            Status.Text = "Это не адрес моста: нужен вид имя.пользователь.workers.dev.";
            WorkerBox.Focus();
            return;
        }

        WorkerBox.Text = host ?? string.Empty;
        SaveRoutes(s => s with { TelegramProxyWorker = host },
            host is null ? "Без своего моста: только общие домены." : $"Мост {host} — раньше общих доменов.");
    }

    private void OnWorkerClear(object sender, RoutedEventArgs e)
    {
        WorkerBox.Clear();
        OnWorker(sender, e);
    }

    private void OnWorkerCode(object sender, RoutedEventArgs e) =>
        Copy(TgWsProxy.WorkerScript, "Код моста скопирован: вставьте его в Cloudflare Workers.");

    /// <summary>
    /// Пишет пути и применяет их: прокси окна перезапускается сразу, прокси
    /// движков — с их перезапуском.
    /// </summary>
    /// <remarks>
    /// Ключи прокси читает только при запуске: без перезапуска сменённый путь
    /// не действует, а вкладка говорила бы о том, чего нет.
    /// </remarks>
    private void SaveRoutes(Func<AppSettings, AppSettings> change, string done)
    {
        try
        {
            var settings = change(AppSettings.Load(AppSettings.DefaultPath));
            settings.Save(AppSettings.DefaultPath);

            bool byWindow = TgWsProxyKeeper.Running;
            bool byEngines = !byWindow && settings.TelegramProxy && EngineControl.IsRunning;

            // Остановка ждёт ухода процесса до 10 с — не на потоке окна; плашку
            // перерисовываем, когда он поднялся, иначе застрянет «Не запущен».
            if (byWindow)
            {
                _ = Task.Run(() => TgWsProxyKeeper.Restart(settings, enginesHoldIt: false))
                    .ContinueWith(_ => Dispatcher.InvokeAsync(ShowState), TaskScheduler.Default);
            }

            Status.Text = done + (byWindow
                ? " Прокси перезапущен."
                : byEngines ? " Заработает после перезапуска обхода." : string.Empty);

            if (byEngines)
                (Window.GetWindow(this) as MainWindow)?.OfferRestart("Прокси Telegram — пути");
        }
        catch (Exception ex)
        {
            Status.Text = "Не записалось: " + ex.GetBaseException().Message;
        }

        ShowState();
    }

    private async void OnEnabled(object sender, RoutedEventArgs e)
    {
        bool on = Enabled.IsChecked == true;

        // Перезапуск идёт секунды: второй щелчок поставил бы ещё один в очередь, а откат первого затёр бы его.
        Enabled.IsEnabled = false;

        try
        {
            TgWsProxy.Switch(AppSettings.Load(AppSettings.DefaultPath), on).Save(AppSettings.DefaultPath);

            // Применяется сразу: с работающими движками — их перезапуском. Не удался — всё обратно.
            if (await EngineControl.ApplyTelegramProxyAsync("выключатель на вкладке TG Proxy") is { Ok: false } failed)
            {
                TgWsProxy.Switch(AppSettings.Load(AppSettings.DefaultPath), !on).Save(AppSettings.DefaultPath);
                Enabled.IsChecked = !on;
                Status.Text = "Не применилось: " + failed.Message;
                ShowState();
                return;
            }

            Status.Text = on
                ? "Прокси включён. Когда он заработает, нажмите «Подключить в Telegram»."
                : "Прокси выключен. Отключите его и в Telegram («Тип подключения» → «Без прокси»), иначе Telegram не подключится.";

        }
        catch (Exception ex)
        {
            Enabled.IsChecked = !on;
            Status.Text = "Не записалось: " + ex.GetBaseException().Message;
        }
        finally
        {
            Enabled.IsEnabled = true;
        }

        ShowState();
    }

    private string? Link()
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        return TgWsProxy.IsSecret(settings.TelegramProxySecret)
            ? TgWsProxy.Link(settings.TelegramProxyPort, settings.TelegramProxySecret!)
            : null;
    }

    private void OnConnect(object sender, RoutedEventArgs e)
    {
        if (Link() is not { } link)
            return;

        try
        {
            // Запущенный Telegram получает ссылку своим же exe («-- ссылка», как делает
            // и сама Windows): запись tg:// в реестре часто ведёт на старое место
            // переносного Telegram, и тогда ShellExecute молча ничего не открывает.
            if (TelegramExe.Running() is { } exe)
                Process.Start(new ProcessStartInfo(exe) { ArgumentList = { "--", link }, UseShellExecute = false })?.Dispose();
            else if (TelegramExe.Registered() is false)
                throw new FileNotFoundException();
            else
                // Через проводник: Telegram стартует от имени пользователя, а не администратора.
                Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { link }, UseShellExecute = false })?.Dispose();

            Status.Text = "Ссылка отправлена в Telegram: подтвердите подключение там.";
        }
        catch (Exception)
        {
            Copy(link, "Telegram не найден: откройте его и нажмите ещё раз — или вставьте скопированную ссылку в «Избранное» и нажмите там.");
        }
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if (Link() is { } link)
            Copy(link, "Ссылка скопирована — вставьте её в Telegram.");
    }

    private void Copy(string text, string done)
    {
        try
        {
            Clipboard.SetText(text);
            Status.Text = done;
        }
        catch (Exception ex)
        {
            Status.Text = "Скопировать не удалось: " + ex.GetBaseException().Message;
        }
    }
}
