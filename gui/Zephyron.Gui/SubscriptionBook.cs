using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Zephyron.Core;

namespace Zephyron.Gui;

/// <summary>Одна подписка: имя, ссылка и то, раскрыта ли её папка.</summary>
public sealed class SubscriptionEntry
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Ссылка. Пароль: не печатается, не пишется в журнал, не показывается.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Состояние показа, а не настройка; хранится, чтобы папки не захлопывались при каждом заходе.</summary>
    public bool Open { get; set; } = true;

    /// <summary>В работе — её серверы идут в пул движка (0.9.0).</summary>
    /// <remarks>
    /// Может быть пусто только в файле до 0.9.0: такие записи при чтении
    /// переводятся так, чтобы поведение не изменилось, — в работе та,
    /// что была действующей, остальные выключены (<see cref="SubscriptionBook.Load"/>).
    /// </remarks>
    public bool? InPool { get; set; }

    /// <summary>Имя дал человек — из подписки его не меняем (владелец 09.12).</summary>
    public bool OwnName { get; set; }

    /// <summary>Имя взято из подписки: сменит она заголовок — сменится и имя.</summary>
    public bool NamedFromTitle { get; set; }

    [JsonIgnore]
    public bool Working => InPool == true;
}

/// <summary>
/// Несколько подписок сразу.
/// </summary>
/// <remarks>
/// <para>
/// Отдельный файл, а не поле в <see cref="AppSettings"/>. Консоль знает одну
/// ссылку — <see cref="AppSettings.SubscriptionUrl"/>, — и по ней собирает
/// конфиг sing-box. Переучивать её ради окна значило бы править то, что
/// работает, поэтому здесь заведён свой список, а <c>SubscriptionUrl</c>
/// остаётся указателем — на первую подписку в работе. Обе стороны читают
/// одно и то же и не расходятся.
/// </para>
/// <para>
/// С 0.9.0 окно собирает движок из пула — всех подписок в работе
/// (<see cref="Zephyron.Subscriptions.SubscriptionPool"/>), и сервер можно
/// выбрать из любой из них. Выбор сервера из подписки вне работы ставит
/// её в работу — иначе конфиг собрался бы без этого сервера.
/// </para>
/// <para>
/// Файл лежит рядом с настройками и содержит пароли в открытом виде — ровно
/// как <c>zephyron.json</c> до него. Шифровать его нечем: ключ пришлось бы
/// хранить тут же, а хранилище учётных данных Windows привязано к пользователю
/// и не переживает переноса папки, ради которого программа и сделана
/// переносной.
/// </para>
/// </remarks>
public sealed class SubscriptionBook
{
    public List<SubscriptionEntry> Entries { get; set; } = [];

    /// <summary>Отдельные ключи (0.9.0) — пароли, как и ссылки: не печатаются и не пишутся в журнал.</summary>
    public List<string> Keys { get; set; } = [];

    /// <summary>Ключи в работе — идут в пул движка.</summary>
    public bool KeysInPool { get; set; } = true;

    /// <summary>Ключи, которые идут в пул: пусто, если выключены.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> PoolKeys => KeysInPool ? Keys : [];

    /// <summary>
    /// Пишет ключи и ставит признак «ключи есть» в настройки.
    /// </summary>
    /// <remarks>
    /// Признак нужен сборке и «Главной»: с одними ключами, без подписки
    /// и WARP, программа иначе решала бы, что выхода нет.
    /// </remarks>
    public static void SaveKeys(IReadOnlyList<string> keys, bool inPool)
    {
        var book = Load();
        book.Keys = [.. keys];
        book.KeysInPool = inPool;
        book.Save();

        var settings = AppSettings.Load(AppSettings.DefaultPath);
        bool enabled = inPool && keys.Count > 0;

        if (settings.KeysEnabled != enabled)
            (settings with { KeysEnabled = enabled }).Save(AppSettings.DefaultPath);
    }

    public static string DefaultPath => Path.Combine("config", "subscriptions.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Читает список и подтягивает в него действующую подписку.
    /// </summary>
    /// <remarks>
    /// Подтягивает намеренно: у тех, кто настроился до появления этого файла,
    /// ссылка живёт только в <c>zephyron.json</c>, и без переноса раздел VPN
    /// показал бы пустоту человеку с работающим туннелем.
    /// </remarks>
    public static SubscriptionBook Load(string? path = null)
    {
        var target = path ?? DefaultPath;
        SubscriptionBook book;

        try
        {
            book = File.Exists(target)
                ? JsonSerializer.Deserialize<SubscriptionBook>(ReadShared(target), Options) ?? new()
                : new SubscriptionBook();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Файл есть, но занят (антивирус, второй экземпляр): пустой список здесь затёр бы при
            // первой же записи все подписки (аудит 09.12). Показываем пустое, записывать не даём.
            book = new SubscriptionBook { LoadFailed = true };
        }
        catch (Exception ex)
        {
            // Испорченный файл не повод не открыть раздел: действующая
            // подписка всё равно приедет из настроек строкой ниже.
            book = new SubscriptionBook();

            // Испорченный (не занятый антивирусом) — в .bad: иначе первая же запись
            // затёрла бы остальные подписки и ключи. Метка времени бережёт прежний .bad.
            try
            {
                if (ex is JsonException && File.Exists(target))
                    File.Move(target, target + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), overwrite: true);
            }
            catch (Exception)
            {
            }
        }

        book.Entries.RemoveAll(e => string.IsNullOrWhiteSpace(e.Url));

        // WARP успел побыть отдельной строкой списка и оказался в этой роли
        // вреден: конфиг собирается по одной ссылке, и выбор его выхода делал
        // действующим его, отключая рабочую подписку целиком. Теперь это
        // выключатель, а старая строка переносится в него и убирается.
        if (book.Entries.RemoveAll(e => e.Url.StartsWith("warp://", StringComparison.OrdinalIgnoreCase)) > 0)
        {
            try
            {
                var moved = AppSettings.Load(AppSettings.DefaultPath);

                (moved with
                {
                    // С 01.10 включённый WARP ставит подписки на паузу: включаем
                    // его, только если через него человек и ходил — он был
                    // действующим — либо других подписок не осталось.
                    WarpEnabled = moved.WarpEnabled
                        || moved.SubscriptionUrl?.StartsWith("warp://", StringComparison.OrdinalIgnoreCase) == true
                        || book.Entries.Count == 0,

                    // Если действующей была она, указатель повис бы на ссылку,
                    // которой больше нет, и раздел показал бы «ни одна
                    // не действует» при живых подписках.
                    SubscriptionUrl = moved.SubscriptionUrl?.StartsWith("warp://", StringComparison.OrdinalIgnoreCase) == true
                        ? book.Entries.FirstOrDefault()?.Url
                        : moved.SubscriptionUrl,
                }).Save(AppSettings.DefaultPath);

                book.Save(target);
            }
            catch (Exception)
            {
                // Перенос — удобство. Не вышло, значит выключатель просто
                // окажется выключенным, и его включат руками.
            }
        }

        var active = AppSettings.Load(AppSettings.DefaultPath).SubscriptionUrl;

        if (!string.IsNullOrWhiteSpace(active) && !book.Entries.Any(e => Same(e.Url, active)))
        {
            book.Entries.Insert(0, new SubscriptionEntry
            {
                Name = book.Entries.Count == 0 ? "Основная" : "Из прежней версии",
                Url = active,
            });
        }

        // Переход к пулу (0.9.0): у записей до него признака нет. В работу
        // встаёт та, что была действующей, остальные выключены — ровно
        // прежнее поведение, пока человек сам не включит вторую.
        // Указатель в настройках тоже всегда в работе: его ставит и консоль,
        // и выставленный ею адрес должен работать, а не лежать выключенным.
        foreach (var entry in book.Entries)
        {
            if (entry.InPool is null || (Same(entry.Url, active) && entry.InPool == false))
                entry.InPool = Same(entry.Url, active);
        }

        return book;
    }

    /// <summary>Файл был, но не прочитался: записи нет, чтобы не затереть его пустым списком.</summary>
    [JsonIgnore]
    public bool LoadFailed { get; private init; }

    /// <summary>Текст файла; занят — ещё две попытки с паузой.</summary>
    private static string ReadShared(string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return reader.ReadToEnd();
            }
            catch (IOException) when (attempt < 3)
            {
                Thread.Sleep(150);
            }
        }
    }

    public void Save(string? path = null)
    {
        if (LoadFailed)
            throw new IOException("файл подписок занят другой программой — изменения не записаны, повторите через минуту");

        var target = path ?? DefaultPath;
        var directory = Path.GetDirectoryName(target);

        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        AtomicFile.WriteAllText(target, JsonSerializer.Serialize(this, Options), new UTF8Encoding(false));
    }

    /// <summary>
    /// Поставщик перенёс подписку (<c>new-url</c>): ссылка в книге, в настройках и запас — новые.
    /// </summary>
    /// <remarks>
    /// Как в Happ (владелец 15.10: «делай»): поставщик меняет адрес панели,
    /// а люди узнают об этом, когда старый перестаёт отвечать. Правится
    /// переданная книга, а не перечитанная с диска: вкладка VPN держит свою
    /// в памяти и при следующей записи вернула бы старую ссылку. Ссылки —
    /// пароли: в журнале только имя подписки.
    /// </remarks>
    /// <returns>Перенесено ли хоть что-то.</returns>
    public static bool Follow(SubscriptionBook book, string oldUrl, string? newUrl)
    {
        if (string.IsNullOrWhiteSpace(newUrl) || Same(oldUrl, newUrl))
            return false;

        var moved = book.Entries.Where(e => Same(e.Url, oldUrl)).ToList();

        if (moved.Count == 0)
            return false;

        foreach (var entry in moved)
            entry.Url = newUrl;

        book.Save();

        var settings = AppSettings.Load(AppSettings.DefaultPath);

        if (Same(settings.SubscriptionUrl, oldUrl))
            (settings with { SubscriptionUrl = newUrl }).Save(AppSettings.DefaultPath);

        Zephyron.Subscriptions.SubscriptionPool.MoveReserve(oldUrl, newUrl);
        Journal.Write("подписка", $"«{moved[0].Name}»: поставщик перенёс подписку на новый адрес — ссылка заменена");

        return true;
    }

    /// <summary>Действующая — та, чью ссылку читает консоль: первая в работе.</summary>
    public SubscriptionEntry? Active(AppSettings settings) =>
        Entries.FirstOrDefault(e => Same(e.Url, settings.SubscriptionUrl));

    /// <summary>Подписки в работе, в порядке списка: их серверы и есть пул.</summary>
    [JsonIgnore]
    public IReadOnlyList<SubscriptionEntry> Pool => Entries.Where(e => e.Working).ToList();

    /// <summary>
    /// Включает подписку в пул или выводит из него — и записывает.
    /// </summary>
    /// <remarks>
    /// Указатель <see cref="AppSettings.SubscriptionUrl"/> после этого — первая
    /// в работе: по нему консоль собирает свой конфиг, по нему окно судит,
    /// есть ли вообще выход. Никого в работе — указателя нет.
    /// </remarks>
    /// <summary>
    /// Ставит в работу все подписки и отдельные ключи — выключателя «Использовать» больше нет.
    /// </summary>
    /// <remarks>
    /// Он остался от автовыбора и сбивал людей (07.12: «зачем кнопка, всё равно всё замеряется»);
    /// владелец 08.12 велел убрать. Сервер выбирает человек, и переключаться без перезапуска
    /// можно только между серверами в работе — поэтому в работе все. Выключенные прежде
    /// включаются здесь один раз, при запуске.
    /// </remarks>
    /// <returns>Изменилось ли что-то.</returns>
    public static bool UseAll(string? path = null)
    {
        var book = Load(path);
        bool changed = false;

        foreach (var entry in book.Entries.Where(e => e.InPool != true))
        {
            entry.InPool = true;
            changed = true;
        }

        bool keys = !book.KeysInPool && book.Keys.Count > 0;

        if (keys)
        {
            book.KeysInPool = true;
            changed = true;
        }

        if (!changed)
            return false;

        book.Save(path);

        if (path is null)
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);
            var first = book.Pool.FirstOrDefault()?.Url;
            var next = settings with
            {
                SubscriptionUrl = first,
                KeysEnabled = settings.KeysEnabled || keys,
            };

            if (next != settings)
                next.Save(AppSettings.DefaultPath);
        }

        return true;
    }

    public static void SetWorking(string url, bool working)
    {
        var book = Load();

        foreach (var entry in book.Entries.Where(e => Same(e.Url, url)))
            entry.InPool = working;

        book.Save();

        var settings = AppSettings.Load(AppSettings.DefaultPath);
        var first = book.Pool.FirstOrDefault()?.Url;

        if (!Same(first, settings.SubscriptionUrl))
            (settings with { SubscriptionUrl = first }).Save(AppSettings.DefaultPath);
    }

    /// <summary>
    /// Ставит подписку в работу.
    /// </summary>
    /// <remarks>
    /// До 0.9.0 — «сделать действующей»: она заменяла прежнюю, и выбор
    /// сервера сбрасывался, потому что его тег мог остаться в прошлой.
    /// В пуле прежние серверы никуда не деваются, и выбор сохраняется.
    /// </remarks>
    public static void MakeActive(SubscriptionEntry entry) => SetWorking(entry.Url, true);

    /// <summary>Счёт для показа. Ссылки не разглашает — в том и смысл.</summary>
    public string Describe(AppSettings settings)
    {
        // Ключи — отдельным хвостом (0.9.0): подпиской они не являются.
        var keys = Keys.Count == 0 ? string.Empty
            : $" · ключей: {Keys.Count}" + (KeysInPool ? string.Empty : " (не в работе)");

        return DescribeSubscriptions(settings) + keys;
    }

    private string DescribeSubscriptions(AppSettings settings)
    {
        if (Entries.Count == 0)
            return Keys.Count > 0 ? "подписок нет" : "нет";

        // Запись без признака — ещё не прочитанная из файла, собранная в памяти:
        // в работе та, на которую смотрит указатель, как при переходе к пулу.
        var pool = Entries.Where(e => e.InPool ?? Same(e.Url, settings.SubscriptionUrl)).ToList();

        return Entries.Count == 1
            ? pool.Count == 0 ? "1, не в работе" : pool[0].Name
            : pool.Count == 0
                ? $"{Entries.Count}, в работе ни одной"
                : $"{Entries.Count}, в работе: {string.Join(", ", pool.Select(e => $"«{e.Name}»"))}";
    }

    /// <summary>
    /// Имена из самих подписок (заголовок, без него — адрес панели) — тем, кому имя дала программа.
    /// </summary>
    /// <param name="title">
    /// Заголовок подписки по её ссылке: <c>null</c> — подписку ещё не читали, пусто — заголовка у неё нет.
    /// </param>
    /// <returns>Что переименовано: прежнее и новое имя — по ним переносятся метки серверов.</returns>
    /// <remarks>
    /// Не прочитанную подписку не трогаем, а имя из заголовка не меняем на адрес панели, если заголовок
    /// пропал в одном ответе: обновление подписки не должно ничего ломать (владелец 09.12).
    /// </remarks>
    public IReadOnlyList<(string Old, string New)> NameFromSubscriptions(Func<string, string?> title)
    {
        bool Changeable(SubscriptionEntry e) => !e.OwnName && (e.NamedFromTitle || Core.SubscriptionNaming.IsAuto(e.Name));

        string? Proposed(SubscriptionEntry e) => title(e.Url) switch
        {
            null => null,
            { Length: 0 } when e.NamedFromTitle => null,
            var known => Core.SubscriptionNaming.FromSubscription(known, e.Url),
        };

        var plan = Core.SubscriptionNaming.Plan([.. Entries.Select(e => (
            e.Name,
            Own: !Changeable(e),
            Proposed: Changeable(e) ? Proposed(e) : null))]);

        var renamed = new List<(string, string)>();

        for (int i = 0; i < Entries.Count; i++)
        {
            if (plan[i] == Entries[i].Name)
                continue;

            renamed.Add((Entries[i].Name, plan[i]));
            Entries[i].Name = plan[i];
            Entries[i].NamedFromTitle = true;
        }

        return renamed;
    }

    /// <summary>Имя, которого ещё нет в списке.</summary>
    public string FreeName()
    {
        for (int number = Entries.Count + 1; ; number++)
        {
            var name = $"Подписка {number}";

            if (!Entries.Any(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)))
                return name;
        }
    }

    internal static bool Same(string? left, string? right) =>
        string.Equals(left?.Trim(), right?.Trim(), StringComparison.Ordinal);
}
