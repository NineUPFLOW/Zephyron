using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Zephyron.Core;
using Zephyron.Core.Rules;
using Zephyron.Proxy;
using Zephyron.Supervisor;
using Zephyron.Zapret;

namespace Zephyron.Gui.Views;

/// <summary>
/// Файл hosts: что прибито, кем, живо ли оно.
/// </summary>
/// <remarks>
/// <para>
/// Одна таблица на весь файл: свои записи и чужие. Удаляются и наши, и чужие — по одной
/// или отмеченные, всегда с вопросом и с копией файла рядом. «Откуда» показывает, кто ведёт строку.
/// </para>
/// <para>
/// Проверка адресов нужна оттого, что пин стареет молча: адрес сети доставки
/// живёт днями, чужой прокси — пока его содержат. Когда узел умолкает,
/// прибитое имя перестаёт открываться, а в файле стоит уверенная строка,
/// и чинить начинают не с того конца.
/// </para>
/// </remarks>
public partial class HostsView : UserControl
{
    /// <summary>Тело уже этого — правая колонка уходит под таблицу.</summary>
    private const double NarrowBelow = 900;

    /// <summary>Сколько записей на виду, пока не нажали «Показать все».</summary>
    private const int PageSize = 12;

    /// <summary>Источник «Мои» — строки вне блоков программ (<see cref="HostsLine.Source"/> без блока).</summary>
    private const string Mine = "не определено";

    private CancellationTokenSource? _work;

    /// <summary>Весь файл строками; показывается отобранное.</summary>
    private IReadOnlyList<HostsLine> _all = [];

    /// <summary>Показанное сейчас.</summary>
    private IReadOnlyList<HostsLine> _shown = [];

    /// <summary>Ответы проверки по адресу: переживают перечитывание файла после правки.</summary>
    private readonly Dictionary<string, HostsHealth> _health = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Источник: <c>null</c> — все, иначе имя блока (Zephyron или «Мои»).</summary>
    private string? _source;

    private bool _showAll;

    private bool _listTab;

    private HostsDuplicateReport? _repeats;

    private readonly RadioButton _allTab = SourceTab();
    private readonly RadioButton _oursTab = SourceTab();
    private readonly RadioButton _mineTab = SourceTab();

    private static RadioButton SourceTab() => new() { GroupName = "hostsrc" };

    public HostsView()
    {
        InitializeComponent();
        StatusLook.Attach(StatusBox, Status, StatusMark);

        // Фильтр по источнику — в шапке «Записей»; из кода: Slots.Right как свойство-элемент в XAML не собирается.
        var bar = new StackPanel { Orientation = Orientation.Horizontal };

        foreach (var tab in new[] { _allTab, _oursTab, _mineTab })
        {
            tab.SetResourceReference(StyleProperty, "Segment");
            tab.Click += OnSourceTab;
            bar.Children.Add(tab);
        }

        _allTab.IsChecked = true;
        _mineTab.Margin = new Thickness(0);

        var frame = new Border { Child = bar };
        frame.SetResourceReference(StyleProperty, "SegmentBar");
        Slots.SetRight(RowsCard, frame);

        PathText.Text = HostsFile.DefaultPath;

        Loaded += (_, _) => Reload();
        Unloaded += (_, _) => _work?.Cancel();
    }

    private void Reload()
    {
        AutoRepinSwitch.IsChecked = AppSettings.Load(AppSettings.DefaultPath).AutoRepin;

        if (HostsEditor.WhoReplaced() is { } who)
        {
            ReplacedCard.Visibility = Visibility.Visible;
            ReplacedTitle.Text = $"Файл hosts заменён: {who}";
        }
        else
        {
            ReplacedCard.Visibility = Visibility.Collapsed;
        }

        ShowRepeats();

        try
        {
            // Выбор переживает перечитывание: выключили выбранное — оно
            // и осталось выбранным, можно тут же включить обратно.
            var selected = _all.Where(l => l.Selected).Select(Key).ToHashSet();

            _all = HostsTable.Read()
                .Select(row => new HostsLine(row)
                {
                    Health = _health.GetValueOrDefault(row.Address),
                    Selected = selected.Contains((row.Line, row.Name)),
                })
                .ToList();
        }
        catch (Exception ex)
        {
            _all = [];
            Say("Не удалось прочитать файл: " + ex.GetBaseException().Message);
        }

        _allTab.Content = $"Все · {_all.Count}";
        _oursTab.Content = $"Zephyron · {_all.Count(l => l.Row.Ours)}";
        _mineTab.Content = $"Мои · {_all.Count(l => l.Source == Mine)}";
        Filter();
    }

    private static (int, string) Key(HostsLine line) => (line.Row.Line, line.Row.Name);

    private void OnSourceTab(object sender, RoutedEventArgs e)
    {
        _source = sender == _oursTab ? HostsTable.OurSource : sender == _mineTab ? Mine : null;
        Filter();
    }

    private void OnSearch(object sender, TextChangedEventArgs e) => Filter();

    private void OnMore(object sender, RoutedEventArgs e)
    {
        _showAll = !_showAll;
        Filter();
    }

    private void Filter()
    {
        var found = HostsFilter.Apply(_all, Search.Text, HostsShow.All, _source);

        // Поиск показывает всё найденное; без него — первая страница, пока не нажали «Показать все».
        bool paged = !_showAll && !HostsFilter.Searching(Search.Text) && found.Count > PageSize;

        _shown = paged ? found.Take(PageSize).ToList() : found;
        Rows.ItemsSource = _shown;

        MoreText.Text = paged ? $"Ещё {found.Count - PageSize} записей." : string.Empty;
        MoreButton.Visibility = paged || (_showAll && found.Count > PageSize) ? Visibility.Visible : Visibility.Collapsed;
        MoreButton.Content = paged ? "Показать все" : "Свернуть";

        EmptyText.Visibility = _shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = _all.Count == 0 ? "В файле нет записей." : "Ничего не найдено.";

        ShowSelection();
    }

    // --- Выбор ---

    private IReadOnlyList<HostsLine> Selected => _all.Where(l => l.Selected).ToList();

    private void OnRowTick(object sender, RoutedEventArgs e) => ShowSelection();

    private void ShowSelection()
    {
        var selected = Selected;
        int count = selected.Count;
        int hidden = count - _shown.Count(l => l.Selected);

        // Отмеченное и скрытое отбором называем: иначе «Удалить» снесло бы
        // строки, которых человек на экране уже не видит.
        SelectedText.Text = hidden > 0
            ? $"Отмечено: {count}, из них не на виду {hidden}"
            : $"Отмечено: {count}";

        BulkBar.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        EnableButton.IsEnabled = selected.Any(l => !l.Row.Enabled);
        DisableButton.IsEnabled = selected.Any(l => l.Row.Enabled);
    }

    // --- Правки ---

    private void OnDeleteSelected(object sender, RoutedEventArgs e) => Delete(Selected);

    private void OnEnableSelected(object sender, RoutedEventArgs e) => Toggle(Selected, enabled: true);

    private void OnDisableSelected(object sender, RoutedEventArgs e) => Toggle(Selected, enabled: false);

    private void OnToggle(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: HostsLine line })
            return;

        Toggle([line], enabled: !line.Row.Enabled);
    }

    /// <summary>Включает или выключает записи — без вопроса: всё возвращается тем же выключателем.</summary>
    private void Toggle(IReadOnlyList<HostsLine> lines, bool enabled)
    {
        var targets = lines.Where(l => l.Row.Enabled != enabled).Select(Key).ToList();

        if (targets.Count == 0)
            return;

        Edit(
            () =>
            {
                var (_, changed) = HostsEditor.SetEnabled(targets, enabled);
                return enabled ? $"Включено: {changed}." : $"Отключено: {changed}. Записи остались в файле под решёткой.";
            },
            "Не удалось " + (enabled ? "включить" : "отключить"));
    }

    /// <summary>
    /// Удаляет записи из файла — наши и чужие, одной правкой и одной копией.
    /// </summary>
    /// <remarks>
    /// Вопрос один на всё, с числом, примерами и числом чужих: число без имён
    /// не даёт заметить, что выбор зацепил лишнее, а чужую запись может
    /// вернуть её хозяин — или держать на ней чью-то работу.
    /// </remarks>
    private void Delete(IReadOnlyList<HostsLine> lines)
    {
        if (lines.Count == 0)
            return;

        var sample = string.Join("\n", lines.Take(5).Select(l => $"  {l.Name} → {l.Address}"))
            + (lines.Count > 5 ? $"\n  … и ещё {lines.Count - 5}" : string.Empty);

        var foreign = lines.Where(l => !l.Row.Ours).ToList();
        var owners = foreign.Select(l => l.Source).Distinct().ToList();

        var about = foreign.Count == 0
            ? "Все они поставлены Zephyron."
            : $"Чужих среди них {foreign.Count} ({string.Join(", ", owners)}): их ведёт не Zephyron, "
              + "и программа-хозяин может вернуть их при своей следующей правке.";

        var answer = ConfirmDialog.Show(
            (lines.Count == 1
                ? $"Удалить запись «{lines[0].Name} → {lines[0].Address}» из файла hosts?"
                : $"Удалить из файла hosts записей: {lines.Count}?\n\n{sample}")
            + $"\n\n{about}\n\nОтменить нажатием будет нельзя. Копия файла ляжет рядом — из неё можно вернуть всё целиком.",
            "Zephyron",
            MessageBoxButton.YesNo,
            foreign.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Question,
            MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes)
            return;

        var targets = lines.Select(Key).ToList();

        Edit(
            () =>
            {
                var (backup, removed) = HostsEditor.RemoveNames(targets);

                // Удалённое не должно остаться выбранным под чужим номером строки.
                foreach (var line in lines)
                    line.Selected = false;

                return removed == lines.Count
                    ? $"Удалено: {removed}. Копия прежнего файла: {backup}"
                    : $"Удалено: {removed} из {lines.Count} — остальных в тех строках уже не было, файл менялся. Копия: {backup}";
            },
            "Не удалось удалить");
    }

    /// <summary>
    /// Правка файла, сброс кэша DNS и перечитывание.
    /// </summary>
    /// <remarks>
    /// Сброс — в фоне: <c>ipconfig /flushdns</c> ждётся до 10 с, и в потоке
    /// окна он однажды и дал секундную запись сторожа подвисаний (см. «Маршруты»).
    /// </remarks>
    private async void Edit(Func<string> edit, string failure)
    {
        string said;

        try
        {
            said = edit();
        }
        catch (Exception ex)
        {
            Say(failure + ": " + ex.GetBaseException().Message);
            return;
        }

        Reload();
        Say(said);

        await Task.Run(HostsEditor.FlushDns);
    }

    private void OnRowMenu(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: HostsLine line } button)
            return;

        var menu = new ContextMenu
        {
            PlacementTarget = button,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };

        Add(menu, "Изменить адрес", () => ChangeAddress(line));
        Add(menu, "Проверить", () => CheckOne(line));
        Add(menu, line.Row.Enabled ? "Выключить" : "Включить", () => Toggle([line], !line.Row.Enabled));
        Add(menu, "Удалить", () => Delete([line]));
        menu.Items.Add(new Separator());
        Add(menu, "Копировать строку", () => Copy($"{line.Address} {line.Name}"));
        Add(menu, "Все строки с этим адресом", () => Search.Text = line.Address);

        menu.IsOpen = true;
    }

    private static void Add(ContextMenu menu, string text, Action act)
    {
        var item = new MenuItem { Header = text };
        item.Click += (_, _) => act();
        menu.Items.Add(item);
    }

    /// <summary>«Изменить адрес»: имя и адрес уходят в «Новую запись» — запись с тем же именем заменит прежнюю.</summary>
    private void ChangeAddress(HostsLine line)
    {
        ShowTab(list: false);
        NewName.Text = line.Name;
        NewAddress.Text = line.Address;
        NewAddress.Focus();
        NewAddress.SelectAll();
        Say($"Впишите новый адрес для {line.Name} и нажмите «Добавить».");
    }

    /// <summary>Проверяет один адрес записи; ответ красит все строки с ним.</summary>
    private async void CheckOne(HostsLine line)
    {
        Say($"Проверяю {line.Address}…");

        try
        {
            var entries = HostsEditor.Parse().Where(en => en.Address == line.Address).ToList();
            var progress = new Progress<PinHealth>(ApplyHealth);
            var results = await Task.Run(() => HostsEditor.CheckAsync(entries, CancellationToken.None, progress));

            Say(results.Count == 0 ? "Запись выключена — проверять нечего."
                : !results[0].Tested ? $"{line.Address} не проверить: в этой сети нет IPv6."
                : results[0].Alive ? $"{line.Address} отвечает."
                : $"{line.Address} не отвечает.");
        }
        catch (Exception ex)
        {
            Say("Проверить не удалось: " + ex.GetBaseException().Message);
        }
    }

    private void ApplyHealth(PinHealth health)
    {
        var state = !health.Tested ? HostsHealth.Untested
            : health.Alive ? HostsHealth.Alive
            : HostsHealth.Dead;

        _health[health.Address] = state;

        foreach (var line in _all.Where(l => l.Address == health.Address))
            line.Health = state;
    }

    private void Copy(string text)
    {
        try
        {
            Clipboard.SetText(text);
            Say("Скопировано: " + text);
        }
        catch (Exception)
        {
            // Буфер обмена бывает занят другой программой; повторное нажатие поможет.
            Say("Буфер обмена занят, повторите.");
        }
    }

    // --- Добавление ---

    private void OnOneTab(object sender, RoutedEventArgs e) => ShowTab(list: false);

    private void OnListTab(object sender, RoutedEventArgs e) => ShowTab(list: true);

    private void ShowTab(bool list)
    {
        _listTab = list;
        OneTab.IsChecked = !list;
        ListTab.IsChecked = list;
        OnePanel.Visibility = list ? Visibility.Collapsed : Visibility.Visible;
        NewList.Visibility = list ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnNewKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
            AddPins();
    }

    private void OnAddPin(object sender, RoutedEventArgs e) => AddPins();

    /// <summary>Прибивает введённое руками — одно имя или список; адрес не указан — подбирается сам.</summary>
    /// <remarks>
    /// Проверка строгая — строка, не разобравшаяся в адрес, ушла бы в файл и осталась
    /// там молча нерабочей. Запись ложится в наш блок в начале файла: при двух записях
    /// на одно имя Windows отдаёт адреса по порядку строк, и программа пробует первый.
    /// </remarks>
    private async void AddPins()
    {
        IReadOnlyDictionary<string, string> pins;
        IReadOnlyList<string> bad = [];

        if (_listTab)
        {
            (pins, bad) = HostsTable.ParseList(NewList.Text);

            if (pins.Count == 0)
            {
                Say(bad.Count == 0
                    ? "В списке ничего нет."
                    : $"Ни одна строка не разобралась — нужны адрес и имя, например «93.184.216.34 example.com». Первая: {bad[0]}");
                return;
            }
        }
        else
        {
            if (HostsTable.Name(NewName.Text) is not { } name)
            {
                Say("Впишите сайт, например example.com.");
                return;
            }

            var typed = NewAddress.Text.Trim();
            string address;

            if (typed.Length == 0)
            {
                AddButton.IsEnabled = false;
                Say($"Подбираю рабочий адрес для {name}…");

                try
                {
                    address = await PickAddress(name);
                }
                finally
                {
                    AddButton.IsEnabled = true;
                }

                if (address.Length == 0)
                {
                    Say($"Рабочий адрес для {name} не нашёлся. Впишите его сами.");
                    return;
                }
            }
            else if (System.Net.IPAddress.TryParse(typed, out var parsed))
            {
                address = parsed.ToString();
            }
            else
            {
                Say("Нужен адрес вида 93.184.216.34: файл hosts ставит в соответствие имени адрес, а не другое имя.");
                return;
            }

            pins = new Dictionary<string, string> { [name] = address };
        }

        var entries = pins.ToDictionary(
            p => p.Key,
            p => (IReadOnlyList<string>)[p.Value],
            StringComparer.OrdinalIgnoreCase);

        Edit(
            () =>
            {
                var result = HostsEditor.Repin(entries, note: "руками");

                // Откатили — поля остаются как были: человек поправит и повторит.
                if (result.Reverted is null)
                {
                    NewName.Clear();
                    NewAddress.Clear();

                    // Неразобранное остаётся в поле: его поправят и добавят ещё раз.
                    NewList.Text = string.Join(Environment.NewLine, bad);
                }

                var said = pins.Count == 1
                    ? $"Добавлено: {pins.First().Key} → {pins.First().Value}."
                    : $"Добавлено записей: {pins.Count}.";

                if (bad.Count > 0)
                    said += $" Не разобралось строк: {bad.Count} — они остались в поле.";

                // Про чужие записи на то же имя говорим сразу: пока они на месте,
                // имя разрешается дважды, и предсказать исход по файлу не выйдет.
                if (result.Shadowed.Count > 0)
                    said += $" На эти имена есть чужие записи ({result.Shadowed.Count}) — наша стоит выше и действует, "
                        + "но, удалив её, вы получите чужую.";

                return result.Reverted ?? said;
            },
            "Добавить не удалось");
    }

    /// <summary>Подбирает живой адрес имени теми же пробами, что окно пина (<see cref="PinPicker"/>); пусто — не нашёлся.</summary>
    private static async Task<string> PickAddress(string name)
    {
        try
        {
            var (known, pool) = await PinSources.LoadAsync([name], ZapretCatalog.Discover(), OwnCatalog.Load(), CancellationToken.None);
            var picks = await PinPicker.PickAsync([name], known, pool, null, CancellationToken.None, null, name);

            return picks.FirstOrDefault()?.Chosen?.Candidate.Address ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    // --- Повторы ---

    /// <summary>
    /// Повторы: сколько и что из них можно убрать — строкой над таблицей, только когда они есть.
    /// </summary>
    /// <remarks>
    /// Спорящие адреса (другой адрес у того же имени) не убираются кнопкой: Windows отдаёт
    /// программам оба, и какой из них лишний, решает человек, а не мы.
    /// </remarks>
    private void ShowRepeats()
    {
        try
        {
            _repeats = HostsDuplicates.Find();
        }
        catch (Exception)
        {
            _repeats = null;
        }

        if (_repeats is not { Any: true } report)
        {
            RepeatsRow.Visibility = Visibility.Collapsed;
            return;
        }

        RepeatsRow.Visibility = Visibility.Visible;
        RepeatsText.Text = $"Имён прибито повторно: {report.Repeats.Count}"
            + (report.Conflicting > 0 ? $", с другим адресом — {report.Conflicting}." : ".");

        RepeatsButton.Visibility = report.Removable.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RepeatsButton.Content = $"Удалить повторы ({report.Removable.Count})";
    }

    private void OnRemoveRepeats(object sender, RoutedEventArgs e)
    {
        if (_repeats is not { Removable.Count: > 0 } report)
            return;

        var answer = ConfirmDialog.Show(
            $"Удалить из файла hosts {report.Removable.Count} строк-повторов?\n\n"
            + "Каждая из них повторяет запись выше с тем же адресом, так что работать "
            + "всё будет как сейчас. Отменить нажатием будет нельзя.\n\n"
            + "Копия файла ляжет рядом — из неё можно вернуть всё целиком.",
            "Zephyron",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes)
            return;

        Edit(
            () =>
            {
                // Файл перечитывается перед удалением: номера строк взяты при
                // показе, а между показом и нажатием его мог переписать
                // кто угодно. Удалять по устаревшим номерам значило бы снять не то.
                var fresh = HostsDuplicates.Find();
                var backup = HostsEditor.Remove(fresh.Removable);

                return $"Убрано повторов: {fresh.Removable.Count}. Копия прежнего файла: {backup}";
            },
            "Не удалось убрать");
    }

    // --- Проверка ---

    /// <summary>Стучится в каждый адрес действующих записей и говорит, кто молчит.</summary>
    /// <remarks>
    /// Весь файл, а не только наш блок: мёртвый чужой пин ломает сайт так же,
    /// как наш. Ответы приходят по адресу за адресом и красят строки на месте.
    /// </remarks>
    private async void OnCheck(object sender, RoutedEventArgs e)
    {
        _work?.Cancel();
        _work = new CancellationTokenSource();

        CheckButton.IsEnabled = false;
        CheckButton.Content = "Идёт проверка…";

        try
        {
            // Сначала наши пины чинятся тем же ходом, что и по расписанию (PinRefresh):
            // одна кнопка вместо двух. Живой замены нет — пин маршрута «напрямую»
            // снимается, а сайт переходит на десинк (PinFallback): мёртвым он не остаётся.
            string? repaired = null;

            if (HostsEditor.PinsAll().Count > 0)
            {
                var state = SupervisorState.Load(SupervisorState.DefaultPath);
                bool engines = state is not null && state.IsSupervisorAlive();
                var fixedPins = await Task.Run(() => PinRefresh.RunAsync(_work.Token, byHand: true));

                PinRefreshWatch.Write("кнопкой", fixedPins);
                var fellBack = await PinRefreshWatch.FallBackAsync(fixedPins);

                if (fixedPins.Changes.Count + fixedPins.Moved.Count + fixedPins.Reordered.Count + fixedPins.Pruned.Count > 0
                    || fixedPins.Dead.Count > 0 || fixedPins.Error is not null)
                {
                    repaired = PinRefreshWatch.Describe(fixedPins)
                        + (fellBack is null ? string.Empty : " " + char.ToUpperInvariant(fellBack[0]) + fellBack[1..] + ".")
                        + (engines ? string.Empty : " Обход выключен — часть записей без десинка не отвечает.");
                }

                Reload();
            }

            var entries = HostsEditor.Parse();
            var results = await Task.Run(() => HostsEditor.CheckAsync(entries, _work.Token, new Progress<PinHealth>(ApplyHealth)));

            int deadAddresses = results.Count(r => r.Tested && !r.Alive);
            int deadNames = _all.Count(l => l.Row.Enabled && l.Health == HostsHealth.Dead);

            Say((repaired is null ? string.Empty : repaired + " ")
                + (deadAddresses == 0
                    ? $"Все {results.Count} адресов отвечают."
                    : $"Молчат {deadAddresses} адресов из {results.Count} — на них {deadNames} записей. "
                      + "Нашим записям живой замены не нашлось — они оставлены, чтобы сайт не ушёл напрямую; "
                      + "чужую запись на молчащий адрес лучше удалить."));
        }
        catch (OperationCanceledException)
        {
            Say("Проверка остановлена.");
        }
        catch (Exception ex)
        {
            Say("Проверить не удалось: " + ex.GetBaseException().Message);
        }
        finally
        {
            CheckButton.IsEnabled = true;
            CheckButton.Content = "Проверить доступность";
        }
    }

    /// <summary>Выключатель плановой починки пинов; сторож читает его на каждом круге.</summary>
    private void OnAutoRepin(object sender, RoutedEventArgs e)
    {
        try
        {
            (AppSettings.Load(AppSettings.DefaultPath) with { AutoRepin = AutoRepinSwitch.IsChecked == true })
                .Save(AppSettings.DefaultPath);
        }
        catch (Exception ex)
        {
            Say("Не удалось сохранить настройку: " + ex.GetBaseException().Message);
        }
    }

    // --- Прочее ---

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        try
        {
            // Блокнотом, а не своим редактором: файл системный, и человек,
            // правящий его руками, должен видеть его целиком — с комментариями
            // и блоками, которых таблица не показывает.
            Process.Start(new ProcessStartInfo("notepad.exe", HostsFile.DefaultPath)
            {
                UseShellExecute = true,
            })?.Dispose();
        }
        catch (Exception ex)
        {
            Say("Открыть не удалось: " + ex.GetBaseException().Message);
        }
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            // С выделенным файлом: рядом лежат копии, и hosts среди них теряется.
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{HostsFile.DefaultPath}\"")
            {
                UseShellExecute = true,
            })?.Dispose();
        }
        catch (Exception ex)
        {
            Say("Папку открыть не удалось: " + ex.GetBaseException().Message);
        }
    }

    private void Say(string text)
    {
        Status.Text = text;
        Status.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>На узком окне правая колонка уходит под таблицу.</summary>
    private void OnBodySize(object sender, SizeChangedEventArgs e)
    {
        bool narrow = Body.ActualWidth < NarrowBelow;

        SideColumn.Width = narrow ? new GridLength(0) : new GridLength(360);
        Grid.SetColumn(SideHost, narrow ? 0 : 1);
        Grid.SetRow(SideHost, narrow ? 1 : 0);
        SideHost.Margin = narrow ? new Thickness(0, 11, 0, 0) : new Thickness(11, 0, 0, 0);
    }
}
