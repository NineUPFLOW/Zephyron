using System.IO;
using System.Windows;
using System.Windows.Controls;
using Zephyron.Core;
using Zephyron.Proxy;
using Zephyron.Supervisor;

namespace Zephyron.Gui.Views;

/// <summary>Сервер DNS в таблице «Все серверы» и в списке «Серверы для VPN».</summary>
public sealed class ResolverRow
{
    /// <summary>Имя строки для экранного диктора и UI Automation.</summary>
    public override string ToString() => Name;

    public required string Name { get; init; }
    public required string Address { get; init; }
    public required string Note { get; init; }

    /// <summary>Отклик либо причина молчания; до замера — прочерк.</summary>
    public string Latency { get; set; } = "—";

    /// <summary>Ключ цвета замера: Success / Warn — отвечает, Danger — молчит, Faint — не мерили.</summary>
    public string Key { get; set; } = "Faint";

    public bool Chosen { get; set; }

    /// <summary>Свой сервер (<see cref="CustomDns"/>) — его можно убрать.</summary>
    public bool Own { get; init; }

    /// <summary>Годится ли в апстрим туннеля: у своего без DoH — нет.</summary>
    public bool Choosable { get; init; } = true;

    /// <summary>Адрес обычного DNS — по нему свой сервер и убирается.</summary>
    public string Udp { get; init; } = string.Empty;

    /// <summary>Пометки по обзору: «блокируется», «UDP подменяют».</summary>
    public IReadOnlyList<string> Marks { get; set; } = [];

    /// <summary>Сайт, с которого берётся значок; <c>null</c> — берётся первая буква имени.</summary>
    public string? Site { get; init; }

    public string LogoHost => Site ?? Name;

    public Visibility RemoveShown => Own ? Visibility.Visible : Visibility.Collapsed;

    public string StateLabel => Key switch
    {
        "Success" or "Warn" => "работает",
        "Danger" => "не отвечает",
        _ => "не проверен",
    };

    public string? StateTag => Key switch
    {
        "Success" or "Warn" => "ok",
        "Danger" => "bad",
        _ => null,
    };

    /// <summary>Пояснение провайдера и пометки обзора — подсказкой к плашке.</summary>
    public string MarkText => string.Join(", ", new[] { Note }.Concat(Marks).Where(t => t.Length > 0));

    public string UseLabel => Chosen ? "используется" : "Использовать";

    public bool CanUse => !Chosen && Choosable;
}

/// <summary>Режим шифрованного DNS в карточке «Шифрованные серверы».</summary>
public sealed class CryptRow
{
    /// <summary>Имя строки для экранного диктора и UI Automation.</summary>
    public override string ToString() => Title;

    public required DnsCryptMode Mode { get; init; }
    public string Title => DnsCrypt.Describe(Mode).Title;
    public string Note => DnsCrypt.Describe(Mode).Note;
    public string Latency { get; set; } = "—";
    public bool Chosen { get; set; }
    public bool Available { get; init; }
    public string Action => Chosen ? "Выключить" : "Включить";
}

/// <summary>
/// DNS: как программа узнаёт адреса сайтов.
/// </summary>
/// <remarks>
/// <para>
/// Речь только о том, кого спрашивает движок туннеля. Настройки DNS самой Windows не трогаются
/// ни здесь, ни где-либо ещё: подмена системного резолвера ломает то, что от него зависит —
/// корпоративные имена, принтеры, сетевые диски, — и переживает удаление программы.
/// </para>
/// <para>
/// Замер один — обзор серверов (<see cref="DnsSurvey"/>): настоящими запросами DoH, DoT и UDP
/// через адаптер, мимо туннеля. Его итог красит строки таблицы и «Подменяет ответы».
/// </para>
/// </remarks>
public partial class DnsView : UserControl
{
    /// <summary>Сколько серверов на виду, пока не нажали «Показать все».</summary>
    private const int PageSize = 8;

    private CancellationTokenSource? _work;
    private CancellationTokenSource? _cryptWork;

    private bool _showAll;

    private IReadOnlyList<ResolverRow> _resolvers = [];

    /// <summary>Последний обзор за сеанс: строки, итог словами и время.</summary>
    private sealed record LastSurvey(IReadOnlyList<DnsSurveyRow> Rows, string Status, DateTime At);

    /// <summary>
    /// Последний обзор — общий для всех заходов на вкладку.
    /// </summary>
    /// <remarks>
    /// Вкладка пересоздаётся при каждом заходе, и задержки пропадали бы, стоило уйти и вернуться.
    /// Только на время работы окна: задержка с прошлого запуска уже ни о чём не говорит.
    /// </remarks>
    private static LastSurvey? _last;

    /// <summary>
    /// Сайт, чей значок — логотип сервера (SiteIcons).
    /// </summary>
    /// <remarks>
    /// Имя DoH для этого годится не всегда: у dns.quad9.net и common.dot.dns.yandex.net значка нет,
    /// он на главном сайте. Неизвестным и своим — по имени DoH без первой части; нет и его — буква.
    /// </remarks>
    private static string? LogoSite(DnsProvider provider)
    {
        var name = provider.Name;

        if (name.StartsWith("Google", StringComparison.OrdinalIgnoreCase)) return "dns.google";
        if (name.StartsWith("Cloudflare", StringComparison.OrdinalIgnoreCase)) return "one.one.one.one";
        if (name.StartsWith("Quad9", StringComparison.OrdinalIgnoreCase)) return "quad9.net";
        if (name.StartsWith("AdGuard", StringComparison.OrdinalIgnoreCase)) return "adguard-dns.io";
        if (name.StartsWith("Yandex", StringComparison.OrdinalIgnoreCase)) return "dns.yandex.ru";
        // С www: голый opendns.com переадресует на http://www… — с https на http загрузчик не идёт.
        if (name.StartsWith("OpenDNS", StringComparison.OrdinalIgnoreCase)) return "www.opendns.com";
        if (name.StartsWith("CleanBrowsing", StringComparison.OrdinalIgnoreCase)) return "cleanbrowsing.org";
        if (name.StartsWith("NextDNS", StringComparison.OrdinalIgnoreCase)) return "nextdns.io";
        if (name.StartsWith("ControlD", StringComparison.OrdinalIgnoreCase)) return "controld.com";
        if (name.StartsWith("Alibaba", StringComparison.OrdinalIgnoreCase)) return "alidns.com";

        if (provider.TlsName is not { } tls)
            return null;

        var labels = tls.Split('.');

        return labels.Length > 2 ? string.Join('.', labels[^2..]) : tls;
    }

    public DnsView()
    {
        InitializeComponent();
        StatusLook.Attach(StatusBox, Status, StatusMark);
        StatusLook.Attach(OwnStatusBox, OwnStatus, OwnStatusMark);

        // Правые места шапок — из кода: Slots.Right как свойство-элемент в XAML не собирается.
        Slots.SetRight(NowCard, _pill);
        Slots.SetRight(ServersCard, _count);
        _pill.SetResourceReference(StyleProperty, "Pill");

        Loaded += (_, _) => Reload();
        Unloaded += (_, _) =>
        {
            _work?.Cancel();
            _cryptWork?.Cancel();
            Resolvers.ItemsSource = CryptModes.ItemsSource = TunnelList.ItemsSource = null;
        };
    }

    private readonly ContentControl _pill = new();
    private readonly TextBlock _count = new();

    private void Reload()
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);
        var verdicts = ResolverVerdicts.Load();

        // Те же провайдеры, что в обзоре, — все, кого движок может спрашивать по DoH. Свои — и без DoH:
        // выбрать такой туннелю нельзя, но убрать надо где-то уметь.
        _resolvers = DnsSurvey.All.Where(p => p.Choosable || p.Own)
            .Select(p => new ResolverRow
            {
                Name = p.Name,
                Address = p.TlsAddress ?? p.Udp[0],
                Note = p.Note ?? string.Empty,
                Chosen = !settings.UseRouterDns && settings.DnsCryptActive is null && p.Choosable && string.Equals(p.TlsAddress, settings.DnsServer, StringComparison.Ordinal),
                Own = p.Own,
                Choosable = p.Choosable,
                Udp = p.Udp.Count > 0 ? p.Udp[0] : string.Empty,
                Site = LogoSite(p),
                Marks = VerdictMarks(verdicts, p),
            })
            .ToList();


        if (_last is { } last)
        {
            foreach (var row in last.Rows)
                Fill(_resolvers, row);

            Status.Text = $"Отклик взят из проверки в {last.At:HH:mm}.";
        }

        ShowState(settings);
    }

    /// <summary>Пометка по запомненному вердикту обзора — пока свежий замер её не заменил.</summary>
    private static IReadOnlyList<string> VerdictMarks(IReadOnlyDictionary<string, ResolverVerdict> verdicts, DnsProvider p) =>
        verdicts.TryGetValue(ResolverVerdicts.Key(p), out var v)
            ? [v.Kind switch
            {
                ResolverVerdictKind.Blocked => DnsMarks.Blocked,
                ResolverVerdictKind.UdpSpoofed => DnsMarks.UdpSpoofed,
                _ => "не тронут",
            }]
            : [];

    /// <summary>Что выбрано сейчас — словами для «Сейчас» и сообщений.</summary>
    private static string Chosen(AppSettings settings)
    {
        if (settings.UseRouterDns)
            return $"DNS роутера · {settings.RouterDnsAddress}";

        if (settings.DnsCryptActive is { } mode)
            return DnsCrypt.Describe(mode).Title is var title && title.StartsWith("DNSCrypt", StringComparison.OrdinalIgnoreCase) ? title : $"DNSCrypt · {title}";

        var known = DnsSurvey.ByAddress(settings.DnsServer);
        var name = known is null ? settings.DnsServer : known.Name;

        return settings.DnsAuto ? $"Автоматически · {name}" : name;
    }

    /// <summary>Что выбрано, коротко — для пункта меню: «Alibaba», «DNSCrypt», «Роутер».</summary>
    internal static string ShortName(AppSettings settings)
    {
        if (settings.UseRouterDns)
            return "Роутер";

        if (settings.DnsCryptActive is not null)
            return "DNSCrypt";

        var name = DnsSurvey.ByAddress(settings.DnsServer)?.Name ?? settings.DnsServer;

        return name.Length > 12 ? name[..11] + "…" : name;
    }

    /// <summary>Всё, что зависит от настроек: способ, «Сейчас», путь для VPN, списки.</summary>
    private void ShowState(AppSettings settings)
    {
        bool crypt = settings.DnsCryptActive is not null && !settings.UseRouterDns;
        bool auto = settings.DnsAuto && !settings.UseRouterDns && !crypt;

        ModeAuto.IsChecked = auto;
        ModeCrypt.IsChecked = crypt;
        ModeRouter.IsChecked = settings.UseRouterDns;

        // Сервер выбран в списке вручную — ни один из трёх способов не подходит, показываем его.
        bool own = !auto && !crypt && !settings.UseRouterDns;
        ModeOwn.IsChecked = own;
        ModeOwn.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        ModeOwnNote.Text = $"{Chosen(settings)} — выбран в списке серверов ниже.";

        NowValue.Text = Chosen(settings);
        (Window.GetWindow(this) as MainWindow)?.RefreshNav();
        _pill.Content = settings.UseRouterDns ? "роутер" : "защищено";
        _pill.SetResourceReference(StyleProperty, settings.UseRouterDns ? "PillWarn" : "PillOk");

        SeesValue.Text = settings.UseRouterDns ? "зависит от роутера" : "нет";
        SeesValue.SetResourceReference(TextBlock.ForegroundProperty, settings.UseRouterDns ? "Muted" : "Ok");

        int spoofed = _last?.Rows.Count(r => r.Spoofed > 0) ?? -1;

        SpoofValue.Text = spoofed < 0 ? "ещё не проверяли" : spoofed > 0 ? "да, но это не мешает" : "нет";
        SpoofValue.SetResourceReference(TextBlock.ForegroundProperty, spoofed > 0 ? "Warn" : "Muted");

        // Путь для VPN: у DNS роутера и шифрованного DNS он хранится, но не действует.
        ViaAuto.IsChecked = settings.DnsVia == DnsRoute.Auto;
        ViaDirect.IsChecked = settings.DnsVia == DnsRoute.Direct;
        ViaTunnel.IsChecked = settings.DnsVia == DnsRoute.Tunnel;
        bool viaApplies = !settings.UseRouterDns && !crypt;
        ViaAuto.IsEnabled = ViaDirect.IsEnabled = ViaTunnel.IsEnabled = viaApplies;

        // Настройки способа — только у выбранного: у остальных они не действуют.
        CryptCard.Visibility = crypt ? Visibility.Visible : Visibility.Collapsed;
        RouterCard.Visibility = settings.UseRouterDns ? Visibility.Visible : Visibility.Collapsed;
        ViaCard.Visibility = viaApplies ? Visibility.Visible : Visibility.Collapsed;

        RouterDnsIp.Text = settings.RouterDnsAddress;

        var fallback = RouterDnsConnection.ConfigWarning(settings);

        if (fallback is not null)
        {
            ShowRouterStatus(fallback, RouterDnsFit.Unknown);
        }
        else if (settings.UseRouterDns && _lastCheck is { } last && last.Address == settings.RouterDnsAddress)
        {
            ShowRouterStatus(Enabled(last.Check), last.Check.Fit);
        }
        else if (settings.UseRouterDns)
        {
            // Включён до этого запуска окна: проверить заново, чтобы предупреждение о подмене не пропадало
            // с перезапуском. Раз на адрес за запуск.
            ShowRouterStatus("Включён. Заработает после перезапуска движков.", null);
            _lastCheck = null;

            if (_recheckedFor != settings.RouterDnsAddress)
            {
                _recheckedFor = settings.RouterDnsAddress;
                _ = CheckRouterAsync(settings.RouterDnsAddress, enabled: true);
            }
        }

        ShowCrypt(settings);
        ShowServers();
        var ownServers = _resolvers.Where(r => r.Own).ToList();
        TunnelList.ItemsSource = ownServers;
        TunnelListTitle.Visibility = ownServers.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private bool Passes(ResolverRow row)
    {
        var text = row.MarkText.ToLowerInvariant();

        if (FUp.IsChecked == true)
            return row.Key is "Success" or "Warn";

        if (FNoAds.IsChecked == true)
            return text.Contains("реклам");

        if (FFamily.IsChecked == true)
            return text.Contains("семь") || text.Contains("взросл");

        return true;
    }

    /// <summary>Таблица «Все серверы»: отбор, первая страница либо все, счёт в шапке.</summary>
    private void ShowServers()
    {
        var found = _resolvers.Where(Passes).ToList();
        bool paged = !_showAll && found.Count > PageSize;

        Resolvers.ItemsSource = paged ? found.Take(PageSize).ToList() : found;

        int up = _resolvers.Count(r => r.Key is "Success" or "Warn");

        _count.Text = _last is null ? $"{_resolvers.Count}" : $"{_resolvers.Count} · работают {up}";
        MoreButton.Visibility = found.Count > PageSize ? Visibility.Visible : Visibility.Collapsed;
        MoreButton.Content = paged ? $"Показать все {found.Count}" : "Свернуть";
    }

    private void OnMore(object sender, RoutedEventArgs e)
    {
        _showAll = !_showAll;
        ShowServers();
    }

    private void OnServerFilter(object sender, RoutedEventArgs e) => ShowServers();

    // --- Способ узнавать адреса ---

    /// <summary>«Автоматически»: автовыбор быстрейшего DoH; сразу запускает замер.</summary>
    private void OnModeAuto(object sender, RoutedEventArgs e) => SetAuto(on: true, sender);

    private void SetAuto(bool on, object sender)
    {
        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);
            var next = settings with { DnsAuto = on, UseRouterDns = false, DnsCrypt = on ? null : settings.DnsCrypt };

            next.Save(AppSettings.DefaultPath);
            ShowState(next);

            if (on)
            {
                Status.Text = "Подбираю самый быстрый сервер…";
                OnSurvey(sender, new RoutedEventArgs());
            }
            else
            {
                Status.Text = "Автоподбор выключен: остаётся " + Chosen(next) + ".";
            }

            this.Offer(on ? "DNS: автоматически" : "DNS: автоподбор выключен");
        }
        catch (Exception ex)
        {
            Status.Text = "Выбор не записался: " + ex.GetBaseException().Message;
        }
    }


    /// <summary>«Шифрованный DNS»: включает последний выбранный режим DNSCrypt либо первый из списка.</summary>
    private void OnModeCrypt(object sender, RoutedEventArgs e)
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        if (!File.Exists(DnsCrypt.Executable()))
        {
            Status.Text = "Шифрованный DNS не входит в эту сборку: нет папки engines\\dnscrypt.";
            ShowState(settings);
            return;
        }

        SetCrypt(settings.DnsCryptActive ?? DnsCrypt.Modes[0], on: true);
    }

    private void SetCrypt(DnsCryptMode mode, bool on)
    {
        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);
            var next = settings with { DnsCrypt = on ? DnsCrypt.Key(mode) : null, UseRouterDns = on ? false : settings.UseRouterDns };

            next.Save(AppSettings.DefaultPath);
            ShowState(next);

            Status.Text = on
                ? $"{DnsCrypt.Describe(mode).Title}: вступит в силу после следующего запуска движков."
                : "Шифрованный DNS выключен. Вступит в силу после следующего запуска движков.";
            this.Offer(on ? $"DNS: {DnsCrypt.Describe(mode).Title}" : "Шифрованный DNS выключен");
        }
        catch (Exception ex)
        {
            CryptStatus.Text = "Выбор не записался: " + ex.GetBaseException().Message;
        }
    }

    private void OnCryptChoose(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: CryptRow row })
            SetCrypt(row.Mode, on: !row.Chosen);
    }

    private void ShowCrypt(AppSettings settings, IReadOnlyList<DnsCryptLatency>? latency = null)
    {
        bool bundled = File.Exists(DnsCrypt.Executable());

        CryptModes.ItemsSource = DnsCrypt.Modes.Select(mode => new CryptRow
        {
            Mode = mode,
            Available = bundled,
            Chosen = settings.DnsCryptActive == mode,
            Latency = latency?.FirstOrDefault(l => l.Mode == mode) is { } l
                ? l.Ms is { } ms ? $"{ms:0} мс" : l.Failure
                : "—",
        }).ToList();

        CryptStatus.Text = !bundled
            ? "Шифрованный DNS не входит в эту сборку (нет папки engines\\dnscrypt)."
            : settings.UseRouterDns && settings.DnsCrypt is { Length: > 0 }
                ? "Включён DNS роутера: выбор сохранится, но подействует после его выключения."
                : string.Empty;
        CryptMeasure.IsEnabled = bundled;
    }

    private async void OnCryptMeasure(object sender, RoutedEventArgs e)
    {
        _cryptWork?.Cancel();
        _cryptWork = new CancellationTokenSource();
        var token = _cryptWork.Token;

        CryptMeasure.IsEnabled = false;
        CryptStatus.Text = "Замеряю: каждому серверу нужно до 15 секунд…";

        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);
            var result = await DnsCryptProbe.MeasureAllAsync(settings.DnsCryptActive, token);

            if (token.IsCancellationRequested)
                return;

            ShowCrypt(settings, result);
            CryptStatus.Text = "Отклик — середина трёх ответов на разные сайты.";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            CryptStatus.Text = "Замер не удался: " + ex.GetBaseException().Message;
            CryptMeasure.IsEnabled = true;
        }
    }

    // --- Путь для VPN ---

    private void OnVia(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag } || !Enum.TryParse<DnsRoute>(tag, out var route))
            return;

        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);

            // Выбор того же самого — не выбор.
            if (settings.DnsVia == route)
                return;

            var next = settings with { DnsVia = route };

            next.Save(AppSettings.DefaultPath);
            ShowState(next);

            Status.Text = (next.NeedsDnsEngine
                ? "Имена будет разрешать движок без выхода, по DoH."
                : route switch
                {
                    DnsRoute.Tunnel => "Имена будут разрешаться внутри туннеля.",
                    DnsRoute.Direct => "Имена будут разрешаться напрямую.",
                    _ => "Сначала напрямую, при отказе DoH — по TCP к тому же серверу, затем через туннель.",
                }) + " Вступит в силу после следующего запуска движков.";

            this.Offer($"DNS: {DnsRoutes.Word(route)}");
        }
        catch (Exception ex)
        {
            Status.Text = "Выбор не записался: " + ex.GetBaseException().Message;
        }
    }

    // --- DNS роутера ---

    /// <summary>
    /// Последняя проверка роутера за этот запуск окна — чтобы предупреждение
    /// стояло и при новом заходе на вкладку (вкладка создаётся заново).
    /// </summary>
    private static (string Address, RouterDnsCheck Check)? _lastCheck;

    /// <summary>Адрес, который уже перепроверялся при показе вкладки.</summary>
    private static string? _recheckedFor;

    /// <summary>Подпись под карточкой: жёлтая — предупреждение, красная — отказ.</summary>
    private void ShowRouterStatus(string text, RouterDnsFit? fit)
    {
        RouterDnsStatus.Text = text;

        if (fit is RouterDnsFit.Spoofs or RouterDnsFit.Unknown)
            RouterDnsStatus.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
        else if (fit is RouterDnsFit.Silent)
            RouterDnsStatus.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
        else
            RouterDnsStatus.ClearValue(TextBlock.ForegroundProperty);
    }

    /// <summary>Итог проверки для включённого DNS роутера.</summary>
    private static string Enabled(RouterDnsCheck check) => check.Fit switch
    {
        RouterDnsFit.Spoofs => check.Text + " DNS роутера всё равно включён: если сайты под десинком или напрямую перестанут открываться, выключите его.",
        RouterDnsFit.Silent => check.Text + " DNS роутера включён, но сейчас не отвечает.",
        _ => check.Text + " DNS роутера включён — действует после перезапуска движков.",
    };

    /// <summary>«DNS роутера»: включается через проверку; не прошла — способ остаётся прежним.</summary>
    private async void OnModeRouter(object sender, RoutedEventArgs e)
    {
        if (AppSettings.Load(AppSettings.DefaultPath).UseRouterDns)
            return;

        bool ok = await SaveRouterDnsAsync();

        if (!ok)
        {
            ShowState(AppSettings.Load(AppSettings.DefaultPath));

            // Не вышло — карточка с адресом остаётся на виду, чтобы его можно было поправить.
            RouterCard.Visibility = Visibility.Visible;
        }
    }

    /// <summary>Проверить роутер и включить его DNS — с предупреждением, если он подменяет.</summary>
    /// <remarks>
    /// Включение идёт через проверку: роутер, подменяющий закрытые имена, молча закрыл бы сайты под десинком
    /// (<see cref="RouterDnsConnection.CheckAsync"/>). Не запрещает — только молчащий роутер (<see cref="RouterDnsCheck.Allows"/>).
    /// </remarks>
    private async Task<bool> SaveRouterDnsAsync()
    {
        if (!RouterDnsSettings.TryNormalize(RouterDnsIp.Text, out var address))
        {
            ShowRouterStatus("Введите адрес роутера в домашней сети, например 192.168.1.1. IPv6, имена и публичные DNS здесь не подходят.", RouterDnsFit.Silent);
            Status.Text = "Адрес роутера не распознан — впишите его в «DNS роутера».";
            return false;
        }

        var check = await CheckRouterAsync(address, enabled: false);

        if (check is null || !check.Allows)
        {
            Status.Text = "DNS роутера не включён: " + (check?.Text ?? "проверка не удалась");
            return false;
        }

        try
        {
            var settings = RouterDnsSettings.Select(AppSettings.Load(), address);
            settings.Save(AppSettings.DefaultPath);
            ShowState(settings);
            Status.Text = check.Warns
                ? "DNS роутера включён с предупреждением, см. «DNS роутера». Перезапустите движки."
                : "DNS роутера включён. Перезапустите движки.";
            this.Offer("DNS роутера включён");
            return true;
        }
        catch (Exception ex)
        {
            ShowRouterStatus("Сохранить не удалось: " + ex.GetBaseException().Message, RouterDnsFit.Silent);
            return false;
        }
    }

    /// <summary>Проверка роутера с запертыми на её время кнопками; <c>null</c> — сорвалась.</summary>
    /// <param name="enabled">DNS роутера уже включён — подпись говорит о включённом.</param>
    private async Task<RouterDnsCheck?> CheckRouterAsync(string address, bool enabled)
    {
        RouterDnsTest.IsEnabled = ModeRouter.IsEnabled = false;
        ShowRouterStatus("Опрашиваю роутер: отвечает ли он и не подменяет ли заблокированные сайты…", null);

        try
        {
            var check = await RouterDnsConnection.CheckAsync(address, CancellationToken.None);
            _lastCheck = (address, check);
            ShowRouterStatus(enabled ? Enabled(check) : check.Allows ? check.Text : check.Text + " DNS роутера не включён.", check.Fit);
            return check;
        }
        catch (Exception ex)
        {
            ShowRouterStatus("Проверку выполнить не удалось: " + ex.GetBaseException().Message, RouterDnsFit.Silent);
            return null;
        }
        finally
        {
            RouterDnsTest.IsEnabled = ModeRouter.IsEnabled = true;
        }
    }

    /// <summary>Enter в поле адреса: у включённого DNS роутера — смена адреса с той же проверкой.</summary>
    private async void OnRouterDnsIpKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        // Кнопки выключены — проверка уже идёт: второй Enter запускал бы вторую параллельно.
        if (e.Key != System.Windows.Input.Key.Enter || !RouterDnsTest.IsEnabled || !AppSettings.Load(AppSettings.DefaultPath).UseRouterDns)
            return;

        e.Handled = true;
        await SaveRouterDnsAsync();
    }

    private async void OnRouterDnsTest(object sender, RoutedEventArgs e)
    {
        if (!RouterDnsSettings.TryNormalize(RouterDnsIp.Text, out var address))
        {
            ShowRouterStatus("Введите адрес роутера в домашней сети, например 192.168.1.1.", RouterDnsFit.Silent);
            return;
        }

        var enabled = AppSettings.Load() is { UseRouterDns: true } now && now.RouterDnsAddress == address;
        await CheckRouterAsync(address, enabled);
    }

    // --- Серверы ---

    /// <summary>Отклик DoH из обзора — в строку таблицы.</summary>
    private static void Fill(IReadOnlyList<ResolverRow> rows, DnsSurveyRow result)
    {
        var row = rows.FirstOrDefault(r => r.Address == result.Provider.TlsAddress);

        if (row is null)
            return;

        row.Marks = DnsMarks.Of(result);

        if (result.DohMs is { } ms)
        {
            row.Latency = $"{ms:0} мс";

            // Порог не про качество связи, а про ощущение: до полусекунды задержка сервера
            // теряется в открытии страницы, дальше уже заметна на каждом новом имени.
            row.Key = ms < 500 ? "Success" : "Warn";

            return;
        }

        row.Latency = result.DohFailure.Length > 0 ? result.DohFailure : "нет";
        row.Key = "Danger";
    }

    /// <summary>«Использовать»: этот сервер — апстрим туннеля; автоподбор и шифрованный DNS выключаются.</summary>
    private void OnChoose(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string address })
            return;

        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath) with { DnsServer = address, DnsAuto = false, UseRouterDns = false, DnsCrypt = null };
            settings.Save(AppSettings.DefaultPath);

            foreach (var row in _resolvers)
                row.Chosen = row.Choosable && row.Address == address;

            ShowState(settings);

            Status.Text = $"Сервер: {Chosen(settings)}. Вступит в силу после следующего запуска движков.";
            this.Offer($"DNS сменён на {address}");
        }
        catch (Exception ex)
        {
            Status.Text = "Выбор не записался: " + ex.GetBaseException().Message;
        }
    }

    /// <summary>
    /// Проверяет введённый сервер обзором и, если он ответил, записывает.
    /// </summary>
    /// <remarks>
    /// Меряется до записи, а не после: сервер, не ответивший ничем, в списке выглядел бы исправным,
    /// пока его не выберут и туннель не встанет. Подменяющий по UDP не отвергается: подмену делает
    /// оператор по дороге, а не сам сервер, но сказано об этом прямо.
    /// </remarks>
    private async void OnAddOwn(object sender, RoutedEventArgs e)
    {
        var (provider, problem) = CustomDns.Build(
            OwnName.Text, OwnAddress.Text, OwnDoh.Text, dohPath: null, OwnSecondary.Text);

        OwnStatus.Visibility = Visibility.Visible;

        if (provider is null)
        {
            OwnStatus.Text = problem;
            return;
        }

        OwnAddButton.IsEnabled = false;
        OwnStatus.Text = $"Проверяю {provider.Name}…";

        try
        {
            var row = (await DnsSurvey.SurveyAllAsync([provider])).Single();

            bool doh = row.DohMs is not null;
            bool udp = row.UdpMs is not null;

            if (!doh && !udp && row.DotMs is null)
            {
                OwnStatus.Text = $"{provider.Name} не ответил ничем: обычный DNS — {Why(row.UdpFailure)}"
                    + (provider.TlsName is null ? string.Empty : $", шифрованный — {Why(row.DohFailure)}")
                    + ". Не добавлен.";
                return;
            }

            CustomDns.Save(provider);

            var parts = new List<string>();

            if (udp)
                parts.Add($"обычный {row.UdpMs:0} мс");

            if (provider.TlsName is not null)
                parts.Add(doh ? $"шифрованный {row.DohMs:0} мс" : $"шифрованный не ответил ({Why(row.DohFailure)})");

            var verdict = provider.TlsName is null
                ? "Для VPN не годится — нет адреса для шифрования."
                : doh
                    ? "Можно выбрать в таблице «Все серверы»."
                    : "В список попал, но шифрованный адрес не ответил — для VPN он не заработает, пока молчит.";

            if (row.Spoofed > 0)
                verdict += $" Обычный DNS у него подменяют по дороге ({row.Spoofed}/{row.SpoofChecked}) — пользуйтесь шифрованным.";

            OwnStatus.Text = $"Добавлен {provider.Name}: {string.Join(", ", parts)}. {verdict}";

            OwnName.Clear();
            OwnAddress.Clear();
            OwnSecondary.Clear();
            OwnDoh.Clear();

            Reload();
        }
        catch (Exception ex)
        {
            OwnStatus.Text = "Проверить не удалось: " + ex.GetBaseException().Message;
        }
        finally
        {
            OwnAddButton.IsEnabled = true;
        }
    }

    private static string Why(string failure) => failure.Length > 0 ? failure : "без отклика";

    private void OnRemoveOwn(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string udp, DataContext: ResolverRow row } || udp.Length == 0)
            return;

        try
        {
            CustomDns.Remove(udp);

            // Выбранный туннелю — остаётся в настройках адресом без имени, и DoH к нему не поднимется.
            var settings = AppSettings.Load(AppSettings.DefaultPath);

            Reload();

            Status.Text = row.Chosen || settings.DnsServer == row.Address
                ? $"Убран {row.Name}. Он был выбран для VPN — выберите другой, иначе DoH не поднимется."
                : $"Убран {row.Name}.";
        }
        catch (Exception ex)
        {
            Status.Text = "Удалить не удалось: " + ex.GetBaseException().Message;
        }
    }

    /// <summary>
    /// После обзора, при включённом автовыборе, ставит быстрейший сервер.
    /// </summary>
    /// <remarks>
    /// Решает библиотека (<see cref="DnsSurvey.Fastest"/>): окно только записывает выбор.
    /// Тот же — не выбор: без смены не зовём и перезапуск.
    /// </remarks>
    private void PickFastest(IReadOnlyList<DnsSurveyRow> all)
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        if (!settings.DnsAuto || settings.UseRouterDns || settings.DnsCryptActive is not null)
            return;

        if (DnsSurvey.Fastest(all) is not { TlsAddress: { } address } best)
        {
            Status.Text = "Ни один DNS-сервер для VPN не ответил по DoH, выбор прежний.";
            return;
        }

        if (settings.DnsServer == address)
        {
            Status.Text = $"Автоподбор: самый быстрый уже выбран — {best.Name}.";
            return;
        }

        var next = settings with { DnsServer = address };
        next.Save(AppSettings.DefaultPath);

        foreach (var row in _resolvers)
            row.Chosen = row.Choosable && row.Address == address;

        ShowState(next);

        Status.Text = $"Автоподбор: {best.Name}. Вступит в силу после следующего запуска движков.";
        this.Offer($"DNS сменён на {best.Name}");
    }

    /// <summary>
    /// «Проверить все» — кто отвечает на самом деле и подменяет ли.
    /// </summary>
    /// <remarks>
    /// Строки таблицы красятся по мере готовности: серверов десятки, и таблица, молчащая
    /// до последнего, выглядела бы зависшей.
    /// </remarks>
    private async void OnSurvey(object sender, RoutedEventArgs e)
    {
        SurveyButton.IsEnabled = false;

        _work?.Cancel();
        _work = new CancellationTokenSource();

        var done = new List<DnsSurveyRow>();
        Status.Text = "Проверяю серверы мимо VPN…";

        foreach (var choice in _resolvers)
        {
            choice.Latency = "…";
            choice.Key = "Faint";
        }

        ShowServers();

        try
        {
            var progress = new Progress<DnsSurveyRow>(row =>
            {
                done.Add(row);
                Fill(_resolvers, row);
                ShowServers();
            });

            var all = await DnsSurvey.SurveyAllAsync(progress: progress, cancellationToken: _work.Token);

            PickFastest(all);

            var intercepted = all.Where(r => r.Spoofed > 0).Select(r => r.Provider.Name).ToList();

            var text = intercepted.Count == 0
                ? "Подмены обычного DNS нет."
                : $"Обычный DNS подменяют у: {string.Join(", ", intercepted)}. Пользуйтесь шифрованным.";

            _last = new LastSurvey(all, text, DateTime.Now);

            if (Status.Text.StartsWith("Проверяю", StringComparison.Ordinal))
                Status.Text = text;

            ShowState(AppSettings.Load(AppSettings.DefaultPath));
        }
        catch (OperationCanceledException)
        {
            Status.Text = "Проверка прервана.";

            // Прервана уходом с вкладки — что успели, то и запомнили.
            if (done.Count > 0)
                _last = new LastSurvey(done.ToList(), $"Проверка прервана: {done.Count} из {DnsSurvey.All.Count}.", DateTime.Now);
        }
        catch (Exception ex)
        {
            Status.Text = "Проверить не удалось: " + ex.GetBaseException().Message;
        }
        finally
        {
            SurveyButton.IsEnabled = true;
        }
    }
}
