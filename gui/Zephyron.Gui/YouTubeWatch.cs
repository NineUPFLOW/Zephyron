using Zephyron.Core;
using Zephyron.Core.Diagnostics;
using Zephyron.Core.Rules;
using Zephyron.Proxy;
using Zephyron.Zapret;

namespace Zephyron.Gui;

/// <summary>
/// Сторож YouTube: перестал открываться — следующий способ обхода и перезапуск движков.
/// </summary>
/// <remarks>
/// <para>
/// Только в своих пресетах Zephyron (рецепт меняется лишь в Adaptive — <see cref="YouTubeRecipes.Applies"/>,
/// в остальных — перезапуск обхода) и только когда YouTube
/// идёт десинком: через VPN рецепт ни при чём. Сначала проверяется, есть ли сеть вообще
/// (ya.ru): без неё молчит всё, и менять способ не за что.
/// </para>
/// <para>
/// Отказ — когда страница, миниатюры или видеосервер не открылись два захода подряд. Между сменами
/// не меньше трёх минут, и за полчаса — не больше полного круга способов: если не помог
/// ни один, крутить дальше бессмысленно, а каждый перезапуск рвёт соединения.
/// </para>
/// </remarks>
internal static class YouTubeWatch
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Gap = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(30);

    private static readonly string[] Probes = ["www.youtube.com", "i.ytimg.com", "redirector.googlevideo.com"];

    private static bool _started;
    private static string? _videoNode;
    private static bool _nodeRefreshed;
    private static string? _closedNoted;
    private static string? _blameNoted;
    private static int _streak;
    private static bool _switched;
    private static DateTime _lastSwitch = DateTime.MinValue;
    private static DateTime _lastWsFallback = DateTime.MinValue;
    private static readonly Queue<DateTime> Switches = new();

    public static void Start()
    {
        if (_started)
            return;

        _started = true;
        _ = Task.Run(RunAsync);
    }

    private static async Task RunAsync()
    {
        // Движкам — время подняться после запуска окна.
        await Task.Delay(TimeSpan.FromMinutes(1)).ConfigureAwait(false);

        while (true)
        {
            try
            {
                await RoundAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Journal.Write("YouTube", "сторож YouTube не смог проверить: " + ex.GetBaseException().Message);
            }

            await Task.Delay(Every).ConfigureAwait(false);
        }
    }

    private static async Task RoundAsync()
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        bool adaptive = YouTubeRecipes.Applies(settings.PresetName);

        // Свои пресеты кроме Adaptive рецепт не меняют, но «замерло, после перезапуска хорошо»
        // (отчёты 1.8.3, Stable и Adaptive) лечится и там: у движка свежее состояние окон и соединений.
        bool own = settings.PresetName?.StartsWith("Zephyron ", StringComparison.OrdinalIgnoreCase) == true;

        if (!EngineControl.IsRunning || !(adaptive || own) || !settings.NeedsDesync
            || settings.Mode is OperatingMode.ProxyAll or OperatingMode.ProxyStrict || ThroughVpn())
        {
            _streak = 0;
            return;
        }

        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(40));

        var control = await BlockCheck.CheckAsync("ya.ru", null, cancel.Token).ConfigureAwait(false);

        if (!Opens(control))
        {
            _streak = 0;
            return;
        }

        // Свой видеосервер человека — один раз за сторожа: узел меняется редко, а redirector
        // отвечает и тогда, когда режут само видео.
        _videoNode ??= await GoogleVideoNode.FindAsync(cancel.Token).ConfigureAwait(false);

        // Узел, которому отказал наш же сторож узлов (0.0.0.0 в hosts), закрыт нами, а не провайдером:
        // плеер берёт другие. 22.11 у владельца на Adaptive такой узел четыре раза подряд
        // засчитывался отказом YouTube, и сторож сменил рабочий способ на три нерабочих.
        string[] probes = _videoNode is { } node && !VideoNodeGuard.Load().ContainsKey(node) ? [.. Probes, node] : Probes;

        var results = await Task.WhenAll(probes.Select(h => BlockCheck.CheckAsync(h, "YouTube", cancel.Token))).ConfigureAwait(false);

        // Страница открылась, а видео нет — для человека YouTube тоже не работает.
        if (results.All(Opens))
        {
            if (_switched)
            {
                // Десинк лежит, а YouTube открылся — значит, другим путём (VPN, напрямую), и заслуги способа
                // обхода тут нет (аудит 05.12: журнал хвалил способ, пока winws2 был мёртв).
                bool desyncUp = Zephyron.Supervisor.SupervisorState.Load(Zephyron.Supervisor.SupervisorState.DefaultPath)?.Services
                    .Any(s => s.Name == "winws2" && s.Health == Zephyron.Supervisor.ServiceHealth.Healthy) == true;

                Journal.Write("YouTube", !desyncUp
                    ? "YouTube открывается, но десинк сейчас не работает — видео идёт другим путём (через VPN или напрямую)."
                    : adaptive ? $"YouTube снова открывается — способ обхода {YouTubeRecipes.ReadFor(settings.PresetName) + 1}." : "YouTube снова открывается.");
            }

            // Рабочий способ помнится от последней удачи, а не от смены (отчёт 13.12).
            if (adaptive)
                YouTubeRecipes.Confirm(YouTubeRecipes.StatePathFor(settings.PresetName));

            _streak = 0;
            _blameNoted = null;
            _switched = false;
            _nodeRefreshed = false;
            return;
        }

        // Страница, картинки и redirector открываются, а свой узел видео провайдер закрыл по адресу:
        // способ обхода такое не лечит. Отчёт 11.12: сторож перебрал способы 2 → 4, видео так и не пошло,
        // а на четвёртом перестала открываться и сама страница. Узлу — отказ в hosts, плеер сразу
        // берёт другой; способ обхода не трогаем.
        if (results.Take(Probes.Length).All(Opens) && _videoNode is { } closedNode
            && results.Skip(Probes.Length).FirstOrDefault() is { Kind: BlockKind.TlsDpi, Cut: CutBy.Address } nodeReport)
        {
            _videoNode = null;
            _nodeRefreshed = false;
            _streak = 0;

            var address = nodeReport.Answered ?? nodeReport.Addresses.FirstOrDefault();

            if (settings.GuardVideoNodes && System.Net.IPAddress.TryParse(address, out var ip))
            {
                if (VideoNodeGuard.RefuseFiltered([(closedNode, ip)]).Count > 0)
                    Journal.Write("видео YouTube", $"узел {closedNode} провайдер закрыл по адресу — отключён, плеер возьмёт другой; способ обхода не меняю");
            }
            else if (_closedNoted != closedNode)
            {
                _closedNoted = closedNode;
                Journal.Write("видео YouTube", $"узел {closedNode} провайдер закрыл по адресу — способ обхода тут не поможет. "
                    + "Включите «YouTube: обходить узлы видео, которые не отвечают» в параметрах «Маршрутов» или пустите видео YouTube через VPN.");
            }

            return;
        }

        // Не открылся один узел, а страница и картинки — да: узел мог смениться или уйти под отказ.
        // Сначала узнаём свой узел заново, и засчитывается только отказ и нового.
        if (results.Take(Probes.Length).All(Opens) && !_nodeRefreshed)
        {
            _videoNode = null;
            _nodeRefreshed = true;
            return;
        }

        _nodeRefreshed = false;

        // Что на деле видит человек: страница с картинками и видео — свой узел, а без него redirector.
        // Отчёт 13.12: способ меняли из-за одного redirector («режут длинное приветствие»), когда и страница,
        // и свой узел видео открывались, — и рабочий способ уступал нерабочему.
        var page = results.Take(2).ToList();
        var video = results.Length > Probes.Length ? results[Probes.Length] : results[2];
        bool pageOk = page.All(Opens);

        if (pageOk && Opens(video))
        {
            _streak = 0;
            return;
        }

        // Способ обхода лечит только то, что режет DPI. Имя не разрешилось, туннель не дотянулся, порт закрыт —
        // смена способа тут лишь рвёт соединения (отчёт 13.12: «резолвер даёт нерабочий адрес» сменил способ 5 на 6).
        List<TargetReport> blamed = pageOk ? [video] : page.Where(r => !Opens(r)).ToList();

        if (!blamed.Any(Fixable))
        {
            _streak = 0;
            var why = string.Join("; ", blamed.Select(r => r.Describe()));

            if (_blameNoted != why)
            {
                _blameNoted = why;
                Journal.Write("YouTube", $"YouTube не открывается ({why}) — способ обхода тут ни при чём, не меняю.");
            }

            return;
        }

        _streak++;

        int round = YouTubeRecipes.Count(settings.PresetName);

        // Страница открывается, а видео нет — для этого и есть YouTube WS (малое окно всем узлам видео):
        // сначала его ступени, и только потом рецепт пресета.
        if (pageOk && NextWs(settings.YouTubeWs) is { } ws)
        {
            if (!Due(_streak, DateTime.UtcNow, _lastSwitch, Switches, round + YouTubeWs.Modes.Count))
                return;

            await ToWsAsync(settings, ws, video).ConfigureAwait(false);
            return;
        }

        if (!Due(_streak, DateTime.UtcNow, _lastSwitch, Switches, round))
        {
            if (adaptive && Exhausted(_streak, DateTime.UtcNow, _lastSwitch, Switches, round) && ZapretPaths.FindPreset(YouTubeRecipes.FallbackPreset) is not null)
                await ToStrongAsync(settings, results).ConfigureAwait(false);

            return;
        }

        if (!adaptive)
        {
            _lastSwitch = DateTime.UtcNow;
            Switches.Enqueue(_lastSwitch);
            _streak = 0;
            _switched = true;

            Journal.Write("YouTube", $"YouTube перестал открываться ({string.Join("; ", results.Select(r => r.Describe()))}) — "
                + "перезапускаю обход: у движка свежее состояние.");

            await RestartAsync("YouTube: перезапуск обхода").ConfigureAwait(false);
            return;
        }

        int now = YouTubeRecipes.ReadFor(settings.PresetName);
        int next = YouTubeRecipes.Next(now, settings.PresetName);
        YouTubeRecipes.Write(next, YouTubeRecipes.StatePathFor(settings.PresetName));

        _lastSwitch = DateTime.UtcNow;
        Switches.Enqueue(_lastSwitch);
        _streak = 0;
        _switched = true;

        Journal.Write("YouTube", $"YouTube перестал открываться ({string.Join("; ", results.Select(r => r.Describe()))}) — "
            + $"пробую другой способ обхода: {next + 1} из {round}.");

        await RestartAsync("YouTube: смена способа обхода").ConfigureAwait(false);
    }

    /// <summary>Отказ, который лечится способом обхода: DPI рвёт рукопожатие, поток или длинное приветствие.</summary>
    internal static bool Fixable(TargetReport report) =>
        report.Kind is BlockKind.TlsDpi or BlockKind.Stall or BlockKind.LongHello;

    /// <summary>Следующая ступень YouTube WS; <c>null</c> — уже последняя.</summary>
    internal static string? NextWs(string? current)
    {
        int at = -1;

        for (int i = 0; i < YouTubeWs.Modes.Count; i++)
        {
            if (string.Equals(YouTubeWs.Modes[i].Key, current, StringComparison.OrdinalIgnoreCase))
                at = i;
        }

        return at + 1 < YouTubeWs.Modes.Count ? YouTubeWs.Modes[at + 1].Key : null;
    }

    /// <summary>Откатывает глобальный YouTube WS, если сторож подтвердил зависание видеосегментов.</summary>
    internal static bool ShouldDisableWsAfterVideoStall(string? current, int refusedNodes) =>
        // Один-два узла могут быть устаревшими или уже помеченными защитой видео.
        // В этом случае она сама уберёт адрес, а глобальное отключение WS рвёт
        // рабочий способ на всей сети. Отключаем его только после подтверждения
        // массового отказа нескольких узлов.
        refusedNodes >= 3 && !string.IsNullOrWhiteSpace(current);

    /// <summary>
    /// Малое окно помогает рукопожатию, но может остановить выдачу старых записей и Live.
    /// После подтверждённого зависания узла возвращаем обычное окно и переподнимаем движки.
    /// </summary>
    internal static async Task DisableWsAfterVideoStallAsync(int refusedNodes)
    {
        if (DateTime.UtcNow - _lastWsFallback < Gap)
            return;

        var settings = AppSettings.Load(AppSettings.DefaultPath);

        if (settings.LoadFailed || !ShouldDisableWsAfterVideoStall(settings.YouTubeWs, refusedNodes)
            || !EngineControl.IsRunning)
            return;

        var mode = YouTubeWs.Find(settings.YouTubeWs)?.Title ?? settings.YouTubeWs!;
        (settings with { YouTubeWs = null }).Save(AppSettings.DefaultPath);
        _lastWsFallback = DateTime.UtcNow;

        Journal.Write("видео YouTube", $"видеосегменты зависают на узлах ({refusedNodes}) — отключаю YouTube WS «{mode}», возвращаю обычную скорость");
        await RestartAsync("YouTube: восстановление скорости видео").ConfigureAwait(false);
    }

    /// <summary>Включает следующую ступень YouTube WS — видно и выключается на «Десинке».</summary>
    private static async Task ToWsAsync(AppSettings settings, string ws, TargetReport video)
    {
        // Перечитать: проверка шла до полутора минут, и человек мог сменить настройки.
        var fresh = AppSettings.Load(AppSettings.DefaultPath);

        if (fresh.LoadFailed || fresh.YouTubeWs != settings.YouTubeWs)
            return;

        (fresh with { YouTubeWs = ws }).Save(AppSettings.DefaultPath);

        _lastSwitch = DateTime.UtcNow;
        Switches.Enqueue(_lastSwitch);
        _streak = 0;
        _switched = true;

        Journal.Write("YouTube", $"Страница YouTube открывается, а видео нет ({video.Describe()}) — включаю YouTube WS "
            + $"«{YouTubeWs.Find(ws)?.Title}». Выключить можно на вкладке «Десинк».");

        await RestartAsync("YouTube: YouTube WS").ConfigureAwait(false);
    }

    /// <summary>Пока шёл долгий опрос, пользователь мог нажать «Стоп» — против его воли не поднимаем.</summary>
    private static async Task RestartAsync(string reason)
    {
        if (App.Exiting || !EngineControl.IsRunning)
            return;

        var outcome = await EngineControl.RestartAsync(reason, CancellationToken.None).ConfigureAwait(false);

        if (!outcome.Ok)
            TrayIcon.Current?.Notify("Zephyron", outcome.Message, link: null);
    }

    /// <summary>
    /// Открылось ли для человека. «Наше приветствие TLS отвергнуто» (<see cref="BlockKind.Handshake"/>) —
    /// отказ нашей пробе, а не браузеру: по замеру того же вердикта браузерное приветствие принимают.
    /// </summary>
    /// <remarks>
    /// Отчёт 08.12 (Ростелеком, Zephyron Strict): 16 перезапусков обхода за сутки, и почти каждый — из-за
    /// одной такой пробы из четырёх («наше приветствие TLS отвергнуто; доступен; доступен; доступен»).
    /// Перезапуск рвёт все соединения, голос Discord в том числе, а YouTube и так работал.
    /// </remarks>
    internal static bool Opens(TargetReport report) => report.Kind is BlockKind.None or BlockKind.Handshake;

    /// <summary>Пора ли менять способ: два отказа подряд, пауза после прошлой смены и не больше круга за полчаса.</summary>
    /// <param name="round">Способов в круге; по умолчанию — рецептов Adaptive.</param>
    internal static bool Due(int streak, DateTime now, DateTime lastSwitch, Queue<DateTime> switches, int? round = null)
    {
        while (switches.Count > 0 && now - switches.Peek() > Window)
            switches.Dequeue();

        return streak >= 2 && now - lastSwitch >= Gap && switches.Count < (round ?? YouTubeRecipes.Recipes.Count);
    }

    /// <summary>
    /// Круг рецептов пройден, ни один не помог: провайдер строже, чем рассчитан Adaptive.
    /// </summary>
    internal static bool Exhausted(int streak, DateTime now, DateTime lastSwitch, Queue<DateTime> switches, int? round = null) =>
        streak >= 2 && now - lastSwitch >= Gap && switches.Count >= (round ?? YouTubeRecipes.Recipes.Count);

    /// <summary>
    /// Один раз за сторожа — на Zephyron Strict. Дальше сторож молчит (Applies у Strict ложно),
    /// так что качелей между пресетами нет; вернуть Adaptive можно на «Десинке».
    /// </summary>
    private static async Task ToStrongAsync(AppSettings settings, TargetReport[] results)
    {
        // Перечитать: проверка шла до полутора минут, и за это время человек мог сменить пресет,
        // маршрут или тему — запись старого снимка стёрла бы его правку.
        var fresh = AppSettings.Load(AppSettings.DefaultPath);

        if (fresh.LoadFailed || fresh.PresetName != settings.PresetName)
            return;

        (fresh with { PresetName = YouTubeRecipes.FallbackPreset }).Save(AppSettings.DefaultPath);
        _streak = 0;

        Journal.Write("YouTube", $"Ни один способ обхода в {settings.PresetName} не открыл YouTube ({string.Join("; ", results.Select(r => r.Describe()))}) — "
            + $"включаю пресет {YouTubeRecipes.FallbackPreset} для строгих провайдеров. Вернуть прежний можно на вкладке «Десинк».");

        await RestartAsync("YouTube: пресет для строгих провайдеров").ConfigureAwait(false);
    }

    /// <summary>Свой маршрут YouTube — через VPN: тогда способ десинка ни при чём.</summary>
    private static bool ThroughVpn()
    {
        try
        {
            return UserRulesFile.Load().Entries.Any(e => e.Enabled && !e.Off && e.Mode == RoutingMode.Proxy
                && e.Value.Replace('\\', '/').EndsWith("lists/youtube.txt", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception)
        {
            return false;
        }
    }
}
