using System.Net;
using Xunit;
using Zephyron.Supervisor;
using Zephyron.Zapret;

namespace Zephyron.Core.Tests;

public class ChatGptCheckTests
{
    private static readonly ChatProbe Ok = new("chatgpt.com", true, true, 200, true, "");

    private sealed class Fragmented(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, 257)], token);
    }

    [Fact]
    public async Task LargeHeadersEndAcrossReadsAndExcludeBody()
    {
        var prefix = "HTTP/1.1 200 OK\r\nX-Large: ";
        var headers = prefix + new string('x', 257 * 50 - prefix.Length - 2) + "\r\n\r\n";
        using var source = new Fragmented(System.Text.Encoding.ASCII.GetBytes(headers + "body"));
        Assert.Equal(headers, await ChatGptCheck.ReadHeadersAsync(source, default));
    }

    [Theory]
    [InlineData(12)]
    [InlineData(65537)]
    public async Task NoTerminatorCannotPass(int size)
    {
        using var source = new MemoryStream(new byte[size]);
        Assert.Null(await ChatGptCheck.ReadHeadersAsync(source, default));
        Assert.True(source.Position <= 65536);
    }

    [Fact]
    public void MainPageDoesNotOverrideFailedStreaming()
    {
        var complete = new ChatResult([Ok, Ok with { Host = "ws.chatgpt.com" },
            Ok with { Host = "auth.openai.com", WebSocket = null },
            Ok with { Host = "api.openai.com", Http = 401, WebSocket = null },
            Ok with { Host = "cdn.oaistatic.com", WebSocket = null, Http = 404 },
            Ok with { Host = "ab.chatgpt.com", WebSocket = null }]);
        Assert.Equal(ChatAccess.Full, complete.Access);
        Assert.Equal(ChatAccess.Partial, new ChatResult([Ok]).Access);
        Assert.Equal(ChatAccess.Partial, new ChatResult([Ok, Ok, Ok, Ok, Ok]).Access);
        Assert.True(ChatGptCheck.Applies("WWW.ChatGPT.com."));
        Assert.Equal(DoctorLevel.Warn, new ChatResult([Ok with { WebSocket = false }]).Section().Lines.Single().Level);
        Assert.Equal(DoctorLevel.Bad, new ChatResult([]).Section().Lines.Single().Level);
        Assert.Equal(DoctorLevel.Ok, complete.Section().Lines.Single().Level);
        Assert.Equal(ChatAccess.Partial, new ChatResult([Ok, Ok with { WebSocket = false }]).Access);
        Assert.Equal(ChatAccess.Partial, new ChatResult([Ok with { Http = 403 }]).Access);
        Assert.Equal(ChatAccess.Partial, new ChatResult([Ok with { Detail = "challenge" }]).Access);
        Assert.Equal(ChatAccess.Unavailable, new ChatResult([new("chatgpt.com", false, false, null, null, "")]).Access);
        Assert.Equal(ChatAccess.Unavailable, new ChatResult([]).Access);
        Assert.Equal(ChatAccess.Unavailable, new ChatResult([Ok with { Http = 503 }]).Access);
        Assert.Equal(ChatAccess.Partial, new ChatResult([Ok with { WebSocket = null }]).Access);
        Assert.True((Ok with { Host = "cdn.oaistatic.com", Http = 404, WebSocket = null }).Passed);
        Assert.True((Ok with { Host = "api.openai.com", Http = 401, WebSocket = null }).Passed);
        Assert.False((Ok with { Host = "api.openai.com", Http = 403, WebSocket = null }).Passed);
        Assert.False((Ok with { Host = "ws.chatgpt.com", Http = 404, WebSocket = false }).Passed);
        Assert.True(ChatGptCheck.Applies("ChatGPT.com."));
        Assert.False(ChatGptCheck.Applies("notchatgpt.com"));
    }

    [Fact]
    public async Task CancellationIsNotAHealthyResult()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ChatGptCheck.RunAsync(cts.Token));
    }

    [Fact]
    public void SyntheticDnsAnswersCannotBecomePhysicalDestinations()
    {
        var answers = DirectAddresses.Resolve(["127.0.0.1"], TimeSpan.FromSeconds(2),
            (_, _) => Task.FromResult<IReadOnlyList<IPAddress>>(
                [IPAddress.Parse("198.18.0.241"), IPAddress.Parse("fc00::ef"), IPAddress.Parse("203.0.113.8")]));
        Assert.Equal(["203.0.113.8"], answers);
    }
}
