using Zephyron.Core.Themes;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>«Случайная тема» всегда проходит ту же проверку, что и наши темы.</summary>
public sealed class RandomThemeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "zy-random-themes-" + Guid.NewGuid().ToString("N"));

    public RandomThemeTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void EverySeedGivesAReadableTheme()
    {
        for (int seed = 0; seed < 300; seed++)
        {
            var draft = RandomTheme.Create(new Random(seed));

            Assert.Empty(ThemeFixer.Failing(draft.Colors));
            Assert.Contains("·", draft.Name);
        }
    }

    [Fact]
    public void ASavedRandomThemeLoadsAndApplies()
    {
        for (int seed = 0; seed < 20; seed++)
        {
            var id = ThemeWriter.Save(RandomTheme.Create(new Random(seed)), root: _root);
            var load = ThemeLoader.Load(id, _root);

            Assert.True(load.Ok, string.Join("; ", load.Problems));
        }
    }
}
