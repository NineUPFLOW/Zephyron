using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Zephyron.Core;
using Zephyron.Core.Diagnostics;
using Zephyron.Core.Rules;
using Zephyron.Core.Services;
using Zephyron.Supervisor;
using Zephyron.Zapret;
using NetPing = System.Net.NetworkInformation.Ping;

namespace Zephyron.Gui.Views;

/// <summary>Точка таблицы: цвет, знак и почему.</summary>
public sealed record PickDot(string Dot, Brush Brush, string? Tip);

/// <summary>Строка таблицы подробностей: заголовок раздела, адрес с точками или широкая строка (DNS, пинг).</summary>
public sealed class PickDetailRow
{
    public string? Group { get; init; }
    public string Name { get; init; } = string.Empty;
    public PickDot? Http { get; init; }
    public PickDot? Tls12 { get; init; }
    public PickDot? Tls13 { get; init; }
    public PickDot? Cut { get; init; }
    public string? Wide { get; init; }
    public Brush? WideBrush { get; init; }
    public string Time { get; init; } = string.Empty;

    public Visibility GroupVisible => Group is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility RowVisible => Group is null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DotsVisible => Wide is null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility WideVisible => Wide is null ? Visibility.Collapsed : Visibility.Visible;
}

/// <summary>Карточка пресета слева.</summary>
public sealed class PickCard
{
    public required string Name { get; init; }
    public string Score { get; init; } = "—";
    public Brush? ScoreBrush { get; init; }
    public string Summary { get; init; } = "в очереди";
    public Brush? Edge { get; init; }
    public double Fade { get; init; } = 1;
    public bool Best { get; init; }
    public bool Current { get; init; }
    public GridLength OkWidth { get; init; } = new(0, GridUnitType.Star);
    public GridLength SlowWidth { get; init; } = new(0, GridUnitType.Star);
    public GridLength FailWidth { get; init; } = new(0, GridUnitType.Star);
    public GridLength RestWidth { get; init; } = new(1, GridUnitType.Star);

    public Visibility BestVisible => Best ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CurrentVisible => Current ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PillsVisible => Best || Current ? Visibility.Visible : Visibility.Collapsed;
    public string Spoken => $"{Name}: {Score}, {Summary}";

    /// <summary>Подсказка к счёту: из чего он.</summary>
    public string? ScoreTip { get; init; }
}

/// <summary>
/// «Подобрать под мою сеть» на вкладке «Десинк»: перебор пресетов (<see cref="PresetSurvey"/>).
/// </summary>
/// <remarks>
/// Движки гасятся только на время перебора — winws2 у пресета свой, а чужой исказил бы
/// замер, — и поднимаются обратно сами, с прежним пресетом. Выбранный ставится только
/// кнопкой: подбор ничего не меняет молча.
/// </remarks>
public partial class PresetSurveyWindow : Window
{
    private enum Phase { Idle, Running, Done }

    private readonly Dictionary<string, PickResult> _results = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _running = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<(string Name, string File)> _presets = [];
    private string? _current;
    private string? _shown;
    private string? _best;
    private Phase _phase;
    private CancellationTokenSource? _stop;
    private bool _stoppedEngines;
    private bool _closeAfter;
    private IReadOnlyList<DnsLookup> _dns = [];
    private string? _dnsNote;
    private TimeSpan _dnsTook;
    private (bool Ok, long Ms)? _ping;
    private string? _log;

    /// <summary>Почему проверка не началась вовсе (адресов нет); переживает <see cref="ShowVerdict"/>.</summary>
    private string? _blockNote;

    /// <summary>Пресет, который человек поставил из окна; <c>null</c> — не ставил.</summary>
    public string? Applied { get; private set; }

    public PresetSurveyWindow()
    {
        InitializeComponent();

        var settings = AppSettings.Load(AppSettings.DefaultPath);
        _current = settings.PresetName;
        DnsName.Text = ChosenDns.Describe(settings);

        CountSets();
        ShowCards();
        ShowDetail();
        Status.Text = Estimate();
    }

    // ---------------------------------------------------------------- набор

    /// <summary>Сколько ждать: около 5 с на пресет (рабочий — 2 с, неудачный — до 6 с).</summary>
    private string Estimate()
    {
        var chosen = Chosen();
        int seconds = chosen.Count * 5 + 20;
        return $"Пресетов к проверке: {chosen.Count}. Около {(seconds < 90 ? $"{seconds} с" : $"{Math.Ceiling(seconds / 60.0):0} мин")}.";
    }

    private static IReadOnlyList<(string Name, string File)> AllPresets() => ZapretPaths.PresetFiles
        .Select(f => (Name: Path.GetFileNameWithoutExtension(f), File: f))
        .ToList();

    private static bool Ours(string name) => name.StartsWith("Zephyron", StringComparison.OrdinalIgnoreCase);

    private IReadOnlyList<(string Name, string File)> Chosen()
    {
        var all = AllPresets();
        return SetAll.IsChecked == true ? all : all.Where(p => Ours(p.Name)).ToList();
    }

    private void CountSets()
    {
        var all = AllPresets();
        SetOurs.Content = $"Пресеты Zephyron · {all.Count(p => Ours(p.Name))}";
        SetAll.Content = $"Все пресеты · {all.Count}";
    }

    private void OnSet(object sender, RoutedEventArgs e)
    {
        if (_phase == Phase.Running)
            return;

        _results.Clear();
        _best = null;
        _shown = null;
        ShowCards();
        ShowDetail();
        Verdict.Text = string.Empty;
        ApplyButton.Visibility = Visibility.Collapsed;
        Status.Text = Estimate();
    }

    private void OnScopeChanged(object sender, RoutedEventArgs e)
    {
        bool onlyYouTube = YouTubeOnlyCheck.IsChecked == true;
        MineCheck.IsEnabled = !onlyYouTube && _phase != Phase.Running;
        if (onlyYouTube)
            MineCheck.IsChecked = false;

        Status.Text = Estimate();
    }

    // ---------------------------------------------------------------- прогон

    private void OnRun(object sender, RoutedEventArgs e)
    {
        if (_phase == Phase.Running)
        {
            _stop?.Cancel();
            RunButton.IsEnabled = false;
            Status.Text = "Останавливаю…";
            return;
        }

        _ = RunAsync();
    }

    private async Task RunAsync()
    {
        _presets = Chosen();

        if (_presets.Count == 0)
        {
            Status.Text = $"В папке {ZapretPaths.PresetDirectory} нет пресетов.";
            return;
        }

        var paths = ZapretPaths.Discover();

        if (paths is null || !File.Exists(paths.ExecutablePath))
        {
            Status.Text = "Не найден winws2 — проверять нечем. Переустановите программу.";
            return;
        }

        _stop = new CancellationTokenSource();
        var token = _stop.Token;
        _results.Clear();
        _running.Clear();
        _best = null;
        _shown = null;
        _blockNote = null;
        SetPhase(Phase.Running);

        var settings = AppSettings.Load(AppSettings.DefaultPath);
        _current = settings.PresetName;
        DnsName.Text = ChosenDns.Describe(settings);
        var clock = Stopwatch.StartNew();

        try
        {
            bool onlyYouTube = YouTubeOnlyCheck.IsChecked == true;
            bool withMine = !onlyYouTube && MineCheck.IsChecked == true;
            var targets = await Task.Run(() => DesyncTargets(settings, paths.Root, withMine, onlyYouTube), token);
            bool cut = CutCheck.IsChecked == true;

            // Имена — пока движки ещё работают: dnscrypt-proxy живёт только с ними.
            Status.Text = $"Ищу адреса через {DnsName.Text}…";
            var dnsClock = Stopwatch.StartNew();
            var pinging = PingAsync(token);
            (_dns, _dnsNote) = await ChosenDns.ResolveAsync(settings, targets.Select(t => t.Host).ToList(), token);
            _dnsTook = dnsClock.Elapsed;
            _ping = await pinging;

            var addressed = targets
                .Select(t => (Target: t, Address: _dns.FirstOrDefault(d => d.Host == t.Host) is { Address: { } a, Stub: false } ? a : (IPAddress?)null))
                .ToList();

            // Адресов нет вовсе — измерять нечего. Раньше подбор всё равно гасил движки
            // и прогонял все 81 пресет впустую: отчёт 30.12 — 38 секунд и «0 %» у каждого.
            if (addressed.All(a => a.Address is null))
            {
                _blockNote = $"Ни одно имя не разрешилось через {DnsName.Text}"
                    + (_dnsNote is null ? string.Empty : $" ({_dnsNote})")
                    + ". Проверять нечем: выберите другой DNS на вкладке «DNS» и повторите.";
                Status.Text = "Адреса не нашлись — проверять нечем.";
                SetPhase(Phase.Idle);
                return;
            }

            if (EnginesAlive())
            {
                Status.Text = "Останавливаю движки на время проверки…";

                // Отметка до ожидания: «Стоп» посреди остановки оставил бы движки лежать.
                _stoppedEngines = true;
                await EngineControl.StopAsync("подбор пресета", token);
            }

            // Туннель и DNS уходят не мгновенно: пока карта TUN в системе, соединения пресета
            // уходили бы в неё и молчали.
            await EnginesGoneAsync(token);

            if (await StrangerWinwsAsync(token))
            {
                Status.Text = "Работает посторонний winws2 (другая программа обхода) — он исказил бы замер. Закройте её и повторите.";
                SetPhase(Phase.Idle);
                return;
            }

            // Сперва нынешний пресет и наши: провайдер, увидев много сломанных приветствий, минутами
            // придерживает соединения, и тем, кто идёт последними, достаётся заниженный счёт.
            _presets = _presets
                .OrderBy(p => string.Equals(p.Name, _current, StringComparison.OrdinalIgnoreCase) ? 0 : Ours(p.Name) ? 1 : 2)
                .ToList();

            int index = 0;

            // Каждый пресет — целиком, как в проверке Flowseal: без отсева и перепроверок (владелец 11.12).
            foreach (var (name, file) in _presets)
            {
                token.ThrowIfCancellationRequested();

                index++;
                _running.Clear();
                _running.Add(name);
                _shown ??= name;
                Status.Text = $"Проверяю «{name}» — {index} из {_presets.Count} · {targets.Count * 4} проверок на пресет";
                Bar.Value = (index - 1) / (double)_presets.Count;
                TimeLeft.Text = Remaining(clock.Elapsed, index - 1, _presets.Count);
                ShowCards();

                _results[name] = await PresetSurvey.RunAsync(name, file, paths.ExecutablePath, paths.Root, settings, addressed, cut, null, token);
                _best = PresetSurvey.Rank(Scored().Values).FirstOrDefault(r => r.Error is null && r.Counted > 0)?.Preset;

                if (_shown == name || !_results.ContainsKey(_shown!))
                    _shown = name;

                ShowCards();
                ShowDetail();
            }

            _running.Clear();
            Bar.Value = 1;
            SaveLog();
            TimeLeft.Text = string.Empty;
            Status.Text = $"Проверено пресетов: {_results.Count} за {clock.Elapsed.TotalSeconds:0} с."
                + (_log is null ? string.Empty : $" Журнал — reports\\{Path.GetFileName(_log)}.");
            _shown = _best ?? _shown;
            SetPhase(Phase.Done);
        }
        catch (OperationCanceledException)
        {
            _running.Clear();
            SaveLog();
            Status.Text = _results.Count == 0 ? "Остановлено." : $"Остановлено: проверено {_results.Count} из {_presets.Count}.";
            SetPhase(_results.Count == 0 ? Phase.Idle : Phase.Done);
        }
        catch (Exception ex)
        {
            _running.Clear();
            Status.Text = "Проверка прервалась: " + ex.GetBaseException().Message;
            SetPhase(_results.Count == 0 ? Phase.Idle : Phase.Done);
        }
        finally
        {
            ShowCards();
            ShowDetail();
            ShowVerdict();
            await RestoreEnginesAsync();

            if (_closeAfter)
                Close();
        }
    }

    /// <summary>Журнал прогона в reports — для поддержки; не записался — не беда.</summary>
    private void SaveLog()
    {
        if (_results.Count == 0)
            return;

        try
        {
            _log = PresetSurvey.SaveLog(PresetSurvey.Describe(_results.Values, DnsName.Text, _dns, _dnsNote, DateTimeOffset.Now));
        }
        catch (Exception)
        {
            _log = null;
        }
    }

    /// <summary>
    /// Адреса подбора — только то, что у человека идёт десинком: идущее через VPN или напрямую
    /// пресет не касается (владелец 11.12).
    /// </summary>
    private static IReadOnlyList<PickTarget> DesyncTargets(AppSettings settings, string root, bool withMine, bool onlyYouTube)
    {
        var engine = RuleSetLoader.LoadFor(settings);
        bool Desync(string host) => ServiceRouting.ModeFor(host, engine) == RoutingMode.Desync;

        var mine = new List<string>();

        if (withMine)
        {
            var userRules = UserRulesFile.Load();

            mine.AddRange(ServiceCatalog.All
                .SelectMany(service => ServiceRouting.Describe(service, engine, root, userRules))
                .Where(p => !p.Off && p.Mode == RoutingMode.Desync && !p.Part.ByAddress && !p.Part.Bulk)
                .Select(p => (p.Part.Probe ?? p.Example ?? string.Empty).TrimStart('*', '.'))
                .Where(h => h.Contains('.')));
        }

        // С YouTube WS сервер видео отвечает пробе не так, как плееру: его статус в подборе врёт
        // (так и сказано в заметках к WS) — видео с WS проверяется только в плеере.
        bool ws = Zephyron.Zapret.YouTubeWs.Find(settings.YouTubeWs) is not null;

        var targets = PresetSurvey.Targets(mine, Desync)
            .Where(t => !ws || t.Host != "redirector.googlevideo.com")
            .ToList();

        // Процент должен отражать реальный видеопоток, а не ответ redirector,
        // который может быть зелёным при зависшем видео.
        return FilterYouTubeOnly(PresetSurvey.WithVideoNodes(targets, RecentNodes.FromDnsCache(), Desync), onlyYouTube);
    }

    /// <summary>Сужает замер до YouTube, включая реальные узлы googlevideo.</summary>
    internal static IReadOnlyList<PickTarget> FilterYouTubeOnly(IEnumerable<PickTarget> targets, bool onlyYouTube) =>
        onlyYouTube
            ? targets.Where(t => t.Group.Equals("YouTube", StringComparison.OrdinalIgnoreCase)).ToList()
            : targets.ToList();

    private static string Remaining(TimeSpan spent, int done, int total)
    {
        if (done == 0)
            return string.Empty;

        var left = TimeSpan.FromTicks(spent.Ticks / done * (total - done));
        return left.TotalSeconds < 60 ? $"осталось {left.TotalSeconds:0} с" : $"осталось {left.TotalMinutes:0} мин";
    }

    private static bool EnginesAlive() =>
        EngineControl.IsRunning || SupervisorState.Load(SupervisorState.DefaultPath)?.IsSupervisorAlive() == true;

    /// <summary>Ждёт, пока туннель и DNS-движок уйдут, и даёт сети секунду прийти в себя.</summary>
    private static async Task EnginesGoneAsync(CancellationToken token)
    {
        for (int i = 0; i < 30; i++)
        {
            var left = Process.GetProcessesByName("sing-box").Concat(Process.GetProcessesByName(Zephyron.Core.DnsCrypt.ProcessName)).ToList();
            bool any = left.Count > 0;

            foreach (var each in left)
                each.Dispose();

            if (!any)
                break;

            await Task.Delay(300, token);
        }

        await Task.Delay(TimeSpan.FromSeconds(1.5), token);
    }

    /// <summary>Чужой winws2 (своему после остановки даём пару секунд уйти).</summary>
    private static async Task<bool> StrangerWinwsAsync(CancellationToken token)
    {
        for (int i = 0; i < 10; i++)
        {
            var found = Process.GetProcessesByName("winws2");
            bool any = found.Length > 0;

            foreach (var each in found)
                each.Dispose();

            if (!any)
                return false;

            await Task.Delay(300, token);
        }

        return true;
    }

    private static async Task<(bool, long)?> PingAsync(CancellationToken token)
    {
        try
        {
            var answers = await Task.WhenAll(new[] { "1.1.1.1", "8.8.8.8" }.Select(async ip =>
            {
                using var ping = new NetPing();
                return await ping.SendPingAsync(IPAddress.Parse(ip), TimeSpan.FromSeconds(2), cancellationToken: token);
            }));

            var ok = answers.Where(a => a.Status == IPStatus.Success).ToList();
            return ok.Count == 0 ? (false, 0) : (true, ok.Min(a => a.RoundtripTime));
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Движки, погашенные окном, — обратно, с тем пресетом, что был.</summary>
    private async Task RestoreEnginesAsync()
    {
        if (!_stoppedEngines)
            return;

        Status.Text += " Возвращаю движки…";

        try
        {
            var outcome = await EngineControl.StartAsync("подбор пресета", CancellationToken.None);

            if (outcome.Ok)
            {
                _stoppedEngines = false;
                Status.Text = Status.Text.Replace(" Возвращаю движки…", " Движки снова работают.");
            }
            else
            {
                Status.Text = "Движки не запустились: " + outcome.Message;
            }
        }
        catch (Exception ex)
        {
            Status.Text = "Движки не запустились: " + ex.GetBaseException().Message;
        }
    }

    private void SetPhase(Phase phase)
    {
        _phase = phase;
        bool running = phase == Phase.Running;

        RunButton.IsEnabled = true;
        RunButton.Content = running ? "Остановить" : phase == Phase.Done ? "Проверить снова" : "Начать проверку";
        RunButton.Style = (Style)FindResource(running || phase == Phase.Done ? "Ghost" : "Primary");
        SetOurs.IsEnabled = SetAll.IsEnabled = CutCheck.IsEnabled = YouTubeOnlyCheck.IsEnabled = !running;
        MineCheck.IsEnabled = !running && YouTubeOnlyCheck.IsChecked != true;

        if (running)
        {
            ApplyButton.Visibility = Visibility.Collapsed;
            Verdict.Text = string.Empty;
        }
    }

    // ---------------------------------------------------------------- показ

    /// <summary>Итоги для показа и счёта: проваленное всеми пресетами — вне счёта (<see cref="PresetSurvey.Common"/>).</summary>
    private Dictionary<string, PickResult> Scored() =>
        PresetSurvey.Common(_results.Values.ToList()).ToDictionary(r => r.Preset, StringComparer.OrdinalIgnoreCase);

    private Brush Res(string key) => (Brush)FindResource(key);

    private void ShowCards()
    {
        var list = _phase == Phase.Idle && _results.Count == 0 ? Chosen() : _presets;
        var scored = Scored();
        var ranked = PresetSurvey.Rank(scored.Values).Select(r => r.Preset).ToList();

        // Проверенные — по месту, ждущие — за ними в своём порядке.
        var ordered = ranked
            .Concat(list.Select(p => p.Name).Where(n => !_results.ContainsKey(n)))
            .ToList();

        Cards.ItemsSource = ordered.Select(n => Card(n, scored)).ToList();
    }

    private PickCard Card(string name, Dictionary<string, PickResult> scored)
    {
        bool current = string.Equals(name, _current, StringComparison.OrdinalIgnoreCase);

        if (scored.TryGetValue(name, out var result))
        {
            bool best = string.Equals(name, _best, StringComparison.OrdinalIgnoreCase);
            var checks = result.Rows.SelectMany(r => r.Checks).Where(c => c.Mark != PickMark.Skip).ToList();
            double all = Math.Max(1, checks.Count);
            double share = result.Share;

            // Ноль процентов при пустом списке проверок — это «нечего измерять», а не
            // «не открылось ничто»: так и пишем, иначе карточка врёт (см. PickResult.Measured).
            bool measured = result.Error is null && result.Measured;
            var scoreBrush = result.Error is not null ? "Danger"
                : !measured ? "Muted"
                : share < 0.75 ? "Danger" : share < 0.95 ? "Warn" : "Success";

            return new PickCard
            {
                Name = name,
                Best = best,
                Current = current,
                Score = result.Error is not null ? "ошибка" : measured ? $"{share * 100:0} %" : "—",
                ScoreBrush = Res(scoreBrush),
                Summary = PresetSurvey.Summary(result),
                ScoreTip = measured
                    ? $"Открылось {result.Passed} проверок из {result.Counted}. TLS 1.3 и обрыв весят больше HTTP и TLS 1.2: ими ходят браузеры."
                    : null,
                Edge = best ? Res("Success") : string.Equals(name, _shown, StringComparison.OrdinalIgnoreCase) ? Res("Accent") : null,
                OkWidth = new(checks.Count(c => c.Mark == PickMark.Ok) / all, GridUnitType.Star),
                SlowWidth = new(checks.Count(c => c.Mark == PickMark.Slow) / all, GridUnitType.Star),
                FailWidth = new(checks.Count(c => c.Mark == PickMark.Fail) / all, GridUnitType.Star),
                RestWidth = new(checks.Count == 0 ? 1 : 0, GridUnitType.Star),
            };
        }

        bool running = _running.Contains(name);

        return new PickCard
        {
            Name = name,
            Current = current,
            Score = running ? "проверяю…" : "—",
            ScoreBrush = running ? Res("Accent") : Res("Muted"),
            Summary = running ? "идёт проверка" : "в очереди",
            Edge = running ? Res("Accent") : null,
            Fade = running || _phase == Phase.Idle ? 1 : 0.5,
        };
    }

    private void OnCard(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string name } || !_results.ContainsKey(name))
            return;

        _shown = name;
        ShowCards();
        ShowDetail();
    }

    private PickDot Dot(PickCheck check) => check.Mark switch
    {
        PickMark.Ok => new("●", Res("Success"), $"открылось за {check.Took.TotalSeconds:0.00} с"),
        PickMark.Slow => new("●", Res("Warn"), $"медленно: {check.Took.TotalSeconds:0.0} с"),
        PickMark.Fail => new("●", Res("Danger"), check.Note ?? "не открылось"),
        _ => new(check.Note == PresetSurvey.Nowhere ? "×" : "—", Res("Muted"), check.Note),
    };

    private void ShowDetail()
    {
        if (_shown is null || !Scored().TryGetValue(_shown, out var result))
        {
            DetailTitle.Text = "Подробности";
            DetailHint.Visibility = Visibility.Visible;
            Detail.ItemsSource = null;
            DetailHead.Visibility = Visibility.Collapsed;
            return;
        }

        DetailTitle.Text = $"{result.Preset} — подробно";
        DetailHint.Text = "Наведите на точку — там причина. Другой пресет — нажмите на него слева.";
        DetailHead.Visibility = Visibility.Visible;

        var rows = new List<PickDetailRow>();

        if (result.Error is { } error)
        {
            rows.Add(new PickDetailRow { Name = "пресет не запустился", Wide = error, WideBrush = Res("Danger") });
        }

        foreach (var group in result.Rows.GroupBy(r => r.Target.Group))
        {
            rows.Add(new PickDetailRow { Group = group.Key.ToUpperInvariant() });

            foreach (var row in group)
            {
                var took = row.Checks.Where(c => c.Mark is PickMark.Ok or PickMark.Slow).Select(c => c.Took).DefaultIfEmpty().Max();

                rows.Add(new PickDetailRow
                {
                    Name = row.Target.Shown,
                    Http = Dot(row.Http),
                    Tls12 = Dot(row.Tls12),
                    Tls13 = Dot(row.Tls13),
                    Cut = Dot(row.Cut),
                    Time = took == TimeSpan.Zero ? string.Empty : $"{took.TotalSeconds:0.00} с",
                });
            }
        }

        rows.Add(new PickDetailRow { Group = "DNS И ПИНГ" });
        rows.Add(DnsRow());

        if (_ping is { } ping)
        {
            rows.Add(new PickDetailRow
            {
                Name = "пинг 1.1.1.1 · 8.8.8.8",
                Wide = ping.Ok ? "отвечают" : "не отвечают — сеть или ICMP закрыт",
                WideBrush = ping.Ok ? Res("Text") : Res("Warn"),
                Time = ping.Ok ? $"{ping.Ms} мс" : string.Empty,
            });
        }

        Detail.ItemsSource = rows;
    }

    private PickDetailRow DnsRow()
    {
        var missing = _dns.Where(d => d.Address is null).Select(d => d.Host).ToList();
        var stubs = _dns.Where(d => d.Stub).Select(d => d.Host).ToList();
        int pinned = _dns.Count(d => d.Pinned && !d.Stub);

        string text = stubs.Count > 0 ? $"подмена (заглушка): {string.Join(", ", stubs.Take(3))}"
            : missing.Count > 0 ? $"не нашлись: {string.Join(", ", missing.Take(3))}{(missing.Count > 3 ? $" и ещё {missing.Count - 3}" : "")}"
            : "нашлись все, подмен нет";

        if (pinned > 0)
            text += $" · {pinned} из hosts";

        if (_dnsNote is { } note)
            text = note + "; " + text;

        return new PickDetailRow
        {
            Name = $"{DnsName.Text} — {_dns.Count} имён",
            Wide = text,
            WideBrush = stubs.Count > 0 || missing.Count > 0 || _dnsNote is not null ? Res("Warn") : Res("Text"),
            Time = $"{_dnsTook.TotalMilliseconds:0} мс",
        };
    }

    private void ShowVerdict()
    {
        ApplyButton.Visibility = Visibility.Collapsed;

        var scored = Scored();

        if (_best is null || !scored.TryGetValue(_best, out var best))
        {
            // «Ни один пресет не запустился» — только про сбой запуска. Когда запускались
            // все, а измерять было нечего (адресов нет), так писать нельзя.
            Verdict.Text = _blockNote
                ?? (_results.Count == 0 ? string.Empty
                    : scored.Values.Any(r => r.Error is not null)
                        ? "Ни один пресет не запустился — подробности у пресетов слева."
                        : "Измерять было нечего: адреса не нашлись — проверьте DNS на вкладке «DNS» и повторите.");
            return;
        }

        string score = $"{best.Share * 100:0} %, {best.Passed} проверок из {best.Counted}";

        if (string.Equals(_best, _current, StringComparison.OrdinalIgnoreCase))
        {
            Verdict.Text = $"Ваш пресет «{_best}» — лучший для этой сети ({score}). Менять ничего не нужно.";
            return;
        }

        string now = _current is not null && scored.TryGetValue(_current, out var mine)
            ? $" Сейчас у вас «{_current}»: {mine.Share * 100:0} % — {PresetSurvey.Summary(mine)}."
            : _current is not null ? $" Сейчас у вас «{_current}»." : string.Empty;

        Verdict.Text = $"Лучший — «{_best}»: {score}{(best.Cuts == 0 ? ", без обрывов" : string.Empty)}.{now}";
        ApplyButton.Content = $"Поставить «{_best}»";
        ApplyButton.Visibility = Visibility.Visible;
        ApplyButton.IsEnabled = true;
    }

    // ---------------------------------------------------------------- выбор

    private async void OnApply(object sender, RoutedEventArgs e)
    {
        if (_best is null || _phase == Phase.Running)
            return;

        ApplyButton.IsEnabled = false;
        RunButton.IsEnabled = false;

        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath) with { PresetName = _best };
            settings.Save(AppSettings.DefaultPath);
            Applied = _best;
            _current = _best;

            if (EnginesAlive())
            {
                Status.Text = $"Ставлю «{_best}» — перезапускаю движки…";
                var outcome = await EngineControl.RestartAsync("подбор пресета", CancellationToken.None);
                Status.Text = outcome.Ok ? $"Поставлен «{_best}», движки работают с ним." : "Пресет выбран, но движки не перезапустились: " + outcome.Message;
            }
            else
            {
                Status.Text = $"Поставлен «{_best}». Применится, когда вы включите обход.";
            }

            ShowCards();
            ShowVerdict();
            ApplyButton.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            Status.Text = "Пресет не поставился: " + ex.GetBaseException().Message;
            ApplyButton.IsEnabled = true;
        }
        finally
        {
            RunButton.IsEnabled = true;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Посреди перебора движки лежат: сначала остановка и их возврат, потом закрытие.
        if (_phase == Phase.Running)
        {
            e.Cancel = true;
            _closeAfter = true;
            _stop?.Cancel();
            Status.Text = "Останавливаю проверку и возвращаю движки…";
            return;
        }

        base.OnClosing(e);
    }
}
