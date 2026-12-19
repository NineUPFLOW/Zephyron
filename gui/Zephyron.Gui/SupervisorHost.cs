using System.Diagnostics;
using System.IO;
using Zephyron.Core;
using Zephyron.Proxy;
using Zephyron.Subscriptions;
using Zephyron.Supervisor;
using Zephyron.Zapret;

namespace Zephyron.Gui;

/// <summary>
/// Супервизор внутри самого окна.
/// </summary>
/// <remarks>
/// <para>
/// Окно поднимает движки, перезапуская само себя с ключом
/// <see cref="Switch"/>, а не отдельной консольной программой. Отдельный
/// процесс всё равно нужен — супервизор обязан пережить закрытие окна, —
/// меняется лишь то, чей это процесс. Взамен в дистрибутиве остаётся один
/// исполняемый файл: два файла рядом, из которых правильный для двойного
/// щелчка менее очевиден, — выбор, который никто не должен делать.
/// </para>
/// <para>
/// Консольная копия этой логики ушла вместе с консолью 23.09; эта —
/// единственная.
/// </para>
/// </remarks>
internal static class SupervisorHost
{
    /// <summary>Ключ, по которому окно узнаёт себя в роли супервизора.</summary>
    public const string Switch = "--supervisor";

    /// <summary>
    /// Ключ остановки без окна.
    /// </summary>
    /// <remarks>
    /// Нужен скрипту удаления: тот обязан погасить движки перед тем, как
    /// стирать папку, а открывать ради этого окно и просить человека нажать
    /// кнопку — не то, чего ждут от удаления.
    /// </remarks>
    public const string StopSwitch = "--stop";

    /// <summary>
    /// Разобранная командная строка супервизора.
    /// </summary>
    /// <remarks>
    /// Видна тестам, а не наружу. Между <see cref="BuildArguments"/>
    /// и <see cref="Parse"/> лежит шов, где строку расщепляет система,
    /// и проверять надо ровно то, что этот шов переживает.
    /// </remarks>
    /// <summary>Ключ: движок туннеля поднимается только ради DNS (<see cref="DnsEngine"/>).</summary>
    public const string DnsOnlySwitch = "--dns-only";

    internal sealed record Options
    {
        public bool NoProxy { get; init; }

        /// <summary>Движок без выхода, только ради DNS — см. <see cref="DnsOnlySwitch"/>.</summary>
        public bool DnsOnly { get; init; }

        public string ProxyConfig { get; init; } = Path.Combine("runtime", "singbox.json");

        public string? Preset { get; init; }

        public bool VerifyTraffic { get; init; }

        /// <summary>DNS «авто» — путь резолвера ставит надзор (SingBoxService).</summary>
        public bool DnsViaAuto { get; init; }

        /// <summary>Поднять прокси Telegram (<see cref="TgWsProxyService"/>).</summary>
        public bool TelegramProxy { get; init; }

        /// <summary>Ключ режима dnscrypt-proxy (<see cref="DnsCrypt.Key"/>); <c>null</c> — не нужен.</summary>
        public string? DnsCrypt { get; init; }

        public string? LogPath { get; init; }
    }

    /// <summary>Ключ: поднять прокси Telegram. Порт и секрет надзор берёт из настроек.</summary>
    /// <remarks>
    /// Секрет в командную строку надзора не идёт: её пишут журналы и показывает
    /// диспетчер задач. Надзор читает его из config\zephyron.json сам —
    /// рабочая папка у него корень установки.
    /// </remarks>
    public const string TelegramProxySwitch = "--telegram-proxy";

    /// <summary>
    /// Собирает командную строку для себя же.
    /// </summary>
    /// <remarks>
    /// Имена ключей те же, что у консоли, намеренно: журнал супервизора
    /// читают рядом с консольным, и расхождение в словах стоило бы лишнего
    /// вопроса при первом же разборе.
    /// </remarks>
    /// <param name="dnsEngine">
    /// Поднять движок только ради DNS (<see cref="AppSettings.NeedsDnsEngine"/>);
    /// <c>null</c> — по настройке. Окно передаёт, собрался ли его конфиг:
    /// не собрался — движок не поднимается.
    /// </param>
    public static string BuildArguments(AppSettings settings, bool? dnsEngine = null)
    {
        var arguments = Switch;

        if (settings.LogsEnabled)
            arguments += $" --log \"{Path.GetFullPath(Path.Combine("runtime", "supervisor.log"))}\"";

        if (settings.NeedsProxy)
            arguments += $" --proxy-config \"{Path.GetFullPath(settings.ProxyConfigPath)}\"";
        else if (dnsEngine ?? settings.NeedsDnsEngine)
            arguments += $" --proxy-config \"{Path.GetFullPath(settings.ProxyConfigPath)}\" {DnsOnlySwitch}";
        else
            arguments += " --no-proxy";

        if (settings.NeedsDesync)
            arguments += $" --preset \"{settings.PresetName}\"";

        if (settings.DnsCryptActive is { } crypt)
            arguments += $" --dnscrypt {Zephyron.Core.DnsCrypt.Key(crypt)}";

        if (settings.NeedsProxy && !settings.UseRouterDns && settings.DnsCryptActive is null && settings.DnsVia == DnsRoute.Auto)
            arguments += " --dns-via-auto";

        if (settings.VerifyTraffic)
            arguments += " --verify-traffic";

        // Прокси — у надзора и при «всегда» (TelegramProxyAlways): окно держит
        // его лишь без движков, а с окном, закрытым «движки оставить», прокси
        // из его объекта задания уходил (26.11). Порт окно отпускает до запуска
        // (EngineControl.StartCoreAsync, TgWsProxyKeeper.EnginesHoldIt).
        if (settings.TelegramProxy)
            arguments += " " + TelegramProxySwitch;

        return arguments;
    }

    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        var options = Parse(args);
        var prepare = System.Diagnostics.Stopwatch.StartNew();

        // Весь вывод уходит в файл: у окна консоли нет, и писать ему некуда.
        // Окно «Журнал» (из «Диагностики») показывает этот файл отдельным пунктом.
        SharedLogWriter? log = null;

        if (!string.IsNullOrWhiteSpace(options.LogPath))
        {
            log = SharedLogWriter.TryOpen(options.LogPath);

            if (log is not null)
            {
                Console.SetOut(log);
                Console.SetError(log);
            }
        }

        try
        {
            var statePath = SupervisorState.DefaultPath;
            var existing = SupervisorState.Load(statePath);
            bool tookOver = false;

            // Живой супервизор — не повод отказаться, а повод его сменить.
            //
            // Прежде здесь стоял отказ с кодом 2. У консоли это читалось:
            // человек видел строку и понимал, что делать. У окна консоли нет,
            // сообщение уходило в журнал, и снаружи выглядело так, будто
            // «Запустить» не работает вовсе — та самая жалоба про кнопку.
            //
            // Снимаем именно СУПЕРВИЗОР, а не его движки. Он погасит их сам,
            // своим же порядком: движки включены в объект задания и уходят
            // вместе с ним. Убивать чужие движки напрямую мы однажды уже
            // пробовали, и это гасило исправный sing-box — см. ниже.
            if (existing is not null && SupervisorLock.IsOurs(existing.SupervisorProcessId))
            {
                Console.WriteLine(
                    $"Перенимаю у супервизора PID {existing.SupervisorProcessId}: "
                    + "двум сразу нельзя, они дерутся за TUN и WinDivert.");

                await StopAsync(CancellationToken.None);
                tookOver = true;

                // Ждём, пока он вправду уйдёт: стартовать поверх умирающего
                // значит получить обоих сразу, чего мы и избегаем.
                for (int i = 0; i < 20 && SupervisorState.Load(statePath) is { } left && SupervisorLock.IsOurs(left.SupervisorProcessId); i++)
                    await Task.Delay(250, CancellationToken.None);

                existing = SupervisorState.Load(statePath);
            }

            // Состояние от убитого процесса мешает: чистим, раз владелец мёртв.
            if (existing is not null)
                SupervisorState.Clear(statePath);

            // Замок — на всю жизнь супервизора (SupervisorLock). Файл состояния
            // появляется, лишь когда движки подняты, и супервизор, стартовавший
            // секундой раньше, по нему не виден; замок он берёт первым делом.
            using var held = await TakeLockAsync(tookOver);

            if (held is null)
            {
                Console.Error.WriteLine("Прежний супервизор не уступил замок за 15 с — второй не запускаю.");
                return 2;
            }

            var services = new List<SupervisedService>();

            // Десинк — первым: надзор поднимает службы по порядку и ждёт
            // готовности каждой, а готов winws2, когда начал перехват
            // (WinwsService.Ready). Всё, что туннель откроет следом, — уже
            // под десинком. Прежде sing-box шёл первым, и первое соединение
            // WARP уходило мимо десинка и замерзало (01.10).
            var stage = System.Diagnostics.Stopwatch.StartNew();
            AddWinws(options, services);
            var desyncTime = stage.Elapsed;

            // dnscrypt-proxy — раньше sing-box: тот с первого запроса спросит 127.0.0.1.
            if (!options.NoProxy && Zephyron.Core.DnsCrypt.Parse(options.DnsCrypt) is { } cryptMode)
                services.Add(new DnsCryptService(
                    Zephyron.Core.DnsCrypt.Executable(), cryptMode,
                    Zephyron.Core.DnsCrypt.ShippedDirectory(), Zephyron.Core.DnsCrypt.RuntimeDirectory)
                {
                    OutputLogPath = Path.Combine("runtime", "dnscrypt-proxy.log"),
                });

            stage.Restart();

            if (!options.NoProxy && !TryAddSingBox(options, services))
                return 2;

            var tunnelTime = stage.Elapsed;

            // Прокси Telegram — последним: его соединения к Telegram и доменам
            // за Cloudflare идут по правилам, и десинку с туннелем лучше
            // уже стоять. Не поднялся — это не повод не поднимать остальное.
            if (options.TelegramProxy)
                AddTelegramProxy(services);

            if (services.Count == 0)
            {
                Console.Error.WriteLine("Нечего запускать.");
                return 2;
            }

            // Осиротевшие движки от прошлых запусков ломают старт неочевидно:
            // старый sing-box держит TUN-адаптер, старый winws2 — WinDivert.
            //
            // Раньше мы тут отказывались стартовать и предлагали человеку
            // снять их самому. Причина была уважительная: однажды мы убивали
            // движки не глядя и погасили исправный sing-box, которым владел
            // живой супервизор. Но отказ лечил это слишком широко — у окна
            // консоли нет, и «остановите их и повторите» не читал никто:
            // движки просто не поднимались.
            //
            // Теперь узкое лекарство. Живого супервизора мы уже сменили выше,
            // по-хорошему, и он забрал свои движки с собой. Всё, что дожило
            // до этой строки, не принадлежит никому: владельца нет, а TUN
            // и WinDivert они держат. Такое снимаем — иначе не поднимется
            // ничего, и человек опять останется с кнопкой, которая не работает.
            // Сколько ушло до запуска движков — по стадиям: долгий старт виден в отчёте,
            // а не угадывается (владелец 22.11: «запуск 13–15 секунд»).
            Console.WriteLine($"Подготовка движков: {prepare.Elapsed.TotalSeconds:0.0} с "
                + $"(десинк {desyncTime.TotalSeconds:0.0} с, туннель {tunnelTime.TotalSeconds:0.0} с).");

            var orphans = ProcessSupervisor.FindOrphans(services);

            if (orphans.Count > 0)
            {
                Console.WriteLine($"Движки от прошлого запуска без хозяина: {orphans.Count}, снимаю");

                foreach (var orphan in orphans)
                {
                    try
                    {
                        Console.WriteLine($"  {orphan.ProcessName} (PID {orphan.Id})");
                        orphan.Kill(entireProcessTree: true);
                        orphan.WaitForExit(5000);
                    }
                    catch (Exception ex)
                    {
                        // Мог уйти сам между поиском и снятием — обычное дело.
                        // А мог и не даться: тогда движок не поднимется,
                        // и супервизор скажет об этом своим порядком.
                        Console.WriteLine($"  не снялся: {ex.GetBaseException().Message}");
                    }
                    finally
                    {
                        orphan.Dispose();
                    }
                }

                // Драйверу нужно мгновение, чтобы отпустить фильтр.
                await Task.Delay(TimeSpan.FromSeconds(1), CancellationToken.None);
            }

            var supervisor = new ProcessSupervisor(services, new SupervisorOptions
            {
                StatePath = statePath,
            })
            {
                // Вывод уже уходит в тот же журнал — второй раз писать ту же строку незачем
                // (каждое событие в отчётах стояло дважды).
                OnEvent = log is null ? Console.WriteLine : null,
            };

            // Отпечаток настроек, с которыми движки поднимаются (в любом режиме): по нему
            // окно решает, ждать ли перезапуска после правок (EngineInputs).
            EngineInputs.Record();

            Console.WriteLine(
                $"Служб под присмотром: {services.Count} " +
                $"({string.Join(", ", services.Select(s => s.Name))})");

            // Kill switch — на всю жизнь надзора: фильтры уходят вместе с ним.
            using var killSwitch = OpenKillSwitch(options);

            await supervisor.RunAsync(cancellationToken);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Супервизор сорвался: " + ex);
            return 1;
        }
        finally
        {
            log?.Dispose();
        }
    }

    /// <summary>
    /// Берёт замок супервизора, снимая прежнего держателя.
    /// </summary>
    /// <remarks>
    /// Держатель снимается так же, как остановкой, — целиком, с движками.
    /// После снятия — те же три секунды, что у перезапуска (EngineControl):
    /// TUN освобождается не мгновенно, и sing-box, начатый сразу, падает
    /// с «Cannot create a file when that file already exists».
    /// </remarks>
    /// <param name="removed">Прежний уже снят — по файлу состояния.</param>
    private static async Task<SupervisorLock?> TakeLockAsync(bool removed)
    {

        for (int attempt = 0; attempt < 60; attempt++)
        {
            if (SupervisorLock.TryAcquire() is { } held)
            {
                if (removed)
                    await Task.Delay(TimeSpan.FromSeconds(3), CancellationToken.None);

                return held;
            }

            if (SupervisorLock.Holder() is { } holder && SupervisorLock.IsOurs(holder))
            {
                Console.WriteLine($"Перенимаю у супервизора PID {holder}: двум сразу нельзя, они дерутся за TUN и WinDivert.");
                await KillAsync(holder, CancellationToken.None);
                removed = true;
                continue;
            }

            // Замок в руках у того, кто в этот миг проверяет, свободен ли он, —
            // окно спрашивает об этом при запуске. Отпустит через мгновение.
            await Task.Delay(250, CancellationToken.None);
        }

        return null;
    }

    /// <summary>
    /// Жив ли супервизор — по файлу состояния, по замку и по запущенному окном процессу.
    /// </summary>
    public static bool IsRunning(int? spawned = null) =>
        Supervisors(spawned).Count > 0;

    /// <summary>
    /// Ждёт, пока запущенный супервизор возьмёт замок, — не дольше срока.
    /// </summary>
    /// <remarks>
    /// Запуск окна считается законченным, когда супервизор виден остальным:
    /// остановка, пришедшая следом, иначе не нашла бы его и сказала бы
    /// «не запущен» — так в отчёте reaass и остался жить супервизор без окна.
    /// </remarks>
    public static async Task<bool> WaitRegisteredAsync(int processId, TimeSpan limit, CancellationToken cancellationToken)
    {
        var until = DateTime.UtcNow + limit;

        while (DateTime.UtcNow < until)
        {
            if (SupervisorLock.Holder() == processId)
                return true;

            if (!SupervisorLock.IsOurs(processId))
                return false;

            await Task.Delay(100, cancellationToken);
        }

        return false;
    }

    /// <summary>
    /// Гасит супервизор вместе со службами.
    /// </summary>
    /// <remarks>
    /// <para>
    /// По файлу состояния и замку, а не по имени процесса: имя теперь то же
    /// самое, что у окна, и поиск по нему закрыл бы и само окно.
    /// </para>
    /// <para>
    /// Замок и номер, запущенный окном (<paramref name="spawned"/>), — с 01.10:
    /// файл состояния пишется, только когда движки подняты, и остановка
    /// посреди подъёма его не находила.
    /// </para>
    /// </remarks>
    public static async Task<string> StopAsync(CancellationToken cancellationToken, int? spawned = null, bool unloadDriver = true)
    {
        var statePath = SupervisorState.DefaultPath;
        var targets = Supervisors(spawned);

        foreach (var target in targets)
            await KillAsync(target, cancellationToken);

        // Пережил и просьбу, и Kill (защищённый процесс, отказ в доступе) — так и сказать, а не
        // «Остановлено» с очищенным файлом состояния: окно показало бы «выключено» при живых движках.
        if (Supervisors(spawned) is { Count: > 0 } left)
            return $"{NotStopped} (процесс №{string.Join(", №", left)}). Закройте Zephyron и откройте снова или перезагрузите компьютер.";

        SupervisorState.Clear(statePath);

        // На перезапуске драйвер не выгружается: через секунды его снова откроет новый winws2,
        // а служба, удалённая посреди этого, отвечает 1058 и роняет подъём захвата.
        if (!unloadDriver)
            return targets.Count == 0 ? "Супервизор не запущен." : "Остановлено.";

        // Драйвер выгружается и без супервизора: WinDivert от прошлого
        // запуска может держать файл до перезагрузки. Замер 23.09: движки
        // опущены, служба Monkey — RUNNING. Без этого папку программы нельзя
        // было удалить до перезагрузки (жалоба 23.09).
        var driver = await WinDivertDriver.TryUnloadAsync(cancellationToken);

        return (targets.Count == 0 ? "Супервизор не запущен. " : "Остановлено. ") + driver;
    }

    /// <summary>Начало ответа <see cref="StopAsync"/>, когда супервизор пережил остановку.</summary>
    public const string NotStopped = "Движки не остановились";

    /// <summary>Живые супервизоры: из файла состояния, из замка, запущенный окном.</summary>
    private static List<int> Supervisors(int? spawned)
    {
        var found = new List<int>();

        if (SupervisorState.Load(SupervisorState.DefaultPath) is { } state && state.IsSupervisorAlive())
            found.Add(state.SupervisorProcessId);

        if (SupervisorLock.Holder() is { } holder)
            found.Add(holder);

        if (spawned is { } own)
            found.Add(own);

        return found.Distinct().Where(SupervisorLock.IsOurs).ToList();
    }

    private static async Task KillAsync(int processId, CancellationToken cancellationToken)
    {
        try
        {
            using var process = Process.GetProcessById(processId);

            // Сперва по-хорошему: супервизор гасит службы сам, sing-box — штатно,
            // с файлом кэша (SupervisorStop). Срок — с запасом на три секунды
            // sing-box и остановку остальных.
            if (SupervisorStop.Ask(processId))
            {
                try
                {
                    await process.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(8), cancellationToken);
                    return;
                }
                catch (TimeoutException)
                {
                }
            }

            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        }
        catch (Exception)
        {
            // Мог завершиться сам между проверкой и вызовом.
        }
    }

    /// <summary>
    /// Kill switch — только в режиме «Туннель» и только включённый: в «Гибриде»
    /// и «Десинке» мимо туннеля и должно идти почти всё.
    /// </summary>
    private static KillSwitch? OpenKillSwitch(Options options)
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        if (!settings.KillSwitch || options.NoProxy || options.DnsOnly || !settings.NeedsProxy || !settings.Engines.TunnelTakesAll)
            return null;

        // Чужой обход на WinDivert переотправляет пакеты от имени ядра («System»),
        // и фильтр закрыл бы ими сам туннель — а с ним весь интернет (замер 28.10).
        // В «Туннеле» свой winws2 не запускается, значит любой найденный — чужой.
        var foreign = Core.Diagnostics.OtherBypassScan.Find(new HashSet<int>()).Where(b => b.Running).ToList();

        if (foreign.Count > 0)
        {
            Console.WriteLine("Kill switch не включён: рядом работает "
                + string.Join(", ", foreign.Select(b => $"{b.Name} ({b.Where})"))
                + " — его пакеты фильтр принял бы за чужие и закрыл бы туннель. Остановите его и перезапустите движки.");
            return null;
        }

        // Под хостом dotnet.exe разрешение «своей программе» открыло бы выход всем программам .NET.
        var own = Environment.ProcessPath is { } path
            && !Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? path : null;
        // Помощники Tor/Psiphon запускаются самим aether и тоже ходят наружу:
        // без них фильтр закрыл бы мосты и Psiphon, и WARP через них не поднялся бы.
        var allowed = new[] { Engines.FindSingBox(), Engines.FindAether(), own,
                Engines.FindPsiphon(), Engines.FindLyrebird() }
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var opened = KillSwitch.Open(allowed, out var problem);

        Console.WriteLine(opened is null
            ? $"Kill switch не включился: {problem}. Трафик мимо туннеля не закрыт."
            : $"Kill switch: мимо туннеля выходят только {string.Join(", ", allowed.Select(Path.GetFileName))} и локальная сеть.");

        return opened;
    }

    private static bool TryAddSingBox(Options options, List<SupervisedService> services)
    {
        var singBox = Engines.FindSingBox();

        if (singBox is null)
        {
            Console.Error.WriteLine("sing-box.exe не найден в engines/.");
            return false;
        }

        if (!File.Exists(options.ProxyConfig))
        {
            Console.Error.WriteLine($"Конфиг прокси не найден: {options.ProxyConfig}");
            return false;
        }

        // Порты — из собранного конфига: при занятых по умолчанию сборка взяла другие (EnginePorts).
        var ports = EnginePorts.Current(options.ProxyConfig);

        // Только ради DNS: выхода нет, так что ни проверки трафика, ни обхода,
        // ни сторожа выхода — им нечего мерить (DnsEngine).
        if (options.DnsOnly)
        {
            Console.WriteLine("Движок туннеля — только ради DNS: запросы Windows к её резолверам уходят на DoH, выхода VPN нет.");

            services.Add(new SingBoxService(
                singBox, options.ProxyConfig, ports.ClashPort,
                trafficPort: null,
                bypassWhenDead: false,
                exitCheckSeconds: 0,
                dnsOnly: true)
            {
                OutputLogPath = Path.Combine("runtime", "sing-box.log"),
            });

            return true;
        }


        // Порт берётся оттуда же, откуда его берет компилятор конфига:
        // разъехавшись, эти два значения дают вечно проваливающуюся проверку,
        // а выглядит она как неисправный движок.
        int? trafficPort = options.VerifyTraffic ? ports.HealthPort : null;

        // Обход при мёртвых выходах читается из настроек, а не из ключей
        // запуска: решение это не про один запуск, а про то, чем человек
        // готов платить за работающую сеть, — и меняется оно там же, где
        // остальные такие решения.
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        var service = new SingBoxService(
            singBox, options.ProxyConfig, ports.ClashPort, trafficPort,
            // Kill switch запрещает увод мимо туннеля в любом режиме: уводит сам sing-box
            // (его выход «direct»), а ему фильтр выход разрешает — в «Туннеле» это была бы
            // дыра в kill switch, в «Гибриде» — имена «через VPN» с домашнего адреса.
            bypassWhenDead: settings.BypassWhenTunnelDead && !settings.KillSwitch,
            preferredExit: Warp.PreferredExit(settings),
            fallbackExit: Warp.UsesFallback(settings) ? Warp.Exits()[0].Tag : null,
            exitCheckSeconds: settings.ExitCheckSeconds,
            dnsViaAuto: options.DnsViaAuto,
            watchUrl: Ping.UrlOf(settings),
            pools: settings.EnginePools,
            deadPoolToDefault: settings.DeadPoolToDefault)
        {
            OutputLogPath = Path.Combine("runtime", "sing-box.log"),
        };
        var refresher = new Zephyron.Subscriptions.NoLiveSubscriptionRefresh(
            Path.Combine("runtime", "no-live-subscription-refresh.state.json"));
        service.NoLiveExitsAsync = async ct =>
        {
            var current = AppSettings.Load(AppSettings.DefaultPath);
            if (!current.RefreshSubscriptionWhenNoLiveExits || current.WarpEnabled) return;
            var urls = SubscriptionBook.Load().Pool.Select(entry => entry.Url).ToList();
            if (urls.Count == 0 && !string.IsNullOrWhiteSpace(current.SubscriptionUrl)) urls.Add(current.SubscriptionUrl);
            var result = await refresher.TryAsync(urls, ct);
            if (!result.Attempted) return;
            Console.WriteLine(result.Downloaded
                ? "[подписки] после отказа всех выходов перечитана одна подписка; проверки и обход сохранены"
                : "[подписки] панель недоступна; старый список сохранён, повтор с увеличенной паузой");
            if (result.Changed)
            {
                SubscriptionRefreshNotice.Write(Environment.ProcessId);
                Console.WriteLine("[подписки] список изменился; применится через штатный перезапуск, не из надзора");
            }
        };
        services.Add(service);

        // Движок WARP — после туннеля: его служба регистрирует запись
        // Cloudflare через вход warp-detour, и туннель должен уже слушать.
        // Нужен и на пути WARP, и при запасном WARP: с 2.1 выход WARP в конфиге —
        // SOCKS на этот движок, и без него выход мёртв у обоих (Warp.TunnelExits).
        if (settings.WarpEnabled || Zephyron.Subscriptions.Warp.UsesFallback(settings))
        {
            var aether = Engines.FindAether();

            if (aether is null)
            {
                Console.Error.WriteLine("aether.exe не найден в engines/ — бесплатный WARP недоступен.");

                return false;
            }

            services.Add(new AetherService(aether, Path.Combine("runtime", "aether"))
            {
                OutputLogPath = Path.Combine("runtime", "aether.log"),
            });
        }

        return true;
    }

    private static void AddWinws(Options options, List<SupervisedService> services)
    {
        if (options.Preset is null)
            return;

        var paths = ZapretPaths.Discover();

        if (paths is null)
        {
            Console.Error.WriteLine("Установка Zapret не найдена, десинк не будет запущен.");
            return;
        }

        var presetPath = ZapretPaths.FindPreset(options.Preset);

        if (presetPath is null)
        {
            Console.Error.WriteLine($"Пресет «{options.Preset}» не найден, десинк не будет запущен.");
            return;
        }

        // Секции только по спискам адресов, выключенным в «Маршрутах» (AddressSectionsOff):
        // выключатель части гасит и секцию, а не одно правило движка.
        var preset = AddressSectionsOff.Strip(new PresetReader().Load(presetPath), AddressSectionsOff.Read(), out var sectionsOff);

        foreach (var name in sectionsOff)
            Console.WriteLine($"Секция «{name}» не запущена: её список адресов выключен в «Маршрутах».");

        // Наш пресет: способ для YouTube — тот, что сторож YouTube нашёл рабочим.
        if (YouTubeRecipes.Applies(preset.Name))
        {
            int recipe = YouTubeRecipes.ReadFor(preset.Name);
            preset = YouTubeRecipes.Apply(preset, recipe);
            Console.WriteLine($"YouTube: способ обхода {recipe + 1} из {YouTubeRecipes.Count(preset.Name)}.");
        }

        // Список исключений пишется при сборке конфига; если его нет —
        // исключать нечего, и командная строка остаётся нетронутой.
        var exclude = File.Exists(WinwsCommandLine.DefaultExcludeListPath)
            ? Path.GetFullPath(WinwsCommandLine.DefaultExcludeListPath)
            : null;

        // Дыры в щите — тем же порядком: пишет сборка конфига, здесь подбирают.
        var keep = File.Exists(WinwsCommandLine.DefaultKeepListPath)
            ? Path.GetFullPath(WinwsCommandLine.DefaultKeepListPath)
            : null;

        // Свои профили: имена, которым рецепт выбран руками в «Маршрутах».
        // Списки под них пишет сборка конфига — здесь их только подбирают,
        // потому что правила читаются там, а запуск живёт тут.
        var own = OwnDesyncLists.Read();

        var settings = AppSettings.Load(AppSettings.DefaultPath);
        bool gameFilter = settings.GameFilter;

        // Соединения туннеля с его серверами десинку не нужны, а стоят дорого
        // (замер 30.09 — в TunnelEndpoints). Без туннеля выводить нечего.
        IReadOnlyList<System.Net.IPAddress> servers = options.NoProxy
            ? []
            : TunnelEndpoints.Read(options.ProxyConfig,
                [.. ServerPools.CaptureFirst(Warp.PreferredExit(settings), settings.EnginePools),
                    // Дальше — быстрейшие по замерам: автовыбор берёт быстрейший, и он должен
                    // попасть в 40 защищённых. Отчёт 15.11: из 361 сервера защищены первые 40
                    // по подписке, а выбран был японский из середины — и туннель сыпал 525 и таймаутами.
                    .. ServerHealthCache.Load().Latencies().OrderBy(p => p.Value).Select(p => p.Key)]);

        // И соединения, которые уходят в туннель по подменным адресам.
        var fakeRange = options.NoProxy ? null : TunnelEndpoints.FakeRange(options.ProxyConfig);

        // Игровой UDP Riot, пока его часть не на «десинке» (UdpOffDesync, 30.09).
        // Сети выбирает сборка списков по правилам, здесь их только подбирают.
        var udpOff = UdpOffDesync.Read();

        // Пакеты по дороге в наш TUN и из него (TunnelEndpoints.TunAddresses, 01.10).
        IReadOnlyList<System.Net.IPAddress> tun = options.NoProxy
            ? []
            : TunnelEndpoints.TunAddresses(options.ProxyConfig);

        // Виртуальные локалки Радмина и Hamachi — всегда, и без туннеля тоже:
        // это расшифрованная игра на их адаптере (LocalNetworks.VirtualLans, 14.10).
        var lans = Zephyron.Core.Rules.LocalNetworks.VirtualLans;

        var arguments = WinwsCommandLine.Build(preset, exclude, own, gameFilter, servers, fakeRange, udpOff, tun, settings.Capture, keep, lans,
            warpApi: settings.WarpEnabled && !options.NoProxy, videoWindow: settings.GuardVideoNodes, youTubeWs: settings.YouTubeWs,
            directList: DirectAddresses.WithServers(
                File.Exists(DirectAddresses.DefaultPath) ? Path.GetFullPath(DirectAddresses.DefaultPath) : null,
                servers, Path.Combine("runtime", "desync-skip.txt")),
            panelHosts: Zephyron.Subscriptions.SubscriptionHosts.From(
                [settings.SubscriptionUrl, .. SubscriptionBook.Load().Entries.Select(e => e.Url)]),
            zapretRoot: paths.Root,
            telegramBridges: settings.TelegramProxy).ToList();

        // Подделки секций, выбранные в «Десинке»; образцы разрешаются от рабочей папки winws2 (корень Zapret).
        if (FakeChoice.Apply(arguments, Path.GetFileNameWithoutExtension(presetPath), settings.FakeSwaps) is > 0 and var swapped)
            Console.WriteLine($"Подделки секций заменены: {swapped}.");

        // Ширина перехвата (PresetCapture): в журнал — что вышло на деле,
        // а не что выбрано: пресет с полным фильтром уровню не поддаётся.
        if (settings.Capture != CaptureWidth.Preset)
        {
            Console.WriteLine(PresetCapture.Applies(preset.GlobalArguments)
                ? $"Перехват: {PresetCapture.Word(settings.Capture)} — TCP {PresetCapture.PortsOf(settings.Capture)!.Value.Tcp}, UDP {PresetCapture.PortsOf(settings.Capture)!.Value.Udp}."
                : "Перехват: у пресета полный фильтр (--wf-raw), уровень не применён.");
        }

        bool carried = TunnelCapture.Carries(arguments, servers, fakeRange, udpOff, tun, lans);

        if (carried)
            Console.WriteLine($"Десинк не перехватывает виртуальные локалки Радмина и Hamachi: {string.Join(", ", lans)}.");

        if (fakeRange is not null && carried)
            Console.WriteLine($"Десинк не перехватывает трафик в туннель: подменные адреса {fakeRange}.");

        if (tun.Count > 0 && carried)
            Console.WriteLine($"Десинк не перехватывает пакеты на пути в TUN и из него: {string.Join(", ", tun)}.");

        if (udpOff.Count > 0)
        {
            Console.WriteLine(carried
                ? $"Десинк не перехватывает игровой UDP Riot: сетей — {udpOff.Count}."
                : "Игровой UDP Riot остался в перехвате десинка: у пресета свой --wf-raw-filter файлом.");
        }

        if (servers.Count > 0)
        {
            int skipped = TunnelCapture.Applied(arguments, servers, fakeRange, udpOff, tun, lans);

            Console.WriteLine(skipped == 0
                ? "Серверы туннеля остались в перехвате десинка: у пресета свой --wf-raw-filter файлом."
                : skipped < servers.Count
                    ? $"Десинк не перехватывает соединения туннеля: {skipped} адресов серверов из {servers.Count}, остальные выведены из секций списком."
                    : $"Десинк не перехватывает соединения туннеля: адресов серверов — {skipped}.");
        }

        if (gameFilter)
            Console.WriteLine($"Game filter: секции игр по ipset-all на портах {GameFilter.Ports}");

        if (exclude is not null)
            Console.WriteLine($"Десинк не трогает прибитые имена: {exclude}");

        if (exclude is not null && keep is not null)
            Console.WriteLine($"Десинк оставлен именам внутри «напрямую»: {keep}");

        foreach (var profile in own)
            Console.WriteLine($"Свой рецепт «{profile.Name}»: {profile.HostListPath}");

        var missing = WinwsCommandLine.FindMissingFiles(preset, paths.Root);

        if (missing.Count > 0)
        {
            Console.WriteLine(
                $"Предупреждение: пресет ссылается на {missing.Count} отсутствующих файлов, " +
                $"например {missing[0]}. Соответствующие секции ничего не сопоставят.");
        }

        Console.WriteLine($"Пресет: {preset.Name} ({arguments.Count} аргументов)");

        // Пресет с --writable (Zapret GUI «white sni») требует родительскую
        // папку — у нас её нет, и без неё winws2 не поднимается (08.10).
        WinwsCommandLine.PrepareWritable(arguments, paths.Root);

        // Ступени попроще на случай, если WinDivert не примет фильтр (WinwsService.Fallbacks, аудит 05.12):
        // меньше серверов; без серверов, подменных адресов и локалок; без всего своего и без game filter.
        List<string> Simpler(IReadOnlyList<System.Net.IPAddress> s, string? fake, IReadOnlyList<string> udp,
            IReadOnlyList<System.Net.IPAddress> tunAddresses, IReadOnlyList<string> lanList, bool game)
        {
            var simpler = WinwsCommandLine.Build(preset, exclude, own, game, s, fake, udp, tunAddresses, settings.Capture, keep, lanList,
                warpApi: settings.WarpEnabled && !options.NoProxy, videoWindow: settings.GuardVideoNodes, youTubeWs: settings.YouTubeWs,
                directList: DirectAddresses.WithServers(
                    File.Exists(DirectAddresses.DefaultPath) ? Path.GetFullPath(DirectAddresses.DefaultPath) : null,
                    servers, Path.Combine("runtime", "desync-skip.txt")),
                panelHosts: Zephyron.Subscriptions.SubscriptionHosts.From(
                    [settings.SubscriptionUrl, .. SubscriptionBook.Load().Entries.Select(e => e.Url)]),
                zapretRoot: paths.Root,
            telegramBridges: settings.TelegramProxy).ToList();

            FakeChoice.Apply(simpler, Path.GetFileNameWithoutExtension(presetPath), settings.FakeSwaps);
            WinwsCommandLine.PrepareWritable(simpler, paths.Root);
            return simpler;
        }

        services.Add(new WinwsService(paths.ExecutablePath, arguments, paths.Root)
        {
            OutputLogPath = Path.Combine("runtime", "winws2.log"),
            Fallbacks =
            [
                Simpler([.. servers.Take(8)], fakeRange, udpOff, tun, lans, gameFilter),
                Simpler([], null, [], tun, [], gameFilter),
                Simpler([], null, [], [], [], game: false),
            ],
        });
    }

    /// <summary>Прокси Telegram — с портом и секретом из настроек.</summary>
    private static void AddTelegramProxy(List<SupervisedService> services)
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);
        var executable = TgWsProxy.Executable();

        // Включён, а секрета нет (настройки первого запуска до 1.8.2) — создаётся здесь, а не просьбой включить заново.
        if (!TgWsProxy.IsSecret(settings.TelegramProxySecret))
        {
            settings = TgWsProxy.Switch(settings, on: true);
            settings.Save(AppSettings.DefaultPath);
        }

        Console.WriteLine($"Прокси Telegram: 127.0.0.1:{settings.TelegramProxyPort}, {executable}");

        services.Add(new TgWsProxyService(
            executable,
            settings.TelegramProxyPort,
            settings.TelegramProxySecret ?? string.Empty,
            Path.GetFullPath("."),
            TgWsProxyRoutes.From(settings))
        {
            Routes = ct => TgProxyTune.RoutesAsync(AppSettings.Load(AppSettings.DefaultPath), ct),
            OutputLogPath = Path.Combine("runtime", "tg-ws-proxy.log"),
        });
    }

    /// <summary>Читает то, что собрал <see cref="BuildArguments"/>.</summary>
    internal static Options Parse(string[] args)
    {
        var options = new Options();

        for (int i = 0; i < args.Length; i++)
        {
            string? next = i + 1 < args.Length ? args[i + 1] : null;

            switch (args[i])
            {
                case "--no-proxy":
                    options = options with { NoProxy = true };
                    break;

                case DnsOnlySwitch:
                    options = options with { DnsOnly = true };
                    break;

                case "--dns-via-auto":
                    options = options with { DnsViaAuto = true };
                    break;

                case "--verify-traffic":
                    options = options with { VerifyTraffic = true };
                    break;

                case TelegramProxySwitch:
                    options = options with { TelegramProxy = true };
                    break;

                case "--dnscrypt" when next is not null:
                    options = options with { DnsCrypt = next };
                    i++;
                    break;

                case "--proxy-config" when next is not null:
                    options = options with { ProxyConfig = next };
                    i++;
                    break;

                case "--preset" when next is not null:
                    options = options with { Preset = next };
                    i++;
                    break;

                case "--log" when next is not null:
                    options = options with { LogPath = next };
                    i++;
                    break;
            }
        }

        return options;
    }
}
