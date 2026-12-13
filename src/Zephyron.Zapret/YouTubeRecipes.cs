using Zephyron.Core;

namespace Zephyron.Zapret;

/// <summary>
/// Способы обхода для YouTube в пресете Zephyron Adaptive — по очереди, какой провайдер пропускает.
/// </summary>
/// <remarks>
/// <para>
/// Провайдеры меняют правила для YouTube по нескольку раз за день, и один рецепт
/// этого не переживает. Смену ведёт программа (сторож YouTube в окне): YouTube
/// перестал открываться — берётся следующий рецепт и обход перезапускается.
/// </para>
/// <para>
/// Не <c>circular</c> winws2 (15.11): в секции по именам он сбивал обход чужим
/// сайтам — firstlook.gg замерзал на 27 КБ 6 раз из 6, без него открывался 4 из 4,
/// в том числе когда circular видел только ClientHello.
/// </para>
/// <para>
/// Рецепты: свежий рецепт YouTube Zapret GUI 2.44 (15.11), прежний Universal V12 Lite,
/// плечи circular Zapret GUI и рецепт general Flowseal (MIT).
/// </para>
/// </remarks>
public static class YouTubeRecipes
{
    /// <summary>Секция страниц YouTube, рецепт которой меняется.</summary>
    public const string SectionName = "youtube.com (интерфейс)";

    /// <summary>Секция видеосерверов: страница открылась, а видео стоит — режут её, и рецепт меняется вместе.</summary>
    public const string VideoSectionName = "googlevideo.com (CDN сервера)";

    /// <summary>Куда уйти, когда в Adaptive не помог ни один рецепт: пресет для строгих провайдеров.</summary>
    public const string FallbackPreset = "Zephyron Strict";

    public static string StatePath => Path.Combine("runtime", "youtube-recipe.txt");

    public static readonly IReadOnlyList<string> Recipes =
    [
        // Первым — проверенный рецепт V12 Lite: свежий рецепт Zapret GUI (tls7) на сети владельца
        // 15.11 закрывал соседние имена Google (securetoken.googleapis.com — 0 из 3, с этим — 2 из 2).
        "multidisorder:pos=1,host+2,sld+2,sld+5,sniext+1,sniext+2,endhost-2:seqovl=1",
        "multisplit:pos=1:seqovl=681:seqovl_pattern=tls_google",
        "multisplit:pos=2:seqovl=681:seqovl_pattern=tls_google:repeats=8",
        "tls_multisplit_sni:seqovl=652:seqovl_pattern=tls_google",
        "multisplit:pos=2,midsld-2:seqovl=1:seqovl_pattern=tls7",
        "hostfakesplit_multi:hosts=google.com,vimeo.com:tcp_ts=-1000:tcp_md5:repeats=2",
        // Default v5 Zapret GUI (MIT): отчёт 09.12, Башинформсвязь, — на нём YouTube работает, на Adaptive «хромает».
        // Последним, чтобы не сдвигать очередь у тех, кому подходят прежние.
        V5Page,
    ];

    private const string V5Page = "fake:blob=tls_max:badsum:repeats=8 + multidisorder:pos=1:seqovl=681:seqovl_pattern=tls_max";

    /// <summary>Свой шаг видеосерверам; у прочих рецептов видео получает те же шаги, что страницы.</summary>
    private static readonly IReadOnlyDictionary<string, string> VideoSteps = new Dictionary<string, string>
    {
        [V5Page] = "multisplit:pos=sniext+1,midsld:seqovl=652",
    };

    /// <summary>Шаги рецепта: несколько — через « + ».</summary>
    private static List<string> Steps(string recipe) =>
        [.. recipe.Split(" + ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    /// <summary>Пресет, где первым идёт его собственный рецепт YouTube, а за ним — <see cref="Recipes"/>.</summary>
    public const string OwnFirstPreset = "Zephyron Adaptive V2";

    /// <summary>
    /// Смена рецепта — только в Zephyron Adaptive и Adaptive V2: в Strict и Universal рецепты авторов, их не трогаем.
    /// </summary>
    public static bool Applies(string? presetName) =>
        string.Equals(presetName, AppSettings.AdaptivePresetName, StringComparison.OrdinalIgnoreCase) || KeepsOwn(presetName);

    /// <summary>
    /// В Adaptive V2 способ 1 — его собственный «сильный приём» (13.12, владелец: «а на Adaptive V2?»):
    /// сторож меняет его на рецепты Adaptive, только когда тот перестал открывать YouTube.
    /// </summary>
    private static bool KeepsOwn(string? presetName) =>
        string.Equals(presetName, OwnFirstPreset, StringComparison.OrdinalIgnoreCase);

    /// <summary>Сколько способов у пресета.</summary>
    public static int Count(string? presetName) => KeepsOwn(presetName) ? Recipes.Count + 1 : Recipes.Count;

    /// <summary>Свой файл у каждого пресета: номер способа V2 значит не то же, что у Adaptive.</summary>
    public static string StatePathFor(string? presetName) =>
        KeepsOwn(presetName) ? Path.Combine("runtime", "youtube-recipe-v2.txt") : StatePath;

    /// <summary>Номер способа для пресета <paramref name="presetName"/>.</summary>
    public static int ReadFor(string? presetName, DateTime? now = null) =>
        Read(StatePathFor(presetName), now, Count(presetName));

    /// <summary>
    /// Сколько помнить сменённый рецепт с последнего подтверждения (<see cref="Confirm"/>). Потом — снова
    /// первый. Отчёт 23.11: Adaptive шёл со способом 2, выбранным ещё в прошлой версии (сторож тогда
    /// менял способы из-за ошибки), хотя у человека работает первый.
    /// </summary>
    /// <remarks>
    /// До 13.12 срок шёл от смены, а не от последней удачной проверки: отчёт 13.12 — рабочий способ 5
    /// через 12 часов сбрасывался на первый, и сторож каждый день заново перебирал 1 → 5.
    /// </remarks>
    public static readonly TimeSpan Memory = TimeSpan.FromHours(12);

    /// <summary>Номер выбранного рецепта; нет файла, мусор или выбран давно — первый.</summary>
    public static int Read(string? path = null, DateTime? now = null) => Read(path, now, Recipes.Count);

    private static int Read(string? path, DateTime? now, int count)
    {
        try
        {
            var file = path ?? StatePath;

            if ((now ?? DateTime.UtcNow) - File.GetLastWriteTimeUtc(file) > Memory)
                return 0;

            var text = File.ReadAllText(file).Trim();
            return int.TryParse(text, out int index) && index >= 0 && index < count ? index : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>Способ открыл YouTube — срок памяти (<see cref="Memory"/>) отсчитывается заново.</summary>
    public static void Confirm(string? path = null)
    {
        try
        {
            var file = path ?? StatePath;

            if (File.Exists(file))
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Не вышло — способ забудется на сутки раньше, только и всего.
        }
    }

    public static void Write(int index, string? path = null)
    {
        var target = path ?? StatePath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
        AtomicFile.WriteAllText(target, index.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    public static int Next(int index) => (index + 1) % Recipes.Count;

    public static int Next(int index, string? presetName) => (index + 1) % Count(presetName);

    /// <summary>
    /// Пресет с рецептом <paramref name="index"/> в секции YouTube: прежние шаги
    /// <c>--lua-desync</c> секции заменяются шагами рецепта, на месте первого.
    /// В Adaptive V2 способ 0 — пресет как есть, способ k — рецепт k − 1.
    /// </summary>
    public static ZapretPreset Apply(ZapretPreset preset, int index)
    {
        if (KeepsOwn(preset.Name))
        {
            if (index <= 0 || index > Recipes.Count)
                return preset;

            index--;
        }

        if (index < 0 || index >= Recipes.Count)
            index = 0;

        var recipe = Recipes[index];

        var sections = preset.Sections.Select(section =>
        {
            if (section.Name is not (SectionName or VideoSectionName))
                return section;

            int first = section.RawArguments.ToList().FindIndex(IsDesync);

            if (first < 0)
                return section;

            var steps = Steps(section.Name == VideoSectionName && VideoSteps.TryGetValue(recipe, out var video) ? video : recipe);
            var raw = section.RawArguments.Where(a => !IsDesync(a)).ToList();
            raw.InsertRange(first, steps.Select(step => "--lua-desync=" + step));

            return section with { RawArguments = raw, DesyncRecipes = steps };
        }).ToList();

        return preset with { Sections = sections };
    }

    private static bool IsDesync(string argument) => argument.StartsWith("--lua-desync=", StringComparison.Ordinal);
}
