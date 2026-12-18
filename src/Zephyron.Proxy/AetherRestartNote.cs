using Zephyron.Core;

namespace Zephyron.Proxy;

/// <summary>
/// Записка окна движку aether: «перезапустись с новым способом подключения».
/// </summary>
/// <remarks>
/// <para>
/// Сторож WARP (окно) меняет способ подключения после трёх промахов подряд
/// (<c>Warp.Ways</c>). Прежде для этого перезапускались все движки разом —
/// и рвались соединения десинка и туннеля, вины WARP не касающиеся. Теперь
/// сторож пишет файл способа и эту записку, а надзор перезапускает только
/// службу aether: туннель sing-box и десинк живут своей жизнью.
/// </para>
/// <para>
/// Тот же канал-файл и тот же штамп, что у <see cref="ExitPin"/>: надзор —
/// отдельный процесс, и новый IPC ради одной строки не нужен. В записке —
/// причина, для журнала движка.
/// </para>
/// </remarks>
public static class AetherRestartNote
{
    public static string DefaultPath => Path.Combine("runtime", "aether-restart.txt");

    /// <summary>Оставить записку; причина идёт в журнал движка.</summary>
    public static void Write(string? reason, string? path = null)
    {
        var target = Path.GetFullPath(path ?? DefaultPath);
        var before = File.Exists(target) ? File.GetLastWriteTimeUtc(target) : DateTime.MinValue;

        AtomicFile.WriteAllText(target, reason ?? string.Empty);

        // Две записки в одну долю секунды мтайм не различит — штамп обязан расти.
        if (File.GetLastWriteTimeUtc(target) <= before)
            File.SetLastWriteTimeUtc(target, before.AddMilliseconds(1));
    }

    /// <summary>Штамп записки сейчас: записки старше запуска службы не в счёт.</summary>
    public static DateTime Stamp() => File.Exists((DefaultPath)) ? File.GetLastWriteTimeUtc(DefaultPath) : DateTime.MinValue;

    /// <summary>Новая ли записка с прошлого раза; тогда — что в ней написано.</summary>
    public static bool TryTake(string? path, ref DateTime stamp, out string? reason)
    {
        reason = null;

        try
        {
            var file = Path.GetFullPath(path ?? DefaultPath);

            if (!File.Exists(file))
                return false;

            var now = File.GetLastWriteTimeUtc(file);

            if (now <= stamp)
                return false;

            var text = File.ReadAllText(file).Trim();
            stamp = now;
            reason = text.Length == 0 ? null : text;
            return true;
        }
        catch (IOException)
        {
            // Пишут прямо сейчас — возьмём на следующем опросе.
            return false;
        }
    }
}
