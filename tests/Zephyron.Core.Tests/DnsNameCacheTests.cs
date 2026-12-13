using System.Net;
using Zephyron.Etw;
using Xunit;

namespace Zephyron.Core.Tests;

public class DnsNameCacheTests
{
    [Fact]
    public void ParseQueryResultsExtractsAddressesAndSkipsCnames()
    {
        // Реальная форма поля QueryResults: CNAME'ы помечены префиксом type:,
        // адреса идут как есть, разделитель — точка с запятой.
        const string payload = "type:  5 www-example.l.google.com;142.250.185.78;2a00:1450:4010:c0d::64;";

        var addresses = DnsNameCache.ParseQueryResults(payload).ToList();

        Assert.Equal(2, addresses.Count);
        Assert.Contains(IPAddress.Parse("142.250.185.78"), addresses);
        Assert.Contains(IPAddress.Parse("2a00:1450:4010:c0d::64"), addresses);
    }

    [Fact]
    public void ParseQueryResultsToleratesEmptyAndMalformedInput()
    {
        Assert.Empty(DnsNameCache.ParseQueryResults(null));
        Assert.Empty(DnsNameCache.ParseQueryResults(""));
        Assert.Empty(DnsNameCache.ParseQueryResults(";;;"));
        Assert.Empty(DnsNameCache.ParseQueryResults("type:  5 only.a.cname.example;"));
    }

    [Fact]
    public void RecordedNameIsResolvableByAddress()
    {
        var cache = new DnsNameCache();
        cache.Record(IPAddress.Parse("142.250.185.78"), "www.google.com");

        Assert.Equal("www.google.com", cache.Resolve(IPAddress.Parse("142.250.185.78")));
        Assert.Null(cache.Resolve(IPAddress.Parse("1.1.1.1")));
    }

    [Fact]
    public void MappedIPv4IsStoredAsPlainIPv4()
    {
        // Ответ DNS может прийти как ::ffff:1.2.3.4, а соединение придёт
        // с обычным IPv4 — без приведения они бы не совпали.
        var cache = new DnsNameCache();
        cache.Record(IPAddress.Parse("::ffff:142.250.185.78"), "www.google.com");

        Assert.Equal("www.google.com", cache.Resolve(IPAddress.Parse("142.250.185.78")));
    }

    [Fact]
    public void TrailingDotIsStrippedFromTheName()
    {
        // DNS отдаёт полное имя с корневой точкой, а правила пишут без неё.
        var cache = new DnsNameCache();
        cache.Record(IPAddress.Parse("1.2.3.4"), "rutracker.org.");

        Assert.Equal("rutracker.org", cache.Resolve(IPAddress.Parse("1.2.3.4")));
    }

    [Fact]
    public void ExpiredEntriesStopResolving()
    {
        var cache = new DnsNameCache(lifetime: TimeSpan.Zero);
        cache.Record(IPAddress.Parse("1.2.3.4"), "example.com");

        Assert.Null(cache.Resolve(IPAddress.Parse("1.2.3.4")));
    }

    [Fact]
    public void Live_entries_over_capacity_are_trimmed_oldest_first()
    {
        // Аудит 13.12: живые записи сверх ёмкости не убирались вовсе, карта росла без предела.
        var cache = new DnsNameCache(TimeSpan.FromHours(1), capacity: 100);

        for (int i = 0; i < 1000; i++)
            cache.Record(new System.Net.IPAddress(0x0A000000 + i), $"host{i}.example");

        Assert.InRange(cache.Count, 1, 100);
        Assert.Equal("host999.example", cache.Resolve(new System.Net.IPAddress(0x0A000000 + 999)));
    }

    [Fact]
    public void Mapped_address_is_resolved_like_plain_ipv4()
    {
        var cache = new DnsNameCache();
        cache.Record(System.Net.IPAddress.Parse("1.2.3.4"), "example.com");

        Assert.Equal("example.com", cache.Resolve(System.Net.IPAddress.Parse("::ffff:1.2.3.4")));
    }
}
