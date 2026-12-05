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
