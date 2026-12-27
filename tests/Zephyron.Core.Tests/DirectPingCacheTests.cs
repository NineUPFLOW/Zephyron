using Zephyron.Proxy;
using Xunit;

namespace Zephyron.Core.Tests;

public sealed class DirectPingCacheTests
{
    [Fact]
    public void Direct_measurements_survive_reload_and_expire()
    {
        var path = Path.Combine(Path.GetTempPath(), $"zephyron-direct-{Guid.NewGuid():N}.json");
        try
        {
            var cache = DirectPingCache.Load(path);
            cache.Set([new KeyValuePair<string, double?>("NL", 42)]);
            cache.Save(path);

            var restored = DirectPingCache.Load(path);
            Assert.Equal(42, restored.Find("NL", TimeSpan.FromMinutes(1))?.LatencyMs);
            Assert.Null(restored.Find("NL", TimeSpan.Zero));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".tmp");
        }
    }
}
