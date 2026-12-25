using Zephyron.Core;
using Zephyron.Proxy;
using Zephyron.Subscriptions;

namespace Zephyron.Gui;

/// <summary>
/// Сторож WARP: встроенный WARP перестал отвечать — следующий способ подключения (<see cref="Warp.Ways"/>)
/// и перезапуск движков.
/// </summary>
/// <remarks>
/// <para>
/// Отчёт 13.12: провайдер резал узел HTTP/2 по умолчанию, WARP молчал минутами, а с ним — всё, что шло
/// через VPN. Сторож выхода (надзор) меряет WARP каждые полминуты и пишет промахи в
/// <see cref="ServerHealthCache"/>; здесь только решается, когда сменить способ.
/// </para>
/// <para>
/// Смена — после трёх промахов подряд, случившихся уже на нынешнем способе, не чаще раза в три минуты
/// и не больше круга способов за полчаса: если не помог ни один, крутить дальше бессмысленно,
/// а каждый перезапуск рвёт соединения. Только встроенный WARP: свой файл WireGuard способов не имеет.
/// </para>
/// </remarks>
internal static class WarpWatch
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Gap = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(30);

    /// <summary>Промахов подряд на одном способе до смены.</summary>
    internal const int Misses = 3;

    private static DateTimeOffset _sessionStart;
    private static bool _started;
    private static bool _switched;
    private static DateTimeOffset _lastSwitch = DateTimeOffset.MinValue;
    private static readonly Queue<DateTimeOffset> Switches = new();

    public static void Start()
    {
        if (_started)
            return;

        _started = true;
        _sessionStart = DateTimeOffset.UtcNow;
        _ = Task.Run(RunAsync);
    }

    private static async Task RunAsync()
    {
        while (true)
        {
            await Task.Delay(Every).ConfigureAwait(false);

            try
            {
                await RoundAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Journal.Write("WARP", "сторож WARP не смог проверить: " + ex.GetBaseException().Message);
            }
        }
    }

    private static async Task RoundAsync()
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        if (App.Exiting || !EngineControl.IsRunning || settings.ExitCheckSeconds <= 0 || !settings.WarpEnabled || !settings.NeedsProxy || Warp.FileServer() is not null)
            return;

        var health = ServerHealthCache.Load().Find(Warp.MasqueTag);

        if (health is null || health.CheckedAt <= _sessionStart)
            return;

        if (health.Success)
        {
            if (_switched)
                Journal.Write("WARP", $"WARP снова отвечает — способ подключения {Warp.ReadWay() + 1} из {Warp.Ways.Count} ({Warp.DescribeWay(Warp.ReadWay())}).");

            _switched = false;
            return;
        }

        if (!Due(health, DateTimeOffset.UtcNow, _lastSwitch, Switches, _sessionStart, settings.ExitCheckSeconds) || !PhysicalNetwork.Up())
            return;

        int next = (Warp.ReadWay() + 1) % Warp.Ways.Count;
        if (App.Exiting || !EngineControl.IsRunning)
            return;

        Warp.WriteWay(next);

        _lastSwitch = DateTimeOffset.Now;
        Switches.Enqueue(_lastSwitch);
        _switched = true;

        Journal.Write("WARP", $"WARP не отвечает ({health.Failures} проверок подряд) — пробую другой способ подключения: "
            + $"{next + 1} из {Warp.Ways.Count} ({Warp.DescribeWay(next)}).");

        if (App.Exiting || !EngineControl.IsRunning)
            return;

        var outcome = await EngineControl.RestartAsync("WARP: смена способа подключения", CancellationToken.None).ConfigureAwait(false);

        if (!outcome.Ok)
            TrayIcon.Current?.Notify("Zephyron", outcome.Message, link: null);
    }

    /// <summary>
    /// Пора ли менять способ: <see cref="Misses"/> промахов подряд, и все — после прошлой смены
    /// (проверка после неё и столько же промахов позади), пауза <see cref="Gap"/> и не больше круга за полчаса.
    /// </summary>
    internal static bool Due(ServerHealth health, DateTimeOffset now, DateTimeOffset lastSwitch, Queue<DateTimeOffset> switches,
        DateTimeOffset sessionStart = default, int intervalSeconds = 30)
    {
        while (switches.Count > 0 && now - switches.Peek() > Window)
            switches.Dequeue();

        if (health.Success || health.Failures < Misses || now - lastSwitch < Gap || switches.Count >= Warp.Ways.Count)
            return false;

        // Промахи, накопленные прежним способом, новому не в счёт.
        if (intervalSeconds <= 0 || health.RecentAt.Count < Misses || health.Recent.Count < Misses
            || health.RecentAt[^1] != health.CheckedAt || health.CheckedAt > now)
            return false;

        var freshness = TimeSpan.FromSeconds(Math.Max(180, 2L * intervalSeconds + 60));
        var later = now;
        for (int i = 1; i <= Misses; i++)
        {
            var at = health.RecentAt[^i];
            if (health.Recent[^i] || at <= sessionStart || at <= lastSwitch
                || (i > 1 && at >= later) || later - at > freshness)
                return false;
            later = at;
        }
        return true;
    }
}
