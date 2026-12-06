using System.Diagnostics;
using System.Net.Sockets;
using Zephyron.Core;
using Zephyron.Subscriptions;

namespace Zephyron.Proxy;

/// <summary>
/// Быстрый отклик сервера списка — время TCP-соединения с его адресом, без туннеля.
/// </summary>
/// <remarks>
/// Так меряет список клиент INCY (протокол «tcp», потолок 3 с): честная цифра «сервер
/// достижим и сколько до него». Работу через туннель она не проверяет — для этого остаётся
/// <see cref="ServerHealth"/>; список показывает эту цифру, пока проверка через туннель
/// не прошла, а не «не отвечает». UDP-серверы (QUIC, WireGuard) по TCP не мерятся — <c>null</c>.
/// </remarks>
public static class TcpPing
{
    /// <summary>Разом соединений: хватает, и не бьёт продавца залпом.</summary>
    public const int Parallelism = 8;

    public static bool Applies(ProxyServer server) =>
        server.Protocol is ProxyProtocol.Vless or ProxyProtocol.Vmess or ProxyProtocol.Trojan
            or ProxyProtocol.Shadowsocks or ProxyProtocol.AnyTls
        && !string.IsNullOrWhiteSpace(server.Host)
        && server.Port is > 0 and <= 65535;

    /// <summary>Миллисекунды до соединения; <c>null</c> — не соединился за потолок или не TCP.</summary>
    public static async Task<double?> MeasureAsync(string host, int port, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);

        using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        var clock = Stopwatch.StartNew();

        try
        {
            await socket.ConnectAsync(host.Trim(), port, limit.Token);
            return clock.Elapsed.TotalMilliseconds;
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain)
        {
            // Имя не разрешил системный DNS — его разрешает движок своим шифрованным. 06.12: серверы
            // «Моб. Интернет» системный резолвер не знал, и TCP-пинг показывал «—» у живых серверов.
            return await ViaHonestDnsAsync(host.Trim(), port, limit.Token, cancellationToken);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ObjectDisposedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static async Task<double?> ViaHonestDnsAsync(string host, int port, CancellationToken limit, CancellationToken cancellationToken)
    {
        try
        {
            var answer = await DnsSurvey.HonestAsync(host, DnsWire.TypeA, DnsSurvey.PhysicalInterface(), limit);

            if (answer?.Addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) is not { } address)
                return null;

            using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            var clock = Stopwatch.StartNew();

            await socket.ConnectAsync(address, port, limit);
            return clock.Elapsed.TotalMilliseconds;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Замер списка: тег сервера → миллисекунды (<c>null</c> — не ответил или не TCP).</summary>
    /// <remarks>Один адрес с портом мерится один раз, как бы много серверов за ним ни стояло.</remarks>
    public static async Task<IReadOnlyDictionary<string, double?>> MeasureManyAsync(
        IEnumerable<ProxyServer> servers,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var list = servers.ToList();
        var byEntry = list.Where(Applies).GroupBy(s => SingBoxConfigCompiler.EntryOf(s.Host, s.Port)).ToList();
        var results = new System.Collections.Concurrent.ConcurrentDictionary<string, double?>();

        await Parallel.ForEachAsync(
            byEntry,
            new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = cancellationToken },
            async (group, token) =>
            {
                var first = group.First();
                results[group.Key] = await MeasureAsync(first.Host, first.Port, timeout, token);
            });

        var byTag = new Dictionary<string, double?>(StringComparer.Ordinal);

        foreach (var s in list)
            byTag[s.Tag] = Applies(s) ? results[SingBoxConfigCompiler.EntryOf(s.Host, s.Port)] : null;

        return byTag;
    }
}
