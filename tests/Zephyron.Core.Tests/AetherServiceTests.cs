using System.Text.Json;
using Xunit;
using Zephyron.Core;
using Zephyron.Proxy;
using Zephyron.Subscriptions;
using Zephyron.Supervisor;

namespace Zephyron.Core.Tests;

/// <summary>
/// Аргументы запуска движка aether: профиль способа, настройки и проводка.
/// </summary>
/// <remarks>
/// Проверяются без движка — сборка строки и есть та часть, где ошибки
/// видны только на живой сети. Состав флагов — v2.5.0
/// (docs/aether.md, §5.1).
/// </remarks>
public sealed class AetherServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zephyron-aether-{Guid.NewGuid():N}");

    private static AetherWiring Wiring(int socks = 21841, int? detour = null, bool exitThrough = false) =>
        new(socks, detour, exitThrough);

    [Fact]
    public void EveryProfileBindsItsSocksPort()
    {
        foreach (var profile in Warp.Ways)
        {
            var args = AetherService.Arguments(profile, new AppSettings(), Wiring(socks: 21850), ipv6: true);

            Assert.Equal(new[] { "--bind", "127.0.0.1:21850" }, args.Take(2).ToArray());
        }
    }

    /// <summary>HTTP/2 — первый способ: обычный TLS на TCP, разрез приветствия включён.</summary>
    [Fact]
    public void MasqueH2ScansFragmentsAndValidates()
    {
        var args = AetherService.Arguments(Warp.AetherProfile.MasqueH2, new AppSettings(), Wiring(), ipv6: true);

        Assert.Contains("--masque", args);
        Assert.Contains("--h2", args);
        Assert.Contains("--scan", args);
        Assert.Contains("turbo", args);
        Assert.Contains("--fragment", args);
        Assert.Contains("16-32", args);
        Assert.Contains("2-10", args);
        Assert.Contains("--validate-secs", args);
        Assert.Contains("12", args);
        Assert.Contains("--quick-reconnect", args);
        Assert.Contains("--dns", args);
        Assert.Contains("--dual", args);
        Assert.DoesNotContain("--upstream", args);
        Assert.DoesNotContain("--warp", args);
    }

    /// <summary>QUIC — второй: разреза нет, приветствия там не видно.</summary>
    [Fact]
    public void MasqueH3SkipsFragmentation()
    {
        var args = AetherService.Arguments(Warp.AetherProfile.MasqueH3, new AppSettings(), Wiring(), ipv6: true);

        Assert.Contains("--h3", args);
        Assert.DoesNotContain("--h2", args);
        Assert.DoesNotContain("--fragment", args);
    }

    /// <summary>WireGuard — третий: без скана, с keepalive.</summary>
    [Fact]
    public void WireGuardKeepsAliveWithoutScan()
    {
        var args = AetherService.Arguments(Warp.AetherProfile.WireGuard, new AppSettings(), Wiring(), ipv6: false);

        Assert.Contains("--warp", args);
        Assert.Contains("--keepalive", args);
        Assert.DoesNotContain("--scan", args);
        Assert.DoesNotContain("--masque", args);
        Assert.Contains("-4", args);
    }

    /// <summary>
    /// Свой файл WARP — WireGuard со своим узлом: <c>--wg-peer</c> из файла,
    /// без скана и без MASQUE. Выход туннеля при этом тот же SOCKS на движок.
    /// </summary>
    [Fact]
    public void OwnWarpFileDialsItsOwnPeer()
    {
        var args = AetherService.Arguments(Warp.AetherProfile.WireGuard, new AppSettings(), Wiring(),
            ipv6: false, wgPeer: "162.159.192.1:2408");

        Assert.Equal("162.159.192.1:2408", args.SkipWhile(a => a != "--wg-peer").Skip(1).First());
        Assert.DoesNotContain("--scan", args);
        Assert.DoesNotContain("--masque", args);

        // Без узла — движок выбирает края сам: способ из warp-way.txt.
        var bare = AetherService.Arguments(Warp.AetherProfile.WireGuard, new AppSettings(), Wiring(), ipv6: false);

        Assert.DoesNotContain("--wg-peer", bare);
    }

    /// <summary>
    /// Режим скана — из настроек (AetherScanMode): незнакомое слово — турбо.
    /// </summary>
    [Fact]
    public void ScanModeFollowsTheSettings()
    {
        var thorough = AetherService.Arguments(Warp.AetherProfile.MasqueH2,
            new AppSettings { AetherScanMode = "thorough" }, Wiring(), ipv6: true);

        Assert.Equal(new[] { "--scan", "thorough" }, thorough.SkipWhile(a => a != "--scan").Take(2).ToArray());

        var unknown = AetherService.Arguments(Warp.AetherProfile.MasqueH2,
            new AppSettings { AetherScanMode = "не режим" }, Wiring(), ipv6: true);

        Assert.Equal(new[] { "--scan", "turbo" }, unknown.SkipWhile(a => a != "--scan").Take(2).ToArray());
    }

    /// <summary>Разрез приветствия и кэш краёв — выключателями в настройках.</summary>
    [Fact]
    public void FragmentAndEdgeCacheFollowTheSettings()
    {
        var off = AetherService.Arguments(Warp.AetherProfile.MasqueH2,
            new AppSettings { AetherFragment = false, AetherCacheEdges = false }, Wiring(), ipv6: true);

        Assert.DoesNotContain("--fragment", off);
        Assert.Contains("--no-quick-reconnect", off);
        Assert.DoesNotContain("--quick-reconnect", off);

        // QUIC-профилю разрез не нужен, даже включённый: приветствия там не видно.
        var quic = AetherService.Arguments(Warp.AetherProfile.MasqueH3,
            new AppSettings { AetherFragment = true }, Wiring(), ipv6: true);

        Assert.DoesNotContain("--fragment", quic);
    }

    /// <summary>Край в стране — кодом из настроек; мусор — «ближайший».</summary>
    [Fact]
    public void ExitLocFollowsTheSettings()
    {
        var de = AetherService.Arguments(Warp.AetherProfile.MasqueH2,
            new AppSettings { AetherExitLoc = "de" }, Wiring(), ipv6: true);

        Assert.Equal(new[] { "--exit-loc", "DE" }, de.SkipWhile(a => a != "--exit-loc").Take(2).ToArray());

        var junk = AetherService.Arguments(Warp.AetherProfile.MasqueH2,
            new AppSettings { AetherExitLoc = "Россия" }, Wiring(), ipv6: true);

        Assert.DoesNotContain("--exit-loc", junk);
    }

    /// <summary>
    /// Весь выход через посредника — <c>--upstream</c> с паролем служебного
    /// входа: его же берёт sing-box у health-in, и в конфиге они совпадают.
    /// </summary>
    [Fact]
    public void ExitThroughDetourDialsUpstreamWithCredentials()
    {
        var keys = EngineKeys.Generate();

        var args = AetherService.Arguments(Warp.AetherProfile.MasqueH2, new AppSettings(),
            Wiring(detour: 21842, exitThrough: true), ipv6: true, keys);

        var upstream = args.SkipWhile(a => a != "--upstream").Skip(1).First();

        Assert.Equal($"socks5://{keys.User}:{keys.Password}@127.0.0.1:21842", upstream);
    }

    /// <summary>Посредник без выбранной страны — только регистрация, без --upstream у запуска.</summary>
    [Fact]
    public void DetourWithoutCountryStaysOutOfTheLaunch()
    {
        var args = AetherService.Arguments(Warp.AetherProfile.MasqueH2, new AppSettings(),
            Wiring(detour: 21842, exitThrough: false), ipv6: true);

        Assert.DoesNotContain("--upstream", args);
    }

    /// <summary>Свой резолвер — первым, рядом родные Cloudflare.</summary>
    [Fact]
    public void DnsLeadsWithTheChosenResolver()
    {
        var args = AetherService.Arguments(Warp.AetherProfile.MasqueH2,
            new AppSettings { DnsServer = "8.8.8.8" }, Wiring(), ipv6: true);

        Assert.Equal(new[] { "--dns", "udp://8.8.8.8,1.1.1.1,1.0.0.1" },
            args.SkipWhile(a => a != "--dns").Take(2).ToArray());
    }

    /// <summary>Маркеры подтверждённых данных — по ним журнал говорит о рабочем туннеле.</summary>
    [Theory]
    [InlineData("tunnel established", true)]
    [InlineData("... handshake_confirmed ...", true)]
    [InlineData("tunnel validated after 12s", true)]
    [InlineData("socks5 server listening", false)]
    [InlineData("hunting for a working edge", false)]
    public void TunnelConfirmedByItsOwnWords(string line, bool expected) =>
        Assert.Equal(expected, AetherService.TunnelConfirmed(line));

    /// <summary>Проводка пишется и читается теми же числами; файла нет — умолчание.</summary>
    [Fact]
    public void WiringRoundTripsThroughTheFile()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "aether.json");

        AetherWiring.Save(path, new AetherWiring(21850, 21860, true));

        Assert.Equal(new AetherWiring(21850, 21860, true), AetherWiring.Load(path));
        Assert.Equal(new AetherWiring(21850, null, true), AetherWiring.Load(path) with { DetourPort = null });

        // Мусор и пустота — умолчанием, а не отказом: движок поднимется.
        File.WriteAllText(path, "{ не json");
        Assert.Equal(AetherWiring.Default, AetherWiring.Load(path));
        File.Delete(path);
        Assert.Equal(AetherWiring.Default, AetherWiring.Load(path));
    }

    /// <summary>Записка перезапуска берётся один раз: повторная — не двойной перезапуск.</summary>
    [Fact]
    public void RestartNoteIsTakenOncePerWrite()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "aether-restart.txt");
        var stamp = DateTime.MinValue;

        Assert.False(AetherRestartNote.TryTake(path, ref stamp, out _));

        AetherRestartNote.Write("смена способа подключения", path);

        Assert.True(AetherRestartNote.TryTake(path, ref stamp, out var first));
        Assert.Equal("смена способа подключения", first);
        Assert.False(AetherRestartNote.TryTake(path, ref stamp, out _));

        // Две записки в одну долю секунды различимы: штамп обязан расти.
        AetherRestartNote.Write(null, path);

        Assert.True(AetherRestartNote.TryTake(path, ref stamp, out var second));
        Assert.Null(second);
    }

    /// <summary>Записи движка: живая, битая и чужая — без запуска самого движка.</summary>
    [Fact]
    public void IdentityValidityFollowsTheFiles()
    {
        Directory.CreateDirectory(_root);

        Assert.False(AetherIdentity.HasValidMasque(_root));
        Assert.False(AetherIdentity.HasValidWarp(_root));

        File.WriteAllText(AetherIdentity.WarpPath(_root), """
            wg_private_key = "x"
            wg_peer_public_key = "y"
            client_id = "z"
            """);

        Assert.True(AetherIdentity.HasValidWarp(_root));

        // Чужая запись без токенов — живая: валидатор смотрит на ключи
        // и client_id, не на токен (Warp.SaveFile → AetherIdentity).
        File.WriteAllText(AetherIdentity.WarpPath(_root), """
            device_id = ""
            access_token = ""
            wg_private_key = "x"
            wg_peer_public_key = "y"
            client_id = "z"
            """);

        Assert.True(AetherIdentity.HasValidWarp(_root));

        // Без клиентского идентификатора записи нет: WireGuard без него
        // проходит рукопожатие и не пропускает данные — то самое поле
        // reserved, из-за которого выход не работал в sing-box.
        File.WriteAllText(AetherIdentity.WarpPath(_root), """
            device_id = "x"
            access_token = "y"
            wg_private_key = "z"
            """);

        Assert.False(AetherIdentity.HasValidWarp(_root));

        // Маркеры сертификата собираются из частей: строки-флаги в тексте
        // провокационны для редакторов и передач, а проверке нужен именно маркер.
        string pem = "-----BEGIN CERTIFICATE" + "-----";
        string key = "-----BEGIN PRIVATE" + " KEY-----";

        var issued = DateTimeOffset.UtcNow.AddDays(-10).ToUnixTimeSeconds();

        File.WriteAllText(AetherIdentity.MasquePath(_root), $"""
            device_id = "x"
            access_token = "y"
            cert_pem = "{pem}"
            key_pem = "{key}"
            cert_issued_at = {issued}
            wg_private_key = "z"
            client_id = "c"
            """);

        Assert.True(AetherIdentity.HasValidMasque(_root));

        // Просроченный сертификат — записи нет, движок пойдёт регистрироваться.
        var old = DateTimeOffset.UtcNow.AddDays(-400).ToUnixTimeSeconds();

        File.WriteAllText(AetherIdentity.MasquePath(_root), $"""
            device_id = "x"
            access_token = "y"
            cert_pem = "{pem}"
            key_pem = "{key}"
            cert_issued_at = {old}
            """);

        Assert.False(AetherIdentity.HasValidMasque(_root));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }
}
