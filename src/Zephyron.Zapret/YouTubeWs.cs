namespace Zephyron.Zapret;

/// <summary>
/// «YouTube WS»: малое окно приёма всем соединениям к серверам видео googlevideo.
/// </summary>
/// <remarks>
/// <para>
/// Фильтр провайдера узнаёт сервер видео по первому пакету его ответа. Окно приёма в один
/// байт (wssize:wsize=1:scale=1) заставляет сервер отвечать мелкими кусками, и фильтр ответа
/// не узнаёт. Плата — скорость: чем дальше узел кэша Google, тем медленнее видео. Модули
/// <c>wssize-retry</c> (повтор первого SYN без окна, если с окном сервер молчит) и
/// <c>wssize-compensate</c> (возврат нормального окна, когда ответ уже прошёл) берегут скорость.
/// </para>
/// <para>
/// Перенесено 11.12 из стратегий 2.0.0 (MIT): отдельный профиль раньше всех секций, три
/// варианта приветствия. Наше <see cref="VideoWindow"/> делает то же точечно — только адресам,
/// у которых ответ уже срезали; WS — всем узлам сразу, поэтому вместе их не ставим.
/// </para>
/// </remarks>
public static class YouTubeWs
{
    /// <summary>Варианты: ключ настройки, подпись и что делать с приветствием TLS.</summary>
    public static IReadOnlyList<(string Key, string Title, string[] Steps, string? Blob)> Modes { get; } =
    [
        ("ws-disorder", "Обычный", ["--lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero"], null),
        ("ws-disorder2", "Сильнее", ["--lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero"], null),
        ("ws-fake", "С подделкой",
            ["--lua-desync=fake:blob=zy_ws_zero:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=5",
             "--lua-desync=multidisorder:pos=1,midsld:ip_id=zero"],
            "--blob=zy_ws_zero:0x00000000"),
    ];

    /// <summary>Вариант по ключу настройки; <c>null</c> — выключено или ключ незнаком.</summary>
    public static (string Key, string Title, string[] Steps, string? Blob)? Find(string? key)
    {
        foreach (var mode in Modes)
        {
            if (string.Equals(mode.Key, key, StringComparison.OrdinalIgnoreCase))
                return mode;
        }

        return null;
    }

    /// <summary>Глобальные ключи: модули окна, пустые пакеты в перехват, имя в кэше адресов.</summary>
    public static IReadOnlyList<string> Globals(string key, IReadOnlyCollection<string> existing)
    {
        var list = new List<string>
        {
            "--lua-init=@lua/zy-wssize-compensate.lua",
            "--lua-init=@lua/zy-wssize-retry.lua",
            "--wf-tcp-empty=1",
        };

        if (!existing.Any(a => a.StartsWith("--ipcache-hostname", StringComparison.Ordinal)))
            list.Add("--ipcache-hostname=1");

        if (Find(key)?.Blob is { } blob)
            list.Add(blob);

        return list;
    }

    /// <summary>Профиль googlevideo: окно на первых пакетах, затем выбранный приём для приветствия.</summary>
    public static IReadOnlyList<string> Profile(string key)
    {
        var mode = Find(key) ?? Modes[0];

        return
        [
            "--new",
            "--name=Zephyron: YouTube WS",
            "--filter-tcp=443",
            "--hostlist-domains=googlevideo.com",
            "--payload=all",
            "--in-range=-s1",
            "--lua-desync=wssize_first_retry",
            "--lua-desync=wssize_compensate",
            "--in-range=x",
            "--lua-desync=wssize:wsize=1:scale=1",
            "--payload=tls_client_hello",
            .. mode.Steps,
        ];
    }
}
