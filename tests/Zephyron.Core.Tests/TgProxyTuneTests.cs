using Zephyron.Proxy;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>Автонастройка прокси Telegram (03.11): замер решает прямой путь и порядок доменов.</summary>
public sealed class TgProxyTuneTests
{
    [Fact]
    public void Direct_path_counts_only_when_every_attempt_answered()
    {
        // Отчёт 10.12: рвущийся через раз kws2 уводил основной сеанс на kws2-1 и ловил −444.
        Assert.Equal(480, TgProxyTune.Steady([410, 480, 455, 430, 470, 420]));
        Assert.Null(TgProxyTune.Steady([410, null]));
        Assert.Null(TgProxyTune.Steady([null, 420, 430, 440]));
        Assert.Null(TgProxyTune.Steady([]));
    }

    [Fact]
    public void Flowseal_list_decodes_the_way_the_proxy_shows_it()
    {
        // Первые строки списка 03.11 и то, что прокси 2.6.0 напечатал в шапке.
        Assert.Equal("pclead.co.uk", TgProxyTune.Decode("virkgj.com"));
        Assert.Equal(["pclead.co.uk", "offshor.co.uk"], TgProxyTune.Parse("# заметка\nvirkgj.com\r\nvmmzovy.com\n\nvirkgj.com\n"));
    }

    [Fact]
    public void Fallback_bridge_list_is_nonempty_when_sources_are_unavailable()
    {
        Assert.NotEmpty(TgProxyTune.FallbackDomains);
        Assert.All(TgProxyTune.FallbackDomains, domain => Assert.Contains('.', domain));
    }

    [Fact]
    public void Tuning_decides_direct_path_and_puts_live_domains_first()
    {
        var manual = new TgWsProxyRoutes(DirectMain: false, DirectOther: true, Worker: "w.workers.dev");
        var tuning = new TgProxyTuning(DateTimeOffset.Now, true, 410,
            [.. Enumerable.Range(1, 7).Select(i => new TgBridge($"d{i}.co.uk", 100 + i))], 20);

        var routes = TgProxyTune.Apply(manual, tuning);

        Assert.True(routes.DirectMain);
        Assert.True(routes.DirectOther);
        Assert.Equal(["d1.co.uk", "d2.co.uk", "d3.co.uk", "d4.co.uk", "d5.co.uk"], routes.CfDomains);

        var arguments = TgWsProxy.Arguments(1443, routes);
        int at = arguments.ToList().IndexOf("--cf-domain");

        Assert.True(at > 0);
        Assert.Equal("d1.co.uk,d2.co.uk,d3.co.uk,d4.co.uk,d5.co.uk", arguments[at + 1]);
        Assert.Contains("--default-domains", arguments);
        Assert.Contains("2:149.154.167.220", arguments);
    }

    [Fact]
    public void Dead_direct_path_is_switched_off_even_if_set_by_hand()
    {
        var routes = TgProxyTune.Apply(new TgWsProxyRoutes(DirectMain: true),
            new TgProxyTuning(DateTimeOffset.Now, false, null, [], 20));

        Assert.False(routes.DirectMain);
        Assert.DoesNotContain("--cf-domain", TgWsProxy.Arguments(1443, routes));
        Assert.DoesNotContain("--cf-ip", TgWsProxy.Arguments(1443, routes));
    }

    /// <summary>Адреса Cloudflare, через которые мосты ответили, — прокси, без повторов (отчёт 23.11).</summary>
    [Fact]
    public void Answering_edges_go_to_the_proxy()
    {
        var tuning = new TgProxyTuning(DateTimeOffset.Now, false, null,
        [
            new TgBridge("a.co.uk", 120, "172.67.1.1"),
            new TgBridge("b.co.uk", 130, "172.67.1.1"),
            new TgBridge("c.co.uk", 140, "104.21.2.2"),
            new TgBridge("d.co.uk", 150),
        ], 20);

        var arguments = TgWsProxy.Arguments(1443, TgProxyTune.Apply(new TgWsProxyRoutes(), tuning)).ToList();

        Assert.Equal("172.67.1.1,104.21.2.2", arguments[arguments.IndexOf("--cf-ip") + 1]);
    }

    [Fact]
    public void Partial_dns_result_is_merged_with_edge_retry_without_duplicates()
    {
        var merged = TgProxyTune.Merge(
            [new TgBridge("a.co.uk", 240), new TgBridge("b.co.uk", 200)],
            [new TgBridge("b.co.uk", 180), new TgBridge("c.co.uk", 210)]);

        Assert.Equal(["b.co.uk", "c.co.uk", "a.co.uk"], merged.Select(b => b.Domain));
        Assert.Equal(180, merged[0].Ms);
    }

    [Fact]
    public void Result_survives_a_round_trip()
    {
        var now = DateTimeOffset.Now;
        var path = Path.Combine(Path.GetTempPath(), $"zz-tg-tune-{Guid.NewGuid():N}.json");
        var tuning = new TgProxyTuning(now, true, 410, [new("onedaychamp.co.uk", 130)], 20);

        try
        {
            TgProxyTune.Save(tuning, path);
            var back = TgProxyTune.Load(path);

            Assert.NotNull(back);
            Assert.Equal("onedaychamp.co.uk", back!.Bridges[0].Domain);
            Assert.Contains("1 из 20", TgProxyTune.Describe(back));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
