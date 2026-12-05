using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Zephyron.Core.Updates;

namespace Zephyron.Gui.Views;

/// <summary>Что решил человек в окне обновления.</summary>
public enum UpdateChoice
{
    /// <summary>«Позже» или крестик: напомнить при следующем запуске.</summary>
    Later,

    /// <summary>«Пропустить эту версию»: о ней больше не напоминать.</summary>
    Skip,

    /// <summary>«Обновить сейчас».</summary>
    Install,
}

/// <summary>
/// «Обновление Zephyron» (прототип #w-update): чейнджлог выбранной версии и лента версий.
/// </summary>
/// <remarks>
/// Само ничего не ставит: возвращает выбор, а установку ведёт <see cref="UpdatePanel"/>.
/// Список выпусков спрашивается у GitHub уже при открытом окне; пока он не пришёл —
/// показана одна найденная версия. Открывается и при последней версии (кнопкой
/// «Проверить»): тогда «Обновить» погашена, пропускать нечего, «Позже» — «Закрыть».
/// </remarks>
public partial class UpdateWindow : Window
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

    private readonly ReleaseInfo _latest;
    private readonly CancellationTokenSource _work = new();
    private readonly bool _newer;
    private IReadOnlyList<ReleaseInfo> _releases = [];

    public UpdateChoice Choice { get; private set; } = UpdateChoice.Later;

    public UpdateWindow(ReleaseInfo latest)
    {
        InitializeComponent();

        _latest = latest;
        _newer = UpdateCheck.IsNewer(latest.Version, UpdateCheck.Current);
        MaxHeight = Math.Min(MaxHeight, SystemParameters.WorkArea.Height - 40);
        Height = Math.Min(Height, MaxHeight);

        if (!_newer)
        {
            InstallButton.IsEnabled = false;
            InstallButton.ToolTip = "Ставить нечего: версии новее на GitHub нет.";
            SkipButton.Visibility = Visibility.Collapsed;
            LaterButton.Content = "Закрыть";
        }

        ShowReleases([latest]);

        Loaded += async (_, _) =>
        {
            var all = await UpdateCheck.ReleasesAsync(_work.Token, Zephyron.Core.AppSettings.Load(Zephyron.Core.AppSettings.DefaultPath).PreReleases);

            if (all.Count == 0 || !IsLoaded)
                return;

            // В ленте — найденная и прошлые; новее найденной нет: окно о ней.
            ShowReleases(all.Where(r => !UpdateCheck.IsNewer(r.Version, latest.Version)).ToList());
        };

        Closed += (_, _) => _work.Cancel();
    }

    /// <summary>Установка доступна — окно предлагает версию новее установленной.</summary>
    internal bool OffersInstall => InstallButton.IsEnabled;

    /// <summary>Выбранная в ленте версия — для проверок.</summary>
    internal string? Selected { get; private set; }

    /// <summary>Что ставить: найденная новая или выбранная прошлая (откат).</summary>
    internal ReleaseInfo? Chosen { get; private set; }

    private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Лента версий справа, новые сверху; выбрана найденная.</summary>
    private void ShowReleases(IReadOnlyList<ReleaseInfo> releases)
    {
        _releases = releases.OrderByDescending(r => r.Version, UpdateCheck.Order).ToList();
        Timeline.Children.Clear();

        var option = (Style)FindResource("Option");
        var start = _releases.FirstOrDefault(r => Is(r.Version, _latest.Version)) ?? _releases.FirstOrDefault();

        foreach (var release in _releases)
        {
            bool installed = Is(release.Version, UpdateCheck.Current);
            bool found = _newer && Is(release.Version, _latest.Version);

            var note = new List<string>();

            if (release.Published is { } when)
                note.Add(when.ToLocalTime().ToString("d MMMM", Russian));

            if (found)
                note.Add("новая");
            else if (installed)
                note.Add("стоит сейчас");

            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = release.Version, FontSize = 14, FontWeight = FontWeights.SemiBold });
            text.Children.Add(Caption(string.Join(" · ", note), 12));

            var item = new RadioButton
            {
                Style = option,
                GroupName = "ver",
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 8),
                Content = text,
                Tag = release,
                IsChecked = ReferenceEquals(release, start),
            };

            item.Checked += (_, _) => ShowNotes(release);
            Timeline.Children.Add(item);
        }

        if (start is not null)
            ShowNotes(start);
    }

    private static TextBlock Caption(string text, double size)
    {
        var block = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        return block;
    }

    /// <summary>Заголовок, подзаголовок и чейнджлог выбранной версии.</summary>
    private void ShowNotes(ReleaseInfo release)
    {
        Selected = release.Version;
        Chosen = release;

        // Откат (аудит 05.12): выбрана версия не новее стоящей и не она сама — её можно вернуть.
        bool older = UpdateCheck.IsNewer(UpdateCheck.Current, release.Version);
        bool newest = _newer && Is(release.Version, _latest.Version);

        InstallButton.IsEnabled = newest || older;
        InstallButton.Content = older ? $"Вернуть {release.Version}" : "Обновить сейчас";
        InstallButton.ToolTip = older ? "Поставить эту версию вместо нынешней. Настройки и подписки остаются."
            : newest ? null : "Эта версия уже стоит.";

        bool found = Is(release.Version, _latest.Version);

        Heading.Text = found
            ? _newer ? $"Вышла версия {release.Version}" : "У вас последняя версия"
            : Is(release.Version, UpdateCheck.Current) ? $"Версия {release.Version} — стоит сейчас"
            : $"Версия {release.Version}";

        if (found && _newer)
        {
            var size = release.ArchiveSize > 0 ? $" · скачать {release.ArchiveSize / 1024.0 / 1024.0:0} МБ" : string.Empty;
            Subtitle.Text = $"У вас {UpdateCheck.Current}{size} · займёт около минуты";
        }
        else
        {
            Subtitle.Text = release.Published is { } when ? "Вышла " + when.ToLocalTime().ToString("d MMMM", Russian) : string.Empty;
        }

        Notes.Children.Clear();
        Fill(Notes, ReleaseNotesText.Sections(release.Notes));
        NotesScroll.ScrollToTop();
    }

    // ---- Отрисовка чейнджлога (её же берёт окно «Zephyron обновлён») ----

    /// <summary>
    /// «НОВОЕ» / «ИСПРАВЛЕНО» акцентом, пункты с жирной фразой — карточками-вариантами.
    /// Раздел программы (Десинк, Маршруты…) подписан бледной строкой.
    /// </summary>
    internal static void Fill(Panel host, IReadOnlyList<NotesSection> sections)
    {
        if (sections.Count == 0)
        {
            host.Children.Add(Caption("К этой версии нет описания.", 14));
            return;
        }

        foreach (var section in sections)
        {
            if (section.Category is { } category)
                host.Children.Add(Caption(category.Name, 12));

            foreach (var block in section.Blocks)
                host.Children.Add(Render(block));
        }
    }

    /// <summary>Строка из кусков: полужирное, код моноширинным на подложке.</summary>
    private static TextBlock Inline(IEnumerable<NotesSpan> spans)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 20 };

        foreach (var span in spans)
        {
            var run = new Run(span.Text) { FontWeight = span.Bold ? FontWeights.Bold : FontWeights.Normal };

            if (span.Code)
            {
                run.SetResourceReference(TextElement.FontFamilyProperty, "MonoFont");
                run.SetResourceReference(TextElement.BackgroundProperty, "Chip");
                run.FontSize = 12;
            }

            text.Inlines.Add(run);
        }

        return text;
    }

    private static Border Card(UIElement content)
    {
        var card = new Border
        {
            Child = content,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(0, 0, 0, 8),
            BorderThickness = new Thickness(1),
        };
        card.SetResourceReference(Border.BackgroundProperty, "Wash");
        card.SetResourceReference(Border.BorderBrushProperty, "Divider");
        return card;
    }

    private static FrameworkElement Render(NotesBlock block)
    {
        switch (block.Kind)
        {
            case NotesBlockKind.Heading:
                var heading = new TextBlock { Text = block.Plain.TrimEnd(':').ToUpperInvariant(), FontSize = 12, Margin = new Thickness(0, 14, 0, 8) };
                heading.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
                return heading;

            case NotesBlockKind.Code:
                var code = new TextBlock { Text = block.Plain, TextWrapping = TextWrapping.Wrap, FontSize = 12, LineHeight = 19 };
                code.SetResourceReference(TextBlock.FontFamilyProperty, "MonoFont");
                return Card(code);

            case NotesBlockKind.Bullet:
                var row = new Grid { Margin = new Thickness(2, 0, 0, 6) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition());

                var dot = new TextBlock { Text = "•", Margin = new Thickness(0, 0, 9, 0), FontWeight = FontWeights.Bold };
                dot.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
                row.Children.Add(dot);

                var item = Inline(block.Spans);
                Grid.SetColumn(item, 1);
                row.Children.Add(item);
                return row;

            default:
                // «**Что изменилось.** Пояснение» — карточка: фраза строкой над пояснением.
                if (block.Lead is { } lead)
                {
                    var pair = new StackPanel();
                    pair.Children.Add(new TextBlock { Text = lead, TextWrapping = TextWrapping.Wrap, FontSize = 14, FontWeight = FontWeights.SemiBold });

                    var body = block.Body.Where(s => s.Text.Trim().Length > 0).ToList();

                    if (body.Count > 0)
                    {
                        var rest = Inline(body.Select((s, i) => i == 0 ? s with { Text = s.Text.TrimStart() } : s));
                        rest.Margin = new Thickness(0, 3, 0, 0);
                        rest.FontSize = 13;
                        rest.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                        pair.Children.Add(rest);
                    }

                    return Card(pair);
                }

                var paragraph = Inline(block.Spans);
                paragraph.Margin = new Thickness(0, 2, 0, 10);
                return paragraph;
        }
    }

    private void OnSkip(object sender, RoutedEventArgs e) => Finish(UpdateChoice.Skip);

    private void OnLater(object sender, RoutedEventArgs e) => Finish(UpdateChoice.Later);

    private void OnInstall(object sender, RoutedEventArgs e) => Finish(UpdateChoice.Install);

    private void Finish(UpdateChoice choice)
    {
        Choice = choice;
        Close();
    }
}
