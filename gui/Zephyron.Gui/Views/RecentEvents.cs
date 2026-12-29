using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;

namespace Zephyron.Gui.Views;

/// <summary>Строка «Последних событий».</summary>
public sealed record EventLine(string Time, string Message, string Kind)
{
    /// <summary>Имя строки для экранного диктора и UI Automation (иначе — служебная запись типа).</summary>
    public override string ToString() => $"{Time} {Message}";

    public Brush Color => (Brush)Application.Current.FindResource(Kind);
}

/// <summary>Последние строки общего журнала (надзор и окно пишут в один файл) — для «Обзора».</summary>
internal static class RecentEvents
{
    private static readonly Regex EventTime = new(
        @"^(?:\[(?<time>\d{2}:\d{2}:\d{2})\]|(?:(?<date>\d{4}-\d{2}-\d{2})\s+)?(?<time>\d{2}:\d{2}:\d{2}))\s*(?<rest>.+)$",
        RegexOptions.Compiled);

    public static string Path => System.IO.Path.Combine("runtime", "supervisor.log");

    /// <summary>Свежие первыми; в простом режиме — только понятные без знания устройства программы.</summary>
    public static List<EventLine> Read(int count, bool advanced)
    {
        var rows = new List<EventLine>();

        try
        {
            if (!File.Exists(Path))
                return rows;

            using var file = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            file.Seek(Math.Max(0, file.Length - 32 * 1024), SeekOrigin.Begin);

            using var reader = new StreamReader(file);

            var lines = reader.ReadToEnd().Split('\n')
                .Select(l => l.TrimEnd('\r'))
                .Where(l => l.Length > 0)
                .TakeLast(80)
                .Reverse();

            foreach (var line in lines)
            {
                var match = EventTime.Match(line);

                if (!match.Success)
                    continue;

                var rest = match.Groups["rest"].Value;

                // Замеры задержек окна — для журнала, не для Обзора: в продвинутом режиме они забивали ленту.
                // Старые сборки писали тот же профайлер как «Профиль: ...».
                if (rest.StartsWith("окно:", StringComparison.Ordinal)
                    || rest.StartsWith("Профиль:", StringComparison.OrdinalIgnoreCase)
                    || (!advanced && !Everyday(rest)))
                    continue;

                rows.Add(new EventLine(When(match.Groups["date"].Value, match.Groups["time"].Value), Human(rest), LogView.IsTrouble(line) ? "Warn" : "Text"));

                if (rows.Count == count)
                    break;
            }
        }
        catch (IOException)
        {
            // Журнал занят — лента остаётся прежней до следующего раза.
        }

        return rows;
    }

    private static readonly (string Engine, string Name)[] Engines =
    [
        ("tg-ws-proxy", "TG Proxy"), ("sing-box", "Туннель"), ("winws2", "Десинк"), ("dnscrypt-proxy", "DNS"), ("dnscrypt", "DNS"),
    ];

    private static readonly Regex Pid = new(@",?\s*PID\s*\d+", RegexOptions.Compiled);

    /// <summary>
    /// Строка журнала словами человека: «sing-box: работает, PID 308» → «Туннель: работает».
    /// </summary>
    /// <remarks>Владелец 01.12: «Последние события» должны быть понятны; имена движков и номера процессов — для журнала.</remarks>
    internal static string Human(string text)
    {
        foreach (var (engine, name) in Engines)
        {
            if (text.StartsWith(engine + ":", StringComparison.OrdinalIgnoreCase))
            {
                text = name + text[engine.Length..];
                break;
            }
        }

        text = Pid.Replace(text, string.Empty);

        // Внутреннее слово «пин» понятно разработчику, но в ленте пользователю
        // нужен смысл действия. Сохраняем техническую формулировку только в полном журнале.
        if (text.StartsWith("пин:", StringComparison.OrdinalIgnoreCase))
            text = "Файл hosts:" + text[4..];

        text = text.Replace("не открывается через пин", "сайт не открылся по закреплённому адресу",
                StringComparison.OrdinalIgnoreCase)
            .Replace("пин не отвечает", "закреплённый адрес не отвечает", StringComparison.OrdinalIgnoreCase)
            .Replace("пин работает", "закреплённый адрес работает", StringComparison.OrdinalIgnoreCase);

        return text.Length > 0 ? char.ToUpperInvariant(text[0]) + text[1..] : text;
    }

    /// <summary>«14:05» — сегодня; «вчера 14:05» и «28.11 14:05» — раньше: без даты вчерашнее читалось сегодняшним.</summary>
    internal static string When(string date, string time, DateTime? today = null)
    {
        var clock = time[..5];
        var now = (today ?? DateTime.Today).Date;

        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var day) || day.Date == now)
            return clock;

        return day.Date == now.AddDays(-1) ? "вчера " + clock : $"{day:dd.MM} {clock}";
    }

    /// <summary>Событие, понятное без знания устройства программы.</summary>
    internal static bool Everyday(string text) =>
        // Остановленную мешающую программу человек должен увидеть и в простом режиме, даже если это Zapret.
        text.StartsWith("остановлена мешающая программа", StringComparison.Ordinal)
        || text.StartsWith("обход включён", StringComparison.OrdinalIgnoreCase)
        || text.StartsWith("обход выключен", StringComparison.OrdinalIgnoreCase)
        || !DoctorLine.Internals().IsMatch(text)
        && !text.StartsWith("окно:", StringComparison.Ordinal)
        && !text.StartsWith("Профиль:", StringComparison.OrdinalIgnoreCase)
        && !text.StartsWith("движки:", StringComparison.OrdinalIgnoreCase)
        && !text.Contains("супервизор", StringComparison.OrdinalIgnoreCase)
        && !text.Contains("подготовка", StringComparison.OrdinalIgnoreCase)
        && !text.Contains("службы", StringComparison.OrdinalIgnoreCase);
}
