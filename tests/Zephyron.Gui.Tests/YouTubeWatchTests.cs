using Xunit;
using Zephyron.Gui;
using Zephyron.Zapret;

namespace Zephyron.Gui.Tests;

/// <summary>Когда сторож YouTube меняет способ обхода.</summary>
public sealed class YouTubeWatchTests
{
    private static readonly DateTime Now = new(2026, 11, 15, 20, 0, 0, DateTimeKind.Utc);

    /// <summary>08.12: «наше приветствие отвергнуто» у одной пробы из четырёх давало 16 перезапусков за сутки.</summary>
    [Fact]
    public void OurRejectedHelloIsNotAFailure()
    {
        static Zephyron.Proxy.TargetReport Report(Zephyron.Proxy.BlockKind kind) => new()
        {
            Host = "www.youtube.com",
            Tcp = new Zephyron.Proxy.ProbeOutcome { Ok = true },
            Tls = new Zephyron.Proxy.ProbeOutcome { Ok = false },
            Http = new Zephyron.Proxy.ProbeOutcome { Ok = false },
            Data = new Zephyron.Proxy.ProbeOutcome { Ok = false },
            Kind = kind,
        };

        Assert.True(YouTubeWatch.Opens(Report(Zephyron.Proxy.BlockKind.None)));
        Assert.True(YouTubeWatch.Opens(Report(Zephyron.Proxy.BlockKind.Handshake)));
        Assert.False(YouTubeWatch.Opens(Report(Zephyron.Proxy.BlockKind.LongHello)));
        Assert.False(YouTubeWatch.Opens(Report(Zephyron.Proxy.BlockKind.TlsDpi)));
    }

    [Fact]
    public void OneFailureIsNotEnough() =>
        Assert.False(YouTubeWatch.Due(1, Now, DateTime.MinValue, new Queue<DateTime>()));

    [Fact]
    public void TwoFailuresInARowSwitch() =>
        Assert.True(YouTubeWatch.Due(2, Now, DateTime.MinValue, new Queue<DateTime>()));

    [Fact]
    public void NoSwitchSoonAfterTheLastOne() =>
        Assert.False(YouTubeWatch.Due(2, Now, Now.AddMinutes(-2), new Queue<DateTime>()));

    [Fact]
    public void AFullRoundInHalfAnHourStopsSwitching()
    {
        var recent = new Queue<DateTime>(Enumerable.Range(1, YouTubeRecipes.Recipes.Count).Select(i => Now.AddMinutes(-i * 4)));

        Assert.False(YouTubeWatch.Due(2, Now, Now.AddMinutes(-4), recent));
        Assert.True(YouTubeWatch.Exhausted(2, Now, Now.AddMinutes(-4), recent));
    }

    [Fact]
    public void NotExhaustedWhileRecipesRemain() =>
        Assert.False(YouTubeWatch.Exhausted(2, Now, Now.AddMinutes(-4), new Queue<DateTime>([Now.AddMinutes(-4)])));

    [Fact]
    public void OldSwitchesAreForgotten()
    {
        var old = new Queue<DateTime>(Enumerable.Range(1, YouTubeRecipes.Recipes.Count).Select(i => Now.AddMinutes(-40 - i)));

        Assert.True(YouTubeWatch.Due(2, Now, Now.AddMinutes(-41), old));
        Assert.Empty(old);
    }
}
