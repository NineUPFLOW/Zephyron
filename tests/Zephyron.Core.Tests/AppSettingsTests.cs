using System.Text.Json;
using Zephyron.Core;
using Zephyron.Core.Rules;
using Zephyron.Proxy;
using Zephyron.Subscriptions;
using Xunit;

namespace Zephyron.Core.Tests;

public sealed class AppSettingsTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"zephyron-settings-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(_path)!, Path.GetFileName(_path) + "*"))
            File.Delete(file);
    }

    [Fact]
    public void A_file_emptied_by_a_crash_is_read_from_the_last_good_copy()
    {
        // Аудит 13.12: обрыв питания оставлял пустой файл, и человек терял подписку и настройки.
        new AppSettings { SubscriptionUrl = "https://s.example/first", OnboardingDone = true }.Save(_path);
        new AppSettings { SubscriptionUrl = "https://s.example/second", OnboardingDone = true }.Save(_path);
        File.WriteAllText(_path, string.Empty);

        var loaded = AppSettings.TryLoad(_path, out var result);

        Assert.Equal(AppSettings.ReadResult.Read, result);
        Assert.Equal("https://s.example/first", loaded.SubscriptionUrl);
        Assert.True(loaded.OnboardingDone);
        Assert.False(loaded.LoadFailed);
    }

    [Fact]
    public void Unknown_enum_value_keeps_the_rest_of_the_file()
    {
        File.WriteAllText(_path, "{\"SubscriptionUrl\":\"https://s.example/x\",\"DnsVia\":\"FromTheFuture\",\"Capture\":{\"a\":1},\"TelegramProxySecret\":\"" + new string('a', 32) + "\"}");

        var loaded = AppSettings.TryLoad(_path, out var result);

        Assert.Equal(AppSettings.ReadResult.Read, result);
        Assert.Equal("https://s.example/x", loaded.SubscriptionUrl);
        Assert.Equal(DnsRoute.Auto, loaded.DnsVia);
        Assert.Equal(new string('a', 32), loaded.TelegramProxySecret);
    }

    [Fact]
    public void Fresh_secret_is_stable_within_the_process() =>
        Assert.Equal(AppSettings.Fresh.TelegramProxySecret, AppSettings.Fresh.TelegramProxySecret);

    [Fact]
    public void Corrupt_file_is_copied_to_bad_only_once()
    {
        File.WriteAllText(_path, "{ not json");
        AppSettings.TryLoad(_path, out _);
        AppSettings.TryLoad(_path, out _);

        var bad = Directory.GetFiles(Path.GetDirectoryName(_path)!, Path.GetFileName(_path) + ".bad-*");

        try { Assert.Single(bad); }
        finally { foreach (var f in bad) File.Delete(f); }
    }

    [Fact]
    public void Null_preset_survives_a_save()
    {
        new AppSettings { PresetName = null }.Save(_path);

        Assert.Null(AppSettings.Load(_path).PresetName);
    }

    [Fact]
    public void Locked_settings_are_never_saved_over_the_file()
    {
        File.WriteAllText(_path, "{}");
        AppSettings loaded;

        using (new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            loaded = AppSettings.Load(_path);
        }

        loaded.Save(_path);

        Assert.Equal("{}", File.ReadAllText(_path));
    }

    [Fact]
    public void Telegram_bridge_autopick_is_turned_on_once()
    {
        File.WriteAllText(_path, "{\"TelegramProxyAuto\": false}");
        var first = AppSettings.Load(_path);
        Assert.True(first.TelegramProxyAuto);

        // Выключил после перевода — так и остаётся.
        (first with { TelegramProxyAuto = false }).Save(_path);
        Assert.False(AppSettings.Load(_path).TelegramProxyAuto);
    }

    [Fact]
    public void Broken_settings_are_backed_up_and_then_healed()
    {
        File.WriteAllText(_path, "{ не json");
        var loaded = AppSettings.Load(_path);

        loaded.Save(_path);

        Assert.NotEqual("{ не json", File.ReadAllText(_path));
        Assert.Contains(Directory.GetFiles(Path.GetDirectoryName(_path)!, Path.GetFileName(_path) + ".bad-*"),
            f => File.ReadAllText(f) == "{ не json");
    }

    /// <summary>
    /// «Файла нет» и «файл не прочитался» — разные ответы (30.09): второй
    /// до того выдавал мастер первого запуска человеку, прошедшему его давно.
    /// </summary>
    [Fact]
    public void MissingAndUnreadableAreTold()
    {
        AppSettings.TryLoad(_path, out var missing);
        Assert.Equal(AppSettings.ReadResult.Missing, missing);

        File.WriteAllText(_path, "{ не json");
        AppSettings.TryLoad(_path, out var broken);
        Assert.Equal(AppSettings.ReadResult.Unreadable, broken);

        // Пустой файл — тот самый обрезанный на полпути записи: тоже не «прочитан».
        File.WriteAllText(_path, string.Empty);
        AppSettings.TryLoad(_path, out var empty);
        Assert.Equal(AppSettings.ReadResult.Unreadable, empty);

        new AppSettings { OnboardingDone = true }.Save(_path);
        var read = AppSettings.TryLoad(_path, out var fine);
        Assert.Equal(AppSettings.ReadResult.Read, fine);
        Assert.True(read.OnboardingDone);
    }

    /// <summary>
    /// Файл, занятый чужим чтением, записывается, когда его отпустят, —
    /// а не падает и не остаётся обрезанным.
    /// </summary>
    /// <remarks>
    /// Читатель отпускает файл из своего потока, а не продолжением задачи.
    /// Продолжение шло через общий пул, и на CI, где тесты идут параллельно
    /// и пул занят, оно запускалось позже, чем Save ждёт (десять попыток по
    /// 50 мс): 01.10 три падения подряд за 483–537 мс — Save сдавался
    /// с «Access to the path is denied», а очистка теста не могла удалить
    /// всё ещё открытый файл. Ошибка была в тесте: сон отдельного потока
    /// система не откладывает, как задачу в занятом пуле.
    /// </remarks>
    [Fact]
    public void SavingWaitsForAReaderAndLeavesNoTemp()
    {
        (AppSettings.Fresh with { PresetName = "до" }).Save(_path);

        var reader = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var release = new Thread(() =>
        {
            Thread.Sleep(150);
            reader.Dispose();
        });

        release.Start();

        (AppSettings.Fresh with { PresetName = "после" }).Save(_path);
        release.Join();

        Assert.Equal("после", AppSettings.Load(_path).PresetName);
        Assert.False(File.Exists(_path + ".tmp"));
    }

    /// <summary>
    /// WARP из запасного в выбор пути (01.10) — один раз и по смыслу прежнего выбора.
    /// </summary>
    [Theory]
    // Запасной при подписке — выключается, выбранный сервер остаётся.
    [InlineData("""{ "WarpEnabled": true, "SubscriptionUrl": "https://p/s", "PreferredServer": "NL" }""", false, "NL")]
    // Выбран сервером WARP — он и есть путь, выбор снимается.
    [InlineData("""{ "WarpEnabled": true, "SubscriptionUrl": "https://p/s", "PreferredServer": "Cloudflare WARP" }""", true, null)]
    // Без подписок WARP и был единственным выходом — остаётся.
    [InlineData("""{ "WarpEnabled": true }""", true, null)]
    // Уже переведённые — как записаны: включённый человеком WARP не сбрасывается.
    [InlineData("""{ "WarpIsPath": true, "WarpEnabled": true, "SubscriptionUrl": "https://p/s", "PreferredServer": "NL" }""", true, "NL")]
    public void WarpBecomesAPathOnce(string json, bool warp, string? preferred)
    {
        File.WriteAllText(_path, json);

        var read = AppSettings.Load(_path);

        Assert.Equal(warp, read.WarpEnabled);
        Assert.Equal(preferred, read.PreferredServer);
        Assert.True(read.WarpIsPath);
    }

    /// <summary>Game filter выключается у всех один раз (01.10), а включённый после — остаётся.</summary>
    [Theory]
    [InlineData("""{ "GameFilter": true }""", false)]
    [InlineData("""{ "GameFilterReset": true, "GameFilter": true }""", true)]
    public void GameFilterIsTurnedOffOnce(string json, bool expected)
    {
        File.WriteAllText(_path, json);

        var read = AppSettings.Load(_path);

        Assert.Equal(expected, read.GameFilter);
        Assert.True(read.GameFilterReset);
    }

    /// <summary>
    /// Всех переводят на пресет по умолчанию один раз (03.10, тогда V11 Lite,
    /// с 19.10 — V12 Lite); выключенный десинк так и остаётся.
    /// </summary>
    [Theory]
    [InlineData("""{ "PresetAdaptive": true, "PresetName": "Universal V10" }""", AppSettings.DefaultPresetName)]
    [InlineData("""{ "PresetAdaptive": true, "PresetName": "Default v1 (game filter)" }""", AppSettings.DefaultPresetName)]
    [InlineData("""{ "PresetAdaptive": true, "PresetName": null }""", null)]
    [InlineData("""{ "PresetAdaptive": true, "PresetV11Lite": true, "PresetName": "Universal V10" }""", "Universal V10")]
    public void PresetIsMovedToV11LiteOnce(string json, string? expected)
    {
        File.WriteAllText(_path, json);

        var read = AppSettings.Load(_path);

        Assert.Equal(expected, read.PresetName);
        Assert.True(read.PresetV11Lite);
    }

    /// <summary>
    /// С V11 Lite на V12 Lite переводят один раз (19.10); прочие пресеты и выключенный десинк не трогают.
    /// </summary>
    [Theory]
    [InlineData("""{ "PresetAdaptive": true, "PresetV11Lite": true, "PresetName": "Universal V11 Lite" }""", "Universal V12 Lite")]
    [InlineData("""{ "PresetAdaptive": true, "PresetV11Lite": true, "PresetName": "universal v11 lite" }""", "Universal V12 Lite")]
    [InlineData("""{ "PresetAdaptive": true, "PresetV11Lite": true, "PresetName": "Universal V11" }""", "Universal V11")]
    [InlineData("""{ "PresetAdaptive": true, "PresetV11Lite": true, "PresetName": "white sni (circular)" }""", "white sni (circular)")]
    [InlineData("""{ "PresetAdaptive": true, "PresetV11Lite": true, "PresetName": null }""", null)]
    [InlineData("""{ "PresetAdaptive": true, "PresetV11Lite": true, "PresetV12Lite": true, "PresetName": "Universal V11 Lite" }""", "Universal V11 Lite")]
    public void V11LiteIsMovedToV12LiteOnce(string json, string? expected)
    {
        File.WriteAllText(_path, json);

        var read = AppSettings.Load(_path);

        Assert.Equal(expected, read.PresetName);
        Assert.True(read.PresetV12Lite);
    }

    /// <summary>
    /// Всех переводят на Zephyron Adaptive один раз (15.11); выключенный десинк так и остаётся,
    /// а выбранное после перевода не трогается.
    /// </summary>
    [Theory]
    [InlineData("""{ "PresetV11Lite": true, "PresetV12Lite": true, "PresetName": "Universal V12 Lite" }""", "Zephyron Adaptive V2")]
    [InlineData("""{ "PresetV11Lite": true, "PresetV12Lite": true, "PresetName": "white sni (circular)" }""", "Zephyron Adaptive V2")]
    [InlineData("""{ "PresetV11Lite": true, "PresetV12Lite": true, "PresetName": null }""", null)]
    [InlineData("""{ "PresetAdaptive": true, "PresetV11Lite": true, "PresetV12Lite": true, "PresetName": "Universal V12 Lite" }""", "Universal V12 Lite")]
    public void EveryoneIsMovedToAdaptiveOnce(string json, string? expected)
    {
        File.WriteAllText(_path, json);

        var read = AppSettings.Load(_path);

        Assert.Equal(expected, read.PresetName);
        Assert.True(read.PresetAdaptive);
        Assert.Equal("Zephyron Adaptive V2", AppSettings.DefaultPresetName);
    }

    /// <summary>
    /// С прежнего умолчания Adaptive переводят на Adaptive V2 один раз (13.12); прочие пресеты,
    /// выключенный десинк и Adaptive, выбранный после перевода, не трогаются.
    /// </summary>
    [Theory]
    [InlineData("""{ "PresetAdaptive": true, "PresetV11Lite": true, "PresetV12Lite": true, "PresetName": "Zephyron Adaptive" }""", "Zephyron Adaptive V2")]
    [InlineData("""{ "PresetAdaptive": true, "PresetV11Lite": true, "PresetV12Lite": true, "PresetName": "Zephyron Strict" }""", "Zephyron Strict")]
    [InlineData("""{ "PresetAdaptive": true, "PresetV11Lite": true, "PresetV12Lite": true, "PresetName": null }""", null)]
    [InlineData("""{ "PresetAdaptiveV2": true, "PresetAdaptive": true, "PresetV11Lite": true, "PresetV12Lite": true, "PresetName": "Zephyron Adaptive" }""", "Zephyron Adaptive")]
    public void AdaptiveIsMovedToV2Once(string json, string? expected)
    {
        File.WriteAllText(_path, json);

        var read = AppSettings.Load(_path);

        Assert.Equal(expected, read.PresetName);
        Assert.True(read.PresetAdaptiveV2);
        Assert.True(AppSettings.Fresh.PresetAdaptiveV2);
    }

    /// <summary>Вернувшийся на V11 Lite после перевода на нём и остаётся.</summary>
    [Fact]
    public void V11LiteChosenAfterTheMoveStays()
    {
        File.WriteAllText(_path, """{ "PresetAdaptive": true, "PresetV11Lite": true, "PresetName": "Universal V11 Lite" }""");

        (AppSettings.Load(_path) with { PresetName = "Universal V11 Lite" }).Save(_path);

        Assert.Equal("Universal V11 Lite", AppSettings.Load(_path).PresetName);
    }

    /// <summary>Свежие настройки с выбранным потом V10 ещё раз не переводятся.</summary>
    [Fact]
    public void FreshSettingsKeepAPresetChosenLater()
    {
        (AppSettings.Fresh with { PresetName = "Universal V10" }).Save(_path);

        Assert.Equal("Universal V10", AppSettings.Load(_path).PresetName);
    }

    /// <summary>
    /// Настройки с нуля, сохранённые с включённым game filter, не переводятся ещё раз.
    /// </summary>
    [Fact]
    public void FreshSettingsKeepAGameFilterTurnedOnLater()
    {
        (AppSettings.Fresh with { GameFilter = true }).Save(_path);

        Assert.True(AppSettings.Load(_path).GameFilter);
    }

    [Fact]
    public void VerifyTraffic_is_on_for_new_and_old_files_once_then_respects_choice()
    {
        Assert.True(AppSettings.Fresh.VerifyTraffic);

        File.WriteAllText(_path, "{\"VerifyTraffic\":false}");
        var old = AppSettings.Load(_path);
        Assert.True(old.VerifyTraffic);

        // Отметка переводa записана — выключенное потом остаётся выключенным.
        (old with { VerifyTraffic = false }).Save(_path);
        Assert.False(AppSettings.Load(_path).VerifyTraffic);
    }

    [Fact]
    public void SettingsSurviveRoundTrip()
    {
        // С отметками разовых переводов, как у настроек этой версии: без них
        // чтение перевело бы пресет на V11 Lite (PresetIsMovedToV11LiteOnce).
        var settings = AppSettings.Fresh with
        {
            SubscriptionUrl = "https://example.com/sub/token",
            Mode = OperatingMode.ProxyAll,
            PresetName = "Universal V6",
            PreferredServer = "🇷🇺 Hysteria2 | Россия",
            VerifyTraffic = true,
        };

        settings.Save(_path);
        var loaded = AppSettings.Load(_path);

        Assert.Equal(OperatingMode.ProxyAll, loaded.Mode);
        Assert.Equal("Universal V6", loaded.PresetName);
        Assert.Equal("🇷🇺 Hysteria2 | Россия", loaded.PreferredServer);
        Assert.True(loaded.VerifyTraffic);
    }

    /// <summary>
    /// Тема хранится строкой, и неизвестное значение читается как тёмная.
    /// </summary>
    /// <remarks>
    /// Настройки старше выбора тем поля вовсе не содержат, и падать на этом
    /// нельзя: тёмная была единственной, она же и остаётся умолчанием.
    /// </remarks>
    /// <summary>
    /// Выключатели пишутся один раз — своими полями. Вычисляемый блок
    /// «Engines» ложился рядом вторым местом тех же настроек, спорящим
    /// с первым; при чтении он и так выводится заново.
    /// </summary>
    [Fact]
    public void EnginesAreNotWrittenButSurviveRoundTrip()
    {
        new AppSettings().With(new Rules.EngineChoice { Desync = false, Tunnel = true }).Save(_path);

        Assert.DoesNotContain("\"Engines\"", File.ReadAllText(_path));

        var read = AppSettings.Load(_path).Engines;

        Assert.False(read.Desync);
        Assert.True(read.Tunnel);
    }

    /// <summary>
    /// Вид меню трея: у старых настроек, где полей ещё нет, — размытие
    /// и плотность 60 %, то, что владелец видел 24.09. Выбор человека
    /// переживает сохранение.
    /// </summary>
    [Fact]
    public void TrayLookDefaultsToBlurAndSurvivesRoundTrip()
    {
        File.WriteAllText(_path, "{ \"DnsServer\": \"8.8.8.8\" }");

        var old = AppSettings.Load(_path);

        Assert.True(old.TrayBlur);
        Assert.Equal(60, old.TrayDensity);

        (old with { TrayBlur = false, TrayDensity = 90 }).Save(_path);
        var read = AppSettings.Load(_path);

        Assert.False(read.TrayBlur);
        Assert.Equal(90, read.TrayDensity);
    }

    /// <summary>Простой вид окна по умолчанию; выбор «Продвинутый» переживает сохранение.</summary>
    [Fact]
    public void AdvancedUiIsOffByDefaultAndSurvivesRoundTrip()
    {
        File.WriteAllText(_path, "{ \"DnsServer\": \"8.8.8.8\" }");

        var old = AppSettings.Load(_path);
        Assert.False(old.AdvancedUi);

        (old with { AdvancedUi = true }).Save(_path);
        Assert.True(AppSettings.Load(_path).AdvancedUi);
    }

    /// <summary>
    /// Прежнее умолчание 8.8.8.8 переводится на 8.8.4.4 (27.09): у многих
    /// операторов первый закрыт по DoH. Прочий выбор человека не трогается.
    /// </summary>
    [Fact]
    public void OldGoogleDefaultMovesToOpenAddress()
    {
        File.WriteAllText(_path, "{ \"DnsServer\": \"8.8.8.8\" }");
        Assert.Equal("8.8.4.4", AppSettings.Load(_path).DnsServer);

        File.WriteAllText(_path, "{ \"DnsServer\": \"1.1.1.1\" }");
        Assert.Equal("1.1.1.1", AppSettings.Load(_path).DnsServer);

        Assert.Equal("8.8.4.4", new AppSettings().DnsServer);
    }

    /// <summary>
    /// Выбравший Mullvad переходит на Google: Mullvad убран из резолверов
    /// 10.10, и без него в списке DoH шёл бы на адрес без имени.
    /// </summary>
    [Fact]
    public void RemovedMullvadMovesToGoogle()
    {
        File.WriteAllText(_path, "{ \"DnsServer\": \"194.242.2.2\" }");
        Assert.Equal("8.8.4.4", AppSettings.Load(_path).DnsServer);
        Assert.Null(Zephyron.Proxy.DnsSurvey.ByAddress("194.242.2.2"));
    }

    [Fact]
    public void ThemeSurvivesAndDefaultsToDark()
    {
        new AppSettings { Theme = "light" }.Save(_path);

        Assert.Equal("light", AppSettings.Load(_path).Theme);

        // Файл без поля — ровно то, что лежит у всех, кто ставил до 0.5.5.
        File.WriteAllText(_path, """{ "Mode": "Selective" }""");

        Assert.Null(AppSettings.Load(_path).Theme);
    }

    [Fact]
    public void ModeIsStoredAsNameNotNumber()
    {
        // Число в файле настроек поехало бы при любой вставке значения
        // в середину перечисления, причём молча.
        new AppSettings { Mode = OperatingMode.ProxyAll }.Save(_path);

        Assert.Contains("ProxyAll", File.ReadAllText(_path));
    }

    [Fact]
    public void MissingFileGivesDefaults()
    {
        var settings = AppSettings.Load(Path.Combine(Path.GetTempPath(), $"nope-{Guid.NewGuid():N}.json"));

        Assert.Equal(OperatingMode.Selective, settings.Mode);
        Assert.True(settings.ProxyOnly);

        // Пресет по умолчанию задан, а не пуст: с пустым первый запуск молча
        // остаётся без десинка, и человек узнаёт об этом по неоткрывающимся
        // сайтам, а не из настроек.
        Assert.Equal(AppSettings.DefaultPresetName, settings.PresetName);
    }

    [Fact]
    public void CorruptedFileGivesDefaultsInsteadOfThrowing()
    {
        // Иначе испорченный файл настроек не даст программе запуститься вовсе.
        File.WriteAllText(_path, "{ это не json");

        Assert.Equal(OperatingMode.Selective, AppSettings.Load(_path).Mode);
    }

    [Fact]
    public void NullPresetMeansDesyncIsNotStarted()
    {
        var withoutPreset = new AppSettings { PresetName = null };

        Assert.Equal("не запускать", withoutPreset.DescribePreset());
        Assert.False(withoutPreset.NeedsDesync);
    }

    [Fact]
    public void OutOfTheBoxThereIsAPresetAndNoChosenServer()
    {
        var settings = new AppSettings();

        Assert.Equal(AppSettings.DefaultPresetName, settings.DescribePreset());
        Assert.True(settings.NeedsDesync);
        Assert.Equal("авто (по задержке)", settings.DescribeServer());
    }

    /// <summary>Профиль эффектов пишется словом и читается обратно; без поля — выбор окна.</summary>
    [Fact]
    public void EffectsProfileRoundTrips()
    {
        Assert.Null(AppSettings.Fresh.Effects);

        (AppSettings.Fresh with { Effects = EffectsProfile.Lite }).Save(_path);
        Assert.Contains("\"Lite\"", File.ReadAllText(_path));

        var read = AppSettings.Load(_path);
        Assert.Equal(EffectsProfile.Lite, read.Effects);
    }

    /// <summary>Неизвестный профиль — «авто», а не нечитаемый файл, который затрёт остальные настройки.</summary>
    [Theory]
    [InlineData("\"Ultra\"")]
    [InlineData("42")]
    [InlineData("{ \"x\": [1] }")]
    public void UnknownEffectsProfileReadsAsAutoAndKeepsSettings(string effects)
    {
        // PresetName не годится: неизвестный пресет загрузчик сам меняет на текущий.
        // CursorTrail — поле прежних версий (след курсора убран): файл с ним читается как раньше.
        File.WriteAllText(_path, $$"""{ "Effects": {{effects}}, "OnboardingDone": true, "Animations": false, "CursorTrail": false }""");

        var read = AppSettings.TryLoad(_path, out var result);

        Assert.Equal(AppSettings.ReadResult.Read, result);
        Assert.Null(read.Effects);
        Assert.True(read.OnboardingDone);
        Assert.False(read.Animations);
    }
}

public class PreferredServerTests
{
    private static ProxyServer Server(string tag) => new()
    {
        Protocol = ProxyProtocol.Hysteria2,
        Tag = tag,
        Host = "example.com",
        Port = 4443,
        Credential = "PLACEHOLDER",
        Security = "tls",
    };

    private static JsonElement Selector(string? preferred)
    {
        var engine = RuleSetLoader.Load("mode: selective\nrules: []");
        var json = new SingBoxConfigCompiler()
            .Compile(engine.RuleSet, [Server("Россия"), Server("США")], new SingBoxOptions
            {
                PreferredServerTag = preferred,
            }).Json;

        return JsonDocument.Parse(json).RootElement
            .GetProperty("outbounds").EnumerateArray()
            .Single(o => o.GetProperty("type").GetString() == "selector")
            .Clone();
    }

    [Fact]
    public void PinnedServerBecomesTheSelectorDefault()
    {
        Assert.Equal("США", Selector("США").GetProperty("default").GetString());
    }

    [Fact]
    public void WithoutPinTheLatencyTestIsUsed()
    {
        Assert.Equal("auto-latency", Selector(null).GetProperty("default").GetString());
    }

    [Fact]
    public void StaleServerNameFallsBackToLatencyTest()
    {
        // Тег мог остаться в настройках от прежней подписки. Ссылка
        // на отсутствующий outbound не дала бы конфигу запуститься вовсе.
        Assert.Equal("auto-latency", Selector("Сервер которого больше нет").GetProperty("default").GetString());
    }
}
