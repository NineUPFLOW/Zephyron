using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Zephyron.Core;
using Zephyron.Core.Connections;
using Zephyron.Core.Diagnostics;
using Zephyron.Core.Rules;
using Zephyron.Core.Services;
using Zephyron.Proxy;
using Zephyron.Subscriptions;
using Zephyron.Supervisor;
using Zephyron.Zapret;

namespace Zephyron.Gui.Views;

/// <summary>Строка одной проверенной цели.</summary>
public sealed record CheckRow(
    string Host,
    string Mark,
    Visibility MarkShown,
    string Tcp,

    /// <summary>Версия, на которой сошлись, либо причина отказа.</summary>
    string Tls,

    string Http,
    string Data,
    string Verdict,
    Brush Color,
    string Why,
    Visibility WhyShown,

    /// <summary>Чем имя выведено из-под десинка; пусто — ничем.</summary>
    string Bypass,
    Visibility BypassShown,

    /// <summary>
    /// Есть ли по этой строке что делать.
    /// </summary>
    /// <remarks>
    /// Берётся у самого отчёта, а не выводится из текста вердикта. Прежде
    /// итог отбирал строки сравнением со словами «доступен» и «нет адреса
    /// у имени», и стоило появиться третьему виду, по которому лечить нечего,
    /// как он попал в раздел «что с этим делать». Так «сторона не даёт наш
    /// TLS» и оказалось среди дел: браузер умеет больше версий, чем наша
    /// проба, и человеку там делать нечего.
    /// </remarks>
    bool Actionable,

    /// <summary>Кнопка «Исправить» (SiteFixer) — у строк, по которым есть что делать.</summary>
    Visibility FixShown = Visibility.Collapsed,

    /// <summary>Чем кончилась починка из этой строки; пусто — не чинили.</summary>
    string FixNote = "",

    /// <summary>Рукопожатие QUIC (HTTP/3); «—» — не спрашивали.</summary>
    string Quic = "—",

    /// <summary>Чья сеть у адреса, с которым встало соединение; пусто — неизвестно.</summary>
    string Owner = "")
{
    /// <summary>Имя строки для экранного диктора и UI Automation (иначе — служебная запись типа).</summary>
    public override string ToString() => Host;

    public Visibility OwnerShown => Owner.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility FixNoteShown => FixNote.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Пока строка чинится, кнопка не нажимается второй раз.</summary>
    public bool FixIdle { get; init; } = true;

    /// <summary>Цвет плашки и фильтр: <c>ok</c> — открывается, <c>bad</c> — закрыто, <c>warn</c> — с оговорками.</summary>
    public string Level { get; init; } = "ok";

    /// <summary>Слово на плашке.</summary>
    public string Label { get; init; } = string.Empty;

    /// <summary>Объяснение простыми словами.</summary>
    public string Plain { get; init; } = string.Empty;

    /// <summary>Подпись кнопки починки.</summary>
    public string Action => "Исправить";
}

/// <summary>Раздел итога под таблицей.</summary>
public sealed record SectionRow(string Title, string Body, Brush Color)
{
    /// <summary>Имя строки для экранного диктора и UI Automation (иначе — служебная запись типа).</summary>
    public override string ToString() => Title;
}

/// <summary>Вид вердикта над списком: сколько таких и выбран ли он фильтром (рамка его цвета).</summary>
public sealed record SummaryChip(string Title, int Count, Brush Color, Brush? Edge)
{
    /// <summary>Имя строки для экранного диктора и UI Automation (иначе — служебная запись типа).</summary>
    public override string ToString() => $"{Title}: {Count}";
}

/// <summary>
/// Проверка блокировок: что закрыто и чем лечится.
/// </summary>
/// <remarks>
/// <para>
/// Главное, что отличает нас от клиента VPN, и потому показано целиком —
/// таблицей с колонками, а не зелёной галочкой. Каждое утверждение здесь
/// выводится из замера, который виден рядом.
/// </para>
/// <para>
/// Считает <see cref="BlockCheck"/> из библиотеки, тот же, что у консоли.
/// Расходится только показ: там строки печатаются по мере готовности,
/// здесь заполняется таблица.
/// </para>
/// </remarks>
public partial class CheckView : UserControl
{
    /// <summary>Сколько проб держать в воздухе.</summary>
    /// <remarks>
    /// <para>
    /// Было четыре: при восьми проверка топила сама себя — последняя проба
    /// каждой цели тянула до четверти мегабайта, и восемь таких закачек разом
    /// съедали полосу, в которой соседи ждали ответа свои четыре секунды.
    /// Так было до 20.09, пока проба просила страницы без сжатия.
    /// </para>
    /// <para>
    /// Со сжатием (ReadBodyAsync) страницы мелкие, и время уходит не на полосу,
    /// а на ожидание молчащих. Замер 19.10 у владельца, 166 имён тем же кодом,
    /// движки подняты: по четыре — 82 с, по восемь — 48 и 43 с; вердикты по
    /// закрытым те же 14 имён во всех трёх прогонах, разошлись лишь
    /// cdn.bsky.app (его CDN и так чередует адреса) и botstop.com («сторона
    /// не даёт наш TLS», в итог не идёт).
    /// </para>
    /// </remarks>
    private const int Parallelism = 8;

    /// <summary>
    /// Строки и ход проверки живут дольше самого раздела.
    /// </summary>
    /// <remarks>
    /// Раздел пересоздаётся при каждом переходе по меню — иначе он показывал бы
    /// снимок прошлого захода. Но проверка идёт минуты, и обрывать её оттого,
    /// что человек заглянул в журнал, значит выбросить всю работу и заставить
    /// начать заново. Поэтому набранное и признак «идёт» общие, а раздел
    /// к ним подключается.
    /// </remarks>
    private static readonly ObservableCollection<CheckRow> Collected = [];

    /// <summary>
    /// Имена без адреса — их в таблице не показываем.
    /// </summary>
    /// <remarks>
    /// Считаются отдельно и называются под таблицей: пропустить строку молча
    /// хуже, чем показать бесполезную. Человек должен видеть, что имя
    /// проверялось и почему о нём нечего сказать.
    /// </remarks>
    private static readonly List<string> _markers = [];

    /// <summary>
    /// Сами отчёты, а не строки таблицы.
    /// </summary>
    /// <remarks>
    /// Строка таблицы несёт вердикт словами, и разбирать её обратно, чтобы
    /// узнать вид блокировки, значило бы сверять текст — ровно то, на чём
    /// итог уже однажды разошёлся с консолью. Разделы, которым нужен вид,
    /// берут его у отчёта.
    /// </remarks>
    private static readonly List<TargetReport> _reports = [];

    /// <summary>Длина журнала движка на начало прогона.</summary>
    private static long _logMark;

    /// <summary>Обстановка замера: через что ходим и куда выходим.</summary>
    private static SectionRow? _setupRow;

    /// <summary>Она же, но всегда чем-то заполненная — для показа.</summary>
    private SectionRow _setup => _setupRow ?? new SectionRow(
        "Условия замера не определены",
        "Не удалось выяснить, через что шёл замер.",
        (Brush)FindResource("Muted"));

    /// <summary>Состояние туннеля на момент прогона.</summary>
    private static TunnelState _tunnel = TunnelState.Unknown;

    /// <summary>
    /// Секции действующего пресета, разобранные один раз на прогон.
    /// </summary>
    /// <remarks>
    /// Собираются заранее, а не на каждую строку: сборка открывает каждый
    /// список, на который ссылается пресет, а их дюжина на дюжину файлов.
    /// Делать это по сто двадцать раз значило бы прочитать одно и то же
    /// полторы тысячи раз за прогон.
    /// </remarks>
    private static PresetZones? _zones;

    private static CancellationTokenSource? _work;
    private static bool _running;

    /// <summary>
    /// Раздел, что сейчас на экране; прогон пишет в него, а не в себя.
    /// </summary>
    /// <remarks>
    /// Уход на другую вкладку пересоздаёт раздел, а прогон живёт дальше
    /// и продолжал обновлять тот экземпляр, что его начал, — уже невидимый.
    /// Строки таблицы общие и доходили, а строка состояния и кнопки — нет:
    /// 23.09 после «Прервать» раздел навсегда остался на «Прерываю — жду…»
    /// с обеими кнопками выключенными, хотя прогон давно закончился.
    /// </remarks>
    private static CheckView? _shown;

    /// <summary>Работали ли движки, когда начинался замер на экране.</summary>
    private static bool _measuredWithEngines;

    private CheckView View => _shown ?? this;
    private static IReadOnlyList<SectionRow> _sections = [];
    private static string _status = "Проверка идёт несколько минут: по каждому имени делается четыре пробы, и каждая ждёт ответа.";

    /// <summary>Цель точечной проверки; <c>null</c> — проверяется весь справочник.</summary>
    private static CheckTarget? _target;

    /// <summary>Полная глубина: по два имени с каждой части вместо одного.</summary>
    private static bool _deep;

    private const string QuickScope = "Быстрая";
    private const string FullScope = "Полная";
    private const string ServiceScope = "Один сервис…";

    /// <summary>Набранное рядом с кнопкой: раздел пересоздаётся, а адрес нужен при возврате.</summary>
    private static string _typed = string.Empty;

    /// <summary>Щелчок по имени — «Маршруты» на его части (RoutesView.Reveal).</summary>
    private void OnHostClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not TextBlock { Text: { Length: > 0 } host })
            return;

        // Имя из строки вида «instagram.com [чз]» — без пометки в скобках.
        var name = host.Split(' ', 2)[0];

        RoutesView.PendingReveal = name;
        (Window.GetWindow(this) as MainWindow)?.Open("routes");
        e.Handled = true;
    }

    /// <summary>
    /// «Исправить» из строки — автоподбор на это имя (AutoPickWindow), затем перепроверка.
    /// </summary>
    /// <remarks>
    /// Владелец 28.10: «VPN мы экономим». Подбор идёт от дешёвого к дорогому — напрямую,
    /// десинк пресета, каждый рецепт, пин в hosts — и только если не помогло ничего, VPN
    /// (AutoPick.Best); VPN-проба для имени, открывшегося раньше, не делается вовсе.
    /// Прежде здесь стоял SiteFixer: как есть → напрямую → сразу VPN, без рецептов и пина.
    /// Окно само останавливает движки на замер, пишет с журналом и поднимает их обратно.
    /// </remarks>
    private async void OnFixRow(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not CheckRow row)
            return;

        void Put(CheckRow next)
        {
            int at = Collected.ToList().FindIndex(r => r.Host == row.Host);

            if (at >= 0)
                Collected[at] = next;
        }

        try
        {
            var picker = new AutoPickWindow { Owner = Window.GetWindow(this) };
            picker.PickOnOpen(row.Host);
            picker.ShowDialogDimmed();

            // Закрытие окна без записи не является исправлением. Раньше
            // строка всё равно перепроверялась и показывала «после подбора»,
            // хотя маршрут оставался прежним.
            if (!picker.ChangesWritten)
            {
                Put(row with { FixNote = "Подбор не записал подтверждённый маршрут — настройки не менялись." });
                return;
            }

            Put(row with { FixNote = "Перепроверяю после подбора…", FixIdle = false });

            var settings = AppSettings.Load(AppSettings.DefaultPath);
            var (engine, _) = RuleSetExpander.LoadFor(settings);
            bool tunnelled = EngineControl.IsRunning && settings.NeedsProxy && Proxied(engine, row.Host);

            var report = await BlockCheck.CheckAsync(row.Host, null, CancellationToken.None, tunnelled);
            var chat = ChatGptCheck.Applies(row.Host) ? await ChatGptCheck.RunAsync(CancellationToken.None) : null;
            int at = _reports.FindIndex(r => r.Host == row.Host);

            if (at >= 0)
                _reports[at] = report;

            var updated = WithChat(Row(report, tunnelled, DesyncBypass.None), chat);
            Put(updated with
            {
                FixNote = $"После подбора: {updated.Verdict}"
                    + (EngineControl.IsRunning ? string.Empty : " (движки остановлены — видно сеть без десинка)"),
            });
        }
        catch (Exception ex)
        {
            Put(row with { FixNote = "Перепроверить не вышло: " + ex.GetBaseException().Message });
        }
    }

    /// <summary>Выбранная плашка (<c>ok</c>/<c>bad</c>/<c>warn</c>); <c>null</c> — что не открывается.</summary>
    private static string? _level;

    private static bool Shown(CheckRow row) =>
        _level is not null
            ? row.Level == _level
            // Проверка одного сайта или сервиса: человек спросил про него — ответ показываем целиком.
            : _target is not null || row.Actionable || row.BypassShown == Visibility.Visible;

    private void OnRowsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => ShowSummary();

    private static string Count(string level) => Collected.Count(r => r.Level == level).ToString();

    /// <summary>Плашки с числами, заголовок и пустое место карточки.</summary>
    private void ShowSummary()
    {
        FilterBar.Visibility = Collected.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PillOk.Content = $"открываются · {Count("ok")}";
        PillBad.Content = $"закрыто · {Count("bad")}";
        PillWarn.Content = $"с оговорками · {Count("warn")}";
        PillOk.IsChecked = _level == "ok";
        PillBad.IsChecked = _level == "bad";
        PillWarn.IsChecked = _level == "warn";

        ResultCard.Header = _level switch
        {
            "ok" => "Что открывается",
            "bad" => "Что закрыто",
            "warn" => "Что открывается с оговорками",
            _ => _target is not null ? "Результат" : "Что не открывается",
        };

        bool any = System.Windows.Data.CollectionViewSource.GetDefaultView(Collected).Cast<object>().Any();

        Empty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        Empty.Text = Collected.Count == 0
            ? "Нажмите «Проверить» — покажу, что закрыто в этой сети и чем это лечится."
            : _running ? "Пока всё открывается — проверка идёт." : "Здесь пусто — всё открывается.";
    }

    private void OnPill(object sender, RoutedEventArgs e)
    {
        var chosen = (sender as FrameworkElement)?.Tag as string;

        _level = chosen == _level ? null : chosen;
        System.Windows.Data.CollectionViewSource.GetDefaultView(Collected).Refresh();
        ShowSummary();
    }

    private static System.Diagnostics.Stopwatch _stepClock = new();
    private static double _barValue = -1;

    /// <summary>
    /// Ход: «что — N из M · осталось ~T» и полоска. Оценка — по среднему на одно
    /// имя с начала этого шага; до трёх готовых не называется: врала бы втрое.
    /// </summary>
    private void Step(string what, int done, int total)
    {
        if (done == 0)
            _stepClock.Restart();

        string left = string.Empty;

        if (done >= 3 && done < total)
        {
            var rest = TimeSpan.FromTicks(_stepClock.Elapsed.Ticks / done * (total - done));
            left = rest.TotalSeconds < 60 ? $" · осталось ~{Math.Max(1, (int)rest.TotalSeconds)} с" : $" · осталось ~{(int)Math.Ceiling(rest.TotalMinutes)} мин";
        }

        _barValue = total == 0 ? -1 : (double)done / total;
        View.Bar.Value = Math.Max(0, _barValue);
        View.Bar.Visibility = Visibility.Visible;
        Say($"{what} {done} из {total}{left}…");
    }

    private void HideBar()
    {
        _barValue = -1;
        View.Bar.Visibility = Visibility.Collapsed;
    }

    /// <summary>В узком окне поле адреса занимает свою строку, а выбор и кнопки уходят под него.</summary>
    private void OnToolsSize(object sender, SizeChangedEventArgs e)
    {
        bool below = e.NewSize.Width < 700;
        int row = below ? 1 : 0;

        foreach (UIElement tool in new UIElement[] { ScopeBar, StopButton, RunButton })
            Grid.SetRow(tool, row);

        Grid.SetColumnSpan(Address, below ? 4 : 1);
        Grid.SetColumnSpan(ServiceBox, below ? 4 : 1);
        ScopeBar.Margin = below ? new Thickness(0, 8, 0, 0) : new Thickness(10, 0, 0, 0);
        StopButton.Margin = new Thickness(10, below ? 8 : 0, 0, 0);
        RunButton.Margin = new Thickness(10, below ? 8 : 0, 0, 0);
    }

    public CheckView()
    {
        InitializeComponent();

        Rows.ItemsSource = Collected;
        System.Windows.Data.CollectionViewSource.GetDefaultView(Collected).Filter = o => o is CheckRow row && Shown(row);

        Unloaded += (_, _) =>
        {
            Collected.CollectionChanged -= OnRowsChanged;

            if (_shown == this)
                _shown = null;
        };

        Loaded += (_, _) =>
        {
            _shown = this;

            // Строки общие и живут дольше раздела — подписка только пока он на экране.
            Collected.CollectionChanged -= OnRowsChanged;
            Collected.CollectionChanged += OnRowsChanged;
            ShowSummary();
            Bar.Value = Math.Max(0, _barValue);
            Bar.Visibility = _running && _barValue >= 0 ? Visibility.Visible : Visibility.Collapsed;

            ShowSetup(Collected.Count > 0 ? _measuredWithEngines : null);
            ShowScopes();

            // Возвращаемся к тому, что успело набраться, и к своему состоянию
            // кнопок: уйти и вернуться не должно выглядеть как «ничего не было».
            Status.Text = _status;
            Sections.ItemsSource = _sections;
            ApplyTotals();
            Idle(!_running);
        };
    }

    /// <summary>«Проверить» или «Остановить» — одна из двух кнопок на виду.</summary>
    private void Idle(bool idle)
    {
        RunButton.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
        StopButton.Visibility = idle ? Visibility.Collapsed : Visibility.Visible;
        StopButton.IsEnabled = true;
    }

    /// <summary>Восстанавливает глубину, набранный адрес и выбранный сервис.</summary>
    private void ShowScopes()
    {
        // Только глубина: быстрая — по имени с каждой части, полная —
        // по два, сервис — один целиком.
        (Selected() switch { 2 => ScopeOne, 1 => ScopeFull, _ => ScopeQuick }).IsChecked = true;
        Address.Text = _typed;
        ShowTarget();
    }

    /// <summary>Поле адреса или, у «Одного сервиса», выбор сервиса.</summary>
    private void ShowTarget()
    {
        bool one = ScopeOne.IsChecked == true;

        Address.Visibility = one ? Visibility.Collapsed : Visibility.Visible;
        ServiceBox.Visibility = one ? Visibility.Visible : Visibility.Collapsed;
        ServicePick.Content = _target?.Service ?? "Выберите сервис";
    }

    private void OnScope(object sender, RoutedEventArgs e)
    {
        // Выбор глубины отменяет набранный адрес: иначе неясно, что поедет в проверку.
        Address.Clear();

        if (sender == ScopeOne)
        {
            ShowTarget();

            if (_target?.Service is null)
                AskTarget();

            return;
        }

        _deep = sender == ScopeFull;
        _target = null;
        ShowTarget();
    }

    private void OnAddress(object sender, TextChangedEventArgs e) => _typed = Address.Text;

    private void OnAddressKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter && RunButton.IsVisible)
            OnRun(RunButton, new RoutedEventArgs());
    }

    private void OnPickService(object sender, RoutedEventArgs e) => AskTarget();

    /// <summary>
    /// Спрашивает, какой сервис проверять.
    /// </summary>
    /// <remarks>
    /// Отказ без прежнего выбора возвращает на прежнюю глубину: «один сервис»
    /// без сервиса не значит ничего, и кнопке нечего было бы проверять.
    /// </remarks>
    private void AskTarget()
    {
        var picker = new TargetPicker { Owner = Window.GetWindow(this) };

        if (picker.ShowDialogDimmed() == true && picker.Chosen is { } chosen)
            _target = chosen;

        ShowScopes();
    }

    private static int Selected() => _target?.Service is not null ? 2 : _deep ? 1 : 0;

    /// <summary>
    /// Говорит, в какой обстановке снят замер.
    /// </summary>
    /// <remarks>
    /// При работающем обходе видно сеть уже вылеченной. Умолчать об этом
    /// значит выдать «доступно благодаря десинку» за «доступно и так».
    /// </remarks>
    /// <param name="measured">
    /// Работали ли движки при замере, что сейчас на экране; <c>null</c> —
    /// замера нет, и говорить надо о нынешних.
    /// </param>
    /// <remarks>
    /// Раздел пересоздаётся при каждом возврате на вкладку, и прежде
    /// плашка решала по нынешнему состоянию. 23.09 проверка шла при
    /// остановленных движках, а посреди неё их подняли на «Обзоре» —
    /// вернувшись, раздел написал «видно сеть уже с обходом» над строками,
    /// снятыми без обхода. Отчёт при этом честно записал «остановлены».
    /// </remarks>
    private bool ShowSetup(bool? measured = null)
    {
        var state = SupervisorState.Load(SupervisorState.DefaultPath);
        // Свежезапущенный супервизор состояние пишет не сразу: процесс — тоже признак (15.11 отчёт с обходом вышел «остановлены»).
        bool running = measured ?? (EngineControl.IsRunning || (state is not null && state.IsSupervisorAlive()));

        // Время и обстановка — одной строкой над карточкой: «Проверено сегодня в 15:50 · через обход».
        WhenText.Text = _when is { } when
            ? $"Проверено {(when.Date == DateTime.Today ? "сегодня" : when.ToString("dd.MM"))} в {when:HH:mm} · {(running ? "через обход" : "без обхода")}"
            : string.Empty;
        WhenText.ToolTip = running
            ? "Видно, как сайты открываются у вас сейчас. Чтобы узнать, что провайдер закрывает без обхода, выключите его и проверьте снова."
            : "Обход выключен — видно, что провайдер закрывает на самом деле.";

        return running;
    }

    private static DateTime? _when;

    /// <summary>F5: проверить снова, если проверка не идёт.</summary>
    internal void Rerun()
    {
        if (RunButton.IsVisible)
            OnRun(RunButton, new RoutedEventArgs());
    }

    private async void OnRun(object sender, RoutedEventArgs e)
    {
        // Разбор тот же, что у поля «Маршрутов»: из ссылки берётся имя (19.10 проба искала
        // адрес у ссылки целиком); IP уходит как есть.
        var typed = _typed.Trim();

        if (typed.Length > 0)
            _target = new CheckTarget(null, DomainInput.Normalize(typed) ?? typed);
        else if (_target?.Host is not null)
            _target = null;

        _when = null;
        bool running = ShowSetup();
        _measuredWithEngines = running;

        Collected.Clear();
        _markers.Clear();
        _reports.Clear();
        _sections = [];
        _totalsHead = string.Empty;

        // Метка журнала снимается до первой пробы: всё, что движок напишет
        // после неё, относится к этому прогону, а всё, что было раньше, —
        // к прошлым запускам и к делу не относится.
        _logMark = EngineLog.Position();
        View.Sections.ItemsSource = null;
        View.ApplyTotals();

        _work?.Cancel();
        _work = new CancellationTokenSource();
        _running = true;

        View.Idle(false);

        bool interrupted = false;

        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);
            var zapretRoot = ZapretPaths.Discover()?.Root;

            RuleEngine? engine = null;

            try
            {
                engine = RuleSetLoader.LoadFor(settings);

                RuleSetExpander.Expand(engine.RuleSet, zapretRoot);
            }
            catch (Exception)
            {
                // Без правил проверка всё равно осмысленна: она мерит сеть,
                // а не настройку. Пометок «через туннель» просто не будет.
            }

            _zones = null;

            try
            {
                if (settings.PresetName is { } name && ZapretPaths.FindPreset(name) is { } path)
                    _zones = PresetZones.Build(new PresetReader().Load(path), zapretRoot);
            }
            catch (Exception)
            {
                // Пресета может не быть — в режиме «только VPN» он не запускается,
                // да и файл могли удалить. Тогда строк про секции просто не будет.
            }

            var targets = Targets(zapretRoot, _target, _deep, recentNodes: true);

            if (targets.Count == 0)
            {
                Say(_target is null
                    ? "Проверять нечего: ни один список доменов не прочитался."
                    : $"У «{_target.Describe}» нет доменных частей — проверять нечего. "
                      + "Такой сервис задан подсетями, и стучаться в подсеть наугад не проверка.");

                return;
            }

            Say(_target is not null
                ? $"Проверяю «{_target.Describe}»: {targets.Count} имён, по каждому четыре пробы."
                : _deep
                    ? $"Полная проверка: {targets.Count} имён, по два с каждой части, "
                      + "по каждому четыре пробы."
                    : $"Проверяю {targets.Count} — по каждому четыре пробы.");

            // Обстановка выясняется до проб, а не после. Мёртвый туннель
            // обесценивает вердикты по проксируемым именам, и знать об этом
            // надо раньше, чем они появятся на экране.
            await ReadSetupAsync(settings, running, _work.Token);

            _stepClock.Restart();
            await RunAsync(targets, engine, running && settings.NeedsProxy, _work.Token);

            await Summarise(engine);
            AddHistory(running);
        }
        catch (OperationCanceledException)
        {
            interrupted = true;
            Say($"Прервано. Успело проверить {Collected.Count}.");
        }
        catch (Exception ex)
        {
            Say("Проверка оборвалась: " + ex.GetBaseException().Message);
        }
        finally
        {
            // Признак снимается здесь, а не только у кнопок. Прежде он
            // оставался поднятым навсегда, и раздел, пересозданный при
            // возврате на вкладку, восстанавливал по нему состояние кнопок:
            // проверка давно закончилась, а «Проверить» больше не нажималась.
            _running = false;
            HideBar();

            View.Idle(true);

            // Прерванная проверка тоже пишется: набранное до остановки —
            // такой же замер, а переделывать его ради файла значит потратить
            // ещё столько же времени.
            var note = SaveReport(running, interrupted);

            if (Collected.Count > 0)
            {
                _when = DateTime.Now;
                View.ShowSetup(running);
                View.ShowTotals(note, interrupted);
            }

            View.ShowSummary();
        }
    }

    private static string _totalsHead = string.Empty;
    private static string _totalsNote = string.Empty;
    private static IReadOnlyList<SectionRow> _totalsItems = [];

    /// <summary>
    /// Итог внизу: сколько проверено, по каким вердиктам и где отчёт.
    /// </summary>
    /// <remarks>
    /// Числа — по вердиктам строк, как они стоят на экране, а не по заранее
    /// заведённым видам: набор видов задаёт отчёт, и список здесь не должен
    /// разойтись с ним. Хранится в статике, как и строки: раздел пересоздаётся.
    /// </remarks>
    internal void ShowTotals(string? reportNote, bool interrupted)
    {
        _totalsHead = (interrupted ? "Прервано, проверено " : "Проверено ") + Collected.Count
            + (_target is null ? string.Empty : $" — «{_target.Describe}»");

        _totalsItems = Collected
            .GroupBy(r => r.Verdict)
            .OrderByDescending(g => g.Count())
            .Select(g => new SectionRow(g.Key, g.Count().ToString(), g.First().Color))
            .ToList();

        _totalsNote = string.Join("\n", new[]
        {
            _markers.Count > 0 ? $"Без адреса, в таблицу не вошли: {_markers.Count}." : null,
            reportNote,
        }.Where(t => !string.IsNullOrEmpty(t)));

        ApplyTotals();
    }

    /// <summary>Показывает итог, если он есть; пока его нет, на виду строка хода.</summary>
    private void ApplyTotals()
    {
        bool has = _totalsHead.Length > 0;

        Totals.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        Status.Visibility = has ? Visibility.Collapsed : Visibility.Visible;

        TotalsHead.Text = _totalsHead;
        TotalsItems.ItemsSource = _totalsItems;
        TotalsNote.Text = _totalsNote;
        TotalsNote.Visibility = _totalsNote.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// «С прошлой проверки»: чей вердикт сменился против последнего сохранённого
    /// отчёта (BlockCheckHistory). Зовётся до записи нового — иначе сравнил бы с собой.
    /// </summary>
    private void AddHistory(bool enginesRunning)
    {
        try
        {
            var last = new DirectoryInfo("reports").GetFiles("blockcheck-*.txt")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault();

            if (last is null)
                return;

            var (engines, was) = BlockCheckHistory.Parse(File.ReadAllText(last.FullName));
            var changes = BlockCheckHistory.Compare(was, Collected.Select(r => (r.Host, r.Verdict)));

            string when = last.LastWriteTime.ToString("dd.MM HH:mm");
            var (opened, closed) = BlockCheckHistory.Flips(changes);

            // Движки в прошлый раз стояли иначе — разница от обхода, а не от сети: списком её не показываем.
            bool otherEngines = engines is { } before && before != enginesRunning;

            string title, body;

            if (otherEngines)
            {
                title = $"С прошлой проверки ({when})";
                body = engines == true
                    ? "В прошлый раз обход работал, сейчас выключен — сравнивать нечего."
                    : "В прошлый раз обход был выключен, сейчас работает — сравнивать нечего.";
            }
            else if (opened.Count + closed.Count == 0)
            {
                title = $"С прошлой проверки ({when}): без перемен";
                body = "Что открывалось, то и открывается.";
            }
            else
            {
                title = $"С прошлой проверки ({when})";
                body = string.Join("\n", new[]
                {
                    opened.Count > 0 ? $"Открылись ({opened.Count}): {BlockCheckHistory.Names(opened)}" : null,
                    closed.Count > 0 ? $"Перестали открываться ({closed.Count}): {BlockCheckHistory.Names(closed)}" : null,
                }.OfType<string>());
            }

            var row = new SectionRow(title, body,
                (Brush)FindResource(closed.Count > 0 && !otherEngines ? "Accent" : "Muted"));

            // В тот же список, что держит Summarise: его дозаписи (туннель и пр.) приходят
            // позже и ставят этот список заново — копия потеряла бы строку.
            if (_sections is not List<SectionRow> sections)
                _sections = sections = _sections.ToList();

            sections.Insert(0, row);
            View.Sections.ItemsSource = null;
            View.Sections.ItemsSource = sections;
        }
        catch (Exception)
        {
            // Нет папки или старый отчёт не читается — сравнивать не с чем.
        }
    }

    /// <summary>Сколько отчётов держать. То же число, что у консоли.</summary>
    private const int KeepReports = 20;

    /// <summary>
    /// Записывает отчёт и возвращает, чем это кончилось.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Запись идёт всегда, а не по просьбе, и по той же причине, что в консоли:
    /// отчёт затем и нужен, чтобы его показать, — а до сих пор таблицу
    /// переносили выделением мышью, теряя половину при прокрутке.
    /// </para>
    /// <para>
    /// Имя со временем замера, а не одно на все прогоны: сравнить «было —
    /// стало» это половина разбора, потому что сайт ломается между двумя
    /// проверками, а не во время одной.
    /// </para>
    /// </remarks>
    private string? SaveReport(bool enginesRunning, bool interrupted)
    {
        if (Collected.Count == 0)
            return null;

        try
        {
            var full = Path.GetFullPath(Path.Combine(
                "reports", $"blockcheck-{DateTime.Now:yyyy-MM-dd-HHmm}.txt"));

            Directory.CreateDirectory(Path.GetDirectoryName(full)!);

            // Без метки порядка байтов: файл читают и Windows, и веб-формы,
            // куда его прикладывают.
            File.WriteAllText(full, OwnAddress.Mask(BuildReport(enginesRunning, interrupted)), new UTF8Encoding(false));

            KeepRecentReports();

            return $"Отчёт: {full}";
        }
        catch (Exception ex)
        {
            return "Отчёт записать не удалось: " + ex.GetBaseException().Message;
        }
    }

    private string BuildReport(bool enginesRunning, bool interrupted)
    {
        var text = new StringBuilder();

        text.AppendLine($"Проверка блокировок — {DateTime.Now:dd.MM.yyyy HH:mm}");
        text.AppendLine(new string('=', 78));
        text.AppendLine();
        text.AppendLine($"Охват:   {_target?.Describe ?? (_deep ? "все сервисы, полная" : "все сервисы, быстрая")}");

        // Состояние движков в отчёте обязательно: без него цифры нечитаемы.
        // Доступное при работающем обходе может быть доступно как раз
        // благодаря ему, и через неделю этого уже не вспомнить.
        text.AppendLine(enginesRunning
            ? "Движки:  работали — сеть видна уже с обходом"
            : "Движки:  остановлены — видно, что закрыто на самом деле");

        text.AppendLine($"Имён:    {Collected.Count}{(interrupted ? " (проверка прервана)" : string.Empty)}");
        text.AppendLine();

        text.AppendLine(
            Fit("ИМЯ", 38) + Fit("TCP", 8) + Fit("TLS", 8)
            + Fit("ПОРТ 80", 9) + Fit("ДАННЫЕ", 9) + Fit("QUIC", 9) + "ВЕРДИКТ");

        text.AppendLine(new string('-', 87));

        foreach (var row in Collected)
        {
            var name = row.MarkShown == Visibility.Visible ? $"{row.Host} [{row.Mark}]" : row.Host;

            text.AppendLine(
                Fit(name, 38) + Fit(row.Tcp, 8) + Fit(row.Tls, 8)
                + Fit(row.Http, 9) + Fit(row.Data, 9) + Fit(row.Quic, 9) + row.Verdict
                + (row.Owner.Length > 0 ? $" [сеть: {row.Owner}]" : string.Empty));
        }

        foreach (var chat in Collected.Where(r => ChatGptCheck.Applies(r.Host))) text.AppendLine(chat.Plain);

        if (_markers.Count > 0)
        {
            text.AppendLine();
            text.AppendLine(
                $"Пропущено маркеров зон: {_markers.Count} — {string.Join(", ", _markers)}. "
                + "Записи A у них нет ни у кого: работают только поддомены, "
                + "а само имя стоит в списке, чтобы покрыть зону целиком.");
        }

        // Имена без объяснения, но выведенные из-под десинка, тоже сюда:
        // отчёт читают через неделю, и файл, умалчивающий про исключение,
        // вводит в заблуждение ровно так же, как вводило окно.
        var explained = Collected
            .Where(r => (r.WhyShown == Visibility.Visible && !string.IsNullOrWhiteSpace(r.Why))
                || !string.IsNullOrWhiteSpace(r.Bypass))
            .ToList();

        if (explained.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("ПОЧЕМУ");
            text.AppendLine(new string('-', 78));

            // Пометка идёт первой: она отменяет совет, а не дополняет его.
            foreach (var row in explained)
                text.AppendLine($"{row.Host}: {Explain(row)}");
        }

        if (_sections.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("ЧТО С ЭТИМ ДЕЛАТЬ");
            text.AppendLine(new string('-', 78));

            foreach (var section in _sections)
            {
                text.AppendLine();
                text.AppendLine(section.Title);
                text.AppendLine(section.Body);
            }
        }

        return text.ToString();
    }

    /// <summary>Подрезает и добивает значение до ширины колонки.</summary>
    private static string Fit(string? value, int width)
    {
        var text = value ?? string.Empty;

        if (text.Length >= width)
            text = text[..(width - 1)];

        return text.PadRight(width);
    }

    /// <summary>
    /// Убирает старые отчёты, оставляя последние.
    /// </summary>
    /// <remarks>
    /// Папка, растущая без предела, однажды станет поводом вычистить её
    /// целиком — вместе с тем отчётом, ради которого всё и затевалось.
    /// </remarks>
    private static void KeepRecentReports()
    {
        try
        {
            var directory = new DirectoryInfo("reports");

            if (!directory.Exists)
                return;

            foreach (var file in directory.GetFiles("blockcheck-*.txt")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Skip(KeepReports))
            {
                file.Delete();
            }
        }
        catch (Exception)
        {
            // Уборка не стоит того, чтобы из-за неё пропал только что
            // записанный отчёт.
        }
    }

    /// <summary>Говорит и запоминает: раздел пересоздаётся, а сказанное должно пережить уход.</summary>
    private void Say(string text)
    {
        _status = text;
        View.Status.Text = text;
    }

    /// <summary>
    /// Прерывает проверку.
    /// </summary>
    /// <remarks>
    /// Отзыв обязателен: пробы, уже ушедшие в сеть, досматриваются до своего
    /// таймаута, и это секунды. Прежде кнопка молча ничего не показывала, и
    /// отличить «прерываю» от «зависло» было нельзя — жали ещё раз.
    /// </remarks>
    private void OnStop(object sender, RoutedEventArgs e)
    {
        StopButton.IsEnabled = false;
        Say("Останавливаю: жду, пока завершатся начатые пробы…");

        _work?.Cancel();
    }

    /// <summary>
    /// Имена, которые в отчёт не идут.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Повторяет набор консоли — в интерфейсе решено дублировать, а не тянуть
    /// общий. Расхождение здесь стоит дорого: одна и та же машина в двух видах
    /// программы выдавала бы два разных отчёта, и верить нельзя было бы ни
    /// одному.
    /// </para>
    /// <para>
    /// Две причины попадания. Голые зоны сетей доставки — записи A у них нет
    /// и не было, работают только поддомены, и «нет адреса у имени» в каждом
    /// отчёте чистый шум; список измерен на 1.1.1.1 2026-09-04, а не составлен
    /// на глаз. И три имени, снятых по решению владельца проекта: у него они
    /// работают, а отчёт третий прогон подряд утверждал обратное.
    /// </para>
    /// </remarks>

    /// <summary>
    /// Что проверять.
    /// </summary>
    /// <remarks>
    /// <para>
    /// По всему справочнику — по имени с части: сорок имён, и это уже минуты.
    /// По одному сервису — по четыре: там, где чинят конкретную поломку,
    /// глубина важнее охвата, а времени на неё уходит меньше, чем на полный
    /// прогон.
    /// </para>
    /// <para>
    /// Пропущенное имя расходует свой слот. Иначе пропуск втягивает в проверку
    /// имя глубже по списку — часто такое же бесполезное: у GitHub вместо
    /// githubusercontent.com проверялся бы githubassets.com. Замалчивая одну
    /// пустую строку, набирали бы другую.
    /// </para>
    /// </remarks>
    internal static IReadOnlyList<(string Host, string Service)> Targets(
        string? zapretRoot,
        CheckTarget? target,
        bool deep,
        bool recentNodes = false,
        bool videoNodesOnly = false,
        IReadOnlyList<string>? recentNames = null)
    {
        // Своё имя проверяется как есть: справочник о нём ничего не знает,
        // раскладывать его по частям не на что, а спросили именно про него.
        if (target?.Host is { } own)
            return [(own.TrimStart('*', '.'), OwnLists.NameLabel)];

        var only = target?.Service;

        // Одно имя с части — быстрая; два — полная. Второе имя и отделяет
        // случайную неудачу одного хоста от закрытой части целиком: одно имя
        // ошибается само по себе, два подряд — уже нет. Для одного сервиса
        // берётся четыре: там время есть, а подробность и есть смысл выбора.
        //
        // 26.09 полная ненадолго брала три — ради claudeusercontent.com
        // третьей строкой claude.txt. Правильным оказалось не расширять
        // проверку, а дать имени свою часть: то, что ломается врозь,
        // и проверяется врозь.
        int perPart = only is not null ? 4 : deep ? 2 : 1;

        var targets = new List<(string, string)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Узлы, на которые машина недавно ходила (кэш DNS): у них свой адрес и своя судьба,
        // зона из списка их не показывает. Только проверке окна — автоподбор меряет по спискам.
        // Без узлов, которые сторож видео сам закрыл в hosts (0.0.0.0): это не поломка, а
        // наш отказ от молчащего кэша провайдера — 16.11 такой узел стоял в проверке «проблемой».
        var refused = VideoNodeGuard.Load();
        var recent = recentNodes
            ? (recentNames ?? RecentNodes.FromDnsCache()).Where(n => !refused.ContainsKey(n)).ToList()
            : [];
        var zones = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var service in ServiceCatalog.All)
        {
            if (only is not null && !string.Equals(service.Name, only, StringComparison.OrdinalIgnoreCase))
                continue;

            foreach (var part in service.Parts)
            {
                // Адресные части проверять нечем: у них нет имени, а стучаться
                // в подсеть наугад — не проверка. Большой перечень (реестр
                // блокировок, 15.10) — тоже мимо: его первые записи — мёртвые
                // домены вроде a1b1.ru, в отчёте от них был бы только шум.
                if (part.ByAddress || part.Bulk)
                    continue;

                int taken = 0;

                // Видеопоток YouTube: настоящие узлы вместо redirector (он показывает фронтенд).
                // Подбор маршрутов не имеет права засчитывать redirector как видео.
                if (recent.Count > 0 && part.List.EndsWith("googlevideo.txt", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var node in RecentNodes.VideoNodes(recent, perPart))
                    {
                        if (seen.Add(node))
                        {
                            targets.Add((node, $"{service.Name} · {part.Name}"));
                            taken++;
                        }
                    }

                    if (taken > 0)
                        continue;
                }

                if (videoNodesOnly && part.List.EndsWith("googlevideo.txt", StringComparison.OrdinalIgnoreCase))
                    continue;

                foreach (var domain in HostListReader.Read(part.List, zapretRoot, out _))
                {
                    if (recent.Count > 0)
                        zones.TryAdd(domain.TrimStart('*', '.'), $"{service.Name} · {part.Name}");

                    if (taken == perPart)
                        break;

                    var host = domain.TrimStart('*', '.');

                    if (NotWorthChecking.Contains(host))
                    {
                        taken++;
                        continue;
                    }

                    if (!seen.Add(host))
                        continue;

                    targets.Add((host, $"{service.Name} · {part.Name}"));
                    taken++;
                }
            }
        }

        // Остальные сервисы: по одному недавнему узлу на часть, где они нашлись.
        if (recent.Count > 0)
            targets.AddRange(RecentNodes.Pick(recent, zones, seen, perLabel: 1, total: only is not null ? 8 : deep ? 12 : 6));

        // Своё — в общей проверке, не при выборе одного сервиса. Владелец
        // 26.09: всё, что добавлено в маршруты, обязано быть в проверке;
        // прежде она знала только каталог, и свой список в отчёт не попадал.
        if (only is null)
        {
            try
            {
                foreach (var (host, label) in OwnLists.CheckTargets(UserRulesFile.Load(), perPart))
                {
                    if (!NotWorthChecking.Contains(host) && seen.Add(host))
                        targets.Add((host, label));
                }
            }
            catch (Exception)
            {
                // Свои правила не прочитались — проверка каталога от этого
                // не теряет смысла.
            }
        }

        return targets;
    }

    /// <summary>
    /// Выбранный сервер подписки для проб автоподбора через туннель — из того же
    /// пула, что «Через сервер» (<see cref="AddTunnelReachAsync"/>).
    /// </summary>
    /// <remarks>
    /// Ровно один: через него и пойдёт трафик по записанному маршруту. Пустой
    /// список — подписки нет либо выбранный сервер не отвечает.
    /// </remarks>
    internal static async Task<IReadOnlyList<ProxyServer>> VpnServersAsync(CancellationToken cancellationToken)
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        if (string.IsNullOrWhiteSpace(settings.SubscriptionUrl))
            return [];

        var sources = SubscriptionBook.Load().Pool.Select(e => new PoolSource(e.Name, e.Url)).ToList();

        if (sources.Count == 0)
            sources.Add(new PoolSource("Основная", settings.SubscriptionUrl));

        var pool = await SubscriptionPool.BuildAsync(sources, cancellationToken);
        var usable = pool.Servers.Where(s => s.IsUsableOutbound).ToList();

        // Только выбранный сервер (владелец 25.10): через него и пойдёт трафик
        // по записанному маршруту. Перебор чужих приводил мёртвые серверы
        // подписки — «wiseKeys» без адреса, адрес Apple с чужим сертификатом.
        // Порядок: тот, что в работе сейчас; закреплённый; в «Авто» — быстрейший
        // живой по последнему замеру.
        var live = await VpnConnection.Shared.ServerAsync(cancellationToken);
        var health = ServerHealthCache.Load().Entries;

        var server = usable.FirstOrDefault(s => s.Tag == live)
            ?? usable.FirstOrDefault(s => s.Tag == settings.PreferredServer)
            ?? usable
                .Where(s => health.TryGetValue(s.Tag, out var h) && h.Success)
                .OrderBy(s => health[s.Tag].LatencyMs ?? double.MaxValue)
                .FirstOrDefault();

        return server is null ? [] : [server];
    }

    private async Task RunAsync(
        IReadOnlyList<(string Host, string Service)> targets,
        RuleEngine? engine,
        bool tunnelInUse,
        CancellationToken cancellationToken)
    {
        using var slots = new SemaphoreSlim(Parallelism);

        // Имена, выведенные из-под десинка. Считается раз на прогон, а не
        // на строку: вызов читает hosts с диска и проходит весь набор правил.
        //
        // Тем же вызовом, каким они пишутся движку в runtime\desync-exclude.txt
        // при запуске. Посчитай мы здесь по-своему, окно объясняло бы замер
        // не тем, что winws2 на самом деле получил.
        IReadOnlyList<(string Name, DesyncBypass Why)> bypassed = engine is null
            ? []
            : HostsFile.DescribeDesyncExclusions(engine.RuleSet, tunnelUp: tunnelInUse);

        // И дыры в щите — имена внутри его зон, которым оставлен десинк.
        // Множеством: с реестром блокировок их десятки тысяч (15.10).
        var holes = HostsFile.ShieldHoleSet(engine is null
            ? []
            : HostsFile.CollectShieldHoles(engine.RuleSet, bypassed));

        var running = targets.Select(async target =>
        {
            await slots.WaitAsync(cancellationToken);

            try
            {
                bool tunnelled = tunnelInUse && engine is not null && Proxied(engine, target.Host);

                var report = await BlockCheck.CheckAsync(
                    target.Host, target.Service, cancellationToken, tunnelled);
                var chat = ChatGptCheck.Applies(target.Host) ? await ChatGptCheck.RunAsync(cancellationToken) : null;

                Dispatcher.Invoke(() =>
                {
                    // Маркеры зон в таблицу не идут. Записи A у akamai.net,
                    // scdn.co, playstation.net нет и не было ни у кого:
                    // работают только их поддомены, а само имя стоит в списке
                    // затем, чтобы покрыть зону целиком. Проверять там нечего,
                    // и строка «нет адреса у имени» среди закрытого только
                    // сбивает — её начинают чинить.
                    //
                    // Из списков такие имена убирать нельзя: они там несут
                    // работу, а не показ. Пропущенные считаются и называются
                    // под таблицей, чтобы их отсутствие не было тихим.
                    //
                    // Только имена каталога. Своё имя без адреса — не маркер
                    // зоны, а опечатка или закрывшийся сайт, и ему место
                    // в таблице: 26.09 так спрятались haram.baby и haram.bitch
                    // из своего списка владельца.
                    if (report.Kind == BlockKind.NoAddress && !OwnLists.IsOwnTarget(target.Service))
                    {
                        _markers.Add(report.Host);
                        Step("Проверено", Collected.Count + _markers.Count, targets.Count);

                        return;
                    }

                    _reports.Add(report);

                    Collected.Add(WithChat(Row(report, tunnelled, HostsFile.BypassFor(bypassed, target.Host, holes)), chat));
                    Step("Проверено", Collected.Count + _markers.Count, targets.Count);
                });
            }
            finally
            {
                slots.Release();
            }
        });

        try
        {
            await Task.WhenAll(running);
        }
        catch (OperationCanceledException)
        {
            // Прерывание — штатный исход. Что успели, то и покажем.
        }
    }

    private static bool Proxied(RuleEngine engine, string host) =>
        engine.Evaluate(new ConnectionEvent
        {
            Timestamp = DateTimeOffset.Now,
            Protocol = ProtocolKind.Tcp,
            RemoteAddress = null,
            RemotePort = 443,
            Hostname = host,
        }).Mode == RoutingMode.Proxy;

    private CheckRow WithChat(CheckRow row, ChatResult? chat)
    {
        if (chat is null) return row;
        if (chat.Access == ChatAccess.Full) return row with { Plain = row.Plain + "\n" + chat };
        bool bad = chat.Access == ChatAccess.Unavailable || row.Level == "bad";
        return row with
        {
            Level = bad ? "bad" : "warn", Label = bad ? "недоступен" : "частично",
            Verdict = chat.Label, Plain = chat.ToString(), Actionable = true,
            Color = (Brush)FindResource(bad ? "Danger" : "Warn")
        };
    }

    private CheckRow Row(TargetReport report, bool tunnelled, DesyncBypass bypass)
    {
        var key = report.Kind switch
        {
            BlockKind.None => "Success",
            BlockKind.NoAddress => "Faint",

            // Жёлтый, а не красный. Гео-отказ — это работающая связь: ответ
            // пришёл, и пришёл от самого сайта. Красный ставил его в один ряд
            // с закрытым наглухо, а лечится он совсем иначе — не рецептом,
            // а выходом в другой стране.
            BlockKind.TlsDpi or BlockKind.Stall or BlockKind.GeoBlock or BlockKind.Forbidden => "Warn",

            // Отказ согласования — не поломка вовсе: сторона сама не даёт
            // тех версий, что мы пробуем, а браузер умеет больше.
            BlockKind.Handshake => "Faint",
            _ => "Danger",
        };

        // Причину выбирает сам отчёт — по той стадии, что решила вердикт.
        // Прежде здесь бралась первая непустая, и у имени с убитым
        // рукопожатием в строке оказывался рассказ про удавшийся TCP.
        var why = report.Why;

        // Имя, выведенное из-под десинка, проваливается и получает вердикт
        // «DPI по TLS» с советом «десинк» — которого к нему по нашему же
        // решению не применяют: список уходит в --hostlist-exclude, и winws2
        // отбрасывает имя раньше, чем начнёт разбирать секции. Со стороны
        // это неотличимо от неудачного рецепта, и вечер уходил на правку
        // секции, до которой дело не доходит. Теперь строка говорит об этом
        // сама.
        //
        // Только у провалившихся, как и в консоли: у «доступен» объяснять
        // нечего, а пометка на всех пятидесяти строках стала бы шумом.
        var note = report.Actionable ? HostsFile.DescribeBypass(bypass) : string.Empty;

        // Какая секция пресета взяла бы это имя. Без неё правка пресета —
        // угадывание: чинят секцию, до которой исполнение не доходит, потому
        // что раньше сработала другая, по большому списку. На этом обжигались
        // трижды за двое суток — голос Discord чинился секцией, до которой
        // не доходила очередь; пять новых секций встали ниже «Моих сайтов»
        // и не работали ни дня.
        //
        // Не показывается там, где имя выведено из-под десинка: список
        // исключений уходит в --hostlist-exclude, и winws2 отбрасывает имя
        // раньше, чем начнёт разбирать профили, — секция вычисляется
        // и ничего не значит.
        // Подмена DNS важнее всех прочих пометок и потому ставится раньше них.
        //
        // Она не уточняет вердикт, а отменяет его: до настоящего сайта мы
        // не дошли вовсе, и всё, что замерено, замерено на чужом узле.
        // Секция пресета к такому имени отношения не имеет — рецепт судит
        // по имени в приветствии, а подменён адрес, — и показать её значило бы
        // отправить чинить пресет там, где правится файл hosts.
        //
        // На этом я и обжёгся 19.09: мерил QUIC по адресу из подменённого
        // ответа и получал «QUIC не доходит» при исправном QUIC.
        if (report.Spoof.Spoofed)
        {
            // Лечения названо два, и оба верны. Подстановка адреса в hosts
            // короче и не требует туннеля; туннель длиннее, но работает,
            // когда настоящего адреса взять негде — на выходе имя разрешают
            // уже не из России. Чего здесь точно не надо, так это рецепта:
            // он судит по имени в приветствии, а подменён адрес.
            note = report.Spoof.Advice;
        }
        else if (report.Actionable && note.Length == 0 && _zones is { } zones)
        {
            note = zones.MatchFor(report.Host) is { } match
                ? $"секция #{match.Ordinal} {match.Describe()}"
                : "секция: ни одна доменная не совпала";
        }

        // Правило ведёт в туннель, а замер прошёл мимо. Пометка важнее той,
        // что про десинк: она меняет смысл вердикта целиком — он описал
        // прямой путь, а не трубу, и чинить подписку по нему не туда.
        //
        // Тоже только у провалившихся, и это исправление. Условие стояло
        // без оглядки на Actionable, и в отчёте 20:45 семь открытых имён —
        // t.me, telegram.org, instagram.com, facebook.com, valheim.com,
        // linkedin.com, rutracker.org — получили в разделе «ПОЧЕМУ» строку
        // про туннель. У «доступен» объяснять нечего: имя открылось, и каким
        // путём оно шло, вердикта не меняет. Консоль так и делала с самого
        // начала — там пометка стоит после выхода по !Actionable, — и два
        // вида одного замера разошлись словами.
        if (report.Actionable && report.TunnelMissed)
        {
            note = "правило ведёт в VPN, а замер пошёл напрямую — вердикт не о туннеле"
                + (note.Length == 0 ? string.Empty : "; " + note);
        }

        // Молчащий QUIC маршрутом не чинится (SiteFixer скажет «открывается как есть») —
        // поэтому сразу как: выключить HTTP/3 в браузере, и браузер пойдёт по TCP.
        //
        // При работающем обходе молчащий QUIC — наш же пресет: он гасит QUIC YouTube и
        // соседей, браузер сразу идёт по TCP, видео играет (16.11, 4K и 8K). Совет
        // «выключите QUIC» тогда ложный и пугает у открывшегося сайта.
        bool quicNote = report.Data.QuicSilent == true && !EngineControl.IsRunning;

        if (quicNote)
            note = QuicOff;

        var plain = Plain(report);

        return new CheckRow(
            report.Host,

            // Пометка ставится по замеру, а не по правилу: у имени, ушедшего
            // мимо туннеля, прежде всё равно стояло «чз».
            report.Tunnelled ? "чз" : string.Empty,
            report.Tunnelled ? Visibility.Visible : Visibility.Collapsed,
            report.Tcp.Describe(),
            report.DescribeTls(),
            report.Http.Describe(),
            report.DescribeData(),
            report.Describe(),
            (Brush)FindResource(key),
            why ?? string.Empty,
            (report.Actionable || quicNote) && why is not null ? Visibility.Visible : Visibility.Collapsed,
            note,
            note.Length == 0 ? Visibility.Collapsed : Visibility.Visible,
            report.Actionable,
            report.Actionable ? Visibility.Visible : Visibility.Collapsed,
            Quic: report.Quic is { } quic ? quic.Describe() : "—",
            Owner: AddressOwners.Load(ZapretPaths.Discover()?.Root).Of(report.Answered) ?? string.Empty)
        {
            Level = key switch { "Success" => "ok", "Danger" => "bad", _ => "warn" },
            Label = plain.Label,
            Plain = plain.Text,
        };
    }

    /// <summary>
    /// Вид блокировки простыми словами и пояснение для строки результата.
    /// </summary>
    /// <remarks>
    /// Тексты замеров (колонки, причина, пометки про десинк) остаются в строке для опытных;
    /// здесь — то, что нужно понять человеку, и чем лечится.
    /// </remarks>
    private static (string Label, string Text) Plain(TargetReport report) => report.Kind switch
    {
        BlockKind.None => ("открывается", "Открывается."),
        _ when report.PinHelps => ("закрыт провайдером",
            $"Адрес из DNS закрыт, но у сервиса есть рабочие адреса — откроется без VPN: включите пин «{report.PinFix}» "
            + "(«Маршруты» → «Параметры» → «Пины напрямую») или нажмите «Исправить». Не поможет — VPN."),
        BlockKind.TlsDpi when report.Cut == CutBy.Address =>
            ("закрыт провайдером", "Провайдер не пускает к этому адресу с любым именем. Может помочь VPN."),
        BlockKind.TlsDpi or BlockKind.LongHello => ("закрыт провайдером", "Провайдер режет по имени сайта. Поможет десинк."),
        BlockKind.Stall => ("обрывается", "Страница начинает грузиться и замирает."),
        BlockKind.HttpsPort or BlockKind.Full or BlockKind.Sinkhole =>
            ("закрыт провайдером", "Провайдер не пускает к этому адресу. Может помочь VPN."),
        BlockKind.GeoBlock =>
            ("сайт отказывает", "Сайт сам не работает в вашей стране — связь в порядке. Может помочь VPN."),
        // Голый 403 страну не называет: у сетей доставки (cdn.discordapp.com) им отвечает сам корень,
        // а файлы отдаются (06.12). «Не работает в вашей стране» тут было неправдой.
        BlockKind.Forbidden =>
            ("сайт отказывает", "Сайт ответил отказом и причину не назвал — связь в порядке. Откройте его в браузере: отказ и там — поможет VPN."),
        BlockKind.BotWall => ("проверка на робота", "Сайт просит доказать, что вы не робот. Откройте его в браузере."),
        BlockKind.Dns or BlockKind.BrokenCname => ("неверный адрес", "Адрес сайта подменён или оборван. Поможет другой DNS или запись в hosts."),
        BlockKind.NoAddress => ("нет адреса", "У этого имени нет адреса."),
        BlockKind.Handshake => ("с оговоркой", "Наша проверка не прошла, но в браузере сайт, скорее всего, откроется."),
        _ => (report.Describe(), "Подробности — в режиме «Продвинутый»."),
    };

    private const string QuicOff =
        "Выключить QUIC: Chrome и Edge — chrome://flags/#enable-quic → Disabled; "
        + "Firefox — about:config, network.http.http3.enable → false. Или десинк QUIC для этого имени.";

    /// <summary>Строка с пометкой про путь и про десинк — для сохраняемого отчёта.</summary>
    private static string Explain(CheckRow row) => (row.Bypass, row.Why) switch
    {
        ("", var why) => why,
        (var bypass, "") => bypass,
        var (bypass, why) => $"{bypass}; {why}",
    };

    /// <summary>
    /// Итог: по видам блокировок и по спорящим правилам.
    /// </summary>
    /// <remarks>
    /// Спорящие правила показываются даже когда всё открыто: правило, до
    /// которого не доходит очередь, — поломка, которая ждёт своего часа,
    /// и заметить её иначе нечем.
    /// </remarks>
    /// <summary>
    /// Чем лечится вид блокировки — словами самого отчёта.
    /// </summary>
    /// <remarks>
    /// Раздел обещает «что закрыто и чем лечится», а до 23.09 говорил только
    /// первое: итог перечислял вид и имена, совет не называл вовсе. Совет
    /// был в TargetReport.Remedy и выверен тестами — «зависание стоит другого
    /// рецепта раньше туннеля», «отказ по стране десинком не лечится», —
    /// но звала его только консоль.
    /// </remarks>
    private static string Cure(string host) =>
        ChatGptCheck.Applies(host) ? ". См. отдельные проверки компонентов ChatGPT." :
        _reports.FirstOrDefault(r => r.Host == host) is { } report
            ? $". Лечится: {report.Remedy()}"
            : string.Empty;

    private async Task Summarise(RuleEngine? engine)
    {
        var sections = new List<SectionRow>();

        // По признаку, а не по тексту вердикта. Сверка со словами держалась,
        // пока видов «лечить нечего» было два — «доступен» и «нет адреса
        // у имени»; третий, «сторона не даёт наш TLS», в список слов никто
        // не дописал, и он попал в раздел «что с этим делать», где делать
        // нечего: браузер умеет больше версий, чем наша проба.
        var byKind = Collected
            .Where(r => r.Actionable)
            // И по совету: один вердикт «закрыт полностью» лечится у Instagram пином, у прочих — VPN,
            // а итог берёт совет первого в группе.
            .GroupBy(r => (r.Verdict, Cure: Cure(r.Host)))
            .OrderByDescending(g => g.Count())
            .ToList();

        sections.Add(byKind.Count == 0
            ? new SectionRow(
                "Всё открывается",
                _target?.Service is { } service
                    ? $"У «{service}» обходить нечего. Проверено вчетверо глубже полного прогона."
                    : _target is null
                        ? "Обходить нечего. Если сайт в браузере всё равно ломается, отключите блокировщик рекламы и проверьте снова."
                        : $"«{_target.Describe}» отвечает. Если в браузере всё равно не работает, отключите блокировщик рекламы и проверьте снова.",
                (Brush)FindResource("Success"))
            : new SectionRow(
                "Итог",
                string.Join("\n", byKind.Select(g =>
                    $"{g.Key.Verdict}: {g.Count()} — {string.Join(", ", g.Select(r => r.Host).Take(6))}"
                    + g.Key.Cure)),
                (Brush)FindResource("Warn")));

        // Почерки — то, чего одно имя не покажет: байты до обрыва, адрес
        // из hosts, общий узел у нескольких имён (Signatures, 14.10). Сразу
        // за итогом: при массовом отказе находка одна, и она отменяет
        // всё, что ниже.
        foreach (var finding in Signatures.Find(_reports, ReadHosts()))
        {
            sections.Add(new SectionRow(
                finding.Headline,
                finding.Describe(),
                (Brush)FindResource(finding.Calm ? "Muted" : "Warn")));
        }

        if (engine is not null)
        {
            var conflicts = RouteConflicts.Find(engine.RuleSet);

            if (conflicts.Count > 0)
            {
                sections.Add(new SectionRow(
                    "Правила спорят об одних и тех же именах",
                    string.Join("\n", conflicts.Take(8).Select(c =>
                        $"{c.Loser.Value} → {Describe(c.Loser.Mode)} перекрыто "
                        + $"{c.Winner.Value} → {Describe(c.Winner.Mode)} ({c.Difference}). "
                        + $"{(c.Entirely ? "Полностью" : "Частично")}, например {c.Example}"))
                    + "\n\nПобеждает правило, до которого очередь доходит раньше. "
                    + "Для остальных имён частично перекрытое правило продолжает действовать.",
                    (Brush)FindResource("Warn")));
            }
        }

        // Системный резолвер против честного: у каких из закрытых имён
        // адрес от системы не работает, а от DoH — работает. Лечится это
        // сменой резолвера, а не рецептом и не туннелем, и без этой строки
        // человек чинил бы маршрут там, где сломан ответ DNS.
        //
        // Умела это только консоль; окно не спрашивало вовсе (найдено 23.09
        // при удалении консоли). Только у закрытых и не больше двенадцати —
        // как и там: каждое имя стоит двух соединений, а у открытого
        // спрашивать незачем.
        var closed = byKind.SelectMany(g => g).Select(r => r.Host).Distinct().Take(12).ToList();

        if (closed.Count > 0 && _work is { IsCancellationRequested: false } work)
        {
            try
            {
                var bad = await BlockCheck.FindBadSystemAddressesAsync(closed, work.Token);

                if (bad.Count > 0)
                {
                    sections.Add(new SectionRow(
                        "Системный резолвер даёт нерабочий адрес",
                        string.Join(", ", bad)
                        + "\n\nАдрес от честного резолвера (DoH) у этих имён работает, от системного — нет. "
                        + "Лечится сменой резолвера в разделе «DNS», а не маршрутом.",
                        (Brush)FindResource("Warn")));
                }
            }
            catch (OperationCanceledException)
            {
                // Прервали — итог показываем без этой строки.
            }
        }

        // Обстановка замера — первой строкой и прежде вердиктов.
        //
        // Мёртвый туннель обесценивает всё, что сказано про проксируемые
        // имена: измерена труба, а не сайты. Случай стоил дня разбора —
        // у пользователя разом «сломались» WhatsApp и Telegram, проверка
        // показала на них блокировки и предложила менять маршруты, а в журнале
        // движка лежало четыре тысячи строк «timeout: no recent network
        // activity» и ни один из пятнадцати серверов не отвечал.
        //
        // Консоль говорила это с самого начала, окно — не говорило вовсе.
        sections.Insert(0, _setup);

        // Что сказал сам движок. Самый прямой источник, какой есть, и в окне
        // его до сих пор не было вовсе — только в консоли. Разница видна
        // на живом случае: 16 сентября четыре имени числились «туннель
        // не доставил», а движок за весь прогон не записал ни одной ошибки
        // соединения. Значит исходящий он поднял и байты провёз, а закрыла
        // рукопожатие удалённая сторона — то есть чинить надо не трубу.
        // Выяснять это пришлось чтением журнала руками, три захода подряд.
        var lost = _reports
            .Where(r => r.Kind == BlockKind.TunnelFailed)
            .Select(r => r.Host)
            .ToList();

        if (lost.Count > 0)
        {
            var complaints = EngineLog.Complaints(lost, path: null, since: _logMark);

            sections.Add(complaints.Count > 0
                ? new SectionRow(
                    "Что об этом сказал сам движок",
                    string.Join("\n", complaints.Select(c => $"{c.Host} через {c.Outbound}: {c.Error}"
                        + (RealityRefusal.In(c.Error) ? $"\n    — {RealityRefusal.Explanation}." : "")))
                    + "\n\nИмя движок разобрал верно — значит рукопожатие дошло до него целым, "
                    + "и десинк его не портил. Выход назван тот, через который шло на самом деле.",
                    (Brush)FindResource("Warn"))
                : new SectionRow(
                    "Движку жаловаться не на что",
                    "За этот прогон он не записал ни одной ошибки соединения по этим именам: "
                    + "исходящий поднят, байты провезены. Значит рукопожатие закрыла удалённая "
                    + "сторона, а не труба, и менять сервер подписки по этим строкам — не туда.\n\n"
                    + "Журнал: " + EngineLog.DefaultPath,
                    (Brush)FindResource("Muted")));
        }

        // Какие из проверенных имён прибиты — и потому измерены не там,
        // где кажется.
        //
        // Раздел «Файл hosts» это не заменяет и не дублирует: там показаны
        // пины, поставленные нами, а здесь читается весь файл целиком, вместе
        // с чужими. Чужие и опаснее: пины от редактора Zapret GUI на Canva,
        // RuTracker и LinkedIn однажды выглядели как неисправный VPN, и разбор
        // стоил дня.
        //
        // Смысл раздела не в списке, а в связи со строками таблицы. Пин бьёт
        // любой резолв, включая наш fakeip, поэтому вердикт по такому имени
        // описывает прибитый адрес, а не сайт. Вчера семь имён получили
        // пометку «правило ведёт в VPN, а замер пошёл напрямую» именно
        // поэтому — и чтобы это понять, пришлось читать hosts руками.
        var pinned = Pinned();

        if (pinned.Count > 0)
        {
            sections.Add(new SectionRow(
                $"Из проверенных прибиты в hosts: {pinned.Count}",
                string.Join("\n", pinned.Take(12).Select(p => $"{p.Key} → {p.Value}"))
                + (pinned.Count > 12 ? $"\n… и ещё {pinned.Count - 12}" : string.Empty)
                + "\n\nИх строки в таблице описывают прибитый адрес, а не сайт. Пин бьёт "
                + "любой резолв, включая наш: правило «через VPN» на такое имя молча "
                + "не работает, а десинк его не трогает вовсе.\n\nЗдесь читается весь файл, "
                + "вместе с чужими записями — свои показывает и снимает раздел «Файл hosts».",
                (Brush)FindResource("Muted")));
        }

        if (HostsEditor.WhoReplaced() is { } who)
        {
            sections.Add(new SectionRow(
                $"Файл hosts переписан: {who}",
                "Изменённый hosts он считает признаком заражения и вернул файл к своему "
                + "умолчанию — вместе со всеми пинами.",
                (Brush)FindResource("Danger")));
        }

        _sections = sections;
        View.Sections.ItemsSource = sections;

        // Показ идёт до замера, а ожидание — после: итог на экране появляется
        // сразу, а разделы про туннель догоняют его через несколько секунд.
        await AddTunnelReachAsync(sections);
        //
        // Но дождаться обязательно: отчёт пишется сразу за этим вызовом,
        // и брошенный замер не попал бы в файл — то есть в единственное,
        // что остаётся от проверки назавтра.
        await AddLiveTunnelAsync(sections);

        Say(_target is null
            ? $"Готово: проверено {Collected.Count}."
            : $"Готово: «{_target.Describe}», проверено {Collected.Count}.");
    }

    /// <summary>
    /// Проверяет через сам туннель то, что он якобы не доставил.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Отвечает на вопрос, который раздел «в туннель нарочно» задать не может:
    /// довёз бы это имя выбранный сервер. Тот ходит через служебный вход
    /// боевого движка, то есть меряет действующую сборку целиком; этот
    /// поднимает свой sing-box с одним сервером, без TUN и без прав
    /// администратора, — и потому отделяет вину сервера от вины конфига.
    /// </para>
    /// <para>
    /// Сервер спрашивается у движка, а не берётся из настроек. Это не придирка:
    /// настройка — то, что просили при сборке конфига, а выбор живёт своей
    /// жизнью, его меняет и группа по задержке, и рука через Clash API.
    /// Проверить не тот сервер, которым идёт трафик, значит выдать успех
    /// чужого замера за оправдание.
    /// </para>
    /// <para>
    /// Тот же <see cref="TunnelReach"/>, что и в консоли, — не вторая копия.
    /// </para>
    /// </remarks>
    private async Task AddTunnelReachAsync(List<SectionRow> sections)
    {
        var lost = _reports
            .Where(r => r.Kind == BlockKind.TunnelFailed)
            .Select(r => r.Host)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();

        if (lost.Count == 0)
            return;

        var settings = AppSettings.Load(AppSettings.DefaultPath);

        if (string.IsNullOrWhiteSpace(settings.SubscriptionUrl))
            return;

        if (TunnelStatus.FindSingBox() is not { } singBox)
            return;

        var token = _work?.Token ?? CancellationToken.None;

        try
        {
            Say($"Проверяю через сам туннель: {lost.Count}…");

            // Тот же пул, что у движка (0.9.0): выход может быть из любой
            // подписки в работе, и тег у него — тег пула, с меткой подписки
            // при совпадении имён. По одной ссылке его было бы не найти.
            var sources = SubscriptionBook.Load().Pool.Select(e => new PoolSource(e.Name, e.Url)).ToList();

            if (sources.Count == 0)
                sources.Add(new PoolSource("Основная", settings.SubscriptionUrl));

            var pool = await SubscriptionPool.BuildAsync(sources, token);

            var live = await VpnConnection.Shared.ServerAsync(token);

            var server = pool.Servers.FirstOrDefault(s => s.IsUsableOutbound && s.Tag == live)
                ?? pool.Servers.FirstOrDefault(s => s.IsUsableOutbound && s.Tag == settings.PreferredServer)
                ?? pool.Servers.FirstOrDefault(s => s.IsUsableOutbound);

            if (server is null)
                return;

            var readings = await TunnelReach.CheckAsync(
                singBox,
                server,
                lost,
                Path.Combine("runtime", "reach"),

                // Порт заведомо не тот, на котором работает боевой инбаунд:
                // столкнуться с собственным движком значило бы проверить
                // не то и объявить об этом уверенно.
                listenPort: 24081,
                token);

            if (readings.Count == 0)
                return;

            var reached = readings.Where(r => r.Reached).ToList();

            var body = string.Join("\n", readings.Select(r => r.Reached
                ? $"{r.Host}: дошло, ответ {r.Status}, {r.Elapsed.TotalSeconds:0.0} с"
                : $"{r.Host}: не дошло — {r.Detail}"));

            sections.Add(new SectionRow(
                $"Через сервер «{server.Tag}»",
                body + "\n\n" + (reached.Count == readings.Count
                    ? "Сервер довозит их все, а боевой туннель — нет. Значит виноват "
                      + "не он, а то, как собран конфиг."
                    : reached.Count > 0
                        ? "Часть сервер довозит, часть нет. Первые — беда конфига, "
                          + "вторые — самого сервера либо сайта."
                        : "Сервер не довозит ни одного. Вот теперь совет сменить сервер "
                          + "подписки обоснован замером, а не догадкой.")
                + "\n\nЗдесь поднимался отдельный движок с этим одним сервером, без TUN "
                + "и без прав администратора — боевой обход при этом не трогался.",
                (Brush)FindResource(reached.Count > 0 ? "Warn" : "Danger")));

            View.Sections.ItemsSource = null;
            View.Sections.ItemsSource = sections;
            _sections = sections;
        }
        catch (OperationCanceledException)
        {
            // Проверку прервали — догонять нечего.
        }
        catch (Exception)
        {
            // Подписка могла не ответить, сервер — не подняться. Это незнание,
            // и раздела просто не будет: пустая проверка лучше выдуманной.
        }
    }

    /// <summary>Файл hosts целиком; не прочитался — <c>null</c>, и почерк пина не ищется.</summary>
    private static IReadOnlyDictionary<string, List<System.Net.IPAddress>>? ReadHosts()
    {
        try
        {
            return HostsFile.Read();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Проверенные имена, прибитые в файле hosts.
    /// </summary>
    /// <remarks>
    /// Сравнение по зоне: прибивают обычно поддомен, а проверяем мы апекс,
    /// и дословное сравнение прошло бы мимо ровно тех случаев, ради которых
    /// раздел и заведён.
    /// </remarks>
    private static IReadOnlyList<KeyValuePair<string, string>> Pinned()
    {
        try
        {
            var hosts = HostsFile.Read();

            if (hosts.Count == 0)
                return [];

            var found = new List<KeyValuePair<string, string>>();

            foreach (var report in _reports)
            {
                foreach (var (name, addresses) in hosts)
                {
                    if (addresses.Count == 0)
                        continue;

                    bool covers = string.Equals(name, report.Host, StringComparison.OrdinalIgnoreCase)
                        || name.EndsWith("." + report.Host, StringComparison.OrdinalIgnoreCase)
                        || report.Host.EndsWith("." + name, StringComparison.OrdinalIgnoreCase);

                    if (covers)
                        found.Add(new(name, string.Join(", ", addresses.Take(2))));
                }
            }

            return found
                .GroupBy(f => f.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(f => f.Key, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception)
        {
            // Файл системный и может быть занят. Отсутствие раздела честнее
            // жалобы поверх готового отчёта.
            return [];
        }
    }

    /// <summary>Строки выхода для «Условий замера»: через VPN и напрямую — каждая про свой путь.</summary>
    internal static IReadOnlyList<string> ExitLines(bool tunnelAll, bool hybrid, ExitReading? vpn, ExitReading? direct)
    {
        static string Where(ExitReading reading, string address) =>
            address + (reading.Country is { Length: > 0 } c ? ", " + c : string.Empty);

        var lines = new List<string>();

        if (tunnelAll || hybrid)
        {
            lines.Add(vpn?.Address is { Length: > 0 } ip
                ? $"Через VPN: {Where(vpn, ip)} — {(tunnelAll ? "весь трафик" : "сайты из «Маршрутов»")}"
                : "Через VPN: не удалось узнать адрес");
        }

        // Свой адрес человека не показываем: он прячется так же, как в отчётах (OwnAddress).
        if (!tunnelAll && direct?.Address is { Length: > 0 })
            lines.Add($"Напрямую: {Where(direct, OwnAddress.Hidden)} — {(hybrid ? "остальные сайты" : "без VPN")}");

        return lines;
    }

    /// <summary>
    /// Выясняет, через что шёл замер и куда он вышел.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Тем же <see cref="TunnelStatus"/>, что и консоль: сервер спрашивается
    /// у самого движка через Clash API, состояние — его же диагностикой,
    /// а страна выхода отдельно от того, шёл ли сам этот запрос через туннель.
    /// Последнее существенно: с поднятым туннелем ответ службы определения
    /// адреса может прийти и по домашнему каналу, и тогда «страна выхода»
    /// описывает провайдера, а не сервер подписки.
    /// </para>
    /// <para>
    /// Цвет несёт смысл. Мёртвый туннель — красный, потому что он отменяет
    /// доверие к целой половине отчёта; выход в России — жёлтый, потому что
    /// связь при этом исправна, а вот сервисы, закрывающиеся от страны,
    /// откажут так же, как без туннеля.
    /// </para>
    /// </remarks>
    private async Task ReadSetupAsync(AppSettings settings, bool enginesRunning, CancellationToken cancellationToken)
    {
        _tunnel = TunnelState.Unknown;

        if (!enginesRunning)
        {
            _setupRow = new SectionRow(
                "Движки остановлены",
                "Видно, что закрыто на самом деле: ни десинк, ни туннель сейчас не вмешиваются.",
                (Brush)FindResource("Muted"));

            return;
        }

        Say("Определяю, через что пойдёт замер…");

        try
        {
            var server = await VpnConnection.Shared.ServerAsync(cancellationToken);

            _tunnel = settings.NeedsProxy
                ? await TunnelStatus.StateAsync(server, cancellationToken)
                : TunnelState.Off;

            // Выход через VPN — замером через сам туннель (вход проверки движка), прямой — без него.
            // Прежде адрес спрашивали у api.ipify.org, которой в «Маршрутах» нет: в «Гибриде» выходило
            // «RU — мимо туннеля», хотя сайты из «Маршрутов» шли через Швецию (владелец 09.12).
            bool tunnelAll = settings.NeedsProxy && settings.Engines.TunnelTakesAll;
            bool hybrid = settings.NeedsProxy && !tunnelAll;

            var vpnExit = settings.NeedsProxy ? await TunnelStatus.ReadTunnelExitAsync(cancellationToken) : null;
            var direct = tunnelAll ? null : await TunnelStatus.ReadDirectExitAsync(cancellationToken);
            var exit = vpnExit ?? new ExitReading { Tunnelled = false };

            // Свой адрес человека запоминаем, чтобы прятать его и в отчётах.
            if (direct is not null)
                OwnAddress.Learn(direct.Address);

            var lines = new List<string>
            {
                $"Режим: {settings.DescribeMode()}",
                $"Пресет: {settings.DescribePreset()}",
            };

            if (settings.NeedsProxy)
            {
                // Флаг-эмодзи окно не рисует; метку подписки — отдельно, в скобках.
                var name = server is null ? "не определён" : StatusView.ShortName(server, SubscriptionBook.Load().Entries.Select(e => e.Name));
                var from = server is not null && name != Zephyron.Subscriptions.CountryTag.Split(server).Name
                    ? Zephyron.Subscriptions.CountryTag.Split(server).Name[(name.Length + Zephyron.Core.SubscriptionNaming.Label.Length)..]
                    : null;

                lines.Add($"Сервер: {name}" + (from is null ? string.Empty : $" ({from})"));
                lines.Add($"VPN: {TunnelHealth.Describe(_tunnel)}");
            }

            lines.AddRange(ExitLines(tunnelAll, hybrid, vpnExit, direct));

            var key = _tunnel == TunnelState.Dead ? "Danger"
                : exit.TunnelExitsDomestically ? "Warn"
                : "Muted";

            if (_tunnel == TunnelState.Dead)
            {
                lines.Add(string.Empty);
                lines.Add("Туннель поднят и не пропускает ничего. Пока это так, вердикты "
                    + "по именам, заведённым в VPN, описывают не сайты, а его — менять "
                    + "по ним маршруты не стоит.");
            }
            else if (exit.TunnelExitsDomestically)
            {
                lines.Add(string.Empty);
                lines.Add("Выход туннеля в России. Связь исправна, но сервисы, закрывающиеся "
                    + "от страны, откажут так же, как без туннеля.");
            }

            _setupRow = new SectionRow("Условия замера", string.Join("\n", lines), (Brush)FindResource(key));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _setupRow = new SectionRow(
                "Условия замера не определены",
                ex.GetBaseException().Message,
                (Brush)FindResource("Muted"));
        }
    }

    /// <summary>
    /// Догоняет итог замером недоставленных имён через действующий туннель.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Отвечает на вопрос, который прямая проба задать не может: имя
    /// уезжает движку именем через служебный вход на петле, и доменные
    /// правила срабатывают так же, как для настоящей программы. Открылось
    /// там, но не открылось в таблице — значит виноват не сервер, а то,
    /// как собран конфиг.
    /// </para>
    /// <para>
    /// Тот же <see cref="BlockCheck.ProbeThroughTunnelAsync"/>, что и в консоли.
    /// Раздел молча не появляется, когда служебного входа нет: он поднимается
    /// выключателем «проверять проход трафика», а перезапускать ради замера
    /// работающие движки нельзя — они несут весь трафик машины.
    /// </para>
    /// </remarks>
    private async Task AddLiveTunnelAsync(List<SectionRow> sections)
    {
        var lost = _reports
            .Where(r => r.Kind == BlockKind.TunnelFailed)
            .Select(r => r.Host)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();

        if (lost.Count == 0)
            return;

        var token = _work?.Token ?? CancellationToken.None;

        try
        {
            if (!await TunnelProbe.IsUpAsync(EnginePorts.CurrentHealthPort(), token))
            {
                sections.Add(new SectionRow(
                    "Через туннель нарочно проверить нечем",
                    "Служебный вход не поднят, а без него не узнать, довозит ли туннель эти "
                    + "имена, когда их отправляют в него намеренно. Включается выключателем "
                    + "«Проверять проход трафика» в настройках туннеля и начинает работать "
                    + "с ближайшего перезапуска движков.",
                    (Brush)FindResource("Muted")));

                View.Sections.ItemsSource = null;
                View.Sections.ItemsSource = sections;
                _sections = sections;

                return;
            }

            var lines = new List<string>();
            int opened = 0;

            foreach (var host in lost)
            {
                token.ThrowIfCancellationRequested();

                var report = await BlockCheck.ProbeThroughTunnelAsync(
                    host, null, EnginePorts.CurrentHealthPort(), token);

                if (report.Kind is BlockKind.None or BlockKind.Forbidden)
                    opened++;

                lines.Add($"{host}: {report.Describe()}"
                    + (report.Why is { Length: > 0 } why ? $" — {why}" : string.Empty));
            }

            // Вывод зависит от исхода, а не печатается один на все случаи.
            // Прежде под таблицей стояло «открылось тут, но не открылось
            // выше», когда тут как раз не открылось ни одно имя, — то есть
            // раздел спорил сам с собой в двух строках подряд.
            var conclusion = opened == lost.Count
                ? "Здесь открылись все, а выше — ни одно. Значит сервер их довозит, "
                  + "и дело в том, как собран конфиг: адрес, fakeip либо порядок правил."
                : opened > 0
                    ? "Часть открылась здесь, но не выше — по этим именам виноват "
                      + "не сервер, а сборка конфига. Остальные не дошли и так."
                    : "Здесь не открылось ни одно — значит дело не в обходе этого имени "
                      + "мимо туннеля. Либо не довозит сервер, либо отвергает сама "
                      + "удалённая сторона.";

            sections.Add(new SectionRow(
                "Те же имена, пущенные в туннель нарочно",
                string.Join("\n", lines)
                + "\n\nЗдесь имя уехало движку именем, через служебный вход на петле. "
                + conclusion,
                (Brush)FindResource("Warn")));

            View.Sections.ItemsSource = null;
            View.Sections.ItemsSource = sections;
            _sections = sections;
        }
        catch (OperationCanceledException)
        {
            // Проверку прервали — догонять нечего.
        }
        catch (Exception ex)
        {
            sections.Add(new SectionRow(
                "Замер через туннель не состоялся",
                ex.GetBaseException().Message,
                (Brush)FindResource("Muted")));

            View.Sections.ItemsSource = null;
            View.Sections.ItemsSource = sections;
            _sections = sections;
        }
    }

    private static string Describe(RoutingMode mode) => mode switch
    {
        RoutingMode.Direct => "напрямую",
        RoutingMode.Desync => "десинк",
        _ => "VPN",
    };
}
