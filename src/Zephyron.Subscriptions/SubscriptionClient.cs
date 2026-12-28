using System.Net;
using System.IO.Compression;
using System.Text;

namespace Zephyron.Subscriptions;

/// <summary>
/// Скачивает подписку по ссылке.
/// </summary>
/// <remarks>
/// <para>
/// Заголовок User-Agent имеет значение: многие панели отдают разный формат
/// в зависимости от клиента, а некоторые вовсе отказывают неизвестным.
/// </para>
/// <para>
/// Представляемся движком, который ведём. Замер 2026-09-11 на двух живых
/// подписках: под видом Happ одна панель отдаёт готовый конфиг Xray — без имён
/// серверов, с тегами proxy, proxy-2 и повторами, двадцать один вместо
/// двенадцати. Она же под видом sing-box отдаёт обычный список ссылок
/// с флагами и названиями стран. Вторая подписка на оба заголовка отвечает
/// одинаково, так что терять нечего.
/// </para>
/// <para>
/// Своё имя пробовать нельзя: на Zephyron/0.5.3 первая панель ответила
/// отказом. Незнакомых там не любят.
/// </para>
/// <para>
/// Отказ под именем sing-box — повод спросить ещё раз под именем Happ.
/// Замер 24.09 на подписке пользователя, которую поддержка провайдера
/// назвала «работает только в Happ»: sing-box с номером устройства — 404,
/// Happ без номера — 404, Happ с номером — 200 и подписка на 175 КБ.
/// Первым остаётся sing-box: панели, что отвечают обоим, под ним отдают
/// список лучше (замер 11.09 выше).
/// </para>
/// </remarks>
public sealed class SubscriptionClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsClient;

    /// <summary>
    /// Сколько ждать панель подписки.
    /// </summary>
    /// <remarks>
    /// Было тридцать секунд, и это много для действия, на которое смотрят.
    /// Подписки читаются по очереди, и при трёх ссылках зависшая панель
    /// держала надпись «Читаю подписки…» полторы минуты без единого признака
    /// жизни. Хуже того, запрос уходит через туннель, и когда выход мёртв —
    /// а мёртвым он бывает ровно тогда, когда человек лезет за серверами, —
    /// ждать полную минуту не за чем: ответа не будет.
    /// </remarks>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(12);

    /// <summary>Каким именем назваться панели, если первым она отказала.</summary>
    public const string FallbackUserAgent = "Happ/3.4.0";

    private readonly string[] _userAgents;
    private readonly string _memory;

    /// <param name="memoryPath">Файл памяти имён (<see cref="AgentMemory"/>); <c>null</c> — обычный.</param>
    public SubscriptionClient(HttpClient? http = null, string userAgent = "sing-box/1.14.0", string? memoryPath = null)
    {
        _memory = memoryPath ?? AgentMemory.DefaultPath;

        _ownsClient = http is null;
        _http = http ?? new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
        }) { Timeout = DefaultTimeout };

        // Имя — на каждый запрос, а не в заголовки клиента: при отказе
        // спрашиваем ещё раз под другим.
        _userAgents = string.Equals(userAgent, FallbackUserAgent, StringComparison.OrdinalIgnoreCase)
            ? [userAgent]
            : [userAgent, FallbackUserAgent];

        // Номер устройства — всем панелям, а не только тем, что его просят:
        // заранее не узнать, какая с привязкой к устройству, а лишний заголовок
        // обычной панели ничего не стоит (DeviceIdentity).
        foreach (var (name, value) in DeviceIdentity.Headers())
            _http.DefaultRequestHeaders.TryAddWithoutValidation(name, value);
    }

    /// <summary>
    /// Скачивает и разбирает подписку.
    /// </summary>
    /// <exception cref="HttpRequestException">Если сервер вернул ошибку.</exception>
    public async Task<SubscriptionInfo> FetchAsync(Uri subscriptionUrl, CancellationToken cancellationToken)
    {
        // Ссылки вида happ://add/https://... — обёртка клиента вокруг обычного URL.
        var target = Unwrap(subscriptionUrl);

        HttpResponseMessage? response = null;

        try
        {
            // Запомненное имя — первым: подписка «только для Happ» иначе
            // начинала каждое чтение с заведомого 404 под именем sing-box.
            var remembered = AgentMemory.Get(target, _memory);
            var agents = remembered is not null && _userAgents.Contains(remembered)
                ? _userAgents.Where(a => a == remembered).Concat(_userAgents.Where(a => a != remembered)).ToArray()
                : _userAgents;

            string? used = null;

            // Заглушка, полученная под одним именем, — на случай, если под
            // другими ничего лучше не выйдет: тогда отдаём её, как прежде.
            (SubscriptionInfo Info, string Body, string Agent)? stub = null;

            for (int i = 0; i < agents.Length; i++)
            {
                var agent = agents[i];
                used = agent;

                response?.Dispose();

                using var request = new HttpRequestMessage(HttpMethod.Get, target);

                if (!request.Headers.UserAgent.TryParseAdd(agent))
                    request.Headers.TryAddWithoutValidation("User-Agent", agent);

                try
                {
                    response = await SendAsync(request, agent, cancellationToken);
                }
                catch (Exception ex) when (stub is not null && !cancellationToken.IsCancellationRequested
                    && ex is HttpRequestException or TaskCanceledException)
                {
                    // Переспрос не прошёл — первый ответ уже есть, его и отдаём (16.11: подписка
                    // с разделителем 0.0.0.0 терялась целиком, когда второй запрос не доходил).
                    response = null;
                    break;
                }

                // Панель с https шлёт на http того же узла (svyaz-26.ru/sub/ → http://…/sub, 13.11),
                // а .NET с https на http не идёт и отдаёт сам ответ 307. Тот же путь — по https.
                if (SecureRedirect(response, target) is { } secure)
                {
                    response.Dispose();
                    using var again = new HttpRequestMessage(HttpMethod.Get, secure);

                    if (!again.Headers.UserAgent.TryParseAdd(agent))
                        again.Headers.TryAddWithoutValidation("User-Agent", agent);

                    response = await SendAsync(again, agent, cancellationToken);
                }

                // Отказ «такого нет» или «не для тебя» — пробуем другое имя;
                // сбой самой панели (5xx) другим именем не лечится.
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                    continue;

                if (!response.IsSuccessStatusCode && stub is not null)
                    break;

                response.EnsureSuccessStatusCode();

                var info = await ParseAsync(response, cancellationToken);

                // Панель ответила «200», но заглушкой — список на один адрес
                // без шифрования. Так отвечает часть панелей клиенту, которого
                // не любят: замер 28.09 (подписка Trust у владельца) — под
                // именем sing-box 48 «серверов» на convert-flow.net:443 без TLS,
                // под Happ и v2rayN — 123 настоящих с Reality на десяти адресах.
                // Прежде переспрашивали только при 404/403, и заглушка уходила
                // в пул целиком.
                if (LooksLikeStub(info) && i < agents.Length - 1)
                {
                    stub ??= (info, LastBody ?? string.Empty, agent);
                    continue;
                }

                // Ответ с заглушками 0.0.0.0 среди настоящих: так панель отдаёт ссылками профили,
                // которые описываются только JSON Xray (балансир, запасные серверы) — «смотрите
                // в Happ». 16.11: ссылками 6 настоящих из 8, под Happ JSON — все 8.
                // Переспрашиваем другим именем и берём ответ, где настоящих больше.
                if (Placeholders(info) > 0 && i < agents.Length - 1)
                {
                    if (stub is not { } kept || Real(info) > Real(kept.Info))
                        stub = (info, LastBody ?? string.Empty, agent);

                    continue;
                }

                if (stub is { } earlier && Real(earlier.Info) > Real(info))
                {
                    AgentMemory.Set(target, earlier.Agent == _userAgents[0] ? null : earlier.Agent, _memory);
                    LastBody = earlier.Body;
                    return earlier.Info;
                }

                // Сработало не имя по умолчанию — запомнить; сработало оно —
                // забыть: панель могла снова начать отвечать обоим.
                AgentMemory.Set(target, agent == _userAgents[0] ? null : agent, _memory);
                return info;
            }

            if (stub is { } fallback)
            {
                LastBody = fallback.Body;
                return fallback.Info;
            }

            // Сюда доходят только после отказов 401/403/404 на всех именах: успех возвращается в цикле.
            response!.EnsureSuccessStatusCode();
            throw new HttpRequestException("панель не отдала подписку");
        }
        finally
        {
            response?.Dispose();
        }
    }

    /// <summary>
    /// Переадресация с https на http того же узла — тот же адрес по https; иначе <c>null</c>.
    /// </summary>
    /// <remarks>Ссылка подписки равносильна паролю: по http её не отдаём.</remarks>
    internal static Uri? SecureRedirect(HttpResponseMessage response, Uri from)
    {
        if ((int)response.StatusCode is < 300 or >= 400 || response.Headers.Location is not { } location || from.Scheme != Uri.UriSchemeHttps)
            return null;

        var next = location.IsAbsoluteUri ? location : new Uri(from, location);

        if (next.Scheme != Uri.UriSchemeHttp || !next.Host.Equals(from.Host, StringComparison.OrdinalIgnoreCase))
            return null;

        return new UriBuilder(next) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri;
    }

    /// <summary>
    /// Похож ли ответ на заглушку для нелюбимого клиента.
    /// </summary>
    /// <remarks>
    /// Несколько серверов, все на одном адресе и порту, и ни у одного нет
    /// шифрования (ни TLS, ни Reality). Настоящая подписка так не выглядит:
    /// разные страны — разные адреса, а голый VLESS на 443 ТСПУ узнаёт
    /// с первого пакета. Один сервер заглушкой не считается — бывают
    /// подписки из одного.
    /// </remarks>
    internal static bool LooksLikeStub(SubscriptionInfo info) =>
        info.Servers.Count > 1
        && info.Servers.Select(s => $"{s.Host}:{s.Port}").Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1
        && info.Servers.All(s => string.IsNullOrEmpty(s.Security) || string.Equals(s.Security, "none", StringComparison.OrdinalIgnoreCase));

    /// <summary>Сколько в ответе заглушек: адрес 0.0.0.0 (или ::) либо порт 0–1.</summary>
    internal static int Placeholders(SubscriptionInfo info) => info.Servers.Count(IsPlaceholder);

    private static int Real(SubscriptionInfo info) => info.Servers.Count - Placeholders(info);

    internal static bool IsPlaceholder(ProxyServer server) =>
        server.Port <= 1
        || (System.Net.IPAddress.TryParse(server.Host, out var ip)
            && (ip.Equals(System.Net.IPAddress.Any) || ip.Equals(System.Net.IPAddress.IPv6Any)));

    /// <summary>Тело последнего удачного ответа — для запаса пула (<see cref="SubscriptionPool"/>).</summary>
    /// <remarks>Пароль, как и ссылка: не печатается и не пишется в журнал.</remarks>
    public string? LastBody { get; private set; }

    private const int MaxBodyBytes = 16 * 1024 * 1024;
    private const int MaxServers = 5000;

    private async Task<SubscriptionInfo> ParseAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        // Предел размера: чужой ответ не должен съесть память.
        if (response.Content.Headers.ContentLength > MaxBodyBytes)
            throw new InvalidDataException("ответ подписки слишком большой");

        string body;
        await using (var raw = await response.Content.ReadAsStreamAsync(cancellationToken))
        await using (var stream = DecodeContent(raw, response.Content.Headers.ContentEncoding))
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
            {
                if (buffer.Length + read > MaxBodyBytes)
                    throw new InvalidDataException("ответ подписки слишком большой");
                buffer.Write(chunk, 0, read);
            }

            var charset = response.Content.Headers.ContentType?.CharSet;
            Encoding enc;
            try { enc = charset is null ? Encoding.UTF8 : Encoding.GetEncoding(charset); }
            catch (ArgumentException) { enc = Encoding.UTF8; }
            body = enc.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }

        LastBody = body;
        var (servers, errors) = SubscriptionParser.ParseBody(body);

        // Страница «Открываю Happ» вместо подписки: внутри только запертая ссылка happ://crypt.
        // 06.12 (gate.vpnomni.com/dl/happ-link/…) такая ссылка читалась как пустая подписка без объяснения.
        if (servers.Count == 0 && body.Contains("happ://crypt", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("по ссылке не подписка, а страница для Happ: " + KeyImport.HappCrypt);

        if (servers.Count > MaxServers)
            servers = servers.Take(MaxServers).ToList();

        return SubscriptionParser.BuildInfo(
            servers,
            errors,
            Header(response, "subscription-userinfo"),
            Header(response, "profile-title"),
            Header(response, "profile-update-interval"),
            name => Header(response, name));
    }

    /// <summary>
    /// Декодирует сжатие даже для переданного извне HttpClient. Свой клиент
    /// делает это сам, а проверка заголовка здесь защищает панели, которые
    /// используют gzip/br вместе с нестандартным обработчиком.
    /// </summary>
    private static Stream DecodeContent(Stream source, IEnumerable<string> encodings)
    {
        Stream current = source;

        foreach (var encoding in encodings.Reverse())
        {
            current = encoding.Trim().ToLowerInvariant() switch
            {
                "gzip" => new GZipStream(current, CompressionMode.Decompress),
                "deflate" => new DeflateStream(current, CompressionMode.Decompress),
                "br" => new BrotliStream(current, CompressionMode.Decompress),
                "identity" or "" => current,
                _ => current,
            };
        }

        return current;
    }

    /// <summary>
    /// Разворачивает ссылку-обёртку клиента в обычный HTTP-адрес.
    /// </summary>
    public static Uri Unwrap(Uri url)
    {
        var text = url.OriginalString;

        // Обёртки клиентов: ссылка подписки лежит внутри (hiddify, v2rayNG, sing-box, Streisand и др.).
        foreach (var prefix in new[]
        {
            "happ://add/", "clash://install-config?url=", "clash://install-config/?url=",
            "mihomo://install-config?url=", "mihomo://install-config/?url=", "sn://subscription?url=",
            "hiddify://import/", "sing-box://import-remote-profile?url=", "v2rayng://install-config?url=",
            "v2box://install-sub?url=", "streisand://import/", "karing://install-config?url=",
            "flclash://install-config?url=", "stash://install-config?url=", "clashmeta://install-config?url=",
            "koala-clash://install-config?url=", "clash-verge://install-config?url=",
        })
        {
            if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;

            var inner = text[prefix.Length..];
            // '&' отделяет следующий параметр только у url=...; в happ://add/<адрес> он часть самого адреса.
            int amp = prefix.EndsWith("url=", StringComparison.Ordinal) ? inner.IndexOf('&') : -1;
            if (amp >= 0)
                inner = inner[..amp];

            // Битая вложенная ссылка — не исключение: оставляем исходную, её схема не http.
            return Uri.TryCreate(Uri.UnescapeDataString(inner), UriKind.Absolute, out var wrapped) ? wrapped : url;
        }

        return url;
    }

    private static string? Header(HttpResponseMessage response, string name)
    {
        if (response.Headers.TryGetValues(name, out var values))
            return values.FirstOrDefault();

        if (response.Content.Headers.TryGetValues(name, out var contentValues))
            return contentValues.FirstOrDefault();

        return null;
    }

    private HttpClient? _direct;

    /// <summary>
    /// Запрос к панели; не ответила — ещё раз мимо туннеля, через физический адаптер.
    /// </summary>
    /// <remarks>
    /// Запрос идёт через туннель, и туннель на устаревшем, уже мёртвом сервере
    /// не давал подписке обновиться — то есть получить живые серверы.
    /// Только у своего клиента: чужой (тесты) переспрашивать незачем.
    /// </remarks>
    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, string agent, CancellationToken cancellationToken)
    {
        try
        {
            return await _http.SendAsync(request, cancellationToken);
        }
        catch (Exception ex) when (_ownsClient && !cancellationToken.IsCancellationRequested
            && ex is HttpRequestException or TaskCanceledException
            && TunnelUp() && !KillSwitchOn()
            && Core.PhysicalNetwork.Interface() is { } nic)
        {
            _direct ??= Direct(nic);

            using var again = new HttpRequestMessage(HttpMethod.Get, request.RequestUri);
            if (!again.Headers.UserAgent.TryParseAdd(agent))
                again.Headers.TryAddWithoutValidation("User-Agent", agent);

            return await _direct.SendAsync(again, cancellationToken);
        }
    }

    /// <summary>Наш адаптер туннеля поднят: без него первый запрос уже шёл напрямую, и второй ничего не даст.</summary>
    private static bool TunnelUp()
    {
        try
        {
            return System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Any(n => n.Name.StartsWith("zephyron", StringComparison.OrdinalIgnoreCase)
                    && n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>С kill switch мимо туннеля не ходят и за подпиской: человек просил не светить адрес.</summary>
    private static bool KillSwitchOn()
    {
        try
        {
            return Core.AppSettings.Load(Core.AppSettings.DefaultPath).KillSwitch;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static HttpClient Direct(int nic)
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectCallback = async (context, cancellationToken) =>
            {
                // Подставной адрес движка (198.18.0.0/15) мимо туннеля никуда не ведёт.
                var address = (await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken))
                    .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                        && !(a.GetAddressBytes() is [198, 18 or 19, ..]))
                    ?? throw new HttpRequestException("мимо туннеля у имени панели нет адреса");

                var socket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork,
                    System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);

                try
                {
                    // IP_UNICAST_IF = 31; индекс — в сетевом порядке байт.
                    socket.SetSocketOption(System.Net.Sockets.SocketOptionLevel.IP, (System.Net.Sockets.SocketOptionName)31,
                        IPAddress.HostToNetworkOrder(nic));
                    await socket.ConnectAsync(address, context.DnsEndPoint.Port, cancellationToken);
                    return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        })
        { Timeout = DefaultTimeout };

        foreach (var (name, value) in DeviceIdentity.Headers())
            client.DefaultRequestHeaders.TryAddWithoutValidation(name, value);

        return client;
    }

    public void Dispose()
    {
        if (_ownsClient)
            _http.Dispose();

        _direct?.Dispose();
    }
}
