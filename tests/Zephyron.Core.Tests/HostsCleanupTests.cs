using Zephyron.Proxy;
using Xunit;

namespace Zephyron.Core.Tests;

public sealed class HostsCleanupTests
{
    [Fact]
    public void CleanupForeign_keeps_our_block_and_unrelated_names()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hosts-{Guid.NewGuid():N}");
        File.WriteAllLines(path, [
            "1.1.1.1 chatgpt.com keep.example",
            HostsEditor.BlockBegin,
            "2.2.2.2 chatgpt.com",
            HostsEditor.BlockEnd,
        ]);

        var result = HostsEditor.CleanupForeign(["chatgpt.com"], path);
        var text = File.ReadAllText(path);

        Assert.Equal(1, result.Removed);
        Assert.Contains("keep.example", text);
        Assert.Contains("2.2.2.2 chatgpt.com", text);
        Assert.NotNull(result.Backup);
    }
}
