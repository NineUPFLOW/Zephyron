using System.Text;
using Xunit;
using Zephyron.Supervisor;

namespace Zephyron.Core.Tests;

public sealed class ResponseDeliveryTests
{
    private sealed class Segments(byte[] input) : MemoryStream(input)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, 751)], token);
    }

    private static async Task<RecipeTrial.Flow> Read(string response, string host = "example.org")
    {
        using var source = new Segments(Encoding.ASCII.GetBytes(response));
        return await RecipeTrial.ReadFlowAsync(source, host, default);
    }

    [Fact]
    public async Task RedirectAfterLargeHeaderIsRecognized()
    {
        var flow = await Read("HTTP/1.1 302 Found\r\nX-Test: " + new string('a', 20000)
            + "\r\nLocation: /target\r\n\r\n");
        Assert.Equal("/target", flow.Location);
    }

    [Fact]
    public async Task HeaderIsNotBodyAndTruncationIsNotSuccess()
    {
        var header = "HTTP/1.1 200 OK\r\nX-Test: " + new string('a', 9000) + "\r\nContent-Length: 75000\r\n\r\n";
        Assert.False((await Read(header + new string('b', 28000))).Passed);
        Assert.False((await Read("HTTP/1.1 200 OK\r\n")).Passed);
        Assert.True((await Read("HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nok")).Passed);
    }

    [Theory]
    [InlineData("cdn.discordapp.com")]
    [InlineData("media.discordapp.net")]
    [InlineData("rr1---sn-test.googlevideo.com")]
    public async Task MediaRequiresMoreThanTheFirst32KiB(string host)
    {
        const string header = "HTTP/1.1 200 OK\r\nContent-Length: 50000\r\n\r\n";
        Assert.False((await Read(header + new string('b', 34000), host)).Passed);
        Assert.True((await Read(header + new string('b', 40000), host)).Passed);
    }

    [Fact]
    public async Task BodyCannotSupplyRedirect()
    {
        Assert.Null((await Read("HTTP/1.1 200 OK\r\n\r\nLocation: /bad\r\n")).Location);
    }
}
