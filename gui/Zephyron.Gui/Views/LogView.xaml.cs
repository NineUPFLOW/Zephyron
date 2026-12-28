using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace Zephyron.Gui.Views;

/// <summary>
/// Журналы движков.
/// </summary>
/// <remarks>
/// <para>
/// Не свалка, а источник. Именно журнал sing-box ответил на вопрос, который
/// мы разбирали неделю: имя он разобрал верно — значит рукопожатие дошло
/// целым и десинк его не портил, — а выход, через который шло, оказался
/// не тем, что назван в шапке отчёта.
/// </para>
/// <para>
/// Читается хвост: журнал вырастает до мегабайтов за сутки, а занимает нас
/// то, что было сейчас.
/// </para>
/// </remarks>
public partial class LogView : UserControl
{
    /// <summary>Сколько последних строк показывать.</summary>
    private const int Tail = 600;

    private bool _errorsOnly;

    /// <summary>Как часто открытый журнал перечитывает файл.</summary>
    private static readonly TimeSpan FollowInterval = TimeSpan.FromSeconds(2);

    private readonly System.Windows.Threading.DispatcherTimer _follow = new() { Interval = FollowInterval };

    /// <summary>
    /// Откуда считаются пути журналов; пусто — рабочий каталог (корень установки).
    /// </summary>
    /// <remarks>Задаётся тестами: менять рабочий каталог процесса посреди параллельных тестов нельзя.</remarks>
    internal string Root { get; set; } = string.Empty;

    public LogView()
    {
        InitializeComponent();

        // Журнал идёт следом за файлом, пока его видно (0.16): прежде он
        // показывал снимок на момент открытия, и свежие строки появлялись
        // только по «Обновить».
        _follow.Tick += (_, _) =>
        {
            // Ушедший раздел гасит свой таймер: включённый таймер держал бы его навсегда.
            if (!IsLoaded)
            {
                _follow.Stop();
                return;
            }

            if (IsVisible)
                Reload(follow: true);
        };

        Loaded += (_, _) =>
        {
            Reload();
            _follow.Start();
        };

        Unloaded += (_, _) => _follow.Stop();
    }

    /// <summary>Файлы журнала: 0 — все, 1 — обход (winws2), 2 — VPN (sing-box), 3 — программа (надзор и окно).</summary>
    private (string Name, string Path)[] Files(int source)
    {
        (string, string) Of(string name, string file) => (name, System.IO.Path.Combine(Root, file));

        var bypass = Of("Обход", System.IO.Path.Combine("runtime", "winws2.log"));
        var vpn = Of("VPN", System.IO.Path.Combine("runtime", "sing-box.log"));
        var supervisor = Of("Программа", System.IO.Path.Combine("runtime", "supervisor.log"));
        var window = Of("Окно", System.IO.Path.Combine("logs", "gui.log"));

        return source switch
        {
            1 => [bypass],
            2 => [vpn],
            3 => [supervisor, window],
            _ => [bypass, vpn, supervisor, window],
        };
    }

    /// <summary>Строка с ошибкой или предупреждением — для «Только ошибки».</summary>
    /// <remarks>
    /// Слова движков (ERROR, FATAL, WARN) и свои слова супервизора и окна:
    /// они пишут журнал по-русски, и по одним английским словам «Только ошибки»
    /// у них показывало пустой журнал при живых сбоях.
    /// </remarks>
    internal static bool IsTrouble(string line) =>
        TroubleWords.Any(word => line.Contains(word, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] TroubleWords =
    [
        "ERROR", "FATAL", "WARN", "PANIC",
        // Супервизор (ProcessSupervisor): «не запустился», «процесс исчез»,
        // «трафик не идёт», «проверка не прошла», «сдаюсь», «перезапуск #N».
        "ошибк", "не запустил", "исчез", "не идёт", "не прошла", "сдаюсь", "перезапуск #",
        "не удалось", "не отвечает", "недоступ",
        // Защита не встала (kill switch) — человек думал бы, что защищён (аудит 05.12).
        "не включился", "не включён",
        // Отказ WinDivert и ступени перехвата десинка.
        "error opening", "упрощённым перехватом",
    ];

    /// <summary>
    /// Журнал без шума: служебные строки туннеля убраны, а одинаковые подряд
    /// (до чисел, адресов и номеров) свёрнуты в одну с числом повторов.
    /// </summary>
    /// <remarks>
    /// 16.11 у владельца в журнале туннеля стояли сотни ERROR: Telegram сам перебирает
    /// свои адреса напрямую (300 «i/o timeout»), а закрытые браузером соединения дают
    /// «endpoint not connected». Ни то ни другое не сбой — человек же видел стену ошибок.
    /// </remarks>
    internal static (List<string> Lines, int Hidden) Tidy(IEnumerable<string> lines)
    {
        var shown = new List<string>();
        int hidden = 0, repeats = 0;
        string? lastKey = null;

        foreach (var line in lines)
        {
            // Стеки исключений — внутренний материал для отчёта, а в окне
            // журнала превращаются в стену строк «at ...». Оставляем первую
            // строку ошибки и скрываем продолжение.
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("at ", StringComparison.Ordinal)
                || trimmed.StartsWith("--- End of stack trace", StringComparison.Ordinal))
            {
                hidden++;
                continue;
            }

            if (NoiseWords.Any(word => line.Contains(word, StringComparison.OrdinalIgnoreCase)))
            {
                hidden++;
                continue;
            }

            var key = Regex.Replace(line, @"[0-9a-fA-F:.\[\]]{4,}|\d+", "#");

            if (key == lastKey)
            {
                repeats++;
                hidden++;
                shown[^1] = line + $"   (×{repeats + 1} подряд)";
                continue;
            }

            lastKey = key;
            repeats = 0;
            shown.Add(line);
        }

        return (shown, hidden);
    }

    private static readonly string[] NoiseWords =
    [
        // Соединение закрыла сама программа (браузер ушёл со страницы) — не сбой.
        "endpoint not connected", "operation was canceled", "use of closed network connection",
    ];

    /// <param name="follow">Перечитывание по таймеру: без лишней работы, когда ничего не изменилось, и без рывка к концу, если человек читает выше.</param>
    internal void Reload(bool follow = false)
    {
        var files = Files(_source);
        var existing = files.Where(f => File.Exists(f.Path)).ToArray();

        if (existing.Length == 0)
        {
            Text.Text = string.Empty;
            Status.Text = $"Журнала нет: {files[0].Path}. Он появится, когда движок запустится.";

            return;
        }

        try
        {
            var all = new List<string>();
            int hidden = 0;
            long bytes = 0;

            foreach (var (name, path) in existing)
            {
                var lines = ReadTail(path, Tail).Select(Strip).Select(Stamp);

                if (_errorsOnly)
                    lines = lines.Where(IsTrouble);

                var (shown, skipped) = Tidy(lines);
                hidden += skipped;
                bytes += new FileInfo(path).Length;

                // Несколько файлов в одном листе — каждый под своей строкой-заголовком.
                if (files.Length > 1 && shown.Count > 0)
                    all.Add($"── {name} ──");

                all.AddRange(shown);
            }

            var text = string.Join('\n', all);

            if (follow && text == Text.Text)
                return;

            // Внизу ли человек сейчас: туда и вернём. Читающего выше не дёргаем.
            bool atEnd = !follow || Scroller.VerticalOffset >= Scroller.ScrollableHeight - 4;

            Text.Text = text;

            Status.Text = $"{(existing.Length == 1 ? existing[0].Path : "журналы")} — {bytes / 1024.0:N0} КБ, показаны последние {all.Count} строк"
                + (_errorsOnly ? " с ошибками" : string.Empty)
                + (hidden > 0 ? $"; повторов и служебного шума скрыто: {hidden}." : ".");

            // Вниз, к свежему: журнал читают ради последнего, а не первого.
            if (atEnd)
                Scroller.ScrollToBottom();
        }
        catch (Exception ex)
        {
            Status.Text = "Не удалось прочитать журнал: " + ex.GetBaseException().Message;
        }
    }

    /// <summary>
    /// Последние строки файла, который движок держит открытым.
    /// </summary>
    /// <remarks>
    /// Общий доступ обязателен: без него чтение отказывало бы всегда — то есть
    /// ровно тогда, когда журнал и нужен, при работающем движке.
    /// </remarks>
    private static string[] ReadTail(string path, int count)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);

        // Журнал растёт без границ — читаем только хвост, не весь файл.
        const long tailBytes = 256 * 1024;
        if (stream.Length > tailBytes)
        {
            stream.Seek(-tailBytes, SeekOrigin.End);
            reader.DiscardBufferedData();
            reader.ReadLine(); // первая строка обрезана посередине
        }

        var ring = new string[count];
        int written = 0;

        while (reader.ReadLine() is { } line)
            ring[written++ % count] = line;

        if (written <= count)
            return ring.Take(written).ToArray();

        return Enumerable.Range(0, count).Select(i => ring[(written + i) % count]).ToArray();
    }

    /// <summary>
    /// Снимает управляющие последовательности цвета.
    /// </summary>
    /// <remarks>
    /// Движок красит вывод даже при записи в файл, и без очистки строка
    /// приходит с ESC[31m посреди слова.
    /// </remarks>
    private static readonly Regex DashDate = new(
        @"^(?:[+-]\d{4} )?(?<y>\d{4})-(?<m>\d{2})-(?<d>\d{2})[ ](?<t>\d{2}:\d{2}:\d{2})", RegexOptions.Compiled);

    private static readonly Regex UtcDate = new(
        @"^(?<at>\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2})(?:\.\d+)?Z", RegexOptions.Compiled);

    /// <summary>
    /// Время в начале строки — одним видом у всех журналов: «02.12 00:09:00».
    /// </summary>
    /// <remarks>
    /// Владелец 01.12: журнал «с датами и понятно». Туннель писал «+0300 2026-12-02 00:09:00»,
    /// прокси Telegram — время UTC с микросекундами, программа — то с датой, то без; рядом
    /// в общем листе их было не сравнить. Время UTC переводится в местное.
    /// </remarks>
    internal static string Stamp(string line)
    {
        if (DashDate.Match(line) is { Success: true } dash)
            return $"{dash.Groups["d"].Value}.{dash.Groups["m"].Value} {dash.Groups["t"].Value}{line[dash.Length..]}";

        if (UtcDate.Match(line) is { Success: true } utc
            && DateTime.TryParse(utc.Groups["at"].Value, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var at))
        {
            return at.ToLocalTime().ToString("dd.MM HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + line[utc.Length..];
        }

        return line;
    }

    private static string Strip(string line) =>
        Regex.Replace(line, @"\x1B\[[0-9;]*m", string.Empty);

    /// <summary>Перечитать хвост — вкладка зовёт при каждом показе: журнал растёт и пока она скрыта.</summary>
    public void Refresh()
    {
        if (IsLoaded)
            Reload();
    }

    private int _source;

    /// <summary>Выбранный журнал: 0 — все, 1 — обход, 2 — VPN, 3 — программа.</summary>
    internal int Journal
    {
        get => _source;
        set
        {
            _source = value;

            foreach (var radio in SrcAll.Parent is Panel panel ? panel.Children.OfType<RadioButton>() : Enumerable.Empty<RadioButton>())
                radio.IsChecked = int.Parse((string)radio.Tag) == value;
        }
    }

    /// <summary>Показывать только строки с ошибками — то же, что «Только ошибки».</summary>
    internal bool ErrorsOnly
    {
        get => _errorsOnly;
        set
        {
            _errorsOnly = value;
            (value ? FilterErrors : FilterAll).IsChecked = true;
            Reload();
        }
    }

    private void OnSource(object sender, RoutedEventArgs e)
    {
        _source = int.Parse((string)((FrameworkElement)sender).Tag);
        Reload();
    }

    private void OnFilter(object sender, RoutedEventArgs e)
    {
        _errorsOnly = ReferenceEquals(sender, FilterErrors);
        Reload();
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(Text.Text);
            (Window.GetWindow(this) as MainWindow)?.Notify("Журнал скопирован");
        }
        catch (Exception)
        {
            // Буфер занят другой программой — повторить можно сразу.
            (Window.GetWindow(this) as MainWindow)?.Notify("Скопировать не удалось: буфер обмена занят");
        }
    }
}
