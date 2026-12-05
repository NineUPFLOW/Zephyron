using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Zephyron.Core;
using Zephyron.Core.Connections;
using Zephyron.Core.Rules;
using Zephyron.Proxy;
using Zephyron.Supervisor;

namespace Zephyron.Gui.Views;

/// <summary>Одно замеченное соединение — строка таблицы.</summary>
public sealed record WatchRow(
    string Time,
    string Mode,
    string CertaintyHint,
    string Process,
    string Endpoint,
    string Rule,
    WatchEntry Entry)
{
    /// <summary>Имя строки для экранного диктора и UI Automation (иначе — служебная запись типа).</summary>
    public override string ToString() => Endpoint;

    /// <summary>Цвет плашки «Куда идёт»: через VPN — акцент, десинк — жёлтая, напрямую — нейтральная.</summary>
    public string? RouteTag => Entry.Mode switch
    {
        WatchRoute.Proxy => "acc",
        WatchRoute.Desync => "warn",
        _ => null,
    };

    /// <summary>Время без долей секунды.</summary>
    public string Clock => Time.Length >= 8 ? Time[..8] : Time;

    /// <summary>Сайт для значка: имя без поддоменов; у соединения без имени — пусто (буква).</summary>
    public string LogoHost => Entry.Host is { } host ? WatchEntry.SiteOf(host) : string.Empty;
}

/// <summary>
/// Показывает соединения по мере появления и правило, применённое к каждому.
/// </summary>
/// <remarks>
/// <para>
/// Отвечает на вопрос, на который не отвечает ничто другое: «почему это пошло
/// не туда». Маршруты показывают, как правила <i>записаны</i>, проверка
/// блокировок — что закрыто снаружи, а здесь видно, какое правило досталось
/// настоящему соединению настоящей программы.
/// </para>
/// <para>
/// Не перенаправляет ничего и ни на что не влияет: события только читаются.
/// Источник — события ядра (ETW), сеанс — <see cref="ConnectionWatch"/>, общий
/// с <c>zy watch</c>; каждое соединение пишется в <c>runtime\watch.log</c>.
/// </para>
/// </remarks>
public partial class WatchView : UserControl
{
    /// <summary>
    /// Сколько строк рисовать.
    /// </summary>
    /// <remarks>
    /// Тысячи строк окно не потянет: браузер с десятком вкладок даёт сотни соединений в минуту.
    /// </remarks>
    private const int Limit = 400;

    /// <summary>
    /// Как часто переносить накопленное в таблицу.
    /// </summary>
    /// <remarks>
    /// Пачками, а не по событию: вставка каждого поодиночке заставляет WPF
    /// пересчитывать разметку столько же раз — окно начинает заикаться ровно
    /// тогда, когда на него смотрят.
    /// </remarks>
    private static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Сколько строк помнить для отбора.
    /// </summary>
    /// <remarks>
    /// Больше, чем рисуется: браузер вытесняет из четырёхсот последних строк
    /// всё остальное за минуту, и отбор по редкой программе иначе находил
    /// бы пустоту.
    /// </remarks>
    private const int StoreLimit = 5000;

    // Сеанс и накопленное — статические: раздел создаётся заново при каждом заходе,
    // а уход с вкладки наблюдение не останавливает. Останавливают кнопка и выход из программы.

    /// <summary>Замок над запомненным: его пишет фоновое чтение, читает раздел.</summary>
    private static readonly object Gate = new();

    /// <summary>Запомненные строки, старые первыми.</summary>
    private static readonly List<WatchRow> _store = [];

    /// <summary>Пришедшее с последней перерисовки — пока раздел открыт.</summary>
    private static readonly List<WatchRow> _pending = [];

    /// <summary>Сайты, замеченные с последней очистки, — для счётчика «сайтов».</summary>
    private static readonly HashSet<string> _sites = new(StringComparer.OrdinalIgnoreCase);

    // Отбор показа; в журнал соединение уходит всякое. Локальные и служебные соединения
    // (домашняя сеть, мультикаст, сам движок) в таблице не показываются никогда.
    private static string? _process;
    private static WatchRoute? _route;
    private static string _search = string.Empty;

    private static CancellationTokenSource? _work;
    private static ConnectionWatch? _watch;

    /// <summary>Счёт сеанса на миг «Очистить»: таблица считает с нуля, журнал — нет.</summary>
    private static long _totalBase;
    private static long _matchedBase;

    /// <summary>Открытый раздел; <c>null</c> — наблюдение идёт без него.</summary>
    private static WatchView? _open;

    /// <summary>Последнее, что сказать без сеанса: почему не началось или прервалось.</summary>
    private static string? _note;

    private static bool _exitHooked;

    private readonly ObservableCollection<WatchRow> _rows = [];
    private readonly DispatcherTimer _flush = new() { Interval = FlushInterval };

    /// <summary>Проверка сайта из меню строки — одна за раз.</summary>
    private CancellationTokenSource? _probe;

    /// <summary>В узком окне поиск уходит под отбор, чтобы они не наезжали друг на друга.</summary>
    private void OnFilterSize(object sender, SizeChangedEventArgs e)
    {
        bool below = e.NewSize.Width < 600;
        Grid.SetRow(Search, below ? 1 : 0);
        Grid.SetColumn(Search, below ? 0 : 1);
        Grid.SetColumnSpan(Search, below ? 3 : 1);
        Search.Margin = below ? new Thickness(0, 8, 0, 0) : new Thickness(10, 0, 0, 0);
    }

    public WatchView()
    {
        InitializeComponent();

        Rows.ItemsSource = _rows;
        _flush.Tick += (_, _) =>
        {
            // Ушедший раздел гасит свой таймер: включённый таймер держал бы его навсегда.
            if (IsLoaded)
                Flush();
            else
                _flush.Stop();
        };

        Loaded += (_, _) =>
        {
            lock (Gate)
                _open = this;

            Search.Text = _search;
            ShowFilters();
            Refill();
            ShowCounters();

            ShowPower(_watch is not null);
            Say(_watch is null ? _note : AutoNote());

            _flush.Start();
        };

        // Уход с вкладки сеанс не трогает: раздел только перестаёт рисовать.
        Unloaded += (_, _) =>
        {
            _flush.Stop();
            _probe?.Cancel();

            lock (Gate)
            {
                if (_open == this)
                    _open = null;

                _pending.Clear();
            }
        };
    }

    private void Say(string? text)
    {
        Status.Text = text ?? string.Empty;
        Status.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowPower(bool running) => PowerButton.Content = running ? "Остановить" : "Запустить";

    private async void OnPower(object sender, RoutedEventArgs e)
    {
        // Запуск уже идёт — нажатие ничего не меняет, и пометку автозапуска трогать нельзя.
        if (_starting)
            return;

        // Нажатое человеком — его: остановка по выходу программы такой сеанс не тронет.
        _auto = null;

        if (_watch is not null)
        {
            StopSession();
            ShowPower(false);
            ShowCounters();
            return;
        }

        // Правила со всеми списками читаются в фоне: прямо из кнопки это стоило
        // потоку окна те же 0,54–0,64 с, что при запуске окна (StartSessionAsync).
        PowerButton.IsEnabled = false;
        bool started;

        try
        {
            started = await StartSessionAsync();
        }
        catch (Exception ex)
        {
            started = false;
            _note = ex.GetBaseException().Message;
        }
        finally
        {
            PowerButton.IsEnabled = true;
        }

        if (!started || _watch is not { } watch)
        {
            Say(_note);
            return;
        }

        ShowPower(true);
        Say(null);
        PowerButton.ToolTip = $"Правил {watch.RuleCount}, режим «{watch.Mode}». Журнал — {ConnectionWatch.DefaultJournal}.";
    }

    /// <summary>Наблюдение начинается в фоне.</summary>
    private static bool _starting;

    /// <summary>
    /// Программа, чей запуск начал сеанс (<see cref="AutoFillWatch"/>); <c>null</c> —
    /// сеанс начал человек кнопкой или его нет.
    /// </summary>
    /// <remarks>
    /// Наблюдение начинало окно ради автопополнения маршрутов программы, и в разделе об этом
    /// не было ни слова. Теперь начатое программой так и подписано и с её
    /// выходом останавливается; начатое человеком — нет.
    /// </remarks>
    private static string? _auto;

    private static bool _toldNoAdmin;
    private static readonly HashSet<string> _toldFailed = new(StringComparer.OrdinalIgnoreCase);

    private static string? AutoNote() => _auto is { } program
        ? $"Начато само: запущена {program}, у её маршрута включено автопополнение. Остановится через полминуты после её выхода."
        : null;

    /// <summary>Начинает наблюдение ради запущенной программы — если его ещё нет.</summary>
    /// <remarks>Идущий сеанс человека остаётся его: остановка по выходу программы его не тронет.</remarks>
    internal static async Task StartForProgramAsync(string program)
    {
        if (_watch is not null || _starting)
            return;

        // Без прав администратора сеанс ETW не начнётся: не пытаться при каждом запуске игры и не сыпать
        // в «Последние события» длинной английской ошибкой — сказать один раз и понятно (отчёт 06.12).
        if (!new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
        {
            if (!_toldNoAdmin)
                Journal.Write("маршрут программы", "автопополнение маршрутов программ не работает: Zephyron запущен без прав администратора. Перезапустите его от имени администратора.");

            _toldNoAdmin = true;
            return;
        }

        _auto = program;

        if (!await StartSessionAsync())
        {
            _auto = null;

            // Один раз на программу за сеанс окна: игра перезапускается часто, а причина та же.
            if (_toldFailed.Add(program))
                Journal.Write("маршрут программы", $"запущена {program}, а наблюдение для автопополнения не началось: {_note}");

            return;
        }

        Journal.Write("маршрут программы", $"запущена {program} — наблюдение начато для автопополнения");

        if (_open is { } open)
            _ = open.Dispatcher.BeginInvoke(() => open.Say(AutoNote()));
    }

    /// <summary>Останавливает наблюдение, начатое ради программы, — она закрылась.</summary>
    internal static void StopForProgram()
    {
        if (_auto is not { } program || _watch is null)
        {
            _auto = null;
            return;
        }

        _auto = null;
        StopSession();
        Journal.Write("маршрут программы", $"{program} закрыта — наблюдение для автопополнения остановлено");

        if (_open is { } open)
        {
            open.Dispatcher.BeginInvoke(() =>
            {
                open.ShowPower(false);
                open.ShowCounters();
                open.Say($"Остановлено само: {program} закрыта. Начать вручную — кнопкой «Запустить».");
            });
        }
    }

    /// <summary>
    /// Начинает наблюдение, если оно ещё не идёт, — и без открытого раздела;
    /// правила и сессия ETW — в фоне.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Нужно автопополнению маршрутов программ: оно видит соединения
    /// только через наблюдение, и ждать, пока человек нажмёт «Запустить»,
    /// значило бы молча не пополнять.
    /// </para>
    /// <para>
    /// В фоне — потому что ConnectionWatch.Start читает правила со всеми
    /// списками, и в потоке окна это стоило 0,54–0,64 с замирания «Главной»
    /// на каждом запуске.
    /// </para>
    /// </remarks>
    /// <returns><c>false</c> — не началось; причина в <see cref="_note"/>.</returns>
    internal static async Task<bool> StartSessionAsync()
    {
        if (_watch is not null || _starting)
            return true;

        _starting = true;

        try
        {
            // Прежний сеанс гасится в фоне (StopSession) — имя сессии ETW одно
            // на машину, и новый ждёт, пока старый уйдёт.
            var stopping = _stopping;
            var watch = await Task.Run(async () =>
            {
                await stopping;
                return Create();
            });
            Begin(watch);
            return true;
        }
        catch (Exception ex)
        {
            Failed(ex);
            return false;
        }
        finally
        {
            _starting = false;
        }
    }

    /// <summary>
    /// Тот же сеанс, что у zy watch (ConnectionWatch): те же правила, что у сборки
    /// конфига, и тот же журнал наблюдения.
    /// </summary>
    private static ConnectionWatch Create() =>
        ConnectionWatch.Start(
            AppSettings.Load(AppSettings.DefaultPath),
            ConnectionWatch.DefaultJournal,
            new ProgramRouteLearner(AppSettings.DefaultPath,
                games: () => AutoFillWatch.LearnedGames(AppSettings.Load(AppSettings.DefaultPath))));

    private static void Failed(Exception ex)
    {
        StopSession();

        _note = "Запустить не удалось: " + ex.GetBaseException().Message
            + ". Сессия ETW требует прав администратора — окно их запрашивает при запуске.";
    }

    /// <summary>Сеанс создан — дальше всё в потоке окна.</summary>
    private static void Begin(ConnectionWatch watch)
    {
        _watch = watch;
        _watch.Learned += ProgramRouteNotice.Learned;
        _totalBase = 0;
        _matchedBase = 0;
        _note = null;

        // Сессия ETW переживает процесс: выход из программы обязан её
        // остановить, раз раздел этого больше не делает.
        if (!_exitHooked && Application.Current is { } app)
        {
            app.Exit += (_, _) => StopSession(wait: true);
            _exitHooked = true;
        }

        _work = new CancellationTokenSource();

        // Task.Run, а не прямой вызов: Begin идёт в потоке окна, и await внутри
        // чтения возвращался бы туда же — на каждое соединение решение правил,
        // строка журнала наблюдения (запись на диск) и пополнение списков
        // программ шли в потоке окна. Всё, что чтение трогает, — под замком
        // Gate или через диспетчер.
        var token = _work.Token;
        _ = Task.Run(() => ReadAsync(watch, token));
        if (_open is { } open)
            open.Dispatcher.BeginInvoke(() => open.ShowPower(true));
    }

    /// <summary>
    /// Читает соединения и запоминает готовые строки — и без открытого раздела.
    /// </summary>
    /// <remarks>
    /// В фоне, а не при показе: решение правил разворачивает списки доменов,
    /// и в потоке разметки это подвешивало бы окно на каждой строке.
    /// </remarks>
    private static async Task ReadAsync(ConnectionWatch watch, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var entry in watch.ReadAsync(cancellationToken))
            {
                var row = Row(entry);

                lock (Gate)
                {
                    _store.Add(row);

                    if (entry.Mode is not (WatchRoute.Local or WatchRoute.Engine) && entry.Host is { } host)
                        _sites.Add(WatchEntry.SiteOf(host));

                    // Срезается пачкой, а не по строке: сдвиг пятитысячного
                    // списка на каждое соединение — лишняя работа.
                    if (_store.Count > StoreLimit + StoreLimit / 10)
                        _store.RemoveRange(0, _store.Count - StoreLimit);

                    if (_open is not null)
                        _pending.Add(row);
                }
            }

            // Поток кончился без нашей остановки — сессию погасили снаружи:
            // имя сессии одно на машину, и zy watch --force её забирает.
            if (!cancellationToken.IsCancellationRequested)
                Interrupted("сессию забрал zy watch --force или остановила система");
        }
        catch (OperationCanceledException)
        {
            // Обычная остановка.
        }
        catch (Exception ex)
        {
            Interrupted(ex.GetBaseException().Message);
        }
    }

    private static WatchRow Row(WatchEntry entry) => new(
        entry.Time.ToLocalTime().ToString("HH:mm:ss.fff"),
        entry.ModeWord,
        entry.IsBypass
            ? "Мимо туннеля: правило ведёт в VPN, но имя разрешено в настоящий адрес (его ответил чужой DNS-клиент, а не движок), "
                + "а выборочный TUN такие адреса не забирает. Отключите сторонний DNS-клиент или используйте наш DNS."
            : entry.Certain
            ? "Известно точно: подставной адрес движка, сам движок или домашняя сеть"
            : "Так решили бы правила, движок не спрашивали",
        entry.Process,
        // Кириллическое имя приходит punycode — показываем так, как его пишут люди.
        entry.Host is { } host ? entry.Endpoint.Replace(host, DomainInput.Display(host), StringComparison.Ordinal) : entry.Endpoint,
        entry.RuleShown,
        entry);

    private static void Interrupted(string why) =>
        Application.Current?.Dispatcher.Invoke(() =>
        {
            StopSession();
            _note = "Запись прервалась: " + why + ".";

            if (_open is { } view)
            {
                view.ShowPower(false);
                view.Say(_note);
                view.ShowCounters();
            }
        });

    /// <summary>Переносит накопленное в таблицу одной пачкой.</summary>
    private void Flush()
    {
        List<WatchRow> batch;

        lock (Gate)
        {
            batch = [.. _pending];
            _pending.Clear();
        }

        // Новое сверху: живой список смотрят ради последнего события.
        foreach (var row in batch)
        {
            if (Shows(row))
                _rows.Insert(0, row);
        }

        while (_rows.Count > Limit)
            _rows.RemoveAt(_rows.Count - 1);

        EmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowCounters();
    }

    /// <summary>Проходит ли строка нынешний отбор.</summary>
    private static bool Shows(WatchRow row)
    {
        var e = row.Entry;

        if (e.Mode is WatchRoute.Local or WatchRoute.Engine)
            return false;

        if (_process is not null && !string.Equals(e.Process, _process, StringComparison.OrdinalIgnoreCase))
            return false;

        if (_route is { } route && e.Mode != route)
            return false;

        return _search.Length == 0
            || e.Process.Contains(_search, StringComparison.OrdinalIgnoreCase)
            || e.Endpoint.Contains(_search, StringComparison.OrdinalIgnoreCase)
            || e.Address.Contains(_search, StringComparison.OrdinalIgnoreCase)
            || e.RuleShown.Contains(_search, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Таблица заново из запомненного — после смены отбора.</summary>
    private void Refill()
    {
        List<WatchRow> shown;

        lock (Gate)
        {
            shown = [.. Enumerable.Range(0, _store.Count).Select(i => _store[_store.Count - 1 - i]).Where(Shows).Take(Limit)];
            _pending.Clear();
        }

        _rows.Clear();

        foreach (var row in shown)
            _rows.Add(row);

        EmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Отбор показа в элементах: вид пути, программа.</summary>
    private void ShowFilters()
    {
        (_route switch
        {
            WatchRoute.Proxy => RouteProxy,
            WatchRoute.Desync => RouteDesync,
            WatchRoute.Direct => RouteDirect,
            _ => RouteAll,
        }).IsChecked = true;

        ProcessChip.Visibility = _process is null ? Visibility.Collapsed : Visibility.Visible;
        ProcessChip.Content = $"Только {_process} ✕";
    }

    private void OnRoute(object sender, RoutedEventArgs e)
    {
        _route = sender == RouteProxy ? WatchRoute.Proxy
            : sender == RouteDesync ? WatchRoute.Desync
            : sender == RouteDirect ? WatchRoute.Direct
            : null;

        Refill();
    }

    private void OnProcessClear(object sender, RoutedEventArgs e) => Filter(() => _process = null);

    private void Filter(Action change)
    {
        change();
        ShowFilters();
        Refill();
    }

    private void OnSearch(object sender, TextChangedEventArgs e)
    {
        var text = Search.Text.Trim();

        if (text == _search)
            return;

        _search = text;
        Refill();
    }

    /// <summary>Три счётчика: соединений, сайтов и идущих по вашим маршрутам.</summary>
    private void ShowCounters()
    {
        if (_watch is { } watch)
        {
            TotalText.Text = (watch.Total - _totalBase).ToString("N0");
            MatchedText.Text = (watch.Matched - _matchedBase).ToString("N0");
        }
        else
        {
            TotalText.Text = "0";
            MatchedText.Text = "0";
        }

        lock (Gate)
            SitesText.Text = _sites.Count.ToString("N0");
    }

    private static ContextMenu Menu(UIElement target) => new()
    {
        PlacementTarget = target,
        Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
    };

    private static MenuItem MenuEntry(string text, Action act)
    {
        var item = new MenuItem { Header = text };
        item.Click += (_, _) => act();

        return item;
    }

    /// <summary>
    /// Меню строки: от соединения к разбору в один щелчок.
    /// </summary>
    private void OnRowMenu(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: WatchRow row } button)
            return;

        var entry = row.Entry;
        var target = entry.Host ?? entry.Ip;
        var menu = Menu(button);

        menu.Items.Add(MenuEntry("Почему так решено", () => _ = WhyAsync(target)));
        menu.Items.Add(MenuEntry(entry.Host is null ? "Проверить адрес" : "Проверить сайт", () => _ = CheckAsync(entry)));

        if (entry.Rule != WatchEntry.FakeRule)
        {
            // В «Маршруты», а не правилом отсюда: там видно, в какой части имя уже
            // лежит, есть выбор маршрута, рецепт и пин. Имени нет ни в одной части —
            // оно встаёт в поиск с «Добавить», адрес — так же, своей подсетью.
            var shown = entry.Host is { } host ? WatchEntry.SiteOf(host) : entry.Ip;

            menu.Items.Add(MenuEntry("Добавить маршрут…", () =>
            {
                RoutesView.PendingReveal = shown;
                (Window.GetWindow(this) as MainWindow)?.Open("routes");
            }));
        }

        menu.Items.Add(MenuEntry("Копировать имя", () => CopyText(entry.Host ?? entry.Ip)));
        menu.Items.Add(MenuEntry("Показать только эту программу", () => Filter(() => _process = entry.Process)));

        menu.IsOpen = true;
    }

    private void CopyText(string text)
    {
        try
        {
            Clipboard.SetText(text);
            Say("Скопировано: " + text);
        }
        catch (Exception)
        {
            // Буфер обмена держит другая программа — бывает, и не наша беда.
            Say("Буфер занят, повторите.");
        }
    }

    private void ShowDetails(string title, string text)
    {
        DetailsTitle.Text = title;
        DetailsText.Text = text;
        Details.Visibility = Visibility.Visible;
    }

    private void OnDetailsClose(object sender, RoutedEventArgs e)
    {
        _probe?.Cancel();
        Details.Visibility = Visibility.Collapsed;
    }

    /// <summary>«Почему так» — то же объяснение, что zy where (RouteWhy).</summary>
    private async Task WhyAsync(string target)
    {
        ShowDetails($"Почему так: {target}", "Смотрю правила, hosts и DNS…");

        try
        {
            var lines = await Task.Run(() => RouteWhy.Explain(target));
            ShowDetails($"Почему так: {target}", string.Join(Environment.NewLine, lines));
        }
        catch (Exception ex)
        {
            ShowDetails($"Почему так: {target}", "Не получилось: " + ex.GetBaseException().Message);
        }
    }

    /// <summary>
    /// «Проверить сайт» — тот же разбор, что строка проверки блокировок.
    /// </summary>
    /// <remarks>
    /// Через туннель — если соединение и ушло в туннель: вердикты про DPI
    /// к такому имени неприменимы (<c>throughTunnel</c>).
    /// </remarks>
    private async Task CheckAsync(WatchEntry entry)
    {
        var target = entry.Host ?? entry.Ip;
        var title = $"Проверка: {target}";

        _probe?.Cancel();
        _probe = new CancellationTokenSource();
        var token = _probe.Token;

        ShowDetails(title, "Проверяю — до полуминуты, если сайт молчит…");

        try
        {
            var report = await BlockCheck.CheckAsync(target, null, token, throughTunnel: entry.Mode == WatchRoute.Proxy);

            var text = report.Describe()
                + (report.Why is { } why ? Environment.NewLine + why : string.Empty)
                + Environment.NewLine
                + $"TCP: {report.Tcp.Describe()} · TLS: {report.Tls.Describe()} · данные: {report.DescribeData()}";

            if (!token.IsCancellationRequested)
                ShowDetails(title, text);
        }
        catch (OperationCanceledException)
        {
            // Закрыли карточку или ушли с вкладки.
        }
        catch (Exception ex)
        {
            ShowDetails(title, "Не получилось: " + ex.GetBaseException().Message);
        }
    }

    /// <summary>Сеанс, который гасится в фоне; следующий ждёт его конца.</summary>
    private static Task _stopping = Task.CompletedTask;

    /// <summary>Останавливает сеанс — кнопкой, с выходом программы или из программы.</summary>
    /// <remarks>
    /// Остановка сессии ETW ждёт поток-насос до 3 с (EtwConnectionSource), и прежде
    /// её ждал поток окна — на кнопке и на выходе игры с автопополнением.
    /// Теперь — в фоне, а до конца ждёт только выход из программы (<paramref name="wait"/>).
    /// </remarks>
    private static void StopSession(bool wait = false)
    {
        _work?.Cancel();
        _work = null;

        if (_watch is { } watch)
        {
            _watch = null;
            var before = _stopping;

            _stopping = Task.Run(async () =>
            {
                try
                {
                    await before;
                    await watch.DisposeAsync();
                }
                catch (Exception ex)
                {
                    Journal.Write("наблюдение", "сеанс не остановился чисто: " + ex.GetBaseException().Message);
                }
            });
        }

        lock (Gate)
            _pending.Clear();

        // Синхронно и до конца: сессия ETW переживает процесс, и брошенная
        // она останется в системе именем Zephyron до перезагрузки.
        if (wait)
            _stopping.Wait(TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// Очистить таблицу и счёт. Отбор остаётся: очистка — чтобы смотреть
    /// выбранное с чистого листа, а не чтобы сбросить выбор.
    /// </summary>
    private void OnClear(object sender, RoutedEventArgs e)
    {
        _rows.Clear();

        lock (Gate)
        {
            _store.Clear();
            _pending.Clear();
            _sites.Clear();
        }

        _totalBase = _watch?.Total ?? 0;
        _matchedBase = _watch?.Matched ?? 0;

        EmptyText.Visibility = Visibility.Visible;
        ShowCounters();
    }
}
