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

    /// <summary>WireGuard — третий: свой скан по режиму из настроек, с keepalive.</summary>
    [Fact]
    public void WireGuardKeepsAliveAndScansBySettings()
    {
        var args = AetherService.Arguments(Warp.AetherProfile.WireGuard, new AppSettings(), Wiring(), ipv6: false);

        Assert.Contains("--warp", args);
        Assert.Contains("--keepalive", args);
        Assert.Equal(new[] { "--scan", "turbo" }, Pair(args, "--scan"));
        Assert.DoesNotContain("--masque", args);
        Assert.Contains("-4", args);
    }

    /// <summary>Каждый профиль — свой протокол и транспорт; H2/H3 — только у TLS-профилей.</summary>
    [Theory]
    [InlineData(Warp.AetherProfile.MasqueH2, "--masque", "--h2", null)]
    [InlineData(Warp.AetherProfile.MasqueH3, "--masque", "--h3", null)]
    [InlineData(Warp.AetherProfile.WireGuard, "--warp", null, null)]
    [InlineData(Warp.AetherProfile.GoolH2, "--gool", "--h2", null)]
    [InlineData(Warp.AetherProfile.GoolH3, "--gool", "--h3", null)]
    [InlineData(Warp.AetherProfile.GoolClassic, "--gool-classic", null, null)]
    [InlineData(Warp.AetherProfile.MimH2, "--mim", "--h2", null)]
    [InlineData(Warp.AetherProfile.MimH3, "--mim", "--h3", null)]
    public void ProfileSelectsProtocolAndTransport(Warp.AetherProfile profile, string protocol, string? transport, string? absent)
    {
        var args = AetherService.Arguments(profile, new AppSettings(), Wiring(), ipv6: true);

        Assert.Contains(protocol, args);
        Assert.Contains("--scan", args);

        if (transport is not null)
            Assert.Contains(transport, args);

        if (absent is not null)
            Assert.DoesNotContain(absent, args);

        // Чужой протокол не просачивается.
        foreach (var other in new[] { "--masque", "--warp", "--gool", "--gool-classic", "--mim" })
        {
            if (other != protocol)
                Assert.DoesNotContain(other, args);
        }

        if (profile is Warp.AetherProfile.WireGuard or Warp.AetherProfile.GoolClassic)
        {
            Assert.DoesNotContain("--h2", args);
            Assert.DoesNotContain("--h3", args);
        }
        else
        {
            Assert.Contains(profile is Warp.AetherProfile.MasqueH3 or Warp.AetherProfile.GoolH3 or Warp.AetherProfile.MimH3 ? "--h3" : "--h2", args);
            Assert.DoesNotContain(profile is Warp.AetherProfile.MasqueH3 or Warp.AetherProfile.GoolH3 or Warp.AetherProfile.MimH3 ? "--h2" : "--h3", args);
        }
    }

    /// <summary>Вышестоящий прокси — только TCP, поэтому H3-профиль через него идёт по HTTP/2.</summary>
    [Fact]
    public void UpstreamForcesHttp2AndSuppressesHandshakeVia()
    {
        var args = AetherService.Arguments(Warp.AetherProfile.MasqueH3,
            new AppSettings
            {
                AetherUpstreamProxy = "socks5://127.0.0.1:1080",
                AetherHandshakeVia = "DE",
                AetherTlsCiphers = "ECDHE-RSA-AES128-GCM-SHA256",
            }, Wiring(), ipv6: true);

        Assert.Contains("--h2", args);
        Assert.DoesNotContain("--h3", args);
        Assert.Equal(new[] { "--upstream", "socks5://127.0.0.1:1080" }, Pair(args, "--upstream"));
        Assert.DoesNotContain("--handshake-via", args);
        Assert.Equal(new[] { "--tls-ciphers", "ECDHE-RSA-AES128-GCM-SHA256" }, Pair(args, "--tls-ciphers"));

        // Мусорный URL не становится --upstream и не отбирает H3 у профиля.
        var direct = AetherService.Arguments(Warp.AetherProfile.MasqueH3,
            new AppSettings { AetherUpstreamProxy = "ftp://example.com" }, Wiring(), ipv6: true);

        Assert.DoesNotContain("--upstream", direct);
        Assert.Contains("--h3", direct);
    }

    /// <summary>Handshake-via — код страны или URL, только у H3 и не с -6.</summary>
    [Fact]
    public void HandshakeViaOnlyForHttp3AndIpv4OrDual()
    {
        var de = AetherService.Arguments(Warp.AetherProfile.MasqueH3,
            new AppSettings { AetherHandshakeVia = "de" }, Wiring(), ipv6: true);

        Assert.Equal(new[] { "--handshake-via", "DE" }, Pair(de, "--handshake-via"));

        var url = AetherService.Arguments(Warp.AetherProfile.MasqueH3,
            new AppSettings { AetherHandshakeVia = "socks5://127.0.0.1:1080" }, Wiring(), ipv6: true);

        Assert.Equal(new[] { "--handshake-via", "socks5://127.0.0.1:1080" }, Pair(url, "--handshake-via"));

        var h2 = AetherService.Arguments(Warp.AetherProfile.MasqueH2,
            new AppSettings { AetherHandshakeVia = "DE" }, Wiring(), ipv6: true);

        Assert.DoesNotContain("--handshake-via", h2);

        var ipv6 = AetherService.Arguments(Warp.AetherProfile.MasqueH3,
            new AppSettings { AetherHandshakeVia = "DE", AetherIpVersion = "6" }, Wiring(), ipv6: true);

        Assert.DoesNotContain("--handshake-via", ipv6);
        Assert.Contains("-6", ipv6);
    }

    /// <summary>Новые настройки движка становятся флагами ровно в своём значении.</summary>
    [Fact]
    public void ExtendedSettingsBecomeFlags()
    {
        var settings = new AppSettings
        {
            AetherNoize = "gfw",
            AetherIpVersion = "6",
            AetherExitLoc = "nl",
            AetherExitLocSecs = 45,
            AetherFragmentSize = "32-64",
            AetherFragmentDelay = "5-15",
            AetherMasqueSni = "example.com",
            AetherEch = true,
            AetherEchDns = "https://dns.example/dns-query",
            AetherEchDomain = "example.com",
            AetherTlsVerify = true,
            AetherTlsCiphers = "ECDHE-RSA-AES128-GCM-SHA256",
            AetherTls13Ciphers = "TLS_AES_128_GCM_SHA256",
            AetherTlsGroups = "X25519:P-256",
            AetherTlsKeyShares = "X25519",
            AetherTlsSigalgs = "ecdsa_secp256r1_sha256",
            AetherTlsAlps = "new",
            AetherDisableGrease = true,
            AetherDisableOcspStapling = true,
            AetherDisableSct = true,
            AetherDisableSessionTicket = true,
            AetherDisableExtensionPermutation = true,
            AetherEnableEchGrease = true,
            AetherValidateSecs = 20,
            AetherStartupSecs = 45,
            AetherReconnectSecs = 5,
            AetherLogLevel = "debug",
        };

        var args = AetherService.Arguments(Warp.AetherProfile.MasqueH2, settings, Wiring(), ipv6: true);

        Assert.Equal(new[] { "--log-level", "debug" }, Pair(args, "--log-level"));
        Assert.Equal(new[] { "--scan", "turbo" }, Pair(args, "--scan"));
        Assert.Equal(new[] { "--noize", "gfw" }, Pair(args, "--noize"));
        Assert.Contains("-6", args);
        Assert.Equal(new[] { "--exit-loc", "NL" }, Pair(args, "--exit-loc"));
        Assert.Equal(new[] { "--exit-loc-secs", "45" }, Pair(args, "--exit-loc-secs"));
        Assert.Contains("--fragment", args);
        Assert.Equal(new[] { "--fragment-size", "32-64" }, Pair(args, "--fragment-size"));
        Assert.Equal(new[] { "--fragment-delay", "5-15" }, Pair(args, "--fragment-delay"));
        Assert.Equal(new[] { "--masque-sni", "example.com" }, Pair(args, "--masque-sni"));
        Assert.Equal(new[] { "--ech", "auto" }, Pair(args, "--ech"));
        Assert.Equal(new[] { "--ech-dns", "https://dns.example/dns-query" }, Pair(args, "--ech-dns"));
        Assert.Equal(new[] { "--ech-domain", "example.com" }, Pair(args, "--ech-domain"));
        Assert.Contains("--tls-verify", args);
        Assert.Equal(new[] { "--tls-ciphers", "ECDHE-RSA-AES128-GCM-SHA256" }, Pair(args, "--tls-ciphers"));
        Assert.Equal(new[] { "--tls13-ciphers", "TLS_AES_128_GCM_SHA256" }, Pair(args, "--tls13-ciphers"));
        Assert.Equal(new[] { "--tls-groups", "X25519:P-256" }, Pair(args, "--tls-groups"));
        Assert.Equal(new[] { "--tls-key-shares", "X25519" }, Pair(args, "--tls-key-shares"));
        Assert.Equal(new[] { "--tls-sigalgs", "ecdsa_secp256r1_sha256" }, Pair(args, "--tls-sigalgs"));
        Assert.Equal(new[] { "--tls-alps", "new" }, Pair(args, "--tls-alps"));
        Assert.Contains("--disable-grease", args);
        Assert.Contains("--disable-ocsp-stapling", args);
        Assert.Contains("--disable-sct", args);
        Assert.Contains("--disable-session-ticket", args);
        Assert.Contains("--disable-extension-permutation", args);
        Assert.Contains("--enable-ech-grease", args);
        Assert.Equal(new[] { "--validate-secs", "20" }, Pair(args, "--validate-secs"));
        Assert.Equal(new[] { "--startup-secs", "45" }, Pair(args, "--startup-secs"));
        Assert.Equal(new[] { "--reconnect-secs", "5" }, Pair(args, "--reconnect-secs"));
    }

    /// <summary>TLS 1.2-настройки не едут в H3: QUIC несёт только TLS 1.3.</summary>
    [Fact]
    public void Http3SkipsTls12OnlyAndNoiseAllowsAuto()
    {
        var settings = new AppSettings
        {
            AetherTlsCiphers = "ECDHE-RSA-AES128-GCM-SHA256",
            AetherTlsGroups = "X25519",
            AetherTls13Ciphers = "TLS_AES_128_GCM_SHA256",
            AetherTlsKeyShares = "X25519",
            AetherTlsSigalgs = "ecdsa_secp256r1_sha256",
            AetherTlsAlps = "old",
            AetherDisableGrease = true,
            AetherDisableOcspStapling = true,
            AetherDisableSct = true,
            AetherDisableSessionTicket = true,
            AetherDisableExtensionPermutation = true,
            AetherEnableEchGrease = true,
            AetherNoize = "auto",
        };

        var args = AetherService.Arguments(Warp.AetherProfile.MasqueH3, settings, Wiring(), ipv6: true);

        Assert.DoesNotContain("--tls-ciphers", args);
        Assert.DoesNotContain("--tls-groups", args);
        Assert.Equal(new[] { "--tls13-ciphers", "TLS_AES_128_GCM_SHA256" }, Pair(args, "--tls13-ciphers"));
        Assert.Equal(new[] { "--tls-key-shares", "X25519" }, Pair(args, "--tls-key-shares"));
        Assert.Equal(new[] { "--tls-sigalgs", "ecdsa_secp256r1_sha256" }, Pair(args, "--tls-sigalgs"));
        Assert.Equal(new[] { "--tls-alps", "old" }, Pair(args, "--tls-alps"));
        Assert.Contains("--disable-grease", args);
        Assert.Contains("--disable-ocsp-stapling", args);
        Assert.Contains("--disable-sct", args);
        Assert.Contains("--disable-session-ticket", args);
        Assert.Contains("--disable-extension-permutation", args);
        Assert.Contains("--enable-ech-grease", args);
        Assert.DoesNotContain("--noize", args);
    }

    /// <summary>Свои узлы многошаговых профилей отменяют скан; gool ещё и NAT64.</summary>
    [Fact]
    public void CustomPeersReplaceScanForMultiHopProfiles()
    {
        var classic = AetherService.Arguments(Warp.AetherProfile.GoolClassic,
            new AppSettings { AetherWiwOuterPeer = "162.159.192.1:2408", AetherWiwInnerPeer = "188.114.96.1:2408" },
            Wiring(), ipv6: true);

        Assert.Equal(new[] { "--wiw-outer", "162.159.192.1:2408" }, Pair(classic, "--wiw-outer"));
        Assert.Equal(new[] { "--wiw-inner", "188.114.96.1:2408" }, Pair(classic, "--wiw-inner"));
        Assert.DoesNotContain("--scan", classic);
        Assert.DoesNotContain("--peer", classic);

        var mim = AetherService.Arguments(Warp.AetherProfile.MimH2,
            new AppSettings { AetherMimOuterPeer = "162.159.192.1:2408", AetherMimInnerPeer = "188.114.96.1:2408" },
            Wiring(), ipv6: true);

        Assert.Equal(new[] { "--mim-outer", "162.159.192.1:2408" }, Pair(mim, "--mim-outer"));
        Assert.Equal(new[] { "--mim-inner", "188.114.96.1:2408" }, Pair(mim, "--mim-inner"));
        Assert.DoesNotContain("--scan", mim);
        Assert.Contains("--h2", mim);

        var gool = AetherService.Arguments(Warp.AetherProfile.GoolH3,
            new AppSettings { AetherGoolPeer = "188.114.96.1:2408", AetherGoolNat64 = "auto", AetherManualPeer = "162.159.192.1:2408" },
            Wiring(), ipv6: true);

        Assert.Equal(new[] { "--gool-peer", "188.114.96.1:2408" }, Pair(gool, "--gool-peer"));
        Assert.Equal(new[] { "--peer", "162.159.192.1:2408" }, Pair(gool, "--peer"));
        Assert.Equal(new[] { "--nat64", "auto" }, Pair(gool, "--nat64"));
        Assert.DoesNotContain("--scan", gool);

        var nat64List = AetherService.Arguments(Warp.AetherProfile.GoolH2,
            new AppSettings { AetherGoolNat64 = "nl,gb" }, Wiring(), ipv6: true);

        Assert.Equal(new[] { "--nat64", "NL,GB" }, Pair(nat64List, "--nat64"));
        Assert.DoesNotContain("--peer", nat64List);

        // У классического gool NAT64 не его флаг.
        var classicNat = AetherService.Arguments(Warp.AetherProfile.GoolClassic,
            new AppSettings { AetherGoolNat64 = "NL" }, Wiring(), ipv6: true);

        Assert.DoesNotContain("--nat64", classicNat);
    }

    /// <summary>Фрагментация WireGuard и ручной узел WireGuard.</summary>
    [Fact]
    public void WireGuardFragmentAndManualPeer()
    {
        var args = AetherService.Arguments(Warp.AetherProfile.WireGuard,
            new AppSettings
            {
                AetherFragmentWireguard = true,
                AetherFragmentSize = "8-16",
                AetherFragmentDelay = "1-4",
                AetherManualPeer = "162.159.192.1:2408",
            }, Wiring(), ipv6: false);

        Assert.Contains("--fragment", args);
        Assert.Equal(new[] { "--fragment-size", "8-16" }, Pair(args, "--fragment-size"));
        Assert.Equal(new[] { "--fragment-delay", "1-4" }, Pair(args, "--fragment-delay"));
        Assert.Equal(new[] { "--wg-peer", "162.159.192.1:2408" }, Pair(args, "--wg-peer"));
        Assert.DoesNotContain("--scan", args);

        // Свой файл важнее ручного узла из настроек.
        var own = AetherService.Arguments(Warp.AetherProfile.WireGuard,
            new AppSettings { AetherManualPeer = "188.114.96.1:2408" }, Wiring(), ipv6: false, wgPeer: "162.159.192.1:2408");

        Assert.Equal(new[] { "--wg-peer", "162.159.192.1:2408" }, Pair(own, "--wg-peer"));
    }

    /// <summary>MTU, validate, профиль ресурсов и статистика идут переменными окружения.</summary>
    [Fact]
    public void EnvironmentCarriesMtuValidatePerfAndStats()
    {
        var defaults = AetherService.Environment(Warp.AetherProfile.MasqueH2, new AppSettings());

        Assert.Equal("1280", defaults["AETHER_MASQUE_MTU"]);
        Assert.Equal("12", defaults["AETHER_MASQUE_VALIDATE_SECS"]);
        Assert.Equal("12", defaults["AETHER_WG_VALIDATE_SECS"]);
        Assert.False(defaults.ContainsKey("AETHER_WG_MTU"));
        Assert.False(defaults.ContainsKey("AETHER_PERF_PROFILE"));
        Assert.False(defaults.ContainsKey("AETHER_STATS"));
        Assert.False(defaults.ContainsKey("AETHER_STATS_SECS"));

        var wg = AetherService.Environment(Warp.AetherProfile.WireGuard, new AppSettings
        {
            AetherMtu = 1300,
            AetherValidateSecs = 20,
            AetherPerfProfile = "high",
            AetherStats = true,
            AetherStatsSecs = 30,
        });

        Assert.Equal("1300", wg["AETHER_MASQUE_MTU"]);
        Assert.Equal("1300", wg["AETHER_WG_MTU"]);
        Assert.Equal("20", wg["AETHER_MASQUE_VALIDATE_SECS"]);
        Assert.Equal("20", wg["AETHER_WG_VALIDATE_SECS"]);
        Assert.Equal("high", wg["AETHER_PERF_PROFILE"]);
        Assert.Equal("1", wg["AETHER_STATS"]);
        Assert.Equal("30", wg["AETHER_STATS_SECS"]);

        var clamped = AetherService.Environment(Warp.AetherProfile.MasqueH3, new AppSettings
        {
            AetherMtu = 5000,
            AetherValidateSecs = 0,
            AetherPerfProfile = "auto",
            AetherStatsSecs = 0,
        });

        Assert.Equal("1380", clamped["AETHER_MASQUE_MTU"]);
        Assert.Equal("12", clamped["AETHER_MASQUE_VALIDATE_SECS"]);
        Assert.False(clamped.ContainsKey("AETHER_PERF_PROFILE"));
        Assert.False(clamped.ContainsKey("AETHER_STATS"));
    }

    /// <summary>Старые настройки без полей aether читаются умолчаниями, новые — переживают запись.</summary>
    [Fact]
    public void ExtendedSettingsAreBackwardCompatibleAndRoundTrip()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "zephyron.json");

        try
        {
            File.WriteAllText(path, """{"WarpEnabled": true, "AetherScanMode": "thorough"}""");

            var old = AppSettings.Load(path);

            Assert.True(old.WarpEnabled);
            Assert.Equal("thorough", old.AetherScanMode);
            Assert.Equal("auto", old.AetherNoize);
            Assert.Equal("auto", old.AetherIpVersion);
            Assert.Equal(1280, old.AetherMtu);
            Assert.Equal("16-32", old.AetherFragmentSize);
            Assert.Equal("2-10", old.AetherFragmentDelay);
            Assert.Equal(12, old.AetherValidateSecs);
            Assert.Equal("info", old.AetherLogLevel);
            Assert.Equal("auto", old.AetherPerfProfile);
            Assert.False(old.AetherEch);
            Assert.False(old.AetherFragmentWireguard);

            var custom = new AppSettings
            {
                AetherNoize = "gfw",
                AetherIpVersion = "dual",
                AetherMtu = 1320,
                AetherFragmentSize = "32-64",
                AetherFragmentDelay = "4-8",
                AetherFragmentWireguard = true,
                AetherValidateSecs = 25,
                AetherStartupSecs = 40,
                AetherReconnectSecs = 7,
                AetherExitLoc = "DE",
                AetherExitLocSecs = 90,
                AetherMasqueSni = "example.com",
                AetherHandshakeVia = "NL",
                AetherGoolPeer = "188.114.96.1:2408",
                AetherGoolNat64 = "auto",
                AetherManualPeer = "162.159.192.1:2408",
                AetherWiwOuterPeer = "162.159.192.1:2408",
                AetherWiwInnerPeer = "188.114.96.1:2408",
                AetherMimOuterPeer = "162.159.192.1:2408",
                AetherMimInnerPeer = "188.114.96.1:2408",
                AetherUpstreamProxy = "socks5://127.0.0.1:1080",
                AetherEch = true,
                AetherEchDns = "https://dns.example/dns-query",
                AetherEchDomain = "example.com",
                AetherTlsVerify = true,
                AetherTlsCiphers = "ECDHE-RSA-AES128-GCM-SHA256",
                AetherTls13Ciphers = "TLS_AES_128_GCM_SHA256",
                AetherTlsGroups = "X25519",
                AetherTlsSigalgs = "ecdsa_secp256r1_sha256",
                AetherTlsKeyShares = "X25519",
                AetherTlsAlps = "new",
                AetherDisableGrease = true,
                AetherDisableOcspStapling = true,
                AetherDisableSct = true,
                AetherDisableSessionTicket = true,
                AetherDisableExtensionPermutation = true,
                AetherEnableEchGrease = true,
                AetherLogLevel = "debug",
                AetherPerfProfile = "high",
                AetherStats = true,
                AetherStatsSecs = 15,
            };

            custom.Save(path);
            var loaded = AppSettings.Load(path);

            Assert.Equal(custom.AetherNoize, loaded.AetherNoize);
            Assert.Equal(custom.AetherIpVersion, loaded.AetherIpVersion);
            Assert.Equal(custom.AetherMtu, loaded.AetherMtu);
            Assert.Equal(custom.AetherFragmentSize, loaded.AetherFragmentSize);
            Assert.Equal(custom.AetherFragmentDelay, loaded.AetherFragmentDelay);
            Assert.Equal(custom.AetherFragmentWireguard, loaded.AetherFragmentWireguard);
            Assert.Equal(custom.AetherValidateSecs, loaded.AetherValidateSecs);
            Assert.Equal(custom.AetherStartupSecs, loaded.AetherStartupSecs);
            Assert.Equal(custom.AetherReconnectSecs, loaded.AetherReconnectSecs);
            Assert.Equal(custom.AetherExitLoc, loaded.AetherExitLoc);
            Assert.Equal(custom.AetherExitLocSecs, loaded.AetherExitLocSecs);
            Assert.Equal(custom.AetherMasqueSni, loaded.AetherMasqueSni);
            Assert.Equal(custom.AetherHandshakeVia, loaded.AetherHandshakeVia);
            Assert.Equal(custom.AetherGoolPeer, loaded.AetherGoolPeer);
            Assert.Equal(custom.AetherGoolNat64, loaded.AetherGoolNat64);
            Assert.Equal(custom.AetherManualPeer, loaded.AetherManualPeer);
            Assert.Equal(custom.AetherWiwOuterPeer, loaded.AetherWiwOuterPeer);
            Assert.Equal(custom.AetherWiwInnerPeer, loaded.AetherWiwInnerPeer);
            Assert.Equal(custom.AetherMimOuterPeer, loaded.AetherMimOuterPeer);
            Assert.Equal(custom.AetherMimInnerPeer, loaded.AetherMimInnerPeer);
            Assert.Equal(custom.AetherUpstreamProxy, loaded.AetherUpstreamProxy);
            Assert.Equal(custom.AetherEch, loaded.AetherEch);
            Assert.Equal(custom.AetherEchDns, loaded.AetherEchDns);
            Assert.Equal(custom.AetherEchDomain, loaded.AetherEchDomain);
            Assert.Equal(custom.AetherTlsVerify, loaded.AetherTlsVerify);
            Assert.Equal(custom.AetherTlsCiphers, loaded.AetherTlsCiphers);
            Assert.Equal(custom.AetherTls13Ciphers, loaded.AetherTls13Ciphers);
            Assert.Equal(custom.AetherTlsGroups, loaded.AetherTlsGroups);
            Assert.Equal(custom.AetherTlsSigalgs, loaded.AetherTlsSigalgs);
            Assert.Equal(custom.AetherTlsKeyShares, loaded.AetherTlsKeyShares);
            Assert.Equal(custom.AetherTlsAlps, loaded.AetherTlsAlps);
            Assert.Equal(custom.AetherDisableGrease, loaded.AetherDisableGrease);
            Assert.Equal(custom.AetherDisableOcspStapling, loaded.AetherDisableOcspStapling);
            Assert.Equal(custom.AetherDisableSct, loaded.AetherDisableSct);
            Assert.Equal(custom.AetherDisableSessionTicket, loaded.AetherDisableSessionTicket);
            Assert.Equal(custom.AetherDisableExtensionPermutation, loaded.AetherDisableExtensionPermutation);
            Assert.Equal(custom.AetherEnableEchGrease, loaded.AetherEnableEchGrease);
            Assert.Equal(custom.AetherLogLevel, loaded.AetherLogLevel);
            Assert.Equal(custom.AetherPerfProfile, loaded.AetherPerfProfile);
            Assert.Equal(custom.AetherStats, loaded.AetherStats);
            Assert.Equal(custom.AetherStatsSecs, loaded.AetherStatsSecs);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Порядок способов: первая тройка на месте, новые транспорты следом; цели регистрации.</summary>
    [Fact]
    public void WaysKeepLegacyIndexesAndMapRegisterTargets()
    {
        Assert.Equal(8, Warp.Ways.Count);
        Assert.Equal(Warp.AetherProfile.MasqueH2, Warp.Ways[0]);
        Assert.Equal(Warp.AetherProfile.MasqueH3, Warp.Ways[1]);
        Assert.Equal(Warp.AetherProfile.WireGuard, Warp.Ways[2]);
        Assert.Equal(2, Warp.WireGuardWay);

        Assert.Equal("masque", Warp.RegisterTarget(Warp.AetherProfile.MasqueH2));
        Assert.Equal("masque", Warp.RegisterTarget(Warp.AetherProfile.MasqueH3));
        Assert.Equal("wg", Warp.RegisterTarget(Warp.AetherProfile.WireGuard));
        Assert.Equal("gool", Warp.RegisterTarget(Warp.AetherProfile.GoolH2));
        Assert.Equal("gool", Warp.RegisterTarget(Warp.AetherProfile.GoolH3));
        Assert.Equal("gool-classic", Warp.RegisterTarget(Warp.AetherProfile.GoolClassic));
        Assert.Equal("mim", Warp.RegisterTarget(Warp.AetherProfile.MimH2));
        Assert.Equal("mim", Warp.RegisterTarget(Warp.AetherProfile.MimH3));

        for (var way = 0; way < Warp.Ways.Count; way++)
            Assert.False(string.IsNullOrWhiteSpace(Warp.DescribeWay(way)));
    }

    /// <summary>Записи для новых профилей: пары gool/MM и классического WARP-in-WARP.</summary>
    [Fact]
    public void IdentityValidityCoversNewProfileLayouts()
    {
        var dir = Path.Combine(_root, "identity-profiles");
        Directory.CreateDirectory(dir);

        string pem = "-----BEGIN CERTIFICATE" + "-----";
        string key = "-----BEGIN PRIVATE" + " KEY-----";
        var issued = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds();

        var masque = $"""
            device_id = "x"
            access_token = "y"
            cert_pem = "{pem}"
            key_pem = "{key}"
            cert_issued_at = {issued}
            """;

        var warp = """
            device_id = "x"
            access_token = "y"
            wg_private_key = "z"
            wg_peer_public_key = "p"
            client_id = "c"
            """;

        foreach (var profile in Warp.Ways)
            Assert.False(AetherIdentity.HasValidFor(dir, profile));

        File.WriteAllText(AetherIdentity.MasquePath(dir), masque);

        Assert.True(AetherIdentity.HasValidFor(dir, Warp.AetherProfile.MasqueH2));
        Assert.True(AetherIdentity.HasValidFor(dir, Warp.AetherProfile.MasqueH3));
        Assert.False(AetherIdentity.HasValidFor(dir, Warp.AetherProfile.GoolH2));
        Assert.False(AetherIdentity.HasValidFor(dir, Warp.AetherProfile.MimH2));
        Assert.False(AetherIdentity.HasValidFor(dir, Warp.AetherProfile.WireGuard));
        Assert.False(AetherIdentity.HasValidFor(dir, Warp.AetherProfile.GoolClassic));

        File.WriteAllText(Path.Combine(dir, AetherIdentity.GoolMasqueFile), warp);

        Assert.True(AetherIdentity.HasValidFor(dir, Warp.AetherProfile.GoolH2));
        Assert.True(AetherIdentity.HasValidFor(dir, Warp.AetherProfile.GoolH3));
        Assert.False(AetherIdentity.HasValidFor(dir, Warp.AetherProfile.MimH2));

        File.WriteAllText(Path.Combine(dir, AetherIdentity.MasqueSecondaryFile), masque);

        Assert.True(AetherIdentity.HasValidFor(dir, Warp.AetherProfile.MimH2));
        Assert.True(AetherIdentity.HasValidFor(dir, Warp.AetherProfile.MimH3));
        Assert.False(AetherIdentity.HasValidFor(dir, Warp.AetherProfile.WireGuard));
        Assert.False(AetherIdentity.HasValidFor(dir, Warp.AetherProfile.GoolClassic));

        File.WriteAllText(AetherIdentity.WarpPath(dir), warp);

        Assert.True(AetherIdentity.HasValidFor(dir, Warp.AetherProfile.WireGuard));
        Assert.False(AetherIdentity.HasValidFor(dir, Warp.AetherProfile.GoolClassic));

        File.WriteAllText(Path.Combine(dir, AetherIdentity.SecondaryFile), warp);

        Assert.True(AetherIdentity.HasValidFor(dir, Warp.AetherProfile.GoolClassic));
    }

    private static string[] Pair(IReadOnlyList<string> args, string flag)
    {
        var index = -1;

        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] == flag)
            {
                index = i;
                break;
            }
        }

        Assert.True(index >= 0, $"нет флага {flag} в: {string.Join(' ', args)}");
        Assert.True(index + 1 < args.Count, $"у флага {flag} нет значения в: {string.Join(' ', args)}");

        return [args[index], args[index + 1]];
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

        // Так проводка и пишется, когда страна не выбрана: "DetourPort": null.
        // Раньше TryGetInt32 на null бросал, и aether не запускался вовсе.
        AetherWiring.Save(path, new AetherWiring(21850, null, false));
        Assert.Equal(new AetherWiring(21850, null, false), AetherWiring.Load(path));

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
