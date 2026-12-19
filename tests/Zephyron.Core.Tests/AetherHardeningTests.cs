using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Xunit;
using Zephyron.Core;
using Zephyron.Proxy;
using Zephyron.Subscriptions;
using Zephyron.Supervisor;

namespace Zephyron.Core.Tests;

/// <summary>
/// Усиление движка aether: справка как гейт флагов, проверка фактического выхода,
/// строгий режим носителя, дополнительные опции Tor/Psiphon, диагностика,
/// сброс регистрации и обновление ядра с SHA-256 и откатом.
/// </summary>
public sealed class AetherHardeningTests : IDisposable
{
    private const string TraceDe = """
        fl=123f
        h=www.cloudflare.com
        ip=203.0.113.10
        ts=1790000000.0
        visit_scheme=https
        uag=Zephyron
        colo=FRA
        sliver=none
        http=http/2
        loc=de
        tls=TLSv1.3
        sni=plaintext
        warp=on
        gateway=off
        rbi=off
        kex=X25519
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zephyron-aether-hardening-{Guid.NewGuid():N}");

    public AetherHardeningTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (Exception)
        {
        }
    }

    // ── AetherCapabilities ───────────────────────────────────────────────

    [Fact]
    public void CapabilitiesParseFlagsAndVersionFromHelp()
    {
        var caps = AetherCapabilities.Parse(
            "Usage: aether --bind <addr> --warp --masque --exit-loc --tor --tor-bind --tor-pt --tor-bridges\r\n"
            + "  --psiphon --psiphon-bind --psiphon-mode --psiphon-bin=FILE",
            "aether 2.5.0");

        Assert.True(caps.IsKnown);
        Assert.Equal("aether 2.5.0", caps.Version);
        Assert.True(caps.Supports("--warp"));
        Assert.True(caps.Supports("--WARP"));
        Assert.True(caps.Supports("--psiphon-bin"));
        Assert.False(caps.Supports("--tor-reverse"));

        Assert.Equal(["--h3", "--tor-reverse"], caps.Unsupported(["--warp", "--h3", "--tor-reverse", "--warp"]));
    }

    [Fact]
    public void CapabilitiesWithoutHelpAreUnknownAndDoNotGate()
    {
        Assert.Same(AetherCapabilities.Unknown, AetherCapabilities.Parse(null));
        Assert.Same(AetherCapabilities.Unknown, AetherCapabilities.Parse("   "));
        Assert.Same(AetherCapabilities.Unknown, AetherCapabilities.Parse("просто текст без флагов"));
        Assert.True(AetherCapabilities.Unknown.Supports("--anything"));
        Assert.Empty(AetherCapabilities.Unknown.Unsupported(["--anything"]));

        Assert.Null(AetherCapabilities.ParseVersion("no digits here"));
        Assert.Equal("aether 1.2.3-beta", AetherCapabilities.ParseVersion("aether 1.2.3-beta\r\nmore"));
        Assert.Equal("aether 2.5.0", AetherCapabilities.ParseVersion("aether 2.5.0"));

        var missing = Path.Combine(_root, "nope", "aether.exe");
        Assert.Same(AetherCapabilities.Unknown, AetherCapabilities.ForEngine(missing));
        Assert.Same(AetherCapabilities.Unknown, AetherCapabilities.ForEngine(null));
    }

    [Fact]
    public void UnsupportedOptionalFlagsAreOmittedFromEngineArguments()
    {
        var caps = AetherCapabilities.Parse("--bind --log-level --warp --scan --dns --fragment --validate-secs --quick-reconnect");
        var settings = new AppSettings
        {
            AetherExitLoc = "DE,SE",
            AetherNoize = "firewall",
            AetherStartupSecs = 30,
            AetherReconnectSecs = 10,
            AetherCarrierMode = "tor-reverse",
            AetherTorBind = "127.0.0.1:1900",
        };

        var args = AetherService.Arguments(Warp.AetherProfile.WireGuard, settings, Wiring(socks: 21850), ipv6: false,
            capabilities: caps);

        Assert.Contains("--warp", args);
        Assert.Contains("--scan", args);
        Assert.Contains("--dns", args);
        Assert.Contains("--validate-secs", args);
        Assert.Contains("--quick-reconnect", args);

        Assert.DoesNotContain("--exit-loc", args);
        Assert.DoesNotContain("--noize", args);
        Assert.DoesNotContain("--startup-secs", args);
        Assert.DoesNotContain("--reconnect-secs", args);
        Assert.DoesNotContain("--tor-reverse", args);
        Assert.DoesNotContain("--tor-bind", args);
        Assert.DoesNotContain("--keepalive", args);

        // С известной справкой лишних флагов не остаётся.
        Assert.Empty(caps.Unsupported(args));
    }

    // ── Строгий режим носителя ───────────────────────────────────────────

    [Fact]
    public void StrictCarrierModeRefusesMissingHelperOrIncompatibleTransport()
    {
        var pt = Path.Combine(_root, "pt", "lyrebird.exe");
        var bin = Path.Combine(_root, "pt", "psiphon-tunnel-core.exe");
        var missing = Path.Combine(_root, "missing", "helper.exe");

        var missingPt = AetherService.CarrierGate(Warp.AetherProfile.MasqueH2,
            new AppSettings { AetherCarrierMode = "tor", AetherCarrierStrict = true }, null);
        Assert.NotNull(missingPt);
        Assert.Contains("lyrebird.exe", missingPt);

        Assert.Null(AetherService.CarrierGate(Warp.AetherProfile.MasqueH2,
            new AppSettings { AetherCarrierMode = "tor", AetherCarrierStrict = false, AetherTorPt = missing }, null));

        var noPt = AetherService.CarrierGate(Warp.AetherProfile.MasqueH2,
            new AppSettings { AetherCarrierMode = "tor", AetherCarrierStrict = true, AetherTorPt = missing }, null);
        Assert.NotNull(noPt);
        Assert.Contains("lyrebird.exe", noPt);

        var noBin = AetherService.CarrierGate(Warp.AetherProfile.MasqueH2,
            new AppSettings { AetherCarrierMode = "psiphon", AetherCarrierStrict = true, AetherPsiphonBin = missing }, null);
        Assert.NotNull(noBin);
        Assert.Contains("psiphon-tunnel-core.exe", noBin);

        // Обратный режим несовместим с WireGuard — отказ до проверки помощника.
        var reverse = AetherService.CarrierGate(Warp.AetherProfile.WireGuard,
            new AppSettings { AetherCarrierMode = "tor-reverse", AetherCarrierStrict = true, AetherTorPt = missing }, null);
        Assert.NotNull(reverse);
        Assert.Contains("несовместим", reverse);

        Directory.CreateDirectory(Path.GetDirectoryName(pt)!);
        File.WriteAllBytes(pt, [1, 2, 3]);
        File.WriteAllBytes(bin, [1, 2, 3]);

        Assert.Null(AetherService.CarrierGate(Warp.AetherProfile.WireGuard,
            new AppSettings { AetherCarrierMode = "tor", AetherCarrierStrict = true, AetherTorPt = pt }, null));
        Assert.Null(AetherService.CarrierGate(Warp.AetherProfile.MasqueH3,
            new AppSettings { AetherCarrierMode = "tor-reverse", AetherCarrierStrict = true, AetherTorPt = pt }, null));
        Assert.Null(AetherService.CarrierGate(Warp.AetherProfile.MasqueH2,
            new AppSettings { AetherCarrierMode = "psiphon-reverse", AetherCarrierStrict = true, AetherPsiphonBin = bin }, null));

        // Настоящий файл движка не отвечает на --help — справка неизвестна, гейт не блокирует.
        var fakeEngine = Path.Combine(_root, "engines", "aether", "aether.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(fakeEngine)!);
        File.WriteAllText(fakeEngine, "not a real executable");
        Assert.Null(AetherService.CarrierGate(Warp.AetherProfile.MasqueH2,
            new AppSettings { AetherCarrierMode = "psiphon", AetherCarrierStrict = true, AetherPsiphonBin = bin }, fakeEngine));
    }

    // ── Дополнительные опции Tor/Psiphon ─────────────────────────────────

    [Fact]
    public void NormalizersCleanTorAndPsiphonOptions()
    {
        Assert.Equal("bridges", AetherService.NormalizeTorBridgeMode(" On "));
        Assert.Equal("off", AetherService.NormalizeTorBridgeMode("never"));
        Assert.Equal("default", AetherService.NormalizeTorBridgeMode("нечто"));

        Assert.Equal(["obfs4 line", "webtunnel line"], AetherService.TorBridgeLines(
            "obfs4 line; # comment\nwebtunnel line;;"));
        Assert.Empty(AetherService.TorBridgeLines("   "));

        Assert.Equal("only", AetherService.NormalizeTorRelays(" ONLY "));
        Assert.Equal("40", AetherService.NormalizeTorRelays("40"));
        Assert.Null(AetherService.NormalizeTorRelays("0"));
        Assert.Null(AetherService.NormalizeTorRelays("junk"));

        Assert.Equal("web", AetherService.NormalizeTorRelayPorts("Web"));
        Assert.Equal("any", AetherService.NormalizeTorRelayPorts("any"));
        Assert.Null(AetherService.NormalizeTorRelayPorts("443"));

        Assert.Equal("1.2.3.4,5.6.7.8", AetherService.NormalizePsiphonList(" 1.2.3.4, 5.6.7.8; 1.2.3.4 "));
        Assert.Null(AetherService.NormalizePsiphonList(" , "));
    }

    [Fact]
    public void TorBridgeAndRelayOptionsReachArguments()
    {
        var settings = new AppSettings
        {
            AetherCarrierMode = "tor",
            AetherTorPt = "lyrebird.exe",
            AetherTorBridgeMode = "bridges",
            AetherTorBridgeLines = "obfs4 1.2.3.4:443 AAA cert=x; # коммент\nwebtunnel 5.6.7.8:443 BBB",
            AetherTorBridgeFile = @"C:\bridges.txt",
            AetherTorRelays = "40",
            AetherTorRelayPorts = "web",
        };

        var args = AetherService.Arguments(Warp.AetherProfile.MasqueH2, settings, Wiring(), ipv6: true);

        Assert.Contains("--tor", args);
        Assert.Contains("--tor-bridges", args);
        Assert.DoesNotContain("--no-tor-bridges", args);
        Assert.Equal(new[]
        {
            ("--tor-bridge", "obfs4 1.2.3.4:443 AAA cert=x"),
            ("--tor-bridge", "webtunnel 5.6.7.8:443 BBB"),
            ("--tor-bridge-file", @"C:\bridges.txt"),
            ("--tor-relays", "40"),
            ("--tor-relay-ports", "web"),
        }, Pairs(args, "--tor-bridge", "--tor-bridge-file", "--tor-relays", "--tor-relay-ports"));

        var off = AetherService.Arguments(Warp.AetherProfile.MasqueH2,
            settings with { AetherTorBridgeMode = "off", AetherTorBridgeLines = "", AetherTorBridgeFile = "" },
            Wiring(), ipv6: true);

        Assert.Contains("--no-tor-bridges", off);
        Assert.DoesNotContain("--tor-bridges", off);
        Assert.DoesNotContain("--tor-bridge", off);
        Assert.DoesNotContain("--tor-bridge-file", off);
    }

    [Fact]
    public void PsiphonCdnOptionsReachArguments()
    {
        var settings = new AppSettings
        {
            AetherCarrierMode = "psiphon",
            AetherPsiphonCdnIps = "203.0.113.1, 203.0.113.2; 203.0.113.1",
            AetherPsiphonCdnSni = "a.example b.example",
            AetherPsiphonCdnSets = "cloudflare fastly, cloudflare",
        };

        var args = AetherService.Arguments(Warp.AetherProfile.MasqueH3, settings, Wiring(), ipv6: true);

        Assert.Equal(new[] { "--psiphon-cdn-ips", "203.0.113.1,203.0.113.2" }, Pair(args, "--psiphon-cdn-ips"));
        Assert.Equal(new[] { "--psiphon-cdn-sni", "a.example,b.example" }, Pair(args, "--psiphon-cdn-sni"));
        Assert.Equal(new[] { "--psiphon-cdn-sets", "cloudflare,fastly" }, Pair(args, "--psiphon-cdn-sets"));
    }

    // ── Проверка фактического выхода ─────────────────────────────────────

    [Fact]
    public void TraceParserValidatesIpAndLocation()
    {
        var trace = AetherEgress.ParseTrace(TraceDe);

        Assert.NotNull(trace);
        Assert.Equal("203.0.113.10", trace.Ip);
        Assert.Equal("DE", trace.Country);
        Assert.Equal("FRA", trace.Colo);
        Assert.True(trace.Warp);

        Assert.Null(AetherEgress.ParseTrace(null));
        Assert.Null(AetherEgress.ParseTrace("ip=203.0.113.10\ncolo=FRA\n"));
        Assert.Null(AetherEgress.ParseTrace("loc=DE\n"));
        Assert.Null(AetherEgress.ParseTrace("no equals here"));

        var off = AetherEgress.ParseTrace(TraceDe.Replace("warp=on", "warp=off"));
        Assert.NotNull(off);
        Assert.False(off.Warp);
    }

    [Fact]
    public async Task EgressCheckParsesTraceAndAppliesPolicy()
    {
        var handler = new FakeHandler(() => Json(200, TraceDe));

        var passed = await AetherEgress.CheckAsync(12345, "!IR,AZ,RU", handler: handler);
        Assert.True(passed.Ok);
        Assert.Equal(AetherEgress.TraceUrl, Assert.Single(handler.Urls));
        Assert.Equal("DE", passed.Trace!.Country);
        Assert.True(passed.Allowed);
        Assert.Contains("политика --exit-loc соблюдена", AetherEgress.Describe(passed));

        var denied = await AetherEgress.CheckAsync(12345, "DE,SE", handler:
            new FakeHandler(() => Json(200, TraceDe.Replace("loc=de", "loc=nl"))));
        Assert.True(denied.Ok);
        Assert.False(denied.Allowed);
        Assert.Contains("НЕ входит", AetherEgress.Describe(denied));

        var noPolicy = await AetherEgress.CheckAsync(12345, null, handler: new FakeHandler(() => Json(200, TraceDe)));
        Assert.Null(noPolicy.Allowed);
        Assert.DoesNotContain("exit-loc", AetherEgress.Describe(noPolicy));

        var broken = await AetherEgress.CheckAsync(12345, null, handler: new FakeHandler(() => Json(200, "ip=1.2.3.4")));
        Assert.False(broken.Ok);
        Assert.Contains("без ip/loc", broken.Error);

        var status = await AetherEgress.CheckAsync(12345, null, handler: new FakeHandler(() => Json(503, "nope")));
        Assert.False(status.Ok);
        Assert.Contains("503", status.Error);

        var badPort = await AetherEgress.CheckAsync(0, null, handler: handler);
        Assert.False(badPort.Ok);
        Assert.Contains("порт", badPort.Error);
    }

    [Fact]
    public async Task EgressCheckAllChecksWarpAndCarrierSeparately()
    {
        var wiring = new AetherWiring(21841, null, false, 21842);
        var chain = new AppSettings
        {
            AetherCarrierMode = "psiphon",
            AetherExitLoc = "DE,SE",
            AetherPsiphonRegion = "de",
        };

        var handler = new FakeHandler(() => Json(200, TraceDe));
        var pair = await AetherEgress.CheckAllAsync(chain, wiring, handler: handler);

        Assert.Equal(2, handler.Urls.Count);
        Assert.True(pair.Ok);
        Assert.NotNull(pair.Warp.Trace);
        Assert.NotNull(pair.Carrier);
        Assert.Equal("DE", pair.CarrierPolicy);
        Assert.Contains("Носитель (Psiphon)", string.Join('\n', AetherEgress.Describe(pair)));
        Assert.Contains("политика --exit-loc соблюдена", AetherEgress.Describe(pair.Warp));
        Assert.Contains("политика --exit-loc соблюдена", AetherEgress.Describe(pair.Carrier!));

        var directHandler = new FakeHandler(() => Json(200, TraceDe.Replace("loc=de", "loc=nl")));
        var direct = await AetherEgress.CheckAllAsync(chain with { AetherCarrierMode = "direct" }, wiring, handler: directHandler);

        Assert.Single(directHandler.Urls);
        Assert.Null(direct.Carrier);
        Assert.Null(direct.CarrierPolicy);
        Assert.False(direct.Warp.Allowed);
        Assert.Contains("НЕ входит", AetherEgress.Describe(direct.Warp));
    }

    // ── Записи WARP: осмотр и сброс ──────────────────────────────────────

    [Fact]
    public void IdentityInspectReportsCertificateAndResetDeletesFiles()
    {
        var dir = Path.Combine(_root, "runtime", "aether");
        Directory.CreateDirectory(dir);
        var issued = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 60;

        File.WriteAllText(Path.Combine(dir, AetherIdentity.MasqueFile), $"""
            device_id = "device-123"
            access_token = "token-123"
            cert_issued_at = {issued}
            peer_public_key = "-----BEGIN CERTIFICATE-----"
            wg_private_key = "-----BEGIN PRIVATE KEY-----"
            """);
        File.WriteAllText(Path.Combine(dir, AetherIdentity.WarpFile), "broken = true");
        File.WriteAllText(Path.Combine(dir, AetherIdentity.GoolMasqueFile), "gool = true");

        var inspected = AetherIdentity.Inspect(dir);

        Assert.Equal(5, inspected.Count);
        var masque = inspected.Single(f => f.Name == AetherIdentity.MasqueFile);
        Assert.True(masque.Exists);
        Assert.True(masque.Valid);
        Assert.NotNull(masque.IssuedAt);
        Assert.Equal(issued, masque.IssuedAt!.Value.ToUnixTimeSeconds());
        Assert.Equal(365, (masque.ExpiresAt!.Value - masque.IssuedAt!.Value).TotalDays);

        var warp = inspected.Single(f => f.Name == AetherIdentity.WarpFile);
        Assert.True(warp.Exists);
        Assert.False(warp.Valid);
        Assert.Null(warp.IssuedAt);

        var secondary = inspected.Single(f => f.Name == AetherIdentity.SecondaryFile);
        Assert.False(secondary.Exists);
        Assert.False(secondary.Valid);

        var removed = AetherIdentity.Reset(dir);

        Assert.Equal(
            [AetherIdentity.MasqueFile, AetherIdentity.WarpFile, AetherIdentity.GoolMasqueFile],
            removed.OrderBy(x => x == AetherIdentity.MasqueFile ? 0 : x == AetherIdentity.WarpFile ? 1 : 2));
        Assert.Empty(Directory.GetFiles(dir));
        Assert.Empty(AetherIdentity.Reset(dir));

        // Отсутствующий каталог — не ошибка.
        Assert.All(AetherIdentity.Inspect(Path.Combine(_root, "missing")), f => Assert.False(f.Exists));
    }

    // ── Диагностика ──────────────────────────────────────────────────────

    [Fact]
    public async Task DiagnosticsCaptureMasksSecretsAndShowsState()
    {
        var engineDir = Path.Combine(_root, "engines", "aether");
        var workDir = Path.Combine(_root, "runtime", "aether");
        Directory.CreateDirectory(engineDir);
        Directory.CreateDirectory(workDir);

        var engine = Path.Combine(engineDir, "aether.exe");
        var bytes = Encoding.ASCII.GetBytes("fake-aether-binary-for-diagnostics");
        await File.WriteAllBytesAsync(engine, bytes);
        var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        var issued = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 60;
        await File.WriteAllTextAsync(Path.Combine(workDir, AetherIdentity.MasqueFile), $"""
            device_id = "device-123"
            access_token = "token-123"
            cert_issued_at = {issued}
            peer_public_key = "-----BEGIN CERTIFICATE-----"
            wg_private_key = "-----BEGIN PRIVATE KEY-----"
            """);

        var log = Path.Combine(_root, "runtime", "aether.log");
        var rows = Enumerable.Range(1, 15).Select(i => $"row-{i:00}").ToArray();
        rows[4] = "token=supersecret";
        await File.WriteAllLinesAsync(log, rows);

        var settings = new AppSettings
        {
            AetherExitLoc = "DE,SE",
            AetherUpstreamProxy = "socks5://alice:hunter2@127.0.0.1:1080",
        };

        var report = AetherDiagnostics.Capture(settings, root: _root, probe: false);
        var text = string.Join('\n', report.Lines());

        Assert.True(report.EngineExists);
        Assert.Equal(bytes.Length, report.EngineSize);
        Assert.StartsWith(sha[..16], report.Sha256);
        Assert.Equal(Warp.AetherProfile.MasqueH2, report.Profile);
        Assert.Equal("direct", report.CarrierMode);
        Assert.False(report.CapabilitiesKnown);
        Assert.Equal(0, report.UnsupportedCount);
        Assert.False(report.SocksListening);
        Assert.False(report.CarrierListening);

        Assert.Contains("aether.exe:", text);
        Assert.Contains(sha[..16], text);
        Assert.Contains("способ:", text);
        Assert.Contains("обычный WARP", text);
        Assert.Contains("помощник lyrebird.exe: не найден", text);
        Assert.Contains("помощник psiphon-tunnel-core.exe: не найден", text);
        Assert.Contains(AetherIdentity.MasqueFile, text);
        Assert.Contains("хвост журнала", text);
        Assert.Contains("row-15", text);
        Assert.DoesNotContain("row-01", text);

        // Секреты не попадают ни в аргументы, ни в окружение, ни в хвост журнала.
        Assert.DoesNotContain("hunter2", text);
        Assert.DoesNotContain("alice:", text);
        Assert.DoesNotContain("supersecret", text);
        Assert.Contains("socks5://***@127.0.0.1:1080", text);
        Assert.Contains("token=\"<скрыто>\"", text);

        var masked = AetherDiagnostics.MaskArguments([
            "--bind", "127.0.0.1:21841",
            "--upstream", "socks5://user:pass@127.0.0.1:21842",
            "--upstream=http://u:p@proxy:8080",
            "--dns", "1.1.1.1",
        ]).ToList();

        Assert.Equal("127.0.0.1:21841", masked[1]);
        Assert.Equal("socks5://***@127.0.0.1:21842", masked[3]);
        Assert.Equal("--upstream=http://***@proxy:8080", masked[4]);
        Assert.DoesNotContain(masked, a => a.Contains("pass@") || a.Contains("user:") || a.Contains("u:p@"));

        Assert.Equal("socks5://***@127.0.0.1:1080", AetherDiagnostics.MaskSecrets("socks5://alice:hunter2@127.0.0.1:1080"));
        Assert.Equal("token=\"<скрыто>\"", AetherDiagnostics.MaskSecrets("token=supersecret"));
        Assert.Equal(string.Empty, AetherDiagnostics.MaskSecrets(null));

        // Строгий режим без помощника даёт причину и в диагностике.
        var strict = AetherDiagnostics.Capture(
            settings with { AetherCarrierMode = "tor", AetherCarrierStrict = true }, root: _root, probe: false);
        Assert.NotNull(strict.CarrierGate);
        Assert.Contains("lyrebird.exe", strict.CarrierGate);
        Assert.Contains("строгий режим", string.Join('\n', strict.Lines()));
    }

    // ── Обновление ядра ──────────────────────────────────────────────────

    private const string DigestHex = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public void ReleaseParsingUsesDigestOrChecksumAsset()
    {
        var json = $$"""
            {
              "tag_name": "v2.6.0",
              "draft": false,
              "body": "notes",
              "published_at": "2026-12-01T10:00:00Z",
              "assets": [
                {
                  "name": "aether-windows-x86_64.zip",
                  "browser_download_url": "https://example.test/aether.zip",
                  "size": 123456,
                  "digest": "sha256:{{DigestHex}}"
                },
                {
                  "name": "aether-windows-x86_64.zip.sha256",
                  "browser_download_url": "https://example.test/aether.zip.sha256"
                }
              ]
            }
            """;

        var release = AetherUpdate.ParseLatest(json) ?? throw new Exception("release not parsed");

        Assert.Equal("v2.6.0", release.Tag);
        Assert.Equal("2.6.0", release.Version);
        Assert.Equal("https://example.test/aether.zip", release.ZipUrl);
        Assert.Equal(123456, release.ZipSize);
        Assert.Equal(DigestHex, release.ZipSha256);
        Assert.True(release.HasChecksum);
        Assert.Equal("notes", release.Notes);

        var checksumOnlyJson = $$"""
            {
              "tag_name": "v2.6.0",
              "draft": false,
              "assets": [
                {
                  "name": "aether-windows-x86_64.zip",
                  "browser_download_url": "https://example.test/aether.zip",
                  "size": 123456
                },
                {
                  "name": "aether-windows-x86_64.zip.sha256",
                  "browser_download_url": "https://example.test/aether.zip.sha256"
                }
              ]
            }
            """;

        var checksumOnly = AetherUpdate.ParseLatest(checksumOnlyJson);
        Assert.NotNull(checksumOnly);
        Assert.Null(checksumOnly.ZipSha256);
        Assert.Equal("https://example.test/aether.zip.sha256", checksumOnly.ChecksumUrl);
        Assert.True(checksumOnly.HasChecksum);

        var noHashJson = """
            {
              "tag_name": "v2.6.0",
              "draft": false,
              "assets": [
                {
                  "name": "aether-windows-x86_64.zip",
                  "browser_download_url": "https://example.test/aether.zip",
                  "size": 123456
                }
              ]
            }
            """;

        var noHash = AetherUpdate.ParseLatest(noHashJson);
        Assert.NotNull(noHash);
        Assert.Null(noHash.ZipSha256);
        Assert.Null(noHash.ChecksumUrl);
        Assert.False(noHash.HasChecksum);

        Assert.Null(AetherUpdate.ParseLatest(json.Replace("\"draft\": false", "\"draft\": true")));
        Assert.Null(AetherUpdate.ParseLatest(json.Replace("aether-windows-x86_64.zip", "aether-linux-x86_64.tar.gz")));
        Assert.Null(AetherUpdate.ParseLatest("not json"));
        Assert.Null(AetherUpdate.ParseLatest("[]"));
    }

    [Fact]
    public void ShaAndVersionHelpers()
    {
        Assert.Equal(DigestHex, AetherUpdate.ParseSha256Text($"abc  {DigestHex.ToUpperInvariant()}  aether.zip\n"));
        Assert.Null(AetherUpdate.ParseSha256Text("no hash"));
        Assert.Null(AetherUpdate.ParseSha256Text(null));

        Assert.Equal("2.5.0", AetherUpdate.ExtractVersion("aether 2.5.0"));
        Assert.Equal("2.6.0-beta.1", AetherUpdate.ExtractVersion("aether v2.6.0-beta.1"));
        Assert.Equal("2.6.0", AetherUpdate.ExtractVersion("v2.6.0+build.5"));
        Assert.Null(AetherUpdate.ExtractVersion("unknown"));
    }

    [Fact]
    public async Task UpdateCheckReportsNewerReleaseAndMissingChecksum()
    {
        var missingEngine = Path.Combine(_root, "engines", "aether", "aether.exe");
        var releaseJson = $$"""
            {
              "tag_name": "v2.6.0",
              "draft": false,
              "assets": [
                {
                  "name": "aether-windows-x86_64.zip",
                  "browser_download_url": "https://example.test/aether.zip",
                  "size": 10,
                  "digest": "sha256:{{DigestHex}}"
                }
              ]
            }
            """;

        var handler = new FakeHandler((request, _) =>
        {
            Assert.Equal($"https://api.github.com/repos/{AetherUpdate.Repository}/releases/latest", request.RequestUri!.ToString());
            Assert.Equal("Zephyron", request.Headers.UserAgent.ToString());
            return Json(200, releaseJson);
        });

        var check = await AetherUpdate.CheckAsync(root: _root, enginePath: missingEngine, http: new HttpClient(handler));

        Assert.True(check.UpdateAvailable);
        Assert.Null(check.CurrentVersion);
        Assert.Equal("2.6.0", check.Release!.Version);
        Assert.Contains("2.6.0", check.Message);
        Assert.DoesNotContain("SHA-256", check.Message);

        var noHashJson = """
            {
              "tag_name": "v2.6.0",
              "draft": false,
              "assets": [
                {
                  "name": "aether-windows-x86_64.zip",
                  "browser_download_url": "https://example.test/aether.zip",
                  "size": 10
                }
              ]
            }
            """;

        var noHash = await AetherUpdate.CheckAsync(root: _root, enginePath: missingEngine,
            http: new HttpClient(new FakeHandler(() => Json(200, noHashJson))));

        Assert.True(noHash.UpdateAvailable);
        Assert.False(noHash.Release!.HasChecksum);
        Assert.Contains("нет SHA-256", noHash.Message);
    }

    [Fact]
    public async Task UpdateCheckFallsBackToReleasePageWhenApiRefuses()
    {
        var handler = new FakeHandler((request, call) =>
        {
            if (call == 1)
                return Json(403, "{\"message\":\"rate limit\"}");

            Assert.Equal($"https://github.com/{AetherUpdate.Repository}/releases/latest", request.RequestUri!.ToString());

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = new HttpRequestMessage(HttpMethod.Get,
                    $"https://github.com/{AetherUpdate.Repository}/releases/tag/v2.6.0"),
                Content = new StringContent("ok", Encoding.UTF8, "text/html"),
            };
        });

        var check = await AetherUpdate.CheckAsync(root: _root,
            enginePath: Path.Combine(_root, "engines", "aether", "aether.exe"), http: new HttpClient(handler));

        Assert.True(check.UpdateAvailable);
        Assert.Equal("2.6.0", check.Release!.Version);
        Assert.EndsWith("/aether-windows-x86_64.zip.sha256", check.Release.ChecksumUrl);
        Assert.True(check.Release.HasChecksum);
    }

    [Fact]
    public async Task UpdateApplyRefusesWithoutChecksumWrongSizeAndWrongHash()
    {
        var target = Path.Combine(_root, "engines", "aether", "aether.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await File.WriteAllTextAsync(target, "old engine");

        var noHash = new AetherReleaseInfo("v2.6.0", "2.6.0", "https://example.test/a.zip", 0, null, null, null, null);
        var refused = await AetherUpdate.ApplyAsync(noHash, root: _root, enginePath: target);
        Assert.False(refused.Ok);
        Assert.Contains("SHA-256", refused.Message);

        var bytes = Zip(("aether.exe", "not a real exe"), ("pt/lyrebird.exe", "helper"));
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        var wrongSize = new AetherReleaseInfo("v2.6.0", "2.6.0", "https://example.test/a.zip",
            bytes.Length + 5, hash, null, null, null);
        var sizeResult = await AetherUpdate.ApplyAsync(wrongSize, root: _root, enginePath: target,
            http: new HttpClient(new FakeHandler(() => Bytes(bytes))));
        Assert.False(sizeResult.Ok);
        Assert.Contains("байт", sizeResult.Message);

        var wrongHash = new AetherReleaseInfo("v2.6.0", "2.6.0", "https://example.test/a.zip",
            bytes.Length, new string('0', 64), null, null, null);
        var hashResult = await AetherUpdate.ApplyAsync(wrongHash, root: _root, enginePath: target,
            http: new HttpClient(new FakeHandler(() => Bytes(bytes))));
        Assert.False(hashResult.Ok);
        Assert.Contains("SHA-256 архива не совпал", hashResult.Message);

        // Верный архив, но внутри не настоящее ядро: --help не отвечает — установка отклонена, старое ядро на месте.
        var badEngine = new AetherReleaseInfo("v2.6.0", "2.6.0", "https://example.test/a.zip",
            bytes.Length, hash, null, null, null);
        var staged = await AetherUpdate.ApplyAsync(badEngine, root: _root, enginePath: target,
            settings: new AppSettings(), http: new HttpClient(new FakeHandler(() => Bytes(bytes))));
        Assert.False(staged.Ok);
        Assert.Contains("не ответило", staged.Message);
        Assert.Equal("old engine", await File.ReadAllTextAsync(target));
        Assert.False(AetherUpdate.CanRollback(_root));
    }

    [Fact]
    public async Task UpdateApplyChecksChecksumAssetAndRollbackRestoresBackup()
    {
        var targetDir = Path.Combine(_root, "engines", "aether");
        var target = Path.Combine(targetDir, "aether.exe");
        Directory.CreateDirectory(targetDir);
        await File.WriteAllTextAsync(target, "old engine");

        var bytes = Zip(("aether.exe", "not a real exe"));
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var release = new AetherReleaseInfo("v2.6.0", "2.6.0", "https://example.test/a.zip",
            bytes.Length, null, "https://example.test/a.zip.sha256", null, null);

        var handler = new FakeHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith(".sha256", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{new string('f', 64)}  aether.zip\n", Encoding.UTF8, "text/plain"),
                };

            return Bytes(bytes);
        });

        // Сумма из .sha256 не совпала с архивом — отказ до распаковки.
        var mismatch = await AetherUpdate.ApplyAsync(release, root: _root, enginePath: target,
            settings: new AppSettings(), http: new HttpClient(handler));
        Assert.False(mismatch.Ok);
        Assert.Contains("SHA-256 архива не совпал", mismatch.Message);
        Assert.Equal("old engine", await File.ReadAllTextAsync(target));

        // Откат без бэкапа честно отказывает.
        var noBackup = await AetherUpdate.RollbackAsync(root: _root, enginePath: target);
        Assert.False(noBackup.Ok);
        Assert.Contains("бэкапа", noBackup.Message);

        // Бэкап есть — откат возвращает прежний файл.
        var backup = AetherUpdate.BackupDirectory(_root);
        Directory.CreateDirectory(backup);
        await File.WriteAllTextAsync(Path.Combine(backup, "aether.exe"), "backup engine");
        Assert.True(AetherUpdate.CanRollback(_root));

        var rollback = await AetherUpdate.RollbackAsync(root: _root, enginePath: target);
        Assert.True(rollback.Ok);
        Assert.Contains("возвращено", rollback.Message);
        Assert.Equal("backup engine", await File.ReadAllTextAsync(target));
    }

    [Fact]
    public void RequiredFlagsMatchArgumentsForActiveSettings()
    {
        var settings = new AppSettings
        {
            AetherExitLoc = "!IR,RU",
            AetherNoize = "firewall",
            AetherCacheEdges = false,
            AetherStartupSecs = 30,
            AetherReconnectSecs = 10,
            AetherCarrierMode = "tor",
            AetherTorBridgeMode = "bridges",
            AetherTorBridgeLines = "obfs4 1.2.3.4:443 AAA cert=x",
            AetherTorBridgeFile = @"C:\bridges.txt",
            AetherTorRelays = "only",
            AetherTorRelayPorts = "web",
            AetherValidateSecs = 12,
        };

        foreach (var profile in Warp.Ways)
        {
            var expected = AetherService.Arguments(profile, settings, AetherWiring.Default, ipv6: true)
                .Where(a => a.StartsWith("--", StringComparison.Ordinal))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var actual = AetherUpdate.RequiredFlags(profile, settings);

            Assert.Equal(expected, actual);
            Assert.Equal(actual.Count, actual.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }
    }

    // ── Вспомогательное ──────────────────────────────────────────────────

    private static AetherWiring Wiring(int socks = 21841, int? detour = null, bool exitThrough = false,
        int carrier = SingBoxOptions.DefaultAetherCarrierPort) =>
        new(socks, detour, exitThrough, carrier);

    private static string[] Pair(IReadOnlyList<string> args, string flag)
    {
        int index = args.ToList().IndexOf(flag);

        return index < 0 || index + 1 >= args.Count ? [] : [flag, args[index + 1]];
    }

    private static IReadOnlyList<(string Flag, string Value)> Pairs(IReadOnlyList<string> args, params string[] flags)
    {
        var result = new List<(string, string)>();

        for (int i = 0; i + 1 < args.Count; i++)
        {
            if (flags.Contains(args[i], StringComparer.Ordinal))
            {
                result.Add((args[i], args[i + 1]));
                i++;
            }
        }

        return result;
    }

    private static HttpResponseMessage Json(int status, string body) => new((HttpStatusCode)status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage Bytes(byte[] body) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(body),
    };

    private static byte[] Zip(params (string Name, string Text)[] entries)
    {
        using var stream = new MemoryStream();

        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in entries)
            {
                var entry = archive.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(text);
            }
        }

        return stream.ToArray();
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, int, HttpResponseMessage> _answer;
        private int _calls;

        public FakeHandler(Func<HttpRequestMessage, int, HttpResponseMessage> answer)
        {
            _answer = answer;
        }

        public FakeHandler(Func<HttpResponseMessage> answer) : this((_, _) => answer())
        {
        }

        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : this((request, _) => answer(request))
        {
        }

        public List<string> Urls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Urls.Add(request.RequestUri?.ToString() ?? string.Empty);
            var call = Interlocked.Increment(ref _calls);
            return Task.FromResult(_answer(request, call));
        }
    }
}
