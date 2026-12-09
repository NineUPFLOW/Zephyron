using Zephyron.Core;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>Владелец 09.12: «название должно браться из самой подписки», с возможностью переименовать.</summary>
public sealed class SubscriptionNamingTests
{
    [Theory]
    [InlineData("1", true)]
    [InlineData("Подписка 3", true)]
    [InlineData("Основная", true)]
    [InlineData("Из прежней версии", true)]
    [InlineData("Мой VPN", false)]
    public void Auto_names_are_recognized(string name, bool auto) => Assert.Equal(auto, SubscriptionNaming.IsAuto(name));

    [Fact]
    public void Name_comes_from_the_title_or_the_panel_host()
    {
        Assert.Equal("Avocado VPN", SubscriptionNaming.FromSubscription("  Avocado VPN \n", "https://x.example/sub/secret"));
        Assert.Equal("panel.example.com", SubscriptionNaming.FromSubscription(null, "https://www.panel.example.com/sub/secret"));
        Assert.Null(SubscriptionNaming.FromSubscription("", "не ссылка"));
        Assert.Equal(40, SubscriptionNaming.FromSubscription(new string('я', 90), null)!.Length);
    }

    [Fact]
    public void Own_names_stay_and_taken_names_get_a_number()
    {
        var names = SubscriptionNaming.Plan(
        [
            ("1", false, "Avocado"),
            ("Мой", true, "Wisekeys"),
            ("3", false, "Avocado"),
            ("Подписка 4", false, null),
        ]);

        Assert.Equal(["Avocado", "Мой", "Avocado 2", "Подписка 4"], names);
    }

    [Fact]
    public void Labels_move_with_the_rename()
    {
        var settings = new AppSettings
        {
            PreferredServer = "🇸🇪 Швеция · 1",
            FavoriteServers = ["Нидерланды · 1", "Германия", "США · 10"],
        };

        var moved = settings.RenameLabel("1", "Avocado");

        Assert.Equal("🇸🇪 Швеция · Avocado", moved.PreferredServer);
        Assert.Equal(["Нидерланды · Avocado", "Германия", "США · 10"], moved.FavoriteServers);
    }
}
