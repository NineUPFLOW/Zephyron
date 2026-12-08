using System.Net;
using System.Net.Sockets;
using Zephyron.Subscriptions;

namespace Zephyron.Proxy;

/// <summary>
/// Какие адреса серверов, заданных именем, отвечают по TCP — перед сборкой конфига.
/// </summary>
/// <remarks>
/// Нужен только для имён с несколькими адресами, из которых часть молчит: движок пробует их
/// по очереди и на мёртвом ждёт до пяти секунд (09.12: каждое второе соединение туннеля — 5,3 с).
/// Все отвечают, или не отвечает ни один, — имя остаётся как есть: решать тут нечего.
/// </remarks>
public static class ServerReach
{
    /// <summary>Больше имён не проверяется: это время перед запуском движков.</summary>
    public const int MaxHosts = 64;

    /// <summary>Имя сервера → первый отвечающий адрес, только где есть и молчащие.</summary>
    public static async Task<IReadOnlyDictionary<string, string>> LiveAsync(
        IEnumerable<ProxyServer> servers,
        TimeSpan budget,
        CancellationToken cancellationToken,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null,
        Func<IPAddress, int, CancellationToken, Task<bool>>? connect = null)
    {
        resolve ??= Dns.GetHostAddressesAsync;
        connect ??= ConnectAsync;

        var hosts = servers
            .Where(s => s is { IsEndpoint: false, Transport: "tcp" } && !IPAddress.TryParse(s.Host, out _))
            .GroupBy(s => s.Host, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Host: g.Key, Port: (int)g.First().Port))
            .Take(MaxHosts)
            .ToList();

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (hosts.Count == 0)
            return result;

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(budget);

        var checks = hosts.Select(async h =>
        {
            try
            {
                var addresses = (await resolve(h.Host, limit.Token).ConfigureAwait(false))
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                    .Distinct()
                    .ToList();

                if (addresses.Count < 2)
                    return ((string, string)?)null;

                var alive = await Task.WhenAll(addresses.Select(a => connect(a, h.Port, limit.Token))).ConfigureAwait(false);

                // Все отвечают или все молчат — выбирать не из чего.
                if (alive.All(ok => ok) || !alive.Any(ok => ok))
                    return null;

                return (h.Host, addresses[Array.IndexOf(alive, true)].ToString());
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException)
            {
                return null;
            }
        });

        foreach (var found in await Task.WhenAll(checks).ConfigureAwait(false))
        {
            if (found is { } pair)
                result[pair.Item1] = pair.Item2;
        }

        return result;
    }

    private static async Task<bool> ConnectAsync(IPAddress address, int port, CancellationToken cancellationToken)
    {
        using var client = new TcpClient(address.AddressFamily);

        try
        {
            await client.ConnectAsync(address, port, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            return false;
        }
    }
}
