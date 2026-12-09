using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>Аудит обновления 09.12: одно поле не того типа сбрасывало все настройки к заводским.</summary>
public sealed class SettingsRepairTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "zy-settings-" + Guid.NewGuid().ToString("N") + ".json");

    public void Dispose()
    {
        foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(_path) + "*"))
            File.Delete(f);
    }

    [Fact]
    public void One_bad_field_drops_only_itself()
    {
        File.WriteAllText(_path, """
            { "PreferredServer": "Швеция · Avocado", "FavoriteServers": "не список", "SubscriptionUrl": "https://a.example/s", "ExitCheckSeconds": "много" }
            """);

        var read = AppSettings.TryLoad(_path, out var result);

        Assert.Equal(AppSettings.ReadResult.Read, result);
        Assert.Equal("Швеция · Avocado", read.PreferredServer);
        Assert.Equal("https://a.example/s", read.SubscriptionUrl);
        Assert.Empty(read.FavoriteServers);
        Assert.False(read.LoadFailed);
        Assert.Single(Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(_path) + ".bad-*"));
    }
}
