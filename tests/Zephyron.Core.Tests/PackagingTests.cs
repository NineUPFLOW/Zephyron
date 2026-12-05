using System.Text.RegularExpressions;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>
/// Что кладут в архив выпуска pack.cmd и release.yml.
/// </summary>
/// <remarks>
/// Аудит 05.12: в 2.0.0 «Сигнал» ушёл без background.jpg — тема не проходила проверку, и «Оформление»
/// не сохраняло ни одной настройки. Тема с картинкой обязана быть в списке, который копирует картинку.
/// </remarks>
public sealed class PackagingTests
{
    private static string? Repository()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Zephyron.sln")))
                return directory.FullName;
        }

        return null;
    }

    /// <summary>Темы, которые упаковщик кладёт целиком (с картинкой), — из строки цикла с картинками.</summary>
    private static IReadOnlyList<string> PictureThemes(string text, string loop) =>
        // Имя в кавычках — одно, даже с пробелом («Peach Static»).
        Regex.Matches(Regex.Match(text, loop).Groups["list"].Value, @"""(?<q>[^""]+)""|(?<w>\S+)")
            .Select(m => m.Groups["q"].Success ? m.Groups["q"].Value : m.Groups["w"].Value)
            .ToList();

    [Fact]
    public void Every_shipped_theme_with_a_picture_ships_its_picture()
    {
        if (Repository() is not { } root)
            return;

        var pack = File.ReadAllText(Path.Combine(root, "pack.cmd"));
        var release = File.ReadAllText(Path.Combine(root, ".github", "workflows", "release.yml"));

        var packPictures = PictureThemes(pack, @"for %%T in \((?<list>[^)]*)\) do \(\s*\r?\n\s*robocopy[^\n]*background\.jpg");
        var releasePictures = PictureThemes(release, @"for t in (?<list>[^;]*); do\s*\r?\n\s*mkdir -p ""\$STAGE/themes/\$t""\s*\r?\n\s*cp ""\$ROOT/themes/\$t/""\*");

        Assert.NotEmpty(packPictures);
        Assert.NotEmpty(releasePictures);

        foreach (var folder in Directory.GetDirectories(Path.Combine(root, "themes")))
        {
            var id = Path.GetFileName(folder);
            var json = Path.Combine(folder, "theme.json");

            // Свои темы владельца в рабочей копии (git их не видит) не поставляются — их не проверяем.
            if (!File.Exists(json) || !pack.Contains(id, StringComparison.Ordinal))
                continue;

            if (Regex.IsMatch(File.ReadAllText(json), @"""image""\s*:"))
            {
                Assert.Contains(id, packPictures);
                Assert.Contains(id, releasePictures);
            }
        }
    }
}
