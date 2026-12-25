using System.Net;
using System.Net.Http.Headers;

namespace Zephyron.Core.Updates;

/// <summary>Параллельное чтение с продолжением оборванной части в рамках одной загрузки.</summary>
internal static class ArchiveTransfer
{
    internal static async Task<bool> TryRangesAsync(HttpClient client, string url, string path,
        long size, Action<int> received, CancellationToken token)
    {
        if (size < 3)
            return false;

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var ct = stop.Token;
        var firstEnd = size / 3 - 1;
        using var first = await Request(0, firstEnd, null);
        if (!Valid(first, 0, firstEnd))
            return false;

        var etag = first.Headers.ETag is { IsWeak: false } tag ? tag : null;
        using var output = File.OpenHandle(path, FileMode.Create, FileAccess.Write, FileShare.None,
            FileOptions.Asynchronous | FileOptions.RandomAccess);
        var split = size / 3 * 2;
        try
        {
            await Task.WhenAll(Part(0, firstEnd, first), Part(firstEnd + 1, split - 1), Part(split, size - 1));
            token.ThrowIfCancellationRequested();
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidDataException)
        {
            token.ThrowIfCancellationRequested();
            return false;
        }

        async Task<HttpResponseMessage> Request(long from, long to, EntityTagHeaderValue? validator)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Range = new RangeHeaderValue(from, to);
            if (validator is not null)
                request.Headers.IfRange = new RangeConditionHeaderValue(validator);
            return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }

        bool Valid(HttpResponseMessage response, long start, long end) =>
            response.StatusCode == HttpStatusCode.PartialContent
            && response.Content.Headers.ContentRange is { Unit: "bytes" } range
            && range.From == start && range.To == end && range.Length == size
            && (response.Content.Headers.ContentLength is not long length || length == end - start + 1);

        async Task Part(long offset, long end, HttpResponseMessage? initial = null)
        {
            var buffer = new byte[65536];
            try
            {
                for (int attempt = 0; offset <= end; attempt++)
                {
                    try
                    {
                        using var response = attempt == 0 && initial is not null ? initial : await Request(offset, end, etag);
                        if (!Valid(response, offset, end) || etag is not null && !etag.Equals(response.Headers.ETag))
                            throw new InvalidDataException("Сервер изменил архив или границы части.");

                        await using var stream = await response.Content.ReadAsStreamAsync(ct);
                        while (offset <= end)
                        {
                            int count;
                            try
                            {
                                count = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(end - offset + 1, buffer.Length)), ct);
                            }
                            catch (IOException ex)
                            {
                                throw new HttpRequestException("Передача части архива прервана.", ex);
                            }
                            if (count == 0)
                                throw new HttpRequestException("Часть архива получена не полностью.");
                            await RandomAccess.WriteAsync(output, buffer.AsMemory(0, count), offset, ct);
                            offset += count;
                            received(count);
                        }
                    }
                    catch (HttpRequestException) when (attempt < 2 && !ct.IsCancellationRequested)
                    {
                        await Task.Delay(250 * (attempt + 1), ct);
                    }
                }
            }
            catch
            {
                stop.Cancel();
                throw;
            }
        }
    }
}
