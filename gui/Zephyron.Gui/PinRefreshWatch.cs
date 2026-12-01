using Zephyron.Core;
using Zephyron.Proxy;

namespace Zephyron.Gui;

/// <summary>Фоновый сторож: при работающих движках запускает плановую проверку пинов, когда подошёл срок.</summary>
internal static class PinRefreshWatch
{
    private static readonly TimeSpan Tick = TimeSpan.FromMinutes(5);

    private static bool _started;

    public static void Start()
    {
        if (_started)
            return;

        _started = true;
        _ = Task.Run(RunAsync);
    }

    private static async Task RunAsync()
    {
        bool wasRunning = false;

        while (true)
        {
            await Task.Delay(Tick).ConfigureAwait(false);

            bool running = EngineControl.IsRunning;
            bool ready = running && wasRunning;
            wasRunning = running;

            if (!ready || !AppSettings.Load(AppSettings.DefaultPath).AutoRepin || !PinRefresh.IsDue(DateTimeOffset.Now))
                continue;

            try
            {
                if (await PinRefresh.RunIfDueAsync(CancellationToken.None).ConfigureAwait(false) is { } result)
                {
                    Write(Scheduled, result);
                    await FallBackAsync(result).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Journal.Write("пин", "плановая проверка пинов не удалась: " + ex.GetBaseException().Message);
            }
        }
    }

    /// <summary>Как назвать плановую проверку в журнале (прежде — непонятное «сама»).</summary>
    internal const string Scheduled = "плановая проверка";

    /// <summary>
    /// Пин без живой замены: маршрут «напрямую» на нём переходит на десинк, мёртвые строки
    /// снимаются (<see cref="PinFallback"/>), движки перезапускаются, чтобы правило вступило в силу.
    /// </summary>
    /// <returns>Что сделано, словами; <c>null</c> — нечего было делать.</returns>
    internal static async Task<string?> FallBackAsync(PinRefreshResult result)
    {
        // Без связи или с ошибкой записи «мёртвым» выглядит всё — тогда ничего не трогаем.
        if (result.Dead.Count == 0 || result.Error is not null)
            return null;

        try
        {
            var moved = PinFallback.Apply(result.Dead);

            if (moved.Count == 0)
                return null;

            var text = "живой замены пину не нашлось, сайт переведён на десинк: " + string.Join("; ", moved);
            Journal.Write("пин", text);
            HostsEditor.FlushDns();

            if (EngineControl.IsRunning)
                await EngineControl.RestartAsync("пин", CancellationToken.None).ConfigureAwait(false);

            return text;
        }
        catch (Exception ex)
        {
            Journal.Write("пин", "перевести сайт с мёртвого пина не удалось: " + ex.GetBaseException().Message);
            return null;
        }
    }

    internal static void Write(string how, PinRefreshResult result)
    {
        if (result.Changes.Count > 0)
            Journal.Write("пин", $"пин заменён, прежний адрес молчал ({how}): " + string.Join("; ", result.Changes)
                + (result.Backup is null ? string.Empty : $"; копия hosts: {result.Backup}"));

        if (result.Moved.Count > 0)
            Journal.Write("пин", $"пин перенесён за посредником ({how}): " + string.Join("; ", result.Moved));

        if (result.Reordered.Count > 0)
            Journal.Write("пин", $"живой адрес поставлен первым ({how}): " + string.Join("; ", result.Reordered));

        if (result.Pruned.Count > 0)
            Journal.Write("пин", $"молчащий запасной адрес убран, первый живой остался ({how}): " + string.Join("; ", result.Pruned));

        if (result.Dead.Count > 0)
            Journal.Write("пин", $"без замены остались ({how}): {string.Join(", ", result.Dead.Take(8))}"
                + (result.Dead.Count > 8 ? $" и ещё {result.Dead.Count - 8}" : string.Empty));

        if (result.Silent.Count > 0)
            Journal.Write("пин", $"посредники сейчас недоступны, их пины проверены без них ({how}): {string.Join(", ", result.Silent)}");

        if (result.Error is { } error)
            Journal.Write("пин", $"проверка пинов ({how}): {error}");

        if (result.Changes.Count == 0 && result.Moved.Count == 0 && result.Reordered.Count == 0
            && result.Pruned.Count == 0 && result.Dead.Count == 0 && result.Error is null)
        {
            Journal.Write("пин", $"проверка пинов ({how}): просмотрено {result.Checked}, менять нечего"
                + (result.Suspects > 0 ? $"; промолчали {result.Suspects}, при повторном молчании будут заменены" : string.Empty));
        }
    }

    /// <summary>Итог проверки словами — что сделано и чего не сделано.</summary>
    internal static string Describe(PinRefreshResult result)
    {
        if (result.Checked == 0 && result.Error is null)
            return "В hosts нет пинов на адреса посредников — проверять нечего.";

        var parts = new List<string>();

        if (result.Error is { } error)
            parts.Add($"Ничего не заменено: {error}.");

        if (result.Changes.Count > 0)
            parts.Add($"Заменено: {string.Join("; ", result.Changes)}.");

        if (result.Moved.Count > 0)
            parts.Add($"Перенесено за посредником: {string.Join("; ", result.Moved)}.");

        if (result.Reordered.Count > 0)
            parts.Add($"Живой адрес поставлен первым: {string.Join("; ", result.Reordered)}.");

        if (result.Pruned.Count > 0)
            parts.Add($"Убраны молчащие запасные адреса: {string.Join("; ", result.Pruned)}.");

        if (result.Dead.Count > 0)
            parts.Add($"Живой замены не нашлось: {string.Join(", ", result.Dead.Take(6))}"
                + (result.Dead.Count > 6 ? $" и ещё {result.Dead.Count - 6}." : "."));

        if (result.Silent.Count > 0)
            parts.Add($"Сейчас недоступны посредники: {string.Join(", ", result.Silent)} — пины проверены через остальных.");

        if (parts.Count == 0)
            parts.Add($"Проверено адресов: {result.Checked}, все отвечают, менять нечего.");

        return string.Join(" ", parts);
    }
}
