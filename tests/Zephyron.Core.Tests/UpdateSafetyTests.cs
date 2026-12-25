using Zephyron.Core.Updates;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>Аудит обновления 09.12: прерванная подмена, правленые списки, запасной сценарий.</summary>
public sealed class UpdateSafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zephyron-safety-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void NextAttemptDoesNotOverwriteAnOpenScript()
    {
        var plan = new UpdatePlan { StagedAt = _root, Files = 1, Kept = [] };
        var first = UpdateInstaller.WriteApplyScript(plan, _root, "Zephyron.exe");
        try
        {
            using var held = File.OpenRead(first);
            var second = UpdateInstaller.WriteApplyScript(plan, _root, "Zephyron.exe");
            Assert.NotEqual(first, second);
            File.Delete(second);
        }
        finally
        {
            File.Delete(first);
        }
    }

    [Fact]
    public void Lists_are_never_removed_as_stale() =>
        Assert.False(StaleFiles.IsRemovable(Path.Combine("config", "lists", "foo.txt")));

    [Fact]
    public void Fallback_script_does_not_copy_the_manifest()
    {
        var path = UpdateInstaller.WriteApplyScript(
            new UpdatePlan { StagedAt = @"C:\zy\runtime\update\Zephyron-9.9.9", Files = 1, Kept = [] }, @"C:\zy\", relaunch: "Zephyron.exe");

        Assert.Contains(File.ReadAllLines(path), l => l.StartsWith("robocopy", StringComparison.Ordinal) && l.Contains(StaleFiles.ManifestName));
    }

    [Fact]
    public void Interrupted_swap_keeps_the_old_files()
    {
        var backup = Path.Combine(_root, "runtime", "update", "backup");
        Directory.CreateDirectory(backup);
        File.WriteAllText(Path.Combine(backup, "a.txt"), "прежний");
        File.WriteAllText(Path.Combine(_root, UpdateInstaller.PendingMarker), "подмена началась");

        UpdateInstaller.CleanUp(_root);

        Assert.False(Directory.Exists(Path.Combine(_root, "runtime", "update")));
        var kept = Assert.Single(Directory.GetDirectories(Path.Combine(_root, "backups"), "update-*"));
        Assert.Equal("прежний", File.ReadAllText(Path.Combine(kept, "a.txt")));
        Assert.False(File.Exists(Path.Combine(_root, UpdateInstaller.PendingMarker)));
    }
}
