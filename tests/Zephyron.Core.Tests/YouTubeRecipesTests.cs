using Zephyron.Zapret;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>Способ обхода YouTube в нашем пресете: подстановка, память, круг.</summary>
public sealed class YouTubeRecipesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ytrecipe-" + Guid.NewGuid().ToString("N"));

    public YouTubeRecipesTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static ZapretSection Section(string name, params string[] raw) => new()
    {
        Name = name,
        HostListPaths = [],
        InlineDomains = [],
        IpSetPaths = [],
        DesyncRecipes = raw.Where(a => a.StartsWith("--lua-desync=")).Select(a => a["--lua-desync=".Length..]).ToList(),
        RawArguments = raw,
    };

    private static ZapretPreset Preset(params ZapretSection[] sections) => new()
    {
        Name = "Zephyron Adaptive",
        FilePath = "x.txt",
        GlobalArguments = [],
        Sections = sections,
    };

    /// <summary>
    /// Способ из Default v5 Zapret GUI: страницам — два шага с приветствием max.ru, видео — свой разрез.
    /// Отчёт 09.12 (Башинформсвязь): на Default v5 YouTube работает, на Adaptive «хромает».
    /// </summary>
    [Fact]
    public void A_recipe_can_give_pages_and_video_their_own_steps()
    {
        int v5 = YouTubeRecipes.Recipes.Count - 1;
        var applied = YouTubeRecipes.Apply(Preset(
            Section(YouTubeRecipes.SectionName, "--hostlist=lists/youtube.txt", "--lua-desync=multisplit:pos=2"),
            Section(YouTubeRecipes.VideoSectionName, "--hostlist=lists/googlevideo.txt", "--lua-desync=multisplit:pos=2")), v5);

        Assert.Equal(
            ["--hostlist=lists/youtube.txt", "--lua-desync=fake:blob=tls_max:badsum:repeats=8",
             "--lua-desync=multidisorder:pos=1:seqovl=681:seqovl_pattern=tls_max"],
            applied.Sections[0].RawArguments);
        Assert.Equal(
            ["--hostlist=lists/googlevideo.txt", "--lua-desync=multisplit:pos=sniext+1,midsld:seqovl=652"],
            applied.Sections[1].RawArguments);
    }

    [Fact]
    public void TheChosenRecipeReplacesTheYouTubeSectionSteps()
    {
        var preset = Preset(
            Section(YouTubeRecipes.SectionName, "--filter-tcp=80,443", "--hostlist=lists/youtube.txt", "--out-range=-d8",
                "--lua-desync=multisplit:pos=2", "--lua-desync=extra:x=1", "--new-tail=1"),
            Section("Google (сервисы)", "--hostlist=lists/google.txt", "--lua-desync=fake:blob=tls_google"),
            Section(YouTubeRecipes.VideoSectionName, "--hostlist=lists/googlevideo.txt", "--lua-desync=multisplit:pos=2"));

        var applied = YouTubeRecipes.Apply(preset, 2);
        var youtube = applied.Sections[0];

        Assert.Equal(["--hostlist=lists/googlevideo.txt", "--lua-desync=" + YouTubeRecipes.Recipes[2]], applied.Sections[2].RawArguments);

        Assert.Equal(
            ["--filter-tcp=80,443", "--hostlist=lists/youtube.txt", "--out-range=-d8", "--lua-desync=" + YouTubeRecipes.Recipes[2], "--new-tail=1"],
            youtube.RawArguments);
        Assert.Equal([YouTubeRecipes.Recipes[2]], youtube.DesyncRecipes);
        Assert.Same(preset.Sections[1], applied.Sections[1]);
    }

    [Fact]
    public void ABadIndexFallsBackToTheFirstRecipe()
    {
        var preset = Preset(Section(YouTubeRecipes.SectionName, "--lua-desync=old"));

        Assert.Equal("--lua-desync=" + YouTubeRecipes.Recipes[0], YouTubeRecipes.Apply(preset, 99).Sections[0].RawArguments[0]);
    }

    [Fact]
    public void TheChoiceIsRememberedAndGoesRound()
    {
        var path = Path.Combine(_dir, "runtime", "youtube-recipe.txt");

        Assert.Equal(0, YouTubeRecipes.Read(path));

        YouTubeRecipes.Write(3, path);
        Assert.Equal(3, YouTubeRecipes.Read(path));

        // Выбор из прошлого (другая версия, другая сеть) — снова первый способ.
        Assert.Equal(0, YouTubeRecipes.Read(path, DateTime.UtcNow + YouTubeRecipes.Memory + TimeSpan.FromMinutes(1)));

        File.WriteAllText(path, "мусор");
        Assert.Equal(0, YouTubeRecipes.Read(path));

        Assert.Equal(0, YouTubeRecipes.Next(YouTubeRecipes.Recipes.Count - 1));
    }

    /// <summary>
    /// Adaptive V2 (13.12): способ 1 — его собственный приём, дальше рецепты Adaptive; номер — в своём файле.
    /// </summary>
    [Fact]
    public void Adaptive_v2_starts_with_its_own_recipe()
    {
        var own = Preset(Section(YouTubeRecipes.SectionName, "--hostlist=lists/youtube.txt", "--lua-desync=strong:x=1")) with
        {
            Name = YouTubeRecipes.OwnFirstPreset,
        };

        Assert.True(YouTubeRecipes.Applies(YouTubeRecipes.OwnFirstPreset));
        Assert.Equal(YouTubeRecipes.Recipes.Count + 1, YouTubeRecipes.Count(YouTubeRecipes.OwnFirstPreset));
        Assert.NotEqual(YouTubeRecipes.StatePath, YouTubeRecipes.StatePathFor(YouTubeRecipes.OwnFirstPreset));

        Assert.Same(own, YouTubeRecipes.Apply(own, 0));
        Assert.Equal("--lua-desync=" + YouTubeRecipes.Recipes[0], YouTubeRecipes.Apply(own, 1).Sections[0].RawArguments[1]);
        Assert.Same(own, YouTubeRecipes.Apply(own, 99));

        Assert.Equal(0, YouTubeRecipes.Next(YouTubeRecipes.Recipes.Count, YouTubeRecipes.OwnFirstPreset));
    }

    /// <summary>Отчёт 13.12: рабочий способ 5 через 12 часов сбрасывался на первый — теперь срок от последней удачи.</summary>
    [Fact]
    public void A_confirmed_recipe_is_kept_past_the_memory()
    {
        var path = Path.Combine(_dir, "runtime", "youtube-recipe.txt");
        YouTubeRecipes.Write(4, path);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow - YouTubeRecipes.Memory - TimeSpan.FromHours(1));

        Assert.Equal(0, YouTubeRecipes.Read(path));

        YouTubeRecipes.Confirm(path);
        Assert.Equal(4, YouTubeRecipes.Read(path));
    }

    [Theory]
    [InlineData("Zephyron Adaptive", true)]
    [InlineData("Universal V12 Lite", false)]
    [InlineData("Zephyron Strict", false)]
    [InlineData(null, false)]
    public void OnlyOurPresetChangesRecipes(string? name, bool expected) =>
        Assert.Equal(expected, YouTubeRecipes.Applies(name));

    [Fact]
    public void TheShippedPresetHasTheSectionWithTheFirstRecipe()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);

        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Zephyron.sln")))
            root = root.Parent;

        if (root is null)
            return;

        var preset = new PresetReader().Load(Path.Combine(root.FullName, "presets", "Zephyron Adaptive.txt"));
        var section = Assert.Single(preset.Sections, s => s.Name == YouTubeRecipes.SectionName);

        Assert.Equal([YouTubeRecipes.Recipes[0]], section.DesyncRecipes);
        Assert.Equal([YouTubeRecipes.Recipes[0]], Assert.Single(preset.Sections, s => s.Name == YouTubeRecipes.VideoSectionName).DesyncRecipes);
        // Рецепт YouTube меняет программа: circular в его секциях сбивал соседние сайты.
        // У Discord он свой (23.11) — в секциях только с именами Discord.
        Assert.DoesNotContain(preset.Sections
            .Where(s => s.RawArguments.Any(a => a.Contains("youtube", StringComparison.OrdinalIgnoreCase) || a.Contains("google", StringComparison.OrdinalIgnoreCase) && a.StartsWith("--hostlist", StringComparison.Ordinal)))
            .SelectMany(s => s.RawArguments), a => a.Contains("circular", StringComparison.Ordinal));
    }
}
