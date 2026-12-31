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

    /// <summary>Отчёт 13.12: «резолвер даёт нерабочий адрес» сменил способ, хотя способ тут ни при чём.</summary>
    [Theory]
    [InlineData(Zephyron.Proxy.BlockKind.TlsDpi, true)]
    [InlineData(Zephyron.Proxy.BlockKind.Stall, true)]
    [InlineData(Zephyron.Proxy.BlockKind.LongHello, true)]
    [InlineData(Zephyron.Proxy.BlockKind.Dns, false)]
    [InlineData(Zephyron.Proxy.BlockKind.TunnelFailed, false)]
    [InlineData(Zephyron.Proxy.BlockKind.HttpsPort, false)]
    [InlineData(Zephyron.Proxy.BlockKind.Full, false)]
    public void Only_dpi_failures_change_the_recipe(Zephyron.Proxy.BlockKind kind, bool fixable) =>
        Assert.Equal(fixable, YouTubeWatch.Fixable(new Zephyron.Proxy.TargetReport
        {
            Host = "www.youtube.com",
            Tcp = new Zephyron.Proxy.ProbeOutcome { Ok = true },
            Tls = new Zephyron.Proxy.ProbeOutcome { Ok = false },
            Http = new Zephyron.Proxy.ProbeOutcome { Ok = false },
            Data = new Zephyron.Proxy.ProbeOutcome { Ok = false },
            Kind = kind,
        }));

    /// <summary>Видео не идёт при открытой странице — ступени YouTube WS по очереди, после последней — рецепт.</summary>
    [Fact]
    public void Youtube_ws_steps_up_one_mode_at_a_time()
    {
        Assert.Equal(YouTubeWs.Modes[0].Key, YouTubeWatch.NextWs(null));
        Assert.Equal(YouTubeWs.Modes[1].Key, YouTubeWatch.NextWs(YouTubeWs.Modes[0].Key));
        Assert.Null(YouTubeWatch.NextWs(YouTubeWs.Modes[^1].Key));
    }

    [Theory]
    [InlineData("ws-fake", 1, false)]
    [InlineData("ws-fake", 2, false)]
    [InlineData("ws-fake", 3, true)]
    [InlineData("ws-disorder", 2, false)]
    [InlineData(null, 2, false)]
    [InlineData("ws-fake", 0, false)]
    public void Confirmed_video_stall_disables_only_an_enabled_ws(string? mode, int refusedNodes, bool expected) =>
        Assert.Equal(expected, YouTubeWatch.ShouldDisableWsAfterVideoStall(mode, refusedNodes));

    [Fact]
    public void A_longer_round_allows_more_switches()
    {
        var recent = new Queue<DateTime>(Enumerable.Range(1, YouTubeRecipes.Recipes.Count).Select(i => Now.AddMinutes(-i * 3 - 1)));

        Assert.False(YouTubeWatch.Due(2, Now, Now.AddMinutes(-4), new Queue<DateTime>(recent)));
        Assert.True(YouTubeWatch.Due(2, Now, Now.AddMinutes(-4), new Queue<DateTime>(recent), YouTubeRecipes.Recipes.Count + 1));
    }
}
