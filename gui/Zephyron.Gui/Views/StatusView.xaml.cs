using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Zephyron.Core;
using Zephyron.Core.Rules;
using Zephyron.Core.Updates;
using Zephyron.Proxy;
using Zephyron.Subscriptions;
using Zephyron.Supervisor;
using Zephyron.Zapret;

namespace Zephyron.Gui.Views;

/// <summary>
/// «Обзор»: состояние обхода со схемой путей и карточки VPN, десинка и прокси Telegram.
/// </summary>
/// <remarks>
/// <para>
/// Читает то же, что читает консоль, и теми же библиотеками: <see cref="AppSettings"/>,
/// <see cref="SupervisorState"/>. Запуск, остановка и смена режима — только через
/// <see cref="EngineControl"/>: тот же путь, что у кнопки обхода в меню и у трея, и поведение
/// не расходится. Всё, чему нужен перезапуск движков, предлагает его окну (<c>Offer</c>).
/// </para>
/// <para>
/// Показаны только настоящие значения: нет замера — нет и числа.
/// </para>
/// </remarks>
public partial class StatusView : UserControl
{
    /// <summary>Обычный период опроса.</summary>
    private static readonly TimeSpan CalmInterval = TimeSpan.FromSeconds(2);

    /// <summary>Период опроса во время запуска: счётчик секунд должен успевать за движками.</summary>
    // Быстрый первый кадр после нажатия «Включить/Выключить»: секундный тик
    // оставлял старую подпись и анимацию до следующего опроса.
    private static readonly TimeSpan StartingInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Сколько показывать запуск, прежде чем показать состояние как есть. С запасом больше суммы
    /// таймаутов готовности обоих движков и первых перезапусков.
    /// </summary>
    private static readonly TimeSpan StartupPatience = TimeSpan.FromSeconds(90);

    /// <summary>Как часто замерять задержку выхода: замер — настоящий запрос к движку.</summary>
    private static readonly TimeSpan PingEvery = TimeSpan.FromSeconds(20);

    private readonly DispatcherTimer _refresh = new() { Interval = CalmInterval };

    /// <summary>Часы времени работы: секунды должны идти, а опрос состояния — раз в две.</summary>
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };

    private DateTimeOffset? _startingSince;

    /// <summary>С какого момента обход работает; <c>null</c> — не работает.</summary>
    private DateTimeOffset? _runningSince;

    /// <summary>Идёт сборка конфига после включения: состояние — «Запуск», чтение с диска его не перебивает.</summary>
    private bool _building;

    private bool _updating;
    private bool _updateAgain;

    /// <summary>Идёт включение или выключение с карточки — опрос не перебивает положение кнопок.</summary>
    private bool _powerBusy;

    /// <summary>Мастер только что пройден, движки ещё не включали (читает окно).</summary>
    internal static bool AfterWizard;

    private HomeState _home;
    private HomeState _desyncMark;
    private HomeState _tunnelMark;

    /// <summary>Окно, в котором раздел показан (с Loaded): им гасится слой при уходе.</summary>
    private MainWindow? _host;

    // Exit and tunnel counters can wait on localhost for several seconds. A
    // closed window must cancel those waits instead of being retained by their
    // async state machines until the network timeout expires.
    private CancellationTokenSource _viewLifetime = new();

    private bool? _oneColumn;
    private void OnCardsSize(object sender, SizeChangedEventArgs e)
    {
        bool one = e.NewSize.Width < 640;

        if (_oneColumn == one)
            return;

        _oneColumn = one;
        (UIElement Card, int Row, int Col)[] place = one
            ? [(VpnCard, 0, 0), (DesyncCard, 2, 0), (TgCard, 4, 0), (EventsCard, 6, 0)]
            : [(VpnCard, 0, 0), (DesyncCard, 0, 2), (TgCard, 2, 0), (EventsCard, 2, 2)];

        foreach (var (card, row, col) in place)
        {
            Grid.SetRow(card, row);
            Grid.SetColumn(card, col);
            Grid.SetColumnSpan(card, one ? 3 : 1);
        }

        Cards.RowDefinitions[3].Height = new GridLength(one ? 11 : 0);
        Cards.RowDefinitions[5].Height = new GridLength(one ? 11 : 0);
    }

    public StatusView()
    {
        InitializeComponent();

        // Кнопки питания — правые места шапок карточек (ShowCards читает их из первого же тика).
        VpnPower = Power("Питание VPN", "Включить или выключить VPN", OnVpnPower);
        DesyncPower = Power("Питание десинка", "Включить или выключить десинк", OnDesyncPower);
        TgPower = Power("Питание TG Proxy", "Включить или выключить TG Proxy", OnTgPower);
        Slots.SetRight(VpnCard, VpnPower);
        Slots.SetRight(DesyncCard, DesyncPower);
        Slots.SetRight(TgCard, TgPower);

        var allLog = new Button { Content = "Весь журнал" };
        allLog.SetResourceReference(StyleProperty, "LinkButton");
        allLog.Click += (_, _) => _host?.OpenLog();
        Slots.SetRight(EventsCard, allLog);

        // Опрос по времени, а не подписка на события: супервизор — отдельный процесс и пишет
        // своё состояние в файл. Тик ушедшего раздела гасит свой таймер: включённый таймер держит раздел целиком.
        _refresh.Tick += (_, _) => { if (IsLoaded) { Update(); ShowEvents(); } else _refresh.Stop(); };
        _clock.Tick += (_, _) => { if (IsLoaded) ShowUptime(); else _clock.Stop(); };

        Lanes.Go += tag => Open(tag);

        Loaded += (_, _) =>
        {
            if (_viewLifetime.IsCancellationRequested)
            {
                _viewLifetime.Dispose();
                _viewLifetime = new CancellationTokenSource();
            }

            // В Unloaded раздел уже вне дерева и Window.GetWindow — null, поэтому окно запоминается здесь.
            _host = Window.GetWindow(this) as MainWindow;

            Update();
            ShowEvents();
            _clock.Start();
            _refresh.Start();

            var settings = AppSettings.Load(AppSettings.DefaultPath);
            ShowSupport(settings);

            // Проверка обновлений идёт при запуске окна и может закончиться уже после того, как
            // «Обзор» показан, — поэтому и подписка. Статическое событие: отписка обязательна.
            // -= перед +=: Loaded приходит повторно при переносе в дереве, подписка не должна удваиваться.
            UpdateNotice.Changed -= OnUpdateChanged;
            UpdateNotice.Changed += OnUpdateChanged;
            ShowUpdate(settings);

            // Цвет строки события берётся из темы при сборке строки: после смены темы строки
            // перестраиваются, иначе текст оставался цветом прежней темы (аудит 05.12).
            Themes.Swapped -= OnThemeSwapped;
            Themes.Swapped += OnThemeSwapped;

            Pulse();
        };

        Unloaded += (_, _) =>
        {
            ReleaseForClose();
        };
    }

    /// <summary>Останавливает страницу перед закрытием окна, когда WPF ещё не прислал Unloaded.</summary>
    internal void ReleaseForClose()
    {
        Updates.ReleaseForClose();
        UpdateNotice.Changed -= OnUpdateChanged;
        Themes.Swapped -= OnThemeSwapped;
        _exitEpoch++;
        _refresh.Stop();
        _clock.Stop();
        _viewLifetime.Cancel();

        // «Обзор» ушёл с экрана — слою и знаку больше нечего показывать от него.
        FieldPulse(null);
        Events.ItemsSource = null;
        _host = null;
    }

    private ToggleButton VpnPower = null!;
    private ToggleButton DesyncPower = null!;
    private ToggleButton TgPower = null!;

    private ToggleButton Power(string name, string tip, RoutedEventHandler click)
    {
        var button = new ToggleButton { Style = (Style)FindResource("CardPower"), ToolTip = tip };
        System.Windows.Automation.AutomationProperties.SetName(button, name);
        button.Click += click;
        return button;
    }

    private void Open(string section) => (Window.GetWindow(this) as MainWindow ?? _host)?.Open(section);

    // ---- Уведомления справа ---------------------------------------------------------------------

    private void OnUpdateChanged() => Dispatcher.InvokeAsync(() => ShowUpdate(AppSettings.Load(AppSettings.DefaultPath)));

    private void ShowUpdate(AppSettings settings) => Updates.Offer(settings);

    /// <summary>Перечитать карточку обновления — после «Пропустить версию» в окне.</summary>
    internal void RefreshUpdate() => ShowUpdate(AppSettings.Load(AppSettings.DefaultPath));

    private void ShowSupport(AppSettings settings) =>
        SupportCard.Visibility = settings.OnboardingDone && !settings.SupportCardHidden
            ? Visibility.Visible
            : Visibility.Collapsed;

    /// <summary>Звезда ставится на странице репозитория — на неё и ведём.</summary>
    private void OnStar(object sender, RoutedEventArgs e) => Links.Open(About.Repository);

    private void OnTelegram(object sender, RoutedEventArgs e) => Links.Open(About.Telegram);

    /// <summary>«Поддержать» ведёт на страницу донатов владельца.</summary>
    private void OnSupport(object sender, RoutedEventArgs e) => DonateMenu.Show(sender);

    /// <summary>Крестик: больше не показывать (<see cref="AppSettings.SupportCardHidden"/>).</summary>
    private void OnSupportHide(object sender, RoutedEventArgs e)
    {
        SupportCard.Visibility = Visibility.Collapsed;

        try
        {
            (AppSettings.Load(AppSettings.DefaultPath) with { SupportCardHidden = true })
                .Save(AppSettings.DefaultPath);
        }
        catch (Exception)
        {
            // Не сохранилось — карточка вернётся при следующем запуске, беды в том нет.
        }
    }

    // ---- Чтение состояния -----------------------------------------------------------------------

    /// <summary>То, что «Обзор» читает с диска и у системы на каждом тике.</summary>
    /// <param name="Problem">Настройки не прочитались — почему; тогда прочее пусто.</param>
    /// <param name="SingBoxUp">Есть ли процесс sing-box — для фазы запуска, только пока он идёт.</param>
    private sealed record Seen(
        AppSettings? Settings,
        string? Problem,
        SupervisorState? State,
        bool Running,
        bool SingBoxUp,
        bool Coming = false);

    private static Seen Read(bool starting)
    {
        AppSettings settings;

        try
        {
            settings = AppSettings.Load(AppSettings.DefaultPath);
        }
        catch (Exception ex)
        {
            return new Seen(null, $"Не удалось прочитать настройки: {ex.Message}", null, false, false);
        }

        var state = SupervisorState.Load(SupervisorState.DefaultPath);
        bool running = state is not null && state.IsSupervisorAlive();

        return new Seen(settings, null, state, running, starting && !running && IsRunning("sing-box"),
            !running && EngineControl.Coming);
    }

    /// <summary>
    /// Перечитывает состояние в пуле и показывает его. Чтение — не в потоке окна: в нём есть ожидания
    /// (занятый файл настроек, перебор процессов), и сторож подвисаний ловил на них окно (01.10).
    /// Вызов посреди идущего чтения не теряется и не множит чтения: отмечается и повторяется по окончании.
    /// </summary>
    private async void Update()
    {
        if (_updating)
        {
            _updateAgain = true;
            return;
        }

        _updating = true;

        try
        {
            do
            {
                _updateAgain = false;

                bool starting = _startingSince is not null;
                var seen = await Task.Run(() => Read(starting));

                // Раздел ушли, пока читали: показывать некуда.
                if (!IsLoaded)
                    break;

                await ShowAsync(seen);
            }
            while (_updateAgain);
        }
        catch (Exception ex)
        {
            // async void: необработанное роняло бы процесс; строка на странице, не окно.
            ShowProblem("Состояние прочитать не удалось: " + ex.GetBaseException().Message);
        }
        finally
        {
            _updating = false;
        }
    }

    private async Task ShowAsync(Seen seen)
    {
        if (seen.Settings is not { } settings)
        {
            ShowProblem(seen.Problem!);
            return;
        }

        Problem.Visibility = Visibility.Collapsed;

        var state = seen.State;
        bool running = seen.Running;

        // Движки поднимает не эта страница — перезапуск из всплывающего сообщения, трей, автозапуск:
        // запуск показывается и тогда.
        if (_startingSince is null && seen.Coming)
        {
            _startingSince = DateTimeOffset.Now;
            _refresh.Interval = StartingInterval;
            Pulse();
        }

        ShowState(settings, state, running, seen.SingBoxUp, seen.Coming);

        // Дать WPF отрисовать первый кадр состояния до заполнения карточек.
        // Иначе стартовый ответ опроса и перестройка всей страницы шли одной
        // очередью и занимали поток окна сотни миллисекунд.
        await Dispatcher.Yield(DispatcherPriority.Background);
        if (!IsLoaded)
            return;

        ShowCards(settings, running || seen.Coming);

        await Dispatcher.Yield(DispatcherPriority.Background);
        if (!IsLoaded)
            return;

        bool tunnelUp = running && state!.Services.Any(s => s.Name == "sing-box" && s.Health == ServiceHealth.Healthy);
        var token = _viewLifetime.Token;
        _ = ReadExitAsync(settings, tunnelUp, token);
        _ = ReadMetersAsync(state, running, tunnelUp, token);
    }

    // ---- Состояние обхода -----------------------------------------------------------------------

    private void ShowState(AppSettings settings, SupervisorState? state, bool running, bool singBoxUp, bool coming)
    {
        // Сборка конфига после включения показывает свой запуск: чтение состояния посреди неё сказало бы
        // «Выключен», а запуск уже идёт.
        if (_building)
            return;

        // Запуск показывается своим чередом: пока он идёт, «остановлено» означает не отказ,
        // а то, что супервизор ещё не дописал состояние.
        if (_startingSince is not null && ShowStarting(settings, state, running, coming))
            return;

        if (running)
            AfterWizard = false;

        if (!running)
        {
            _runningSince = null;
            SetState(HomeState.Off, HomeState.Off, HomeState.Off);
            return;
        }

        var services = state!.Services;

        // Резолвер, который не отвечает, — не «Работает»: 25.10 у владельца умер Comss DNS, каждое имя
        // ждало 11–12 с, «всё виснет», а страница была зелёной.
        bool dnsDown = services.Any(s => s.DnsDown);
        // Прокси Telegram, ещё подбирающий мосты, — не «работает частично»: его состояние в карточке TG Proxy.
        bool healthy = services.Where(s => s.Name != "tg-ws-proxy" || s.Health is ServiceHealth.Dead or ServiceHealth.Faulted)
            .All(s => s.Health == ServiceHealth.Healthy) && !dnsDown;

        // Три состояния, а не два: движок, которому не удалась глубокая проверка, ещё несёт трафик,
        // а умерший не несёт ничего.
        bool broken = services.Any(s => s.Health is ServiceHealth.Dead or ServiceHealth.Faulted);

        // Таймер показывает реальную работу обхода, а не только живой процесс супервизора.
        // Пока обязательный движок запускается или деградировал, остаётся «Запуск»/«частично».
        _runningSince = healthy ? state!.StartedAt : null;

        SetState(
            healthy ? HomeState.Running : broken ? HomeState.Failed : HomeState.Degraded,
            MarkOf(services, "winws2"),
            MarkOf(services, "sing-box"));

        // Причина упавшего движка — целиком строкой: подсказка в одну строку обрезается.
        if (broken && Failures(services) is { Length: > 0 } failures)
            ShowProblem(failures);
        else if (dnsDown)
            ShowProblem("Резолвер движка молчит: сайты открываются с задержкой или совсем не открываются. Выберите другой резолвер во вкладке DNS.");
        else if (!healthy && services.FirstOrDefault(s => s.Health == ServiceHealth.Degraded && s.LastError is { Length: > 0 }) is { } degraded)
            ShowProblem($"{EngineTitle(degraded.Name)}: {degraded.LastError}.");
    }

    /// <summary>Состояние пути по службе движка; службы нет — путь выключен.</summary>
    private HomeState MarkOf(IReadOnlyList<ServiceState> services, string name)
    {
        if (services.FirstOrDefault(s => s.Name == name) is not { } service)
            return HomeState.Off;

        // Пока идёт запуск, не поднявшийся ещё движок — «запуск», а не оговорка или сбой; «сдался» — сбой всегда.
        bool starting = _startingSince is not null;

        return service.Health switch
        {
            ServiceHealth.Healthy => HomeState.Running,
            // Stopped у живого супервизора — движок ещё в очереди подъёма.
            ServiceHealth.Degraded or ServiceHealth.Dead or ServiceHealth.Stopped when starting => HomeState.Starting,
            ServiceHealth.Degraded => HomeState.Degraded,
            ServiceHealth.Dead or ServiceHealth.Faulted => HomeState.Failed,
            _ => HomeState.Off,
        };
    }

    private void SetState(HomeState home, HomeState desync, HomeState tunnel)
    {
        // Перезапуск: движки ещё живы или уже подняты заново, но обход в эти секунды не тот,
        // что был, — «Состояние» говорит то же, что кнопка («Перезапускаю…»), а не «работает».
        if (EngineControl.Restarting)
        {
            home = HomeState.Starting;
            desync = desync == HomeState.Off ? HomeState.Off : HomeState.Starting;
            tunnel = tunnel == HomeState.Off ? HomeState.Off : HomeState.Starting;
        }

        _home = home;
        _desyncMark = desync;
        _tunnelMark = tunnel;

        Lanes.Restarting = EngineControl.Restarting;
        Lanes.Show(home, desync, tunnel);
        ShowUptime();
    }

    /// <summary>Пояснение под «Сбой»: какой движок упал.</summary>
    /// <remarks>Куда при этом идёт трафик, не утверждаем: в «Маршрутах» второй движок может работать.</remarks>
    internal static string BrokenHint(IEnumerable<ServiceState> services)
    {
        var broken = services.Where(s => s.Health is ServiceHealth.Dead or ServiceHealth.Faulted).ToList();
        var names = string.Join(" и ", broken.Select(s => s.Name));
        var verb = broken.Count > 1 ? "не работают" : "не работает";
        var faulted = broken.Any(s => s.Health == ServiceHealth.Faulted)
            ? $" ({(broken.Count > 1 ? "супервизор перестал их поднимать" : "супервизор перестал его поднимать")})"
            : string.Empty;

        return $"{(broken.Count > 1 ? "Движки" : "Движок")} {names} {verb}{faulted} — {(broken.Count > 1 ? "их части" : "его части")} обхода нет. Подробности — в «Диагностике».";
    }

    /// <summary>Причины упавших движков, по строке на движок: «Десинк: …».</summary>
    private static string Failures(IEnumerable<ServiceState> services) => string.Join("\n", services
        .Where(s => s.Health is ServiceHealth.Dead or ServiceHealth.Faulted && s.LastError is { Length: > 0 })
        .Select(s => $"{EngineTitle(s.Name)}: {s.LastError}"));

    private static string EngineTitle(string name) => name switch
    {
        "winws2" => "Десинк",
        "sing-box" => "Туннель",
        _ => name,
    };

    /// <summary>
    /// Показывает ход запуска. Возвращает <c>false</c>, когда показывать больше нечего и состояние
    /// пора рисовать обычным путём. Умерший движок здесь не конец: супервизор его перезапустит;
    /// концом считается «сдался» либо исчерпанное терпение.
    /// </summary>
    private bool ShowStarting(AppSettings settings, SupervisorState? state, bool running, bool coming)
    {
        var since = _startingSince!.Value;
        var services = running ? state!.Services : [];

        // Обход поднят, когда работают десинк и туннель. Прокси Telegram подбирает мосты до 20 с и догоняет
        // в своей карточке: ждать его «Запускается…» значило держать человека полминуты (владелец 06.12: «очень долго»).
        var main = services.Where(s => s.Name != "tg-ws-proxy").ToList();
        bool ready = main.Count > 0 && main.All(s => s.Health == ServiceHealth.Healthy);
        bool gaveUp = services.Any(s => s.Health == ServiceHealth.Faulted);

        // Ни состояния, ни живого супервизора, ни запуска в очереди — значит, он ушёл, не подняв движков.
        bool gone = !running && !coming && DateTimeOffset.Now - since > TimeSpan.FromSeconds(3);

        if (ready || gaveUp || gone || DateTimeOffset.Now - since > StartupPatience)
        {
            EndStarting();
            return false;
        }

        // Пока супервизор не дописал состояние, нужные движки показываются как «запускается».
        SetState(
            HomeState.Starting,
            services.Count > 0 ? MarkOf(services, "winws2") : settings.NeedsDesync ? HomeState.Starting : HomeState.Off,
            services.Count > 0 ? MarkOf(services, "sing-box") : settings.NeedsProxy ? HomeState.Starting : HomeState.Off);

        // Каждый тик продлевает навязанный окну «Запуск»: срок у него свой, а запуск идёт до 90 с.
        Pulse();

        return true;
    }

    private static bool IsRunning(string processName)
    {
        var found = Process.GetProcessesByName(processName);

        // Каждый Process держит системный дескриптор, а опрос идёт раз в секунду: без освобождения они копятся.
        foreach (var process in found)
            process.Dispose();

        return found.Length > 0;
    }

    private void BeginStarting()
    {
        _startingSince = DateTimeOffset.Now;
        _refresh.Interval = StartingInterval;

        Pulse();
        Update();
    }

    private void EndStarting()
    {
        _startingSince = null;
        _refresh.Interval = CalmInterval;

        Pulse();
    }

    /// <summary>Слою и знаку в окне — запуск идёт или кончился (успехом или ошибкой).</summary>
    private void Pulse()
    {
        // Ушедший «Обзор» (запуск дошёл после Unloaded) не пишет своё в живое окно.
        if (IsLoaded)
            FieldPulse(_startingSince is not null || _building ? FieldMode.Starting : null);
    }

    private void FieldPulse(FieldMode? mode) =>
        (Window.GetWindow(this) as MainWindow ?? _host)?.FieldPulse(mode);

    /// <summary>
    /// Только для снимков экрана: показывает состояние схемы без поднятых движков (тест называет его сам).
    /// Опрос гасится, чтобы настоящее не перебило.
    /// </summary>
    internal void Present(HomeState state, string hint, HomeState desync, HomeState tunnel)
    {
        _refresh.Stop();
        _clock.Stop();

        _runningSince = state is HomeState.Running or HomeState.Degraded or HomeState.Failed ? DateTimeOffset.Now.AddSeconds(-768) : null;

        SetState(state, desync, tunnel);

        if (state == HomeState.Failed)
            ShowProblem(hint);
    }

    /// <summary>Подпись справа в «Состоянии»: сколько работает обход, а при запуске — сколько он идёт.</summary>
    private void ShowUptime()
    {
        var now = DateTimeOffset.Now;

        if (_startingSince is { } starting)
        {
            Uptime.Text = "Запуск: " + Clock(now - starting);
            Uptime.ToolTip = "Сколько идёт запуск";
        }
        else if (_runningSince is { } since)
        {
            Uptime.Text = "Работает: " + Clock(now - since);
            Uptime.ToolTip = "Обход работает с " + since.ToString("HH:mm") + (since.Date != now.Date ? since.ToString(" dd.MM") : string.Empty);
        }
        else
        {
            Uptime.Text = "Выключен";
            Uptime.ToolTip = null;
        }
    }

    /// <summary>«04:12:09», а больше суток — «2д 04:12:09».</summary>
    internal static string Clock(TimeSpan span)
    {
        if (span < TimeSpan.Zero)
            span = TimeSpan.Zero;

        var time = $"{span.Hours:00}:{span.Minutes:00}:{span.Seconds:00}";

        return span.TotalDays >= 1 ? $"{(int)span.TotalDays}д {time}" : time;
    }

    private void ShowProblem(string text)
    {
        Problem.Text = text;
        Problem.Visibility = Visibility.Visible;
    }

    // ---- Карточки -------------------------------------------------------------------------------

    private void ShowCards(AppSettings settings, bool up)
    {
        VpnHead.Text = settings.WarpEnabled ? "VPN (WARP)" : "VPN";

        // Кнопки питания и пункты бокового меню говорят одно (MainWindow.ShowState): включено — когда
        // движки идут и режим ведёт через этот движок.
        if (!_powerBusy)
        {
            VpnPower.IsChecked = up && settings.NeedsProxy;
            DesyncPower.IsChecked = up && settings.NeedsDesync;
        }

        TgPower.IsChecked = settings.TelegramProxy;

        PresetDrop.Content = settings.PresetName ?? "не выбран";
        GameFilter.IsChecked = settings.GameFilter;
        CaptureDrop.Content = CaptureName(settings.Capture);

        TgAlways.IsChecked = settings.TelegramProxyAlways;
        TgAuto.IsChecked = settings.TelegramProxyAuto;
        TgAddress.Content = $"127.0.0.1:{settings.TelegramProxyPort}";

        var preferred = Warp.PreferredExit(settings);

        ServerDrop.Content = settings.WarpEnabled ? "WARP" : preferred is null ? "Выберите сервер" : ShortName(preferred, SubscriptionNames());

        ShowExit(settings);
    }

    private static string CaptureName(CaptureWidth width) => width switch
    {
        CaptureWidth.Sites => "Лишь сайты",
        CaptureWidth.All => "Всё",
        _ => "Как в пресете",
    };

    /// <summary>Имя группы вместо сервера: ни имени, ни страны у выхода ещё нет.</summary>
    private static bool IsGroup(string tag) =>
        tag.StartsWith("auto", StringComparison.OrdinalIgnoreCase) || tag.Equals("direct", StringComparison.OrdinalIgnoreCase);

    /// <summary>Выход, который держит движок; <c>null</c> — не знаем или туннеля нет.</summary>
    private string? _exit;

    private double? _pingMs;
    private DateTimeOffset _pingAt;
    private (string From, string Type, string? Address)? _exitInfo;
    private bool _readingExit;
    private int _exitEpoch;
    private bool _tunnelUp;

    /// <summary>
    /// Спрашивает у движка, через какой сервер идёт трафик, и замеряет его задержку — для карточки VPN.
    /// </summary>
    /// <remarks>
    /// Спрашиваем движок, а не настройки: в настройках «авто», а работает определённый сервер. Прежний
    /// ответ держится до нового, чтобы строки не мигали на каждом тике. Замер — раз в
    /// <see cref="PingEvery"/> и при смене сервера.
    /// </remarks>
    private async Task ReadExitAsync(AppSettings settings, bool tunnel, CancellationToken cancellationToken)
    {
        _tunnelUp = tunnel;
        if (!tunnel)
        {
            _exitEpoch++;
            _exit = null;
            _pingMs = null;
            _exitInfo = null;
            ShowExit(settings);
            return;
        }

        if (_readingExit)
            return;

        _readingExit = true;

        try
        {
            int epoch = _exitEpoch;
            int revision = VpnConnection.Shared.Revision;
            string? previous = _exit;
            bool measure = DateTimeOffset.Now - _pingAt >= PingEvery;

            var (server, ping, info) = await Task.Run(async () =>
            {
                var (tag, _) = await VpnConnection.Shared.ReadAsync(cancellationToken);
                double? ms = null;

                if (tag is not null && !IsGroup(tag) && (measure || tag != previous))
                {
                    if (settings.PingThroughVpn)
                    {
                        using var api = new ClashApi();
                        ms = (await api.MeasureAsync(tag, Ping.UrlOf(settings), TimeSpan.FromSeconds(3), cancellationToken))?.TotalMilliseconds;
                    }
                    else
                    {
                        ms = DirectPingCache.Load().Find(tag, TimeSpan.FromMinutes(10))?.LatencyMs;
                    }
                }

                return (tag, ms, tag is null || IsGroup(tag) ? null : Describe(settings, tag));
            }, cancellationToken);

            // Раздел могли закрыть, пока шёл запрос, — писать в него уже нельзя.
            if (!IsLoaded || epoch != _exitEpoch || revision != VpnConnection.Shared.Revision)
                return;

            if (server is null)
            {
                _exit = null;
                _exitInfo = null;
                _pingMs = null;
            }
            else
            {
                _exit = server;
                _exitInfo = info;

                if (server != previous || measure)
                {
                    _pingMs = ping;
                    _pingAt = DateTimeOffset.Now;
                }
            }

            ShowExit(settings);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (!IsLoaded) return;
            _exit = null;
            _exitInfo = null;
            _pingMs = null;
            ShowExit(settings);
        }
        finally
        {
            _readingExit = false;
        }
    }

    private void OnThemeSwapped()
    {
        _eventsSeen = default;
        ShowEvents();
    }

    private (DateTime Written, bool Advanced) _eventsSeen;

    /// <summary>Пять последних событий; журнал перечитывается, только когда он изменился или сменился режим.</summary>
    private void ShowEvents()
    {
        var seen = (File.Exists(RecentEvents.Path) ? File.GetLastWriteTimeUtc(RecentEvents.Path) : default, App.Advanced);

        if (seen == _eventsSeen && Events.ItemsSource is not null)
            return;

        _eventsSeen = seen;

        // Карточка «Последние события» предназначена для обычного пользователя.
        // Технические строки остаются во вкладке «Диагностика» и не зависят от
        // переключателя продвинутого режима.
        var rows = RecentEvents.Read(5, advanced: false);
        Events.ItemsSource = rows;
        EventsEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowExit(AppSettings settings)
    {
        // Сторож увёл трафик мимо туннеля: имя выхода «direct» людям ничего не говорит.
        bool bypass = _exit == "direct";

        VpnFrom.Text = bypass ? "серверы не отвечают" : _exitInfo?.From ?? (settings.WarpEnabled ? "WARP" : "—");
        VpnType.Text = _exitInfo?.Type ?? "—";
        VpnExit.Text = _tunnelUp ? VpnConnection.Display(_exit, VpnConnection.Shared.Changing) : "Отключён";
        VpnExit.ToolTip = _exitInfo?.Address;
        VpnExit.SetResourceReference(TextBlock.ForegroundProperty, bypass ? "Warn" : "Text");
        VpnPing.Text = _pingMs is { } ms ? $"{ms:0} мс" : "—";

        SpanPing.Visibility = _pingMs is null ? Visibility.Collapsed : Visibility.Visible;
        StatPing.Text = _pingMs is { } p ? $"{p:0} мс" : string.Empty;
    }

    /// <summary>Имя сервера без флага и без метки подписки — подписка стоит в «Откуда».</summary>
    internal static string ShortName(string tag, IEnumerable<string> subscriptions)
    {
        var name = TunnelStatus.NameOf(tag);

        foreach (var subscription in subscriptions)
        {
            var label = Zephyron.Core.SubscriptionNaming.Label + subscription;

            if (name.EndsWith(label, StringComparison.Ordinal) && name.Length > label.Length)
                return name[..^label.Length];
        }

        return name;
    }

    /// <summary>Имена подписок — для <see cref="ShortName"/>; не прочиталось — без них.</summary>
    private static IReadOnlyList<string> SubscriptionNames()
    {
        DateTime written;

        try { written = File.GetLastWriteTimeUtc(SubscriptionBook.DefaultPath); }
        catch (Exception) { written = default; }

        lock (SubscriptionNamesGate)
        {
            if (_subscriptionNamesLoaded && _subscriptionNamesWritten == written)
                return _subscriptionNamesCache;

            if (Interlocked.Exchange(ref _subscriptionNamesLoading, 1) == 0)
                _ = Task.Run(() => LoadSubscriptionNames(written));

            return _subscriptionNamesCache;
        }
    }

    private static readonly object SubscriptionNamesGate = new();
    private static IReadOnlyList<string> _subscriptionNamesCache = [];
    private static DateTime _subscriptionNamesWritten;
    private static bool _subscriptionNamesLoaded;
    private static int _subscriptionNamesLoading;

    private static void LoadSubscriptionNames(DateTime written)
    {
        IReadOnlyList<string> names;

        try
        {
            names = [.. SubscriptionBook.Load().Entries.Select(e => e.Name)];
        }
        catch (Exception)
        {
            names = [];
        }

        lock (SubscriptionNamesGate)
        {
            _subscriptionNamesCache = names;
            _subscriptionNamesWritten = written;
            _subscriptionNamesLoaded = true;
            Volatile.Write(ref _subscriptionNamesLoading, 0);
        }
    }

    /// <summary>Адрес из конфигурации без повторного DNS-запроса, который может вернуть адрес туннеля.</summary>
    private static string? AddressOf(AppSettings settings, string tag)
    {
        try
        {
            using var stream = File.OpenRead(settings.ProxyConfigPath);
            using var config = System.Text.Json.JsonDocument.Parse(stream);

            foreach (var outbound in config.RootElement.GetProperty("outbounds").EnumerateArray())
            {
                if (outbound.TryGetProperty("tag", out var t) && t.GetString() == tag
                    && outbound.TryGetProperty("server", out var server) && server.GetString() is { Length: > 0 } host)
                {
                    return host;
                }
            }
        }
        catch (Exception)
        {
            // Нет конфигурации — пропускаем адрес в подсказке.
        }

        return null;
    }

    /// <summary>Подписка и протокол сервера по тегу движка.</summary>
    /// <remarks>
    /// Тег — тот же, что даёт движку пул (<see cref="Zephyron.Subscriptions.SubscriptionPool.Tag"/>): при одном имени
    /// в двух подписках он с меткой подписки («Швеция · 1»), и поиск по имени сервера давал прочерки (09.12).
    /// </remarks>
    internal static (string From, string Type)? Match(
        IReadOnlyList<(string Source, IReadOnlyList<Zephyron.Subscriptions.ProxyServer> Servers)> parts, string tag)
    {
        var tags = Zephyron.Subscriptions.SubscriptionPool.Tag(parts);

        for (int i = 0; i < parts.Count; i++)
        {
            int at = tags[i].ToList().IndexOf(tag);

            if (at >= 0)
                return (parts[i].Source, parts[i].Servers[at].ProtocolName);
        }

        return null;
    }

    private static readonly object MetadataLock = new();
    private static (string Tag, string Path, DateTime Config, DateTime Book, long Until,
        (string From, string Type, string? Address) Info)? _metadata;

    internal static (string From, string Type, string? Address)? Describe(AppSettings settings, string tag)
    {
        // Один снимок, без хранения паролей, подписок и полного дерева конфигурации.
        var path = Path.GetFullPath(settings.ProxyConfigPath);
        var config = File.GetLastWriteTimeUtc(path);
        var book = File.GetLastWriteTimeUtc(SubscriptionBook.DefaultPath);
        lock (MetadataLock)
        {
            if (_metadata is { } m && m.Tag == tag && m.Path == path && m.Config == config
                && m.Book == book && Environment.TickCount64 < m.Until) return m.Info;
        }
        var result = DescribeUncached(settings, tag);
        if (result is { } info)
            lock (MetadataLock) _metadata = (tag, path, config, book, Environment.TickCount64 + 30000, info);
        return result;
    }

    private static (string From, string Type, string? Address)? DescribeUncached(AppSettings settings, string tag)
    {
        try
        {
            if (tag == Warp.MasqueTag)
                return ("WARP", Warp.Exits().FirstOrDefault()?.ProtocolName ?? "—", null);

            var parts = SubscriptionBook.Load().Pool
                .Select(entry => (entry.Name, Kept: SubscriptionPool.Kept(entry.Url)))
                .Where(p => p.Kept is not null)
                .Select(p => (p.Name, (IReadOnlyList<Zephyron.Subscriptions.ProxyServer>)p.Kept!.Value.Info.Servers))
                .ToList();

            if (Match(parts, tag) is { } found)
                return (found.From, found.Type, AddressOf(settings, tag));
        }
        catch (Exception)
        {
            // Нет запаса или файл не читается — «—», а не выдуманное.
        }

        return null;
    }

    // ---- Питание карточек -----------------------------------------------------------------------

    private async void OnVpnPower(object sender, RoutedEventArgs e)
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);
        bool on = ((ToggleButton)sender).IsChecked == true;
        var mode = WorkModes.Of(settings.Engines);

        // Выключить VPN — остаться на десинке; включить — к десинку добавляется туннель (гибрид).
        await SetModeAsync(sender, on
            ? mode is WorkMode.Desync or WorkMode.Route ? WorkMode.Route : WorkMode.Tunnel
            : WorkMode.Desync, "кнопка VPN на «Обзоре»");
    }

    private async void OnDesyncPower(object sender, RoutedEventArgs e)
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);
        bool on = ((ToggleButton)sender).IsChecked == true;
        var mode = WorkModes.Of(settings.Engines);

        // Без подписки и WARP туннеля нет: выключить десинк — значит выключить обход, а не звать в VPN.
        if (!on && !_powerBusy && !WorkModes.CanChoose(settings, WorkMode.Tunnel))
        {
            _powerBusy = true;

            try
            {
                await EngineControl.StopAsync("кнопка «Десинк» на «Обзоре»", CancellationToken.None);
            }
            catch (Exception ex)
            {
                ShowProblem("Выключить не удалось: " + ex.GetBaseException().Message);
            }
            finally
            {
                _powerBusy = false;
            }

            Update();
            return;
        }

        // Выключить десинк — остаться на туннеле; включить — к туннелю добавляется десинк (гибрид).
        await SetModeAsync(sender, on
            ? mode is WorkMode.Tunnel or WorkMode.Route ? WorkMode.Route : WorkMode.Desync
            : WorkMode.Tunnel, "кнопка «Десинк» на «Обзоре»");
    }

    /// <summary>Режим работы кнопкой карточки: тот же путь, что у кнопки обхода в меню (EngineControl).</summary>
    private async Task SetModeAsync(object sender, WorkMode target, string who)
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        // Второй щелчок, пока первый ещё меняет режим, — не второй перезапуск движков.
        if (_powerBusy)
        {
            ((ToggleButton)sender).IsChecked = !((ToggleButton)sender).IsChecked;
            return;
        }

        if (!WorkModes.CanChoose(settings, target))
        {
            ((ToggleButton)sender).IsChecked = !((ToggleButton)sender).IsChecked;
            ShowProblem("Для VPN нужна подписка или WARP — вкладка VPN.");
            return;
        }

        _powerBusy = true;
        _building = true;
        Pulse();

        EngineOutcome outcome;

        try
        {
            // Режим уже тот, а движки стоят — кнопка должна их запустить; смена режима сама перезапускает или запускает.
            outcome = WorkModes.Of(settings.Engines) == target && !EngineControl.IsRunning
                ? await EngineControl.StartAsync(who, CancellationToken.None)
                : await EngineControl.ChooseModeAsync(target, who, CancellationToken.None);
        }
        catch (Exception ex)
        {
            outcome = new(false, "Переключить не удалось: " + ex.GetBaseException().Message);
        }
        finally
        {
            _building = false;
            _powerBusy = false;
        }

        if (!outcome.Ok)
        {
            Pulse();
            ShowProblem(outcome.Message);
            Update();
            return;
        }

        Problem.Visibility = Visibility.Collapsed;
        BeginStarting();
    }

    private async void OnTgPower(object sender, RoutedEventArgs e)
    {
        var toggle = (ToggleButton)sender;
        bool on = toggle.IsChecked == true;
        toggle.IsEnabled = false;

        try
        {
            TgWsProxy.Switch(AppSettings.Load(AppSettings.DefaultPath), on).Save(AppSettings.DefaultPath);

            // Перезапуск не удался — настройка и кнопка возвращаются: иначе «включено» при стоящем прокси.
            if (await EngineControl.ApplyTelegramProxyAsync("кнопка TG Proxy на «Обзоре»") is { Ok: false } failed)
            {
                TgWsProxy.Switch(AppSettings.Load(AppSettings.DefaultPath), !on).Save(AppSettings.DefaultPath);
                toggle.IsChecked = !on;
                ShowProblem("Не применилось: " + failed.Message);
            }
        }
        catch (Exception ex)
        {
            toggle.IsChecked = !on;
            ShowProblem("Не записалось: " + ex.GetBaseException().Message);
        }
        finally
        {
            toggle.IsEnabled = true;
        }
    }

    private void OnTgAlways(object sender, RoutedEventArgs e) =>
        SaveTg(((ToggleButton)sender).IsChecked == true, (s, on) => s with { TelegramProxyAlways = on }, sync: true);

    private void OnTgAuto(object sender, RoutedEventArgs e) =>
        SaveTg(((ToggleButton)sender).IsChecked == true, (s, on) => s with { TelegramProxyAuto = on }, sync: false);

    private void SaveTg(bool on, Func<AppSettings, bool, AppSettings> change, bool sync)
    {
        try
        {
            change(AppSettings.Load(AppSettings.DefaultPath), on).Save(AppSettings.DefaultPath);

            // Пока движки работают, прокси держат они при любой настройке; окно поднимает свой, только когда движков нет.
            if (sync)
                EngineControl.SyncTelegramProxy();
        }
        catch (Exception ex)
        {
            ShowProblem("Не записалось: " + ex.GetBaseException().Message);
            Update();
        }
    }

    /// <summary>Адрес прокси: клик копирует ссылку для Telegram (tg://).</summary>
    private void OnTgAddress(object sender, RoutedEventArgs e)
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        if (!TgWsProxy.IsSecret(settings.TelegramProxySecret))
        {
            (Window.GetWindow(this) as MainWindow ?? _host)?.Notify("Сначала включите TG Proxy");
            return;
        }

        try
        {
            Clipboard.SetText(TgWsProxy.Link(settings.TelegramProxyPort, settings.TelegramProxySecret!));
            (Window.GetWindow(this) as MainWindow ?? _host)?.Notify("Ссылка для Telegram скопирована");
        }
        catch (Exception)
        {
            ShowProblem("Буфер обмена занят — повторите.");
        }
    }

    // ---- Десинк ---------------------------------------------------------------------------------

    /// <summary>Game Filter: та же настройка, что на странице «Десинк».</summary>
    private void OnGameFilter(object sender, RoutedEventArgs e)
    {
        bool on = ((ToggleButton)sender).IsChecked == true;

        try
        {
            (AppSettings.Load(AppSettings.DefaultPath) with { GameFilter = on }).Save(AppSettings.DefaultPath);
            this.Offer(on ? "Game filter включён" : "Game filter выключен");
        }
        catch (Exception ex)
        {
            ((ToggleButton)sender).IsChecked = !on;
            ShowProblem("Выбор не записался: " + ex.GetBaseException().Message);
        }
    }

    /// <summary>Перехват десинка: «Лишь сайты», «Как в пресете», «Всё» — настройка <see cref="AppSettings.Capture"/>.</summary>
    private void OnCaptureMenu(object sender, RoutedEventArgs e)
    {
        var menu = MenuFor(CaptureDrop);
        var chosen = AppSettings.Load(AppSettings.DefaultPath).Capture;

        foreach (var width in new[] { CaptureWidth.Sites, CaptureWidth.Preset, CaptureWidth.All })
        {
            var item = Entry(CaptureName(width), width == chosen);
            item.Click += (_, _) => ChooseCapture(width);
            menu.Items.Add(item);
        }

        menu.IsOpen = true;
    }

    private void ChooseCapture(CaptureWidth width)
    {
        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);

            if (settings.Capture == width)
                return;

            (settings with { Capture = width }).Save(AppSettings.DefaultPath);
            CaptureDrop.Content = CaptureName(width);
            this.Offer($"Перехват: {PresetCapture.Word(width)}");
        }
        catch (Exception ex)
        {
            ShowProblem("Выбор не записался: " + ex.GetBaseException().Message);
        }
    }

    /// <summary>«Пресет» — окно с поиском; порядок и запись те же, что в «Десинке» (PresetName).</summary>
    private void OnPresetMenu(object sender, RoutedEventArgs e)
    {
        var window = new PresetPickerWindow { Owner = Window.GetWindow(this) };

        if (window.ShowDialogDimmed() == true && window.Chosen is { } name)
            ChoosePreset(name);
    }

    private void ChoosePreset(string name)
    {
        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);

            if (string.Equals(settings.PresetName, name, StringComparison.OrdinalIgnoreCase))
                return;

            (settings with { PresetName = name }).Save(AppSettings.DefaultPath);
            PresetDrop.Content = name;
            this.Offer($"Пресет: {name}");
        }
        catch (Exception ex)
        {
            ShowProblem("Выбор не записался: " + ex.GetBaseException().Message);
        }
    }

    // ---- Сервер ---------------------------------------------------------------------------------

    /// <summary>
    /// Выбор сервера в окне с поиском: только избранные. Остальные — на странице VPN.
    /// Смена идёт на ходу (<see cref="EngineControl.SwitchExitAsync"/>), а не получилось — предлагается перезапуск.
    /// </summary>
    private async void OnServerMenu(object sender, RoutedEventArgs e)
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        // При WARP выбирать нечего: выход — он; настройки — на странице VPN.
        if (settings.WarpEnabled)
        {
            Open("vpn");
            return;
        }

        var faint = (Brush)FindResource("Faint");
        var items = new List<PickItem>();

        // Только избранные (владелец 08.12): все серверы — на вкладке VPN, недавние сюда больше не подмешиваются.
        var tags = settings.FavoriteServers.ToList();

        foreach (var tag in tags.Where(tag => !IsGroup(tag)).Distinct(StringComparer.Ordinal))
        {
            var name = TunnelStatus.NameOf(tag);

            items.Add(new PickItem
            {
                Tag = tag,
                Name = name,
                Haystack = $"{name} {tag}",
                Mark = name.Length > 0 ? name[..1].ToUpperInvariant() : string.Empty,
                PingBrush = faint,
                Favorite = settings.FavoriteServers.Contains(tag, StringComparer.Ordinal),
            });
        }

        var window = new ServerPickerWindow(items, ToggleFavorite,
            "Здесь только избранные серверы, а их пока нет. Откройте вкладку «VPN» и нажмите звёздочку ☆ "
            + "у сервера в подписке — он появится здесь, и выбирать его можно будет прямо с «Обзора».")
        {
            Owner = Window.GetWindow(this),
        };

        // Сервер выбирает человек (автоподбора нет): пустой выбор — не действие.
        if (window.ShowDialogDimmed() == true && window.ChosenTag is { } chosen)
            await ChooseServerAsync(chosen);
    }

    /// <summary>Избранное: кладёт сервер или убирает; вернёт новое состояние, <c>null</c> — сбой записи.</summary>
    private bool? ToggleFavorite(string tag)
    {
        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);
            var list = settings.FavoriteServers.ToList();
            bool removed = list.Remove(tag);

            if (!removed)
                list.Add(tag);

            (settings with { FavoriteServers = list }).Save(AppSettings.DefaultPath);
            return !removed;
        }
        catch (Exception ex)
        {
            ShowProblem("Не записалось: " + ex.GetBaseException().Message);
            return null;
        }
    }

    private async Task ChooseServerAsync(string tag)
    {
        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);

            if (VpnConnection.Shared.Changing || settings.PreferredServer == tag && _exit == tag)
                return;

            (settings with { PreferredServer = tag }).Save(AppSettings.DefaultPath);
            ServerDrop.Content = ShortName(tag, SubscriptionNames());
            if (EngineControl.IsRunning) VpnExit.Text = "Переключение…";

            // Движки идут — сервер меняется без перезапуска; нет — применится при запуске.
            if (EngineControl.IsRunning && !await EngineControl.SwitchExitAsync(tag))
                this.Offer($"Выбран сервер «{TunnelStatus.NameOf(tag)}»");

            _pingAt = DateTimeOffset.MinValue;
            Update();
        }
        catch (Exception ex)
        {
            ShowProblem("Выбор не записался: " + ex.GetBaseException().Message);
        }
    }

    // ---- Меню -----------------------------------------------------------------------------------

    private static ContextMenu MenuFor(FrameworkElement target) =>
        new() { PlacementTarget = target, Placement = PlacementMode.Bottom };

    /// <summary>Пункт меню; выбранный отмечен галкой акцентом.</summary>
    private MenuItem Entry(string header, bool chosen)
    {
        var item = new MenuItem { Header = header };

        if (chosen)
            item.Icon = new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), Foreground = (Brush)FindResource("Accent") };

        return item;
    }
}
