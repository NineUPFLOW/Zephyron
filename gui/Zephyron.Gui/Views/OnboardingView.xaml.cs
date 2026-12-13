using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Zephyron.Core;
using Zephyron.Core.Rules;
using Zephyron.Core.Themes;
using Zephyron.Proxy;
using Zephyron.Subscriptions;
using Zephyron.Supervisor;
using Zephyron.Zapret;

namespace Zephyron.Gui.Views;

/// <summary>
/// Первое знакомство (прототип #w-welcome): шаги 0–6, слева список из шести дел.
/// Каждый шаг пишет в настройки то, что человек выбрал, настоящим кодом программы.
/// </summary>
/// <remarks>
/// Показывается один раз, пока в настройках не стоит <see cref="AppSettings.OnboardingDone"/>;
/// повторно — из «Настроек». Закрытие (готово, пропуск, уход в другой раздел) отмечает его пройденным.
/// </remarks>
public partial class OnboardingView : UserControl
{
    private static readonly string[] Titles =
    [
        "Покажу тебе принцип работы",
        "Проверю блокировки твоего оператора",
        "Подберу пресет под тебя",
        "Вставлю твою VPN подписку",
        "Поставим тебе красивую тему",
        "Покажу важные настройки",
    ];

    private static readonly string[] Sites = ["youtube.com", "discord.com", "instagram.com", "x.com", "chatgpt.com", "twitch.tv"];

    /// <summary>Мастер закрыт — завершением или пропуском.</summary>
    public event EventHandler? Completed;

    private int _step;
    private bool _wantsTunnel;
    private CancellationTokenSource? _work;
    private UIElement[] _panels = [];

    public OnboardingView()
    {
        InitializeComponent();

        // Длиннее предела поле пароля падает; сюда нужна одна ссылка.
        PasswordPaste.Guard(SubLink, _ =>
            VpnStatus.Text = "Вставленный текст слишком длинный для ссылки подписки — сюда нужна одна ссылка https://….");

        _panels = [Step0, Step1, Step2, Step3, Step4, Step5, Step6];
        Unloaded += (_, _) => StopWork();
        Loaded += (_, _) => Show(_step);
    }

    private void Show(int step)
    {
        StopWork();
        _step = step;

        for (int i = 0; i < _panels.Length; i++)
            _panels[i].Visibility = i == step ? Visibility.Visible : Visibility.Collapsed;

        HelloPanel.Visibility = step == 0 ? Visibility.Visible : Visibility.Collapsed;
        StepPanel.Visibility = step == 0 ? Visibility.Collapsed : Visibility.Visible;

        if (step > 0)
        {
            StepCount.Text = $"Шаг {step} из {Titles.Length}";
            StepTitle.Text = Titles[step - 1];
        }

        StepList.Children.Clear();

        for (int i = 0; i < Titles.Length; i++)
        {
            int n = i + 1;
            var row = new TextBlock { FontSize = 16, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
            row.Inlines.Add(new System.Windows.Documents.Run(n < step ? "✓  " : $"{n}.  "));
            row.Inlines.Add(new System.Windows.Documents.Run(Titles[i]));
            row.SetResourceReference(TextBlock.ForegroundProperty, n == step ? "Text" : n < step ? "Accent" : "Muted");
            StepList.Children.Add(row);
        }

        BackButton.Visibility = step == 0 ? Visibility.Collapsed : Visibility.Visible;
        NextButton.Content = step == 0 ? "Приступим" : step == Titles.Length ? "Готово" : "Дальше";
        ApplyWidths();

        switch (step)
        {
            case 1: ShowModes(); break;
            case 2: _ = CheckSitesAsync(); break;
            case 3: ShowPresets(); break;
            case 4: VpnStatus.Text = string.Empty; break;
            case 5: ShowThemes(); break;
            case 6: ShowSettings(); break;
        }
    }

    private bool _compact;

    private void ApplyWidths() =>
        NextButton.Width = _step == 0 ? (_compact ? 256 : 400) : (_compact ? 150 : 290);

    /// <summary>Узкое окно: левая часть уже и плотнее, иначе правая сжимается до столбика из обрубков слов.</summary>
    private bool _short;

    /// <summary>Невысокое окно: карточка по высоте окна, поля и отступы теснее — «Дальше» остаётся на виду.</summary>
    private void OnOuterSize(object sender, SizeChangedEventArgs e)
    {
        bool shortWindow = e.NewSize.Height < 800;
        Shell.Height = shortWindow ? Math.Max(620, e.NewSize.Height - 40) : 750;

        if (shortWindow == _short)
            return;

        _short = shortWindow;
        Shell.Margin = shortWindow ? new Thickness(40, 16, 40, 24) : new Thickness(40, 24, 40, 74);
        AskLabel.Margin = shortWindow ? new Thickness(0, 22, 0, 12) : new Thickness(0, 40, 0, 18);
        Actions.Margin = new Thickness(0, shortWindow ? 22 : 56, 0, 0);
    }

    private void OnShellSize(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 1250;

        if (compact == _compact)
            return;

        _compact = compact;
        LeftColumn.Width = new GridLength(compact ? 320 : 500);
        LeftPane.Padding = new Thickness(compact ? 32 : 50);

        // В узкой левой части крупный подзаголовок ломался на обрывки по слову в строке.
        foreach (var line in new[] { HelloLine, HelloNote })
        {
            line.FontSize = compact ? 19 : 24;
            line.LineHeight = compact ? 25 : 30;
        }
        RightPane.Padding = compact ? new Thickness(28, 68, 28, 32) : new Thickness(50, 68, 50, 32);
        ApplyWidths();
    }

    private void StopWork()
    {
        _work?.Cancel();
        _work = null;
    }

    private void OnBack(object sender, RoutedEventArgs e) => Show(Math.Max(0, _step - 1));

    /// <summary>«Пропустить настройку» — закрывает мастер целиком, выбранное уже записано.</summary>
    private void OnSkip(object sender, RoutedEventArgs e) => Finish(applySettings: false);

    private async void OnNext(object sender, RoutedEventArgs e)
    {
        switch (_step)
        {
            case 1:
                SaveMode();
                break;

            case 4:
                // Ссылку вставили, но не добавили — «Дальше» добавляет её; не вышло — остаёмся.
                if (SubLink.Password.Trim().Length > 0)
                {
                    NextButton.IsEnabled = false;
                    bool ok = await AddSubscriptionAsync();
                    NextButton.IsEnabled = true;

                    if (!ok)
                        return;
                }

                break;

            case 6:
                Finish(applySettings: true);
                return;
        }

        Show(_step + 1);
    }

    // --- Шаг 0: проверка адреса ---------------------------------------------

    private void OnCheckKey(object sender, KeyEventArgs e)
    {
        // Проверка уже идёт (кнопка выключена) — второй Enter запускал бы вторую параллельно.
        if (e.Key == Key.Enter && CheckButton.IsEnabled)
            OnCheckAddress(sender, e);
    }

    private async void OnCheckAddress(object sender, RoutedEventArgs e)
    {
        var host = CheckHost.Text.Trim().Trim('/').ToLowerInvariant();

        if (host.Length == 0)
            return;

        CheckButton.IsEnabled = false;
        CheckCard.Visibility = Visibility.Visible;
        CheckRows.Children.Clear();
        CheckRows.Children.Add(Line(host, "проверяю…", "Muted"));

        try
        {
            var report = await BlockCheck.CheckAsync(host, null, CancellationToken.None);

            CheckRows.Children.Clear();
            CheckRows.Children.Add(Line(host, report.Describe(), report.Kind == BlockKind.None ? "Accent" : "Danger"));
        }
        catch (Exception ex)
        {
            CheckRows.Children.Clear();
            CheckRows.Children.Add(Line(host, "не проверилось: " + ex.GetBaseException().Message, "Danger"));
        }
        finally
        {
            CheckButton.IsEnabled = true;
        }
    }

    private static Grid Line(string name, string verdict, string brush)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        row.Children.Add(new TextBlock { Text = name });

        var result = new TextBlock { Text = verdict, TextWrapping = TextWrapping.Wrap };
        result.SetResourceReference(TextBlock.ForegroundProperty, brush);
        Grid.SetColumn(result, 1);
        row.Children.Add(result);

        return row;
    }

    // --- Шаг 1: режим --------------------------------------------------------

    private void ShowModes()
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);
        var current = _wantsTunnel ? WorkMode.Tunnel
            : WorkModes.Of(settings.Engines) is { } mode && WorkModes.CanChoose(settings, mode) ? mode
            : WorkMode.Route;

        PickDesync.IsChecked = current == WorkMode.Desync;
        PickRoute.IsChecked = current == WorkMode.Route;
        PickTunnel.IsChecked = current == WorkMode.Tunnel;
        TunnelNote.Visibility = settings.HasTunnelExit ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// «Туннель» без выхода записать нельзя (<see cref="WorkModes.CanChoose"/>): пишется «Десинк»,
    /// а когда подписка подключена — «Туннель» (<see cref="ChooseWantedTunnel"/>).
    /// </summary>
    private void SaveMode()
    {
        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);
            var picked = new[] { PickDesync, PickTunnel, PickRoute }.FirstOrDefault(p => p.IsChecked == true)?.Tag as string;

            if (!Enum.TryParse<WorkMode>(picked, out var mode))
                return;

            _wantsTunnel = mode == WorkMode.Tunnel && !WorkModes.CanChoose(settings, WorkMode.Tunnel);

            var next = WorkModes.Choose(settings, _wantsTunnel ? WorkMode.Desync : mode);

            if (next != settings)
                next.Save(AppSettings.DefaultPath);
        }
        catch (Exception ex)
        {
            // Мастер идёт дальше со старым режимом, но человек должен знать, что выбранное не записалось.
            MessageBox.Show(Window.GetWindow(this),
                "Режим не записался: " + ex.GetBaseException().Message + " — выберите его в меню режима.",
                "Zephyron", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // --- Шаг 2: что открывается ---------------------------------------------

    private async Task CheckSitesAsync()
    {
        var cts = _work = new CancellationTokenSource();
        int open = 0;

        SiteRows.Children.Clear();
        SiteSummary.Text = "Проверяю…";

        var rows = Sites.Select(s => (Host: s, Verdict: new TextBlock { Text = "жду", TextWrapping = TextWrapping.Wrap })).ToList();

        foreach (var (host, verdict) in rows)
        {
            verdict.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

            var line = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.Children.Add(new TextBlock { Text = host });
            Grid.SetColumn(verdict, 1);
            line.Children.Add(verdict);
            SiteRows.Children.Add(line);
        }

        foreach (var (host, verdict) in rows)
        {
            try
            {
                var report = await BlockCheck.CheckAsync(host, null, cts.Token);
                bool ok = report.Kind == BlockKind.None;

                if (ok)
                    open++;

                verdict.Text = ok ? "открывается" : "закрыт — " + report.Describe();
                verdict.SetResourceReference(TextBlock.ForegroundProperty, ok ? "Accent" : "Danger");
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception)
            {
                verdict.Text = "не проверилось";
            }
        }

        SiteSummary.Text = $"{open} из {Sites.Length} открываются"
            + (open < Sites.Length ? ". Остальным поможет VPN — включу сам, когда он будет." : ".");
    }

    // --- Шаг 3: пресет -------------------------------------------------------

    private void ShowPresets()
    {
        PresetList.Children.Clear();

        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);
            var current = settings.PresetName ?? AppSettings.DefaultPresetName;

            var names = ZapretPaths.PresetFiles
                .Select(f => Path.GetFileNameWithoutExtension(f))
                .Where(n => n.StartsWith("Zephyron", StringComparison.OrdinalIgnoreCase) || n.StartsWith("Universal", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(n => string.Equals(n, AppSettings.DefaultPresetName, StringComparison.OrdinalIgnoreCase))
                // Наши — над Universal (владелец 01.12: «пресеты Zephyron везде выше остальных»).
                .ThenByDescending(n => n.StartsWith("Zephyron", StringComparison.OrdinalIgnoreCase))
                .ThenBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (names.Count == 0)
                PresetStatus.Text = "Пресеты не найдены — останется то, что стоит сейчас.";

            foreach (var name in names)
            {
                var head = new StackPanel { Orientation = Orientation.Horizontal };
                head.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold });

                if (string.Equals(name, AppSettings.DefaultPresetName, StringComparison.OrdinalIgnoreCase))
                {
                    var pill = new ContentControl { Content = "советую", Margin = new Thickness(8, 0, 0, 0) };
                    pill.SetResourceReference(StyleProperty, "PillAcc");
                    head.Children.Add(pill);
                }

                var text = new StackPanel();
                text.Children.Add(head);

                var note = new TextBlock { Text = PresetRow.Describe(name), TextWrapping = TextWrapping.Wrap };
                note.SetResourceReference(StyleProperty, "Caption");
                text.Children.Add(note);

                var item = new RadioButton
                {
                    GroupName = "OnboardingPreset",
                    Content = text,
                    Tag = name,
                    IsChecked = string.Equals(name, current, StringComparison.OrdinalIgnoreCase),
                };
                item.SetResourceReference(StyleProperty, "Option");
                item.Checked += OnPresetPicked;
                PresetList.Children.Add(item);
            }
        }
        catch (Exception ex)
        {
            PresetStatus.Text = "Не удалось прочитать пресеты: " + ex.GetBaseException().Message;
        }
    }

    private void OnPresetPicked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string name })
            return;

        try
        {
            (AppSettings.Load(AppSettings.DefaultPath) with { PresetName = name }).Save(AppSettings.DefaultPath);
            PresetStatus.Text = string.Empty;
        }
        catch (Exception ex)
        {
            PresetStatus.Text = "Пресет не записался: " + ex.GetBaseException().Message;
        }
    }

    // --- Шаг 4: подписка -----------------------------------------------------

    /// <summary>
    /// Проверяет ссылку и подключает подписку — тот же путь, что в разделе VPN.
    /// Ссылка равносильна паролю: поле — <see cref="PasswordBox"/>, значение нигде не печатается
    /// и после использования очищается.
    /// </summary>
    private async Task<bool> AddSubscriptionAsync()
    {
        var raw = SubLink.Password.Trim();

        if (!Uri.TryCreate(raw, UriKind.Absolute, out var parsed))
        {
            VpnStatus.Text = "Здесь нет похожего на адрес.";
            return false;
        }

        parsed = SubscriptionClient.Unwrap(parsed);

        if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
        {
            VpnStatus.Text = "Это не похоже на ссылку подписки: нужна ссылка вида https://… или «Открыть в Happ / Clash» (happ://add/…, clash://…).";
            return false;
        }

        VpnStatus.Text = "Получаю список серверов…";

        try
        {
            using var client = new SubscriptionClient();
            var info = await client.FetchAsync(parsed, CancellationToken.None);

            var book = SubscriptionBook.Load();

            // Та же ссылка уже в списке (мастер заново после сброса) — берём её, а не заводим вторую.
            var entry = book.Entries.FirstOrDefault(e => SubscriptionBook.Same(e.Url, parsed.ToString()));

            if (entry is null)
            {
                entry = new SubscriptionEntry { Name = book.FreeName(), Url = parsed.ToString() };
                book.Entries.Add(entry);
                book.Save();
            }

            SubscriptionBook.MakeActive(entry);
            SubLink.Clear();

            VpnStatus.Text = $"Подписка подключена, серверов: {info.Servers.Count(s => s.IsUsableOutbound)}.";

            if (_wantsTunnel)
                ChooseWantedTunnel();

            return true;
        }
        catch (Exception ex)
        {
            VpnStatus.Text = "Загрузить не вышло: " + ex.GetBaseException().Message;
            return false;
        }
    }

    /// <summary>Выход появился — ставит «Туннель», выбранный шагом раньше.</summary>
    private void ChooseWantedTunnel()
    {
        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);

            if (WorkModes.CanChoose(settings, WorkMode.Tunnel))
            {
                WorkModes.Choose(settings, WorkMode.Tunnel).Save(AppSettings.DefaultPath);
                _wantsTunnel = false;
            }
        }
        catch (Exception)
        {
            // Не записалось — остаётся «Десинк»; режим меняется в меню режима.
        }
    }

    // --- Шаг 5: тема ---------------------------------------------------------

    private void ShowThemes()
    {
        try
        {
            var current = Themes.Current;

            ThemeList.ItemsSource = ThemeLoader.LoadAll()
                .Select(load => ThemeTile.From(load, load.Id == current, key => (Brush)FindResource(key)))
                .ToList();
        }
        catch (Exception ex)
        {
            ThemeStatus.Text = "Не удалось прочитать темы: " + ex.GetBaseException().Message;
        }
    }

    /// <summary>Та же смена темы, что в «Оформлении»: сразу и с записью в настройки.</summary>
    private void OnTheme(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id })
            return;

        try
        {
            var result = Themes.Apply(id);

            if (result.Ok)
            {
                (AppSettings.Load(AppSettings.DefaultPath) with { Theme = id }).Save(AppSettings.DefaultPath);
                ThemeStatus.Text = string.Empty;
            }
            else
            {
                ThemeStatus.Text = $"Тема «{id}» не применена: {string.Join("; ", result.Problems.Take(3))}.";
            }

            ShowThemes();
        }
        catch (Exception ex)
        {
            ThemeStatus.Text = "Тема не сменилась: " + ex.GetBaseException().Message;
        }
    }

    // --- Шаг 6: интерфейс и важные настройки --------------------------------

    private void ShowSettings()
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        PickSimple.IsChecked = !settings.AdvancedUi;
        PickAdvanced.IsChecked = settings.AdvancedUi;

        // Прокси нет в поставке (сборка без tg-ws-proxy.exe) — включать нечего.
        TelegramSwitch.IsChecked = settings.TelegramProxy;
        TelegramSwitch.IsEnabled = settings.TelegramProxy || File.Exists(TgWsProxy.Executable());

        if (!TelegramSwitch.IsEnabled)
            TelegramSwitch.ToolTip = "В этой сборке нет прокси для Telegram.";
    }

    private void OnUiPicked(object sender, RoutedEventArgs e)
    {
        if (IsLoaded && _step == 6)
            App.SetAdvanced(PickAdvanced.IsChecked == true);
    }

    // --- Завершение ----------------------------------------------------------

    /// <summary>
    /// Отмечает мастер пройденным и уступает место «Обзору». «Пропустить» — тоже решение человека,
    /// показывать мастер второй раз значило бы не уважать его; тогда настройки шага 6 не трогаются,
    /// а автозапуск и автообновление включаются, как у любого нового человека (владелец 14.11).
    /// </summary>
    private void Finish(bool applySettings)
    {
        MarkDone(applySettings ? this : null);
        Completed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Мастер покинут уходом в другой раздел — это тоже его закрытие.</summary>
    public void Leave()
    {
        if (MarkDone(null))
            Journal.Write("окно", "мастер первого запуска закрыт уходом в другой раздел");
    }

    /// <summary>Ставит отметку «пройден»; <c>true</c> — её не было и она записана.</summary>
    private static bool MarkDone(OnboardingView? chosen)
    {
        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);

            if (settings.OnboardingDone)
                return false;

            bool autostart = chosen?.AutostartSwitch.IsChecked ?? true;
            bool updates = chosen?.UpdatesSwitch.IsChecked ?? true;
            bool defender = chosen?.DefenderSwitch.IsChecked == true;

            var next = settings with { OnboardingDone = true, AutoInstallUpdates = updates };

            if (chosen?.TelegramSwitch.IsChecked is bool telegram && telegram != next.TelegramProxy)
                next = TgWsProxy.Switch(next, telegram);

            next.Save(AppSettings.DefaultPath);

            _ = Task.Run(() =>
            {
                var (ok, output) = autostart ? Autostart.TurnOn() : Autostart.TurnOff();
                Journal.Write("окно", ok ? "автозапуск настроен после мастера первого запуска" : "автозапуск не настроился: " + output);

                if (defender)
                    ExcludeFromDefender();
            });

            return true;
        }
        catch (Exception)
        {
            // Не записалось — мастер покажется снова при следующем запуске.
            return false;
        }
    }

    /// <summary>Папка программы в исключения Защитника — та же команда, что в «Настройках».</summary>
    private static void ExcludeFromDefender()
    {
        try
        {
            var path = Path.GetFullPath(".").Replace("'", "''");

            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "powershell",
                Arguments = $"-NoProfile -Command \"Add-MpPreference -ExclusionPath '{path}'\"",
                UseShellExecute = false,
                CreateNoWindow = true,
            });

            process?.WaitForExit(15_000);
            Journal.Write("окно", "папка программы добавлена в исключения Защитника после мастера");
        }
        catch (Exception)
        {
            // Защитник выключен или заменён другим антивирусом — не повод ломать завершение мастера.
        }
    }
}
