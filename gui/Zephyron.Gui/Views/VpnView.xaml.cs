using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Zephyron.Core;
using Zephyron.Core.Rules;
using Zephyron.Proxy;
using Zephyron.Subscriptions;
using Zephyron.Supervisor;

namespace Zephyron.Gui.Views;

/// <summary>Строка одного сервера подписки.</summary>
public sealed record ServerRow(
    string Tag,
    string Owner,
    string Name,
    string Country,
    Visibility CountryShown,
    BitmapImage? Flag,
    Visibility FlagShown,

    /// <summary>Протокол словом: «Vless».</summary>
    string Protocol,

    /// <summary>Адрес и порт сервера.</summary>
    string Address,
    string Latency,
    Brush Color,
    string ChooseLabel,
    bool CanChoose,

    /// <summary>Можно ли замерить его отдельным пробником.</summary>
    bool Measurable,

    /// <summary>Кнопка «убрать» — только у отдельных ключей.</summary>
    Visibility RemoveShown = Visibility.Collapsed,

    /// <summary>Надёжность справа: «90 %»; пусто — проверок мало (<see cref="ServerHealth.Reliability"/>).</summary>
    string Reliability = "",

    /// <summary>Подсказка к проценту; null — без подсказки, иначе WPF показал бы пустую.</summary>
    string? ReliabilityTip = null,

    Brush? ReliabilityColor = null,

    /// <summary>Хвост подписи: « · замер 3 мин назад», « · идёт замер» или пусто.</summary>
    string Measured = "",

    /// <summary>Плашка протокола из самого сервера: «TLS XHTTP», «Reality TCP».</summary>
    string Chip = "",

    /// <summary>Через этот сервер трафик идёт сейчас — по движку.</summary>
    Visibility NowShown = Visibility.Collapsed,

    /// <summary>Рамка карточки: у выбранного — цветом кнопки «Выбран».</summary>
    Brush? Edge = null,

    /// <summary>Полоски надёжности, от низкой к высокой: залитая — цветом надёжности, пустая — цветом рамки.</summary>
    Brush? Bar1 = null,
    Brush? Bar2 = null,
    Brush? Bar3 = null,
    Brush? Bar4 = null,
    Brush? Bar5 = null,

    /// <summary>Прозрачность: при WARP подписки на паузе — бледнее.</summary>
    double Fade = 1,

    /// <summary>Описание сервера от панели — строкой под именем; пусто — нет.</summary>
    string Description = "",

    /// <summary>Чью копию повторяет сервер под другим именем (<see cref="SubscriptionPool.Copies"/>); null — не копия.</summary>
    string? FakeOf = null)
{
    /// <summary>Имя строки для экранного диктора и UI Automation (иначе — служебная запись типа).</summary>
    public override string ToString() => Name;

    public Visibility FakeShown => FakeOf is null ? Visibility.Collapsed : Visibility.Visible;

    public string? FakeTip => FakeOf is null ? null : $"копия {FakeOf}";

    /// <summary>Мелко под именем: «VLESS · TCP · TLS».</summary>
    public string Spec { get; init; } = string.Empty;

    /// <summary>Подсказка к задержке; null — без подсказки.</summary>
    public string? PingTip { get; init; }

    public Visibility PingDotShown { get; init; } = Visibility.Collapsed;

    public string? DescriptionTip => Description.Length > 0 ? Description : null;

    public Visibility DescriptionShown => Description.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Подпись под именем на узком окне: «Vless, адрес · замер …».</summary>
    public string Detail => $"{Protocol}, {Address}{Measured}";

    /// <summary>Вторая строка колонки адреса на широком окне: «Vless · замер …».</summary>
    public string Sub => $"{Protocol}{Measured}";

    public Visibility ChipShown => Chip.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ChosenShown => CanChoose ? Visibility.Collapsed : Visibility.Visible;

    public Visibility ChooseShown => CanChoose ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// Строка в папке пула (<see cref="ServerPool.Id"/>); <c>null</c> — в папке подписки.
    /// </summary>
    /// <remarks>
    /// В пуле «Выбрать» закрепляет сервер в этом пуле, а не в пуле по умолчанию.
    /// </remarks>
    public string? PoolId { get; init; }

    /// <summary>Задержка в строке: «112 мс» либо «не отвечает»; пусто — не замерялся.</summary>
    public string PingText { get; init; } = "—";

    /// <summary>Цвет задержки: акцент; медленный — предупреждение; молчащий и незамеренный — бледный.</summary>
    public Brush PingBrush { get; init; } = Brushes.Gray;

    public bool IsFavorite { get; init; }

    public string StarText => IsFavorite ? "★" : "☆";

    public Brush StarBrush => IsFavorite ? PickItem.StarOn : (Brush)Application.Current.FindResource("Faint");

    /// <summary>Идёт сейчас либо выбран — вместо «Выбрать» плашка.</summary>
    public Visibility PillShown => NowShown == Visibility.Visible || !CanChoose ? Visibility.Visible : Visibility.Collapsed;

    public string PillText => NowShown == Visibility.Visible ? "идёт сейчас" : "выбран";

    public Visibility ChooseButtonShown => PillShown == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>«убрать» — только у строки в группе.</summary>
    public Visibility PoolRemoveShown => PoolId is null ? Visibility.Collapsed : Visibility.Visible;

    public Visibility StarShown => PoolId is null ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>Папка одной подписки.</summary>
public sealed class SubRow : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Перечитать все привязки папки.</summary>
    /// <remarks>
    /// Папка — один и тот же объект между пересборками, а поля у неё меняются
    /// на месте. Замена в списке тем же объектом привязки не трогает (опыт
    /// 13.10): после 0.15.3 папка так и показывала «читаю…» над прочитанной
    /// подпиской. Поля по одному не извещают — пересборка всё равно меняет
    /// их пачкой.
    /// </remarks>
    public void Refresh() =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(string.Empty));

    public required SubscriptionEntry Entry { get; init; }

    /// <summary>Папка отдельных ключей, а не подписки (0.9.0).</summary>
    public bool IsKeys { get; init; }

    /// <summary>У папки ключей — какой ключ дал какой сервер: по нему ключ и убирают.</summary>
    public IReadOnlyList<KeyServer> KeyServers { get; set; } = [];

    public string Name => Entry.Name;

    public bool Open { get; set; }

    public bool Active { get; set; }

    public string Detail { get; set; } = "загружаю…";

    /// <summary>
    /// Что поставщик шлёт заголовками сверх квоты и срока (15.10, как в Happ):
    /// поддержка, страница подписки, объявление.
    /// </summary>
    public string? SupportUrl { get; set; }

    public string? WebPageUrl { get; set; }

    public string? Announce { get; set; }

    /// <summary>Срок кончается или кончился — строкой цвета предупреждения.</summary>
    public string? Warning { get; set; }

    public Visibility SupportShown => SupportUrl is null ? Visibility.Collapsed : Visibility.Visible;

    public Visibility WebPageShown => WebPageUrl is null ? Visibility.Collapsed : Visibility.Visible;

    public Visibility AnnounceShown => Announce is null ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Вердикт SubscriptionTrust: «Подозрительная» / «Похоже на фальшивую» и причины; <c>null</c> — всё в порядке.</summary>
    public string? Trust { get; set; }

    public bool TrustFake { get; set; }

    public Brush TrustBrush => (Brush)Application.Current.FindResource(TrustFake ? "Danger" : "Warn");

    public Visibility TrustShown => Trust is null ? Visibility.Collapsed : Visibility.Visible;

    public Visibility WarningShown => Warning is null ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>
    /// Полоска расхода, как в Happ (владелец 19.10), и восклицательный знак
    /// при слишком быстром темпе (<see cref="SubscriptionUsage"/>); <c>null</c> —
    /// подписка не прочитана или это папка ключей: у них квоты нет.
    /// </summary>
    public UsageForecast? Usage { get; set; }

    public Visibility UsageShown => Usage is null ? Visibility.Collapsed : Visibility.Visible;

    public string UsageLabel => Usage?.Label ?? string.Empty;

    public string UsageExpires => Usage?.Expires ?? string.Empty;

    /// <summary>Израсходованная часть полоски; без лимита — пустая, как у Happ.</summary>
    public GridLength UsedStar => new(Usage?.Fraction ?? 0, GridUnitType.Star);

    public GridLength LeftStar => new(1 - (Usage?.Fraction ?? 0), GridUnitType.Star);

    public Brush UsageFill => (Brush)Application.Current.FindResource(Usage?.Warning is null ? "AccentFill" : "WarnFill");

    public string? PaceWarning => Usage?.Warning;

    public Visibility PaceShown => Usage?.Warning is null ? Visibility.Collapsed : Visibility.Visible;

    public string UsageTip => Usage is not { } usage
        ? string.Empty
        : $"Израсходовано: {usage.Label}"
            + (usage.PerDay is { } perDay ? $"\nЗа последнюю неделю — {SubscriptionUsage.Size(perDay)} в сутки" : "\nТемп появится, когда накопится история хотя бы за полсуток")
            + (usage.Warning is { } warning ? "\n\n" + warning : string.Empty);

    public string SupportTip => SupportUrl is { } url && url.Contains("t.me/", StringComparison.OrdinalIgnoreCase)
        ? "Связаться с поставщиком в Telegram"
        : "Связаться с поставщиком";

    public IReadOnlyList<ServerRow> Servers { get; set; } = [];

    /// <summary>Серверы в том порядке, в каком их дала подписка.</summary>
    /// <remarks>
    /// Хранится отдельно затем, что сортировка по задержке прежде писалась
    /// поверх исходного списка. Порядок подписки терялся после первого же
    /// нажатия, и «По порядку» возвращало тот же отсортированный список —
    /// кнопка работала ровно один раз.
    /// </remarks>
    public IReadOnlyList<ServerRow> AsGiven { get; set; } = [];

    /// <summary>Все серверы, как их дала подписка, — исходные теги.</summary>
    public IReadOnlyList<ProxyServer> Raw { get; set; } = [];

    /// <summary>
    /// Те же серверы с тегами пула (<see cref="SubscriptionPool.Tag"/>), если
    /// подписка в работе; иначе исходные. По ним выбирают, мерят и судят
    /// о живости — как и сборка конфига, иначе замер лёг бы не на тот сервер.
    /// </summary>
    public IReadOnlyList<ProxyServer> Pooled { get; set; } = [];

    /// <summary>Идёт ли замер именно этой подписки.</summary>
    public bool Checking { get; set; }

    /// <summary>Занят ли замер вообще — хоть этой подпиской, хоть соседней.</summary>
    public bool Busy { get; set; }

    public string CheckLabel => Checking ? "Замер идёт…" : "Замерить серверы подписки";

    /// <summary>
    /// Пока идёт один замер, второй не начинают: каждый поднимает по пять
    /// движков разом, и два прогона вместе дают десять — это уже заметно
    /// машине и ничего не ускоряет.
    /// </summary>
    public bool CanCheck => !Busy && Servers.Count > 0;

    /// <summary>Сколько серверов показано сразу; «Ещё N серверов» добавляет по пятьдесят.</summary>
    public int Limit { get; set; } = 10;

    /// <summary>Идёт поиск и в блоке есть совпадения — блок раскрыт, как бы ни стояла стрелка.</summary>
    public bool Searching { get; set; }

    /// <summary>Показанные серверы: совпавшие с поиском, не больше <see cref="Limit"/>.</summary>
    public IReadOnlyList<ServerRow> Shown { get; set; } = [];

    public int MoreCount { get; set; }

    public bool IsExpanded => Open || Searching;

    public double FoldAngle => IsExpanded ? 0 : -90;

    public Visibility ServersShown => IsExpanded && Shown.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility MoreShown => MoreCount > 0 ? Visibility.Visible : Visibility.Collapsed;

    public string MoreText => $"Ещё {MoreCount} {VpnView.Plural(MoreCount, "сервер", "сервера", "серверов")}";

    public Visibility RefreshShown => IsKeys ? Visibility.Collapsed : Visibility.Visible;

    public Visibility BarShown => Usage is { Fraction: > 0 } ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Строка под именем: расход, срок и число серверов; без квоты — как её назвало чтение.</summary>
    public string Summary
    {
        get
        {
            if (Usage is not { } usage)
                return Detail;

            int n = Servers.Count;

            return string.Join(" · ", new[] { usage.Label, usage.Expires, $"{n} {VpnView.Plural(n, "сервер", "сервера", "серверов")}" }
                .Where(part => !string.IsNullOrWhiteSpace(part)));
        }
    }

    /// <summary>Беда чтения словами (панель молчит, взят запас, не разобралось) — цветом предупреждения.</summary>
    public string? Problem => Detail.Contains("не прочиталась") || Detail.Contains("из запаса") || Detail.Contains("не удалось разобрать")
        ? Detail
        : null;

    public Visibility ProblemShown => Problem is null ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Прозрачность папки: при WARP подписки на паузе — бледнее.</summary>
    public double Fade { get; set; } = 1;


    }

/// <summary>
/// Подписки, их серверы и выключатель туннеля.
/// </summary>
/// <remarks>
/// <para>
/// Подписок может быть несколько, и каждая — своя папка со своими серверами,
/// квотой и сроком. С 0.9.0 движок собирается из пула — всех подписок
/// «в работе» (<see cref="SubscriptionPool"/>), — и автоподбор выбирает
/// из всех сразу. Сервер можно выбрать из любой; выбор из подписки вне работы
/// ставит её в работу, иначе конфиг собрался бы без этого сервера. Теги
/// серверов в работе — теги пула, те же, что у движка (<c>ApplyPool</c>).
/// </para>
/// <para>
/// Замеры хранятся в том же <see cref="ServerHealthCache"/>, который читает
/// консоль, — окно и меню показывают одни цифры.
/// </para>
/// <para>
/// Ссылки не показываются и не пишутся в журнал: они равнозначны паролю.
/// </para>
/// </remarks>
public partial class VpnView : UserControl
{
    private readonly ServerHealthCache _health = ServerHealthCache.Load();

    private SubscriptionBook _book = new();
    private List<SubRow> _rows = [];
    /// <summary>
    /// Замер серверов.
    /// </summary>
    /// <remarks>
    /// Отдельно от чтения подписок, и это не аккуратность ради аккуратности.
    /// Источник был один на оба действия, а раздел перечитывает подписки при
    /// каждом заходе — и отменял этим замер, начатый секундой раньше. Снаружи
    /// это выглядело как «кнопка „Замерить все“ работает через раз».
    /// </remarks>
    private CancellationTokenSource? _work;

    /// <summary>Чтение подписок.</summary>
    private CancellationTokenSource? _reading;

    /// <summary>Открыть добавление подписки при ближайшем показе вкладки.</summary>
    internal static bool OpenAddOnShow { get; set; }

    public VpnView()
    {
        InitializeComponent();
        StatusLook.Attach(StatusBox, Status, StatusMark);

        var look = AppSettings.Load(AppSettings.DefaultPath);
        _sort = Math.Clamp(look.ServerSort, 0, 2);
        _pingVpn = look.PingThroughVpn;
        (_sort switch { 1 => SortPing, 2 => SortName, _ => SortDefault }).IsChecked = true;
        (_pingVpn ? PingVpn : PingTcp).IsChecked = true;
        AliveOnly.IsChecked = _aliveOnly;

        Shelve(NowCard, NowPill);
        Shelve(SubsCard, SubsRight);
        Shelve(PoolsCard, PoolsRight);
        Shelve(WarpHost, WarpRight);

        SubsList.ItemsSource = _subItems;
        PoolsList.ItemsSource = _poolItems;

        // Группы — с первого показа, а не с первой перерисовки: иначе карточка вставала бы скачком.
        _poolsOn = AppSettings.Load(AppSettings.DefaultPath).SelectiveRouting == true;
        PoolsCard.Visibility = _poolsOn ? Visibility.Visible : Visibility.Collapsed;

        Loaded += async (_, _) =>
        {
            // Фокус — на вкладку, иначе Ctrl+V («Из буфера») не дошёл бы до неё:
            // после перехода из меню фокус остаётся на пункте меню.
            Focus();

            // Движок спрашивается сразу, не дожидаясь подписок. Прежде опрос
            // заводился после чтения всех подписок и первый раз срабатывал
            // ещё через 15 с — с лежащей «Основной» карточка оживала
            // через полминуты, и владелец (28.09) видел актуальный сервер
            // только при перезаходе на вкладку.
            var load = LoadAsync();
            _ = ShowExitAsync();
            _settingsStamp = SettingsStamp();
            _exitTimer.Start();
            await load;

            // Быстрый замер до самих серверов (TCP, 3 с) — цифры в списке сразу, как в других клиентах.
            _ = TcpSweepAsync();

            // «VPN» без подписок на «Обзоре»: пришли добавить (StatusView.OnExit).
            if (OpenAddOnShow)
            {
                OpenAddOnShow = false;
                OpenAdd(pasteOnOpen: false);
            }
        };

        Unloaded += (_, _) =>
        {
            _work?.Cancel();
            _reading?.Cancel();
            _exitTimer.Stop();
            _reshowTimer?.Stop();
        };

        _exitTimer.Tick += async (_, _) =>
        {
            // Ушедший раздел гасит свой таймер: включённый таймер держал бы его навсегда.
            if (!IsLoaded)
            {
                _exitTimer.Stop();
                return;
            }

            // Режим, путь или локальный прокси сменили в трее или на другой вкладке.
            var stamp = SettingsStamp();
            if (stamp != _settingsStamp)
            {
                _settingsStamp = stamp;
                Reshow();
            }

            await ShowExitAsync();
            await ProbeExitAsync();
            await RefreshMeasuresAsync();
        };
    }

    /// <summary>
    /// Раз в три секунды, пока вкладка открыта, — какой выход держит движок.
    /// </summary>
    /// <remarks>
    /// Автоподбор переключает выходы сам, по задержке и живости, и показанный
    /// однажды сервер к следующей минуте мог смениться. Опрос — к движку
    /// на localhost, он дешёвый; было 15 с, и смена выхода или запуск движков
    /// доходили до карточки с таким же опозданием.
    /// </remarks>
    private readonly System.Windows.Threading.DispatcherTimer _exitTimer = new() { Interval = TimeSpan.FromSeconds(3) };

    private DateTime _settingsStamp;

    /// <summary>Кладёт элемент с полки в правый слот шапки карточки.</summary>
    private static void Shelve(DependencyObject card, FrameworkElement slot)
    {
        ((Panel)slot.Parent).Children.Remove(slot);
        Slots.SetRight(card, slot);
    }

    private static DateTime SettingsStamp()
    {
        try { return File.GetLastWriteTimeUtc(AppSettings.DefaultPath); }
        catch { return default; }
    }

    /// <summary>Настройки выбора прочитаны хотя бы раз — движок можно спрашивать о выходе.</summary>
    private bool _picked;

    /// <summary>
    /// Дописывает в строку автоподбора сервер, через который трафик идёт сейчас.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Просьба владельца 26.09. Строка говорила «через быстрейший из живых», но
    /// какой это сервер, было видно только в <c>zy status</c>: тот же вечер
    /// через «Польшу» висело каждое третье соединение, и понять, с каким
    /// выходом беда, из окна было нельзя.
    /// </para>
    /// <para>
    /// Спрашиваем сам движок, а не настройки: 23.09 в настройках стояло
    /// «авто», а движок держался WARP из своего кэша. Если движок держит не то,
    /// что сказано в настройках, строка это называет.
    /// </para>
    /// </remarks>
    /// <summary>Что движок ответил в последний раз: выход и выбран ли он сам.</summary>
    private (bool Running, string? Server, bool Automatic) _live;

    private bool _asking;

    private async Task ShowExitAsync()
    {
        if (!IsLoaded || !_picked)
            return;

        if (!EnginesRunning)
        {
            bool wasRunning = _live.Running;
            _live = (false, null, false);

            if (wasRunning)
                Reshow();
            else
                ShowCurrent();

            return;
        }

        // Опрос чаще, чем движок иной раз отвечает: не копим вопросы в очередь.
        if (_asking)
            return;

        _asking = true;
        (string? server, bool automatic) answer;

        try
        {
            answer = await TunnelStatus.CurrentExitAsync(CancellationToken.None);
        }
        finally
        {
            _asking = false;
        }

        var (server, automatic) = answer;

        if (!IsLoaded)
            return;

        bool moved = _live.Server != server || !_live.Running;
        _live = (true, server, automatic);

        // «Сейчас» у строки выхода — переезжает вместе с ним.
        if (moved)
            Reshow();
        else
            ShowCurrent();

    }

    /// <summary>Живая проверка текущего выхода: тег, ответил ли, задержка и когда.</summary>
    private (string Tag, bool Ok, double? Ms, DateTimeOffset At)? _probe;

    private bool _probing;
    private int _probeTick;

    /// <summary>Каждый какой тик таймера выхода (3 с) проверять выход: раз в 15 с.</summary>
    private const int ProbeEvery = 5;

    /// <summary>
    /// Пока вкладка открыта — один запрос через движок к текущему выходу.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Владелец 08.10: карточка выхода «должна отображать сервер и его статус
    /// в реальном времени». Имя движок называл и прежде (раз в 3 с), а «В работе»
    /// значило только «движки запущены», задержка же была последним замером —
    /// иной раз получасовой давности. Сторож, который проверяет выход сам,
    /// у владельца выключен («Проверка сервера выключена»).
    /// </para>
    /// <para>
    /// Один запрос к одному выходу раз в 15 с и сразу при смене выхода — не залп
    /// (AGENTS.md, «Продавцов не бить залпом»): сторож делает так же раз в 30 с,
    /// Happ — 2–4 сервера в минуту. Пока идёт «Замерить все», не проверяем.
    /// Удачный замер движок помнит и сам; неудачный — нет, поэтому ответ
    /// держим здесь и накладываем поверх (<see cref="Seen"/>).
    /// </para>
    /// </remarks>
    private async Task ProbeExitAsync()
    {
        var (running, tag, _) = _live;

        if (!running || tag is null || _probing || _measuring.Count > 0
            || tag.StartsWith("auto", StringComparison.OrdinalIgnoreCase) || tag == TunnelBypass.DirectTag)
        {
            return;
        }

        // Новый выход — сразу; тот же — раз в ProbeEvery тиков.
        if (_probe?.Tag == tag && ++_probeTick % ProbeEvery != 0)
            return;

        _probeTick = 0;
        _probing = true;

        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);

            using var api = new ClashApi();
            var delay = await api.MeasureAsync(tag, Ping.UrlOf(settings), Ping.TimeoutOf(settings), CancellationToken.None);

            if (!IsLoaded)
                return;

            _probe = (tag, delay is not null, delay?.TotalMilliseconds, DateTimeOffset.Now);
            ShowCurrent();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            // Движок не ответил на сам вопрос — о выходе это ничего не говорит.
        }
        finally
        {
            _probing = false;
        }
    }

    /// <summary>Сколько назад, с секундами: «8 с», «2 мин» — проверка идёт раз в 15 с.</summary>
    private static string SecondsAgo(DateTimeOffset at)
    {
        var passed = DateTimeOffset.Now - at;

        return passed.TotalSeconds < 60 ? $"{Math.Max(0, passed.TotalSeconds):0} с" : $"{passed.TotalMinutes:0} мин";
    }

    /// <summary>Примечание надзора о туннеле: «временная замена…»; <c>null</c> — нет.</summary>
    private static string? StandInRemark() =>
        SupervisorState.Load(SupervisorState.DefaultPath)?.Services
            .FirstOrDefault(s => s.Name == "sing-box")?.Remark;

    /// <summary>
    /// Карточка «Сейчас»: флаг, имя выхода, откуда он и как выбран, плашка состояния.
    /// </summary>
    /// <remarks>
    /// Имя — у движка, если он работает: показывать надо то, через что идёт трафик, а не то, что выбрано
    /// в настройках, — они расходятся до перезапуска. Движки стоят — выбранный сервер или просьба выбратьа.
    /// </remarks>
    private void ShowCurrent()
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);
        var (running, live, _) = _live;

        // При включённом WARP закреплён он (Warp.PreferredExit).
        var preferred = Warp.PreferredExit(settings);
        bool pinned = !string.IsNullOrWhiteSpace(preferred);
        var tag = running ? live : preferred;

        // Автоподбор ещё не выбрал: «auto-latency» именем сервера не показываем.
        bool choosing = running && tag is not null && tag.StartsWith("auto", StringComparison.OrdinalIgnoreCase);

        if (choosing)
            tag = null;

        bool desyncOnly = !running && DesyncOnly;

        var found = tag is null
            ? default
            : _rows.SelectMany(r => r.Pooled.Select(s => (Owner: r.Entry.Name, Server: s)))
                .Concat(Warp.Exits().Select(s => (Owner: "WARP", Server: s)))
                .FirstOrDefault(x => x.Server.Tag == tag);

        var sub = new List<string>();

        if (tag is null)
        {
            CurrentName.Text = choosing || !running ? "Выберите сервер" : "Выход без названия";

            if (running && !choosing)
                sub.Add("движок не назвал выход");

            ShowFlag(string.Empty);
        }
        else
        {
            var (country, name) = CountryTag.Split(tag);
            CurrentName.Text = tag == "direct" ? "Мимо VPN"
                : tag == Warp.MasqueTag ? "Cloudflare WARP" : name.Length > 0 ? name : tag;

            if (tag == Warp.MasqueTag)
                ShowCloud();
            else
                ShowFlag(country);

            CurrentFlag.ToolTip = ExitNote(tag, country);

            if (found.Owner is { } owner && owner != "WARP")
                sub.Add(owner);
            else if (tag == Warp.MasqueTag)
                sub.Add("бесплатно, без подписки");

            if (running)
            {
                var how = tag == "direct" ? "серверы не ответили — сайты идут напрямую, VPN вернётся сам" : TunnelStatus.Standing(tag, preferred) switch
                {
                    ExitStanding.Pinned => "выбран вами",
                    ExitStanding.Other => StandInRemark() ?? "выбор вступит в силу после перезапуска",
                    _ => null,
                };

                if (how is not null)
                    sub.Add(how);
            }
        }

        if (!running)
            sub.Add(desyncOnly ? "в режиме «Десинк» туннель не запускается" : pinned ? "поднимется вместе с движками" : "движки не запущены");

        if (tag is not null && ExitNote(tag, CountryTag.Split(tag).Country) is { } exit)
            sub.Add(exit);

        CurrentSub.Text = string.Join(" · ", sub);

        // Живая проверка этого выхода (ProbeExitAsync) — если есть и свежая.
        var probe = running && tag is not null && _probe is { } p && p.Tag == tag
            && DateTimeOffset.Now - p.At < TimeSpan.FromMinutes(1)
            ? p
            : ((string Tag, bool Ok, double? Ms, DateTimeOffset At)?)null;

        NowPill.Style = (Style)FindResource(probe is { Ok: false } ? "PillBad" : running ? "PillOk" : "Pill");
        NowPill.Content = probe switch
        {
            { Ok: true, Ms: { } ms } => $"работает · {ms:0} мс",
            { Ok: true } => "работает",
            { Ok: false } => "не отвечает",
            _ => running ? "работает" : desyncOnly ? "туннель не включён" : "выключен",
        };

        CurrentTech.Text = found.Server is { } server ? $"{server.ProtocolName} · {Transport(server)}" : string.Empty;
    }

    /// <summary>Защита и транспорт словами, как их пишут продавцы: «TLS XHTTP», «Reality TCP».</summary>
    private static string Transport(ProxyServer server)
    {
        var security = server.Security?.ToLowerInvariant() switch
        {
            "tls" => "TLS",
            "reality" => "Reality",
            null or "" or "none" => null,
            var other => other,
        };

        var transport = string.IsNullOrWhiteSpace(server.Transport) ? null : server.Transport.ToUpperInvariant();

        // У протоколов на QUIC, у MASQUE и WireGuard транспорт свой и словом
        // из ссылки не называется.
        transport = server.Protocol switch
        {
            ProxyProtocol.Masque => "HTTP/2",
            ProxyProtocol.Hysteria2 or ProxyProtocol.Hysteria or ProxyProtocol.Tuic => "QUIC",
            ProxyProtocol.Wireguard => "UDP",
            _ => transport,
        };

        var parts = new[] { security, transport }.Where(p => !string.IsNullOrEmpty(p));
        var text = string.Join(" ", parts);

        return text.Length > 0 ? text : "—";
    }

    /// <summary>У WARP вместо флага облачко.</summary>
    private void ShowCloud()
    {
        CurrentFlag.SetResourceReference(Border.BackgroundProperty, "Chip");
        CurrentCountry.Text = string.Empty;
        CurrentCloud.Visibility = Visibility.Visible;
    }

    /// <summary>«Выход: Германия» — только если замер знает страну и она не совпадает с флагом в имени.</summary>
    private static string? ExitNote(string tag, string flagCountry)
    {
        if (ExitCountry.Of(tag) is not { } code || string.Equals(code, flagCountry, StringComparison.OrdinalIgnoreCase))
            return null;

        string name;

        try { name = new System.Globalization.RegionInfo(code).DisplayName; }
        catch (ArgumentException) { name = code; }

        return $"Выход: {name} (фактический, по замеру)";
    }

    /// <summary>Флаг картинкой, а нет картинки — буквами страны.</summary>
    private void ShowFlag(string country)
    {
        CurrentCloud.Visibility = Visibility.Collapsed;

        var flag = country.Length == 2 ? FlagImages.For(country) : null;

        if (flag is not null)
        {
            CurrentFlag.Background = new ImageBrush(flag) { Stretch = Stretch.UniformToFill };
            CurrentCountry.Text = string.Empty;
        }
        else
        {
            CurrentFlag.SetResourceReference(Border.BackgroundProperty, "Chip");
            CurrentCountry.Text = country.Length == 2 ? country : "•";
        }
    }

    private async Task LoadAsync(bool force = false)
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        ShowPick(settings);

        _book = SubscriptionBook.Load();

        // Перенос старой строки WARP в выключатель мог поправить настройки —
        // перечитываем, иначе карточка покажет состояние до переноса.
        settings = AppSettings.Load(AppSettings.DefaultPath);
        ShowWarp(settings);
        _ = VerifyWarpAsync(settings, TimeSpan.FromSeconds(45));

        // Запасы подписок, убранных раньше, — в том числе до того, как их
        // начали стирать при удалении (30.09). Пустая книга не в счёт: так же
        // выглядит испорченный файл, и чистка по ней стёрла бы всё.
        if (_book.Entries.Count > 0)
            KeepReserves(_book, settings);

        _rows = _book.Entries
            .Select(entry => new SubRow
            {
                Entry = entry,
                Open = entry.Open,
                Active = entry.Working,
            })
            .ToList();

        // Отдельные ключи — последней папкой, как и последним источником пула:
        // порядок тот же, что у сборки конфига, иначе метки пула разошлись бы.
        if (_book.Keys.Count > 0)
        {
            _rows.Add(new SubRow
            {
                Entry = new SubscriptionEntry { Name = KeyRing.Name, Url = string.Empty, InPool = _book.KeysInPool },
                IsKeys = true,
                Open = true,
                Active = _book.KeysInPool,
            });
        }

        ShowPage();

        if (_rows.Count == 0)
        {
            // Выход WARP говорит о себе карточкой выше; «приостановлены» без подписок не бывает.
            // Строка «Подписок и ключей нет» с кнопкой «Добавить» уже стоит наверху — не повторяем.
            Status.Text = TunnelPaths.Of(settings) == TunnelPath.Vpn
                ? "Подписок нет. Добавьте подписку или ключ — без них у туннеля нет серверов."
                : string.Empty;

            return;
        }

        // Прежнее чтение прерываем. Оно могло висеть на мёртвой панели,
        // и без этого второе нажатие просто вставало за первым в очередь.
        //
        // Свой источник, а не общий с замером. Общий и был причиной того,
        // что «Замерить все» работало через раз: раздел перечитывает подписки
        // при каждом заходе, отменял этим общий токен — и замер, начатый
        // секундой раньше, обрывался на первом же сервере. Снаружи выглядело
        // как «кнопка срабатывает не всегда».
        _reading?.Cancel();
        _reading = new CancellationTokenSource();

        var token = _reading.Token;

        try
        {
            // Разные панели — разом, одна панель — по очереди (SubscriptionPool.ByPanel):
            // три запроса в одну секунду с одного адреса панели не нравятся, а по одной
            // на всех молчащая панель держала бы соседей.
            //
            // Ждущие называются по имени: при зависшей панели «Обновляю подписки…»
            // не говорит даже того, которая не отвечает. Их серверы из запаса
            // видны в строках уже сейчас (FillAsync).
            bool everyRead = true;
            var waiting = _rows.Where(r => !r.IsKeys).Select(r => r.Entry.Name).ToList();

            void ShowWaiting() => Status.Text = waiting.Count switch
            {
                0 => string.Empty,
                1 => $"Обновляю подписку «{waiting[0]}»…",
                _ => $"Обновляю подписки: «{string.Join("», «", waiting)}»…",
            };

            ShowWaiting();

            // Продолжения FillAsync — в потоке окна: строки, флаг и список
            // ждущих меняются по одному, хоть панели и отвечают вперемешку.
            await SubscriptionPool.ByPanel(_rows, r => r.IsKeys ? string.Empty : r.Entry.Url, async row =>
            {
                token.ThrowIfCancellationRequested();

                everyRead &= await FillAsync(row, settings, token, force);

                waiting.Remove(row.Entry.Name);
                ShowWaiting();
            });

            // Теги пула — до чистки замеров: замеры подписок в работе лежат
            // под ними, и чистка по исходным тегам выбросила бы их.
            ApplyPool(settings);
            FillWarpCountry(settings);
            FillWarpDetour(settings);

        // Не блокирует выбор: только предупреждает, что последние проверки WARP молчали.
        WarpBlockedNote.Visibility = Zephyron.Proxy.WarpReach.LooksBlocked() ? Visibility.Visible : Visibility.Collapsed;

            // Замеры исчезнувших серверов — вон, иначе файл копит их вечно,
            // а по ним судят о свежести всего списка. Звала это только
            // консоль; окно не звало ни разу (найдено 23.09).
            //
            // Только когда прочитались все подписки: не ответившая сейчас
            // лишилась бы замеров своих серверов, которые никуда не делись.
            // WARP в подписках не значится, и его выход сохраняется отдельно.
            if (everyRead && _rows.Count > 0)
            {
                _health.KeepOnly(_rows
                    .SelectMany(r => r.AsGiven)
                    .Select(s => s.Tag)
                    .Concat(Warp.Exits().Select(e => e.Tag)));
                _health.Save();
            }

            int servers = _rows.Sum(r => r.Servers.Count);

            // Числа — в сводке у заголовка; здесь только беда.
            Status.Text = servers == 0 && _rows.Count > 0 && _path == TunnelPath.Vpn
                ? "Ни одна подписка не вернула серверов."
                : string.Empty;
        }
        catch (OperationCanceledException)
        {
            Status.Text = "Чтение остановлено.";
        }
        catch (Exception ex)
        {
            Status.Text = "Не удалось обновить: " + ex.GetBaseException().Message;
        }
        finally
        {
            Redraw();
        }
    }

    /// <summary>Читает одну подписку и заполняет её папку.</summary>
    /// <returns>Прочиталась ли: ответила и разобралась.</returns>
    private async Task<bool> FillAsync(SubRow row, AppSettings settings, CancellationToken cancellationToken, bool force = false)
    {
        // Папка ключей: читать нечего, ключи уже здесь — только разобрать.
        if (row.IsKeys)
        {
            var (parsed, errors) = KeyRing.Parse(_book.Keys);

            row.KeyServers = parsed;
            row.Raw = parsed.Select(k => k.Server).ToList();
            row.Pooled = row.Raw;
            row.AsGiven = Rows(row.Raw.Where(s => s.IsUsableOutbound).ToList(), row.Entry.Name, settings);
            row.Servers = InChosenOrder(row.AsGiven);

            row.Detail = $"{Count(parsed.Count, "ключ", "ключа", "ключей")}"
                + (errors.Count > 0 ? $" · не разобрались: {errors.Count} — {errors[0]}" : string.Empty);

            Redraw();
            await Task.CompletedTask;
            return true;
        }

        try
        {
            // Запас — сразу, пока спрашивается панель: серверы лежащей панели видны, а не «читаю…».
            if (await Task.Run(() => SubscriptionPool.KeptWhileAsking(row.Entry.Url, force, DateTimeOffset.Now), cancellationToken)
                is { } kept)
            {
                var (shown, _) = Take(row, kept.Info, settings);
                row.Detail = $"обновляю… · серверы из запаса {When(kept.At)} · {shown} серверов";
                Redraw();
            }

            // Чтение и разбор — в фоне. Без Task.Run разбор шёл продолжением
            // на главном потоке: замер 28.09 — паузы окна по 70–166 мс, пока
            // приходили подписки, прямо посреди появления раздела.
            //
            // Свежий запас (моложе получаса) берётся без сети — тем же
            // чтением, что у движка; к панели идут ⟳ и «Обновить».
            var read = await Task.Run(
                () => SubscriptionPool.ReadOneAsync(row.Entry.Url, force, cancellationToken), cancellationToken);

            if (read.Info is not { } info)
                throw new SubscriptionUnreadException(read.Error ?? "панель молчит");

            var (usable, skipped) = Take(row, info, settings);
            var when = When(read.At ?? DateTimeOffset.Now);

            // Из запаса — так и сказано, с причиной: иначе лежащая панель
            // выглядела бы живой подпиской с часовой давности временем.
            var parts = new List<string>
            {
                read.Source == SubscriptionReadSource.Reserve
                    ? $"{read.Error ?? "панель не отозвалась"} — серверы из запаса {when}"
                    : $"обновлена {when}",
                $"{usable} серверов",
            };

            if (skipped > 0)
                parts.Add($"ещё {skipped} sing-box не поддерживает");

            // Поставщик перенёс подписку — ссылка в книге новая, и в этой
            // книге тоже: вкладка держит свою и записала бы старую обратно.
            if (read.Source != SubscriptionReadSource.Reserve)
            {
                SubscriptionBook.Follow(_book, row.Entry.Url, info.NewUrl);
                SubscriptionNotices.RemindExpiry(row.Entry.Name, row.Entry.Url, info);
            }

            // Основная панель молчала, а запасной адрес поставщика ответил.
            if (read.Source == SubscriptionReadSource.Panel && read.Error is { } rescued)
                parts.Add(rescued);

            // Пусто, а панель ответила — причина называется. Молча выходило
            // «0 серверов · 14 дн» (issue #3), и понять, что сломан разбор,
            // а не подписка, было нечем.
            if (usable == 0 && info.Errors.Count > 0)
            {
                parts.Add("не удалось разобрать: " + info.Errors[0]);
                Journal.Write("подписка", $"«{row.Entry.Name}» ответила, но серверов 0: "
                    + string.Join("; ", info.Errors.Take(3)));
            }

            row.Detail = string.Join(" · ", parts);
            Redraw();

            if (read.Source == SubscriptionReadSource.Reserve)
                Journal.Write("подписка", $"«{row.Entry.Name}»: {read.Error ?? "панель не отозвалась"}, взят запас {when}");

            // Ответила, но не разобралась — не прочиталась: её серверы
            // никуда не делись, и их замеры трогать нельзя. Запас — тоже
            // не прочтение: что у панели сейчас, неизвестно.
            return read.Source != SubscriptionReadSource.Reserve
                && !(usable == 0 && info.Errors.Count > 0);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Чтение оборвали мы сами — повторным заходом в раздел. Это не
            // сбой подписки, и в её строке ему не место: скажет цикл выше.
            throw;
        }
        catch (Exception ex)
        {
            row.Raw = [];
            row.Pooled = [];
            row.AsGiven = [];
            row.Servers = [];
            row.Usage = null;

            // Срок HttpClient приходит той же отменой, что и наша, и прежде
            // читался как «The operation was canceled» — неотличимо от
            // прерванного чтения. Это медленная или мёртвая панель.
            row.Detail = ex is OperationCanceledException
                ? $"не прочиталась: панель не ответила за {SubscriptionClient.DefaultTimeout.TotalSeconds:0} с"
                : "не прочиталась: " + (ex is SubscriptionUnreadException ? ex.Message : ex.GetBaseException().Message);

            // В журнал — чтобы «периодически не читалась» можно было
            // разобрать задним числом. Без ссылки: она равносильна паролю.
            Journal.Write("подписка", $"«{row.Entry.Name}» {row.Detail}");
        }

        Redraw();
        return false;
    }

    /// <summary>Кладёт в строку серверы, квоту и заголовки подписки — из ответа панели или из запаса.</summary>
    /// <returns>Сколько серверов годятся sing-box и сколько отброшено.</returns>
    private (int Usable, int Skipped) Take(SubRow row, SubscriptionInfo info, AppSettings settings)
    {
        var usable = info.Servers.Where(s => s.IsUsableOutbound).ToList();

        // Теги пула ставятся, когда прочитаны все (ApplyPool): метка
        // зависит от соседних подписок. До того — исходные.
        row.Raw = info.Servers;
        row.Pooled = info.Servers;
        row.AsGiven = Rows(usable, row.Entry.Name, settings);
        row.Servers = InChosenOrder(row.AsGiven);

        // Квота и срок — полоской под именем; темп — по истории расхода, которую пишет каждое чтение панели.
        row.Usage = SubscriptionUsage.Forecast(info, SubscriptionUsage.Samples(row.Entry.Url), DateTimeOffset.Now);

        // Ключи (KeyRing) заголовков не шлют: у них этих полей нет и не будет.
        row.SupportUrl = info.SupportUrl;
        row.WebPageUrl = info.WebPageUrl;
        row.Announce = info.Announce;
        row.Warning = info.ExpiryWarningText(DateTimeOffset.Now);

        var verdict = Zephyron.Subscriptions.SubscriptionTrust.Assess(info, DateTimeOffset.Now);
        row.TrustFake = verdict.Level == Zephyron.Subscriptions.TrustLevel.Fake;
        row.Trust = verdict.Level == Zephyron.Subscriptions.TrustLevel.Ok ? null
            : (row.TrustFake ? "Похоже на фальшивую" : "Подозрительная")
              + (verdict.Reasons.Count > 0 ? ": " + string.Join("; ", verdict.Reasons) : string.Empty);

        return (usable.Count, info.Servers.Count - usable.Count);
    }

    /// <summary>«14:05» сегодняшнее, «21.10 14:05» прежнее.</summary>
    private static string When(DateTimeOffset moment)
    {
        var at = moment.LocalDateTime;
        return at.Date == DateTime.Today ? $"{at:HH:mm}" : $"{at:dd.MM HH:mm}";
    }

    /// <summary>
    /// Ставит серверам подписок в работе теги пула — те же, что у движка.
    /// </summary>
    /// <remarks>
    /// Тем же <see cref="SubscriptionPool.Tag"/>, что и сборка конфига, и в том
    /// же порядке подписок: разойдись теги окна и движка, «выбрать» закреплял
    /// бы сервер, которого в конфиге нет, а замер ложился бы не туда.
    /// Подписки вне работы остаются с исходными тегами — в пуле их нет.
    /// Не прочитавшаяся сейчас подписка в расчёт не входит, а движок взял бы
    /// её из запаса; метка у совпавшего имени тогда может разойтись до
    /// следующего чтения — это известное ограничение.
    /// </remarks>
    private void ApplyPool(AppSettings settings)
    {
        var working = _rows.Where(r => r.Active && r.Raw.Count > 0).ToList();
        var tags = SubscriptionPool.Tag(working.Select(r => (r.Entry.Name, r.Raw)).ToList());

        foreach (var row in _rows)
        {
            int index = working.IndexOf(row);

            row.Pooled = index < 0
                ? row.Raw
                : row.Raw.Select((server, j) => server with { Tag = tags[index][j] }).ToList();

            row.AsGiven = Rows(row.Pooled.Where(s => s.IsUsableOutbound).ToList(), row.Entry.Name, settings);

            // Показ — под своим именем из подписки, а тег — пула. Двойник
            // носит тег того, кого повторяет: у Trust «🇩🇪 Германия 🚀» —
            // тот же узел, что первый в «Авто-подборе локации», и без этого
            // в папке стояли бы две строки с одним и тем же чужим именем.
            var own = row.Raw.Where(s => s.IsUsableOutbound).ToList();

            // Копии: тот же узел под другим именем внутри подписки — «fake server» с подсказкой, чью копию он повторяет.
            var copies = SubscriptionPool.Copies([(row.Entry.Name, row.Raw)])[0]
                .Where((_, j) => row.Raw[j].IsUsableOutbound).ToList();

            if (own.Count == row.AsGiven.Count)
            {
                row.AsGiven = row.AsGiven
                    .Select((shown, j) =>
                    {
                        var (country, name) = CountryTag.Split(own[j].Tag);
                        var flag = country.Length == 2 ? FlagImages.For(country) : null;

                        return shown with
                        {
                            Name = WithoutChip(name.Length > 0 ? name : own[j].Tag, shown.Chip),
                            Country = country,
                            Flag = flag,
                            CountryShown = country.Length == 0 || flag is not null ? Visibility.Collapsed : Visibility.Visible,
                            FlagShown = flag is null ? Visibility.Collapsed : Visibility.Visible,
                            FakeOf = copies[j],
                        };
                    })
                    .ToList();
            }

            if (row.IsKeys)
                row.AsGiven = row.AsGiven.Select(s => s with { RemoveShown = Visibility.Visible }).ToList();

            row.Servers = InChosenOrder(row.AsGiven);
        }

        Redraw();
        ShowCurrent();
    }

    private IReadOnlyList<ServerRow> Rows(
        IReadOnlyList<ProxyServer> servers,
        string owner,
        AppSettings settings)
    {
        var rows = servers.Select(server =>
        {
            var (country, name) = CountryTag.Split(server.Tag);

            // WARP выпускает в ближайшем городе Cloudflare, из России — в Москве
            // (замер 01.10: loc=RU, colo=DME). Флага в имени нет, а имя менять
            // нельзя — к нему привязана учётная запись в кэше движка.
            if (server.IsSelfRegistering && country.Length == 0)
                country = "RU";

            var flag = country.Length == 2 ? FlagImages.For(country) : null;
            var chip = Transport(server);
            chip = chip == "—" ? string.Empty : chip;

            var row = new ServerRow(
                server.Tag,
                owner,
                WithoutChip(name, chip),
                country,

                // Ровно одно из двух: картинка либо буквы. Показать оба
                // значило бы сказать одно и то же дважды в одной строке.
                country.Length == 0 || flag is not null ? Visibility.Collapsed : Visibility.Visible,
                flag,
                flag is null ? Visibility.Collapsed : Visibility.Visible,
                server.ProtocolName,
                $"{server.Host}:{server.Port}",
                string.Empty,
                Brushes.Transparent,
                "выбрать",
                true,
                server.IsMeasurable,
                Chip: chip,
                Description: server.Description ?? string.Empty)
            {
                Spec = Spec(server),
            };

            return Decorate(row, settings);
        });

        // Сортировка здесь не применяется: список отдаётся в порядке подписки,
        // а порядок показа выбирается в Reshow. Иначе исходный порядок негде
        // было бы взять обратно.
        return rows.ToList();
    }

    /// <summary>
    /// Всё в строке сервера, что зависит от замеров, выбора и движка, — заново
    /// при каждой перерисовке.
    /// </summary>
    /// <remarks>
    /// Одно место на чтение подписки и на перерисовку: прежде эти два пути
    /// красили строку каждый по-своему. Возраст замера считается здесь же —
    /// иначе «замер 17 мин назад» висел бы и на только что замеренном.
    /// </remarks>
    private ServerRow Decorate(ServerRow server, AppSettings settings)
    {
        bool chosen = server.Tag == settings.PreferredServer;
        bool known = server.Measurable || Seen(server.Tag) is not null;

        // Незамеряемого пробником меряет сам движок — и тогда у него обычный
        // замер, как у всех. «Только в работе» остаётся лишь на то время,
        // пока движки стоят и спросить некого.
        var latency = known ? Latency(server.Tag) : "замерится, когда обход запущен";

        var (reliability, tip, color, bars) = ReliabilityOf(server.Tag);
        var (pingText, pingBrush, pingTip, dot) = PingLook(server.Tag, known);
        var empty = (Brush)FindResource("Border");
        Brush Bar(int n) => n <= bars ? color : empty;

        var (running, live, _) = _live;

        return server with
        {
            Color = (Brush)FindResource(known ? Key(server.Tag) : "Faint"),
            PingText = pingText,
            PingBrush = pingBrush,
            PingTip = pingTip,
            PingDotShown = dot ? Visibility.Visible : Visibility.Collapsed,
            IsFavorite = settings.FavoriteServers.Contains(server.Tag, StringComparer.Ordinal),
            Latency = latency,
            ChooseLabel = chosen ? "выбран" : "выбрать",
            CanChoose = !chosen,
            Measured = Measured(server.Tag),
            Reliability = reliability,
            ReliabilityTip = tip,
            ReliabilityColor = color,
            Bar1 = Bar(1),
            Bar2 = Bar(2),
            Bar3 = Bar(3),
            Bar4 = Bar(4),
            Bar5 = Bar(5),
            NowShown = running && live == server.Tag ? Visibility.Visible : Visibility.Collapsed,
            Edge = (Brush)FindResource(chosen ? "AccentEdge" : "Divider"),
            Fade = _paused ? 0.55 : 1,
        };
    }

    /// <summary>Задержка до самого сервера (TCP) по тегу — быстрый замер при открытии и по «Замерить все».</summary>
    private readonly Dictionary<string, double?> _tcp = new(StringComparer.Ordinal);

    private async Task TcpSweepAsync()
    {
        try
        {
            // Все серверы подписок, а не только тех, что в работе: TCP ничего не стоит движку.
            var servers = _rows.SelectMany(row => row.Raw.Count > 0 ? row.Raw : row.Pooled)
                .Where(s => s.IsUsableOutbound)
                .DistinctBy(s => s.Tag)
                .ToList();

            if (servers.Count == 0)
                return;

            var found = await TcpPing.MeasureManyAsync(servers, TimeSpan.FromSeconds(3), CancellationToken.None);

            foreach (var (tag, ms) in found)
                _tcp[tag] = ms;

            if (IsLoaded)
                Reshow();
        }
        catch (Exception)
        {
            // Быстрый замер — подсказка, не обязательство: не вышел — остаются замеры через туннель.
        }
    }

    /// <summary>
    /// Задержка для строки: «23 мс» с точкой цвета. Сначала замер через туннель; нет его —
    /// время до самого сервера (TCP), бледнее и с подсказкой; молчит и то и другое — «—».
    /// </summary>
    private (string Text, Brush Color, string? Tip, bool Dot) PingLook(string tag, bool known)
    {
        var faint = (Brush)FindResource("Faint");
        double? tcp = _tcp.TryGetValue(tag, out var t) ? t : null;

        // Выбран TCP — только время до сервера, как в v2rayN (владелец 06.12).
        if (!_pingVpn)
        {
            return _tcp.ContainsKey(tag)
                ? tcp is { } ms
                    ? ($"{ms:0} мс", (Brush)FindResource(ms > 200 ? "Warn" : "Ok"),
                        "Время до сервера (TCP), как в v2rayN. Работает ли через сервер VPN, этот замер не говорит — для этого «Через VPN».", true)
                    : ("—", faint, "Не ответил на TCP. У Hysteria2, TUIC и WireGuard TCP нет — их меряет «Через VPN».", false)
                : ("—", faint, "ещё не замеряли — «Замерить все»", false);
        }

        return Seen(tag) switch
        {
            // Подпись говорит, что меряли: v2rayN показывает время до сервера (TCP) — оно всегда меньше,
            // и 40 мс там против 150 здесь читались как поломка (аудит 05.12).
            { Success: true, LatencyMs: { } ms } and var seen =>
                ($"{ms:0} мс", (Brush)FindResource(ms > 250 || seen.Flaky ? "Warn" : "Ok"),
                    "Время ответа сайта через этот сервер (проверочный запрос через VPN). Это не ping: время до самого сервера, как в v2rayN, всегда меньше.", true),
            { Success: true } => ("откликается", (Brush)FindResource("Ok"), null, true),
            { Success: false } when tcp is { } ms =>
                ($"{ms:0} мс", (Brush)FindResource("Muted"), "Сервер на связи, но сайты через него не открылись на последней проверке.", false),
            { Success: false } => ("—", faint, "не ответил на замер", false),
            _ when tcp is { } ms => ($"{ms:0} мс", (Brush)FindResource("Ok"), "Время до сервера. Через VPN ещё не проверяли.", true),
            _ => ("—", faint, known ? "ещё не замеряли" : "замерится, когда обход запущен", false),
        };
    }

    /// <summary>Мелко под именем: «VLESS · TCP · TLS».</summary>
    internal static string Spec(ProxyServer server)
    {
        string? security = server.Security?.ToLowerInvariant() is null or "" or "none" ? null : server.Security!.ToUpperInvariant();
        string? transport = server.Protocol switch
        {
            ProxyProtocol.Masque => "HTTP/2",
            ProxyProtocol.Hysteria2 or ProxyProtocol.Hysteria or ProxyProtocol.Tuic => "QUIC",
            ProxyProtocol.Wireguard => "UDP",
            _ => string.IsNullOrWhiteSpace(server.Transport) ? null : server.Transport.ToUpperInvariant(),
        };

        return string.Join(" · ", new[] { server.ProtocolName.ToUpperInvariant(), transport, security }.Where(p => !string.IsNullOrEmpty(p)));
    }

    /// <summary>
    /// Имя без хвоста, повторяющего плашку протокола: «Германия — TLS XHTTP» → «Германия».
    /// </summary>
    /// <remarks>
    /// Плашка берётся из самого сервера, а не из имени (12.10): так она есть
    /// и у подписок, не пишущих протокол в имени. Хвост срезается, только
    /// если он с плашкой совпадает; иначе — «Польша — XDNS» — имя остаётся
    /// целиком: что там написал продавец, мы не знаем.
    /// </remarks>
    internal static string WithoutChip(string name, string chip)
    {
        if (chip.Length == 0 || !name.EndsWith(chip, StringComparison.OrdinalIgnoreCase))
            return name;

        var head = name[..^chip.Length].TrimEnd();
        var trimmed = head.TrimEnd('—', '–', '-', '|', '·', ':', ',').TrimEnd();

        // Срезаем только хвост за разделителем: «VLESS TLS XHTTP» без
        // разделителя — само имя, а не подпись к нему.
        return trimmed.Length > 0 && trimmed.Length < head.Length ? trimmed : name;
    }

    /// <summary>Серверы идут в порядке подписки.</summary>
    private static IReadOnlyList<ServerRow> InChosenOrder(IReadOnlyList<ServerRow> rows) => rows;

    /// <summary>Порядок (0 — как в подписке, 1 — по пингу, 2 — по имени) и способ пинга — из настроек.</summary>
    private int _sort;
    private bool _pingVpn;

    /// <summary>«Только отвечающие» — на время работы окна.</summary>
    private static bool _aliveOnly;

    /// <summary>Пинг строки выбранным способом; <c>null</c> — не ответил или не замеряли.</summary>
    private double? PingOf(ServerRow row) => _pingVpn
        ? Seen(row.Tag) is { Success: true, LatencyMs: { } ms } ? ms : null
        : _tcp.TryGetValue(row.Tag, out var tcp) ? tcp : null;

    /// <summary>Замеряли выбранным способом, и сервер не ответил.</summary>
    private bool Silent(ServerRow row) => _pingVpn
        ? Seen(row.Tag) is { Success: false }
        : _tcp.TryGetValue(row.Tag, out var tcp) && tcp is null;

    private void OnSort(object sender, RoutedEventArgs e)
    {
        _sort = SortPing.IsChecked == true ? 1 : SortName.IsChecked == true ? 2 : 0;
        _aliveOnly = AliveOnly.IsChecked == true;
        Save(s => s with { ServerSort = _sort });
        ShowPage();
    }

    /// <summary>Способ пинга: строки пересобираются (подпись и цвет), а TCP, если его ещё не мерили, меряется сразу.</summary>
    private void OnPingWay(object sender, RoutedEventArgs e)
    {
        _pingVpn = PingVpn.IsChecked == true;
        Save(s => s with { PingThroughVpn = _pingVpn });
        Reshow();

        if (!_pingVpn && _tcp.Count == 0)
            _ = TcpSweepAsync();
    }

    private static void Save(Func<AppSettings, AppSettings> change)
    {
        try
        {
            change(AppSettings.Load(AppSettings.DefaultPath)).Save(AppSettings.DefaultPath);
        }
        catch (Exception)
        {
            // Не записалось — выбор действует до закрытия окна.
        }
    }

    /// <summary>Списки вкладки: подписки (с поиском и пределом строк) и группы — по месту, без замены источника.</summary>
    /// <remarks>
    /// Блоки — те же объекты между пересборками: замена коллекции сбрасывала бы прокрутку, а блок, чьи поля
    /// поменялись на месте, извещает сам (<see cref="SubRow.Refresh"/>). Строки серверов — новые записи на каждой пересборке.
    /// </remarks>
    private void ShowPage()
    {
        var q = _query;
        var subs = new List<SubRow>();

        foreach (var row in _rows)
        {
            row.Fade = _paused ? 0.55 : 1;

            IEnumerable<ServerRow> found = q.Length == 0 ? row.Servers : row.Servers.Where(s => Matches(s, q));

            if (_aliveOnly)
                found = found.Where(s => PingOf(s) is not null);

            // По пингу — отвечающие по возрастанию, затем незамеренные, затем молчащие. Мигание не в счёт:
            // «Сначала стабильные» ставили 353 мс выше 163 мс, и сортировка казалась сломанной (06.12).
            found = _sort switch
            {
                1 => found.OrderBy(s => PingOf(s) is not null ? 0 : Silent(s) ? 2 : 1).ThenBy(s => PingOf(s) ?? double.MaxValue),
                2 => found.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase),
                _ => found,
            };

            // Избранные (звёздочка) — наверху подписки при любой сортировке (владелец 08.12: вместо «Быстрой смены»).
            found = found.OrderBy(s => s.IsFavorite ? 0 : 1);

            List<ServerRow> matched = [.. found];

            row.Searching = q.Length > 0 && matched.Count > 0;
            row.Shown = [.. matched.Take(row.Limit)];
            row.MoreCount = matched.Count - row.Shown.Count;

            if (q.Length == 0 || matched.Count > 0)
                subs.Add(row);
        }

        foreach (var pool in _poolRows)
            pool.Fade = _paused ? 0.55 : 1;

        Sync(_subItems, subs, row => row.Refresh());
        Sync(_poolItems, _poolRows, row => row.Refresh());

        SubSearch.Visibility = _rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SubsEmpty.Text = _rows.Count == 0
            ? "Подписок пока нет. Нажмите «Добавить» и вставьте ссылку из бота или сайта вашего VPN."
            : "Ничего не нашлось.";
        SubsEmpty.Visibility = _rows.Count == 0 || subs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static bool Matches(ServerRow server, string query) =>
        server.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || server.Tag.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || server.Description.Contains(query, StringComparison.CurrentCultureIgnoreCase);

    /// <summary>Приводит коллекцию к списку на месте: те же объекты остаются и перечитывают привязки.</summary>
    private static void Sync<T>(System.Collections.ObjectModel.ObservableCollection<T> target, IReadOnlyList<T> items, Action<T> refresh)
        where T : class
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (i >= target.Count)
                target.Add(items[i]);
            else if (!ReferenceEquals(target[i], items[i]))
                target[i] = items[i];
            else
                refresh(items[i]);
        }

        while (target.Count > items.Count)
            target.RemoveAt(target.Count - 1);
    }

    private readonly System.Collections.ObjectModel.ObservableCollection<SubRow> _subItems = [];
    private readonly System.Collections.ObjectModel.ObservableCollection<PoolRow> _poolItems = [];

    /// <summary>Строка поиска по серверам.</summary>
    private string _query = string.Empty;

    private void OnSubSearch(object sender, TextChangedEventArgs e)
    {
        _query = SubSearch.Text.Trim();
        ShowPage();
    }

    /// <summary>«Ещё N серверов» — следующие пятьдесят.</summary>
    private void OnMoreServers(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: SubRow row })
            return;

        row.Limit += 50;
        ShowPage();
    }

    /// <summary>Подписки на паузе — туннель идёт через WARP.</summary>
    private bool _paused;

    private void Redraw()
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        // Группы — из тех же строк подписок, уже раскрашенных.
        ShowPools(settings);
        ShowPage();


        // Надпись — по тому, что раскрыто, а не по прошлому нажатию: вкладка пересоздаётся при каждом заходе,
        // а раскрытые блоки хранятся в книге.
        ShowAllButton.Content = _rows.Count > 0 && _rows.All(r => r.Open) ? "Свернуть все" : "Раскрыть все";
    }

    private DispatcherTimer? _reshowTimer;
    private DateTime _reshowAllowedAt;

    /// <summary>
    /// Пересборка на каждом ответе замера — но не чаще, чем окно её тянет.
    /// </summary>
    /// <remarks>
    /// 12.10 у владельца подписка на 403 сервера: «Замерить все» пересобирал
    /// весь список (455 карточек заново) на каждый ответ, и поток окна был
    /// занят 59 с подряд — окно «зависло полностью». Теперь пересборка —
    /// не чаще раза в секунду и не раньше, чем через четыре своих
    /// длительности: окно занято ею не больше пятой части времени.
    /// Последний ответ замера показывается пересборкой после него.
    /// </remarks>
    private void ReshowSoon()
    {
        // Ответ замера пришёл уже ушедшему разделу: включённый таймер держал бы его навсегда.
        if (!IsLoaded)
            return;

        var now = DateTime.UtcNow;

        if (now >= _reshowAllowedAt)
        {
            ReshowTimed();
            return;
        }

        if (_reshowTimer is { IsEnabled: true })
            return;

        _reshowTimer ??= new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        _reshowTimer.Interval = _reshowAllowedAt - now;
        _reshowTimer.Tick -= OnReshowTimer;
        _reshowTimer.Tick += OnReshowTimer;
        _reshowTimer.Start();
    }

    private void OnReshowTimer(object? sender, EventArgs e)
    {
        _reshowTimer?.Stop();

        if (IsLoaded)
            ReshowTimed();
    }

    private void ReshowTimed()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Reshow();

        var pause = TimeSpan.FromTicks(Math.Max(TimeSpan.FromSeconds(1).Ticks, clock.Elapsed.Ticks * 4));
        _reshowAllowedAt = DateTime.UtcNow + pause;
    }

    /// <summary>Пересобирает строки серверов, не перечитывая подписки.</summary>
    private void Reshow()
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        // Выходы WARP живут в карточке, а не в списке, и общий обход строк
        // их не касается — пересобираем отдельно, иначе замер по ним виден
        // только после перезахода на вкладку.
        ShowWarp(settings);
        
        foreach (var row in _rows)
        {
            row.Active = row.Entry.Working;

            // Раскладка считается от исходного порядка, а не от показанного:
            // иначе она накапливается сама на себе и вернуться некуда.
            row.Servers = InChosenOrder(row.AsGiven)
                .Select(server => Decorate(server, settings))
                .ToList();
        }

        Redraw();
        ShowCurrent();
    }

    /// <summary>Хвост подписи сервера: возраст замера или «идёт замер».</summary>
    /// <remarks>
    /// Считается заново при каждой перерисовке, а не один раз при чтении
    /// подписки. Иначе «замер 17 мин назад» так и висел до перезахода
    /// на вкладку — в том числе на сервере, который только что замерили.
    /// </remarks>
    private string Measured(string tag)
    {
        if (_measuring.Contains(tag))
            return " · идёт замер";

        return Seen(tag) is { } known ? $" · замер {Ago(known.CheckedAt)}" : string.Empty;
    }

    /// <summary>Теги, которые замеряются прямо сейчас.</summary>
    private readonly HashSet<string> _measuring = new(StringComparer.Ordinal);

    /// <summary>Последние удачные замеры, как их помнит движок (ClashApi.HistoryAsync).</summary>
    private IReadOnlyDictionary<string, (double Ms, DateTimeOffset At)> _engine =
        new Dictionary<string, (double, DateTimeOffset)>();

    /// <summary>
    /// Замер сервера для показа — свежий из двух: файла и движка.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Владелец 30.09: «почему если настройка раз в минуту, последний замер
    /// 32 минуты назад». Вкладка показывала только файл, а в нём были лишь
    /// её собственные замеры. Теперь туда пишет и сторож, а удачные замеры
    /// автоподбора берутся прямо у движка — без новых соединений к продавцам.
    /// </para>
    /// <para>
    /// Замер движка только для показа и в файл не пишется: неудач движок
    /// не хранит, и история «мигающих» из одних удач врала бы в их пользу.
    /// Жёлтый цвет «мигающего» поэтому по-прежнему считается по файлу.
    /// </para>
    /// </remarks>
    private ServerHealth? Seen(string tag)
    {
        var known = _health.Find(tag);

        if (_engine.TryGetValue(tag, out var engine) && (known is null || known.CheckedAt < engine.At))
        {
            known = (known ?? new ServerHealth { Tag = tag, Success = true, CheckedAt = engine.At })
                with { Success = true, LatencyMs = engine.Ms, CheckedAt = engine.At };
        }

        // Живая проверка текущего выхода свежее всего прочего — и неудачная
        // тоже: её движок не помнит (ProbeExitAsync).
        if (_probe is { } live && live.Tag == tag && (known is null || known.CheckedAt < live.At))
        {
            known = (known ?? new ServerHealth { Tag = tag, Success = live.Ok, CheckedAt = live.At })
                with { Success = live.Ok, LatencyMs = live.Ms, CheckedAt = live.At };
        }

        return known;
    }

    /// <summary>Каждый какой тик таймера выхода (3 с) перечитывать замеры.</summary>
    private const int FreshEvery = 3;

    private int _freshTick;

    /// <summary>
    /// Перечитывает файл замеров и замеры движка; изменилось — перерисовывает.
    /// </summary>
    /// <remarks>
    /// Раз в девять секунд, пока вкладка открыта: сторож пишет раз в минуту
    /// по умолчанию, и чаще перечитывать незачем, а реже — «замер N мин назад»
    /// отставал бы от правды. Перерисовка только при изменении: полный
    /// перебор строк раз в несколько секунд дёргал окно (24.09).
    /// </remarks>
    private async Task RefreshMeasuresAsync()
    {
        if (_freshTick++ % FreshEvery != 0 || _measuring.Count > 0)
            return;

        var before = Stamp();

        _health.Reload();

        if (EnginesRunning)
        {
            using var api = new ClashApi();

            if (await api.HistoryAsync(CancellationToken.None) is { } history)
                _engine = history;
        }
        else
        {
            _engine = new Dictionary<string, (double, DateTimeOffset)>();
        }

        if (Stamp() != before)
            Reshow();
    }

    /// <summary>Отпечаток всех замеров — чтобы понять, есть ли что перерисовывать.</summary>
    private string Stamp() => string.Join("|",
        _health.Entries.Values.Select(e => $"{e.Tag}:{e.CheckedAt.Ticks}:{e.Success}")
            .Concat(_engine.Select(e => $"{e.Key}:{e.Value.At.Ticks}"))
            .Order(StringComparer.Ordinal));

    /// <summary>
    /// Надёжность сервера справа в строке (владелец 12.10) — текст, подсказка, цвет.
    /// </summary>
    /// <remarks>
    /// По файлу замеров, а не по <see cref="Seen"/>: движок помнит одни удачи,
    /// и с его историей процент врал бы в пользу сервера. Ниже 80 % — жёлтым,
    /// как «через раз» (<see cref="ServerHealth.Flaky"/>), ниже 50 — красным.
    /// </remarks>
    private (string Text, string? Tip, Brush Color, int Bars) ReliabilityOf(string tag)
    {
        if (_health.Find(tag) is not { Reliability: { } percent } history)
            return (string.Empty, "Надёжность: проверок пока меньше трёх", (Brush)FindResource("Muted"), 0);

        var tip = $"Надёжность {percent} %: ответил в {history.Recent.Count(ok => ok)} из {history.Recent.Count} "
            + "последних проверок — замеров этой вкладки и сторожа";

        // Пять полосок по 20 %; хоть один ответ — хоть одна полоска.
        int bars = percent == 0 ? 0 : Math.Max(1, (int)Math.Round(percent / 20.0));
        var color = (Brush)FindResource(percent >= 80 ? "Success" : percent >= 50 ? "Warn" : "Danger");

        return ($"{percent} %", tip, color, bars);
    }

    private string Key(string tag) => Seen(tag) switch
    {
        // Отвечает через раз — жёлтым (владелец 29.09): ОБС у SecureWay
        // отвечали 2–3 раза из 5, и зелёный на таком врал бы.
        { Flaky: true } => "Warn",
        { Success: true } => "Success",

        // Обычно отвечает, промахнулась последняя проверка — жёлтым, а не
        // красным: красный рядом с «80 %» читался как «мёртв» (12.10).
        { Success: false, Reliability: >= 80 } => "Warn",
        { Success: false } => "Danger",
        _ => "Faint",
    };

    private string Latency(string tag) => Seen(tag) switch
    {
        { Flaky: true, LatencyMs: { } flaky } => $"{flaky:0} мс · нестабилен",
        { Flaky: true } => "нестабилен",
        { Success: true, LatencyMs: { } ms } => $"{ms:0} мс",
        { Success: true } => "откликается",
        { Success: false, Reliability: >= 80 } => "был сбой",
        { Success: false } => "не отвечает",
        _ => "не замерялся",
    };

    /// <summary>Выход движка — сразу, не дожидаясь таймера.</summary>
    private void ShowPick(AppSettings settings)
    {
        _picked = true;

        _ = ShowExitAsync();
    }

    /// <summary>
    /// Карточка WARP: страна, задержка, ключ и кнопки.
    /// </summary>
    /// <remarks>
    /// С 01.10 WARP — выбор пути, а не запасной выход (Warp.TunnelExits): включён — подписки на паузе.
    /// </remarks>
    private void ShowWarp(AppSettings settings)
    {
        bool on = TunnelPaths.Of(settings) == TunnelPath.Warp;
        bool hasVpn = _book.Entries.Count + (_book.Keys.Count > 0 ? 1 : 0) > 0;
        var file = Warp.FileName();

        var exitServer = Warp.Exits()[0];
        WarpMs.Text = Seen(exitServer.Tag) is { Success: true, LatencyMs: { } ms } ? $"{ms:0} мс" : "—";
        WarpSource.Text = file is null ? "встроенный (aether)" : $"свой файл «{file}»";
        WarpFileRemove.Visibility = file is null ? Visibility.Collapsed : Visibility.Visible;

        WarpWayButton.Content = file is null ? Warp.DescribeWay(Warp.ActiveWay()) : "WireGuard (свой файл)";
        WarpWayButton.IsEnabled = file is null;
        WarpWayButton.ToolTip = file is null
            ? "Протокол и транспорт движка aether: MASQUE HTTP/2 и HTTP/3, WireGuard, gool, классический WARP-in-WARP и MASQUE-in-MASQUE"
            : "Свой файл WARP работает только профилем WireGuard — выбор транспорта недоступен";

        AetherScanButton.Content = AetherScanLabel(settings.AetherScanMode);
        AetherNoizeButton.Content = AetherNoizeLabel(settings.AetherNoize);
        AetherIpButton.Content = AetherIpLabel(settings.AetherIpVersion);
        AetherFragmentToggle.IsChecked = settings.AetherFragment;
        AetherFragmentWgToggle.IsChecked = settings.AetherFragmentWireguard;
        AetherCacheToggle.IsChecked = settings.AetherCacheEdges;
        AetherExitLocBox.Text = AetherService.NormalizeExitLoc(settings.AetherExitLoc) ?? string.Empty;
        AetherFragSizeBox.Text = string.IsNullOrWhiteSpace(settings.AetherFragmentSize) ? "16-32" : settings.AetherFragmentSize.Trim();
        AetherFragDelayBox.Text = string.IsNullOrWhiteSpace(settings.AetherFragmentDelay) ? "2-10" : settings.AetherFragmentDelay.Trim();
        AetherExitLocSecsBox.Text = settings.AetherExitLocSecs > 0
            ? settings.AetherExitLocSecs.ToString(CultureInfo.InvariantCulture) : string.Empty;
        AetherMtuBox.Text = (settings.AetherMtu <= 0 ? 1280 : Math.Clamp(settings.AetherMtu, 576, 1380))
            .ToString(CultureInfo.InvariantCulture);
        AetherMasqueSniBox.Text = settings.AetherMasqueSni ?? string.Empty;
        AetherHandshakeViaBox.Text = settings.AetherHandshakeVia ?? string.Empty;
        AetherManualPeerBox.Text = settings.AetherManualPeer ?? string.Empty;
        AetherGoolPeerBox.Text = settings.AetherGoolPeer ?? string.Empty;
        AetherGoolNat64Box.Text = settings.AetherGoolNat64 ?? string.Empty;
        AetherWiwOuterBox.Text = settings.AetherWiwOuterPeer ?? string.Empty;
        AetherWiwInnerBox.Text = settings.AetherWiwInnerPeer ?? string.Empty;
        AetherMimOuterBox.Text = settings.AetherMimOuterPeer ?? string.Empty;
        AetherMimInnerBox.Text = settings.AetherMimInnerPeer ?? string.Empty;
        AetherUpstreamProxyBox.Text = settings.AetherUpstreamProxy ?? string.Empty;
        AetherCarrierButton.Content = CarrierModeLabel(settings.AetherCarrierMode);
        AetherTorBindBox.Text = string.IsNullOrWhiteSpace(settings.AetherTorBind) ? "127.0.0.1:1820" : settings.AetherTorBind.Trim();
        AetherPsiphonBindBox.Text = string.IsNullOrWhiteSpace(settings.AetherPsiphonBind) ? "127.0.0.1:1821" : settings.AetherPsiphonBind.Trim();
        AetherPsiphonModeButton.Content = PsiphonModeLabel(settings.AetherPsiphonMode);
        AetherPsiphonRegionBox.Text = (settings.AetherPsiphonRegion ?? string.Empty).Trim().ToUpperInvariant();
        AetherTorPtBox.Text = settings.AetherTorPt ?? string.Empty;
        AetherPsiphonBinBox.Text = settings.AetherPsiphonBin ?? string.Empty;
        AetherEchToggle.IsChecked = settings.AetherEch;
        AetherEchDnsBox.Text = settings.AetherEchDns ?? string.Empty;
        AetherEchDomainBox.Text = settings.AetherEchDomain ?? string.Empty;
        AetherTlsVerifyToggle.IsChecked = settings.AetherTlsVerify;
        AetherTlsCiphersBox.Text = settings.AetherTlsCiphers ?? string.Empty;
        AetherTls13CiphersBox.Text = settings.AetherTls13Ciphers ?? string.Empty;
        AetherTlsGroupsBox.Text = settings.AetherTlsGroups ?? string.Empty;
        AetherTlsSigalgsBox.Text = settings.AetherTlsSigalgs ?? string.Empty;
        AetherTlsKeySharesBox.Text = settings.AetherTlsKeyShares ?? string.Empty;
        AetherTlsAlpsButton.Content = AetherAlpsLabel(settings.AetherTlsAlps);
        AetherDisableGreaseToggle.IsChecked = settings.AetherDisableGrease;
        AetherDisableOcspToggle.IsChecked = settings.AetherDisableOcspStapling;
        AetherDisableSctToggle.IsChecked = settings.AetherDisableSct;
        AetherDisableSessionTicketToggle.IsChecked = settings.AetherDisableSessionTicket;
        AetherDisableExtensionPermutationToggle.IsChecked = settings.AetherDisableExtensionPermutation;
        AetherEnableEchGreaseToggle.IsChecked = settings.AetherEnableEchGrease;
        AetherValidateSecsBox.Text = (settings.AetherValidateSecs <= 0 ? 12 : Math.Clamp(settings.AetherValidateSecs, 1, 300))
            .ToString(CultureInfo.InvariantCulture);
        AetherStartupSecsBox.Text = settings.AetherStartupSecs > 0
            ? settings.AetherStartupSecs.ToString(CultureInfo.InvariantCulture) : string.Empty;
        AetherReconnectSecsBox.Text = settings.AetherReconnectSecs > 0
            ? settings.AetherReconnectSecs.ToString(CultureInfo.InvariantCulture) : string.Empty;
        AetherLogLevelButton.Content = AetherLogLevelLabel(settings.AetherLogLevel);
        AetherPerfButton.Content = AetherPerfLabel(settings.AetherPerfProfile);
        AetherStatsToggle.IsChecked = settings.AetherStats;
        AetherStatsSecsBox.Text = (settings.AetherStatsSecs <= 0 ? 60 : Math.Clamp(settings.AetherStatsSecs, 1, 86400))
            .ToString(CultureInfo.InvariantCulture);
        AetherCarrierStrictToggle.IsChecked = settings.AetherCarrierStrict;
        AetherTorBridgeModeButton.Content = TorBridgeModeLabel(settings.AetherTorBridgeMode);
        AetherTorBridgeLinesBox.Text = settings.AetherTorBridgeLines ?? string.Empty;
        AetherTorBridgeFileBox.Text = settings.AetherTorBridgeFile ?? string.Empty;
        AetherTorRelaysButton.Content = TorRelaysLabel(settings.AetherTorRelays);
        AetherTorRelayPortsButton.Content = TorRelayPortsLabel(settings.AetherTorRelayPorts);
        AetherPsiphonCdnIpsBox.Text = settings.AetherPsiphonCdnIps ?? string.Empty;
        AetherPsiphonCdnSniBox.Text = settings.AetherPsiphonCdnSni ?? string.Empty;
        AetherPsiphonCdnSetsBox.Text = settings.AetherPsiphonCdnSets ?? string.Empty;

        FillWarpCountry(settings);
        FillWarpDetour(settings);
        UpdateCarrierWarn(settings);
        FillAetherDiagnostics(settings, probe: false);

        // Замер — руками движка, а он знает WARP, только когда тот в конфиге.
        // Кнопка на месте всегда: пропадая, она не говорила, почему её нет.
        WarpCheckButton.IsEnabled = on && EnginesRunning;
        WarpCheckButton.ToolTip = !on
            ? "Замер пинга WARP доступен, когда туннель идёт через него и движки работают"
            : EnginesRunning
                ? "Проверить отклик WARP"
                : "Замер пинга WARP доступен, когда движки работают";

        AetherEgressButton.IsEnabled = on && EnginesRunning;
        AetherEgressButton.ToolTip = !on
            ? "Туннель идёт не через WARP — проверять SOCKS движка нечего"
            : EnginesRunning
                ? "Запрос cloudflare.com/cdn-cgi/trace через SOCKS движка: фактический IP, страна, colo и сверка с --exit-loc"
                : "Проверка фактического выхода доступна, когда движки работают";
        AetherCarrierEgressButton.Visibility = Warp.IsChainCarrier(settings.AetherCarrierMode)
            ? Visibility.Visible : Visibility.Collapsed;
        AetherCarrierEgressButton.IsEnabled = on && EnginesRunning;
        AetherCarrierEgressButton.ToolTip = !on
            ? "Туннель идёт не через WARP — проверять выход носителя нечего"
            : EnginesRunning
                ? "Запрос cloudflare.com/cdn-cgi/trace через второй SOCKS-выход носителя (Tor/Psiphon внутри WARP)"
                : "Проверка выхода носителя доступна, когда движки работают";
        AetherResetButton.IsEnabled = Warp.FileServer() is null;
        AetherResetButton.ToolTip = Warp.FileServer() is null
            ? "Удалить файлы записей WARP в runtime\\aether — движок зарегистрируется заново"
            : "Установлен свой файл WARP: запись движка получена из него, сброс не нужен";
        AetherUpdateApplyButton.Visibility = _aetherUpdate is { UpdateAvailable: true, Release: not null }
            ? Visibility.Visible : Visibility.Collapsed;
        AetherRollbackButton.Visibility = AetherUpdate.CanRollback() ? Visibility.Visible : Visibility.Collapsed;

        // Подписки не используются, пока туннель не идёт через них — при WARP и в режиме «Десинк».
        _paused = !settings.Engines.Tunnel;
        _path = TunnelPaths.Of(settings);

        ShowPathBlocks(settings, hasVpn);
    }

    private TunnelPath _path;

    /// <summary>Выбор пути наверху и блоки выбранного пути: при VPN — подписки, при WARP — только карточка WARP.</summary>
    private void ShowPathBlocks(AppSettings settings, bool hasVpn)
    {
        var path = _path;

        PickVpn.IsChecked = path == TunnelPath.Vpn;
        PickWarp.IsChecked = path == TunnelPath.Warp;

        ExitNow.Text = path == TunnelPath.Warp
            ? "WARP — замена, если VPN нет: бесплатно, но сайты, закрытые для России, не откроет."
            : "Через выбранный путь идут только сайты из «Маршрутов»."
                + (settings.Engines.Tunnel ? string.Empty : " Сейчас режим «Десинк»: туннель не запускается, режим меняется на «Обзоре».");

        WarpHost.Visibility = path == TunnelPath.Warp ? Visibility.Visible : Visibility.Collapsed;
        VpnColumns.Visibility = path == TunnelPath.Vpn ? Visibility.Visible : Visibility.Collapsed;

    }

    private void OnPickPath(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<TunnelPath>(tag, out var path))
            PickPath(path);
    }

    /// <summary>VPN без подписок и ключей не выбирается — вместо этого открывается добавление.</summary>
    private void PickPath(TunnelPath path)
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        if (!TunnelPaths.CanChoose(settings, path))
        {
            ShowWarp(settings);
            OpenAdd(pasteOnOpen: false);
            return;
        }

        ChoosePath(path);
    }

    /// <summary>Единое применение пути с вкладки: записать, перерисовать, сказать про перезапуск.</summary>
    private void ChoosePath(TunnelPath path)
    {
        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);

            if (!TunnelPaths.CanChoose(settings, path))
            {
                Status.Text = "Для VPN нужна подписка или ключ — добавьте их кнопкой «Добавить подписку».";
                return;
            }

            var next = TunnelPaths.Apply(settings, path);

            if (next != settings)
                next.Save(AppSettings.DefaultPath);

            ShowWarp(next);
            ShowPick(next);
            Reshow();
            ShowPage();

            // Выбор пути не ждёт ручного перезапуска: иначе на экране висят оба пути сразу.
            if (EngineControl.IsRunning)
            {
                Status.Text = $"Переключаю на {TunnelPaths.Name(path)}…";
                _ = ApplyPathAsync(path);
            }
            else
            {
                Status.Text = $"Туннель пойдёт через {TunnelPaths.Name(path)}, когда обход включится.";
            }

            if (path == TunnelPath.Warp)
                _ = VerifyWarpAsync(next, TimeSpan.FromSeconds(90));
        }
        catch (Exception ex)
        {
            Status.Text = "Переключить не удалось: " + ex.GetBaseException().Message;
        }
    }

    private async Task ApplyPathAsync(TunnelPath path)
    {
        var outcome = await EngineControl.RestartAsync("выбор пути на вкладке VPN", CancellationToken.None);

        Status.Text = outcome.Ok
            ? $"Туннель идёт через {TunnelPaths.Name(path)}."
            : "Перезапустить не удалось: " + outcome.Message;
        Reshow();
    }

    /// <summary>Строка выбора страны или посредника WARP: вид, значение, подпись и флаг.</summary>
    public sealed record WarpCountryChoice(string Kind, string? Value, string Label, BitmapImage? Flag, Visibility FlagShown);

    private CancellationTokenSource? _warpWatch;

    private List<WarpCountryChoice> _warpChoices = [];
    private List<WarpCountryChoice> _warpDetourChoices = [];
    private string _warpCountryNote = "";
    private string _warpDetourNote = "";
    private AetherUpdateCheck? _aetherUpdate;

    /// <summary>
    /// «Страна выхода» по нынешнему транспорту: Gool — страны NAT64, HTTP/3 —
    /// регионы помощника рукопожатия. Остальным бесплатный выбор страны не дан:
    /// у них страна меняется посредником подписки.
    /// </summary>
    /// <remarks>
    /// Подсказки честные: регион помощника требует HTTP/3, IPv4, установленного
    /// psiphon-tunnel-core.exe и отсутствия вышестоящего прокси; в reverse-режиме
    /// он не работает вовсе (движок сам ведёт WARP через Tor/Psiphon).
    /// </remarks>
    private void FillWarpCountry(AppSettings settings)
    {
        var way = Warp.ActiveWay();
        var profile = Warp.Ways[way];
        var carrier = Warp.NormalizeCarrier(settings.AetherCarrierMode);
        bool reverse = Warp.IsReverseCarrier(carrier);
        bool gool = profile is Warp.AetherProfile.GoolH2 or Warp.AetherProfile.GoolH3;
        bool helperCapable = profile is Warp.AetherProfile.MasqueH3 or Warp.AetherProfile.GoolH3 or Warp.AetherProfile.MimH3;
        bool helperAllowed = helperCapable && !reverse && !HasUpstream(settings)
            && !IsIpv6Only(settings.AetherIpVersion) && HasPsiphonHelper(settings);

        var choices = new List<WarpCountryChoice>();

        if (gool)
        {
            choices.Add(new("nat64", "auto", "NAT64: авто (NL/GB/FI/US)", null, Visibility.Collapsed));
            choices.Add(new("nat64", "off", "NAT64: напрямую (off)", null, Visibility.Collapsed));

            foreach (var (code, name) in Warp.GoolCountries)
                choices.Add(CountryChoice("nat64", code, $"NAT64: {name} ({code})", code));
        }

        if (helperAllowed)
        {
            choices.Add(new("handshake", "", "Помощник: без помощника", null, Visibility.Collapsed));

            foreach (var (code, name) in Warp.HandshakeRegion)
                choices.Add(CountryChoice("handshake", code, $"Помощник: {name} ({code})", code));
        }

        _warpChoices = choices;
        _warpCountryNote = CountryNote(settings, helperCapable, helperAllowed, reverse);

        if (choices.Count == 0)
        {
            WarpCountryButton.IsEnabled = false;
            WarpCountryButton.Content = "недоступно для этого транспорта";
            WarpCountryButton.ToolTip = "Бесплатный выбор страны есть у Gool (NAT64) и у HTTP/3 (помощник --handshake-via). "
                + "У остальных транспортов страна меняется посредником подписки.";
        }
        else
        {
            WarpCountryButton.IsEnabled = true;
            WarpCountryButton.Content = CountryButtonLabel(settings, gool, helperAllowed);
            WarpCountryButton.ToolTip = gool && helperAllowed
                ? "Страна выхода: NAT64 (--nat64) для gool и регион помощника HTTP/3 (--handshake-via)"
                : gool
                    ? "Страна выхода gool через NAT64 (--nat64): NL, GB, FI, US или напрямую"
                    : "Регион помощника HTTP/3 (--handshake-via): выход остаётся в стране помощника";
        }

        RefreshWarpCountryWarn();

        static WarpCountryChoice CountryChoice(string kind, string value, string label, string? flagCode)
        {
            var flag = flagCode is { Length: 2 } ? FlagImages.For(flagCode) : null;

            return new(kind, value, label, flag, flag is null ? Visibility.Collapsed : Visibility.Visible);
        }
    }

    /// <summary>
    /// «Посредник WARP»: сервер подписки, через который движок выходит к
    /// Cloudflare. Отдельно от страны: у Gool и HTTP/3 страна выбирается сама,
    /// а посредник лишь меняет путь до Cloudflare.
    /// </summary>
    private void FillWarpDetour(AppSettings settings)
    {
        var servers = _rows
            .Where(r => r.Active)
            .SelectMany(r => r.Pooled)
            .Where(Warp.CanCarryWarp)
            .DistinctBy(s => s.Tag)
            .ToList();

        var saved = settings.WarpCountryTag;
        bool reverse = Warp.IsReverseCarrier(settings.AetherCarrierMode);

        var choices = new List<WarpCountryChoice> { new("detour", null, "ближайшая (напрямую)", null, Visibility.Collapsed) };

        foreach (var server in servers)
            choices.Add(DetourChoice(server.Tag, null));

        if (!string.IsNullOrWhiteSpace(saved) && !servers.Any(s => s.Tag.Equals(saved, StringComparison.OrdinalIgnoreCase)))
            choices.Add(DetourChoice(saved, " — сервера нет в подписке"));

        _warpDetourChoices = choices;

        var current = choices.FirstOrDefault(c => c.Value is not null && c.Value.Equals(saved, StringComparison.OrdinalIgnoreCase))
            ?? choices[0];

        WarpDetourButton.IsEnabled = !reverse;
        WarpDetourButton.Content = reverse ? "не используется в reverse-режиме" : current.Label;
        WarpDetourButton.ToolTip = reverse
            ? "В обратном режиме WARP идёт через Tor/Psiphon: вышестоящий прокси и посредник подписки не используются"
            : "Сервер подписки, через который движок выходит к Cloudflare; «ближайшая» — напрямую";

        _warpDetourNote = reverse || string.IsNullOrWhiteSpace(saved) ? string.Empty
            : !servers.Any(s => s.Tag.Equals(saved, StringComparison.OrdinalIgnoreCase))
                ? "Выбранного сервера-посредника нет в подписках: WARP пойдёт через другой выход. Выберите заново или «ближайшая»."
                : Seen(saved) is { Success: false }
                    ? "Выбранный сервер-посредник не отвечает: WARP может выйти в другой стране. Выберите другой или «ближайшая»."
                    : string.Empty;

        RefreshWarpCountryWarn();

        static WarpCountryChoice DetourChoice(string tag, string? note)
        {
            var (country, name) = CountryTag.Split(tag);
            var flag = country.Length == 2 ? FlagImages.For(country) : null;

            return new("detour", tag, (name.Length > 0 ? name : tag) + note, flag,
                flag is null ? Visibility.Collapsed : Visibility.Visible);
        }
    }

    private void RefreshWarpCountryWarn()
    {
        var text = string.Join(" ", new[] { _warpCountryNote, _warpDetourNote }.Where(s => s.Length > 0));

        WarpCountryWarn.Text = text;
        WarpCountryWarn.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Почему регион помощника недоступен — одной строкой, без догадок.</summary>
    private static string CountryNote(AppSettings settings, bool helperCapable, bool helperAllowed, bool reverse)
    {
        if (!helperCapable || helperAllowed)
            return string.Empty;

        if (reverse)
            return "Регион помощника HTTP/3 недоступен в reverse-режиме.";

        if (HasUpstream(settings))
            return "Регион помощника HTTP/3 недоступен, пока задан вышестоящий прокси или посредник подписки.";

        if (IsIpv6Only(settings.AetherIpVersion))
            return "Регион помощника HTTP/3 недоступен при IPv6-only (-6).";

        if (!HasPsiphonHelper(settings))
            return "Регион помощника HTTP/3 недоступен: не найден psiphon-tunnel-core.exe (pt/ рядом с aether или путь в настройках).";

        return string.Empty;
    }

    private static string CountryButtonLabel(AppSettings settings, bool gool, bool helperAllowed)
    {
        var nat64 = Nat64Label(settings.AetherGoolNat64);
        var via = HandshakeLabel(settings.AetherHandshakeVia);

        if (gool && helperAllowed)
            return $"{nat64} · {via}";

        return gool ? nat64 : helperAllowed ? via : "недоступно";
    }

    private static string Nat64Label(string? value)
    {
        var text = (value ?? string.Empty).Trim();

        if (text.Length == 0 || text.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return "NAT64: авто";

        if (text.Equals("off", StringComparison.OrdinalIgnoreCase))
            return "NAT64: напрямую";

        var upper = text.ToUpperInvariant();

        return upper.Length == 2 ? $"NAT64: {CountryName(upper)}" : $"NAT64: {upper}";
    }

    private static string HandshakeLabel(string? value)
    {
        var text = (value ?? string.Empty).Trim();

        if (text.Length == 0)
            return "помощник: без помощника";

        return text.Length == 2 && text.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z')
            ? $"помощник: {CountryName(text.ToUpperInvariant())}"
            : $"помощник: {text}";
    }

    private static bool IsIpv6Only(string? version) =>
        (version ?? string.Empty).Trim().ToLowerInvariant() is "6" or "v6" or "ipv6";

    private static bool HasUpstream(AppSettings settings) =>
        !string.IsNullOrWhiteSpace(settings.WarpCountryTag)
        || (!string.IsNullOrWhiteSpace(settings.AetherUpstreamProxy)
            && IsUpstreamProxy(settings.AetherUpstreamProxy.Trim()));

    private static bool HasPsiphonHelper(AppSettings settings) =>
        HelperAvailable(settings.AetherPsiphonBin, Engines.FindPsiphon);

    private static bool HasTorTransport(AppSettings settings) =>
        HelperAvailable(TransportPath(settings.AetherTorPt), Engines.FindLyrebird);

    private static string? TransportPath(string? value)
    {
        var text = value?.Trim();

        if (string.IsNullOrEmpty(text))
            return null;

        int equals = text.IndexOf('=');

        return equals >= 0 ? text[(equals + 1)..].Trim() : text;
    }

    private static bool HelperAvailable(string? configured, Func<string?> find)
    {
        var path = TransportPath(configured);

        if (string.IsNullOrEmpty(path))
            return find() is not null;

        // Относительный путь движок решает от своего рабочего каталога: не
        // придираемся к нему здесь, а вот явно несуществующий абсолютный виден.
        return !Path.IsPathRooted(path) || File.Exists(path);
    }

    private void OnWarpCountryMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = WarpCountryButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };

        foreach (var choice in _warpChoices)
        {
            var picked = choice;
            menu.Items.Add(Item(string.Empty, choice.Label, () => SetWarpCountry(picked)));
        }

        menu.IsOpen = true;
    }

    private void OnWarpDetourMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = WarpDetourButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };

        foreach (var choice in _warpDetourChoices)
        {
            var picked = choice;
            menu.Items.Add(Item(string.Empty, choice.Label, () => SetWarpCountry(picked)));
        }

        menu.IsOpen = true;
    }

    /// <summary>Режимы-носители aether: обычный WARP, цепочка и обратный режим.</summary>
    private static readonly (string Code, string Label)[] CarrierModes =
    [
        ("direct", "обычный WARP"),
        ("tor", "Tor внутри WARP (второй выход)"),
        ("psiphon", "Psiphon внутри WARP (второй выход)"),
        ("tor-reverse", "WARP через Tor (обратный)"),
        ("psiphon-reverse", "WARP через Psiphon (обратный)"),
    ];

    private static string CarrierModeLabel(string? mode)
    {
        var code = Warp.NormalizeCarrier(mode);

        return CarrierModes.FirstOrDefault(s => s.Code == code).Label ?? CarrierModes[0].Label;
    }

    private void OnAetherCarrierMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = AetherCarrierButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var current = Warp.NormalizeCarrier(AppSettings.Load(AppSettings.DefaultPath).AetherCarrierMode);

        foreach (var (code, label) in CarrierModes)
        {
            var chosen = code;
            menu.Items.Add(Item(string.Empty, label + (code == current ? "  · выбран" : string.Empty), () => SetAetherCarrier(chosen)));
        }

        menu.IsOpen = true;
    }

    private void SetAetherCarrier(string mode)
    {
        try
        {
            var normalized = Warp.NormalizeCarrier(mode);
            var current = AppSettings.Load(AppSettings.DefaultPath);

            if (normalized == Warp.NormalizeCarrier(current.AetherCarrierMode))
                return;

            // Обратный режим несовместим с WireGuard и классическим WARP-in-WARP:
            // выбрать его и оставить несовместимый транспорт значило бы молча
            // получить обычный WARP. Переводим способ на следующий совместимый.
            string extra = string.Empty;

            if (Warp.IsReverseCarrier(normalized) && Warp.FileServer() is null)
            {
                int way = Warp.ActiveWay();

                if (!Warp.CarrierCompatible(Warp.Ways[way], normalized))
                {
                    int next = Warp.NextWay(way, normalized);
                    Warp.WriteWay(next);
                    extra = $" Транспорт переключён на «{Warp.DescribeWay(next)}».";
                }
            }

            SaveAether(s => s with { AetherCarrierMode = normalized },
                $"Режим Tor/Psiphon: {CarrierModeLabel(normalized)}.{extra}");
        }
        catch (Exception ex)
        {
            Status.Text = "Режим Tor/Psiphon не записался: " + ex.GetBaseException().Message;
        }
    }

    private static readonly (string Code, string Label)[] PsiphonModes =
    [
        ("auto", "auto — выбирает Psiphon"),
        ("cdn", "cdn — только через CDN"),
        ("direct", "direct — без фронтинга"),
    ];

    private static string PsiphonModeLabel(string? mode)
    {
        var code = (mode ?? string.Empty).Trim().ToLowerInvariant();

        return PsiphonModes.FirstOrDefault(s => s.Code == code).Label ?? PsiphonModes[0].Label;
    }

    private void OnAetherPsiphonModeMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = AetherPsiphonModeButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var current = (AppSettings.Load(AppSettings.DefaultPath).AetherPsiphonMode ?? string.Empty).Trim().ToLowerInvariant();

        foreach (var (code, label) in PsiphonModes)
        {
            var chosen = code;
            menu.Items.Add(Item(string.Empty, label + (code == current ? "  · выбран" : string.Empty),
                () => SaveAether(s => s with { AetherPsiphonMode = chosen }, $"Форма Psiphon: {label}.")));
        }

        menu.IsOpen = true;
    }

    /// <summary>Режим мостов Tor: default, bridges, off.</summary>
    private static readonly (string Code, string Label)[] TorBridgeModes =
    [
        ("default", "Мосты: решает движок"),
        ("bridges", "Мосты: сразу (--tor-bridges)"),
        ("off", "Мосты: никогда (--no-tor-bridges)"),
    ];

    private static string TorBridgeModeLabel(string? mode)
    {
        var code = AetherService.NormalizeTorBridgeMode(mode);

        return TorBridgeModes.FirstOrDefault(s => s.Code == code).Label ?? TorBridgeModes[0].Label;
    }

    private void OnAetherTorBridgeModeMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = AetherTorBridgeModeButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var current = AetherService.NormalizeTorBridgeMode(AppSettings.Load(AppSettings.DefaultPath).AetherTorBridgeMode);

        foreach (var (code, label) in TorBridgeModes)
        {
            var chosen = code;
            menu.Items.Add(Item(string.Empty, label + (code == current ? "  · выбран" : string.Empty),
                () => SaveAether(s => s with { AetherTorBridgeMode = chosen }, $"Режим мостов Tor: {label}.")));
        }

        menu.IsOpen = true;
    }

    /// <summary>Источник релеев Tor: default (пусто), auto, only, off, число.</summary>
    private static readonly (string Code, string Label)[] TorRelayModes =
    [
        ("", "Релеи: решает движок"),
        ("auto", "Релеи: auto"),
        ("only", "Релеи: only (только onionoo)"),
        ("off", "Релеи: off"),
        ("40", "Релеи: 40 штук"),
        ("80", "Релеи: 80 штук"),
    ];

    private static string TorRelaysLabel(string? value)
    {
        var code = AetherService.NormalizeTorRelays(value) ?? string.Empty;

        return TorRelayModes.FirstOrDefault(s => s.Code == code).Label ?? $"Релеи: {code} шт.";
    }

    private void OnAetherTorRelaysMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = AetherTorRelaysButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var current = AetherService.NormalizeTorRelays(AppSettings.Load(AppSettings.DefaultPath).AetherTorRelays) ?? string.Empty;

        foreach (var (code, label) in TorRelayModes)
        {
            var chosen = code;
            menu.Items.Add(Item(string.Empty, label + (code == current ? "  · выбран" : string.Empty),
                () => SaveAether(s => s with { AetherTorRelays = chosen },
                    code.Length == 0 ? "Релеи Tor: умолчание движка." : $"Релеи Tor: {code}.")));
        }

        menu.IsOpen = true;
    }

    /// <summary>Порты релеев Tor: web (80/443) или any.</summary>
    private static readonly (string Code, string Label)[] TorRelayPortModes =
    [
        ("", "Порты: решает движок"),
        ("web", "Порты: 80/443 (web)"),
        ("any", "Порты: любые (any)"),
    ];

    private static string TorRelayPortsLabel(string? value)
    {
        var code = AetherService.NormalizeTorRelayPorts(value) ?? string.Empty;

        return TorRelayPortModes.FirstOrDefault(s => s.Code == code).Label ?? TorRelayPortModes[0].Label;
    }

    private void OnAetherTorRelayPortsMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = AetherTorRelayPortsButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var current = AetherService.NormalizeTorRelayPorts(AppSettings.Load(AppSettings.DefaultPath).AetherTorRelayPorts) ?? string.Empty;

        foreach (var (code, label) in TorRelayPortModes)
        {
            var chosen = code;
            menu.Items.Add(Item(string.Empty, label + (code == current ? "  · выбран" : string.Empty),
                () => SaveAether(s => s with { AetherTorRelayPorts = chosen },
                    code.Length == 0 ? "Порты релеев Tor: умолчание движка." : $"Порты релеев Tor: {code}.")));
        }

        menu.IsOpen = true;
    }

    /// <summary>Заполнить блок диагностики aether; <paramref name="probe"/> — читать справку и версию движка.</summary>
    private void FillAetherDiagnostics(AppSettings settings, bool probe)
    {
        try
        {
            var report = AetherDiagnostics.Capture(settings, probe: probe);
            AetherDiagText.Text = string.Join(Environment.NewLine, report.Lines());
        }
        catch (Exception ex)
        {
            AetherDiagText.Text = "диагностика aether недоступна: " + ex.GetBaseException().Message;
        }
    }

    private void OnAetherDiagRefresh(object sender, RoutedEventArgs e)
    {
        FillAetherDiagnostics(AppSettings.Load(AppSettings.DefaultPath), probe: true);
        AetherDiagStatus.Text = "Сведения о aether обновлены.";
    }

    private async void OnAetherEgress(object sender, RoutedEventArgs e) => await CheckAetherEgressAsync(carrierOnly: false);

    private async void OnAetherCarrierEgress(object sender, RoutedEventArgs e) => await CheckAetherEgressAsync(carrierOnly: true);

    /// <summary>Проверка фактического выхода через SOCKS движка: WARP и отдельно носитель.</summary>
    private async Task CheckAetherEgressAsync(bool carrierOnly)
    {
        AetherEgressButton.IsEnabled = false;
        AetherCarrierEgressButton.IsEnabled = false;
        AetherDiagStatus.Text = "Проверяю фактический выход через SOCKS движка…";

        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);
            var wiring = AetherWiring.Load();
            var pair = await AetherEgress.CheckAllAsync(settings, wiring);

            IReadOnlyList<string> lines;

            if (carrierOnly)
            {
                lines = pair.Carrier is null
                    ? ["Носитель не выбран: режим обычного WARP."]
                    : [$"Носитель ({pair.CarrierLabel}): {AetherEgress.Describe(pair.Carrier)}"];
            }
            else
            {
                lines = AetherEgress.Describe(pair);
            }

            AetherDiagStatus.Text = string.Join(Environment.NewLine, lines);
        }
        catch (Exception ex)
        {
            AetherDiagStatus.Text = "Проверка выхода не вышла: " + ex.GetBaseException().Message;
        }
        finally
        {
            ShowWarp(AppSettings.Load(AppSettings.DefaultPath));
        }
    }

    private void OnAetherReset(object sender, RoutedEventArgs e)
    {
        if (Warp.FileServer() is not null)
        {
            AetherDiagStatus.Text = "Установлен свой файл WARP: запись aether получена из него, сброс не нужен.";
            return;
        }

        if (!ConfirmDialog.Ask(Window.GetWindow(this), "Сбросить регистрацию aether?",
                "Файлы записей WARP в runtime\\aether будут удалены. Движок зарегистрируется заново при следующем запуске — "
                + "если файлы заняты работающим движком, остановите движки и повторите.",
                "Сбросить", "Отмена", danger: true, defaultNo: true))
            return;

        try
        {
            var removed = AetherIdentity.Reset(AetherIdentity.DefaultDir);

            if (removed.Count == 0)
                AetherDiagStatus.Text = "Файлов записей aether нет — сбрасывать нечего.";
            else
            {
                AetherDiagStatus.Text = "Удалены записи: " + string.Join(", ", removed) + ". Движок зарегистрируется заново.";
                RequestAetherRestart("сброс регистрации aether");
            }
        }
        catch (Exception ex)
        {
            AetherDiagStatus.Text = "Сброс регистрации не вышел: " + ex.GetBaseException().Message;
        }

        ShowWarp(AppSettings.Load(AppSettings.DefaultPath));
    }

    private static string ActiveAetherEngine() => Engines.FindAether() ?? AetherDiagnostics.DefaultEnginePath();

    private async void OnAetherUpdateCheck(object sender, RoutedEventArgs e)
    {
        AetherUpdateCheckButton.IsEnabled = false;
        AetherDiagStatus.Text = "Проверяю обновление ядра aether на GitHub…";

        try
        {
            var check = await AetherUpdate.CheckAsync(enginePath: ActiveAetherEngine());
            _aetherUpdate = check;
            AetherDiagStatus.Text = check.Message;
        }
        catch (Exception ex)
        {
            AetherDiagStatus.Text = "Проверка обновления не вышла: " + ex.GetBaseException().Message;
        }
        finally
        {
            AetherUpdateCheckButton.IsEnabled = true;
            ShowWarp(AppSettings.Load(AppSettings.DefaultPath));
        }
    }

    private async void OnAetherUpdateApply(object sender, RoutedEventArgs e)
    {
        if (_aetherUpdate is not { UpdateAvailable: true, Release: { } release })
            return;

        bool wasRunning = EngineControl.IsRunning;
        AetherUpdateApplyButton.IsEnabled = false;
        AetherUpdateCheckButton.IsEnabled = false;

        try
        {
            if (wasRunning)
            {
                AetherDiagStatus.Text = "Останавливаю движки для замены ядра aether…";
                await EngineControl.StopAsync("обновление ядра aether", CancellationToken.None);
            }

            AetherDiagStatus.Text = $"Скачиваю и проверяю ядро aether {release.Version}…";

            var progress = new Progress<double>(p =>
                AetherDiagStatus.Text = $"Скачиваю ядро aether {release.Version}: {p * 100:0}%");

            var result = await AetherUpdate.ApplyAsync(
                release,
                enginePath: ActiveAetherEngine(),
                settings: AppSettings.Load(AppSettings.DefaultPath),
                progress: progress);

            AetherDiagStatus.Text = result.Message;
            _aetherUpdate = null;
        }
        catch (Exception ex)
        {
            AetherDiagStatus.Text = "Обновление ядра не вышло: " + ex.GetBaseException().Message;
        }
        finally
        {
            if (wasRunning)
            {
                var start = await EngineControl.StartAsync("обновление ядра aether", CancellationToken.None);

                if (!start.Ok)
                    AetherDiagStatus.Text += " Движки не запустились: " + start.Message;
            }

            AetherUpdateApplyButton.IsEnabled = true;
            AetherUpdateCheckButton.IsEnabled = true;
            ShowWarp(AppSettings.Load(AppSettings.DefaultPath));
        }
    }

    private async void OnAetherRollback(object sender, RoutedEventArgs e)
    {
        bool wasRunning = EngineControl.IsRunning;
        AetherRollbackButton.IsEnabled = false;

        try
        {
            if (wasRunning)
            {
                AetherDiagStatus.Text = "Останавливаю движки для отката ядра aether…";
                await EngineControl.StopAsync("откат ядра aether", CancellationToken.None);
            }

            var result = await AetherUpdate.RollbackAsync(enginePath: ActiveAetherEngine());
            AetherDiagStatus.Text = result.Message;
        }
        catch (Exception ex)
        {
            AetherDiagStatus.Text = "Откат ядра не вышел: " + ex.GetBaseException().Message;
        }
        finally
        {
            if (wasRunning)
            {
                var start = await EngineControl.StartAsync("откат ядра aether", CancellationToken.None);

                if (!start.Ok)
                    AetherDiagStatus.Text += " Движки не запустились: " + start.Message;
            }

            AetherRollbackButton.IsEnabled = true;
            ShowWarp(AppSettings.Load(AppSettings.DefaultPath));
        }
    }

    /// <summary>Предупреждения режима-носителя: несовместимость, помощник, двоичные файлы.</summary>
    private void UpdateCarrierWarn(AppSettings settings)
    {
        var carrier = Warp.NormalizeCarrier(settings.AetherCarrierMode);

        if (carrier == Warp.CarrierDirect)
        {
            AetherCarrierWarn.Text = string.Empty;
            AetherCarrierWarn.Visibility = Visibility.Collapsed;
            return;
        }

        var way = Warp.ActiveWay();
        var profile = Warp.Ways[way];
        var notes = new List<string>();

        if (Warp.IsReverseCarrier(carrier))
        {
            if (!Warp.CarrierCompatible(profile, carrier))
            {
                notes.Add(Warp.FileServer() is not null
                    ? "Свой файл WARP работает только WireGuard, а reverse-режим WireGuard не поддерживает: "
                      + "WARP пойдёт обычным путём. Уберите свой файл, чтобы включить обратный режим."
                    : $"Обратный режим требует HTTP/2-транспорт (не WireGuard и не классический gool). "
                      + $"Сейчас выбран «{Warp.DescribeWay(way)}», поэтому WARP пойдёт обычным путём — выберите другой транспорт.");
            }

            if (!string.IsNullOrWhiteSpace(settings.AetherHandshakeVia))
                notes.Add("Handshake via в обратном режиме не действует: помощник работает только с HTTP/3.");

            if (HasUpstream(settings))
                notes.Add("В обратном режиме вышестоящий прокси и посредник подписки не используются: WARP идёт через носитель.");
        }

        if (Warp.CarrierKind(carrier) == "psiphon" && !HasPsiphonHelper(settings))
            notes.Add("psiphon-tunnel-core.exe не найден (pt/ рядом с aether или путь в настройках): Psiphon не запустится.");

        if (Warp.CarrierKind(carrier) == "tor" && !HasTorTransport(settings))
            notes.Add("lyrebird.exe не найден (pt/ рядом с aether или --tor-pt в настройках): мосты Tor могут не подняться.");

        if (settings.AetherCarrierStrict && AetherService.CarrierGate(profile, settings, ActiveAetherEngine()) is { } gate)
            notes.Add("Строгий режим: " + gate + ".");

        AetherCarrierWarn.Text = string.Join(" ", notes);
        AetherCarrierWarn.Visibility = AetherCarrierWarn.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Режимы скана краёв aether: код движка и подпись для человека.</summary>
    private static readonly (string Mode, string Label)[] AetherScans =
    [
        ("turbo", "turbo — быстрый"),
        ("balanced", "balanced — сбалансированный"),
        ("thorough", "thorough — тщательный"),
        ("verified", "verified — с проверкой"),
        ("ironclad", "ironclad — максимальный"),
    ];

    private static string AetherScanLabel(string? mode)
    {
        var code = mode?.Trim().ToLowerInvariant();

        return AetherScans.FirstOrDefault(s => s.Mode == code).Label ?? AetherScans[0].Label;
    }

    private void OnAetherScanMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = AetherScanButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };

        foreach (var (mode, label) in AetherScans)
        {
            var chosen = mode;
            menu.Items.Add(Item(string.Empty, label, () => SetAetherScan(chosen)));
        }

        menu.IsOpen = true;
    }

    private void SetAetherScan(string mode) =>
        SaveAether(s => s with { AetherScanMode = mode }, $"Скан краёв aether: {AetherScanLabel(mode)}.");

    private void OnAetherFragment(object sender, RoutedEventArgs e)
    {
        bool on = ((System.Windows.Controls.Primitives.ToggleButton)sender).IsChecked == true;
        SaveAether(s => s with { AetherFragment = on }, $"Разрез TLS-приветствия aether: {(on ? "включён" : "выключен")}.");
    }

    private void OnAetherCacheEdges(object sender, RoutedEventArgs e)
    {
        bool on = ((System.Windows.Controls.Primitives.ToggleButton)sender).IsChecked == true;
        SaveAether(s => s with { AetherCacheEdges = on }, $"Кэш рабочих краёв aether: {(on ? "включён" : "выключен")}.");
    }

    private void OnAetherExitLoc(object sender, RoutedEventArgs e) => CommitAetherExitLoc();

    private void OnAetherExitLocKey(object sender, KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter)
            return;

        CommitAetherExitLoc();
        e.Handled = true;
    }

    /// <summary>Готовые политики --exit-loc: код-список или отрицание, понятные человеку.</summary>
    private static readonly (string Label, string Value)[] AetherExitPresets =
    [
        ("Без проверки (любая страна)", ""),
        ("Не пускать IR, AZ, RU (!IR,AZ,RU)", "!IR,AZ,RU"),
        ("Не пускать RU, BY, IR, KP (!RU,BY,IR,KP)", "!RU,BY,IR,KP"),
        ("Только Германия и Швеция (DE,SE)", "DE,SE"),
        ("Только NAT64-страны gool (NL,GB,FI,US)", "NL,GB,FI,US"),
        ("Только Европа (DE,NL,GB,FR,SE,FI,PL,EE,LV,LT)", "DE,NL,GB,FR,SE,FI,PL,EE,LV,LT"),
    ];

    private void OnAetherExitPresetMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = AetherExitPresetButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };

        var current = AetherService.NormalizeExitLoc(AppSettings.Load(AppSettings.DefaultPath).AetherExitLoc) ?? string.Empty;

        foreach (var (label, value) in AetherExitPresets)
        {
            var chosen = value;
            menu.Items.Add(Item(string.Empty, label + ((AetherService.NormalizeExitLoc(value) ?? string.Empty) == current ? "  · выбран" : string.Empty),
                () => ApplyAetherExitLoc(chosen, null)));
        }

        menu.IsOpen = true;
    }

    private void CommitAetherExitLoc()
    {
        var input = AetherExitLocBox.Text.Trim();
        var loc = AetherService.NormalizeExitLoc(input);

        if (input.Length > 0 && loc is null)
        {
            Status.Text = "Страны выхода (--exit-loc): DE,SE — только эти; !IR,AZ,RU — все, кроме перечисленных; пусто — без проверки.";
            AetherExitLocBox.Text = (AetherService.NormalizeExitLoc(AppSettings.Load(AppSettings.DefaultPath).AetherExitLoc) ?? string.Empty);
            return;
        }

        ApplyAetherExitLoc(loc, loc);
    }

    private void ApplyAetherExitLoc(string? raw, string? shown)
    {
        var loc = AetherService.NormalizeExitLoc(raw);
        var current = AppSettings.Load(AppSettings.DefaultPath);

        AetherExitLocBox.Text = shown ?? loc ?? string.Empty;

        if (string.Equals(AetherService.NormalizeExitLoc(current.AetherExitLoc) ?? string.Empty, loc ?? string.Empty, StringComparison.Ordinal))
            return;

        SaveAether(s => s with { AetherExitLoc = loc },
            loc is null ? "Страны выхода: без проверки." : $"Страны выхода (--exit-loc): {loc}.");
    }

    private void SaveAether(Func<AppSettings, AppSettings> change, string message)
    {
        try
        {
            var settings = change(AppSettings.Load(AppSettings.DefaultPath));
            settings.Save(AppSettings.DefaultPath);

            // Движок aether читает настройки при запуске: записка надзору
            // перезапускает только его, не трогая туннель и десинк.
            RequestAetherRestart("настройки aether изменены на вкладке VPN");

            ShowWarp(settings);
            Status.Text = message + (EngineControl.IsRunning
                ? " Движок aether перезапустится сам."
                : " Вступит в силу после следующего запуска движков.");
            this.Offer("Настройки aether сохранены");
        }
        catch (Exception ex)
        {
            Status.Text = "Настройка aether не записалась: " + ex.GetBaseException().Message;
        }
    }

    private static void RequestAetherRestart(string reason)
    {
        if (!EngineControl.IsRunning)
            return;

        try
        {
            AetherRestartNote.Write(reason);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Надзор перечитает настройки при следующем перезапуске движков.
        }
    }

    private void OnWarpWayMenu(object sender, RoutedEventArgs e)
    {
        // Свой файл WARP — запись WireGuard из warp.conf: транспорты движку не выбираются.
        if (Warp.FileServer() is not null)
            return;

        var menu = new ContextMenu
        {
            PlacementTarget = WarpWayButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };

        var current = Warp.ReadWay();
        var carrier = Warp.NormalizeCarrier(AppSettings.Load(AppSettings.DefaultPath).AetherCarrierMode);

        // В reverse-режиме WireGuard и классический WARP-in-WARP не работают:
        // предлагаем только совместимые транспорты, а не прячем отказ в журнале.
        foreach (int way in Warp.WaysFor(carrier))
        {
            int picked = way;
            var label = Warp.DescribeWay(way) + (way == current ? "  · выбран" : string.Empty);
            menu.Items.Add(Item(string.Empty, label, () => SetWarpWay(picked)));
        }

        menu.IsOpen = true;
    }

    private void SetWarpWay(int way)
    {
        try
        {
            if (Warp.ReadWay() == way)
                return;

            Warp.WriteWay(way);

            // aether перечитает способ при перезапуске движка; у запущенного
            // туннеля он перезапустится сам по записке надзору.
            RequestAetherRestart($"выбран транспорт aether: {Warp.DescribeWay(way)}");

            var settings = AppSettings.Load(AppSettings.DefaultPath);
            ShowWarp(settings);
            Status.Text = $"Транспорт aether: {Warp.DescribeWay(way)}. "
                + (EngineControl.IsRunning ? "Движок перезапустится сам." : "Вступит в силу после запуска движков.");
            this.Offer("Транспорт aether изменён");
        }
        catch (Exception ex)
        {
            Status.Text = "Транспорт aether не записался: " + ex.GetBaseException().Message;
        }
    }

    private static readonly (string Code, string Label)[] AetherNoizes =
    [
        ("auto", "auto — по протоколу"),
        ("off", "off — выкл"),
        ("light", "light — лёгкий"),
        ("firewall", "firewall — под firewall"),
        ("balanced", "balanced — сбалансированный"),
        ("gfw", "gfw — под GFW"),
        ("aggressive", "aggressive — агрессивный"),
    ];

    private static string AetherNoizeLabel(string? value)
    {
        var code = value?.Trim().ToLowerInvariant();

        return AetherNoizes.FirstOrDefault(s => s.Code == code).Label ?? AetherNoizes[0].Label;
    }

    private void OnAetherNoizeMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = AetherNoizeButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };

        foreach (var (code, label) in AetherNoizes)
        {
            var chosen = code;
            menu.Items.Add(Item(string.Empty, label, () =>
                SaveAether(s => s with { AetherNoize = chosen }, $"Шум aether: {AetherNoizeLabel(chosen)}.")));
        }

        menu.IsOpen = true;
    }

    private static readonly (string Code, string Label)[] AetherIps =
    [
        ("auto", "auto — по сети"),
        ("4", "IPv4 только (-4)"),
        ("6", "IPv6 только (-6)"),
        ("dual", "IPv4 + IPv6 (--dual)"),
    ];

    private static string AetherIpLabel(string? value)
    {
        var code = value?.Trim().ToLowerInvariant();

        return AetherIps.FirstOrDefault(s => s.Code == code).Label ?? AetherIps[0].Label;
    }

    private void OnAetherIpMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = AetherIpButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };

        foreach (var (code, label) in AetherIps)
        {
            var chosen = code;
            menu.Items.Add(Item(string.Empty, label, () =>
                SaveAether(s => s with { AetherIpVersion = chosen }, $"Версия IP aether: {AetherIpLabel(chosen)}.")));
        }

        menu.IsOpen = true;
    }

    private static readonly (string Code, string Label)[] AetherAlps =
    [
        ("", "выкл"),
        ("new", "new (0x44cd)"),
        ("old", "old (0x4469)"),
    ];

    private static string AetherAlpsLabel(string? value)
    {
        var code = value?.Trim().ToLowerInvariant() ?? string.Empty;

        return AetherAlps.FirstOrDefault(s => s.Code == code).Label ?? AetherAlps[0].Label;
    }

    private void OnAetherTlsAlpsMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = AetherTlsAlpsButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };

        foreach (var (code, label) in AetherAlps)
        {
            var chosen = code;
            menu.Items.Add(Item(string.Empty, label, () =>
                SaveAether(s => s with { AetherTlsAlps = chosen }, $"ALPS: {label}.")));
        }

        menu.IsOpen = true;
    }

    private static readonly (string Code, string Label)[] AetherLogLevels =
    [
        ("error", "error"),
        ("warn", "warn"),
        ("info", "info"),
        ("debug", "debug"),
        ("trace", "trace"),
    ];

    private static string AetherLogLevelLabel(string? value)
    {
        var code = value?.Trim().ToLowerInvariant();

        return AetherLogLevels.FirstOrDefault(s => s.Code == code).Label ?? "info";
    }

    private void OnAetherLogLevelMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = AetherLogLevelButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };

        foreach (var (code, label) in AetherLogLevels)
        {
            var chosen = code;
            menu.Items.Add(Item(string.Empty, label, () =>
                SaveAether(s => s with { AetherLogLevel = chosen }, $"Уровень журнала aether: {label}.")));
        }

        menu.IsOpen = true;
    }

    private static readonly (string Code, string Label)[] AetherPerfs =
    [
        ("auto", "auto — по ресурсам"),
        ("low", "low — экономия"),
        ("medium", "medium — обычный"),
        ("high", "high — максимум"),
    ];

    private static string AetherPerfLabel(string? value)
    {
        var code = value?.Trim().ToLowerInvariant();

        return AetherPerfs.FirstOrDefault(s => s.Code == code).Label ?? AetherPerfs[0].Label;
    }

    private void OnAetherPerfMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = AetherPerfButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };

        foreach (var (code, label) in AetherPerfs)
        {
            var chosen = code;
            menu.Items.Add(Item(string.Empty, label, () =>
                SaveAether(s => s with { AetherPerfProfile = chosen }, $"Профиль ресурсов aether: {label}.")));
        }

        menu.IsOpen = true;
    }

    private void OnAetherToggle(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Primitives.ToggleButton { Tag: string name } toggle)
            return;

        bool on = toggle.IsChecked == true;

        switch (name)
        {
            case "AetherFragmentWireguard":
                SaveAether(s => s with { AetherFragmentWireguard = on },
                    $"Разрез TLS-приветствия WireGuard: {(on ? "включён" : "выключен")}.");
                break;
            case "AetherEch":
                SaveAether(s => s with { AetherEch = on }, $"ECH: {(on ? "включён" : "выключен")}.");
                break;
            case "AetherTlsVerify":
                SaveAether(s => s with { AetherTlsVerify = on },
                    $"Проверка TLS-сертификатов: {(on ? "включена" : "выключена")}.");
                break;
            case "AetherDisableGrease":
                SaveAether(s => s with { AetherDisableGrease = on },
                    $"GREASE: {(on ? "убран" : "оставлен")}.");
                break;
            case "AetherDisableOcspStapling":
                SaveAether(s => s with { AetherDisableOcspStapling = on },
                    $"OCSP stapling: {(on ? "убран" : "оставлен")}.");
                break;
            case "AetherDisableSct":
                SaveAether(s => s with { AetherDisableSct = on }, $"SCT: {(on ? "убран" : "оставлен")}.");
                break;
            case "AetherDisableSessionTicket":
                SaveAether(s => s with { AetherDisableSessionTicket = on },
                    $"Session ticket: {(on ? "убран" : "оставлен")}.");
                break;
            case "AetherDisableExtensionPermutation":
                SaveAether(s => s with { AetherDisableExtensionPermutation = on },
                    $"Перемешивание расширений TLS: {(on ? "выключено" : "включено")}.");
                break;
            case "AetherEnableEchGrease":
                SaveAether(s => s with { AetherEnableEchGrease = on },
                    $"GREASE ECH без ключа: {(on ? "включён" : "выключен")}.");
                break;
            case "AetherStats":
                SaveAether(s => s with { AetherStats = on }, $"Статистика трафика: {(on ? "включена" : "выключена")}.");
                break;
            case "AetherCarrierStrict":
                SaveAether(s => s with { AetherCarrierStrict = on },
                    $"Строгий режим носителя: {(on ? "включён" : "выключен")}.");
                break;
        }
    }

    private void OnAetherFieldLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { Tag: string field } box)
            CommitAetherField(box, field);
    }

    private void OnAetherFieldKey(object sender, KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter)
            return;

        if (sender is TextBox { Tag: string field } box)
            CommitAetherField(box, field);

        e.Handled = true;
    }

    private void CommitAetherField(TextBox box, string field)
    {
        var current = AppSettings.Load(AppSettings.DefaultPath);
        var text = box.Text.Trim();
        AppSettings next;
        string message;

        switch (field)
        {
            case "AetherFragmentSize":
            {
                var value = text.Length == 0 ? "16-32" : text;
                if (!IsFragmentRange(value))
                {
                    RejectAetherField($"Размер фрагментов TLS — число или диапазон байт (например, 16-32), не «{text}».");
                    return;
                }
                next = current with { AetherFragmentSize = value };
                message = $"Размер фрагментов TLS: {value} байт.";
                break;
            }
            case "AetherFragmentDelay":
            {
                var value = text.Length == 0 ? "2-10" : text;
                if (!IsFragmentRange(value))
                {
                    RejectAetherField($"Задержка фрагментов TLS — число или диапазон миллисекунд (например, 2-10), не «{text}».");
                    return;
                }
                next = current with { AetherFragmentDelay = value };
                message = $"Задержка фрагментов TLS: {value} мс.";
                break;
            }
            case "AetherExitLocSecs":
                if (!TryParseOptionalSecs(text, 10, 3600, out var exitSecs))
                {
                    RejectAetherField("Перепроверка края — целое число секунд от 10 до 3600 или 0 (умолчание движка).");
                    return;
                }
                next = current with { AetherExitLocSecs = exitSecs };
                message = exitSecs == 0 ? "Перепроверка края: умолчание движка." : $"Перепроверка края: каждые {exitSecs} с.";
                break;
            case "AetherMtu":
                if (text.Length == 0)
                    text = "1280";
                if (!TryParseInt(text, 576, 1380, out var mtu))
                {
                    RejectAetherField("MTU туннеля — целое число от 576 до 1380 (по умолчанию 1280).");
                    return;
                }
                next = current with { AetherMtu = mtu };
                message = $"MTU туннеля aether: {mtu}.";
                break;
            case "AetherMasqueSni":
                next = current with { AetherMasqueSni = text };
                message = text.Length == 0 ? "MASQUE SNI: авто движка." : $"MASQUE SNI: {text}.";
                break;
            case "AetherHandshakeVia":
            {
                var value = text.Length == 2 ? text.ToUpperInvariant() : text;

                if (value.Length > 0 && !(value.Length == 2 && value.All(c => c is >= 'A' and <= 'Z'))
                    && !IsUpstreamProxy(value))
                {
                    RejectAetherField("Handshake via — код страны из двух букв (DE) или socks5:// / http(s):// прокси; пусто — без помощника.");
                    return;
                }

                next = current with { AetherHandshakeVia = value };
                message = value.Length == 0 ? "Handshake via: выкл." : $"Handshake via: {value}.";
                break;
            }
            case "AetherTorBind":
            {
                var value = text.Length == 0 ? "127.0.0.1:1820" : text;

                if (!AetherService.IsBind(value))
                {
                    RejectAetherField("Привязка Tor — хост:порт (например, 127.0.0.1:1820).");
                    return;
                }

                next = current with { AetherTorBind = value };
                message = $"Привязка Tor: {value}; порт уточнит проводка.";
                break;
            }
            case "AetherPsiphonBind":
            {
                var value = text.Length == 0 ? "127.0.0.1:1821" : text;

                if (!AetherService.IsBind(value))
                {
                    RejectAetherField("Привязка Psiphon — хост:порт (например, 127.0.0.1:1821).");
                    return;
                }

                next = current with { AetherPsiphonBind = value };
                message = $"Привязка Psiphon: {value}; порт уточнит проводка.";
                break;
            }
            case "AetherPsiphonRegion":
            {
                var value = text.ToUpperInvariant();

                if (value.Length > 0 && (value.Length != 2 || !value.All(c => c is >= 'A' and <= 'Z')))
                {
                    RejectAetherField("Страна выхода Psiphon — две латинские буквы (например, DE) или пусто.");
                    return;
                }

                next = current with { AetherPsiphonRegion = value };
                message = value.Length == 0 ? "Страна выхода Psiphon: выбирает сам." : $"Страна выхода Psiphon: {value}.";
                break;
            }
            case "AetherTorPt":
            {
                if (text.Length > 0 && TransportPath(text) is not { Length: > 0 })
                {
                    RejectAetherField("Транспорт Tor — путь к двоичному файлу или имя=путь (например, lyrebird.exe).");
                    return;
                }

                next = current with { AetherTorPt = text };
                message = text.Length == 0 ? "Транспорт Tor: из pt/ рядом с aether." : $"Транспорт Tor: {text}.";
                break;
            }
            case "AetherPsiphonBin":
                next = current with { AetherPsiphonBin = text };
                message = text.Length == 0 ? "Psiphon: из pt/ рядом с aether." : $"Psiphon: {text}.";
                break;
            case "AetherTorBridgeLines":
                next = current with { AetherTorBridgeLines = text };
                message = text.Length == 0 ? "Свои мосты Tor: не заданы." : "Свои мосты Tor сохранены.";
                break;
            case "AetherTorBridgeFile":
                next = current with { AetherTorBridgeFile = text };
                message = text.Length == 0 ? "Файл мостов Tor: не задан." : $"Файл мостов Tor: {text}.";
                break;
            case "AetherPsiphonCdnIps":
            {
                var value = AetherService.NormalizePsiphonList(text) ?? string.Empty;
                next = current with { AetherPsiphonCdnIps = value };
                message = value.Length == 0 ? "CDN-адреса Psiphon: встроенные." : "CDN-адреса Psiphon сохранены.";
                break;
            }
            case "AetherPsiphonCdnSni":
            {
                var value = AetherService.NormalizePsiphonList(text) ?? string.Empty;
                next = current with { AetherPsiphonCdnSni = value };
                message = value.Length == 0 ? "CDN SNI Psiphon: встроенные." : "CDN SNI Psiphon сохранены.";
                break;
            }
            case "AetherPsiphonCdnSets":
            {
                var value = AetherService.NormalizePsiphonList(text) ?? string.Empty;
                next = current with { AetherPsiphonCdnSets = value };
                message = value.Length == 0 ? "Наборы CDN Psiphon: все встроенные." : "Наборы CDN Psiphon сохранены.";
                break;
            }
            case "AetherManualPeer":
                next = current with { AetherManualPeer = text };
                message = text.Length == 0 ? "Свой узел aether: авто." : $"Свой узел aether: {text}.";
                break;
            case "AetherGoolPeer":
                next = current with { AetherGoolPeer = text };
                message = text.Length == 0 ? "Узел gool: из регистрации." : $"Узел gool: {text}.";
                break;
            case "AetherGoolNat64":
                next = current with { AetherGoolNat64 = text };
                message = text.Length == 0 ? "NAT64 gool: авто движка." : $"NAT64 gool: {text}.";
                break;
            case "AetherWiwOuterPeer":
                next = current with { AetherWiwOuterPeer = text };
                message = text.Length == 0 ? "Внешний хоп WARP-in-WARP: авто." : $"Внешний хоп WARP-in-WARP: {text}.";
                break;
            case "AetherWiwInnerPeer":
                next = current with { AetherWiwInnerPeer = text };
                message = text.Length == 0 ? "Внутренний хоп WARP-in-WARP: авто." : $"Внутренний хоп WARP-in-WARP: {text}.";
                break;
            case "AetherMimOuterPeer":
                next = current with { AetherMimOuterPeer = text };
                message = text.Length == 0 ? "Внешний хоп MASQUE-in-MASQUE: авто." : $"Внешний хоп MASQUE-in-MASQUE: {text}.";
                break;
            case "AetherMimInnerPeer":
                next = current with { AetherMimInnerPeer = text };
                message = text.Length == 0 ? "Внутренний хоп MASQUE-in-MASQUE: авто." : $"Внутренний хоп MASQUE-in-MASQUE: {text}.";
                break;
            case "AetherUpstreamProxy":
                if (text.Length > 0 && !IsUpstreamProxy(text))
                {
                    RejectAetherField("Вышестоящий прокси — socks5://…, socks5h://…, http://… или https://…; пусто — без него.");
                    return;
                }
                next = current with { AetherUpstreamProxy = text };
                message = text.Length == 0 ? "Вышестоящий прокси: не задан." : $"Вышестоящий прокси: {text}.";
                break;
            case "AetherEchDns":
                next = current with { AetherEchDns = text };
                message = text.Length == 0 ? "DNS для ключа ECH: умолчание движка." : $"DNS для ключа ECH: {text}.";
                break;
            case "AetherEchDomain":
                next = current with { AetherEchDomain = text };
                message = text.Length == 0 ? "Домен ключа ECH: умолчание движка." : $"Домен ключа ECH: {text}.";
                break;
            case "AetherTlsCiphers":
                next = current with { AetherTlsCiphers = text };
                message = text.Length == 0 ? "TLS 1.2 ciphers: умолчание движка." : "TLS 1.2 ciphers сохранены.";
                break;
            case "AetherTls13Ciphers":
                next = current with { AetherTls13Ciphers = text };
                message = text.Length == 0 ? "TLS 1.3 ciphers: умолчание движка." : "TLS 1.3 ciphers сохранены.";
                break;
            case "AetherTlsGroups":
                next = current with { AetherTlsGroups = text };
                message = text.Length == 0 ? "TLS groups: умолчание движка." : "TLS groups сохранены.";
                break;
            case "AetherTlsSigalgs":
                next = current with { AetherTlsSigalgs = text };
                message = text.Length == 0 ? "TLS sigalgs: умолчание движка." : "TLS sigalgs сохранены.";
                break;
            case "AetherTlsKeyShares":
                next = current with { AetherTlsKeyShares = text };
                message = text.Length == 0 ? "TLS key shares: умолчание движка." : "TLS key shares сохранены.";
                break;
            case "AetherValidateSecs":
                if (text.Length == 0)
                    text = "12";
                if (!TryParseInt(text, 1, 300, out var validate))
                {
                    RejectAetherField("Проверка дата-плоскости — целое число секунд от 1 до 300.");
                    return;
                }
                next = current with { AetherValidateSecs = validate };
                message = $"Проверка дата-плоскости: {validate} с.";
                break;
            case "AetherStartupSecs":
                if (!TryParseOptionalSecs(text, 5, 600, out var startup))
                {
                    RejectAetherField("Дедлайн запуска — целое число секунд от 5 до 600 или 0 (умолчание движка).");
                    return;
                }
                next = current with { AetherStartupSecs = startup };
                message = startup == 0 ? "Дедлайн запуска: умолчание движка." : $"Дедлайн запуска: {startup} с.";
                break;
            case "AetherReconnectSecs":
                if (!TryParseOptionalSecs(text, 1, 600, out var reconnect))
                {
                    RejectAetherField("Пауза переподключения — целое число секунд от 1 до 600 или 0 (умолчание движка).");
                    return;
                }
                next = current with { AetherReconnectSecs = reconnect };
                message = reconnect == 0 ? "Пауза переподключения: умолчание движка." : $"Пауза переподключения: {reconnect} с.";
                break;
            case "AetherStatsSecs":
                if (!TryParseInt(text, 1, 86400, out var statsSecs))
                {
                    RejectAetherField("Интервал статистики — целое число секунд от 1 до 86400.");
                    return;
                }
                next = current with { AetherStatsSecs = statsSecs };
                message = $"Интервал статистики: {statsSecs} с.";
                break;
            default:
                return;
        }

        if (next == current)
            return;

        SaveAether(_ => next, message);
    }

    private void RejectAetherField(string message)
    {
        Status.Text = message;
        ShowWarp(AppSettings.Load(AppSettings.DefaultPath));
    }

    private static bool TryParseInt(string text, int min, int max, out int value)
    {
        value = 0;

        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value)
            && value >= min && value <= max;
    }

    /// <summary>Пусто и ноль — умолчание движка; иначе целое в диапазоне.</summary>
    private static bool TryParseOptionalSecs(string text, int min, int max, out int value)
    {
        value = 0;

        if (text.Length == 0 || text == "0")
            return true;

        return TryParseInt(text, min, max, out value);
    }

    private static bool IsFragmentRange(string value) =>
        Regex.IsMatch(value, @"^\d{1,4}(-\d{1,4})?$");

    private static bool IsUpstreamProxy(string value)
    {
        foreach (var scheme in new[] { "socks5://", "socks5h://", "http://", "https://" })
        {
            if (value.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) && value.Length > scheme.Length)
                return true;
        }

        return false;
    }

    private void SetWarpCountry(WarpCountryChoice choice)
    {
        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);

            switch (choice.Kind)
            {
                case "nat64":
                {
                    var value = (choice.Value ?? string.Empty).Trim();

                    if (value.Equals("auto", StringComparison.OrdinalIgnoreCase))
                        value = "auto";
                    else if (value.Equals("off", StringComparison.OrdinalIgnoreCase))
                        value = "off";
                    else
                        value = value.ToUpperInvariant();

                    if (string.Equals((settings.AetherGoolNat64 ?? string.Empty).Trim(), value, StringComparison.OrdinalIgnoreCase))
                        return;

                    SaveAether(s => s with { AetherGoolNat64 = value }, $"Страна выхода gool (NAT64): {choice.Label}.");
                    return;
                }
                case "handshake":
                {
                    var value = (choice.Value ?? string.Empty).Trim().ToUpperInvariant();

                    if (string.Equals((settings.AetherHandshakeVia ?? string.Empty).Trim(), value, StringComparison.OrdinalIgnoreCase))
                        return;

                    SaveAether(s => s with { AetherHandshakeVia = value },
                        value.Length == 0 ? "Помощник HTTP/3: без помощника." : $"Регион помощника HTTP/3: {choice.Label}.");
                    return;
                }
            }

            if (string.Equals(settings.WarpCountryTag ?? string.Empty, choice.Value ?? string.Empty, StringComparison.OrdinalIgnoreCase))
                return;

            settings = settings with { WarpCountryTag = choice.Value };
            settings.Save(AppSettings.DefaultPath);
            ShowWarp(settings);

            Status.Text = choice.Value is null
                ? "Посредник WARP: ближайшая, напрямую. Вступит в силу после следующего запуска движков."
                : $"Выход WARP через «{choice.Label}». Вступит в силу после следующего запуска движков; "
                  + "страну проверю сам, когда туннель поднимется.";

            this.Offer("Посредник WARP изменён");
            _ = VerifyWarpAsync(settings, TimeSpan.FromSeconds(90));
        }
        catch (Exception ex)
        {
            Status.Text = "Посредник WARP не записался: " + ex.GetBaseException().Message;
        }
    }

    /// <summary>Страна выбранного сервера двумя буквами; <c>null</c> — «как есть» либо в имени нет флага.</summary>
    private static string? ExpectedCountry(AppSettings settings) =>
        string.IsNullOrWhiteSpace(settings.WarpCountryTag)
            ? null
            : CountryTag.Split(settings.WarpCountryTag).Country is { Length: 2 } code ? code : null;

    private static string CountryName(string code)
    {
        try
        {
            return $"{new System.Globalization.RegionInfo(code).DisplayName} ({code})";
        }
        catch (ArgumentException)
        {
            return code;
        }
    }

    /// <summary>« · дата-центр ARN», если Cloudflare его назвал.</summary>
    private static string Colo(WarpExit? seen) =>
        seen?.Colo is { Length: > 0 } colo ? $" · дата-центр {colo}" : string.Empty;

    /// <summary>
    /// Спрашивает у Cloudflare, откуда виден выход, и говорит это словами в карточке.
    /// </summary>
    /// <remarks>
    /// Повторяет, пока не совпало или не вышел срок: после смены страны выход
    /// меняется только с перезапуском движков, и туннель поднимается не мгновенно
    /// (первое соединение через сервер бывает с «EOF» и проходит повтором).
    /// Ничего не меняет сам: не вышло — говорит, что не вышло, и предлагает другой сервер.
    /// </remarks>
    private async Task VerifyWarpAsync(AppSettings settings, TimeSpan budget)
    {
        _warpWatch?.Cancel();
        var watch = _warpWatch = new CancellationTokenSource();
        var token = watch.Token;

        if (TunnelPaths.Of(settings) != TunnelPath.Warp)
        {
            WarpExitLine.Text = string.Empty;
            return;
        }

        if (!EnginesRunning)
        {
            WarpExitLine.Text = "Движки не запущены: откуда виден выход, проверю после запуска.";
            return;
        }

        var expected = ExpectedCountry(settings);
        var deadline = DateTime.UtcNow + budget;
        WarpExit? seen = null;
        var verdict = WarpExitVerdict.Down;

        try
        {
            do
            {
                WarpExitLine.Text = seen is { WarpOn: true, Country: { } now }
                    ? $"Проверяю выход… Cloudflare пока видит {CountryName(now)}."
                    : "Проверяю, откуда виден выход, — туннель поднимается не сразу…";

                seen = await Task.Run(() => WarpTrace.ReadAsync(token), token);
                verdict = WarpTrace.Judge(seen, expected);

                if (verdict == WarpExitVerdict.Match)
                    break;

                await Task.Delay(TimeSpan.FromSeconds(5), token);
            }
            while (DateTime.UtcNow < deadline);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested)
            return;

        var retry = " Выберите другой сервер в списке или «ближайшая».";

        WarpExitLine.Text = verdict switch
        {
            WarpExitVerdict.Match when seen?.Country is { } code && expected is not null =>
                $"Выход подтверждён: {CountryName(code)}{Colo(seen)}.",
            WarpExitVerdict.Match =>
                seen?.Country is { } code2
                    ? $"WARP работает, выход: {CountryName(code2)}{Colo(seen)}." + (settings.WarpCountryTag is null ? string.Empty
                        : " Страну сервера по названию определить не удалось, поэтому сверять нечего.")
                    : "WARP работает.",
            WarpExitVerdict.Mismatch =>
                $"Выбрана другая страна, но Cloudflare видит {CountryName(seen!.Country ?? "?")}. "
                + "Если вы только что сменили страну, перезапустите движки." + retry,
            _ => $"Выход не поднялся за {budget.TotalSeconds:0} с. Если вы только что включили WARP или сменили страну, "
                + "перезапустите движки; иначе этот сервер, скорее всего, не пропускает WARP." + retry,
        };
    }

    /// <summary>
    /// Открывает настройки туннеля.
    /// </summary>
    /// <remarks>
    /// Перечитываем вкладку по закрытии, и только если там что-то меняли:
    /// выключенный WARP убирает список выходов, смена режима меняет подпись
    /// состояния. Без этого окно закрывалось бы, а вкладка показывала
    /// прежнее — ровно тот разлад, из-за которого не верят показаниям.
    /// </remarks>
    private async void OnSettings(object sender, RoutedEventArgs e)
    {
        var window = new TunnelSettingsWindow();

        window.ShowDialogDimmed();

        if (window.Changed)
        {
            await LoadAsync();

            // Окно пишет настройки туннеля, а движки их уже прочли.
            this.Offer("Настройки туннеля изменены");
        }
    }

    /// <summary>
    /// Чем подписаны выходы WARP в <see cref="ServerRow.Owner"/>.
    /// </summary>
    /// <remarks>
    /// Подписки с таким именем нет и быть не должно — по нему <see cref="OnChoose"/>
    /// и узнаёт, что действующую менять не надо: выход и так уже в конфиге.
    /// </remarks>
    private const string WarpOwner = "\0warp";

    /// <summary>Выбор сервера при туннеле через WARP ничего не меняет — так и говорим.</summary>
    internal const string WarpPickNote = "Сейчас выход — WARP; выбор сервера действует, когда туннель идёт через VPN.";

    /// <summary>Идёт живая смена сервера — повторные нажатия игнорируются.</summary>
    private bool _switching;

    /// <summary>Сменить выход на ходу; <c>false</c> — нельзя, нужен перезапуск (или уже идёт смена).</summary>
    private async Task<bool> TrySwitchLive(string? tag)
    {
        _switching = true;

        try
        {
            return await EngineControl.SwitchExitAsync(tag);
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            _switching = false;
        }
    }

    private void OnFolder(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SubRow row })
            ToggleFolder(row);
    }

    /// <summary>Щелчок по шапке блока (кроме кнопок в ней) раскрывает и сворачивает его.</summary>
    private void OnFolderHead(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SubRow row })
            ToggleFolder(row);
    }

    private void ToggleFolder(SubRow row)
    {
        row.Open = !row.Open;
        row.Entry.Open = row.Open;

        try
        {
            _book.Save();
        }
        catch (Exception)
        {
            // Состояние показа не стоит того, чтобы из-за него жаловаться.
        }

        Redraw();
    }

    /// <summary>
    /// «Добавить подписку» — окно добавления (владелец 01.10: «как в Happ»).
    /// </summary>
    private void OnAddToggle(object sender, RoutedEventArgs e) => OpenAdd(pasteOnOpen: false);

    /// <summary>Свой файл WARP: выбор .conf, проверка, и WARP сразу берёт его.</summary>
    private void OnWarpFile(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            // Иначе диалог меняет рабочую папку, и config/, runtime/, engines/ ищутся не там.
            RestoreDirectory = true,
            Title = "Файл WARP",
            Filter = "Файл WARP (*.conf)|*.conf|Все файлы|*.*",
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            return;

        try
        {
            Warp.SaveFile(dialog.FileName);

            var settings = AppSettings.Load(AppSettings.DefaultPath);
            // Загрузка файла — явное намерение: туннель идёт через WARP.
            var next = TunnelPaths.Apply(settings, TunnelPath.Warp);
            next.Save(AppSettings.DefaultPath);

            ShowWarp(next);
            ShowPick(next);
            Reshow();
            Status.Text = $"Туннель идёт через WARP, через ваш файл «{System.IO.Path.GetFileName(dialog.FileName)}». "
                + "Вступит в силу после перезапуска движков.";
            this.Offer("Загружен файл WARP");
        }
        catch (Exception ex)
        {
            Status.Text = "Файл не подошёл: " + ex.GetBaseException().Message;
        }
    }

    private void OnWarpFileRemove(object sender, RoutedEventArgs e)
    {
        try
        {
            Warp.RemoveFile();

            var settings = AppSettings.Load(AppSettings.DefaultPath);
            ShowWarp(settings);
            ShowPick(settings);
            Status.Text = "Свой файл WARP убран: WARP снова встроенный. Вступит в силу после перезапуска движков.";
            this.Offer("WARP снова встроенный");
        }
        catch (Exception ex)
        {
            Status.Text = "Удалить файл не удалось: " + ex.GetBaseException().Message;
        }
    }

    /// <param name="pasteOnOpen">Ctrl+V на вкладке: окно сразу берёт из буфера.</param>
    /// <param name="file">Файл, брошенный на вкладку.</param>
    /// <param name="text">Текст, брошенный на вкладку.</param>
    private void OpenAdd(bool pasteOnOpen, string? file = null, string? text = null)
    {
        var taken = _book.Entries.Select(entry => entry.Name).ToList();
        var window = new SubscriptionAddWindow(taken, pasteOnOpen, file, text);

        if (window.ShowDialogDimmed() != true || window.Request is not { } request)
            return;

        if (request.Kind == AddKind.Keys)
            AddKeys(request.Input, request.InPool);
        else
            AddSubscription(request.Input, request.Name, request.InPool);

        // Выход само добавление не меняет: если он не «VPN», плашка над
        // подписками предложит «Сделать выходом» (владелец, 07.11).
    }

    /// <summary>Ссылку подписки — в книгу; обёртки клиентов уже развёрнуты окном.</summary>
    /// <param name="name">Имя; <c>null</c> — первое свободное.</param>
    /// <param name="inPool">Сразу в работу.</param>
    private void AddSubscription(string url, string? name, bool inPool)
    {
        try
        {
            var book = SubscriptionBook.Load();
            name ??= book.FreeName();

            if (book.Entries.Any(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                Status.Text = $"Подписка с именем «{name}» уже есть. Дайте другое.";
                return;
            }

            // Та же ссылка второй раз — те же серверы дважды под разными именами (аудит 05.12).
            if (book.Entries.FirstOrDefault(entry => string.Equals(entry.Url?.Trim(), url.Trim(), StringComparison.Ordinal)) is { } same)
            {
                Status.Text = $"Эта подписка уже добавлена — «{same.Name}».";
                return;
            }

            book.Entries.Add(new SubscriptionEntry { Name = name, Url = url, InPool = inPool });
            book.Save();

            // По умолчанию новая встаёт в работу сразу: подписку добавляют,
            // чтобы ею пользоваться, и увидеть её серверы, которых туннель
            // не берёт, значило бы гадать почему. Указатель для консоли — следом.
            // С 01.10 это выключатель в окне: можно добавить и на паузе.
            if (inPool)
            {
                SubscriptionBook.SetWorking(url, true);
                this.Offer($"Подписка «{name}» в работе");
            }
            else
            {
                Status.Text = $"Подписка «{name}» добавлена на паузе — включите её, когда понадобится.";
            }

            _ = LoadAsync();
        }
        catch (Exception ex)
        {
            Status.Text = "Добавить не удалось: " + ex.GetBaseException().Message;
        }
    }

    /// <summary>«1 ключ, 2 ключа, 5 ключей» — как в «Маршрутах».</summary>
    private static string Count(int n, string one, string few, string many)
    {
        int tens = n % 100;
        int last = n % 10;

        var word = tens is >= 11 and <= 14 ? many
            : last == 1 ? one
            : last is >= 2 and <= 4 ? few
            : many;

        return $"{n} {word}";
    }

    /// <summary>Корзина у ключа: убрать его одного.</summary>
    private void OnRemoveKey(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag })
            return;

        var keysRow = _rows.FirstOrDefault(r => r.IsKeys);

        if (keysRow is null)
            return;

        // Ключ находится по месту сервера в папке: тег — пула, и у двойника
        // с сервером подписки он тот же, так что ищем именно здесь.
        int index = keysRow.Pooled.ToList().FindIndex(s => s.Tag == tag);

        if (index < 0 || index >= keysRow.KeyServers.Count)
            return;

        var key = keysRow.KeyServers[index].Key;

        try
        {
            var keys = _book.Keys.Where(k => k != key).ToList();
            SubscriptionBook.SaveKeys(keys, _book.KeysInPool);

            _ = LoadAsync();
            Status.Text = $"Ключ «{tag}» убран.";

            if (keysRow.Active)
                this.Offer($"Ключ «{tag}» убран");
        }
        catch (Exception ex)
        {
            Status.Text = "Ключ удалить не удалось: " + ex.GetBaseException().Message;
        }
    }

    /// <summary>Ключи из окна добавления — в папку «Отдельные ключи».</summary>
    /// <param name="inPool">
    /// Сразу в работу. «В работе» — у папки целиком, не у ключа: если папка
    /// уже в работе, новые ключи войдут в неё и при выключенном выключателе.
    /// </param>
    private void AddKeys(string input, bool inPool)
    {
        var fresh = KeyRing.Split(input);

        if (fresh.Count == 0)
        {
            Status.Text = "Ключей не нашлось: нужны строки вида vless://, trojan://, hysteria2://, tuic://, socks5://, "
                + "http://адрес:порт, wireguard:// и подобные.";
            return;
        }

        var (parsed, errors) = KeyRing.Parse(fresh);

        if (parsed.Count == 0)
        {
            Status.Text = "Не удалось разобрать ключ: " + errors[0];
            return;
        }

        try
        {
            var book = SubscriptionBook.Load();
            var added = parsed.Select(k => k.Key).Where(k => !book.Keys.Contains(k)).ToList();

            // Новые ключи по умолчанию сразу в работе: добавляют, чтобы
            // пользоваться. Папку, уже стоящую в работе, выключатель окна
            // не выводит — он про новое, а не про прежние ключи.
            bool folderInPool = book.Keys.Count == 0 ? inPool : book.KeysInPool || inPool;
            SubscriptionBook.SaveKeys([.. book.Keys, .. added], inPool: folderInPool);

            _ = LoadAsync();

            Status.Text = added.Count == 0
                ? "Такие ключи уже есть."
                : $"Добавлено: {Count(added.Count, "ключ", "ключа", "ключей")} — в папке «{KeyRing.Name}»."
                  + (errors.Count > 0 ? $" Не разобрались: {errors.Count}." : string.Empty);

            if (added.Count > 0)
                this.Offer($"Добавлено: {Count(added.Count, "ключ", "ключа", "ключей")}");
        }
        catch (Exception ex)
        {
            Status.Text = "Добавить ключи не удалось: " + ex.GetBaseException().Message;
        }
    }

    private static readonly string[] DroppableFiles = [".conf", ".txt", ".png", ".jpg", ".jpeg"];

    /// <summary>Что принесли: первый подходящий файл либо текст.</summary>
    private static (string? File, string? Text) Dropped(DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            var file = files.FirstOrDefault(f => System.IO.File.Exists(f)
                && DroppableFiles.Contains(System.IO.Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));

            return (file, null);
        }

        return e.Data.GetDataPresent(DataFormats.UnicodeText) && e.Data.GetData(DataFormats.UnicodeText) is string { Length: > 0 } text
            ? (null, text)
            : (null, null);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = Dropped(e) is (not null, _) or (_, not null) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;

        if (Dropped(e) is (null, null))
            return;

        var (file, text) = Dropped(e);
        // Окно — после выхода из перетаскивания: иначе Проводник ждёт, пока его закроют.
        Dispatcher.BeginInvoke(() => OpenAdd(pasteOnOpen: false, file, text));
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.V || Keyboard.Modifiers != ModifierKeys.Control)
            return;

        if (Keyboard.FocusedElement is TextBox or PasswordBox)
            return;

        e.Handled = true;
        OpenAdd(pasteOnOpen: true);
    }

    /// <summary>«Замерить» у подписки: только её серверы, выбранным способом пинга.</summary>
    private async void OnMeasureOne(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string name } && _rows.FirstOrDefault(r => r.Entry.Name == name) is { CanCheck: true } row)
            await MeasureAsync([row]);
    }

    private async void OnRefreshOne(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string name })
            await RefreshOneAsync(name);
    }

    private async Task RefreshOneAsync(string name)
    {
        var row = _rows.FirstOrDefault(r => r.Entry.Name == name);

        if (row is null)
            return;

        row.Detail = "загружаю…";
        Redraw();

        var settings = AppSettings.Load(AppSettings.DefaultPath);
        bool fresh = await FillAsync(row, settings, CancellationToken.None, force: true);

        // Метки пула зависят от соседей — пересчитываем для всех.
        ApplyPool(settings);

        // «Перечитана» — только если панель и правда ответила (01.10: при 502
        // писалось «перечитана», а под ней — «серверы из запаса»).
        Status.Text = fresh
            ? $"«{name}» перечитана."
            : $"«{name}» не перечиталась — оставлен прежний список, причина в строке подписки.";
    }

    /// <summary>
    /// «⋯» у блока подписки: страница подписки, использовать, проверить отклик, наверх, ссылка, править, удалить.
    /// </summary>
    /// <remarks>
    /// Маршруты у нас общие для всех подписок (вкладка «Маршруты»), а имя клиента для панели
    /// программа подбирает сама — поэтому «Маршрутизации» и «Настроек» подписки здесь нет.
    /// </remarks>
    private void OnMore(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string name } anchor)
            return;

        var row = _rows.FirstOrDefault(r => r.Entry.Name == name);

        if (row is null)
            return;

        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        // «Использовать / Не использовать» убрано (владелец 08.12): все подписки в работе (SubscriptionBook.UseAll).
        // У папки ключей — своё меню: ни ссылки, ни места в списке у неё нет.
        if (row.IsKeys)
        {
            menu.Items.Add(Item(string.Empty, "Проверить отклик", async () => await MeasureAsync([row]), row.CanCheck));
            menu.Items.Add(new Separator { Style = (Style)FindResource("MenuLine") });
            menu.Items.Add(Item(string.Empty, "Стереть все ключи…", ConfirmRemoveKeys));
            menu.IsOpen = true;
            return;
        }

        bool first = _rows.Count > 0 && ReferenceEquals(_rows[0], row);

        menu.Items.Add(Item(string.Empty, "Страница подписки (продлить)", () => OpenLink(row.WebPageUrl), row.WebPageUrl is not null));
        menu.Items.Add(Item(string.Empty, "Проверить отклик", async () => await MeasureAsync([row]), row.CanCheck));
        menu.Items.Add(Item(string.Empty, first ? "Уже на первом месте" : "Поднять наверх", () => MoveToTop(name), !first));
        menu.Items.Add(Item(string.Empty, "Скопировать ссылку", () => CopyUrl(row)));
        menu.Items.Add(Item(string.Empty, "Править…", () => Edit(row)));

        if (row.SupportUrl is { } support)
            menu.Items.Add(Item(string.Empty, "Написать поставщику", () => OpenLink(support)));

        menu.Items.Add(new Separator { Style = (Style)FindResource("MenuLine") });
        menu.Items.Add(Item(string.Empty, "Удалить…", () => ConfirmRemove(name)));

        menu.IsOpen = true;
    }

    /// <summary>Ссылка поставщика из заголовков подписки (проверена: только http/https).</summary>
    private static void OpenLink(string? url)
    {
        if (url is not null)
            Links.Open(url);
    }

    private static MenuItem Item(string glyph, string text, Action act, bool enabled = true)
    {
        var icon = new TextBlock { Text = glyph, FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");

        var item = new MenuItem { Header = text, Icon = icon, IsEnabled = enabled };
        item.Click += (_, _) => act();

        return item;
    }

    /// <summary>
    /// Первой в списке — и первой в пуле: её сервер побеждает при совпадении
    /// узла у двух продавцов, и на неё смотрит консоль.
    /// </summary>
    private void MoveToTop(string name)
    {
        try
        {
            var book = SubscriptionBook.Load();
            var entry = book.Entries.FirstOrDefault(x => x.Name == name);

            if (entry is null)
                return;

            book.Entries.Remove(entry);
            book.Entries.Insert(0, entry);
            book.Save();

            // Указатель для консоли — первая в работе.
            SubscriptionBook.SetWorking(entry.Url, entry.Working);

            _ = LoadAsync();
            Status.Text = $"«{name}» закреплена наверху.";
        }
        catch (Exception ex)
        {
            Status.Text = "Переставить не удалось: " + ex.GetBaseException().Message;
        }
    }

    /// <summary>
    /// В буфер обмена, не на экран.
    /// </summary>
    /// <remarks>
    /// Ссылка равносильна паролю и на экран не выводится нигде — но это ссылка
    /// самого человека, и перенести её в другой клиент он вправе. Копируется
    /// только по его нажатию, и подпись напоминает, чем она является.
    /// </remarks>
    private void CopyUrl(SubRow row)
    {
        try
        {
            Clipboard.SetText(row.Entry.Url);
            Status.Text = $"Ссылка «{row.Entry.Name}» скопирована. Это пароль к вашим серверам — "
                + "вставляйте её только в свой клиент.";
        }
        catch (Exception ex)
        {
            Status.Text = "Скопировать не удалось: " + ex.GetBaseException().Message;
        }
    }

    private void Edit(SubRow row)
    {
        var taken = _rows.Where(r => !ReferenceEquals(r, row)).Select(r => r.Entry.Name).ToList();
        var window = new SubscriptionEditWindow(row.Entry.Name, taken);

        if (window.ShowDialogDimmed() != true || window.ChosenName is not { } name)
            return;

        try
        {
            var book = SubscriptionBook.Load();
            var entry = book.Entries.FirstOrDefault(x => x.Url == row.Entry.Url);

            if (entry is null)
                return;

            var oldUrl = entry.Url;
            var oldName = entry.Name;

            if (!string.Equals(oldName, name, StringComparison.Ordinal))
            {
                entry.Name = name;
                entry.OwnName = true;
                entry.NamedFromTitle = false;

                // Метка подписки в именах серверов сменилась: выбранный сервер и избранные — за ней.
                var settings = AppSettings.Load(AppSettings.DefaultPath);
                settings.RenameLabel(oldName, name).Save(AppSettings.DefaultPath);
            }

            if (window.ChosenUrl is { } url)
                entry.Url = url;

            book.Save();

            // Ссылка сменилась — указатель консоли мог смотреть на прежнюю.
            if (window.ChosenUrl is not null)
                SubscriptionBook.SetWorking(entry.Url, entry.Working);

            _ = LoadAsync();

            Status.Text = window.ChosenUrl is null
                ? $"Подписка переименована: «{name}»."
                : $"«{name}»: ссылка заменена. Применится при следующем запуске движков.";

            if (window.ChosenUrl is not null && entry.Working)
                this.Offer($"У подписки «{name}» новая ссылка");
            else if (!string.Equals(oldName, name, StringComparison.Ordinal) && entry.Working)
                this.Offer($"Подписка переименована в «{name}»");
        }
        catch (Exception ex)
        {
            Status.Text = "Сохранить не удалось: " + ex.GetBaseException().Message;
        }
    }

    private void ConfirmRemoveKeys()
    {
        var answer = ConfirmDialog.Show(
            $"Удалить все отдельные ключи ({_book.Keys.Count})? Их серверы уйдут из списка, а ключи придётся вставлять заново.",
            "Стереть ключи",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Question);

        if (answer != MessageBoxResult.OK)
            return;

        try
        {
            SubscriptionBook.SaveKeys([], true);
        }
        catch (Exception ex)
        {
            Status.Text = "Не получилось: " + ex.GetBaseException().Message;
            return;
        }

        _ = LoadAsync();
        Status.Text = "Отдельные ключи удалены.";
        this.Offer("Отдельные ключи удалены");
    }

    private void ConfirmRemove(string name)
    {
        var answer = ConfirmDialog.Show(
            $"Удалить подписку «{name}»? Её серверы уйдут из списка, а ссылку придётся вставлять заново.",
            "Отключить подписку",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Question);

        if (answer == MessageBoxResult.OK)
            Remove(name);
    }

    private void Remove(string name)
    {
        try
        {
            var book = SubscriptionBook.Load();
            var removed = book.Entries.FirstOrDefault(entry => entry.Name == name);

            book.Entries.RemoveAll(entry => entry.Name == name);
            book.Save();

            // Указатель для консоли — на первую из оставшихся в работе;
            // ссылка на убранную подписку жила бы в настройках молча.
            if (removed is not null)
                SubscriptionBook.SetWorking(removed.Url, false);

            // В работе не осталось никого — выбранный сервер тоже ушёл вместе
            // с подпиской, и закрепление указывало бы в никуда.
            if (SubscriptionBook.Load().Pool.Count == 0)
            {
                (AppSettings.Load(AppSettings.DefaultPath) with { PreferredServer = null })
                    .Save(AppSettings.DefaultPath);
            }

            // Запас убранной — вон вместе с ней: в нём ключи серверов (30.09).
            // Только если она и правда нашлась и убрана: иначе книга могла
            // прочитаться пустой из-за порчи, и стёрлись бы запасы всех.
            if (removed is not null)
                KeepReserves(SubscriptionBook.Load(), AppSettings.Load(AppSettings.DefaultPath));

            _ = LoadAsync();
        }
        catch (Exception ex)
        {
            Status.Text = "Удалить не удалось: " + ex.GetBaseException().Message;
        }
    }

    /// <summary>
    /// Оставляет запасы только нынешних подписок и ссылки консоли.
    /// </summary>
    /// <remarks>
    /// Ссылка консоли (<c>SubscriptionUrl</c>) — отдельно: zy читает её
    /// и сам, и её запас нужен ему, даже когда в книге её почему-то нет.
    /// </remarks>
    private static void KeepReserves(SubscriptionBook book, AppSettings settings)
    {
        try
        {
            SubscriptionPool.KeepReserves(book.Entries.Select(e => e.Url).Append(settings.SubscriptionUrl));
        }
        catch (Exception)
        {
            // Не стёрлось — сотрётся при следующем входе на вкладку.
        }
    }

    /// <summary>
    /// «⋮» строки сервера: замер этого сервера, адрес, у ключа — убрать.
    /// </summary>
    /// <remarks>
    /// Прежде «Не брать в автоподбор» жило в правом щелчке, о котором не знал
    /// никто, а кнопка «убрать ключ» пропала из строки при одной из прошлых
    /// переделок — обработчик остался без кнопки.
    /// </remarks>
    private void OnServerMenu(object sender, RoutedEventArgs e)
    {
        e.Handled = true;

        // Тег — из строки сервера (DataContext): у кнопки «⋯» своего Tag нет, и меню молча не открывалось (06.12).
        if (sender is not FrameworkElement anchor
            || (anchor.Tag as string ?? (anchor.DataContext as ServerRow)?.Tag) is not { } tag)
            return;

        var owner = _rows.FirstOrDefault(r => r.Servers.Any(s => s.Tag == tag));
        var server = owner?.Servers.First(s => s.Tag == tag);

        if (owner is null || server is null)
            return;

        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };

        menu.Items.Add(Item("\uEC4A", "Замерить этот сервер", async () => await MeasureAsync([owner], onlyTag: tag),
            server.Measurable && !_sweeping));

        menu.Items.Add(Item("\uE8C8", "Копировать адрес", () =>
        {
            try
            {
                Clipboard.SetText(server.Address);
                Status.Text = $"Адрес скопирован: {server.Address}.";
            }
            catch (Exception ex)
            {
                Status.Text = "Скопировать не удалось: " + ex.GetBaseException().Message;
            }
        }));

        AddPoolItems(menu, anchor.DataContext as ServerRow ?? server);

        if (server.RemoveShown == Visibility.Visible)
        {
            menu.Items.Add(new Separator { Style = (Style)FindResource("MenuLine") });

            var remove = Item("\uE74D", "Стереть ключ", () => { });
            remove.Tag = tag;
            remove.Click += OnRemoveKey;
            menu.Items.Add(remove);
        }

        menu.IsOpen = true;
    }

    private static string Size(long bytes) => bytes switch
    {
        >= 1L << 40 => $"{bytes / (double)(1L << 40):0.#} ТБ",
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.#} ГБ",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} МБ",
        _ => $"{bytes / 1024.0:0.#} КБ",
    };

    private static string Ago(DateTimeOffset when)
    {
        var passed = DateTimeOffset.Now - when;

        return passed switch
        {
            { TotalMinutes: < 1 } => "только что",
            { TotalHours: < 1 } => $"{(int)passed.TotalMinutes} мин назад",
            { TotalDays: < 1 } => $"{(int)passed.TotalHours} ч назад",
            _ => $"{(int)passed.TotalDays} дн назад",
        };
    }

    /// <summary>Идёт замер — кнопка «Замерить все» его останавливает.</summary>
    private bool _sweeping;

    /// <summary>Замер остановлен кнопкой, а не уходом с вкладки.</summary>
    private bool _stoppedByHand;

    /// <remarks>
    /// Пока идёт замер, кнопка — «Остановить» (владелец 07.10: «добавь
    /// возможность остановить замер»). Прежде замер останавливал только уход
    /// с вкладки, а при двадцати неработающих серверах он шёл минуты.
    /// </remarks>
    private async void OnMeasure(object sender, RoutedEventArgs e)
    {
        if (_sweeping)
        {
            _stoppedByHand = true;
            _work?.Cancel();

            MeasureButton.IsEnabled = false;
            MeasureButton.Content = "Останавливаю…";
            return;
        }

        await MeasureAsync(_rows);
    }

    /// <param name="onlyTag">Только этот сервер — пункт «Замерить этот» в «⋮» строки.</param>
    private async Task MeasureAsync(IReadOnlyList<SubRow> which, string? onlyTag = null)
    {
        // Тест пинга одной подписки посреди общего замера оборвал бы его.
        if (_sweeping)
        {
            Status.Text = "Идёт замер: дождитесь конца или остановите его.";
            return;
        }

        // Флаг — до первого await: двойной щелчок иначе запускал второй замер,
        // и тот отменял первый (_work?.Cancel() ниже).
        _sweeping = true;

        try
        {
            await MeasureCoreAsync(which, onlyTag);
        }
        finally
        {
            _sweeping = false;
        }
    }

    private async Task MeasureCoreAsync(IReadOnlyList<SubRow> which, string? onlyTag)
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        // Выбран TCP: «Замерить все» меряет время до каждого сервера — быстро, без движка.
        if (!_pingVpn)
        {
            var targets = which.SelectMany(row => row.Raw.Count > 0 ? row.Raw : row.Pooled)
                .Where(s => s.IsUsableOutbound && (onlyTag is null || s.Tag == onlyTag))
                .DistinctBy(s => s.Tag)
                .ToList();

            // Кнопка на время замера — «Остановить», как у замера через движок: прежде второй щелчок
            // уводил её в «Останавливаю…», выключенной, а замер TCP отмены не слушал, и кнопка оставалась серой.
            _work?.Cancel();
            _work = new CancellationTokenSource();
            _stoppedByHand = false;
            MeasureButton.Content = "Остановить";

            try
            {
                var found = await TcpPing.MeasureManyAsync(targets, TimeSpan.FromSeconds(3), _work.Token);

                foreach (var (tag, ms) in found)
                    _tcp[tag] = ms;

                // Не TCP-протокол (Hysteria2, TUIC, WireGuard) в ответ не попадает — он «не ответил на TCP», а не «не замеряли».
                foreach (var server in targets.Where(s => !found.ContainsKey(s.Tag)))
                    _tcp[server.Tag] = null;

                Status.Text = $"Пинг TCP: ответили {found.Count(p => p.Value is not null)} из {targets.Count}.";
            }
            catch (OperationCanceledException)
            {
                Status.Text = _stoppedByHand ? "Пинг TCP остановлен: у серверов прежние замеры." : "Пинг TCP прерван уходом с вкладки.";
            }
            finally
            {
                _stoppedByHand = false;
                MeasureButton.IsEnabled = true;
                MeasureButton.Content = "Замерить все";
                Reshow();
            }

            return;
        }

        // Уже прочитанные серверы, с тегами пула, а не свежее чтение панели:
        // замер ложится под тот тег, под которым сервер знает движок, —
        // иначе у совпавших имён из двух подписок замер попадал бы под
        // исходное имя, и автоподбор его не видел. Двойник из соседней
        // подписки — тот же узел под тем же тегом, мерить его дважды незачем.
        // Незамеряемые отсеиваются здесь, а не внутри пробника: иначе
        // счётчик «измерено N из M» считал бы и тех, кого не трогали.
        var servers = which
            .SelectMany(row => row.Pooled)
            .Where(s => s.IsUsableOutbound && s.IsMeasurable)
            .DistinctBy(s => s.Tag)
            .Where(s => onlyTag is null || s.Tag == onlyTag)
            .ToList();

        // Выходы WARP замеряются вместе со всеми: в конфиге они лежат рядом
        // с серверами подписки, и знать про них надо то же самое.
        if (TunnelPaths.Of(settings) == TunnelPath.Warp && onlyTag is null)
        {
            servers.AddRange(Warp.Exits().Where(s => s.IsMeasurable));

            // А незамеряемые пробником — руками самого движка, если он работает.
            // Это не хуже пробника, а лучше: меряется тот выход, через который
            // пойдёт трафик, а не его копия в отдельном процессе.
            await MeasureThroughEngineAsync(Warp.Exits().Where(s => !s.IsMeasurable));
        }

        if (servers.Count == 0)
        {
            Status.Text = "Замерять нечего: серверов нет.";
            return;
        }

        if (onlyTag is null)
            _ = TcpSweepAsync();

        var singBox = FindSingBox();

        if (singBox is null)
        {
            Status.Text = "Движок sing-box не найден рядом с программой — замерять нечем.";
            return;
        }

        _work?.Cancel();
        _work = new CancellationTokenSource();

        _stoppedByHand = false;

        MeasureButton.Content = "Остановить";

        // Полоса и подписи у папок: замер идёт десятками секунд и до этого
        // выглядел зависанием. Строки оживали по одной, а понять, идёт ли
        // ещё что-то или всё кончилось, было не по чему.
        Progress.Maximum = servers.Count;
        Progress.Value = 0;
        Progress.Visibility = Visibility.Visible;

        _measuring.Clear();

        foreach (var server in servers)
            _measuring.Add(server.Tag);

        ShowBusy(which);
        Reshow();

        int done = 0;

        try
        {
            // Замер — в библиотеке (ServerSweep): его же зовёт запуск программы,
            // когда в «Настройках туннеля» включён «Замер всех серверов при запуске».
            // Движок меряет свои выходы сам, на вход не больше двух разом
            // (ServerSweep.PerEntry); пробник — до восьми разом.
            int alive = await ServerSweep.RunAsync(
                servers,
                singBox,
                EnginesRunning,
                _health,
                tag =>
                {
                    // Обновляем на каждом ответе: проверка идёт полминуты,
                    // и таблица, оживающая на глазах, куда честнее полосы
                    // загрузки, которая ничего не измеряет.
                    Dispatcher.Invoke(() =>
                    {
                        done++;
                        Progress.Value = done;
                        _measuring.Remove(tag);

                        // Счёт и на кнопке тоже. Полоса и строка состояния
                        // стоят вверху раздела, а смотрят во время замера
                        // на список серверов — и оттуда их попросту не видно.
                        if (!_stoppedByHand)
                            MeasureButton.Content = $"Остановить · {done} из {servers.Count}";

                        Status.Text = $"Измерено {done} из {servers.Count}…";
                        ReshowSoon();
                    });
                },
                _work.Token,
                settings,
                SelectorGroup);

            Status.Text = $"Отвечают {alive} из {servers.Count}. Замер сохранён — меню увидит те же цифры.";
        }
        catch (OperationCanceledException) when (_stoppedByHand)
        {
            // Остановлен кнопкой — замеренное до того не пропадает.
            _health.Save();

            Status.Text = $"Замер остановлен на {done} из {servers.Count}: замеренное сохранено, "
                + "у остальных серверов — прежние замеры.";
        }
        catch (OperationCanceledException)
        {
            // Называем причину: замер останавливается при уходе с вкладки,
            // и это единственное объяснение тому, почему у соседних серверов
            // одной подписки замеры разного возраста. Молчаливое «прервано»
            // оставляло человека гадать, что сломалось.
            Status.Text = $"Замер прерван на {done} из {servers.Count}. Он останавливается, "
                + "когда уходишь с вкладки: иначе движки проверки остались бы работать "
                + "без окна. Остальные серверы сохранили прежние замеры.";
        }
        catch (Exception ex)
        {
            Status.Text = "Замер не получился: " + ex.GetBaseException().Message;
        }
        finally
        {
            _sweeping = false;
            _stoppedByHand = false;

            MeasureButton.IsEnabled = true;
            MeasureButton.Content = "Замерить все";

            Progress.Visibility = Visibility.Collapsed;

            // Незамеренные остались бы с подписью «идёт замер» навсегда,
            // если прогон прервали на середине.
            _measuring.Clear();

            ShowBusy([]);
            _reshowTimer?.Stop();
            Reshow();
        }
    }

    /// <summary>
    /// Замеряет выходы руками работающего движка — тех, кого не берёт пробник (WARP).
    /// </summary>
    private async Task MeasureThroughEngineAsync(IEnumerable<ProxyServer> servers)
    {
        if (!EnginesRunning)
            return;

        await ServerSweep.ThroughEngineAsync(servers, _health, CancellationToken.None, AppSettings.Load(AppSettings.DefaultPath));
        Reshow();
    }

    /// <summary>Работают ли движки прямо сейчас.</summary>
    /// <summary>
    /// Работает ли движок туннеля: у вкладки всё — выход, замеры, WARP — спрашивается у него.
    /// </summary>
    /// <remarks>
    /// Не «жив ли надзор»: при одном десинке надзор жив, а sing-box нет, и вкладка
    /// писала «В работе · Выход не назван · Движок не ответил» (владелец, 01.10:
    /// «это что за прикол»).
    /// </remarks>
    private static bool EnginesRunning =>
        SupervisorState.Load(SupervisorState.DefaultPath) is { } state
        && state.IsSupervisorAlive()
        && state.Services.Any(s => s.Name == "sing-box");

    /// <summary>Надзор жив, а туннеля среди служб нет — работает один десинк.</summary>
    private static bool DesyncOnly =>
        SupervisorState.Load(SupervisorState.DefaultPath) is { } state
        && state.IsSupervisorAlive()
        && state.Services.All(s => s.Name != "sing-box");

    /// <summary>Тег группы, которой движок выбирает выход.</summary>
    private const string SelectorGroup = "auto";

    /// <summary>Замеряет выходы WARP.</summary>
    /// <remarks>
    /// Отдельной кнопкой, потому что они живут в карточке, а не в папке
    /// подписки: общая «Замерить все» их берёт, а вот проверить их одних
    /// было нечем.
    /// </remarks>
    /// <summary>
    /// Замеряет выходы WARP руками работающего движка.
    /// </summary>
    /// <remarks>
    /// Через движок, а не пробником: учётная запись MASQUE лежит в его кэше,
    /// а файл занят им же — отдельный экземпляр обязан регистрироваться
    /// заново, и дозвониться ему для этого не через что.
    /// </remarks>
    private async void OnCheckWarp(object sender, RoutedEventArgs e)
    {
        WarpCheckButton.IsEnabled = false;
        Status.Text = "Запрашиваю у движка отклик WARP…";

        try
        {
            await MeasureThroughEngineAsync(Warp.Exits());

            var known = Warp.Exits()
                .Select(s => (s.Tag, Health: _health.Find(s.Tag)))
                .ToList();

            Status.Text = known.All(p => p.Health is { Success: true })
                ? string.Join(", ", known.Select(p => $"{p.Tag}: {p.Health!.LatencyMs:0} мс"))
                : "WARP не отозвался. Туннель поднимается не мгновенно — если движки "
                  + "только что запущены, повторите через полминуты.";
        }
        catch (Exception ex)
        {
            Status.Text = "Замер WARP не получился: " + ex.GetBaseException().Message;
        }
        finally
        {
            WarpCheckButton.IsEnabled = true;
            var now = AppSettings.Load(AppSettings.DefaultPath);
            ShowWarp(now);
            _ = VerifyWarpAsync(now, TimeSpan.FromSeconds(20));
        }
    }

    /// <summary>Отмечает, какие папки сейчас замеряются.</summary>
    private void ShowBusy(IReadOnlyList<SubRow> checking)
    {
        foreach (var row in _rows)
        {
            row.Checking = checking.Contains(row);

            // Занятыми помечаются все, а не только замеряемая: пока идёт один
            // прогон, второй не начинают. Каждый поднимает по пять движков
            // разом, и два вместе дают десять — машине заметно, а быстрее
            // не становится.
            row.Busy = checking.Count > 0;
        }

        Redraw();
    }

    /// <summary>
    /// Записывает выбор сервера.
    /// </summary>
    /// <remarks>
    /// Не перезапускаем движки: они несут весь трафик машины, и уронить их
    /// в ответ на клик по строке в списке — не та цена, на которую человек
    /// соглашался, выбирая сервер. Кнопка включения VPN — другое дело:
    /// там перезапуск и есть то, о чём просят.
    /// </remarks>
    private void OnChoose(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ServerRow row })
            Choose(row);
    }

    /// <summary>
    /// Тег сервера у движка; подписку вне работы при этом ставит в работу.
    /// </summary>
    /// <remarks>
    /// Сервер из подписки вне работы — ставим её в работу, иначе конфиг
    /// собрался бы без него. Метки пула от этого могут поменяться
    /// (совпадёт имя с сервером соседней), так что тег берём заново —
    /// по месту сервера в его подписке. Нужно и выбору, и пулу серверов.
    /// </remarks>
    private string IntoWork(ServerRow row, AppSettings settings, out bool switched)
    {
        // Выходы WARP подписок не касаются: они и так в пуле.
        var owner = row.Owner == WarpOwner
            ? null
            : _rows.FirstOrDefault(r => r.Entry.Name == row.Owner);

        var tag = row.Tag;
        switched = owner is not null && !owner.Active;

        if (switched)
        {
            int index = owner!.Pooled.ToList().FindIndex(s => s.Tag == row.Tag);

            if (owner.IsKeys)
                SubscriptionBook.SaveKeys(_book.Keys, true);
            else
                SubscriptionBook.SetWorking(owner.Entry.Url, true);

            _book = SubscriptionBook.Load();
            owner.Entry.InPool = true;
            owner.Active = true;

            ApplyPool(settings);

            if (index >= 0)
                tag = owner.Pooled[index].Tag;
        }

        return tag;
    }

    private async void Choose(ServerRow row)
    {
        if (_switching)
        {
            Status.Text = "Идёт смена сервера — дождитесь её конца.";
            return;
        }

        if (row.PoolId is { } pool)
        {
            PinInPool(pool, row);
            return;
        }

        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);
            var tag = IntoWork(row, settings, out bool switched);

            var saved = AppSettings.Load(AppSettings.DefaultPath) with { PreferredServer = tag };
            saved.Save(AppSettings.DefaultPath);

            // Подпись «Закреплён: …» — сразу: иначе под лентой висело прежнее имя.
            ShowPick(saved);

            // Раньше перерисовки, а не после. Выбор уже записан, и движки уже
            // работают со старой настройкой — сказать об этом надо независимо
            // от того, как пройдёт перерисовка. Стояло последним, и любая
            // её заминка съедала уведомление целиком: настройка менялась
            // молча, а человек узнавал об этом в следующий раз.
            bool live = await TrySwitchLive(tag);

            if (!live)
                this.Offer($"Теперь используется {tag}");

            Reshow();

            Status.Text = live
                ? $"Переключено на «{tag}» без перезапуска — соединения не оборвались."
                : switched
                ? $"Выбран {tag}, и подписка «{row.Owner}» поставлена в работу — иначе "
                  + "его не было бы в конфиге. Вступит в силу после следующего запуска движков."
                : $"Выбран {tag}. Вступит в силу после следующего запуска движков.";
        }
        catch (Exception ex)
        {
            Status.Text = "Выбор не записался: " + ex.GetBaseException().Message;
        }
    }

    /// <summary>Где лежит движок; <c>null</c> — не нашли.</summary>
    private static string? FindSingBox()
    {
        var beside = Path.Combine(Zephyron.Core.InstallRoot.AppFolder, "engines", "sing-box", "sing-box.exe");

        return File.Exists(beside) ? beside : null;
    }

    /// <summary>Панель подвела, а запаса нет — причина уже словами.</summary>
    private sealed class SubscriptionUnreadException(string message) : Exception(message);


    /// <summary>Кладёт сервер в избранное или убирает; вернёт новое состояние, <c>null</c> — предел.</summary>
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
            Reshow();

            return !removed;
        }
        catch (Exception ex)
        {
            Status.Text = "Не записалось: " + ex.GetBaseException().Message;
            return null;
        }
    }

    private void OnStar(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ServerRow row })
            ToggleFavorite(row.Tag);
    }


    /// <summary>Короткое имя для плитки: «Эстония — TLS XHTTP» → «Эстония».</summary>
    private static string Short(string name)
    {
        foreach (var cut in new[] { " — ", " | ", " - ", " · " })
        {
            int at = name.IndexOf(cut, StringComparison.Ordinal);

            if (at > 0)
                return name[..at].Trim();
        }

        return name;
    }


    /// <summary>«Раскрыть все» — раскрыть блоки подписок; раскрыты — «Свернуть все».</summary>
    private void OnShowAll(object sender, RoutedEventArgs e)
    {
        bool open = !_rows.All(r => r.Open);

        foreach (var row in _rows)
        {
            row.Open = open;
            row.Entry.Open = open;
        }

        try
        {
            _book.Save();
        }
        catch (Exception)
        {
            // Состояние показа не стоит жалобы.
        }

        Redraw();
    }

    internal static string Plural(int n, string one, string few, string many) =>
        (n % 100) is >= 11 and <= 14 ? many : (n % 10) switch
        {
            1 => one,
            >= 2 and <= 4 => few,
            _ => many,
        };



}
