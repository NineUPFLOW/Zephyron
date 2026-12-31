using System.Windows;
using Zephyron.Proxy;
using Zephyron.Supervisor;

namespace Zephyron.Gui.Views;

/// <summary>
/// Числа под схемой «Состояние»: нагрузка движков (ЦП и память — только в продвинутом режиме)
/// и скорость туннеля. Скорость — разница счётчиков движка между тиками; нет двух замеров — нет и числа.
/// </summary>
public partial class StatusView
{
    /// <summary>Нагрузка движков между замерами: доля ядра считается по разнице, поэтому замер один на окно.</summary>
    private static readonly EngineLoad Load = new();

    private bool _readingMeters;
    private (long Up, long Down, DateTimeOffset At)? _lastTotals;

    private async Task ReadMetersAsync(SupervisorState? state, bool running, bool tunnel, CancellationToken cancellationToken)
    {
        if (!running || !tunnel)
        {
            _lastTotals = null;
            StatCpu.Text = StatMem.Text = string.Empty;
            SpanDown.Visibility = SpanUp.Visibility = Visibility.Collapsed;
            return;
        }

        if (_readingMeters)
            return;

        _readingMeters = true;

        try
        {
            // В пуле: замер процессов и запрос к Clash API — ожидания. Поток, без разбора списка соединений.
            var (engines, totals) = await Task.Run(async () =>
            {
                var used = Load.Sample(state);
                (long Up, long Down)? moved = tunnel ? await TunnelStatus.TotalsAsync(cancellationToken) : null;
                return (used, moved);
            }, cancellationToken);

            if (!IsLoaded || cancellationToken.IsCancellationRequested)
                return;

            var size = Zephyron.Subscriptions.SubscriptionUsage.Size;
            StatCpu.Text = "ЦП " + EngineLoad.Cores(engines);
            StatMem.Text = "Память движков " + (engines.Count > 0 ? size(engines.Sum(e => e.Memory)) : "—");

            var now = DateTimeOffset.Now;

            if (totals is { } t && _lastTotals is { } last && t.Up >= last.Up && t.Down >= last.Down && now > last.At
                && (t.Up > last.Up || t.Down > last.Down))
            {
                double seconds = (now - last.At).TotalSeconds;
                StatDown.Text = Mbit(t.Down - last.Down, seconds);
                StatUp.Text = Mbit(t.Up - last.Up, seconds);
                SpanDown.Visibility = SpanUp.Visibility = Visibility.Visible;
            }
            else if (totals is null)
            {
                SpanDown.Visibility = SpanUp.Visibility = Visibility.Collapsed;
            }
            else if (_lastTotals is { })
            {
                SpanDown.Visibility = SpanUp.Visibility = Visibility.Collapsed;
            }

            _lastTotals = totals is { } c ? (c.Up, c.Down, now) : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            // Числа — показ, а не работа: не прочиталось — покажем в следующий раз.
        }
        finally
        {
            _readingMeters = false;
        }
    }

    private static string Mbit(long bytes, double seconds) => $"{bytes * 8 / 1_000_000.0 / seconds:0.0} Мбит/с";
}
