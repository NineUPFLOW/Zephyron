using Zephyron.Core;
using Zephyron.Proxy;
using Zephyron.Subscriptions;

namespace Zephyron.Gui;

/// <summary>
/// Сторож WARP: встроенный WARP перестал отвечать — следующий способ подключения (<see cref="Warp.Ways"/>)
/// и перезапуск одного движка aether.
/// </summary>
/// <remarks>
/// <para>
/// Отчёт 13.12: провайдер резал узел HTTP/2 по умолчанию, WARP молчал минутами, а с ним — всё, что шло
/// через VPN. Сторож выхода (надзор) меряет WARP каждые полминуты и пишет промахи в
/// <see cref="ServerHealthCache"/>; здесь только решается, когда сменить способ.
/// </para>
/// <para>
/// Смена — после трёх промахов подряд, случившихся уже на нынешнем способе, не чаще раза в три минуты
/// и не больше круга способов за полчаса: если не помог ни один, крутить дальше бессмысленно.
/// Исполняется запиской (<see cref="AetherRestartNote"/>) — перезапускается один движок aether,
/// со сменой способа перестраивается только он. Только встроенный WARP: свой файл WireGuard
/// способов не имеет.
/// </para>
/// </remarks>
internal static class WarpWatch
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Gap = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(30);

    /// <summary>Промахов подряд на одном способе до смены.</summary>
    internal const int Misses = 3;

    private static bool _started;
    private static bool _switched;
    private static DateTimeOffset _lastSwitch = DateTimeOffset.MinValue;
    private static readonly Queue<DateTimeOffset> Switches = new();

    public static void Start()
    {
        if (_started)
            return;

        _started = true;
        _ = Task.Run(RunAsync);
    }

    private static async Task RunAsync()
    {
        while (true)
        {
            await Task.Delay(Every).ConfigureAwait(false);

            try
            {
                Round();
            }
            catch (Exception ex)
            {
                Journal.Write("WARP", "сторож WARP не смог проверить: " + ex.GetBaseException().Message);
            }
        }
    }

    private static void Round()
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        if (!EngineControl.IsRunning || !settings.WarpEnabled || !settings.NeedsProxy || Warp.FileServer() is not null)
            return;

        var health = ServerHealthCache.Load().Find(Warp.MasqueTag);

        if (health is null)
            return;

        if (health.Success)
        {
            if (_switched)
                Journal.Write("WARP", $"WARP снова отвечает — способ подключения {Warp.ReadWay() + 1} из {Warp.Ways.Count} ({Warp.DescribeWay(Warp.ReadWay())}).");

            _switched = false;
            return;
        }

        if (!Due(health, DateTimeOffset.Now, _lastSwitch, Switches) || !PhysicalNetwork.Up())
            return;

        int next = Warp.NextWay(Warp.ReadWay(), settings.AetherCarrierMode);
        Warp.WriteWay(next);

        _lastSwitch = DateTimeOffset.Now;
        Switches.Enqueue(_lastSwitch);
        _switched = true;

        Journal.Write("WARP", $"WARP не отвечает ({health.Failures} проверок подряд) — пробую другой способ подключения: "
            + $"{next + 1} из {Warp.Ways.Count} ({Warp.DescribeWay(next)}).");

        // Перезапускается один движок aether — запиской надзору: туннель sing-box
        // и десинк живут своей жизнью, и их соединения рвать незачем. Прежде
        // перезапускались все движки разом — отчёт 13.12 и был про цену этого.
        if (App.Exiting || !EngineControl.IsRunning)
            return;

        AetherRestartNote.Write($"WARP не отвечал ({health.Failures} проверок подряд) — способ {Warp.DescribeWay(next)}");
    }

    /// <summary>
    /// Пора ли менять способ: <see cref="Misses"/> промахов подряд, и все — после прошлой смены
    /// (проверка после неё и столько же промахов позади), пауза <see cref="Gap"/> и не больше круга за полчаса.
    /// </summary>
    internal static bool Due(ServerHealth health, DateTimeOffset now, DateTimeOffset lastSwitch, Queue<DateTimeOffset> switches)
    {
        while (switches.Count > 0 && now - switches.Peek() > Window)
            switches.Dequeue();

        if (health.Success || health.Failures < Misses || now - lastSwitch < Gap || switches.Count >= Warp.Ways.Count)
            return false;

        // Промахи, накопленные прежним способом, новому не в счёт.
        var recent = health.RecentAt.Count >= Misses ? health.RecentAt[^Misses] : health.CheckedAt;
        return recent > lastSwitch;
    }
}
