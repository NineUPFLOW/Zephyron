using System.Net;
using Xunit;
using Zephyron.Supervisor;

namespace Zephyron.Core.Tests;

public sealed class ConnectionLifecycleTests
{
    [Fact]
    public void RegistersAndReleasesNativeNotification()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(6, 2)) return;
        using var listener = new ConnectionLifecycle(null);
        listener.Listen();
        Assert.True(listener.Listening);
        listener.Dispose();
        Assert.False(listener.Listening);
    }

    [Fact]
    public void WakeAndNetworkEventsAreCoalesced()
    {
        using var listener = new ConnectionLifecycle("a");
        Assert.False(listener.Changed("a"));
        listener.Signal(4);
        Assert.True(listener.Sleeping);
        listener.Signal(18);
        Assert.False(listener.Sleeping);
        Assert.True(listener.Changed("b"));
        listener.Signal(7);
        Assert.False(listener.Changed("b"));
        Assert.False(listener.Changed(null));
        Assert.True(listener.Changed("b"));
        Assert.True(listener.Changed("c"));
        listener.Signal(4);
        listener.Signal(7);
        Assert.True(listener.Changed("c"));
    }

    [Fact]
    public void SameAdapterCanChangeGateways()
    {
        var first = new PhysicalNetwork.Candidate(3, [IPAddress.Parse("10.0.0.1")],
            [IPAddress.Parse("10.0.0.2"), IPAddress.IPv6Loopback]);
        Assert.Equal(PhysicalNetwork.Key(first), PhysicalNetwork.Key(first with { Addresses = first.Addresses.Reverse().ToList() }));
        Assert.NotEqual(PhysicalNetwork.Key(first), PhysicalNetwork.Key(first with { Gateways = [IPAddress.Parse("10.0.0.3")] }));
    }

    [Fact]
    public void FailedProbesAfterResumeHaveABoundedGracePeriod()
    {
        var sample = new DnsObservation();
        sample.Recover(10);
        Assert.False(sample.Record(1, 1, false, false, false, 20009));
        Assert.False(sample.CanApply);
        Assert.True(sample.Record(1, 1, false, false, false, 20010));
        Assert.False(sample.Direct);
        sample.Recover(30000);
        Assert.True(sample.Record(2, 2, false, false, true, 30005));
        Assert.True(sample.Spare);
        Assert.True(sample.Record(2, 2, false, false, false, 30006));
        Assert.False(sample.Spare);
    }
}
