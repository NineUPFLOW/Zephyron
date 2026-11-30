using Zephyron.Gui.Views;
using Xunit;

namespace Zephyron.Gui.Tests;

public sealed class BugWindowTests
{
    [Fact]
    public void IssueAddressCarriesTheDescriptionEscaped()
    {
        var url = BugWindow.IssueAddress("не открывается & падает");

        Assert.StartsWith("https://github.com/", url);
        Assert.Contains("/issues/new?body=", url);
        Assert.DoesNotContain(" ", url);
        Assert.Contains(Uri.EscapeDataString("не открывается & падает"), url);
    }

    [Fact]
    public void LongDescriptionIsCutSoTheAddressStaysOpenable()
    {
        Assert.True(BugWindow.IssueAddress(new string('я', 5000)).Length < 8000);
    }

    [Fact]
    public void TheWindowIsCreated() => Sta.Run(() => new BugWindow().Close());
}
