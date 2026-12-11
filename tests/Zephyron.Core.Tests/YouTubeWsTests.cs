using Zephyron.Zapret;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>YouTube WS (11.12): профиль окна для googlevideo раньше секций пресета, точечное окно рядом не ставится.</summary>
public sealed class YouTubeWsTests
{
    private static ZapretPreset Preset() => new PresetReader().Load(
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "presets", "Zephyron Adaptive.txt"));

    [Fact]
    public void Profile_goes_before_preset_sections_and_replaces_the_point_window()
    {
        var arguments = WinwsCommandLine.Build(Preset(), videoWindow: true, youTubeWs: "ws-disorder2").ToList();

        int ws = arguments.IndexOf("--name=Zephyron: YouTube WS");
        int first = arguments.FindIndex(a => a.StartsWith("--name=", StringComparison.Ordinal) && a != "--name=Zephyron: YouTube WS");

        Assert.True(ws >= 0 && ws < first);
        Assert.Contains("--lua-desync=wssize:wsize=1:scale=1", arguments);
        Assert.Contains("--lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero", arguments);
        Assert.Contains("--lua-init=@lua/zy-wssize-retry.lua", arguments);
        Assert.Contains("--wf-tcp-empty=1", arguments);
        Assert.DoesNotContain($"--lua-init=@lua/{VideoWindow.Module}", arguments);
    }

    [Fact]
    public void Off_or_unknown_mode_changes_nothing()
    {
        var plain = WinwsCommandLine.Build(Preset(), videoWindow: true).ToList();

        Assert.Equal(plain, WinwsCommandLine.Build(Preset(), videoWindow: true, youTubeWs: "что-то").ToList());
        Assert.Contains($"--lua-init=@lua/{VideoWindow.Module}", plain);
    }

    [Fact]
    public void Fake_mode_brings_its_blob()
    {
        var arguments = WinwsCommandLine.Build(Preset(), youTubeWs: "ws-fake").ToList();

        Assert.Contains("--blob=zy_ws_zero:0x00000000", arguments);
        Assert.Contains(arguments, a => a.StartsWith("--lua-desync=fake:blob=zy_ws_zero", StringComparison.Ordinal));
    }
}
