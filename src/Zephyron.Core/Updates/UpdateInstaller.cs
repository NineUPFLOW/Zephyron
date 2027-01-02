using System.IO.Compression;

namespace Zephyron.Core.Updates;

/// <summary>Чем закончилась подготовка обновления.</summary>
public sealed record UpdatePlan
{
    /// <summary>Куда распакован новый выпуск.</summary>
    public required string StagedAt { get; init; }

    /// <summary>Сколько файлов будет заменено.</summary>
    public required int Files { get; init; }

    /// <summary>Что останется нетронутым.</summary>
    public required IReadOnlyList<string> Kept { get; init; }

    /// <summary>Дописанное человеком в наши списки и перенесённое в новые: файл → строк.</summary>
    public IReadOnlyDictionary<string, int> CarriedLists { get; init; } = new Dictionary<string, int>();
}

/// <summary>
/// Скачивает выпуск и готовит подмену.
/// </summary>
/// <remarks>
/// <para>
/// Подменить себя на ходу нельзя: Windows держит запущенный exe и переписать
/// его не даст. Поэтому новое кладётся рядом, а замена происходит при
/// следующем запуске — и это не обход ограничения, а единственный честный
/// путь. Перезапуск всё равно нужен: движки держат драйвер, и без него
/// обновление не вступит в силу.
/// </para>
/// <para>
/// Настройки не трогаются. Не «стараемся не трогать», а перечислены поимённо:
/// обновление, стирающее подписку, хуже отсутствия обновления. Свои списки
/// в <c>config\lists\</c>, наоборот, обновляются — их ведём мы, и починки
/// вроде адреса для превью Roblox должны доезжать. Дописанное в них человеком
/// с 03.10 переносится в новые (<see cref="ListCarry"/>).
/// </para>
/// </remarks>
public static class UpdateInstaller
{
    /// <summary>
    /// Файлы, которые обновление не перезаписывает ни при каких условиях.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Подписка — пароль, правила — работа человека. Всё прочее в архиве
    /// принадлежит программе, и его замена и есть обновление.
    /// </para>
    /// <para>
    /// Каталог адресов сюда попал позже прочих и по той же причине: мы сами
    /// зовём в него дописывать сервисы, для которых нашёлся рабочий адрес.
    /// Стереть это обновлением значило бы забрать назад то, что человек
    /// добыл перебором адресов.
    /// </para>
    /// <para>
    /// У сохранения есть цена, и она известна: записи, добавленные в каталог
    /// нами, до тех, кто уже обновлялся, не дойдут — их файл останется своим.
    /// Из двух зол это меньшее: наши записи можно перенести руками, чужую
    /// работу не вернуть ничем.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> Preserved { get; } =
    [
        Path.Combine("config", "zephyron.json"),
        Path.Combine("config", "rules.user.yaml"),
        Path.Combine("config", "addresses.yaml"),
        Path.Combine("config", "catalog.yaml"),
    ];

    /// <summary>Как программа зовётся в поставке.</summary>
    /// <remarks>
    /// Нужна ради переименования: до 0.5.3 окно звалось Zephyron.Gui.exe,
    /// и обновившийся получил бы в папке оба файла — новый рядом со старым,
    /// который никто не убирал.
    /// </remarks>
    internal const string Canonical = "Zephyron.exe";

    /// <summary>Куда складываем распакованное до перезапуска.</summary>
    public static string StagingDirectory => Path.Combine("runtime", "update");

    /// <summary>
    /// Убирает остатки прошлого обновления.
    /// </summary>
    /// <remarks>
    /// Сценарий подмены не может стереть каталог, из которого сам исполняется:
    /// cmd.exe держит файл открытым, пока читает его построчно. Поэтому остаток
    /// убирается здесь — при следующем запуске, когда держать его уже некому.
    /// </remarks>
    /// <summary>
    /// Копия настроек перед обновлением: config целиком в backupsefore-ВЕРСИЯ-дата; хранятся три последние.
    /// </summary>
    /// <remarks>
    /// Аудит 05.12: перед обновлением настройки не копировались, и обновление, сломавшее их,
    /// вернуть было не из чего. Папка config небольшая: настройки, подписки, свои маршруты и списки.
    /// </remarks>
    /// <returns>Папка копии; <c>null</c> — копировать нечего или не вышло.</returns>
    public static string? BackUpSettings(string currentVersion, string? root = null)
    {
        try
        {
            var config = Path.Combine(root ?? ".", "config");

            if (!Directory.Exists(config))
                return null;

            var backups = Path.Combine(root ?? ".", "backups");
            var target = Path.Combine(backups, $"before-{currentVersion}-{DateTime.Now:yyyyMMdd-HHmmss}");

            foreach (var file in Directory.EnumerateFiles(config, "*", SearchOption.AllDirectories))
            {
                var copy = Path.Combine(target, "config", Path.GetRelativePath(config, file));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy, overwrite: true);
            }

            foreach (var old in new DirectoryInfo(backups).GetDirectories("before-*").OrderByDescending(d => d.CreationTimeUtc).Skip(3))
                old.Delete(recursive: true);

            return Path.GetFullPath(target);
        }
        catch (Exception)
        {
            // Копия — подстраховка, а не условие: без неё обновление всё равно ставится.
            return null;
        }
    }

    /// <summary>Пометка «подмена идёт»: есть при запуске — подмена прервалась (UpdateApplier).</summary>
    public static string PendingMarker => Path.Combine("runtime", "update-pending");

    public static void CleanUp() => CleanUp(".");

    /// <remarks>
    /// Подмена прервалась (выключили свет, закрыли окно ошибки, «Запустить как есть») — прежние файлы из
    /// runtime\update\backup уезжают в backups\update-…, а не стираются вместе с отстойником:
    /// иначе откатить смесь старых и новых файлов было бы не из чего (аудит 09.12).
    /// </remarks>
    internal static void CleanUp(string root)
    {
        try
        {
            var staging = Path.GetFullPath(Path.Combine(root, StagingDirectory));
            var marker = Path.Combine(root, PendingMarker);
            var backup = Path.Combine(staging, "backup");

            if (File.Exists(marker))
            {
                if (Directory.Exists(backup))
                {
                    var kept = Path.Combine(root, "backups", "update-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(kept))!);
                    Directory.Move(backup, kept);
                }

                File.Delete(marker);
            }

            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
        }
        catch (Exception)
        {
            // Не убралось — не беда: следующая попытка начнётся с очистки,
            // а место под один архив мы переживём.
        }
    }

    /// <summary>
    /// Скачивает архив и распаковывает его в отстойник.
    /// </summary>
    /// <param name="progress">Доля скачанного, от нуля до единицы.</param>
    /// <param name="tunnel">
    /// Вход в туннель (health-in движка) — если напрямую медленно; <c>null</c> — только напрямую.
    /// </param>
    /// <param name="note">Что сказать человеку, когда закачка ушла в туннель.</param>
    /// <remarks>
    /// <para>
    /// Размер сверяется с обещанным. Оборванная закачка даёт архив, который
    /// распакуется частично и заменит половину файлов — состояние хуже,
    /// чем обе версии по отдельности.
    /// </para>
    /// <para>
    /// Сперва напрямую: так не тратится трафик подписки, а у большинства
    /// GitHub отдаёт быстро. Медленнее <see cref="SlowBytesPerSecond"/> за первые
    /// <see cref="SlowJudgeAfter"/> — заново через туннель. 04.10 у Максима
    /// (Telegram) обновление 0.12.0 → 0.12.2 за 5–10 минут дошло до 2 %:
    /// его оператор режет файлы GitHub, а GitHub у нас по умолчанию идёт мимо
    /// туннеля.
    /// </para>
    /// </remarks>
    public static async Task<UpdatePlan> StageAsync(
        ReleaseInfo release,
        IProgress<double>? progress,
        CancellationToken cancellationToken,
        System.Net.IWebProxy? tunnel = null,
        IProgress<string>? note = null)
    {
        // Без известной суммы подлинность архива не проверить, а он ставится в папку программы
        // и запускается с правами администратора: лучше отказ, чем непроверенный файл.
        if (string.IsNullOrEmpty(release.ArchiveSha256))
            throw new InvalidOperationException(
                "У выпуска нет контрольной суммы — обновление не поставлено. Скачайте вручную со страницы выпуска.");

        var staging = PrepareStaging(StagingDirectory);

        // Имя своё на каждую попытку: архив прошлой мог остаться в отстойнике
        // занятым (см. PrepareStaging), и писать поверх него было бы нельзя.
        var archive = Path.Combine(staging, $"release-{Guid.NewGuid():N}.zip");

        bool fast = await DownloadAsync(release, archive, progress, proxy: null, giveUpIfSlow: tunnel is not null, cancellationToken);

        if (!fast)
        {
            note?.Report("напрямую GitHub отдаёт медленно — качаю через туннель");
            progress?.Report(0);

            // Недокачанный остаётся в отстойнике — его уберёт следующая уборка.
            archive = Path.Combine(staging, $"release-{Guid.NewGuid():N}.zip");

            await DownloadAsync(release, archive, progress, tunnel, giveUpIfSlow: false, cancellationToken);
        }

        var actual = new FileInfo(archive).Length;

        if (release.ArchiveSize > 0 && actual != release.ArchiveSize)
        {
            throw new InvalidOperationException(
                $"Скачано {actual} Б вместо обещанных {release.ArchiveSize} Б — закачка оборвалась.");
        }

        // Размер подделке не помеха; хэш, который GitHub посчитал сам, — помеха.
        // Распаковываем в папку установки, так что подменённый архив дальше
        // никто бы не остановил.
        if (release.ArchiveSha256 is { } expected && !Matches(archive, expected))
        {
            throw new InvalidOperationException(
                "Скачанный архив не совпал с отпечатком выпуска на GitHub (SHA-256): он испорчен в дороге или подменён. Обновление отменено.");
        }

        var root = await UnpackAsync(archive, staging, cancellationToken);

        // Дописанное человеком в наши списки — в списки новой версии, пока
        // подмена их не перезаписала (ListCarry). Не вышло — обновляемся
        // как прежде: правки пропадут, но обновление не встанет.
        IReadOnlyDictionary<string, int> carried;

        try
        {
            carried = CarryListEdits(Path.GetFullPath("."), root);
        }
        catch (Exception)
        {
            carried = new Dictionary<string, int>();
        }

        return new UpdatePlan
        {
            StagedAt = root,
            Files = Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length,
            Kept = Preserved.Where(File.Exists).ToList(),
            CarriedLists = carried,
        };
    }

    /// <summary>Совпадает ли SHA-256 файла с ожидаемым (строчные шестнадцатеричные).</summary>
    internal static bool Matches(string path, string sha256)
    {
        using var stream = File.OpenRead(path);

        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream))
            .Equals(sha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Сколько ждать, пока чужой процесс отпустит скачанный архив.</summary>
    internal static TimeSpan ArchivePatience { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Готовит отстойник: убирает остатки прошлой попытки, сколько выйдет.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Не падает на занятом файле (жалоба 03.10: «Обновиться не вышло: The process
    /// cannot access the file 'release.zip' because it is being used by another
    /// process» — с коротким именем файла, такое .NET пишет при рекурсивном удалении
    /// каталога). Свежий архив на сотню мегабайт держат антивирус и индексатор,
    /// пока проверяют, а повторное нажатие «Обновить» начиналось с удаления
    /// отстойника целиком — и обновление вставало, хотя скачать и распаковать
    /// было можно.
    /// </para>
    /// <para>
    /// Занятое остаётся лежать: новая попытка пишет архив под своим именем
    /// и распаковывает в свой каталог, а остаток уберёт CleanUp при следующем
    /// запуске.
    /// </para>
    /// </remarks>
    internal static string PrepareStaging(string directory)
    {
        var staging = Path.GetFullPath(directory);

        try
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(staging))
            {
                try
                {
                    if (Directory.Exists(entry))
                        Directory.Delete(entry, recursive: true);
                    else
                        File.Delete(entry);
                }
                catch (Exception inner) when (inner is IOException or UnauthorizedAccessException)
                {
                    // Держит кто-то другой — пусть лежит.
                }
            }
        }

        Directory.CreateDirectory(staging);
        return staging;
    }

    /// <summary>
    /// Распаковывает архив в свой каталог отстойника; возвращает корень новой версии.
    /// </summary>
    /// <remarks>
    /// Открыть архив пробует несколько раз: антивирус, проверяющий свежий файл,
    /// держит его считанные секунды, и отказ с первого раза ронял обновление
    /// без нужды. Сам архив после распаковки удаляется по возможности — занятый
    /// остаётся до CleanUp.
    /// </remarks>
    internal static async Task<string> UnpackAsync(string archive, string staging, CancellationToken cancellationToken)
    {
        var unpacked = Path.Combine(staging, $"files-{Guid.NewGuid():N}");
        var deadline = DateTime.UtcNow + ArchivePatience;

        // Архив могли отпустить между отказом и проверкой «занят ли» — тогда
        // ещё одна попытка сразу, а не отказ: ошибка была от занятости.
        bool retriedFree = false;

        while (true)
        {
            bool held = false;

            try
            {
                ZipFile.ExtractToDirectory(archive, unpacked);
                break;
            }
            catch (IOException) when (DateTime.UtcNow < deadline && ((held = IsHeld(archive)) || !retriedFree))
            {
                retriedFree |= !held;
                // Частично распакованное — убрать: следующая попытка пишет туда же.
                try
                {
                    if (Directory.Exists(unpacked))
                        Directory.Delete(unpacked, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    unpacked = Path.Combine(staging, $"files-{Guid.NewGuid():N}");
                }

                if (held)
                    await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
            }
        }

        try
        {
            File.Delete(archive);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Занят — уберёт CleanUp при следующем запуске.
        }

        // Архив разворачивается в папку Zephyron\; нам нужно её содержимое,
        // а не она сама, иначе при замене получится Zephyron\Zephyron\.
        return Directory.GetDirectories(unpacked).Length == 1
            && Directory.GetFiles(unpacked).Length == 0
                ? Directory.GetDirectories(unpacked)[0]
                : unpacked;
    }

    /// <summary>Держит ли архив кто-то: открыть на чтение не выходит.</summary>
    private static bool IsHeld(string path)
    {
        try
        {
            using var probe = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    /// <summary>
    /// Переносит дописанное в наши списки из установки в распакованную новую версию.
    /// </summary>
    /// <param name="installedAt">Корень установки: там <c>config\lists</c> и <c>engines\zapret\lists</c>.</param>
    /// <param name="stagedAt">Корень распакованной новой версии.</param>
    public static IReadOnlyDictionary<string, int> CarryListEdits(string installedAt, string stagedAt) =>
        ListCarry.Apply(
            ListCarry.Additions(
                Path.Combine(installedAt, "config", "lists"),
                Path.Combine(installedAt, "engines", "zapret", "lists")),
            Path.Combine(stagedAt, "config", "lists"));

    /// <summary>Когда судить о скорости прямой закачки.</summary>
    public static readonly TimeSpan SlowJudgeAfter = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Медленнее этого напрямую — уходим в туннель.
    /// </summary>
    /// <remarks>
    /// Архив около 110 МБ: на 200 КБ/с это девять минут, медленнее — дольше,
    /// чем человек согласен ждать с кнопкой «Обновить».
    /// </remarks>
    public const long SlowBytesPerSecond = 200 * 1024;

    /// <summary>Сколько ждать без прогресса, прежде чем считать закачку зависшей.</summary>
    /// <remarks>
    /// Раньше весь лимит был десятью минутами на всю закачку: архив около 110 МБ
    /// на 190 КБ/с не успевал никогда, и медленная, но живая закачка рвалась на
    /// ровном месте. Теперь срок считается от прогресса: каждый прочитанный кусок
    /// продлевает его, а зависание без единого байта по-прежнему режется.
    /// </remarks>
    public static readonly TimeSpan StallAfter = TimeSpan.FromSeconds(60);

    /// <summary>Скачанное — общее для потока закачки и сторожа скорости.</summary>
    private sealed class Counter
    {
        public long Bytes;
    }

    /// <returns><c>false</c> — бросили: напрямую медленнее <see cref="SlowBytesPerSecond"/>.</returns>
    private static async Task<bool> DownloadAsync(
        ReleaseInfo release,
        string destination,
        IProgress<double>? progress,
        System.Net.IWebProxy? proxy,
        bool giveUpIfSlow,
        CancellationToken cancellationToken)
    {
        try
        {
            return await DownloadCoreAsync(release, destination, progress, proxy, giveUpIfSlow, cancellationToken);
        }
        catch (HttpRequestException) when (!cancellationToken.IsCancellationRequested
            && !string.IsNullOrWhiteSpace(release.ArchiveMirrorUrl)
            && !string.Equals(release.ArchiveMirrorUrl, release.ArchiveUrl, StringComparison.OrdinalIgnoreCase))
        {
            // API-ссылка ведёт на тот же asset и сохраняет обязательную проверку SHA-256.
            return await DownloadCoreAsync(release with { ArchiveUrl = release.ArchiveMirrorUrl! },
                destination, progress, proxy, giveUpIfSlow: false, cancellationToken);
        }
    }

    private static async Task<bool> DownloadCoreAsync(
        ReleaseInfo release,
        string destination,
        IProgress<double>? progress,
        System.Net.IWebProxy? proxy,
        bool giveUpIfSlow,
        CancellationToken cancellationToken)
    {
        using var handler = proxy is null ? new HttpClientHandler() : new HttpClientHandler { Proxy = proxy, UseProxy = true };
        // Своего потолка у HttpClient больше нет: он так же убивал бы долгую,
        // но живую закачку, как и прежние десять минут. За зависание отвечает
        // сторож простоя — срок без прогресса, продлеваемый каждым куском.
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.Add("User-Agent", "Zephyron");
        http.DefaultRequestHeaders.Add("Accept", "application/octet-stream");

        // Сторож скорости — таймером, а не в цикле чтения: на заморозке
        // чтение не возвращается вовсе, и судить в цикле было бы некому.
        using var slow = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var done = new Counter();

        if (giveUpIfSlow)
        {
            _ = Task.Delay(SlowJudgeAfter, slow.Token).ContinueWith(
                waited =>
                {
                    try
                    {
                        if (!waited.IsCanceled
                            && Interlocked.Read(ref done.Bytes) < SlowBytesPerSecond * (long)SlowJudgeAfter.TotalSeconds)
                            slow.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                        // Скачивание кончилось раньше срока, источник отмены уже освобождён.
                    }
                },
                TaskScheduler.Default);
        }

        try
        {
            // Это срок на соединение и заголовки; дальше срок продлевается прогрессом.
            slow.CancelAfter(TimeSpan.FromMinutes(2));
            void Received(int bytes)
            {
                lock (done)
                {
                    long count = Interlocked.Add(ref done.Bytes, bytes);
                    slow.CancelAfter(StallAfter);
                    progress?.Report((double)count / release.ArchiveSize);
                }
            }

            if (release.ArchiveSize >= 8 * 1024 * 1024 && release.ArchiveSha256 is { Length: 64 })
            {
                try
                {
                    if (await ArchiveTransfer.TryRangesAsync(http, release.ArchiveUrl, destination,
                        release.ArchiveSize, Received, slow.Token))
                        return true;
                }
                catch (HttpRequestException) when (!slow.IsCancellationRequested)
                {
                    // Промежуточный сервер может не принимать запросы частей.
                }
                slow.Token.ThrowIfCancellationRequested();
                Interlocked.Exchange(ref done.Bytes, 0);
                progress?.Report(0);
            }

            using var response = await http.GetAsync(
                release.ArchiveUrl,
                HttpCompletionOption.ResponseHeadersRead,
                slow.Token);

            response.EnsureSuccessStatusCode();

            var total = response.Content.Headers.ContentLength ?? release.ArchiveSize;

            await using var source = await response.Content.ReadAsStreamAsync(slow.Token);
            await using var target = File.Create(destination);

            var buffer = new byte[81920];

            while (true)
            {
                int read = await source.ReadAsync(buffer, slow.Token);

                if (read == 0)
                    break;

                await target.WriteAsync(buffer.AsMemory(0, read), slow.Token);
                long now = Interlocked.Add(ref done.Bytes, read);
                slow.CancelAfter(StallAfter);

                if (total > 0)
                    progress?.Report((double)now / total);
            }

            return true;
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException
            && giveUpIfSlow && slow.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Время загрузки обновления истекло.", ex);
        }
    }

    /// <summary>
    /// Пишет сценарий, который заменит файлы после выхода программы.
    /// </summary>
    /// <returns>Путь к сценарию.</returns>
    /// <remarks>
    /// <para>
    /// Сценарий, а не наш же код: заменить нужно и сам exe, а он к тому
    /// времени должен быть закрыт. Кто-то обязан пережить наше завершение,
    /// и внешний процесс здесь — не костыль, а единственный вариант.
    /// </para>
    /// <para>
    /// Ждёт выхода по идентификатору процесса, а не по времени. Пауза «на пять
    /// секунд» иногда истекает раньше, чем отпущен файл, и подмена срывается
    /// ровно тогда, когда её труднее всего заметить.
    /// </para>
    /// <para>
    /// Пути — аргументами (<see cref="ApplyArguments"/>), а не текстом сценария.
    /// Сценарий пишется в ASCII — cmd.exe читает батник в кодовой странице
    /// OEM, — и до 12.10 кириллица в пути (папка пользователя по-русски)
    /// становилась вопросами: robocopy отвечал «Недопустимый параметр #1:
    /// C:\Users\???????\Desktop\Zephyron\runtime\update\…», а перезапуск —
    /// «Не удаётся найти C:\Users\???????\…\Zephyron.exe». Висело несколько
    /// выпусков. Командная строка процесса — Юникод, и cmd держит такие
    /// переменные без потерь.
    /// </para>
    /// </remarks>
    /// <param name="relaunch">
    /// Что запустить после подмены. <c>null</c> — та же программа, которая
    /// обновлялась.
    /// </param>
    public static string WriteApplyScript(UpdatePlan plan, string installedAt, string? relaunch = null)
    {
        var directory = Directory.CreateDirectory(StagingDirectory);
        var script = Path.Combine(directory.FullName, $"apply-{Guid.NewGuid():N}.cmd");

        // Имя берётся у себя, а не зашито в код. Здесь стояло zephyron.exe,
        // и после перехода на окно обновление возвращало бы человека к файлу,
        // которого в поставке больше нет: подмена прошла бы, а программа
        // не открылась — худший исход из возможных, потому что выглядит
        // как «обновление сломало всё».
        var executable = Launch(relaunch);

        var lines = new List<string>
        {
            "@echo off",
            "rem Written by Zephyron to replace its own files after it exits.",
            "rem ASCII only: cmd.exe reads batch files in the OEM code page.",
            "setlocal",
            "",
            "rem Paths come as arguments: %1 process id, %2 source, %3 target,",
            "rem %4 program to start. Never as text here: this file is ASCII.",
            "set \"SOURCE=%~2\"",
            "set \"TARGET=%~3\"",
            "set \"LAUNCH=%~4\"",
            $"set \"LOG=%TARGET%\\{LogFile}\"",
            "",
            "rem Wait for the program to release its own executable. By process id",
            "rem rather than a fixed pause: a pause can expire while the file is",
            "rem still held, and the copy then fails at the least visible moment.",
            $"echo Waiting for Zephyron to exit...",
            $":wait",
            $"tasklist /fi \"pid eq %1\" 2>nul | find \"%1\" >nul",
            "if not errorlevel 1 (",
            "    timeout /t 1 /nobreak >nul",
            "    goto wait",
            ")",
            "",

            // Окно — не единственный, кто держит файлы папки: надзор — та же
            // программа, рядом winws2 и sing-box, и пережившая остановку их
            // копия держит свой файл до конца. Гасится всё, что запущено
            // именно отсюда, по пути, а не по имени: чужой winws2 из Zapret
            // GUI здесь ни при чём. Драйвер WinDivert держит свой .sys, пока
            // загружен, — та же выгрузка, что у остановки движков.
            "echo Stopping what is left running from this folder...",
            "powershell -NoProfile -ExecutionPolicy Bypass -Command \"Get-Process | Where-Object { $_.Path -and $_.Path.StartsWith($env:TARGET + '\\', [StringComparison]::OrdinalIgnoreCase) } | Stop-Process -Force -ErrorAction SilentlyContinue\" >nul 2>&1",
        };

        foreach (var service in DriverServices)
            lines.Add($"sc stop {service} >nul 2>&1");

        lines.Add("timeout /t 2 /nobreak >nul");
        lines.Add("");
        lines.Add("echo Updating...");

        // Настройки исключаются из копирования поимённо. /XF по полному пути,
        // а не по имени: одноимённый файл в другой папке обновляется. Надёжнее, чем надежда на то, что их не окажется в архиве: архив
        // собирается другим сценарием, и связывать их молчаливым уговором
        // означает однажды его нарушить.
        // Опись поставки — тоже: этот путь не убирает лишнее, и новая опись на месте прежней
        // спрятала бы от следующего обновления файлы, которые пора убрать (аудит 09.12).
        var exclude = string.Join(' ', Preserved.Append(StaleFiles.ManifestName).Select(p =>$"\"%SOURCE%\\{p}\""));

        // Журнал robocopy — в файл и на экран (/TEE). До 06.10 вывод уходил
        // в nul, и у пользователя с «Update failed» не осталось ни слова о том,
        // какой файл не заменился и почему: занят, отказано, исчез из отстойника.
        // Попыток десять, а не три: файл отпускают секундами, а не мгновенно.
        lines.Add($"robocopy \"%SOURCE%\" \"%TARGET%\" /E /R:10 /W:2 /NJH /NP /NDL /NFL /XF {exclude} /UNILOG:\"%LOG%\" /TEE");
        lines.Add("if errorlevel 8 goto failed");
        lines.Add("");
        lines.Add("echo Done.");

        // Окно звалось Zephyron.Gui.exe до 0.5.3. robocopy добавляет файлы,
        // но не убирает, поэтому прежний остаётся лежать рядом — и перезапуск
        // поднял бы именно его, то есть прежнюю версию сразу после удачного
        // обновления. Со стороны: обновились, а версия та же.
        //
        // Двумя отдельными строками, а не одним блоком: без отложенного
        // раскрытия переменная внутри скобок читается до присваивания.
        if (!string.Equals(executable, Canonical, StringComparison.OrdinalIgnoreCase))
        {
            lines.Add($"if exist \"%TARGET%\\{Canonical}\" del /q \"%TARGET%\\%LAUNCH%\" >nul 2>&1");
            lines.Add($"if exist \"%TARGET%\\{Canonical}\" set \"LAUNCH={Canonical}\"");
        }

        lines.Add("start \"\" \"%TARGET%\\%LAUNCH%\"");
        lines.Add("");

        // Удаляется только распакованное. Сам сценарий лежит уровнем выше
        // и стереть свой каталог не может: cmd.exe держит файл открытым,
        // пока читает его построчно, — попытка привела бы к молчаливому
        // отказу и мусору вместо обещанной чистоты. Остаток убирает
        // программа при следующем запуске, когда никто его уже не держит.
        lines.Add("rd /s /q \"%SOURCE%\" 2>nul");
        lines.Add("exit /b 0");
        lines.Add("");

        // Прежде здесь стояло «The previous version is untouched» — неправда:
        // robocopy заменяет файл за файлом, и всё, что успело до сбоя, уже
        // новое. И программа не открывалась вовсе: человек оставался без
        // обхода, пока не запустит её сам. Теперь — честно и с запуском.
        lines.Add(":failed");
        lines.Add("echo.");
        lines.Add("echo Update failed: some files could not be replaced.");
        lines.Add("echo Files copied before the error are new already, the rest are old.");
        lines.Add("echo Details: %LOG%");
        lines.Add("echo Zephyron starts again. Restart Windows and update once more.");
        lines.Add("start \"\" \"%TARGET%\\%LAUNCH%\"");
        lines.Add("pause");
        lines.Add("exit /b 1");

        // Папку обычно создаёт закачка; без неё (чистая машина CI) запись падала.
        if (Path.GetDirectoryName(script) is { Length: > 0 } dir)
            Directory.CreateDirectory(dir);

        File.WriteAllLines(script, lines, System.Text.Encoding.ASCII);
        return script;
    }

    /// <summary>Ключ, с которым программа становится окном подмены (UpdateApplier).</summary>
    public const string ApplierSwitch = "--apply-update";

    /// <summary>
    /// Копирует программу в runtime\update\updater — оттуда окно подмены
    /// заменит её саму; <c>null</c> — копией не обойтись, нужен сценарий.
    /// </summary>
    /// <remarks>
    /// Только выпуск: там программа — один самодостаточный exe. Рабочая сборка
    /// (build\) — exe и сотня библиотек рядом, и одинокая копия exe не поднимется:
    /// ей остаётся apply.cmd. Копия лежит в отстойнике и уходит вместе с ним
    /// при запуске новой версии (CleanUp).
    /// </remarks>
    public static string? PrepareApplier(string? processPath, string installedAt)
    {
        if (processPath is null || !File.Exists(processPath))
            return null;

        var folder = Path.GetDirectoryName(processPath)!;

        if (File.Exists(Path.Combine(folder, "Zephyron.Core.dll")))
            return null;

        var updater = Path.Combine(installedAt, StagingDirectory, "updater");
        Directory.CreateDirectory(updater);

        var copy = Path.Combine(updater, Path.GetFileName(processPath));
        File.Copy(processPath, copy, overwrite: true);

        return copy;
    }

    /// <summary>
    /// Аргументы окна подмены: номер процесса, откуда, куда, версии, подпись
    /// к «Скачано» и чейнджлог — списком, для ProcessStartInfo.ArgumentList.
    /// </summary>
    /// <remarks>Списком, а не строкой: пути с пробелами и кириллицей доходят как есть.</remarks>
    public static IReadOnlyList<string> ApplierArguments(
        int processId, UpdatePlan plan, string installedAt, string from, string to, string downloaded, string? notesFile) =>
        [ApplierSwitch, processId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            plan.StagedAt, installedAt.TrimEnd('\\'), from, to, downloaded, notesFile ?? string.Empty];

    /// <summary>Аргументы сценария подмены: номер процесса, откуда, куда и что запустить.</summary>
    public static string ApplyArguments(int processId, UpdatePlan plan, string installedAt, string? relaunch = null) =>
        $"{processId} \"{plan.StagedAt.TrimEnd('\\')}\" \"{installedAt.TrimEnd('\\')}\" \"{Launch(relaunch)}\"";

    /// <summary>Что запустить после подмены — имя у себя, а не зашитое в код (см. <see cref="WriteApplyScript"/>).</summary>
    private static string Launch(string? relaunch) =>
        relaunch
            ?? Path.GetFileName(Environment.ProcessPath)
            ?? Canonical;

    /// <summary>Журнал подмены в корне установки — для разбора, едет в отчёт.</summary>
    public static string LogFile => Path.Combine("runtime", "update.log");

    /// <summary>Журнал неудачной подмены, отложенный окном после записи в свой журнал.</summary>
    public static string FailedLogFile => Path.Combine("runtime", "update-failed.log");

    /// <summary>Службы драйвера WinDivert, выгружаемые перед подменой (как в WinDivertDriver).</summary>
    internal static IReadOnlyList<string> DriverServices { get; } = ["Monkey", "WinDivert"];

    /// <summary>
    /// Что не заменилось при прошлой подмене — строки ошибок из её журнала; пусто, если всё встало.
    /// </summary>
    /// <remarks>
    /// Окно зовёт это при запуске и пишет найденное в журнал: человек видит
    /// «Update failed» в чёрном окне и закрывает его, а нам при разборе
    /// отчёта нужна строка с именем файла и кодом ошибки.
    /// </remarks>
    public static IReadOnlyList<string> FailedFiles(string? root = null)
    {
        var path = Path.Combine(root ?? ".", LogFile);

        try
        {
            if (!File.Exists(path))
                return [];

            var lines = File.ReadAllLines(path);

            // Окно подмены (UpdateApplier) пишет «подмена:» в начале каждой
            // попытки: сбой первой, снятый «Повторить», — не сбой обновления.
            int last = Array.FindLastIndex(lines, l => l.Contains(" подмена: ", StringComparison.Ordinal));

            return lines.Skip(Math.Max(0, last))
                .Where(l => l.Contains("ERROR ", StringComparison.Ordinal))
                .Select(l => l[l.IndexOf("ERROR ", StringComparison.Ordinal)..].Trim())
                .Distinct()
                .ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }
}
