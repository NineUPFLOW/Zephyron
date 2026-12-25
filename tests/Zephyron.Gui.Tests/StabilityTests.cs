using System.Windows;
using System.Windows.Media;
using Xunit;
using Zephyron.Gui.Views;
using Zephyron.Supervisor;

namespace Zephyron.Gui.Tests;

public sealed class StabilityTests
{
    private static readonly AutostartOptions Options = new()
    {
        ExecutablePath = @"C:\Apps\Zephyron.exe", WorkingDirectory = @"C:\Apps",
        UserId = "S-1-5-21-555", Arguments = "--tray"
    };
    private static readonly string Xml = AutostartTask.BuildXml(Options);
    private static StartupState Inspect(string? xml, bool enabled = true, int last = 0) =>
        Autostart.Inspect(xml, enabled, last, Options, path => path == Options.ExecutablePath);

    [Fact]
    public void TaskMustBeEnabledAndOwned()
    {
        Assert.True(Inspect(Xml).Enabled);
        Assert.False(Inspect(null).Repairable);
        Assert.False(Inspect(Xml, false).Enabled);
        Assert.False(Inspect(Xml, false).Repairable);
        Assert.False(Inspect(Xml.Replace(Options.UserId, "another")).Repairable);
        Assert.False(Inspect(Xml.Replace("Zephyron.exe", "other.exe")).Enabled);
        Assert.False(Autostart.TurnOn().Ok);
    }

    [Theory]
    [InlineData(@"C:\Apps\Zephyron.exe", @"D:\Moved\Zephyron.exe")]
    [InlineData(@"C:\Apps</WorkingDirectory>", @"C:\Old</WorkingDirectory>")]
    [InlineData("--tray", "--old")]
    [InlineData("HighestAvailable", "LeastPrivilege")]
    [InlineData("LogonTrigger", "BootTrigger")]
    public void RepairOwnedStaleTask(string before, string after)
    {
        var changed = Xml.Replace(before, after);
        var state = Inspect(changed);
        Assert.False(state.Enabled);
        Assert.True(state.Repairable);
    }

    [Fact]
    public void ResultDoesNotEraseIntent()
    {
        Assert.Empty(Inspect(Xml, last: 0x41301).Message);
        Assert.Empty(Inspect(Xml, last: 0x41303).Message);
        Assert.Contains("80070002", Inspect(Xml, last: unchecked((int)0x80070002)).Message);
    }

    [Fact]
    public void EvictionBoundsBothHitsAndMisses()
    {
        var cache = new BoundedCache<string?>(2);
        cache["a"] = null;
        cache["A"] = "new";
        cache["b"] = null;
        Assert.Equal("new", cache.GetOrAdd("a", _ => "old"));
        cache["c"] = "last";
        Assert.False(cache.ContainsKey("A"));
        Assert.True(cache.ContainsKey("B"));
    }

    [Fact]
    public async Task SharedReadDiscardsAnAnswerFromBeforeSwitch()
    {
        int count = 0;
        var first = new TaskCompletionSource<(string?, bool)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var connection = new VpnConnection(() => ++count == 1 ? first.Task : Task.FromResult<(string?, bool)>(("new", false)));
        var one = connection.ReadAsync();
        var two = connection.ReadAsync();
        Assert.Equal(1, count);
        await connection.SwitchAsync(async () =>
        {
            Assert.True(connection.Changing);
            Assert.Null((await connection.ReadAsync()).Server);
            return true;
        });
        first.SetResult(("old", false));
        Assert.Null((await one).Server);
        Assert.Null((await two).Server);
        Assert.Equal("new", (await connection.ReadAsync()).Server);
        Assert.Equal(2, count);
    }

    [Fact]
    public async Task FailedSwitchDoesNotClaimSuccess()
    {
        var connection = new VpnConnection(() => Task.FromResult<(string?, bool)>(("old", false)));
        Assert.False(await connection.SwitchAsync(() => Task.FromResult(false)));
        Assert.Equal("old", await connection.ServerAsync(default));
        Assert.False(connection.Changing);
        Assert.Equal("Переключение…", VpnConnection.Display("old", true));
        Assert.Equal("Мимо VPN", VpnConnection.Display("direct", false));
        Assert.Equal("Нет данных", VpnConnection.Display(null, false));
    }

    [Fact]
    public void DiagnosisOffersRepairRatherThanGuaranteedVpn()
    {
        var row = new CheckRow("example.org", "", Visibility.Collapsed, "", "", "", "", "",
            Brushes.Gray, "", Visibility.Collapsed, "", Visibility.Collapsed, true);
        Assert.Equal("Исправить", row.Action);
    }
}
