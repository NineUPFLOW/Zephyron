using Zephyron.Gui.Views;
using Zephyron.Subscriptions;
using Xunit;

namespace Zephyron.Gui.Tests;

/// <summary>
/// Карточка VPN на «Обзоре»: «Откуда» и «Тип» по тегу движка. Скриншот владельца 09.12 — прочерки:
/// одно имя в двух подписках, и движок звал сервер «Швеция · 1», а поиск шёл по «Швеция».
/// </summary>
public sealed class ExitMatchTests
{
    private static int _next;

    // Разные адреса: одинаковые узлы пул считает одним и тем же (двойники).
    private static ProxyServer Server(string tag, ProxyProtocol protocol = ProxyProtocol.Vless) =>
        new() { Tag = tag, Host = $"203.0.113.{Interlocked.Increment(ref _next)}", Port = 443, Protocol = protocol, Credential = "x" };

    [Fact]
    public void Server_named_like_one_in_another_subscription_is_found_by_its_labeled_tag()
    {
        var parts = new List<(string, IReadOnlyList<ProxyServer>)>
        {
            ("1", [Server("Швеция"), Server("Нидерланды")]),
            ("2", [Server("Швеция", ProxyProtocol.Trojan)]),
        };

        var engineTag = Zephyron.Subscriptions.SubscriptionPool.Tag(parts)[0][0];

        Assert.NotEqual("Швеция", engineTag);
        Assert.Equal(("1", Server("Швеция").ProtocolName), StatusView.Match(parts, engineTag));
        Assert.Equal(("1", Server("Нидерланды").ProtocolName), StatusView.Match(parts, "Нидерланды"));
        Assert.Null(StatusView.Match(parts, "Германия"));
    }

    /// <summary>
    /// Карточка не повторяет подписку трижды (владелец 09.12): «Сервер» — имя сервера, «Откуда» — подписка.
    /// </summary>
    [Fact]
    public void Server_name_drops_the_subscription_label()
    {
        string[] subscriptions = ["Wisekeys VPN", "Avocado"];

        Assert.Equal("Швеция", StatusView.ShortName("🇸🇪 Швеция · Wisekeys VPN", subscriptions));
        Assert.Equal("Нидерланды | Торрент", StatusView.ShortName("Нидерланды | Торрент", subscriptions));
        Assert.Equal("Порт · 443", StatusView.ShortName("Порт · 443", subscriptions));
    }
}
