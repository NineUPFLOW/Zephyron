using Zephyron.Zapret;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>Малое окно для узлов видео под фильтром: профиль SYN, шаг слежения, перехват пустых пакетов.</summary>
public sealed class VideoWindowTests
{
    [Fact]
    public void SynProfileTakesGoogleBeforeProtocolIsKnown()
    {
        var profile = VideoWindow.SynProfile();

        Assert.Equal("--new", profile[0]);
        Assert.Contains("--filter-l7=unknown", profile);
        Assert.Contains(profile, a => a.StartsWith("--ipset-ip=") && a.Contains("74.125.0.0/16"));
        Assert.Equal(VideoWindow.SynStep, profile[^1]);
    }

    [Fact]
    public void WatchStepGoesFirstAndKeepsSectionPayload()
    {
        string[] section = ["--filter-tcp=443", "--hostlist=lists/googlevideo.txt", "--payload=tls_client_hello", "--lua-desync=multidisorder:pos=1"];

        Assert.Equal(
            ["--filter-tcp=443", "--hostlist=lists/googlevideo.txt", "--payload=tls_client_hello",
             "--payload=all", "--lua-desync=zy_video_window", "--payload=tls_client_hello", "--lua-desync=multidisorder:pos=1"],
            VideoWindow.Watched(section));
    }

    [Theory]
    [InlineData("--hostlist=lists/googlevideo.txt", "--filter-tcp=80,443", true)]
    [InlineData("--hostlist=lists/youtube.txt", "--filter-tcp=80,443", true)]
    [InlineData("--hostlist=lists/discord.txt", "--filter-tcp=80,443", false)]
    [InlineData("--hostlist=lists/googlevideo.txt", "--filter-udp=443", false)]
    public void VideoSectionsAreFoundByTheirLists(string list, string filter, bool video) =>
        Assert.Equal(video, VideoWindow.IsVideoSection([filter, list, "--lua-desync=pass"]));

    [Fact]
    public void SynDataSectionsByAddressSpareGoogle()
    {
        string[] discord = ["--filter-tcp=443", "--ipset=lists/ipset-discord.txt", "--lua-desync=send:repeats=3", "--lua-desync=syndata:blob=tls_google"];
        string[] byName = ["--filter-tcp=443", "--hostlist=lists/discord.txt", "--lua-desync=syndata:blob=tls_google"];

        Assert.Contains(VideoWindow.SparedFromSynData(discord), a => a.StartsWith("--ipset-exclude-ip=") && a.Contains("74.125.0.0/16"));
        Assert.Equal(byName, VideoWindow.SparedFromSynData(byName));
    }

    [Fact]
    public void EmptyAcksOnlyToGoogle()
    {
        var arguments = new List<string> { "--wf-raw-filter=(x)", "--wf-tcp-out=443" };

        Assert.True(VideoWindow.CaptureEmptyAcks(arguments));
        Assert.Equal("--wf-tcp-empty=1", arguments[0]);
        Assert.Contains(arguments, a => a.StartsWith("--wf-raw-filter=((x)) and (!tcp or tcp.Syn")
            && a.Contains("(ip.DstAddr>=74.125.0.0 and ip.DstAddr<=74.125.255.255)"));

        Assert.False(VideoWindow.CaptureEmptyAcks(["--wf-raw-filter=@file.txt"]));
    }

    [Theory]
    [InlineData("74.125.154.103", true)]
    [InlineData("173.194.18.135", true)]
    [InlineData("195.68.132.108", false)]
    public void GoogleNetworksAreKnown(string address, bool google) =>
        Assert.Equal(google, VideoWindow.IsGoogle(System.Net.IPAddress.Parse(address)));

    [Theory]
    [InlineData("74.125.0.0/16", "(ip.DstAddr>=74.125.0.0 and ip.DstAddr<=74.125.255.255)")]
    [InlineData("64.233.160.0/19", "(ip.DstAddr>=64.233.160.0 and ip.DstAddr<=64.233.191.255)")]
    [InlineData("142.250.0.0/15", "(ip.DstAddr>=142.250.0.0 and ip.DstAddr<=142.251.255.255)")]
    public void RangeCoversCidr(string cidr, string expected) => Assert.Equal(expected, VideoWindow.Range(cidr));
}

/// <summary>Окно в строке winws2 на настоящем пресете.</summary>
public sealed class VideoWindowCommandLineTests
{
    private static ZapretPreset Preset() =>
        new PresetReader().Load(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "presets", "Universal V12 Lite.txt"));

    [Fact]
    public void SynProfileFirstAndVideoSectionsWatched()
    {
        var preset = Preset();
        var arguments = WinwsCommandLine.Build(preset, videoWindow: true).ToList();

        int syn = arguments.IndexOf("--name=Zephyron: узлы видео (SYN)");
        int firstSection = arguments.FindIndex(a => a.StartsWith("--name=", StringComparison.Ordinal) && preset.Sections.Any(s => s.RawArguments.Contains(a)));

        Assert.True(syn >= 0 && syn < firstSection);
        Assert.Contains($"--lua-init=@lua/{VideoWindow.Module}", arguments);
        Assert.Contains("--wf-tcp-empty=1", arguments);
        Assert.True(arguments.Count(a => a == "--lua-desync=zy_video_window") >= 2);
        Assert.Contains(arguments, a => a.StartsWith("--ipset-exclude-ip=") && a.Contains("173.194.0.0/16"));
    }

    [Fact]
    public void OwnVideoRecipeIsWatchedToo()
    {
        var list = Path.Combine(Path.GetTempPath(), "own-video-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllLines(list, ["googlevideo.com", "youtube.com"]);

        try
        {
            var own = new List<OwnDesyncProfile>
            {
                new() { Name = "Google (сервисы)", Steps = ["fake:blob=tls_google:repeats=6", "multidisorder:pos=1"], HostListPath = list },
            };

            var arguments = WinwsCommandLine.Build(Preset(), own: own, videoWindow: true).ToList();

            int syn = arguments.IndexOf("--name=Zephyron: узлы видео (SYN)");
            int mine = arguments.IndexOf("--name=Zephyron: Google (сервисы)");

            Assert.True(syn >= 0 && syn < mine);
            Assert.Equal("--lua-desync=zy_video_window", arguments[arguments.IndexOf("--lua-desync=fake:blob=tls_google:repeats=6") - 2]);
        }
        finally
        {
            File.Delete(list);
        }
    }

    [Fact]
    public void NoWindowWhenOff()
    {
        var arguments = WinwsCommandLine.Build(Preset()).ToList();

        Assert.DoesNotContain(arguments, a => a.StartsWith("--lua-desync=zy_video_window", StringComparison.Ordinal));
        Assert.DoesNotContain("--wf-tcp-empty=1", arguments);
    }
}

/// <summary>Панели подписок получают десинк по имени.</summary>
public sealed class PanelProfileTests
{
    [Fact]
    public void PanelsGetTheirOwnProfile()
    {
        var preset = new PresetReader().Load(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "presets", "Universal V12 Lite.txt"));
        var arguments = WinwsCommandLine.Build(preset, panelHosts: ["gate.vpnomni.com", "svyaz-26.ru"]).ToList();

        int at = arguments.IndexOf("--name=Zephyron: панели подписок");

        Assert.True(at >= 0);
        Assert.Contains("--hostlist-domains=gate.vpnomni.com,svyaz-26.ru", arguments);
        Assert.StartsWith("--lua-desync=", arguments[arguments.FindIndex(at, a => a.StartsWith("--lua-desync=", StringComparison.Ordinal))]);
        Assert.DoesNotContain("--name=Zephyron: панели подписок", WinwsCommandLine.Build(preset));
    }

    /// <summary>
    /// Пересчёт окна встаёт последним в каждую секцию TCP, кроме секции SYN, и только при
    /// заниженном множителе: соединение после приветствия уходит в секцию по имени.
    /// </summary>
    [Fact]
    public void RampGoesLastIntoEveryTcpSectionButTheSynOne()
    {
        var arguments = new List<string>
        {
            "--wf-tcp-out=80,443",
            "--filter-tcp=443", "--hostlist=lists/googlevideo.txt", "--lua-desync=multidisorder:pos=1",
            "--new", "--filter-udp=443", "--lua-desync=fake:blob=quic_google",
            "--new", "--filter-tcp=80,443", "--ipset=lists/ipset-all.txt", "--lua-desync=syndata",
        };
        arguments.AddRange(VideoWindow.SynProfile());

        VideoWindow.Ramp(arguments);

        // Две секции TCP пресета и страховка последним профилем.
        Assert.Equal(3, arguments.Count(a => a == VideoWindow.RampStep));
        Assert.Equal(VideoWindow.RampStep, arguments[^1]);
        Assert.Contains("--name=Zephyron: узлы видео (окно)", arguments);

        int synSection = arguments.IndexOf(VideoWindow.SynStep);
        int synStart = arguments.LastIndexOf("--new", synSection);
        int synEnd = arguments.IndexOf("--new", synSection);
        Assert.DoesNotContain(VideoWindow.RampStep, arguments.Skip(synStart).Take(synEnd - synStart));

        int udp = arguments.IndexOf("--filter-udp=443");
        int next = arguments.IndexOf("--new", udp);
        Assert.DoesNotContain(VideoWindow.RampStep, arguments.Skip(udp).Take(next - udp));

        int first = arguments.IndexOf(VideoWindow.RampStep);
        Assert.Equal(["--out-range=a", "--payload=all"], arguments.Skip(first - 2).Take(2));

        // Повторный вызов ничего не удваивает.
        VideoWindow.Ramp(arguments);
        Assert.Equal(3, arguments.Count(a => a == VideoWindow.RampStep));
    }

    [Fact]
    public void RampSkipsSectionsWhoseListsHaveNoGoogleName()
    {
        var arguments = new List<string>
        {
            "--filter-tcp=443", "--hostlist=lists/googlevideo.txt", "--lua-desync=multidisorder:pos=1",
            "--new", "--filter-tcp=443", "--hostlist=lists/signal.txt", "--lua-desync=hostfakesplit",
            "--new", "--filter-tcp=443", "--hostlist-domains=disboard.org", "--lua-desync=hostfakesplit",
            "--new", "--filter-tcp=443", "--hostlist=lists/zy-discord.txt", "--lua-desync=hostfakesplit",
            "--new", "--filter-tcp=80,443", "--ipset=lists/ipset-all.txt", "--lua-desync=syndata",
        };
        arguments.AddRange(VideoWindow.SynProfile());

        var google = new Dictionary<string, bool>
        {
            ["lists/googlevideo.txt"] = true,
            ["lists/signal.txt"] = false,
            // Вложения Discord лежат в storage.googleapis.com — список с именем Google.
            ["lists/zy-discord.txt"] = VideoWindow.HasGoogleName(["discord.com", "discord-attachments-uploads-prd.storage.googleapis.com"]),
        };

        VideoWindow.Ramp(arguments, list => google[list]);

        string Section(string marker)
        {
            int at = arguments.IndexOf(marker);
            int end = arguments.IndexOf("--new", at);
            return string.Join(' ', arguments.Skip(at).Take((end < 0 ? arguments.Count : end) - at));
        }

        Assert.Contains(VideoWindow.RampStep, Section("--hostlist=lists/googlevideo.txt"));
        Assert.DoesNotContain(VideoWindow.RampStep, Section("--hostlist=lists/signal.txt"));
        Assert.DoesNotContain(VideoWindow.RampStep, Section("--hostlist-domains=disboard.org"));
        Assert.Contains(VideoWindow.RampStep, Section("--hostlist=lists/zy-discord.txt"));
        Assert.Contains(VideoWindow.RampStep, Section("--ipset=lists/ipset-all.txt"));
        Assert.Equal(VideoWindow.RampStep, arguments[^1]);
    }

    [Fact]
    public void WithoutTheSynStepThereIsNoRamp()
    {
        var arguments = new List<string> { "--filter-tcp=443", "--lua-desync=syndata" };
        VideoWindow.Ramp(arguments);
        Assert.DoesNotContain(VideoWindow.RampStep, arguments);
    }
}

/// <summary>
/// Мосты прокси Telegram под десинком и в чужом пресете. Отчёт 09.12 (Default v5, «Десинк»): медиа DC203
/// идут только через мосты Cloudflare, а пресет их не брал — 252 таймаута из 252, картинки и видео не грузились.
/// </summary>
public sealed class TelegramBridgesProfileTests
{
    private static ZapretPreset Load(string name) =>
        new PresetReader().Load(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "presets", name));

    private const string Name = "--name=Zephyron: мосты прокси Telegram";

    [Fact]
    public void Preset_without_bridges_gets_them_last_with_its_own_tls_recipe()
    {
        var arguments = WinwsCommandLine.Build(Load("Default v5 (game filter).txt"), telegramBridges: true).ToList();

        int at = arguments.IndexOf(Name);
        Assert.True(at >= 0);
        Assert.Contains("--hostlist=lists/zy-tg-bridges.txt", arguments.Skip(at));
        Assert.Contains(arguments.Skip(at), a => a.StartsWith("--lua-desync=", StringComparison.Ordinal));
        Assert.DoesNotContain("--new", arguments.Skip(at + 1));
    }

    [Fact]
    public void Preset_with_bridges_or_proxy_off_gets_nothing()
    {
        Assert.DoesNotContain(Name, WinwsCommandLine.Build(Load("Zephyron Adaptive.txt"), telegramBridges: true));
        Assert.DoesNotContain(Name, WinwsCommandLine.Build(Load("Default v5 (game filter).txt")));
    }
}
