using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;

namespace Zephyron.Supervisor;

public enum ChatAccess { Full, Partial, Unavailable }

public sealed record ChatProbe(string Host, bool Dns, bool Tls, int? Http, bool? WebSocket, string Detail)
{
    // Корневой URL статического хоста не представляет файл, а WebSocket
    // проверяется отдельным Upgrade. Ответ 404 на GET / там допустим.
    public bool Passed => Dns && Tls && Detail.Length == 0
        && (Http is >= 200 and < 400 || Http == 404 && Host is "cdn.oaistatic.com" or "ws.chatgpt.com")
        && (Host is "chatgpt.com" or "ws.chatgpt.com" ? WebSocket == true : WebSocket != false);
    public override string ToString() =>
        $"{Host} · DNS {(Dns ? "OK" : "ошибка")} · TLS {(Tls ? "OK" : "не подтверждён")} · HTTP {Http?.ToString() ?? "—"}"
        + (WebSocket is bool ws ? $" · WebSocket {(ws ? "101" : "не подтверждён")}" : "")
        + (Detail.Length == 0 ? "" : $" · {Detail}");
}

public sealed record ChatResult(IReadOnlyList<ChatProbe> Probes)
{
    public ChatAccess Access => Probes.FirstOrDefault(p => p.Host == "chatgpt.com") is not { Dns: true, Tls: true } main
        || main.Http is null or >= 500 ? ChatAccess.Unavailable
        : ChatGptCheck.Complete(Probes) ? ChatAccess.Full : ChatAccess.Partial;
    public string Label => Access switch
    {
        ChatAccess.Full => "сетевые проверки пройдены",
        ChatAccess.Partial => "доступ подтверждён частично",
        _ => "недоступен",
    };
    public DoctorSection Section() => new("ChatGPT",
        [new DoctorCheck(ToString(), Access switch
        {
            ChatAccess.Full => DoctorLevel.Ok,
            ChatAccess.Partial => DoctorLevel.Warn,
            _ => DoctorLevel.Bad,
        })]);

    public override string ToString() => $"ChatGPT — {Label}. Без авторизации, отправка сообщений не проверялась.\n"
        + string.Join("\n", Probes);
}

public static class ChatGptCheck
{
    private static readonly (string Host, bool Upgrade)[] Endpoints =
    [
        ("chatgpt.com", true), ("ws.chatgpt.com", true), ("auth.openai.com", false),
        ("cdn.oaistatic.com", false), ("ab.chatgpt.com", false),
    ];

    internal static bool Complete(IReadOnlyList<ChatProbe> probes) =>
        probes.All(p => p.Passed) && Endpoints.All(e => probes.Any(p => p.Host == e.Host));

    public static bool Applies(string host) =>
        host.TrimEnd('.').Equals("chatgpt.com", StringComparison.OrdinalIgnoreCase)
        || host.TrimEnd('.').Equals("www.chatgpt.com", StringComparison.OrdinalIgnoreCase);

    public static async Task<ChatResult> RunAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return new(await Task.WhenAll(Endpoints.Select(e => Probe(e.Host, e.Upgrade, token))).ConfigureAwait(false));
    }

    internal static async Task<string?> ReadHeadersAsync(Stream source, CancellationToken token)
    {
        const int max = 64 * 1024;
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(max);
        try
        {
            int used = 0;
            while (used < max)
            {
                int read = await source.ReadAsync(buffer.AsMemory(used, max - used), token).ConfigureAwait(false);
                if (read == 0)
                    break;

                // Разделитель может начаться в конце предыдущего блока.
                int start = Math.Max(0, used - 3);
                used += read;
                int end = buffer.AsSpan(start, used - start).IndexOf("\r\n\r\n"u8);
                if (end >= 0)
                    return Encoding.ASCII.GetString(buffer, 0, start + end + 4);
            }
            return null;
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private static async Task<ChatProbe> Probe(string host, bool ws, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = limit.Token;
        bool dns = false, tls = false, tcpConnected = false;
        int? status = null;
        bool? upgrade = ws ? false : null;
        string detail = "";
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
            if (addresses.Length == 0) throw new SocketException((int)SocketError.HostNotFound);
            dns = true;
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(addresses, 443, ct).ConfigureAwait(false);
            tcpConnected = true;
            using var stream = new SslStream(tcp.GetStream());
            await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, ct).ConfigureAwait(false);
            tls = true;
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET / HTTP/1.1\r\nHost: {host}\r\nConnection: close\r\nUser-Agent: Zephyron-Diagnostics\r\n\r\n"), ct).ConfigureAwait(false);
            var headers = await ReadHeadersAsync(stream, ct).ConfigureAwait(false);
            if (headers is null)
                return new(host, dns, tls, null, upgrade, "неполный ответ HTTP");
            if (headers.StartsWith("HTTP/", StringComparison.Ordinal) && int.TryParse(headers.Split(' ').ElementAtOrDefault(1), out int code))
                status = code;
            if (headers.Contains("cf-mitigated: challenge", StringComparison.OrdinalIgnoreCase))
                detail = "требуется проверка браузером";
            if (ws && status is not null)
            {
                using var socket = new ClientWebSocket();
                socket.Options.Proxy = null;
                socket.Options.SetRequestHeader("Origin", "https://chatgpt.com");
                await socket.ConnectAsync(new Uri($"wss://{host}/"), ct).ConfigureAwait(false);
                upgrade = socket.State == WebSocketState.Open;
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { detail = "таймаут"; }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            detail = detail.Length != 0 ? detail : ex is WebSocketException ? "WebSocket отклонён, возможна авторизация"
                : dns && !tcpConnected ? "TCP не подключён" : ex.GetType().Name;
        }
        token.ThrowIfCancellationRequested();
        return new(host, dns, tls, status, upgrade, detail);
    }
}
