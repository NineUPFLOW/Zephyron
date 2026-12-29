using System.IO;
using Xunit;

namespace Zephyron.Gui.Tests;

/// <summary>Вложенные кнопки шапки папки не должны менять состояние самой папки.</summary>
public sealed class RoutesInteractionTests
{
    [Fact]
    public void Folder_autofill_toggle_stops_click_bubbling()
    {
        var source = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "Code", "RoutesView.xaml.cs.txt"));
        var start = source.IndexOf("private void OnAutoFill", StringComparison.Ordinal);

        Assert.True(start >= 0, "Обработчик автодобавления не найден.");

        var end = source.IndexOf("\n    }", start, StringComparison.Ordinal);
        Assert.True(end > start, "Граница обработчика автодобавления не найдена.");

        Assert.Contains("e.Handled = true", source[start..end]);
    }
}
