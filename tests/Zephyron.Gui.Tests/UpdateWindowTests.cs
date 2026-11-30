using Zephyron.Core.Updates;
using Zephyron.Gui.Views;
using Xunit;

namespace Zephyron.Gui.Tests;

/// <summary>Окно «Обновление Zephyron» (прототип #w-update).</summary>
public sealed class UpdateWindowTests
{
    private static ReleaseInfo Release(string version, string notes) => new()
    {
        Version = version,
        Tag = "v" + version,
        ArchiveUrl = $"https://example/Zephyron-{version}.zip",
        ArchiveSize = 1_000_000,
        Notes = notes,
    };

    [Fact]
    public void TheWindowIsCreatedAndClosingMeansLater()
    {
        // Крестик — это «Позже»: о версии напомнят при следующем запуске.
        Sta.Run(() =>
        {
            var window = new UpdateWindow(Release("9.9.9", "# Что нового\n\n## Новое:\n\n**Проверка.** Текст."));

            Assert.Equal(UpdateChoice.Later, window.Choice);
            Assert.NotEmpty(window.Notes.Children);
            Assert.True(window.OffersInstall);
            Assert.Equal("Вышла версия 9.9.9", window.Heading.Text);
            Assert.Equal(System.Windows.Visibility.Visible, window.SkipButton.Visibility);
            Assert.Equal("Позже", window.LaterButton.Content);

            window.Close();
        });
    }

    [Fact]
    public void TheFoundVersionIsSelectedInTheTimeline()
    {
        Sta.Run(() =>
        {
            var window = new UpdateWindow(Release("9.9.0", "## Новое:\n\n**Первое.** Текст."));

            Assert.Equal("9.9.0", window.Selected);
            Assert.Single(window.Timeline.Children);

            window.Close();
        });
    }

    [Fact]
    public void AtTheLatestVersionInstallIsOff()
    {
        // «Проверить» при последней версии открывает то же окно, но «Обновить» погашена.
        Sta.Run(() =>
        {
            var window = new UpdateWindow(Release(UpdateCheck.Current, "## Новое:\n\n**Проверка.** Текст."));

            Assert.False(window.OffersInstall);
            Assert.Equal("У вас последняя версия", window.Heading.Text);
            Assert.NotEmpty(window.Notes.Children);

            // Пропускать нечего, напоминать не о чем.
            Assert.Equal(System.Windows.Visibility.Collapsed, window.SkipButton.Visibility);
            Assert.Equal("Закрыть", window.LaterButton.Content);

            window.Close();
        });
    }
}
