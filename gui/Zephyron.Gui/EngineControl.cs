using System.Diagnostics;
using System.IO;
using Zephyron.Core;
using Zephyron.Supervisor;

namespace Zephyron.Gui;

/// <summary>Чем закончилось управление движками.</summary>
internal sealed record EngineOutcome(bool Ok, string Message);

/// <summary>
/// Запуск, остановка и перезапуск движков — одним путём для всего окна.
/// </summary>
/// <remarks>
/// Прежде это лежало в трёх местах: на «Обзоре», в «VPN» и в уведомлении
/// главного окна. Каждое звало консольную программу само, и когда сборка
/// конфига появилась перед запуском, добавить её пришлось бы во все три —
/// то есть однажды забыть в одном и получить движки со старым конфигом
/// ровно там, где настройку только что и меняли.
/// </remarks>
internal static class EngineControl
{
    /// <summary>
    /// По одной операции за раз (отчёт reaass, 01.10) — см. <see cref="EngineGate"/>.
    /// </summary>
    private static readonly EngineGate Gate = new();

    /// <summary>
    /// Супервизор, поднятый последним запуском окна.
    /// </summary>
    /// <remarks>
    /// Остановка находит его и тогда, когда он ещё не взял замок и не записал
    /// состояние: иначе выход посреди запуска оставлял его жить без окна.
    /// </remarks>
    private static int? _spawned;

    /// <summary>Жив ли супервизор — в том числе поднимающийся, ещё без файла состояния.</summary>
    public static bool IsRunning => SupervisorHost.IsRunning(_spawned);

    /// <summary>Процесс супервизора этого запуска движков: сменился — движки перезапускались.</summary>
    public static int? Supervisor => _spawned;

    private static int _starting;
    private static int _stopping;

    /// <summary>
    /// Движки поднимаются: идёт запуск или перезапуск, либо супервизор жив,
    /// а состояния ещё не написал.
    /// </summary>
    /// <remarks>
    /// «Главная» судила по файлу состояния, а он появляется, когда подняты
    /// все службы. Перезапуск из всплывающего сообщения шёл без неё, и всё
    /// это время на ней горело «Запустить»: 11.10 в 21:46 владелец нажал его
    /// через пять секунд после перезапуска — второй супервизор сменил первый,
    /// и движки поднимались заново.
    /// </remarks>
    /// <summary>
    /// Супервизор, поднятый окном, умер сам: ни остановки, ни запуска сейчас нет.
    /// </summary>
    public static bool Lost =>
        _spawned is not null
        && Volatile.Read(ref _stopping) == 0
        && Volatile.Read(ref _starting) == 0
        && !IsRunning;

    private static int _restarting;

    /// <summary>Идёт перезапуск: «Обзор» говорит «Перезапускается…», а не «Обход работает».</summary>
    public static bool Restarting => Volatile.Read(ref _restarting) > 0;

    public static bool Coming =>
        Volatile.Read(ref _stopping) == 0
        && (Volatile.Read(ref _starting) > 0 || IsRunning);

    /// <summary>Чей замок надзора видели в прошлый раз; <c>-1</c> — ещё не смотрели.</summary>
    private static int? _seenHolder = -1;

    /// <summary>
    /// Сменился надзор движков — пересогласовать прокси Telegram (зовёт трей раз в две секунды).
    /// </summary>
    /// <remarks>
    /// Движки поднимают и гасят не только из окна: автозапуск, ключи --start и --stop, второй
    /// экземпляр. Без этого окно не замечало чужого запуска и держало свой прокси, а надзор —
    /// свой: два процесса дрались за порт и перезапускали друг друга по кругу (замер 26.11).
    /// </remarks>
    public static void SyncTelegramProxyIfSupervisorChanged()
    {
        var holder = SupervisorLock.Holder();

        if (holder == _seenHolder)
            return;

        _seenHolder = holder;
        SyncTelegramProxy();
    }

    /// <summary>
    /// Применить выключатель прокси Telegram сразу. Пока движки работают, прокси держит их надзор,
    /// и новая настройка встаёт только с перезапуском: делаем его сами, а не просим человека —
    /// иначе кнопка показывала «выключено» при работающем прокси (30.11).
    /// </summary>
    /// <returns>Итог перезапуска; <c>null</c> — движки стоят, прокси держит окно.</returns>
    public static async Task<EngineOutcome?> ApplyTelegramProxyAsync(string who)
    {
        if (!IsRunning)
        {
            SyncTelegramProxy();
            return null;
        }

        var outcome = await RestartAsync(who, CancellationToken.None);
        SyncTelegramProxy();
        return outcome;
    }

    /// <summary>
    /// Поднять или погасить прокси Telegram, который окно держит без движков
    /// (<see cref="TgWsProxyKeeper"/>), — в пуле, не в потоке окна.
    /// </summary>
    /// <remarks>
    /// Зовётся при запуске окна, с выключателя вкладки и после каждого запуска
    /// и остановки движков: надзор, поднятый до включения настройки, держит свой
    /// прокси, и пока он жив, второй на тот же порт не встанет.
    /// </remarks>
    public static void SyncTelegramProxy() => _ = Task.Run(() =>
    {
        // Выход гасит движки той же остановкой — поднимать прокси посреди
        // выхода незачем: объект задания всё равно унесёт его с окном.
        if (App.Exiting)
            return;

        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);
            var state = SupervisorState.Load(SupervisorState.DefaultPath);

            bool enginesHoldIt = TgWsProxyKeeper.EnginesHoldIt(settings,
                starting: Volatile.Read(ref _starting) > 0,
                enginesUp: SupervisorHost.IsRunning(_spawned),
                state);

            TgWsProxyKeeper.Sync(settings, enginesHoldIt);
        }
        catch (Exception ex)
        {
            Journal.Write("TG Proxy", "без движков не поднялся: " + ex.GetBaseException().Message);
        }
    });

    /// <summary>
    /// Меняет закреплённый сервер на работающих движках без перезапуска (null — автоподбор).
    /// <c>false</c> — движки стоят или тега нет в запущенном конфиге: предложить перезапуск.
    /// Настройку (PreferredServer) вызывающий сохраняет сам.
    /// </summary>
    public static async Task<bool> SwitchExitAsync(string? tag)
    {
        try
        {
            bool ok = await VpnConnection.Shared.SwitchAsync(() => LiveExit.SwitchAsync(tag));
            Journal.Write("движки", ok ? $"сервер сменён на ходу: {tag ?? "авто"}" : $"живая смена на «{tag ?? "авто"}» невозможна");
            return ok;
        }
        catch (Exception ex)
        {
            Journal.Write("движки", "живая смена сервера не вышла: " + ex.GetBaseException().Message);
            return false;
        }
    }

    /// <summary>Сколько ждать, пока поднятый супервизор станет виден остальным.</summary>
    private static readonly TimeSpan RegisterLimit = TimeSpan.FromSeconds(15);

    /// <param name="who">
    /// Кто позвал — пишется в журнал. Обязательный: 22:16 25.09 поднялись два
    /// супервизора подряд, и по журналу не понять было, откуда второй — кнопка,
    /// трей, всплывающее сообщение или автозапуск (26.09).
    /// </param>
    public static async Task<EngineOutcome> StartAsync(string who, CancellationToken cancellationToken)
    {
        Journal.Write("движки", $"запуск — {who}");

        // Без прав драйвер перехвата и TUN не встанут, а супервизор крутил бы
        // повторы с «Access is denied» в обрезанной подсказке — скажем сразу.
        using (var identity = System.Security.Principal.WindowsIdentity.GetCurrent())
        {
            if (!new System.Security.Principal.WindowsPrincipal(identity)
                    .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
            {
                Journal.Write("движки", $"запуск — {who}: окно без прав администратора");
                return new EngineOutcome(false,
                    "Окно запущено без прав администратора — движкам они нужны. Закройте Zephyron и откройте снова, согласившись на запрос Windows.");
            }
        }

        Interlocked.Increment(ref _starting);

        try
        {
            using var turn = await Gate.StartAsync(cancellationToken);

            // Пока ждали очереди, движки поднял другой запуск: второй супервизор
            // сменил бы первый, погасив только что поднятые движки, — а человек
            // просто нажал кнопку, пока первый ждал подписку.
            if (turn.Superseded && SupervisorHost.IsRunning(_spawned))
            {
                Journal.Write("движки", $"запуск — {who}: движки уже поднимает запуск перед ним, второй не нужен");
                return new EngineOutcome(true, "Движки уже поднимаются.");
            }

            return await StartTurnAsync(who, turn.Token, cancellationToken);
        }
        finally
        {
            Interlocked.Decrement(ref _starting);
        }
    }

    /// <summary>Сам запуск — внутри своей очереди.</summary>
    private static async Task<EngineOutcome> StartTurnAsync(string who, CancellationToken turn, CancellationToken caller)
    {
        try
        {
            // В пуле, а не в потоке окна. Разбор правил идёт дважды (конфиг
            // и списки десинка), по 43–143 мс, исключения десинка — 31–60 мс,
            // и после ответа подписки продолжение возвращалось в поток окна
            // вместе со сборкой конфига (замер 01.10). Сторож подвисаний
            // писал в миг «Запустить» «поток окна был занят 400 мс» при
            // стольких же мс процессора.
            var outcome = await Task.Run(() => StartCoreAsync(turn), turn);
            SyncTelegramProxy();
            return outcome;
        }
        catch (OperationCanceledException) when (!caller.IsCancellationRequested)
        {
            Journal.Write("движки", $"запуск — {who}: отменён остановкой");
            SyncTelegramProxy(); // запуск успел погасить прокси окна (StartCoreAsync) — вернуть, раз движков нет
            return new EngineOutcome(false, "Запуск отменён: движки остановили.");
        }
    }

    private static async Task<EngineOutcome> StartCoreAsync(CancellationToken cancellationToken)
    {
        // Пути движков относительные: рабочую папку мог увести кто угодно в процессе
        // (журнал 23.11, 15:25: «sing-box.exe не найден в engines/» при целой установке).
        InstallRoot.MoveTo();

        var settings = AppSettings.Load(AppSettings.DefaultPath);

        // Файл занят/не читается — это Fresh, а не выбор человека: по нему собрался бы WARP-конфиг поверх runtime/singbox.json.
        if (settings.LoadFailed)
            return new EngineOutcome(false, "Не удалось прочитать настройки (файл занят или повреждён). Запуск отменён, чтобы не затереть конфиг. Повторите через минуту.");

        var note = string.Empty;
        var stage = System.Diagnostics.Stopwatch.StartNew();
        var stages = new List<string>();

        void Took(string what)
        {
            stages.Add($"{what} {stage.Elapsed.TotalSeconds:0.0} с");
            stage.Restart();
        }

        // Конфиг собирается при каждом запуске: иначе смена сервера, правки
        // маршрутов и переключение режима показываются новыми, а до туннеля
        // не доходят.
        if (settings.NeedsProxy)
        {
            var built = await TunnelConfig.BuildAsync(settings, cancellationToken);

            if (built.Warning is not null) note += built.Warning + " ";
            if (!built.Ok)
            {
                // Прежний конфиг — не повод не запуститься: он мог просто
                // устареть, а обход по старому лучше, чем никакого.
                if (!File.Exists(settings.ProxyConfigPath))
                    return new EngineOutcome(false, built.Message);

                note = built.Message + " Запускаю с ранее собранным конфигом. ";
            }

            Took("конфиг туннеля");
        }

        // При одном десинке и DNS «через туннель» — движок только ради DNS
        // (AppSettings.NeedsDnsEngine). Не собрался — десинк поднимается без
        // него, как до 03.10: хуже задуманного, но не хуже прежнего.
        bool dnsEngine = false;

        // «Авто» при одном десинке: обычный DNS оператора проверяется до запуска,
        // и если он прячет блокируемые имена — запросы забирает движок по DoH.
        bool poisoned = !settings.NeedsDnsEngine && !settings.NeedsProxy && settings.NeedsDesync
            && !settings.UseRouterDns && settings.DnsVia == DnsRoute.Auto
            && await Task.Run(() => Zephyron.Core.Diagnostics.SystemDnsCheck.Poisoned(), cancellationToken);

        if (stage.Elapsed > TimeSpan.FromMilliseconds(50))
            Took("проверка DNS");

        if (poisoned)
        {
            Journal.Write("DNS", "DNS оператора не находит блокируемые имена (YouTube и др.) — запросы Windows отдаю движку по DoH.");
            note += "DNS оператора подменяет имена — включён DNS через движок. ";
        }

        if (settings.NeedsDnsEngine || poisoned)
        {
            var built = TunnelConfig.BuildDnsOnly(settings);
            dnsEngine = built.Ok;
            if (built.Warning is not null) note += built.Warning + " ";

            if (!built.Ok)
                note += built.Message + " ";
        }

        // Списки десинка — при каждом его запуске, с туннелем или без.
        // Прежде они писались одной сборкой туннеля, и с выключенным
        // туннелем winws2 брал вчерашние (issue #1).
        if (settings.NeedsDesync)
        {
            var lists = TunnelConfig.WriteDesyncLists(settings);

            if (!lists.Ok)
                note += lists.Message + " ";

            Took("списки десинка");
        }

        Journal.Write("движки", "подготовка: " + string.Join(", ", stages));

        var exe = Environment.ProcessPath;

        if (exe is null)
            return new EngineOutcome(false, "Не удалось определить путь к программе.");

        // Последняя точка, где запуск ещё можно отменить: дальше супервизор
        // поднят, и снимать его будет уже остановка.
        cancellationToken.ThrowIfCancellationRequested();

        // Прокси берёт надзор (BuildArguments) — порт окно отпускает до него:
        // надзор при старте снял бы прокси окна как сироту, а то поднимало бы его снова.
        if (settings.TelegramProxy)
            TgWsProxyKeeper.Stop();

        int spawned;

        try
        {
            // Та же программа с ключом супервизора, а не консольная рядом:
            // окно обязано работать и там, где её нет вовсе. Без повышения —
            // окно и так запущено от администратора, а движкам нужны
            // именно его права.
            using var started = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = SupervisorHost.BuildArguments(settings, dnsEngine),
                WorkingDirectory = Directory.GetCurrentDirectory(),
                UseShellExecute = false,
                CreateNoWindow = true,
            });

            if (started is null)
                return new EngineOutcome(false, "Не удалось запустить: процесс не создан.");

            spawned = started.Id;
        }
        catch (Exception ex)
        {
            return new EngineOutcome(false, "Не удалось запустить: " + ex.GetBaseException().Message);
        }

        _spawned = spawned;
        Gate.Started();

        // Очередь отпускается, когда супервизор виден остальным: запуск или
        // остановка следом должны его найти. Остановка, пришедшая раньше,
        // ожидание прерывает — снимет она его по номеру.
        try
        {
            // Супервизор, умерший не зарегистрировавшись, движков не поднимет:
            // успех здесь оставил бы «Движки поднимаются» без движков.
            if (!await SupervisorHost.WaitRegisteredAsync(spawned, RegisterLimit, cancellationToken)
                && !SupervisorHost.IsRunning(spawned))
            {
                _spawned = null;
                return new EngineOutcome(false, "Не удалось запустить: супервизор завершился сразу после старта. Причина — в журнале.");
            }
        }
        catch (OperationCanceledException)
        {
        }

        return new EngineOutcome(true, note + "Движки поднимаются.");
    }

    /// <remarks>
    /// Запуски, попросившие очереди раньше, отменяются (<see cref="EngineGate"/>):
    /// «Выход» посреди перезапуска гасил прежний супервизор, а запуск,
    /// дождавшись подписки, поднимал новый уже после выхода.
    /// </remarks>
    public static async Task<string> StopAsync(string who, CancellationToken cancellationToken)
    {
        Journal.Write("движки", $"остановка — {who}");
        Interlocked.Increment(ref _stopping);

        try
        {
            using var turn = await Gate.StopAsync(cancellationToken);

            var result = await SupervisorHost.StopAsync(cancellationToken, _spawned);

            // Пережил остановку — помнить его: иначе окно сочло бы движки выключенными.
            if (!SupervisorHost.IsRunning(_spawned))
                _spawned = null;

            // Остановленный надзор мог держать прокси — теперь его место свободно.
            SyncTelegramProxy();
            return result;
        }
        finally
        {
            Interlocked.Decrement(ref _stopping);
        }
    }

    /// <summary>
    /// Кнопка обхода: движки идут — остановить, стоят — запустить. Одно место для трея,
    /// бокового меню и Ctrl+Enter.
    /// </summary>
    /// <remarks>
    /// Остановка, не выгрузившая драйвер перехвата, — <c>Ok: false</c> с пояснением:
    /// файлы движка заняты, и обновление или удаление упрутся в них.
    /// </remarks>
    public static async Task<EngineOutcome> ToggleAsync(string who, CancellationToken cancellationToken)
    {
        // Запуск ещё идёт (супервизор не поднят, IsRunning ложно) — нажатие значит «выключить»,
        // а не второй запуск: прежде кнопка писала «Выключаю…», а движки всё равно поднимались.
        if (!IsRunning && !Coming)
            return await StartAsync(who, cancellationToken);

        var result = await StopAsync(who, cancellationToken);

        return new EngineOutcome(
            !result.Contains("не выгружен", StringComparison.Ordinal) && !result.StartsWith(SupervisorHost.NotStopped, StringComparison.Ordinal),
            result);
    }

    /// <summary>
    /// Режим работы: записать его и сразу применить — перезапуском, а остановленные движки поднять.
    /// Тот же режим или недоступный — ничего не трогает (<c>Ok: true</c>, сообщение пустое).
    /// </summary>
    public static async Task<EngineOutcome> ChooseModeAsync(Zephyron.Core.Rules.WorkMode mode, string who, CancellationToken cancellationToken)
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        if (Zephyron.Core.Rules.WorkModes.Of(settings.Engines) == mode
            || !Zephyron.Core.Rules.WorkModes.CanChoose(settings, mode))
            return new EngineOutcome(true, string.Empty);

        Zephyron.Core.Rules.WorkModes.Choose(settings, mode).Save(AppSettings.DefaultPath);

        who = $"{who}: режим «{Zephyron.Core.Rules.WorkModes.Name(mode)}»";

        return IsRunning
            ? await RestartAsync(who, cancellationToken)
            : await StartAsync(who, cancellationToken);
    }

    public static async Task<EngineOutcome> RestartAsync(string who, CancellationToken cancellationToken)
    {
        Journal.Write("движки", $"перезапуск — {who}");
        Interlocked.Increment(ref _starting);
        Interlocked.Increment(ref _restarting);

        try
        {
            return await RestartTurnAsync(who, cancellationToken);
        }
        finally
        {
            Interlocked.Decrement(ref _restarting);
            Interlocked.Decrement(ref _starting);
        }
    }

    private static async Task<EngineOutcome> RestartTurnAsync(string who, CancellationToken cancellationToken)
    {
        using var turn = await Gate.RestartAsync(cancellationToken);

        try
        {
            await SupervisorHost.StopAsync(cancellationToken, _spawned, unloadDriver: false);
            _spawned = null;

            // Пауза, а не гонка: супервизор освобождает TUN и снимает фильтр
            // не мгновенно, и запуск, начатый сразу, наткнулся бы на ещё живой
            // адаптер — sing-box падает с «Cannot create a file when that file
            // already exists» и не поднимается ни разу из трёх попыток.
            await Task.Delay(TimeSpan.FromSeconds(3), turn.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Journal.Write("движки", $"перезапуск — {who}: отменён остановкой");
            return new EngineOutcome(false, "Перезапуск отменён: движки остановили.");
        }

        Journal.Write("движки", $"запуск — {who}");
        return await StartTurnAsync(who, turn.Token, cancellationToken);
    }
}
