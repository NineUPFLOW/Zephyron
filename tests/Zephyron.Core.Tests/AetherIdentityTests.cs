using Zephyron.Subscriptions;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>
/// Конвертация своего файла WARP в запись движка aether.
/// </summary>
/// <remarks>
/// Состав полей — §5.3 в <c>docs/aether.md</c>: поля <c>[Interface]</c> и
/// <c>[Peer]</c> ложатся в ключи записи, токены чужой записи — пустые строки.
/// Формат файлов снят с warp+ и wireproxy: идентификатор записи Cloudflare
/// зовётся и <c>Reserved</c>, и <c>ClientID</c>.
/// </remarks>
public sealed class AetherIdentityTests
{
    private const string Conf = """
        [Interface]
        PrivateKey = AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=
        Address = 172.16.0.2/32, 2606:4700:110:8fff:ffff:ffff:ffff:1/128
        DNS = 1.1.1.1
        MTU = 1280
        Reserved = QUFB

        [Peer]
        PublicKey = BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB=
        AllowedIPs = 0.0.0.0/0, ::/0
        Endpoint = 162.159.192.1:2408
        """;

    /// <summary>Поля файла ложатся в запись; токены чужой записи — пустые строки.</summary>
    [Fact]
    public void WarpConfBecomesTheEngineIdentity()
    {
        Assert.True(AetherIdentity.TryFromWarpConf(Conf, out var toml, out var error), error);

        Assert.Contains("device_id = \"\"", toml);
        Assert.Contains("access_token = \"\"", toml);
        Assert.Contains("ipv4 = \"172.16.0.2\"", toml);
        Assert.Contains("ipv6 = \"2606:4700:110:8fff:ffff:ffff:ffff:1\"", toml);
        Assert.Contains("wg_private_key = \"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=\"", toml);
        Assert.Contains("wg_peer_public_key = \"BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB=\"", toml);
        Assert.Contains("client_id = \"QUFB\"", toml);
        Assert.Contains("assigned_endpoint = \"162.159.192.1:2408\"", toml);

        // Маски не едут: адрес в туннель, не правило маршрута.
        Assert.DoesNotContain("/32", toml);
        Assert.DoesNotContain("/128", toml);
    }

    /// <summary>
    /// Без клиентского идентификатора — отказ с объяснением: рукопожатие
    /// проходит, данные — нет, то же поле <c>reserved</c>, из-за которого
    /// WireGuard-выход не работал в sing-box.
    /// </summary>
    [Fact]
    public void WarpConfWithoutClientIdIsRefusedWithExplanation()
    {
        var noId = Conf.Replace("Reserved = QUFB", "");

        Assert.False(AetherIdentity.TryFromWarpConf(noId, out var toml, out var error));

        Assert.Null(toml);
        Assert.Contains("клиентского идентификатора", error);
        Assert.Contains("aether", error);
    }

    /// <summary>Идентификатор зовётся и ClientID: файлы warp+ и wireproxy пишут так.</summary>
    [Fact]
    public void ClientIdIsAcceptedUnderItsOtherName()
    {
        var named = Conf.Replace("Reserved = QUFB", "").Replace(
            "MTU = 1280", "MTU = 1280\r\nClientID = QkFB");

        Assert.True(AetherIdentity.TryFromWarpConf(named, out var toml, out _));
        Assert.Contains("client_id = \"QkFB\"", toml);
    }

    /// <summary>Без настроек WireGuard — отказ, а не пустая запись.</summary>
    [Fact]
    public void WreckedConfIsRefused()
    {
        Assert.False(AetherIdentity.TryFromWarpConf("не файл WARP", out var toml, out var error));

        Assert.Null(toml);
        Assert.Contains("WireGuard", error);
    }
}
