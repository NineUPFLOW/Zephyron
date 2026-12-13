using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Zephyron.Supervisor;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>
/// Путь DNS после запуска ставится явно: кэш движка возвращает выбор в группах и режим Clash
/// прошлого запуска, и «и так стоит по умолчанию» оставляло имена в мёртвом туннеле (отчёт 13.12).
/// </summary>
public sealed class DnsPathStartTests : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly ConcurrentQueue<string> _calls = new();
    private readonly int _port;
    private readonly int _selectCode;

    public DnsPathStartTests() : this(204) { }

    private DnsPathStartTests(int selectCode)
    {
        _selectCode = selectCode;
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        _port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        _listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
        _listener.Start();

        _ = Task.Run(async () =>
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;

                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception)
                {
                    return;
                }

                var call = $"{context.Request.HttpMethod} {context.Request.Url?.AbsolutePath}";
                _calls.Enqueue(call);
                context.Response.StatusCode = call.StartsWith("PUT", StringComparison.Ordinal) ? _selectCode : 204;
                context.Response.Close();
            }
        });
    }

    public void Dispose() => _listener.Close();

    private SingBoxService Service(bool dnsViaAuto) =>
        new("sing-box.exe", Path.Combine(Path.GetTempPath(), $"zy-dnspath-{Guid.NewGuid():N}.json"), healthPort: _port, dnsViaAuto: dnsViaAuto);

    private static Task Apply(SingBoxService service, bool tunnelOk) =>
        (Task)typeof(SingBoxService).GetMethod("ApplyDnsPathAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(service, [tunnelOk, CancellationToken.None])!;

    [Fact]
    public async Task The_first_poll_puts_dns_direct_and_the_default_mode()
    {
        var service = Service(dnsViaAuto: true);

        await Apply(service, tunnelOk: true);

        Assert.Contains("PUT /proxies/dns-path", _calls);
        Assert.Contains("PATCH /configs", _calls);

        // Дальше без перемен — движок не дёргается.
        _calls.Clear();
        await Apply(service, tunnelOk: true);
        Assert.Empty(_calls);
    }

    [Fact]
    public async Task Without_auto_only_the_mode_is_set()
    {
        var service = Service(dnsViaAuto: false);

        await Apply(service, tunnelOk: false);

        Assert.DoesNotContain("PUT /proxies/dns-path", _calls);
        Assert.Contains("PATCH /configs", _calls);
    }

    [Fact]
    public async Task A_config_without_the_switch_still_gets_its_mode()
    {
        using var noSwitch = new DnsPathStartTests(404);
        var service = noSwitch.Service(dnsViaAuto: true);

        await Apply(service, tunnelOk: false);
        await Apply(service, tunnelOk: false);

        Assert.Contains("PATCH /configs", noSwitch._calls);

        // Переключателя нет — путь прямой, и второй опрос его не ищет снова.
        Assert.Equal(1, noSwitch._calls.Count(c => c == "PUT /proxies/dns-path"));
    }
}
