using System.Globalization;
using System.Text;

namespace Zephyron.Proxy;

/// <summary>Читает заголовки целиком и сохраняет первые байты тела в том же буфере.</summary>
public static class HttpPrefix
{
    public const int Limit = 65536;

    public static async ValueTask<(int Count, int Header)> ReadAsync(Stream source, byte[] buffer, CancellationToken token)
    {
        int count = 0;
        int maximum = Math.Min(buffer.Length, Limit);
        while (count < maximum)
        {
            int read = await source.ReadAsync(buffer.AsMemory(count, maximum - count), token).ConfigureAwait(false);
            if (read == 0)
                break;
            int start = Math.Max(0, count - 3);
            count += read;
            int end = buffer.AsSpan(start, count - start).IndexOf("\r\n\r\n"u8);
            if (end >= 0)
                return (count, start + end + 4);
        }
        return (count, 0);
    }

    public static long? BodySize(string headers)
    {
        long? length = null;
        foreach (var line in headers.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("Transfer-Encoding:", StringComparison.OrdinalIgnoreCase))
                return null;
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)
                && long.TryParse(line.AsSpan(15).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
                length = value;
        }
        return length;
    }
}
