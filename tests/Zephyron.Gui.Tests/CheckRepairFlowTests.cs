using System.IO;
using Xunit;

namespace Zephyron.Gui.Tests;

/// <summary>Точечное исправление не должно выдавать перепроверку без записи.</summary>
public sealed class CheckRepairFlowTests
{
    [Fact]
    public void Block_check_repair_applies_only_after_confirmed_write()
    {
        var picker = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "Code", "AutoPickWindow.xaml.cs.txt"));
        var check = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "Code", "CheckView.xaml.cs.txt"));

        Assert.Contains("public bool ChangesWritten", picker);
        Assert.Contains("_applyOnFinish = true", picker);
        Assert.Contains("await WriteAsync()", picker);
        Assert.Contains("if (!picker.ChangesWritten)", check);
        Assert.Contains("Подбор не записал подтверждённый маршрут", check);
    }
}
