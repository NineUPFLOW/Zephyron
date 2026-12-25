using Zephyron.Proxy;
using Zephyron.Subscriptions;
using Xunit;

namespace Zephyron.Gui.Tests;

/// <summary>Сторож WARP меняет способ подключения только по промахам нынешнего способа (отчёт 13.12).</summary>
public sealed class WarpWatchTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 22, 0, 0, TimeSpan.FromHours(3));

    private static ServerHealth Misses(int count, TimeSpan every) => new()
    {
        Tag = Warp.MasqueTag,
        Success = false,
        CheckedAt = Now,
        Failures = count,
        Recent = Enumerable.Repeat(false, count).ToList(),
        RecentAt = Enumerable.Range(0, count).Select(i => Now - every * (count - 1 - i)).ToList(),
    };

    [Fact]
    public void StaleOrIncompleteHistoryCannotRestartTheTunnel()
    {
        var h = Misses(3, TimeSpan.FromSeconds(30));
        Assert.False(WarpWatch.Due(h, Now.AddHours(1), default, new()));
        Assert.False(WarpWatch.Due(h, Now, default, new(), Now.AddSeconds(-45)));
        Assert.False(WarpWatch.Due(h, Now, default, new(), intervalSeconds: 0));
        Assert.False(WarpWatch.Due(h with { RecentAt = [Now] }, Now, default, new()));
        Assert.False(WarpWatch.Due(h with { RecentAt = [Now, Now, Now] }, Now, default, new()));
        Assert.False(WarpWatch.Due(h with { Recent = [false, true, false] }, Now, default, new()));
        Assert.True(WarpWatch.Due(Misses(3, TimeSpan.FromMinutes(5)), Now, default, new(), intervalSeconds: 300));
    }

    [Fact]
    public void Three_misses_in_a_row_switch() =>
        Assert.True(WarpWatch.Due(Misses(3, TimeSpan.FromSeconds(30)), Now, DateTimeOffset.MinValue, new Queue<DateTimeOffset>()));

    [Fact]
    public void Two_misses_are_not_enough() =>
        Assert.False(WarpWatch.Due(Misses(2, TimeSpan.FromSeconds(30)), Now, DateTimeOffset.MinValue, new Queue<DateTimeOffset>()));

    [Fact]
    public void An_answer_never_switches() =>
        Assert.False(WarpWatch.Due(Misses(3, TimeSpan.FromSeconds(30)) with { Success = true, Failures = 0 }, Now, DateTimeOffset.MinValue, new Queue<DateTimeOffset>()));

    /// <summary>Девять промахов накопил прежний способ — новому нужны свои три.</summary>
    [Fact]
    public void Misses_of_the_previous_way_do_not_count()
    {
        var health = Misses(9, TimeSpan.FromMinutes(1));
        var lastSwitch = Now.AddMinutes(-4);

        // После смены прошло 4 минуты, промахов на новом способе — четыре (−3…0 мин): пора.
        Assert.True(WarpWatch.Due(health, Now, lastSwitch, new Queue<DateTimeOffset>([lastSwitch])));

        // Проверки раз в две минуты, смена 3,5 минуты назад: на новом способе только два промаха.
        Assert.False(WarpWatch.Due(Misses(9, TimeSpan.FromMinutes(2)), Now, Now.AddMinutes(-3.5), new Queue<DateTimeOffset>()));

        // Пауза после смены не вышла.
        Assert.False(WarpWatch.Due(health, Now, Now.AddSeconds(-90), new Queue<DateTimeOffset>()));
    }

    [Fact]
    public void A_full_round_in_half_an_hour_stops_switching()
    {
        var round = new Queue<DateTimeOffset>(Enumerable.Range(1, Warp.Ways.Count).Select(i => Now.AddMinutes(-4 * i - 4)));

        Assert.False(WarpWatch.Due(Misses(5, TimeSpan.FromSeconds(30)), Now, Now.AddMinutes(-8), round));
    }
}
