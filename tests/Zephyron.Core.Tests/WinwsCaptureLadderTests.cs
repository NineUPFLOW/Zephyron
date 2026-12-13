using System.Reflection;
using Zephyron.Supervisor;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>
/// Отказ WinDivert на фильтре (код 87) не повторяется пять раз подряд: каждый следующий запуск
/// берёт перехват попроще (аудит 05.12).
/// </summary>
public sealed class WinwsCaptureLadderTests
{
    private static void See(WinwsService service, string line) =>
        typeof(WinwsService).GetMethod("Observe", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(service, [line]);

    private static WinwsService Service() => new("winws2.exe", ["full"], ".")
    {
        Fallbacks = [["fewer"], ["no-tunnel"], ["bare"]],
    };

    [Fact]
    public void A_rejected_filter_steps_down_one_rung_per_start()
    {
        var service = Service();

        Assert.Equal(["full"], service.NextArguments());

        See(service, "windivert: error opening filter: The parameter is incorrect.");
        Assert.Equal(["fewer"], service.NextArguments());

        See(service, "windivert: error opening filter: The parameter is incorrect.");
        Assert.Equal(["no-tunnel"], service.NextArguments());

        See(service, "windivert: error opening filter: The parameter is incorrect.");
        Assert.Equal(["bare"], service.NextArguments());

        // Ступеней больше нет — остаётся последняя.
        See(service, "windivert: error opening filter: The parameter is incorrect.");
        Assert.Equal(["bare"], service.NextArguments());
    }

    /// <summary>06.12: драйвер выгружался (код 1058), а строка та же «error opening filter» — три ступени зря.</summary>
    [Fact]
    public void A_driver_still_unloading_keeps_the_full_capture()
    {
        var service = Service();
        service.NextArguments();

        See(service, "windivert: error opening filter: The service cannot be started, either because it is disabled or because it has no enabled devices associated with it.");
        typeof(WinwsService).GetMethod("OnExitedOnStart", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(service, [1058]);

        Assert.Equal(["full"], service.NextArguments());
        Assert.True(WinwsService.LowersStep(87));
        Assert.False(WinwsService.LowersStep(1058));
        Assert.NotNull(Zephyron.Zapret.WinDivertDriver.Explain(1058));
    }

    [Fact]
    public void Stuck_windows_filters_ask_for_a_driver_reset_once()
    {
        Assert.True(WinwsService.FiltersStuck(unchecked((int)0x8032000A)));
        Assert.True(WinwsService.FiltersStuck(unchecked((int)0x80320009)));
        Assert.False(WinwsService.FiltersStuck(87));
        Assert.False(WinwsService.FiltersStuck(1));

        var service = Service();
        var exited = typeof(WinwsService).GetMethod("OnExitedOnStart", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var pending = typeof(WinwsService).GetField("_resetDriverBeforeStart", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var done = typeof(WinwsService).GetField("_driverReset", BindingFlags.Instance | BindingFlags.NonPublic)!;

        exited.Invoke(service, [unchecked((int)0x8032000A)]);
        Assert.True((bool)pending.GetValue(service)!);

        // Сброс уже был — второй раз драйвер не трогается.
        pending.SetValue(service, false);
        done.SetValue(service, true);
        exited.Invoke(service, [unchecked((int)0x8032000A)]);
        Assert.False((bool)pending.GetValue(service)!);
    }

    [Fact]
    public void Other_failures_keep_the_full_capture()
    {
        var service = Service();
        service.NextArguments();

        See(service, "windivert: error opening device: Access is denied.");
        Assert.Equal(["full"], service.NextArguments());
        Assert.Equal(0, service.CaptureStep);
    }
}
