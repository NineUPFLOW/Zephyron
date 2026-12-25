using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using Xunit;
using Zephyron.Core.Updates;

namespace Zephyron.Core.Tests;

public sealed class ArchiveTransferTests : IDisposable
{
    private readonly string _file = Path.GetTempFileName();
    private readonly byte[] _bytes = Enumerable.Range(0, 1001).Select(i => (byte)i).ToArray();

    public void Dispose() => File.Delete(_file);

    private sealed class Source(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request));
        }
    }

    private HttpResponseMessage Part(HttpRequestMessage request, bool truncate = false)
    {
        var range = request.Headers.Range!.Ranges.Single();
        var a = (int)range.From!.Value;
        var b = (int)range.To!.Value;
        var message = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent(_bytes[a..(truncate ? a + 8 : b + 1)]),
        };
        message.Headers.ETag = new EntityTagHeaderValue("\"one\"");
        message.Content.Headers.ContentRange = new ContentRangeHeaderValue(a, b, _bytes.Length);
        message.Content.Headers.ContentLength = b - a + 1;
        return message;
    }

    [Fact]
    public async Task ResumesOnlyMissingBytesAndHandlesUnequalParts()
    {
        var starts = new ConcurrentBag<long>();
        using var http = new HttpClient(new Source(request =>
        {
            var start = request.Headers.Range!.Ranges.Single().From!.Value;
            starts.Add(start);
            if (start > 0) Assert.Equal("\"one\"", request.Headers.IfRange?.EntityTag?.Tag);
            return Part(request, start == 333);
        }));
        int received = 0;
        Assert.True(await ArchiveTransfer.TryRangesAsync(http, "https://example.test", _file,
            _bytes.Length, n => Interlocked.Add(ref received, n), default));
        Assert.Equal(_bytes, File.ReadAllBytes(_file));
        Assert.Equal(_bytes.Length, received);
        Assert.Equal(new long[] { 0, 333, 341, 666 }, starts.Order());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task IncompatibleResponsesRequestFullDownload(int kind)
    {
        using var http = new HttpClient(new Source(request =>
        {
            var result = Part(request);
            if (kind == 0) result.StatusCode = HttpStatusCode.OK;
            if (kind == 1) result.Content.Headers.ContentRange = null;
            if (kind == 2 && request.Headers.IfRange is not null)
                result.Headers.ETag = new EntityTagHeaderValue("\"two\"");
            return result;
        }));
        Assert.False(await ArchiveTransfer.TryRangesAsync(http, "https://example.test", _file, _bytes.Length, _ => { }, default));
    }

    [Fact]
    public async Task UserCancellationDoesNotRetry()
    {
        using var cancel = new CancellationTokenSource();
        using var http = new HttpClient(new Source(r => Part(r)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ArchiveTransfer.TryRangesAsync(http,
            "https://example.test", _file, _bytes.Length, _ => cancel.Cancel(), cancel.Token));
    }
}
