using Zephyron.Core;
using Zephyron.Gui.Views;
using Zephyron.Proxy;
using Xunit;

namespace Zephyron.Gui.Tests;

/// <summary>
/// «Условия замера» (владелец 09.12): в «Гибриде» писалось «Выход: ****, RU — мимо туннеля» — адрес службы,
/// не входящей в «Маршруты», а сайты из них шли через Швецию. Теперь у каждого пути своя строка.
/// </summary>
public sealed class ExitLinesTests
{
    private static readonly ExitReading Vpn = new() { Address = "185.229.221.56", Country = "SE", Tunnelled = true };
    private static readonly ExitReading Home = new() { Address = "198.51.100.7", Country = "RU", Tunnelled = false };

    [Fact]
    public void Hybrid_names_both_paths()
    {
        var lines = CheckView.ExitLines(tunnelAll: false, hybrid: true, Vpn, Home);

        Assert.Equal(["Через VPN: 185.229.221.56, SE — сайты из «Маршрутов»", $"Напрямую: {OwnAddress.Hidden}, RU — остальные сайты"], lines);
    }

    [Fact]
    public void Full_tunnel_and_no_tunnel_have_one_line()
    {
        Assert.Equal(["Через VPN: 185.229.221.56, SE — весь трафик"], CheckView.ExitLines(true, false, Vpn, Home));
        Assert.Equal([$"Напрямую: {OwnAddress.Hidden}, RU — без VPN"], CheckView.ExitLines(false, false, null, Home));
        Assert.Equal(["Через VPN: не удалось узнать адрес", $"Напрямую: {OwnAddress.Hidden}, RU — остальные сайты"],
            CheckView.ExitLines(false, true, new ExitReading { Tunnelled = true }, Home));
    }
}
