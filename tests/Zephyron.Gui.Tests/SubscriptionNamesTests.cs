using Zephyron.Gui;
using Xunit;

namespace Zephyron.Gui.Tests;

/// <summary>Имена подписок из них самих — и без сюрпризов при обновлении (владелец 09.12).</summary>
public sealed class SubscriptionNamesTests
{
    private static SubscriptionBook Book(params SubscriptionEntry[] entries)
    {
        var book = new SubscriptionBook();
        book.Entries.AddRange(entries);
        return book;
    }

    [Fact]
    public void Auto_names_take_the_title_own_names_stay()
    {
        var book = Book(
            new SubscriptionEntry { Name = "1", Url = "https://a.example/s" },
            new SubscriptionEntry { Name = "Мой", Url = "https://b.example/s", OwnName = true },
            new SubscriptionEntry { Name = "3", Url = "https://www.c.example/s" });

        var renamed = book.NameFromSubscriptions(url => url.Contains("a.") ? "Avocado" : url.Contains("b.") ? "Wisekeys" : "");

        Assert.Equal([("1", "Avocado"), ("3", "c.example")], renamed);
        Assert.Equal(["Avocado", "Мой", "c.example"], book.Entries.Select(e => e.Name));
    }

    [Fact]
    public void Unread_subscription_or_a_lost_title_keeps_the_name()
    {
        var book = Book(
            new SubscriptionEntry { Name = "2", Url = "https://a.example/s" },
            new SubscriptionEntry { Name = "Avocado", Url = "https://b.example/s", NamedFromTitle = true });

        Assert.Empty(book.NameFromSubscriptions(url => url.Contains("a.") ? null : ""));
        Assert.Equal(["2", "Avocado"], book.Entries.Select(e => e.Name));

        // Поставщик сменил заголовок — имя за ним.
        Assert.Equal([("Avocado", "Avocado Pro")], book.NameFromSubscriptions(url => url.Contains("b.") ? "Avocado Pro" : null));
    }
}
