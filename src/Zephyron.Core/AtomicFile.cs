using System.Text;

namespace Zephyron.Core;

/// <summary>
/// Запись файла через временный соседний: обрыв посреди записи не оставит
/// от настроек половину файла.
/// </summary>
public static class AtomicFile
{
    public static void WriteAllText(string path, string contents, Encoding? encoding = null)
    {
        encoding ??= new UTF8Encoding(false);
        WriteAllBytes(path, [.. encoding.GetPreamble(), .. encoding.GetBytes(contents)]);
    }

    public static void WriteAllBytes(string path, byte[] contents)
    {
        var temp = TempPath(path);

        try
        {
            WriteDurable(temp, contents);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    public static Task WriteAllTextAsync(string path, string contents, Encoding? encoding = null, CancellationToken cancellationToken = default) =>
        Task.Run(() => WriteAllText(path, contents, encoding), cancellationToken);

    /// <summary>
    /// Пишет и сбрасывает на диск до переименования. Без сброса NTFS после пропадания питания
    /// может оставить переименованный, но пустой файл: настройки читались как испорченные,
    /// и человек оставался без подписки.
    /// </summary>
    public static void WriteDurable(string path, byte[] contents)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        stream.Write(contents);
        stream.Flush(flushToDisk: true);
    }
    // Рядом с целью: Move в пределах одного тома — атомарная замена.
    private static string TempPath(string path) => path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
