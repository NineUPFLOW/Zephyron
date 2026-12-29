using Zephyron.Gui.Views;
using Zephyron.Proxy;
using Xunit;

namespace Zephyron.Gui.Tests;

public sealed class PinJournalTests
{
    [Fact]
    public void Pin_check_is_summarized_without_one_line_per_host()
    {
        var picks = new[]
        {
            new PinPick("ok.example", null, []),
            new PinPick("second.example", null, []),
            new PinPick("third.example", null, []),
            new PinPick("fourth.example", null, []),
        };

        var text = PinWindow.JournalSummary(picks, "запущены");

        Assert.Contains("имён 4, подобрано 0, без рабочего адреса 4", text);
        Assert.Contains("ok.example, second.example, third.example и ещё 1", text);
        Assert.Contains("Движки запущены", text);
        Assert.DoesNotContain("проверено", text);
    }
}
