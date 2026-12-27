using Zephyron.Gui.Views;
using Xunit;

namespace Zephyron.Gui.Tests;

/// <summary>Журнал без стены одинаковых ошибок и служебного шума.</summary>
public sealed class LogTidyTests
{
    [Fact]
    public void RepeatsFoldAndNoiseGoes()
    {
        var (lines, hidden) = LogView.Tidy(
        [
            "ERROR[0727] [2215930570 5.0s] connection: open connection to 149.154.167.220:443 using outbound/direct[direct]: dial tcp 149.154.167.220:443: i/o timeout",
            "ERROR[0728] [1004796521 5.0s] connection: open connection to 149.154.167.221:443 using outbound/direct[direct]: dial tcp 149.154.167.221:443: i/o timeout",
            "ERROR[0729] [99 0.1s] connection: connection download closed: close tcp 1.2.3.4:5->6.7.8.9:443: endpoint not connected",
            "INFO[0730] router: started",
        ]);

        Assert.Equal(2, lines.Count);
        Assert.EndsWith("(×2 подряд)", lines[0]);
        Assert.Equal("INFO[0730] router: started", lines[1]);
        Assert.Equal(2, hidden);
    }

    [Theory]
    [InlineData("+0300 2026-12-02 00:09:00 ERROR connection: x", "02.12 00:09:00 ERROR connection: x")]
    [InlineData("2026-12-01 22:47:58 tg-ws-proxy: запуск", "01.12 22:47:58 tg-ws-proxy: запуск")]
    [InlineData("LUA v5.1 LuaJIT", "LUA v5.1 LuaJIT")]
    public void EveryJournalShowsOneDateForm(string line, string expected) =>
        Assert.Equal(expected, LogView.Stamp(line));

    [Fact]
    public void UtcTimeBecomesLocal()
    {
        var utc = new DateTime(2026, 12, 1, 21, 7, 53, DateTimeKind.Utc);
        var expected = utc.ToLocalTime().ToString("dd.MM HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + "  INFO proxy";

        Assert.Equal(expected, LogView.Stamp("2026-12-01T21:07:53.366890Z  INFO proxy"));
    }

    [Theory]
    [InlineData("sing-box: работает, PID 308", "Туннель: работает")]
    [InlineData("tg-ws-proxy: запуск", "TG Proxy: запуск")]
    [InlineData("dnscrypt: работает, PID 14636", "DNS: работает")]
    [InlineData("автозапуск: движки подняты с попытки 1", "Автозапуск: движки подняты с попытки 1")]
    public void EventsReadAsPeopleSpeak(string line, string expected) =>
        Assert.Equal(expected, RecentEvents.Human(line));

    [Fact]
    public void Hosts_events_use_user_facing_words()
    {
        Assert.Equal("Файл hosts: сайт не открылся по закреплённому адресу — адрес не отвечает",
            RecentEvents.Human("пин: не открывается через пин — адрес не отвечает"));
    }

    [Theory]
    [InlineData("2026-12-02", "14:05:01", "14:05")]
    [InlineData("2026-12-01", "14:05:01", "вчера 14:05")]
    [InlineData("2026-11-28", "14:05:01", "28.11 14:05")]
    [InlineData("", "14:05:01", "14:05")]
    public void OlderEventsCarryTheirDay(string date, string time, string expected) =>
        Assert.Equal(expected, RecentEvents.When(date, time, new DateTime(2026, 12, 2)));
}
