using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace Zephyron.Proxy;

/// <summary>
/// Адреса серверов туннеля из его конфига — чтобы вывести их из перехвата десинка.
/// </summary>
/// <remarks>
/// <para>
/// Замер владельца 30.09, A/B/A через вход проверки туннеля (Эстония, VLESS
/// на 443): с поднятым десинком скачивание 14,6 / 15,2 / 15,4 Мбит/с, отдача
/// 1,3 / 1,4 / 1,3, задержка 0,27 / 0,25 / 0,27 с; без десинка — 149,3
/// и 24,1 Мбит/с, 0,12 с. winws2 при этом занимал 88–98 % одного ядра,
/// а он однопоточный. Пресет перехватывает весь исходящий TCP на 443–65535,
/// и соединение самого туннеля с сервером шло через winws2 пакет за пакетом.
/// Десинку в нём делать нечего: ни адреса серверов, ни их имена не лежат
/// ни в одном его списке (проверено в тот же день).
/// </para>
/// <para>
/// Имя сервера вместо адреса разрешается здесь же, всё разом и с общим
/// коротким сроком: адрес нужен до запуска winws2, а зависший резолвер
/// не должен держать запуск десинка. Не разрешилось — сервер остаётся
/// в перехвате, как было до 30.09.
/// </para>
/// <para>
/// Не проверено: сервер за CDN. Его имя разрешается в общий адрес CDN, и вместе
/// с туннелем из перехвата уйдут чужие сайты на том же адресе. У владельца все
/// серверы заданы адресами, и проверить это было не на чем.
/// </para>
/// </remarks>
public static class TunnelEndpoints
{
    private static readonly TimeSpan ResolveTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Срок, когда все имена уже знакомы по прошлому запуску (<see cref="CacheName"/>).
    /// </summary>
    /// <remarks>
    /// Замер 22.11: живые имена серверов разрешаются за 0–7 мс, а мёртвые имена из подписок
    /// («wiseKeys», «dont-touch-me-ru.com») — за 2,8 с или никогда, и каждый запуск ждал
    /// полные 2 с ради них. Знакомым именам хватает доли секунды; не успевшие берут адрес
    /// прошлого раза, а имя, не разрешившееся тогда, не ждётся вовсе.
    /// </remarks>
    private static readonly TimeSpan KnownTimeout = TimeSpan.FromMilliseconds(300);

    /// <summary>Файл прошлых ответов рядом с конфигом движка: имя → адреса (пусто — не разрешилось).</summary>
    public const string CacheName = "tunnel-endpoints.json";

    private static readonly object CacheLock = new();

    /// <summary>Адреса серверов из конфига sing-box; не прочитался — пусто.</summary>
    /// <param name="first">
    /// Тег выхода, чей адрес идёт первым, — закреплённый сервер. В фильтр
    /// перехвата помещаются не все адреса, и закреплённый не должен остаться за чертой.
    /// </param>
    public static IReadOnlyList<IPAddress> Read(string configPath, string? first = null) =>
        Read(configPath, first is null ? [] : [first]);

    /// <summary>Адреса серверов из конфига sing-box; не прочитался — пусто.</summary>
    /// <param name="configPath">Конфиг sing-box.</param>
    /// <param name="first">Теги выходов, чьи адреса идут первыми, по порядку (<see cref="Hosts(JsonNode?, IReadOnlyList{string})"/>).</param>
    public static IReadOnlyList<IPAddress> Read(string configPath, IReadOnlyList<string> first)
    {
        JsonNode? config;

        try
        {
            config = JsonNode.Parse(File.ReadAllText(configPath));
        }
        catch (Exception)
        {
            return [];
        }

        var cachePath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configPath)) ?? ".", CacheName);
        var cache = LoadCache(cachePath);

        // Порядок серверов сохраняется: готовый адрес — уже решённая задача.
        var hosts = Hosts(config, first).ToList();
        var lookups = hosts
            .Select(host => IPAddress.TryParse(host, out var address)
                ? Task.FromResult(new[] { address })
                : ResolveServerAsync(host))
            .ToList();

        bool allKnown = hosts.All(h => IPAddress.TryParse(h, out _) || cache.ContainsKey(h));

        try
        {
            Task.WaitAll([.. lookups], allKnown ? KnownTimeout : ResolveTimeout);
        }
        catch (Exception)
        {
            // Не разрешилось — этот сервер десинк по-прежнему видит, и только.
        }

        var late = new List<(string Host, Task<IPAddress[]> Lookup)>();
        var found = new List<IPAddress>();
        var now = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < lookups.Count; i++)
        {
            var lookup = lookups[i];
            var host = hosts[i];

            if (!lookup.IsCompleted) late.Add((host, lookup));
            if (lookup.IsCompletedSuccessfully)
            {
                found.AddRange(lookup.Result);
                now[host] = lookup.Result.Select(a => a.ToString()).ToArray();
            }
            else if (!lookup.IsFaulted && cache.TryGetValue(host, out var known))
            {
                // Не успело — адрес прошлого раза; ответ «нет такого имени» прошлым адресом не подменяется.
                var saved = known.Select(IPAddress.Parse).Where(a => !TunnelHealth.IsFakeIp(a)).ToArray();
                found.AddRange(saved);
                now[host] = saved.Select(a => a.ToString()).ToArray();
            }
            else
            {
                // Нет такого имени или не ответило за полный срок — в следующий раз не ждём его вовсе.
                now[host] = [];
            }
        }

        SaveCache(cachePath, now);

        // Завершённые ответы уже записаны. Вторая фоновая запись для каждого
        // из них затирала соседей и продолжалась даже после возврата Read.
        foreach (var (host, lookup) in late)
            _ = lookup.ContinueWith(t =>
            {
                _ = t.Exception;
                if (t.IsCompletedSuccessfully) Remember(cachePath, host, t.Result);
            }, TaskContinuationOptions.ExecuteSynchronously);

        var result = found;

        return result
            .Select(a => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a)
            .Where(a => a.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
            .Where(a => !IPAddress.IsLoopback(a) && !a.Equals(IPAddress.Any) && !a.Equals(IPAddress.IPv6Any))
            .Distinct()
            .ToList();
    }

    private static async Task<IPAddress[]> ResolveServerAsync(string host)
    {
        var addresses = await Dns.GetHostAddressesAsync(host).ConfigureAwait(false);
        // Литералы из конфигурации не меняем. Подставные ответы DNS не кэшируем.
        return addresses.Where(a => !TunnelHealth.IsFakeIp(a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a)).ToArray();
    }

    private static Dictionary<string, string[]> LoadCache(string path)
    {
        try
        {
            lock (CacheLock)
            {
                var raw = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllText(path));

                return raw is null
                    ? new(StringComparer.OrdinalIgnoreCase)
                    : new(raw.Where(p => p.Value.All(a => IPAddress.TryParse(a, out _))), StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception)
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void SaveCache(string path, IReadOnlyDictionary<string, string[]> entries)
    {
        try
        {
            lock (CacheLock)
                Zephyron.Core.AtomicFile.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(entries));
        }
        catch (Exception)
        {
            // Не записалось — следующий запуск подождёт полный срок, и только.
        }
    }

    private static void Remember(string path, string host, IPAddress[] addresses)
    {
        lock (CacheLock)
        {
            var cache = LoadCache(path);
            if (!cache.ContainsKey(host)) return;
            cache[host] = addresses.Select(a => a.ToString()).ToArray();
            SaveCache(path, cache);
        }
    }

    /// <summary>
    /// Диапазон подменных адресов IPv4 из конфига движка; нет его — <c>null</c>.
    /// </summary>
    /// <remarks>
    /// Подменные адреса раздаются только при выборочном перехвате. При полном
    /// их нет, и в туннель идёт всё по настоящим адресам — такое из перехвата
    /// десинка по адресу не вывести.
    /// </remarks>
    public static string? FakeRange(string configPath)
    {
        try
        {
            var servers = JsonNode.Parse(File.ReadAllText(configPath))?["dns"]?["servers"] as JsonArray;

            return (servers ?? [])
                .OfType<JsonObject>()
                .Where(s => (string?)s["type"] == "fakeip")
                .Select(s => (string?)s["inet4_range"])
                .FirstOrDefault(r => !string.IsNullOrWhiteSpace(r));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Оба диапазона подставных адресов — IPv4 и IPv6; нет их — пусто.
    /// </summary>
    /// <remarks>
    /// Для наблюдения: IPv6-подставной (<c>fc00::/18</c>) правила считают
    /// домашней сетью, и без него api.anthropic.com через туннель писался
    /// «напрямую» (замер 10.10).
    /// </remarks>
    public static IReadOnlyList<string> FakeRanges(string configPath)
    {
        try
        {
            var servers = JsonNode.Parse(File.ReadAllText(configPath))?["dns"]?["servers"] as JsonArray;

            return [.. (servers ?? [])
                .OfType<JsonObject>()
                .Where(s => (string?)s["type"] == "fakeip")
                .SelectMany(s => new[] { (string?)s["inet4_range"], (string?)s["inet6_range"] })
                .OfType<string>()
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .Distinct()];
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>
    /// Сети, которые TUN забирает в туннель при выборочном перехвате:
    /// <c>route_address</c> и <c>route_exclude_address</c>. <c>null</c> — перехват
    /// полный, конфиг не читается или TUN нет: «вне туннеля» тогда сказать нечего.
    /// </summary>
    public static (IReadOnlyList<string> Include, IReadOnlyList<string> Exclude)? TunRoutes(string configPath)
    {
        try
        {
            var tun = (JsonNode.Parse(File.ReadAllText(configPath))?["inbounds"] as JsonArray)?
                .OfType<JsonObject>()
                .FirstOrDefault(i => (string?)i["type"] == "tun");

            List<string> Read(string key) => [.. (tun?[key] as JsonArray ?? [])
                .Select(n => (string?)n)
                .OfType<string>()];

            var include = Read("route_address");

            return include.Count == 0 ? null : (include, Read("route_exclude_address"));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Адреса нашего TUN (<c>address</c> у входа <c>tun</c>) — без длины префикса.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Пакет с таким адресом источника идёт в туннель, с таким назначением —
    /// из него. WinDivert снимает их на адаптере TUN, и при полном перехвате
    /// (правило для программы) winws2 видел каждое соединение дважды: по дороге
    /// в TUN с настоящим адресом назначения и на выходе из sing-box.
    /// </para>
    /// <para>
    /// Замер 01.10 у владельца (полный перехват — правила Telegram.exe
    /// и ChatGPT.exe): голос Discord — шесть UDP-соединений к 104.29.158.5:19316,
    /// по 36 КБ отправлено, ноль получено, Discord пишет «Не установлен маршрут».
    /// Движок опознал в этих соединениях www.google.com: первым пакетом каждого
    /// к нему пришла подделка секции «Голосовые звонки/чаты»
    /// (<c>fake:blob=quic_google</c>, десять повторов). В TUN поддельный пакет
    /// не теряется по TTL, как рассчитано, а уходит серверу обычным.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<IPAddress> TunAddresses(string configPath)
    {
        try
        {
            var inbounds = JsonNode.Parse(File.ReadAllText(configPath))?["inbounds"] as JsonArray;

            return (inbounds ?? [])
                .OfType<JsonObject>()
                .Where(i => (string?)i["type"] == "tun")
                .SelectMany(i => i["address"] as JsonArray ?? [])
                .Select(a => ((string?)a)?.Split('/')[0])
                .Select(a => IPAddress.TryParse(a, out var address) ? address : null)
                .OfType<IPAddress>()
                .ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>
    /// Куда подключается туннель: <c>server</c> у выходов и адреса пиров WireGuard.
    /// </summary>
    /// <remarks>
    /// <para>
    /// WARP (MASQUE) сюда не попадает — узла в конфиге у него нет, — и это
    /// оставлено намеренно, по замеру. 01.10 его узлы (162.159.198.1–2 и пара
    /// IPv6) выводились из перехвата так же, как серверы подписки, ради нагрузки:
    /// весь WARP — одно соединение к 162.159.198.2:443, и winws2 под замером
    /// скорости сидел на 86–87 % ядра (184 и 187 Мбит/с вниз, 171 и 175 вверх).
    /// </para>
    /// <para>
    /// Без десинка WARP умер: соединение с узлом замерзало, движок писал
    /// «connected party did not properly respond» каждые 20–50 с, замер через
    /// движок не отвечал, проверка прохода трафика увела сеть в обход. Его
    /// рукопожатие через оператора проводит секция пресета «Cloudflare TCP»
    /// (имя узла в cloudflare.txt) — та же заморозка Cloudflare, что у списков
    /// отзыва Let's Encrypt (AGENTS.md). Нагрузка на winws2 — цена работающего WARP.
    /// </para>
    /// </remarks>
    internal static IReadOnlyList<string> Hosts(JsonNode? config, string? first = null) =>
        Hosts(config, first is null ? [] : [first]);

    /// <param name="config">Конфиг sing-box.</param>
    /// <param name="first">
    /// Теги выходов, чьи адреса идут первыми и в этом порядке: закреплённый
    /// сервер, за ним серверы пулов (идеи №6, 19.10) — маршрут, ведущий
    /// в пул, должен выйти из перехвата так же, как пул по умолчанию.
    /// </param>
    internal static IReadOnlyList<string> Hosts(JsonNode? config, IReadOnlyList<string> first)
    {
        var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < first.Count; i++)
            ranks.TryAdd(first[i], i);

        var front = new List<(int Rank, string Host)>();
        var hosts = new List<string>();

        foreach (var outbound in (config?["outbounds"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if ((string?)outbound["server"] is not { Length: > 0 } server)
                continue;

            int rank = (string?)outbound["tag"] is { } tag && ranks.TryGetValue(tag, out var r) ? r : -1;

            if (rank >= 0)
                front.Add((rank, server));
            else
                hosts.Add(server);
        }

        hosts.InsertRange(0, front.OrderBy(f => f.Rank).Select(f => f.Host));

        foreach (var endpoint in (config?["endpoints"] as JsonArray ?? []).OfType<JsonObject>())
        {
            foreach (var peer in (endpoint["peers"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if ((string?)peer["address"] is { Length: > 0 } address)
                    hosts.Add(address);
            }
        }

        return hosts.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
