using System.Net;
using Zephyron.Proxy;
using Zephyron.Subscriptions;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>Имя сервера с молчащими адресами идёт в движок отвечающим адресом.</summary>
public sealed class ServerReachTests
{
    private static ProxyServer Server(string host, string transport = "tcp") =>
        new() { Tag = host, Host = host, Port = 443, Protocol = ProxyProtocol.Vless, Credential = "x", Transport = transport };

    private static readonly IPAddress Dead = IPAddress.Parse("203.0.113.4"), Alive = IPAddress.Parse("203.0.113.56");

    private static Task<IReadOnlyDictionary<string, string>> Live(params ProxyServer[] servers) =>
        ServerReach.LiveAsync(servers, TimeSpan.FromSeconds(2), CancellationToken.None,
            (host, _) => Task.FromResult(host switch
            {
                "mixed.example" => new[] { Dead, Alive },
                "allgood.example" => new[] { Alive, IPAddress.Parse("203.0.113.57") },
                "alldead.example" => new[] { Dead, IPAddress.Parse("203.0.113.5") },
                _ => new[] { Alive },
            }),
            (address, _, _) => Task.FromResult(!address.Equals(Dead) && !address.ToString().EndsWith(".5", StringComparison.Ordinal)));

    [Fact]
    public async Task Only_names_with_silent_addresses_get_the_answering_one()
    {
        var live = await Live(Server("mixed.example"), Server("allgood.example"), Server("alldead.example"),
            Server("single.example"), Server("203.0.113.9"), Server("mixed.example", transport: "ws"));

        Assert.Equal("203.0.113.56", Assert.Single(live).Value);
        Assert.Equal("mixed.example", live.Keys.Single());
    }

    [Fact]
    public async Task Websocket_servers_are_not_probed() =>
        Assert.Empty(await Live(Server("mixed.example", transport: "ws")));
}
