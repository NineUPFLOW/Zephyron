using System.IO;
using Xunit;

namespace Zephyron.Gui.Tests;

public sealed class StartupOrderingTests
{
    [Fact]
    public void Second_launch_handler_is_registered_before_background_watchers()
    {
        var source = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "Code", "App.xaml.cs.txt"));

        var tray = source.IndexOf("_tray = new TrayIcon();", StringComparison.Ordinal);
        var show = source.IndexOf("SingleInstance.OnShowRequested(TrayIcon.Show);", StringComparison.Ordinal);
        var watchers = source.IndexOf("DiscordVoiceWatch.Start", StringComparison.Ordinal);

        Assert.True(tray >= 0 && show > tray && watchers > show,
            "обработчик второго запуска должен быть установлен сразу после трея");
    }
}
