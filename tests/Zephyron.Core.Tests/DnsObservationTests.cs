using Xunit;
using Zephyron.Supervisor;

namespace Zephyron.Core.Tests;

public sealed class DnsObservationTests
{
    [Theory]
    [InlineData(2, 3)]
    [InlineData(2, null)]
    [InlineData(null, null)]
    public void InterruptedProbePreservesLastRoute(int? start, int? end)
    {
        var sample = new DnsObservation();
        Assert.True(sample.Record(2, 2, false, false, true));
        Assert.False(sample.Record(start, end, false, false, false));
        Assert.False(sample.CanApply);
        Assert.True(sample.Spare);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RecoveryRequiresTwoAnswersOnSameNetwork(bool resume)
    {
        var sample = new DnsObservation();
        sample.Record(2, 2, false, true, false);
        sample.Record(2, 2, true, false, false);
        Assert.True(sample.Tcp);
        if (resume)
            sample.Invalidate();
        int adapter = resume ? 2 : 3;
        sample.Record(adapter, adapter, true, false, false);
        Assert.False(sample.Direct);
        sample.Record(adapter, adapter, true, false, false);
        Assert.True(sample.Direct);
        Assert.False(sample.Tcp);
    }
}
