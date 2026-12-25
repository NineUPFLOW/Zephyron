using System.Net;
using System.Net.Sockets;
using Xunit;
using Zephyron.Proxy;

namespace Zephyron.Core.Tests;

public sealed class QuicReplyTests
{
    private static byte[] Reply(byte[] request) =>
        [0x80, 0, 0, 0, 0, .. request[14..23], .. request[5..14], 0, 0, 0, 1];

    [Fact]
    public void OnlyCompleteMatchingNegotiationCounts()
    {
        var request = Enumerable.Range(0, 23).Select(i => (byte)i).ToArray();
        request[5] = request[14] = 8;
        var valid = Reply(request);
        Assert.True(BlockCheck.MatchesNegotiation(valid, request));
        for (int n = 0; n < valid.Length; n++)
            Assert.False(BlockCheck.MatchesNegotiation(valid.AsSpan(0, n), request));
        Assert.False(BlockCheck.MatchesNegotiation([.. valid, 1], request));
        Assert.False(BlockCheck.MatchesNegotiation([.. valid, .. request[1..5]], request));
        Assert.False(BlockCheck.MatchesNegotiation([.. valid, 0, 0, 0, 0], request));
        foreach (var i in new[] { 0, 1, 5, 6, 14, 21 })
        {
            var bad = valid.ToArray();
            bad[i] ^= 0x80;
            Assert.False(BlockCheck.MatchesNegotiation(bad, request));
        }
    }

    [Fact]
    public async Task LoopbackSkipsUnrelatedMessages()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var probe = BlockCheck.CheckQuicEndpointAsync((IPEndPoint)server.Client.LocalEndPoint!, limit.Token);
        var request = await server.ReceiveAsync(limit.Token);
        await server.SendAsync(new byte[] { 128, 0, 0, 0, 0 }, request.RemoteEndPoint, limit.Token);
        await server.SendAsync(Reply(request.Buffer), request.RemoteEndPoint, limit.Token);
        Assert.True(await probe);
    }

    [Fact]
    public async Task CancellationIsNotAConnectionFailure() =>
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            BlockCheck.CheckQuicEndpointAsync(new IPEndPoint(IPAddress.Loopback, 443), new CancellationToken(true)));
}
