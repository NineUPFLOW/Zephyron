using System.Net;
using Zephyron.Proxy;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>Узел видео, закрытый провайдером по адресу (отчёт 11.12): отказ в hosts, а не смена способа обхода.</summary>
public sealed class VideoNodeFilteredTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "zy-node-" + Guid.NewGuid().ToString("N"));

    public VideoNodeFilteredTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Closed_node_is_refused_and_rechecked_like_the_guard_round()
    {
        var hosts = Path.Combine(_dir, "hosts");
        var state = Path.Combine(_dir, "video-guard.json");
        File.WriteAllText(hosts, "127.0.0.1 localhost\r\n");
        const string node = "rr1---sn-nx5pm-3ggl.googlevideo.com";

        var refused = VideoNodeGuard.RefuseFiltered([(node, IPAddress.Parse("74.125.173.198"))], hosts, state);

        Assert.Equal([node], refused);
        Assert.Contains(File.ReadAllLines(hosts), l => l.StartsWith("0.0.0.0", StringComparison.Ordinal) && l.Contains(node));
        Assert.False(VideoNodeGuard.Load(state)[node].Hang);

        // Второй раз — тот же узел уже под отказом.
        Assert.Empty(VideoNodeGuard.RefuseFiltered([(node, IPAddress.Parse("74.125.173.198"))], hosts, state));
    }
}
