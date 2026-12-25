using Zephyron.Core.Rules;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>
/// Словарь зон отвечает так же, как прежний перебор: первое правило, покрывающее имя (15.10).
/// </summary>
public sealed class ZoneIndexTests
{
    /// <summary>Прежний перебор — эталон.</summary>
    private static int BruteFirst(IReadOnlyList<string[]> rules, string name)
    {
        for (int i = 0; i < rules.Count; i++)
        {
            foreach (var entry in rules[i])
            {
                var zone = entry.TrimStart('*', '.');

                if (string.Equals(zone, name, StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith("." + zone, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
        }

        return -1;
    }

    [Fact]
    public void LongPrefixStillReachesShortestZone()
    {
        var index = new ZoneIndex(new[] { new[] { "org", "abc.example" } });
        Assert.Equal(0, index.First("long.subdomain.EXAMPLE.org"));
        Assert.Equal(-1, index.First("io"));
        Assert.Equal(-1, new ZoneIndex(Array.Empty<string[]>()).First("example.org"));
    }

    [Fact]
    public void RepeatedMixedCaseQueriesAllocateNoSuffixStrings()
    {
        var index = new ZoneIndex(new[] { new[] { "other.test" }, new[] { "*.Example.test" } });
        const string name = "a.b.c.d.e.EXAMPLE.test";
        Assert.Equal(1, index.First(name));
        var before = GC.GetAllocatedBytesForCurrentThread();
        var sum = 0;
        for (int i = 0; i < 10_000; i++)
            sum += index.First(name);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(10_000, sum);
        Assert.Equal(0, bytes);
    }

    [Fact]
    public void TheFirstCoveringRuleWins()
    {
        string[][] rules =
        [
            ["*.discord.com"],
            ["updates.discord.com", "*.ru"],
            ["amdm.ru"],
        ];

        var index = new ZoneIndex(rules);

        Assert.Equal(0, index.First("updates.discord.com"));
        Assert.Equal(0, index.First("DISCORD.COM"));
        Assert.Equal(1, index.First("amdm.ru"));
        Assert.Equal(1, index.First("ru"));
        Assert.Equal(-1, index.First("example.com"));
        Assert.Equal(-1, index.First("notdiscord.com"));
    }

    [Fact]
    public void MatchesTheBruteForceOnRandomRules()
    {
        var random = new Random(15_10);
        string[] labels = ["ru", "com", "net", "amdm", "discord", "cdn", "api", "x", "su", "xn--p1ai"];

        string Name(int depth) => string.Join('.', Enumerable.Range(0, depth).Select(_ => labels[random.Next(labels.Length)]));

        var rules = Enumerable.Range(0, 40)
            .Select(_ => Enumerable.Range(0, random.Next(1, 6))
                .Select(_ => (random.Next(3) == 0 ? "*." : "") + Name(random.Next(1, 4)))
                .ToArray())
            .ToList();

        var index = new ZoneIndex(rules);

        for (int i = 0; i < 2000; i++)
        {
            var name = Name(random.Next(1, 5));

            Assert.Equal(BruteFirst(rules, name), index.First(name));
        }
    }
}
