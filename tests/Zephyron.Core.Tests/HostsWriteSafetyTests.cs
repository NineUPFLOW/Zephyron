using Zephyron.Proxy;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>Аудит hosts 09.12: файл только для чтения не принимал пин, а атрибут — часть защиты человека.</summary>
public sealed class HostsWriteSafetyTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "zy-hosts-ro-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(_path) + "*"))
        {
            File.SetAttributes(f, FileAttributes.Normal);
            File.Delete(f);
        }
    }

    [Fact]
    public void Read_only_hosts_takes_the_pin_and_stays_read_only()
    {
        File.WriteAllLines(_path, ["127.0.0.1 localhost", "9.9.9.9 my.example"]);
        File.SetAttributes(_path, FileAttributes.ReadOnly);

        HostsEditor.Pin(new Dictionary<string, string> { ["a.example"] = "1.2.3.4" }, _path);

        Assert.Equal("1.2.3.4", HostsEditor.Pins(_path)["a.example"]);
        Assert.Contains("9.9.9.9 my.example", File.ReadAllLines(_path));
        Assert.True(File.GetAttributes(_path).HasFlag(FileAttributes.ReadOnly));
    }

    [Fact]
    public void Concurrent_pins_from_two_writers_are_both_kept()
    {
        File.WriteAllLines(_path, ["127.0.0.1 localhost"]);

        Parallel.For(0, 2, writer =>
        {
            for (int i = 0; i < 15; i++)
                HostsEditor.Pin(new Dictionary<string, string> { [$"w{writer}-{i}.example"] = "1.2.3.4" }, _path);
        });

        Assert.Equal(30, HostsEditor.Pins(_path).Count);
    }
}

/// <summary>Аудит hosts 09.12: кодировка.</summary>
public sealed class HostsTextTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "zy-hosts-enc-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(_path) + "*"))
            File.Delete(f);
    }

    [Fact]
    public void Ansi_hosts_keeps_russian_comments_after_a_pin()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        File.WriteAllText(_path, "# мой сервер дома\r\n192.168.0.5 nas.local\r\n", System.Text.Encoding.GetEncoding(1251));

        HostsEditor.Pin(new Dictionary<string, string> { ["a.example"] = "1.2.3.4" }, _path);

        Assert.Contains("# мой сервер дома", File.ReadAllLines(_path));
    }
}
