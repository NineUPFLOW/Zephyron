using System.Text;
using Zephyron.Core.Rules;

namespace Zephyron.Zapret;

/// <summary>
/// Сети, которые человек поставил «напрямую»: winws2 их не трогает ни в одной секции.
/// </summary>
/// <remarks>
/// <para>
/// «Напрямую» по именам выводит щит (<c>WinwsCommandLine.Shield</c>), но секции пресета
/// по адресам имени не спрашивают: game filter подделывает начало потока ко всему
/// <c>ipset-all</c>, «discord.com (IP fallback)» — к сетям Google, Cloudflare и AWS.
/// Жалоба 13.11 (Heroes of Newerth): с Zephyron на «напрямую» игра не подключается,
/// с закрытым Zephyron — подключается. Поэтому свои правила «напрямую» по адресам
/// (сети, списки адресов, адреса программ) получают <c>--ipset-exclude</c> в каждой секции.
/// </para>
/// <para>
/// Только правила человека: базовые «напрямую» (ipset-ru, Riot) уже выведены пресетом
/// и <see cref="UdpOffDesync"/>, а российские сети целиком в каждой секции стоили бы памяти.
/// </para>
/// <para>
/// Пустой список winws2 понимает как «все адреса» (проверено 10.11 для --ipset), поэтому
/// в файле всегда стоит заглушка из TEST-NET-3.
/// </para>
/// </remarks>
public static class DirectAddresses
{
    // Ответы fake DNS привязаны к текущему процессу туннеля, это не адреса назначения.
    private static readonly Core.Connections.WatchContext Synthetic =
        new(["198.18.0.0/15", "fc00::/18"], []);
    public static string DefaultPath => Path.Combine("runtime", "desync-direct.txt");

    public const string Placeholder = "203.0.113.254";

    /// <summary>Сети правил человека «напрямую» по адресам.</summary>
    public static IReadOnlyList<string> Choose(IEnumerable<UserRuleEntry> entries, string? zapretRoot)
    {
        var direct = entries.Where(e => e.Enabled && !e.Off && e.Mode == RoutingMode.Direct).ToList();

        var sources = direct
            .Where(e => e.Match is MatchKind.Ip or MatchKind.IpSet)
            .Select(e => e.Value)
            .ToList();

        // Адреса программы (Программы → «адреса», их пополняет «Наблюдение») — список имён
        // по форме, но в нём сети: берём только их.
        sources.AddRange(direct
            .Where(e => e.Match == MatchKind.HostList && e.Value.EndsWith(".addresses.txt", StringComparison.OrdinalIgnoreCase))
            .SelectMany(e => ProgramRoutes.Entries(e.Value)));

        return sources.Count == 0 ? [] : AddressListReader.Expand(sources, zapretRoot, out _);
    }

    /// <summary>Имена правил человека «напрямую»: их адреса узнаются при сборке списка.</summary>
    /// <remarks>
    /// SYN имени не несёт, и щит по именам его не выводит: «discord.com (IP fallback)» подделывал SYN
    /// к arena.ai (Cloudflare 104.18.x на «напрямую») — 08.12 с Zephyron соединение не устанавливалось,
    /// без него открывалось. <c>*.x</c> даёт сам <c>x</c>: поддомены у таких сайтов обычно на тех же адресах.
    /// </remarks>
    public static IReadOnlyList<string> Names(IEnumerable<UserRuleEntry> entries) =>
        entries.Where(e => e.Enabled && !e.Off && e.Mode == RoutingMode.Direct && e.Match == MatchKind.Domain)
            .Select(e => e.Value.Trim().TrimStart('*', '.').TrimEnd('.').ToLowerInvariant())
            .Where(name => name.Contains('.') && !name.Contains('*'))
            .Distinct()
            .Take(MaxNames)
            .ToList();

    /// <summary>Больше имён не разрешается: каждое — запрос DNS перед запуском.</summary>
    public const int MaxNames = 64;

    /// <summary>Адреса имён у системы и у <paramref name="also"/>; что не ответило за <paramref name="timeout"/>, пропускается.</summary>
    /// <remarks>
    /// Одной системы мало: до подъёма движков она спрашивает DNS оператора, а браузер потом — DNS программы,
    /// и Cloudflare им отвечает разными адресами (08.12, arena.ai: Билайн — 8.47.69.0, DoH — 104.18.14.206).
    /// </remarks>
    public static IReadOnlyList<string> Resolve(
        IReadOnlyList<string> names,
        TimeSpan timeout,
        Func<string, CancellationToken, Task<IReadOnlyList<System.Net.IPAddress>>>? also = null)
    {
        if (names.Count == 0)
            return [];

        using var cancel = new CancellationTokenSource(timeout);

        async Task<IReadOnlyList<System.Net.IPAddress>> Safe(Func<Task<IReadOnlyList<System.Net.IPAddress>>> lookup)
        {
            try
            {
                return await lookup().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or OperationCanceledException
                or ArgumentException or HttpRequestException or IOException or FormatException)
            {
                return [];
            }
        }

        var lookups = names.SelectMany(name => also is null
            ? new[] { Safe(async () => await System.Net.Dns.GetHostAddressesAsync(name, cancel.Token).ConfigureAwait(false)) }
            : [Safe(async () => await System.Net.Dns.GetHostAddressesAsync(name, cancel.Token).ConfigureAwait(false)),
               Safe(() => also(name, cancel.Token))]).ToArray();

        try
        {
            Task.WhenAll(lookups).Wait(timeout);
        }
        catch (AggregateException)
        {
            // Каждый запрос свои сбои глотает сам; сюда — только отмена ожидания.
        }

        return lookups.Where(t => t.IsCompletedSuccessfully)
            .SelectMany(t => t.Result)
            .Where(a => !Synthetic.IsFake(a) && !System.Net.IPAddress.IsLoopback(a) && !a.Equals(System.Net.IPAddress.Any))
            .Select(a => a.ToString())
            .Distinct()
            .ToList();
    }

    /// <summary>Пишет сети; без них — одну заглушку.</summary>
    public static void Write(IReadOnlyList<string> networks, string? path = null)
    {
        var target = path ?? DefaultPath;

        try
        {
            if (Path.GetDirectoryName(Path.GetFullPath(target)) is { Length: > 0 } directory)
                Directory.CreateDirectory(directory);

            File.WriteAllLines(target, networks.Prepend(Placeholder), new UTF8Encoding(false));
        }
        catch (IOException)
        {
            // Не записалось — останется прежний список: секции просто не узнают новых сетей.
        }
    }

    /// <summary>Список на запуск: сети человека и все адреса серверов туннеля.</summary>
    /// <remarks>
    /// Фильтр перехвата вмещает только <see cref="TunnelCapture.Limit"/> серверов, остальные
    /// шли в секции пресета. Отчёт 23.11: из 69 серверов 29 вне фильтра, «Мои сайты» добавляли
    /// данные к их SYN — почти все «не отвечали», на телефоне те же серверы работали. Сервер,
    /// который не ответил, не попадал и в первые сорок по замеру: круг замыкался.
    /// </remarks>
    /// <returns>Путь к списку; <c>null</c> — исключать нечего.</returns>
    public static string? WithServers(string? userList, IReadOnlyList<System.Net.IPAddress> servers, string path)
    {
        if (servers.Count == 0)
            return userList;

        var user = userList is not null && File.Exists(userList) ? File.ReadAllLines(userList) : [];

        Write([.. user.Where(line => line.Trim() is { Length: > 0 } and not Placeholder),
               .. servers.Select(server => server.ToString())], path);

        return File.Exists(path) ? Path.GetFullPath(path) : userList;
    }

    /// <summary>Ключ для секции winws2.</summary>
    public static string Exclude(string path) => "--ipset-exclude=" + path.Replace('\\', '/');
}
