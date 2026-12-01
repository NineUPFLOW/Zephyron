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
        @"^(?:\[(?<time>\d{2}:\d{2}:\d{2})\]|(?:\d{4}-\d{2}-\d{2}\s+)?(?<time>\d{2}:\d{2}:\d{2}))\s*(?<rest>.+)$",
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
                if (rest.StartsWith("окно:", StringComparison.Ordinal) || (!advanced && !Everyday(rest)))
                    continue;

                rows.Add(new EventLine(match.Groups["time"].Value[..5], rest, LogView.IsTrouble(line) ? "Warn" : "Text"));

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

    /// <summary>Событие, понятное без знания устройства программы.</summary>
    internal static bool Everyday(string text) =>
        // Остановленную мешающую программу человек должен увидеть и в простом режиме, даже если это Zapret.
        text.StartsWith("остановлена мешающая программа", StringComparison.Ordinal)
        || !DoctorLine.Internals().IsMatch(text)
        && !text.StartsWith("окно:", StringComparison.Ordinal)
        && !text.Contains("супервизор", StringComparison.OrdinalIgnoreCase)
        && !text.Contains("подготовка", StringComparison.OrdinalIgnoreCase)
        && !text.Contains("службы", StringComparison.OrdinalIgnoreCase);
}
