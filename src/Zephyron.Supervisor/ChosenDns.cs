using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using Zephyron.Core;
using Zephyron.Proxy;

namespace Zephyron.Supervisor;

/// <summary>Адрес имени у выбранного резолвера; <see cref="Address"/> <c>null</c> — не нашлось.</summary>
/// <param name="Stub">Резолвер ответил заглушкой (0.0.0.0, петля) — подмена.</param>
/// <param name="Pinned">Адрес из файла hosts: Windows берёт его раньше любого DNS.</param>
public sealed record DnsLookup(string Host, IPAddress? Address, bool Stub = false, bool Pinned = false);

/// <summary>
/// Имена — у того DNS, что выбран в программе, а не у первого попавшегося.
/// </summary>
/// <remarks>
/// Владелец 11.12: подбор пресета должен идти на DNS человека — DNSCrypt, Cloudflare,
/// Google или любом другом. Иначе подбор мерил бы адреса, которых у человека в работе
/// не будет: провайдерский DNS отдаёт заглушки, у разных резолверов — разные узлы CDN.
/// Запись в hosts бьёт любой DNS и в работе — значит, и здесь.
/// </remarks>
public static class ChosenDns
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(4);

    /// <summary>Выбранный резолвер словами: «DNSCrypt», «Cloudflare (1.1.1.1)», «роутер 192.168.1.1».</summary>
    public static string Describe(AppSettings settings) =>
        settings.UseRouterDns ? $"роутер {settings.RouterDnsAddress}"
        : settings.DnsCryptActive is { } crypt ? DnsCrypt.Describe(crypt).Title
        : DnsSpare.Describe(settings.DnsServer);

    /// <summary>Все имена разом; второй элемент — что стоит сказать про сам резолвер, если что-то не так.</summary>
    public static async Task<(IReadOnlyList<DnsLookup> Found, string? Note)> ResolveAsync(
        AppSettings settings,
        IReadOnlyList<string> hosts,
        CancellationToken cancellationToken)
    {
        var pins = ReadPins();
        Func<string, Task<IReadOnlyList<IPAddress>>> ask;
        string? note = null;

        if (settings.UseRouterDns && IPAddress.TryParse(settings.RouterDnsAddress, out var router))
        {
            ask = host => UdpAsync(new IPEndPoint(router, 53), host, cancellationToken);
        }
        else if (settings.DnsCryptActive is not null)
        {
            var local = new IPEndPoint(IPAddress.Parse(DnsCrypt.Address), DnsCrypt.Port);

            // dnscrypt-proxy живёт только с движками: без них спросить его некому.
            if ((await UdpAsync(local, "example.com", cancellationToken)).Count > 0)
                ask = host => UdpAsync(local, host, cancellationToken);
            else
            {
                // Без движков DNSCrypt не спросить, а DNS провайдера заблокированные имена прячет:
                // шифрованный DoH ближе всего к тому, что DNSCrypt отдал бы в работе.
                note = "dnscrypt-proxy не запущен (обход выключен) — имена дал шифрованный DoH";
                var doh = new HttpClient { Timeout = Timeout };
                ask = async host =>
                {
                    try
                    {
                        return await DohResolver.ResolveAllAsync(host, doh, cancellationToken);
                    }
                    catch (Exception) when (!cancellationToken.IsCancellationRequested)
                    {
                        return [];
                    }
                };
            }
        }
        else if (DnsSurvey.ByAddress(settings.DnsServer) is { TlsAddress: { } ip, TlsName: { } name, DohPath: { } path })
        {
            var http = DohClient(ip, name);
            ask = async host =>
            {
                try
                {
                    return await DohAsync(http, $"https://{name}{path}", host, cancellationToken);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    return [];
                }
            };
        }
        else if (IPAddress.TryParse(settings.DnsServer, out var plain))
        {
            ask = host => UdpAsync(new IPEndPoint(plain, 53), host, cancellationToken);
        }
        else
        {
            note = "выбранный DNS не распознан — имена дала Windows";
            ask = host => SystemAsync(host, cancellationToken);
        }

        var found = await Task.WhenAll(hosts.Select(async host =>
        {
            if (pins.TryGetValue(host, out var pinned) && pinned.Count > 0)
                return new DnsLookup(host, pinned[0], Stub: HostsFile.IsBlocking(pinned[0]), Pinned: true);

            var addresses = await ask(host);
            var first = addresses.FirstOrDefault();

            return first is null ? new DnsLookup(host, null) : new DnsLookup(host, first, Stub: IsStub(first));
        }));

        if (note is null && found.Length > 0 && found.All(f => f.Address is null))
            note = $"{Describe(settings)} не ответил ни на одно имя";

        return (found, note);
    }

    /// <summary>Заглушка вместо адреса: так провайдерский DNS «закрывает» сайт.</summary>
    internal static bool IsStub(IPAddress address) =>
        HostsFile.IsBlocking(address) || IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any);

    private static IReadOnlyDictionary<string, List<IPAddress>> ReadPins()
    {
        try
        {
            return new Dictionary<string, List<IPAddress>>(HostsFile.Read(), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return new Dictionary<string, List<IPAddress>>();
        }
    }

    private static async Task<IReadOnlyList<IPAddress>> SystemAsync(string host, CancellationToken cancellationToken)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(Timeout);

            return (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, limit.Token)).ToList();
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return [];
        }
    }

    /// <summary>Запрос A по UDP; два захода — потерянный пакет не приговор.</summary>
    internal static async Task<IReadOnlyList<IPAddress>> UdpAsync(IPEndPoint server, string host, CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var udp = new UdpClient(server.AddressFamily);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                limit.CancelAfter(Timeout / 2);

                var query = DnsWire.Query(host, (ushort)Random.Shared.Next(1, ushort.MaxValue));
                await udp.SendAsync(query, server, limit.Token);

                var answer = await udp.ReceiveAsync(limit.Token);

                return DnsWire.Addresses(answer.Buffer);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Следующий заход.
            }
        }

        return [];
    }

    /// <summary>DoH (RFC 8484) на адрес резолвера с его именем в TLS: системный DNS для этого не нужен.</summary>
    private static HttpClient DohClient(string address, string name)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = Timeout,
            ConnectCallback = async (context, token) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };

                try
                {
                    await socket.ConnectAsync(IPAddress.Parse(address), context.DnsEndPoint.Port, token);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
            SslOptions = new SslClientAuthenticationOptions { TargetHost = name },
        };

        return new HttpClient(handler) { Timeout = Timeout };
    }

    private static async Task<IReadOnlyList<IPAddress>> DohAsync(HttpClient http, string url, string host, CancellationToken cancellationToken)
    {
        var query = Convert.ToBase64String(DnsWire.Query(host, 0)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{url}?dns={query}");
        request.Headers.Accept.Add(new("application/dns-message"));

        using var response = await http.SendAsync(request, cancellationToken);

        return response.IsSuccessStatusCode
            ? DnsWire.Addresses(await response.Content.ReadAsByteArrayAsync(cancellationToken))
            : [];
    }
}

/// <summary>Сообщение DNS в проводном виде: запрос A и адреса из ответа.</summary>
public static class DnsWire
{
    public static byte[] Query(string host, ushort id)
    {
        var message = new List<byte> { (byte)(id >> 8), (byte)id, 0x01, 0x00, 0x00, 0x01, 0, 0, 0, 0, 0, 0 };

        foreach (var label in host.TrimEnd('.').Split('.'))
        {
            var bytes = System.Text.Encoding.ASCII.GetBytes(label);

            if (bytes.Length is 0 or > 63)
                throw new ArgumentException($"Неверное имя: {host}", nameof(host));

            message.Add((byte)bytes.Length);
            message.AddRange(bytes);
        }

        message.AddRange([0x00, 0x00, 0x01, 0x00, 0x01]);
        return message.ToArray();
    }

    /// <summary>Записи A из ответа; разбитый ответ — пусто, а не исключение.</summary>
    public static IReadOnlyList<IPAddress> Addresses(byte[] message)
    {
        var found = new List<IPAddress>();

        try
        {
            if (message.Length < 12 || (message[3] & 0x0F) != 0)
                return found;

            int questions = (message[4] << 8) | message[5];
            int answers = (message[6] << 8) | message[7];
            int at = 12;

            for (int i = 0; i < questions; i++)
                at = SkipName(message, at) + 4;

            for (int i = 0; i < answers; i++)
            {
                at = SkipName(message, at);
                int type = (message[at] << 8) | message[at + 1];
                int length = (message[at + 8] << 8) | message[at + 9];
                at += 10;

                if (type == 1 && length == 4)
                    found.Add(new IPAddress(message.AsSpan(at, 4)));

                at += length;
            }
        }
        catch (IndexOutOfRangeException)
        {
            // Обрезанный ответ: что успели прочесть — то и есть.
        }
        catch (ArgumentOutOfRangeException)
        {
        }

        return found;
    }

    private static int SkipName(byte[] message, int at)
    {
        while (true)
        {
            int length = message[at];

            if (length == 0)
                return at + 1;

            // Сжатие: указатель в два байта заканчивает имя.
            if ((length & 0xC0) == 0xC0)
                return at + 2;

            at += length + 1;
        }
    }
}
