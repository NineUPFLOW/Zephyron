using System.IO;
using System.Windows;
using Microsoft.Win32;
using Zephyron.Core.Rules;
using Zephyron.Proxy;

namespace Zephyron.Gui.Views;

/// <summary>
/// Маршруты файлом и противоречия. Кнопки — в окне «Параметры» (RoutesSettingsWindow), решения — в <see cref="RulesShare"/>.
/// </summary>
/// <remarks>
/// Делиться самим файлом правил (rules.user.yaml) — решение владельца 30.09: прежняя «книга» переводила
/// правила туда и обратно и отставала от правил для программ и своих списков.
/// </remarks>
public partial class RoutesView
{
    /// <summary>Сколько строк каждого вида перечислять в вопросе — дальше «и ещё N».</summary>
    private const int ListedInQuestion = 6;

    /// <remarks>Противоречия прочитаны в фоне (<see cref="RoutesData"/>); блок виден только опытным и только когда они есть.</remarks>
    private void ShowShare(RoutesData data)
    {
        Clashes.ItemsSource = data.Clashes;
        ClashesBox.Visibility = data.Clashes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>«Выгрузить в файл»: .zyroutes со своими списками, .yaml или список адресов .txt.</summary>
    internal void SaveRoutes()
    {
        var source = UserRulesFile.DefaultPath;

        if (!File.Exists(source))
        {
            Status.Text = "Своих маршрутов нет, выгружать нечего.";
            return;
        }

        var dialog = new SaveFileDialog
        {
            // Иначе диалог меняет рабочую папку, и config/, runtime/, engines/ ищутся не там.
            RestoreDirectory = true,
            Title = "Куда сохранить маршруты",
            FileName = "zephyron-routes" + RouteBundle.Extension,
            Filter = "Маршруты со своими списками (*.zyroutes)|*.zyroutes|Только правила (*.yaml)|*.yaml|Список адресов (*.txt)|*.txt|Все файлы|*.*",
        };

        if (dialog.ShowDialog() != true)
            return;

        if (dialog.FileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
        {
            ExportTxt(dialog.FileName);
            return;
        }

        try
        {
            var rules = UserRulesFile.Load().Entries;
            var own = RulesShare.OnOwnLists(rules);
            var bundle = dialog.FileName.EndsWith(RouteBundle.Extension, StringComparison.OrdinalIgnoreCase);

            if (bundle)
                RouteBundle.Write(source, dialog.FileName);
            else
                File.Copy(source, dialog.FileName, overwrite: true);

            Status.Text = $"Сохранено: {rules.Count} маршрутов в {dialog.FileName}."
                + (own > 0 && !bundle ? $" Правил на свои списки: {own} — их домены в файл не вошли; сохраните как .zyroutes, чтобы списки поехали вместе." : string.Empty);
        }
        catch (Exception ex)
        {
            Status.Text = "Сохранить не удалось: " + ex.GetBaseException().Message;
        }
    }

    /// <summary>
    /// «Загрузить из файла»: чужие маршруты — со спросом и перечнем того, что изменится; список сайтов .txt — в окно добавления.
    /// </summary>
    /// <remarks>
    /// Спрашивает, потому что загрузка заменяет работу месяцев. Прежний файл перед заменой копируется в runtime.
    /// </remarks>
    internal void LoadRoutes()
    {
        var dialog = new OpenFileDialog
        {
            // Иначе диалог меняет рабочую папку, и config/, runtime/, engines/ ищутся не там.
            RestoreDirectory = true,
            Title = "Откуда загрузить маршруты",
            Filter = "Маршруты Zephyron (*.zyroutes;*.yaml)|*.zyroutes;*.yaml|Список сайтов (*.txt)|*.txt|Все файлы|*.*",
        };

        if (dialog.ShowDialog() != true)
            return;

        if (dialog.FileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
        {
            ImportTxt(dialog.FileName);
            return;
        }

        IReadOnlyList<UserRuleEntry> incoming;

        try
        {
            incoming = RouteBundle.Read(dialog.FileName);
        }
        catch (Exception ex)
        {
            Status.Text = "Файл не разобрался — это не маршруты Zephyron? " + ex.GetBaseException().Message;
            return;
        }

        if (incoming.Count == 0)
        {
            Status.Text = "В файле нет маршрутов, загружать нечего.";
            return;
        }

        try
        {
            var current = UserRulesFile.Load().Entries;
            var diff = RulesShare.Compare(current, incoming);

            // Те же правила, но в наборе есть новый список: его всё равно надо завести.
            if (diff.Same && RouteBundle.ListNames(dialog.FileName).All(n => OwnLists.Exists(n)))
            {
                Status.Text = "Маршруты в файле совпадают с вашими, менять нечего.";
                return;
            }

            if (ConfirmDialog.Show(Question(diff, incoming, RouteBundle.ListNames(dialog.FileName)), "Загрузить маршруты из файла?",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            {
                return;
            }

            var backup = RulesShare.Backup();
            int created, kept;

            try
            {
                (created, kept) = RouteBundle.ImportLists(dialog.FileName);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                Status.Text = "Файл не загружен: " + ex.GetBaseException().Message;
                return;
            }

            var file = UserRulesFile.Load();
            file.ReplaceAll(incoming);
            file.Save();

            // Особые маршруты набора несут свои пины — ставим их в hosts, иначе маршрут
            // «пин посредника» без пина шёл бы напрямую в никуда (SpecialRoute).
            int pinned = 0;
            var pins = RulesShare.Pins(incoming);

            try
            {
                foreach (var group in pins.GroupBy(p => p.Desync))
                {
                    var result = HostsEditor.Pin(
                        group.ToDictionary(p => p.Name, p => p.Address, StringComparer.OrdinalIgnoreCase),
                        note: group.Key ? $"набор маршрутов {HostsEditor.DesyncMark}" : "набор маршрутов");
                    pinned += result.Reverted is null ? group.Count() : 0;
                }

                if (pinned > 0)
                    _ = HostsEditor.FlushDnsAsync();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Status.Text = "Маршруты загружены, но пины в hosts не встали: " + ex.GetBaseException().Message;
            }

            Status.Text = $"Загружено: {incoming.Count} маршрутов. Применится при следующем запуске движков."
                + (pinned > 0 ? $" Пинов в hosts поставлено: {pinned}." : string.Empty)
                + (created + kept > 0 ? $" Списков заведено: {created}" + (kept > 0 ? $", оставлено ваших с тем же названием: {kept}." : ".") : string.Empty)
                + (backup is null ? string.Empty : $" Прежние — в {backup}.");

            RouteChanged("Маршруты загружены");

            Reload();
        }
        catch (Exception ex)
        {
            Status.Text = "Загрузить не удалось: " + ex.GetBaseException().Message;
        }
    }

    private void ImportTxt(string path)
    {
        try
        {
            // Список — килобайты; больше — не тот файл, и читать его в память незачем.
            if (new FileInfo(path).Length > 1_000_000)
            {
                Status.Text = "Файл слишком большой для списка.";
                return;
            }

            AddList(File.ReadAllText(path));
        }
        catch (Exception ex)
        {
            Status.Text = "Не удалось прочитать файл: " + ex.GetBaseException().Message;
        }
    }

    private void ExportTxt(string path)
    {
        try
        {
            var lines = TxtLines(UserRulesFile.Load().Entries);

            if (lines.Count == 0)
            {
                Status.Text = "Своих доменов и адресов нет, выгружать нечего.";
                return;
            }

            // Без BOM: списки читают и сторонние утилиты.
            Zephyron.Core.AtomicFile.WriteAllText(path,
                string.Join(Environment.NewLine, lines) + Environment.NewLine,
                new System.Text.UTF8Encoding(false));

            Status.Text = $"Сохранено: {lines.Count} строк в {path}.";
        }
        catch (Exception ex)
        {
            Status.Text = "Сохранить не удалось: " + ex.GetBaseException().Message;
        }
    }

    /// <summary>Домены и адреса своих правил по одному, без повторов.</summary>
    internal static IReadOnlyList<string> TxtLines(IEnumerable<UserRuleEntry> rules) =>
        [.. rules.Where(r => r.Match is MatchKind.Domain or MatchKind.Ip)
            .Select(r => r.Value.Trim())
            .Where(v => v.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Вопрос перед заменой: сколько и что именно.</summary>
    private static string Question(RulesDiff diff, IReadOnlyList<UserRuleEntry> incoming, IReadOnlyList<string> bundled)
    {
        var text = new System.Text.StringBuilder();

        text.AppendLine($"Добавится {diff.Added.Count}, уйдёт {diff.Removed.Count}, изменится {diff.Changed.Count}.");

        Listed(text, "Будет добавлено", diff.Added.Select(RulesShare.Describe).ToList());
        Listed(text, "Исчезнет", diff.Removed.Select(RulesShare.Describe).ToList());
        Listed(text, "Будет изменено", diff.Changed.Select(c => RulesShare.Describe(c.Before, c.After)).ToList());

        if (RulesShare.Pins(incoming) is { Count: > 0 } pins)
            text.AppendLine($"Пинов в hosts поставится: {pins.Count} (особые маршруты набора).");

        int fresh = bundled.Count(n => !OwnLists.Exists(n));

        if (fresh > 0)
            text.AppendLine($"Заведётся новых списков из файла: {fresh}.");

        // Правило на список, которого здесь нет, не ловит ничего — молча.
        var missing = RulesShare.MissingLists(incoming)
            .Where(m => !(OwnLists.IsOwn(m.Value) && bundled.Contains(OwnLists.NameOf(m.Value), StringComparer.OrdinalIgnoreCase)))
            .ToList();

        if (missing.Count > 0)
        {
            text.AppendLine();
            text.AppendLine($"Списков нет на этой машине ({missing.Count}), и эти правила не будут действовать: "
                + string.Join(", ", missing.Take(ListedInQuestion).Select(RulesShare.NameOf))
                + (missing.Count > ListedInQuestion ? $" и ещё {missing.Count - ListedInQuestion}." : "."));
        }

        text.AppendLine();
        text.Append("Ваши маршруты заменятся целиком; прежний файл сохранится копией в runtime.");

        return text.ToString();
    }

    private static void Listed(System.Text.StringBuilder text, string head, IReadOnlyList<string> lines)
    {
        if (lines.Count == 0)
            return;

        text.AppendLine();
        text.AppendLine(head + ":");

        foreach (var line in lines.Take(ListedInQuestion))
            text.AppendLine("  " + line);

        if (lines.Count > ListedInQuestion)
            text.AppendLine($"  и ещё {lines.Count - ListedInQuestion}");
    }
}
