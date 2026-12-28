using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Zephyron.Core;
using Zephyron.Core.Connections;
using Zephyron.Core.Rules;
using Zephyron.Supervisor;
using Zephyron.Zapret;

namespace Zephyron.Gui.Views;

/// <summary>Одна строка отчёта диагностики.</summary>
/// <remarks>
/// Цвет — именем ресурса, а кисть берётся при отрисовке: проверки идут
/// в фоне, а ресурс окна из фона не прочитать.
/// </remarks>
public sealed partial record DoctorLine(string Text, string Kind, DoctorLevel Level, string Section,
    string? ActionLabel = null, Action? Act = null)
{
    /// <summary>Имя строки для экранного диктора и UI Automation (иначе — служебная запись типа).</summary>
    public override string ToString() => Text;

    public Brush Color => (Brush)Application.Current.FindResource(Kind);

    /// <summary>Строка как её видит человек: в простом режиме — без путей, PID, имён движков и файлов.</summary>
    public bool IsPlain => !Internals().IsMatch(Text);

    public string Shown => App.Advanced || IsPlain ? Text
        : Level == DoctorLevel.Bad ? "недоступно — подробнее в продвинутом режиме" : "есть замечание — подробнее в продвинутом режиме";

    [GeneratedRegex(@"[A-Za-z]:\\|\\|/[\w.-]+/|\.(exe|dll|sys|yaml|json|txt|lst|conf|log)\b|\bPID\b|\b\d{4,}\b|winws2?|sing-box|tg-ws|mihomo|windivert|mtproto|zapret|dnscrypt|\bwarp\b",
        RegexOptions.IgnoreCase)]
    internal static partial Regex Internals();
}

/// <summary>Раздел проверок: точка худшего уровня, первая жалоба и замечания ниже.</summary>
public sealed record DoctorTile(string Title, DoctorLevel Level, IReadOnlyList<DoctorLine> Lines)
{
    /// <summary>Имя строки для экранного диктора и UI Automation (иначе — служебная запись типа).</summary>
    public override string ToString() => Title;

    public Brush Color => (Brush)Application.Current.FindResource(DoctorView.KindOf(Level));

    /// <summary>
    /// Справа в строке раздела: у благополучного — его первая строка как её пишет <see cref="Doctor"/>,
    /// у проблемного — только вердикт: сами строки с подробностями идут ниже, и в продвинутом режиме
    /// усечённая копия первой из них справа повторяла бы её же.
    /// </summary>
    public string Detail => Level == DoctorLevel.Ok
        ? (App.Advanced ? Lines.FirstOrDefault(l => l.Level == Level)?.Text ?? string.Empty : "в порядке")
        : App.Advanced ? (Level == DoctorLevel.Bad ? "неисправно" : "есть замечания")
        : (Lines.FirstOrDefault(l => l.Level == Level && l.IsPlain) ?? Lines.First(l => l.Level == Level)).Shown;

    /// <summary>Замечания и поломки — ниже строки раздела, с кнопкой, если её можно нажать отсюда.</summary>
    public IReadOnlyList<DoctorLine> Problems => Lines.Where(l => l.Level != DoctorLevel.Ok && (App.Advanced || l.ActionLabel is not null)).ToList();
}

/// <summary>Служба под присмотром — для «Как работают компоненты».</summary>
public sealed record ComponentRow(string Name, string State, string Kind)
{
    /// <summary>Имя строки для экранного диктора и UI Automation (иначе — служебная запись типа).</summary>
    public override string ToString() => $"{Name}: {State}";

    public Brush Color => (Brush)Application.Current.FindResource(Kind);
}

/// <summary>
/// Диагностика: вкладки «Проверки» и «Журнал».
/// </summary>
/// <remarks>
/// <para>
/// Сами проверки — в <see cref="Doctor"/>: те же уходят в отчёт для разбора
/// и в <c>zy doctor</c>. Здесь только сводка, список, цвета и кнопка у строки.
/// </para>
/// <para>
/// Здесь же вопрос «куда пойдёт этот сайт» (для опытных): он задаётся ровно тогда, когда
/// сервис уходит не туда, то есть в ту же минуту, когда открывают этот раздел.
/// </para>
/// </remarks>
public partial class DoctorView : UserControl
{
    /// <summary>Открытие диагностики сразу включает проверку критических узлов ChatGPT.</summary>
    internal const bool StartsChatProbeOnLoad = true;

    public DoctorView()
    {
        InitializeComponent();

        Loaded += (_, _) =>
        {
            // Диагностика должна показывать состояние критических узлов ChatGPT
            // сама, а не только после проверки адреса на соседней странице.
            Run(includeChat: StartsChatProbeOnLoad);
        };
    }

    internal static string KindOf(DoctorLevel level) => level switch
    {
        DoctorLevel.Bad => "Danger",
        DoctorLevel.Warn => "Warn",
        _ => "Ok",
    };

    /// <summary>Открывает вкладку «Журнал»: туда ведут «Весь журнал» и кнопка журнала в окне.</summary>
    public void ShowJournal()
    {
        TabLog.IsChecked = true;
        OnTab(TabLog, new RoutedEventArgs());
    }

    private void OnTab(object sender, RoutedEventArgs e)
    {
        bool log = TabLog.IsChecked == true;

        ChecksPanel.Visibility = log ? Visibility.Collapsed : Visibility.Visible;
        Journal.Visibility = log ? Visibility.Visible : Visibility.Collapsed;

        if (log)
            Journal.Refresh();
    }

    /// <remarks>
    /// Проверки — в фоне (все вместе 0,4 с): раздел открывается сразу, итог приходит следом.
    /// Раздел ждёт итог по слабой ссылке: ушли из него раньше — проверки не держат его в памяти.
    /// </remarks>
    private void Run(bool includeChat = false)
    {
        SumTitle.Text = "Проверяю…";
        SumGlyph.Text = "…";
        SumNote.Text = includeChat ? "Проверяю настройки и связь с ChatGPT…" : "";
        SumBadge.SetResourceReference(Border.BackgroundProperty, "WarnSoft");
        SumGlyph.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

        var dispatcher = Dispatcher;
        var weak = new WeakReference<DoctorView>(this);

        Task.Run(async () =>
        {
            var results = Doctor.Run(AppSettings.Load(AppSettings.DefaultPath));
            if (!includeChat) return results;
            var chat = await ChatGptCheck.RunAsync(CancellationToken.None).ConfigureAwait(false);
            return (IReadOnlyList<DoctorSection>)[.. results, chat.Section()];
        })
            .ContinueWith(work => dispatcher.InvokeAsync(() =>
            {
                if (weak.TryGetTarget(out var view))
                    view.Finish(work);
            }));
    }

    private void Finish(Task<IReadOnlyList<DoctorSection>> work)
    {
        try
        {
            Show(work.Result);
        }
        catch (Exception ex)
        {
            SumTitle.Text = "Проверка оборвалась";
            SumNote.Text = ex.GetBaseException().Message;
        }
        finally
        {
        }
    }

    /// <summary>Раскладывает итог проверок: сводка, список, компоненты.</summary>
    internal void Show(IReadOnlyList<DoctorSection> sections)
    {
        var tiles = sections
            .Select(s =>
            {
                var lines = s.Lines.Select(c => Line(c, s.Title)).ToList();

                return new DoctorTile(s.Title, lines.Count == 0 ? DoctorLevel.Ok : lines.Max(l => l.Level), lines);
            })
            .ToList();

        var all = tiles.SelectMany(t => t.Lines).ToList();
        int bad = all.Count(l => l.Level == DoctorLevel.Bad);
        int warn = all.Count(l => l.Level == DoctorLevel.Warn);

        bool fine = bad == 0 && warn == 0;

        SumTitle.Text = fine ? "Проверки пройдены" : bad > 0 ? "Есть неисправности" : "Есть замечания";
        SumGlyph.Text = fine ? "✓" : "!";
        SumNote.Text = fine
            ? $"Проверок: {all.Count}. " + (sections.Any(s => s.Title == "ChatGPT")
                ? "Сетевые пробы без авторизации." : "Проверена конфигурация. Доступность сайтов проверяется отдельно.")
            : $"Проверок: {all.Count}, ошибок: {bad}, предупреждений: {warn}";

        SumBadge.SetResourceReference(Border.BackgroundProperty, bad > 0 ? "DangerSoft" : fine ? "OkSoft" : "WarnSoft");
        SumGlyph.SetResourceReference(TextBlock.ForegroundProperty, bad > 0 ? "Danger" : fine ? "Ok" : "Warn");

        Tiles.ItemsSource = tiles;
        ShowServices();
    }

    private void ShowServices()
    {
        var state = SupervisorState.Load(SupervisorState.DefaultPath);

        var rows = state is not null && state.IsSupervisorAlive()
            ? state.Services.Select(s => new ComponentRow(s.Name, s.Health switch
            {
                ServiceHealth.Healthy => "работает",
                ServiceHealth.Degraded => "работает с перебоями",
                ServiceHealth.Dead => "не работает",
                ServiceHealth.Faulted => "сдался после перезапусков",
                _ => "остановлен",
            }, s.Health switch
            {
                ServiceHealth.Healthy => "Ok",
                ServiceHealth.Degraded => "Warn",
                ServiceHealth.Dead or ServiceHealth.Faulted => "Danger",
                _ => "Muted",
            })).ToList()
            : [];

        Services.ItemsSource = rows;
        ServicesEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private DoctorLine Line(DoctorCheck check, string section) => new(
        check.Text,
        KindOf(check.Level),
        check.Level,
        section,
        check.ActionLabel,
        check.Open switch
        {
            "fix:browsers" => FixBrowsers,
            { } console => () => OpenConsole(console),
            null => null,
        });

    private void Say(string text) => (Window.GetWindow(this) as MainWindow)?.Notify(text);

    /// <summary>Закрывает браузеры, правит их и открывает заново; потом проверяет ещё раз.</summary>
    private async void FixBrowsers()
    {
        // Повторный щелчок, пока идёт диалог или правка, не должен закрывать браузеры дважды.
        if (_fixing)
            return;

        _fixing = true;

        try
        {
            var open = Zephyron.Core.Diagnostics.BrowserSetup.OpenToFix();

            if (open.Count > 0 && !ConfirmDialog.Ask(
                    Window.GetWindow(this),
                    "Исправить браузеры?",
                    $"Закрою {string.Join(", ", open)}, поправлю настройки и открою снова с теми же вкладками. "
                    + "Если на какой-то странице не сохранено (письмо, форма) — сохраните сначала.",
                    "Исправить", "Отмена"))
            {
                return;
            }

            Say("Исправляю браузеры…");

            var (done, stuck) = await Task.Run(Zephyron.Core.Diagnostics.BrowserSetup.Fix);

            Say((done.Count > 0 ? $"Исправлено: {string.Join(", ", done)}. " : string.Empty)
                + (stuck.Count > 0 ? $"Не закрылся: {string.Join(", ", stuck)} — закройте его сами и нажмите ещё раз." : string.Empty));
        }
        catch (Exception ex)
        {
            Say("Настройки браузеров не поправились: " + ex.GetBaseException().Message);
        }
        finally
        {
            _fixing = false;
        }

        Run();
    }

    private bool _fixing;

    private void OnLineAction(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is DoctorLine { Act: { } act })
            act();
    }

    /// <summary>
    /// Открывает окно сертификатов Windows или раздел программы.
    /// </summary>
    /// <remarks>
    /// Удаляет человек сам: хранилище доверия — системная настройка
    /// безопасности, и у удаления есть цена (сайты банков). Программа
    /// показывает, где лежит, и не решает за него.
    /// </remarks>
    private static void OpenConsole(string console)
    {
        // «page:<имя>» — раздел программы, а не внешняя программа.
        if (console.StartsWith("page:", StringComparison.Ordinal))
        {
            (Application.Current?.MainWindow as MainWindow)?.GoTo(console["page:".Length..]);
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(console) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception)
        {
            // Не открылось — строка проверки уже говорит, где искать вручную.
        }
    }

    private void OnHostKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            Ask();
    }

    private void OnAsk(object sender, RoutedEventArgs e) => Ask();

    /// <summary>
    /// Собирает отчёт для разбора и показывает его в проводнике.
    /// </summary>
    /// <remarks>
    /// Сборка и вычистка — в библиотеке (<see cref="SupportReport"/>), ссылки
    /// подписок она находит сама. Окно только открывает папку с готовым файлом,
    /// чтобы его сразу можно было перетащить в чат.
    /// </remarks>
    private async void OnReport(object sender, RoutedEventArgs e)
    {
        ReportButton.IsEnabled = false;
        Say("Создаю отчёт…");

        try
        {
            var result = await Task.Run(() => SupportReport.Create(MainWindow.Version(), machine: true));

            Say($"Отчёт готов: {Path.GetFileName(result.Path)} — в папке reports");

            try
            {
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{result.Path}\"")?.Dispose();
            }
            catch (Exception)
            {
                // Проводник не открылся — имя названо выше, файл на месте.
            }
        }
        catch (Exception ex)
        {
            Say("Отчёт создать не удалось: " + ex.Message);
        }
        finally
        {
            ReportButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// Прогоняет имя через настоящий движок правил.
    /// </summary>
    /// <remarks>
    /// Через движок, а не поиском правила по совпадению строк: иначе ответ
    /// разошёлся бы с действительным ровно в тех случаях, ради которых
    /// вопрос и задают, — при перекрытии правил.
    /// </remarks>
    private void Ask()
    {
        var host = Host.Text.Trim().Trim('/').ToLowerInvariant();

        if (host.Contains("://"))
            host = host.Split("://")[1];

        host = host.Split('/')[0].TrimStart('*', '.');

        if (host.Length == 0 || !host.Contains('.'))
        {
            Refuse("Нужно имя сайта, например web.whatsapp.com.");
            return;
        }

        try
        {
            var engine = RuleSetLoader.LoadFor(AppSettings.Load(AppSettings.DefaultPath));

            RuleSetExpander.Expand(engine.RuleSet, ZapretPaths.Discover()?.Root);

            var decision = engine.Evaluate(new ConnectionEvent
            {
                Timestamp = DateTimeOffset.Now,
                Protocol = ProtocolKind.Tcp,
                RemotePort = 443,
                Hostname = host,
                Direction = ConnectionDirection.Outbound,
            });

            var mode = decision.Mode switch
            {
                RoutingMode.Direct => "напрямую",
                RoutingMode.Desync => "через десинк",
                _ => "через VPN",
            };

            var rule = decision.Rule;

            var source = rule?.Source switch
            {
                null => "ничего не подошло, режим по умолчанию",
                RuleSource.User => "ваше правило",
                RuleSource.Setting => "выключатель «Прятать VPN от российских приложений»",
                RuleSource.Fallback => "российские зоны напрямую",
                _ => "правило из поставки",
            };

            Answer.Header = host;
            Answer.Visibility = Visibility.Visible;
            AnswerMode.Text = mode;
            AnswerWhy.Text = rule is not null
                ? $"Сработало: {rule.Match.ToString().ToLowerInvariant()} «{rule.Value}» — {source}."
                : $"Правил не нашлось: {source} — {mode}.";
        }
        catch (Exception ex)
        {
            Refuse("Правила не прочитались: " + ex.GetBaseException().Message);
        }
    }

    /// <summary>Вопрос не разобран: вместо ответа — что не так.</summary>
    private void Refuse(string why)
    {
        Answer.Visibility = Visibility.Collapsed;
        AnswerWhy.Text = why;
    }
}
