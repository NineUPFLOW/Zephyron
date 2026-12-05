using System.Text.RegularExpressions;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>
/// Секция «на всё» (фильтр портов без своего списка) стоит после секций со своим списком.
/// </summary>
/// <remarks>
/// winws2 берёт первую подошедшую секцию. Аудит 05.12: в «general ALT11» из Zapret GUI секции
/// «Все сайты (айпи)» и «Все сайты UDP» стояли выше Discord и забирали его TCP и голос своей
/// стратегией — с ALT11 у Flowseal Discord работал, у нас нет.
/// </remarks>
public sealed class PresetOrderTests
{
    private static readonly Regex Listed = new(@"^--(hostlist|ipset|hostlist-domains|ipset-ip|filter-l7)=", RegexOptions.Multiline);
    private static readonly Regex Ports = new(@"^--filter-(tcp|udp)=", RegexOptions.Multiline);

    private static string? Repository()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Zephyron.sln")))
                return directory.FullName;
        }

        return null;
    }

    [Fact]
    public void No_catch_all_section_shadows_a_listed_one()
    {
        if (Repository() is not { } root)
            return;

        foreach (var file in Directory.GetFiles(Path.Combine(root, "presets"), "*.txt"))
        {
            var sections = File.ReadAllText(file).Replace("\r\n", "\n").Split("\n--new\n").Skip(1).ToList();
            bool seenCatchAll = false;

            foreach (var section in sections)
            {
                bool catchAll = Ports.IsMatch(section) && !Listed.IsMatch(section);

                Assert.False(seenCatchAll && !catchAll,
                    $"{Path.GetFileName(file)}: секция «на всё» выше секции со своим списком — та никогда не сработает");

                seenCatchAll |= catchAll;
            }
        }
    }
}
