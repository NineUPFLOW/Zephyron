using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using Zephyron.Subscriptions;
using Xunit;

namespace Zephyron.Core.Tests;

public sealed class SubscriptionCompressionTests
{
    [Theory]
    [InlineData("gzip")]
    [InlineData("deflate")]
    [InlineData("br")]
    public async Task Compressed_subscription_body_is_decoded(string encoding)
    {
        const string body = "vless://11111111-2222-3333-4444-555555555555@example.com:443?security=tls&type=tcp#Test";
        var memory = Path.Combine(Path.GetTempPath(), $"zy-compression-{Guid.NewGuid():N}.json");

        try
        {
            using var client = new SubscriptionClient(new HttpClient(new Compressed(encoding, body)), memoryPath: memory);
            var info = await client.FetchAsync(new Uri("https://panel.example/sub"), CancellationToken.None);

            Assert.Single(info.Servers);
            Assert.Equal("Test", info.Servers[0].Tag);
        }
        finally
        {
            File.Delete(memory);
        }
    }

    private sealed class Compressed(string encoding, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            using var packed = new MemoryStream();
            using (Stream writer = encoding switch
            {
                "gzip" => new GZipStream(packed, CompressionMode.Compress, leaveOpen: true),
                "deflate" => new DeflateStream(packed, CompressionMode.Compress, leaveOpen: true),
                "br" => new BrotliStream(packed, CompressionMode.Compress, leaveOpen: true),
                _ => throw new InvalidOperationException(),
            })
                writer.Write(bytes);

            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(packed.ToArray()),
            };
            response.Content.Headers.ContentEncoding.Add(encoding);
            return Task.FromResult(response);
        }
    }
}
