using System.Net;
using Zephyron.Supervisor;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>Подбор пресета под сеть (11.12): адреса, вердикт обрыва, порядок пресетов, DNS.</summary>
public sealed class PresetSurveyTests
{
    [Fact]
    public void Builtin_targets_cover_video_cdn_and_voice_edges()
    {
        Assert.Contains(PresetSurvey.Builtin, t => t.Host == "manifest.googlevideo.com");
        Assert.Contains(PresetSurvey.Builtin, t => t.Host == "voice.discord.gg");
        Assert.Contains(PresetSurvey.Builtin, t => t.Host == "media.discordapp.net");
    }

    [Fact]
    public void Recent_video_nodes_replace_redirector_targets()
    {
        var targets = PresetSurvey.WithVideoNodes(
            [new PickTarget("YouTube", "www.youtube.com"),
             new PickTarget("YouTube", "redirector.googlevideo.com", "видео-сервер (googlevideo)"),
             new PickTarget("YouTube", "manifest.googlevideo.com", "манифест видео")],
            ["redirector.googlevideo.com", "rr2---sn-abc-12.googlevideo.com" ]);

        Assert.Contains(targets, t => t.Host == "rr2---sn-abc-12.googlevideo.com" && t.Title == "видеопоток YouTube");
        Assert.DoesNotContain(targets, t => t.Host == "redirector.googlevideo.com");
        Assert.DoesNotContain(targets, t => t.Host == "manifest.googlevideo.com");
        Assert.Contains(targets, t => t.Host == "www.youtube.com");
    }

    [Fact]
    public void Own_sites_join_once_and_skip_services_already_checked()
    {
        var targets = PresetSurvey.Targets(["www.youtube.com", "music.youtube.com", "rr3.googlevideo.com", "rutracker.org",
            "*.rutracker.org", "soundcloud.com", "1.2.3.4", "notion.so"]);

        var mine = targets.Where(t => t.Group == PresetSurvey.MineGroup).Select(t => t.Host).ToList();

        Assert.Equal(["rutracker.org", "soundcloud.com", "notion.so"], mine);
        Assert.Equal(PresetSurvey.Builtin.Count + 3, targets.Count);
    }

    [Fact]
    public void Own_sites_are_capped()
    {
        var many = Enumerable.Range(0, 30).Select(i => $"site{i}.example{i}.org");
        Assert.Equal(PresetSurvey.MineLimit, PresetSurvey.Targets(many).Count(t => t.Group == PresetSurvey.MineGroup));
    }

    [Theory]
    [InlineData(30 * 1024, true, PickMark.Ok)]
    [InlineData(18 * 1024, true, PickMark.Ok)]
    [InlineData(5 * 1024, true, PickMark.Skip)]
    [InlineData(17 * 1024, false, PickMark.Fail)]
    [InlineData(0, false, PickMark.Fail)]
    public void Cut_verdict(int total, bool completed, PickMark expected)
    {
        Assert.Equal(expected, PresetSurvey.CutVerdict(total, completed, opened: true, TimeSpan.FromSeconds(0.5)).Mark);
    }

    [Fact]
    public void A_stall_near_sixteen_kilobytes_is_named_a_cut()
    {
        var check = PresetSurvey.CutVerdict(16 * 1024 + 300, completed: false, opened: true, TimeSpan.FromSeconds(4));

        Assert.Equal("обрыв на 16 КБ", check.Note);
    }

    [Fact]
    public void Best_preset_has_more_points_then_fewer_failures()
    {
        static PickCheck Ok() => new(PickMark.Ok, TimeSpan.FromMilliseconds(300));
        static PickCheck Bad() => new(PickMark.Fail, TimeSpan.Zero, "соединение сброшено");
        var target = new PickTarget("YouTube", "www.youtube.com");

        var good = new PickResult("A", [new PickRow(target, Ok(), Ok(), Ok(), Ok())]);
        var cut = new PickResult("B", [new PickRow(target, Ok(), Ok(), Ok(), Bad())]);
        var broken = new PickResult("C", [], "winws2 не поднялся");

        var ranked = PresetSurvey.Rank([broken, cut, good]).Select(r => r.Preset).ToList();

        Assert.Equal(["A", "B", "C"], ranked);
        Assert.Equal(3.5, good.Points);
        Assert.Equal(2.5, cut.Points);
        Assert.Equal(4, cut.Counted);
    }

    [Fact]
    public void Skipped_checks_do_not_count()
    {
        var row = new PickRow(new PickTarget("Discord", "gateway.discord.gg"),
            PickCheck.Skipped("порт 80 закрыт"), new(PickMark.Ok, TimeSpan.Zero), new(PickMark.Slow, TimeSpan.FromSeconds(2)),
            PickCheck.Skipped("страница меньше 16 КБ"));

        var result = new PickResult("A", [row]);

        Assert.Equal(2, result.Counted);
        Assert.Equal(1.25, result.Points);
        Assert.Equal(2, result.Possible);
    }

    [Fact]
    public void Summary_names_the_cut_first()
    {
        var target = new PickTarget("YouTube", "redirector.googlevideo.com", "видео-сервер (googlevideo)");
        var ok = new PickCheck(PickMark.Ok, TimeSpan.FromMilliseconds(200));
        var result = new PickResult("A", [new PickRow(target, ok, ok, ok, new PickCheck(PickMark.Fail, TimeSpan.Zero, "обрыв на 16 КБ"))]);

        Assert.Equal("видео-сервер (googlevideo): обрыв на 16 КБ", PresetSurvey.Summary(result));
    }

    [Fact]
    public void Without_addresses_nothing_is_measured_and_summary_says_so()
    {
        var target = new PickTarget("YouTube", "www.youtube.com");
        var skipped = PickCheck.Skipped("имя не нашлось");
        var result = new PickResult("A", [new PickRow(target, skipped, skipped, skipped, skipped)]);

        Assert.False(result.Measured);
        Assert.Equal(0, result.Counted);
        Assert.Equal("нечего измерять: адреса не нашлись", PresetSurvey.Summary(result));

        // Так выглядит настоящий прогон: адресов нет у всех, каждый адрес — провал, а Common()
        // переводит провал, случившийся у всех, в «вне счёта». Без Measured карточка показала бы
        // «0 %, всё открылось · ответ 0,00 с» (отчёт 30.12).
        var failed = new PickCheck(PickMark.Fail, TimeSpan.Zero, "имя не нашлось");
        var common = PresetSurvey.Common([
            new PickResult("A", [new PickRow(target, failed, failed, failed, failed)]),
            new PickResult("B", [new PickRow(target, failed, failed, failed, failed)])]);

        Assert.All(common, r => Assert.False(r.Measured));
        Assert.Equal("нечего измерять: адреса не нашлись", PresetSurvey.Summary(common[0]));
    }

    [Fact]
    public void Dns_answer_is_read_with_compressed_names()
    {
        var query = Zephyron.Proxy.DnsWire.Query("discord.com", Zephyron.Proxy.DnsWire.TypeA);

        // Ответ: заголовок с одним вопросом и двумя ответами A, имена — указателем на вопрос.
        var answer = new List<byte>(query);
        answer[2] = 0x81;
        answer[3] = 0x80;
        answer[7] = 2;

        foreach (var ip in new byte[][] { [162, 159, 128, 233], [162, 159, 137, 232] })
            answer.AddRange([0xC0, 0x0C, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4, .. ip]);

        var found = ChosenDns.Addresses(answer.ToArray());

        Assert.Equal([IPAddress.Parse("162.159.128.233"), IPAddress.Parse("162.159.137.232")], found);
    }

    [Fact]
    public void Dns_error_or_broken_answer_gives_nothing()
    {
        var refused = Zephyron.Proxy.DnsWire.Query("x.com", Zephyron.Proxy.DnsWire.TypeA);
        refused[3] = 0x83;

        Assert.Empty(ChosenDns.Addresses(refused));
        Assert.Empty(ChosenDns.Addresses([1, 2, 3]));
    }

    [Fact]
    public void Stub_answers_are_marked_as_substitution()
    {
        Assert.True(ChosenDns.IsStub(IPAddress.Parse("0.0.0.0")));
        Assert.True(ChosenDns.IsStub(IPAddress.Parse("127.0.0.1")));
        Assert.False(ChosenDns.IsStub(IPAddress.Parse("142.250.74.110")));
    }

    [Fact]
    public void Browser_protocols_outweigh_old_ones()
    {
        var target = new PickTarget("YouTube", "www.youtube.com");
        var ok = new PickCheck(PickMark.Ok, TimeSpan.FromMilliseconds(300));
        var bad = new PickCheck(PickMark.Fail, TimeSpan.Zero, "не дождались ответа");

        // Как у владельца 11.12: по TLS 1.3 открывается, по HTTP и TLS 1.2 — нет.
        var oldFails = new PickResult("old", [new PickRow(target, bad, bad, ok, ok)]);
        var newFails = new PickResult("new", [new PickRow(target, ok, ok, bad, ok)]);

        Assert.Equal("old", PresetSurvey.Rank([newFails, oldFails])[0].Preset);
        Assert.StartsWith("только по HTTP и TLS 1.2", PresetSurvey.Summary(oldFails));
        Assert.StartsWith("не открываются", PresetSurvey.Summary(newFails));
    }

    [Theory]
    [InlineData("HTTP/1.1 301 Moved Permanently\r\nLocation: /forum/index.php\r\n\r\n", "/forum/index.php")]
    [InlineData("HTTP/1.1 302 Found\r\nlocation: https://rutracker.org/forum/\r\n\r\n", "/forum/")]
    [InlineData("HTTP/1.1 301 Moved\r\nLocation: https://www.notion.com/\r\n\r\n", null)]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: 5\r\n\r\n", null)]
    [InlineData("HTTP/1.1 301 Moved\r\nLocation: //evil.example/\r\n\r\n", null)]
    public void Redirects_are_followed_only_on_the_same_name(string head, string? expected)
    {
        Assert.Equal(expected, PresetSurvey.Redirect(head, "rutracker.org"));
    }

    [Fact]
    public void Failures_on_every_preset_leave_the_score()
    {
        var instagram = new PickTarget("Сервисы", "www.instagram.com");
        var discord = new PickTarget("Discord", "discord.com");
        var ok = new PickCheck(PickMark.Ok, TimeSpan.FromMilliseconds(300));
        var bad = new PickCheck(PickMark.Fail, TimeSpan.Zero, "не дождались ответа");

        var a = new PickResult("A", [new PickRow(instagram, bad, bad, bad, bad), new PickRow(discord, ok, ok, ok, ok)]);
        var b = new PickResult("B", [new PickRow(instagram, bad, bad, bad, bad), new PickRow(discord, ok, ok, ok, bad)]);

        var common = PresetSurvey.Common([a, b]);

        Assert.All(common.SelectMany(r => r.Rows.Where(x => x.Target == instagram)).SelectMany(x => x.Checks),
            c => Assert.Equal(PresetSurvey.Nowhere, c.Note));
        Assert.Equal(1.0, common[0].Share);
        Assert.Equal(PickMark.Fail, common[1].Rows[1].Cut.Mark);
        Assert.Equal("A", PresetSurvey.Rank(common)[0].Preset);
    }

    [Fact]
    public void One_preset_alone_keeps_its_failures()
    {
        var bad = new PickCheck(PickMark.Fail, TimeSpan.Zero, "нет соединения");
        var only = new PickResult("A", [new PickRow(new PickTarget("Сервисы", "web.telegram.org"), bad, bad, bad, bad)]);

        Assert.Equal(PickMark.Fail, PresetSurvey.Common([only])[0].Rows[0].Http.Mark);
    }

    [Fact]
    public void Sites_through_vpn_are_not_checked()
    {
        // Владелец 11.12: Discord у человека через VPN — пресет его не касается.
        var targets = PresetSurvey.Targets([], desync: host => !host.Contains("discord"));

        Assert.DoesNotContain(targets, t => t.Host.Contains("discord"));
        Assert.Contains(targets, t => t.Host == "www.youtube.com");
    }
}
