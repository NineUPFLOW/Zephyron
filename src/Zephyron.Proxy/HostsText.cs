using System.Text;

namespace Zephyron.Proxy;

/// <summary>Чтение hosts: UTF-8, а файл в кодировке Windows (cp1251) — как он есть.</summary>
/// <remarks>
/// Аудит hosts 09.12: файл, сохранённый Блокнотом в ANSI с русскими комментариями, читался как UTF-8,
/// и первая же запись навсегда превращала чужие комментарии в «�». Пишется hosts всегда в UTF-8.
/// </remarks>
public static class HostsText
{
    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static string[] ReadLines(string path)
    {
        var bytes = File.ReadAllBytes(path);
        string text;

        try
        {
            text = Strict.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            text = Encoding.GetEncoding(1251).GetString(bytes);
        }

        // Как File.ReadAllLines: без метки порядка байтов и без пустой строки за последним переводом.
        text = text.TrimStart('﻿');
        var lines = text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);

        return text.Length > 0 && (text.EndsWith('\n') || text.EndsWith('\r')) ? lines[..^1] : text.Length == 0 ? [] : lines;
    }
}
