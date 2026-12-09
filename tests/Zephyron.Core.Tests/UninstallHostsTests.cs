using System.Diagnostics;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>
/// Удаление программы чистит hosts строкой PowerShell из uninstall.cmd. Аудит 09.12: она стирала вложенный
/// блок Zapret GUI вместе с нашим, а без закрывающей метки — весь остаток файла.
/// </summary>
public sealed class UninstallHostsTests : IDisposable
{
    private readonly string _hosts = Path.Combine(Path.GetTempPath(), "zy-hosts-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(_hosts) + "*"))
            File.Delete(f);
    }

    private static string Command()
    {
        var script = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "dist-template", "uninstall.cmd");
        var line = File.ReadAllLines(script).Single(l => l.StartsWith("powershell", StringComparison.Ordinal) && l.Contains("zephyron begin"));
        int start = line.IndexOf('"') + 1;
        return line[start..line.LastIndexOf('"')];
    }

    private string[] Run(params string[] lines)
    {
        var command = Command();

        // Строка без подмены пути пошла бы по настоящему hosts этой машины — такую не запускаем вовсе.
        Assert.StartsWith("$h=if($env:ZY_HOSTS){$env:ZY_HOSTS}", command);

        File.WriteAllLines(_hosts, lines);
        var info = new ProcessStartInfo("powershell.exe", ["-NoProfile", "-Command", command])
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
        };
        info.Environment["ZY_HOSTS"] = _hosts;

        using var process = Process.Start(info)!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        return File.ReadAllLines(_hosts);
    }

    [Fact]
    public void Our_lines_go_foreign_and_nested_stay()
    {
        var left = Run(
            "127.0.0.1 localhost",
            "# >>> zephyron begin >>>",
            "1.2.3.4 claude.example # zy:via=x",
            "# >>> zapret gui >>>",
            "5.6.7.8 chat.example",
            "# <<< zapret gui <<<",
            "1.2.3.5 notion.example",
            "# <<< zephyron end <<<",
            "9.9.9.9 my.example");

        Assert.Equal(["127.0.0.1 localhost", "# >>> zapret gui >>>", "5.6.7.8 chat.example", "# <<< zapret gui <<<", "9.9.9.9 my.example"], left);
    }

    [Fact]
    public void Block_without_its_end_is_left_alone()
    {
        string[] lines = ["127.0.0.1 localhost", "# >>> zephyron begin >>>", "1.2.3.4 claude.example", "9.9.9.9 my.example"];

        Assert.Equal(lines, Run(lines));
    }
}
