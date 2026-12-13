using System.Net;
using Zephyron.Proxy;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>Подсеть TUN (отчёт 13.12): занятую чужим адаптером (Hyper-V) не берём.</summary>
public sealed class TunSubnetTests
{
    [Fact]
    public void The_usual_subnet_stays_when_it_is_free()
    {
        Assert.Equal("172.19.0.1/30", TunSubnet.Pick([(IPAddress.Parse("192.168.31.20"), 24), (IPAddress.Loopback, 8)]));
    }

    [Fact]
    public void Hyper_v_default_switch_on_our_subnet_moves_the_tunnel()
    {
        // Default Switch взял 172.19.0.0/20 — в нём и наш 172.19.0.1.
        Assert.Equal("10.255.255.253/30", TunSubnet.Pick([(IPAddress.Parse("172.19.0.1"), 20)]));
    }

    [Fact]
    public void Every_taken_candidate_is_skipped()
    {
        Assert.Equal("192.168.255.253/30", TunSubnet.Pick([(IPAddress.Parse("172.19.10.1"), 16), (IPAddress.Parse("10.0.0.5"), 8)]));
    }
}
