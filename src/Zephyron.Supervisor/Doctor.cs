using System.Security.Principal;
using System.Text;
using Zephyron.Core;
using Zephyron.Core.Diagnostics;
using Zephyron.Core.Rules;
using Zephyron.Proxy;
using Zephyron.Subscriptions;
using Zephyron.Zapret;

namespace Zephyron.Supervisor;

/// <summary>Насколько строка диагностики плоха.</summary>
public enum DoctorLevel
{
    Ok,

    /// <summary>Оговорка: работает, но может подвести.</summary>
    Warn,

    /// <summary>Поломка: с этим не работает.</summary>
    Bad,
}

/// <summary>Одна строка диагностики.</summary>
/// <param name="Open">
/// Что открыть кнопкой рядом со строкой (оснастку Windows); <c>null</c> — кнопки нет.
/// Открывает окно: библиотеке запускать оснастки незачем.
/// </param>
public sealed record DoctorCheck(string Text, DoctorLevel Level, string? ActionLabel = null, string? Open = null);

/// <summary>Раздел диагностики.</summary>
public sealed record DoctorSection(string Title, IReadOnlyList<DoctorCheck> Lines);

/// <summary>
/// Диагностика: всё, от чего зависит работа, разом.
/// </summary>
/// <remarks>
/// <para>
/// Ценность в порядке: проверки идут от того, без чего не работает ничего,
/// к тому, что ломает частности, — и первая же красная строка обычно и есть
/// ответ.
/// </para>
/// <para>
/// До 06.10 проверки жили в окне (раздел «Диагностика»), и в отчёт для разбора
/// не попадали: человек видел жёлтые строки у себя, а в присланном архиве их
/// не было (№18 — безопасный DNS Chrome и служба Flowseal пересказаны словами).
/// Теперь один источник для окна, отчёта и <c>zy doctor</c>.
/// </para>
/// </remarks>
public static class Doctor
{
    /// <param name="elevation">
    /// Проверять ли права. Они описывают процесс, который спрашивает, а не систему:
    /// zy и отчёт из него идут без администратора, и строка «обычные права» в отчёте
    /// звала бы чинить исправную установку.
    /// </param>
    public static IReadOnlyList<DoctorSection> Run(AppSettings settings, bool elevation = true)
    {
        var sections = new List<DoctorSection>();

        if (elevation)
            sections.Add(new("Права", Elevation()));

        sections.Add(new("Папка программы", Place(Path.GetFullPath("."))));
        sections.Add(new("Движки", Engines(settings)));
        sections.Add(new("Десинк", Zapret(settings)));
        sections.Add(new("Правила", Rules(settings)));
        sections.Add(new("Конфиг туннеля", Proxy(settings)));
        sections.Add(new("Другие VPN-клиенты", OtherVpns()));
        sections.Add(new("Имена и hosts", Names(settings)));
        sections.Add(new("Браузеры и сертификаты", Browsers()));
        sections.Add(new("Супервизор", Supervisor()));

        if (settings.TelegramProxy)
            sections.Add(new("Прокси Telegram", [.. TelegramProxy(settings), .. TelegramOverload()]));

        return sections;
    }

    /// <summary>Итог одной строкой — тот, что окно пишет над списком.</summary>
    public static string Verdict(IReadOnlyList<DoctorSection> sections)
    {
        var lines = sections.SelectMany(s => s.Lines).ToList();
        int bad = lines.Count(l => l.Level == DoctorLevel.Bad);
        int warn = lines.Count(l => l.Level == DoctorLevel.Warn);

        return bad == 0 && warn == 0
            ? $"Всё на месте: проверок {lines.Count}, ни одной жалобы."
            : $"Проверок {lines.Count}: поломок {bad}, оговорок {warn}. "
              + "Красное чинить первым — остальное часто следствие.";
    }

    /// <summary>Текстом — для отчёта и zy.</summary>
    public static string Describe(IReadOnlyList<DoctorSection> sections)
    {
        var text = new StringBuilder();

        text.AppendLine(Verdict(sections));
        text.AppendLine();

        foreach (var section in sections)
        {
            text.AppendLine(section.Title);

            foreach (var line in section.Lines)
            {
                var mark = line.Level switch
                {
                    DoctorLevel.Bad => "ПОЛОМКА",
                    DoctorLevel.Warn => "оговорка",
                    _ => "ок",
                };

                text.AppendLine($"  [{mark}] {line.Text}");
            }

            text.AppendLine();
        }

        return text.ToString();
    }

    /// <summary>Значение <see cref="DoctorCheck.Open"/>: не оснастка, а страница окна; окно переходит на неё само.</summary>
    public const string OpenHostsPage = "page:hosts";

    /// <summary>То же для страницы «TG Proxy».</summary>
    public const string OpenTgProxyPage = "page:tgproxy";

    private static DoctorCheck Ok(string text) => new(text, DoctorLevel.Ok);

    private static DoctorCheck Warn(string text, string? action = null, string? open = null) =>
        new(text, DoctorLevel.Warn, action, open);

    private static DoctorCheck Bad(string text) => new(text, DoctorLevel.Bad);

    private static IReadOnlyList<DoctorCheck> Elevation()
    {
        using var identity = WindowsIdentity.GetCurrent();
        bool elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);

        return
        [
            elevated
                ? Ok("Администратор: доступны TUN, winws2 и наблюдение.")
                : Bad("Обычные права. Окно должно запускаться от администратора — "
                    + "иначе не поставить драйвер перехвата и не поднять TUN."),
        ];
    }

    /// <summary>
    /// Где лежит программа: облачная синхронизация держит её файлы (CloudFolder).
    /// </summary>
    /// <remarks>
    /// Оговорка, а не поломка: движки в такой папке поднимаются, но обновление
    /// может не заменить занятый файл, а журналы и списки, переписываемые каждую
    /// минуту, гоняются в облако. Папка — текущая: окно при запуске переходит
    /// в корень установки (InstallRoot.MoveTo), zy — тоже.
    /// </remarks>
    public static IReadOnlyList<DoctorCheck> Place(string root, Func<string, string?>? variable = null)
    {
        if (CloudFolder.Of(root, variable) is not { } cloud)
            return [Ok($"Не в облачной папке: {root}.")];

        return
        [
            Warn($"Программа лежит в папке {cloud}: {root}. {cloud} синхронизирует и занимает её файлы — "
                + "обновление может не заменить занятый файл, а журналы и списки, которые движки "
                + "переписывают постоянно, уходят в облако. Перенесите папку Zephyron в обычное место, "
                + @"например C:\Zephyron: закройте программу через трей, перенесите папку целиком "
                + "и запускайте оттуда; автозапуск помнит прежний путь — выключите и включите его "
                + "снова на «Обзоре». «Рабочий стол» тоже бывает внутри OneDrive — если включено "
                + "его резервное копирование."),
        ];
    }

    /// <summary>Прокси для Telegram Desktop — есть ли он, есть ли секрет, поднят ли.</summary>
    /// <param name="executable">Путь к прокси; <c>null</c> — рядом с программой. Для тестов.</param>
    /// <param name="state">Состояние надзора движков; <c>null</c> — прочитать. Для тестов.</param>
    /// <param name="kept">Состояние прокси, которого держит окно (<see cref="TgWsProxyKeeper"/>); <c>null</c> — прочитать. Для тестов.</param>
    public static IReadOnlyList<DoctorCheck> TelegramProxy(
        AppSettings settings, string? executable = null, SupervisorState? state = null, SupervisorState? kept = null)
    {
        var lines = new List<DoctorCheck>();
        var path = executable ?? TgWsProxy.Executable();

        if (!File.Exists(path))
        {
            lines.Add(Bad($"Прокси включён, но его нет в поставке: {path}. Telegram через него не подключится."));
            return lines;
        }

        if (!TgWsProxy.IsSecret(settings.TelegramProxySecret))
        {
            lines.Add(Bad("У прокси нет секрета — выключите и включите его на вкладке «TG Proxy»."));
            return lines;
        }

        state ??= SupervisorState.Load(SupervisorState.DefaultPath);

        // «Всегда» (с 0.15.2): прокси держит само окно, своим файлом состояния,
        // а надзор движков его не поднимает. До 20.10 проверка смотрела только
        // в надзор и при работающем прокси писала «движки запущены без него —
        // перезапустите их» (у владельца: прокси слушал 127.0.0.1:1443, а
        // «Диагностика» и zy doctor звали перезапускать). Надзор, запущенный
        // до включения настройки, держит свой — он тоже в счёт.
        if (settings.TelegramProxyAlways)
        {
            kept ??= SupervisorState.Load(TgWsProxyKeeper.StatePath);

            var held = Held(kept) ?? Held(state);

            if (held is null)
            {
                lines.Add(Ok($"Включён на 127.0.0.1:{settings.TelegramProxyPort}, без движков: "
                    + "поднимается вместе с окном программы."));
                return lines;
            }

            lines.Add(Running(held, settings));
            return lines;
        }

        if (state is null || !state.IsSupervisorAlive())
        {
            lines.Add(Ok($"Включён на 127.0.0.1:{settings.TelegramProxyPort}; поднимется вместе с движками."));
            return lines;
        }

        var service = state.Services.FirstOrDefault(s => s.Name == TgWsProxyService.ServiceName);

        lines.Add(service is null
            ? Warn("Прокси включён, но движки запущены без него — перезапустите их.")
            : Running(service, settings));

        return lines;
    }

    /// <summary>
    /// Отвечает ли резолвер работающего движка — по замеру надзора (DnsLadder);
    /// <c>null</c> — движки не работают или резолвер отвечает.
    /// </summary>
    /// <remarks>
    /// 25.10: умер Comss DNS, у владельца висело всё, а «Диагностика» писала
    /// «Апстрим туннеля: 83.220.169.155» зелёным — из настроек, не из замера.
    /// </remarks>
    public static DoctorCheck? EngineDns(SupervisorState? state)
    {
        if (state is null || !state.IsSupervisorAlive()
            || state.Services.FirstOrDefault(s => s.DnsNotice is { Length: > 0 }) is not { } service)
        {
            return null;
        }

        var said = char.ToUpper(service.DnsNotice![0]) + service.DnsNotice[1..] + ".";

        return service.DnsDown
            ? Bad(said + " Выберите другой резолвер на вкладке DNS и перезапустите движки.")
            : Warn(said + " Вернётся сам, когда резолвер ответит; чтобы не зависеть от него — другой на вкладке DNS.");
    }

    /// <summary>Служба прокси у живого держателя; <c>null</c> — держателя нет или прокси у него нет.</summary>
    private static ServiceState? Held(SupervisorState? holder) =>
        holder is not null && holder.IsSupervisorAlive()
            ? holder.Services.FirstOrDefault(s => s.Name == TgWsProxyService.ServiceName)
            : null;

    private static DoctorCheck Running(ServiceState service, AppSettings settings) => service.Health switch
    {
        ServiceHealth.Healthy => Ok($"Работает на 127.0.0.1:{settings.TelegramProxyPort}."),
        _ => Warn($"127.0.0.1:{settings.TelegramProxyPort}: {EngineHealth.Status(service)}. "
            + "Частая причина — порт занят другим tg-ws-proxy; журнал — runtime\tg-ws-proxy.log."),
    };

    private static IReadOnlyList<DoctorCheck> Engines(AppSettings settings)
    {
        var lines = new List<DoctorCheck>();
        var singBox = Path.Combine(Zephyron.Core.InstallRoot.AppFolder, "engines", "sing-box", "sing-box.exe");

        if (File.Exists(singBox))
        {
            lines.Add(Ok("sing-box на месте."));

            // Отдельный wintun.dll не нужен: sing-box несёт драйвер в себе
            // (sing-tun/internal/wintun, загрузка из памяти — memmod; в exe
            // восемь встроенных образов, проверено 28.09 на 1.14.1-extended).
            // Прежде здесь стояло «нет wintun.dll — TUN не поднимется», и
            // красным это видел каждый, кто ставил из архива: в поставке
            // файла нет и не было (обсуждение #8, человек искал его на GitHub
            // wintun и решил, что из-за него не работает десинк).
        }
        else
        {
            lines.Add(Bad($"sing-box не найден: {singBox}. VPN недоступен, десинк работает."));
        }

        // Проверки на консольную программу рядом здесь больше нет. Она стояла
        // с тех пор, когда окно звало её поднимать движки, и после перехода
        // на собственный супервизор ругалась на исправную установку: в поставке
        // консоли нет вовсе, а «запуск не сработает» — прямая неправда.
        var aether = Path.Combine(Zephyron.Core.InstallRoot.AppFolder, "engines", "aether", "aether.exe");

        if (File.Exists(aether))
        {
            var diag = AetherDiagnostics.Capture(settings, enginePath: aether);

            var version = diag.Version ?? AetherVersion(aether);

            lines.Add(Ok((version is { Length: > 0 } ? version : "aether") + " на месте."
                + (diag.Sha256 is { Length: >= 16 } sha ? $" SHA-256 {sha[..16]}…" : string.Empty)));

            lines.Add(diag.UnsupportedCount > 0
                ? Warn($"aether: справка движка не знает {diag.UnsupportedCount} флаг(ов) из текущих настроек — они не переданы.")
                : Ok($"aether: {diag.ProfileLabel}; носитель: {diag.CarrierLabel}."));

            if (diag.CarrierGate is { Length: > 0 } gate)
                lines.Add(Warn(gate + "."));

            foreach (var helper in diag.Helpers)
            {
                bool needed = diag.CarrierMode != Warp.CarrierDirect
                    && (helper.Name == "lyrebird.exe" ? Warp.CarrierKind(diag.CarrierMode) == "tor"
                        : Warp.CarrierKind(diag.CarrierMode) == "psiphon");

                if (!helper.Exists)
                    lines.Add(needed ? Warn($"aether: помощник {helper.Name} не найден.") : Warn($"aether: помощник {helper.Name} не найден — режимы с ним недоступны."));
            }

            if (diag.Helpers.All(h => h.Exists))
                lines.Add(Ok("aether: помощники Tor/Psiphon (pt/) на месте."));

            var expiring = diag.Identity
                .Where(f => f.Exists && f.Valid && f.ExpiresAt is { } at && at < DateTimeOffset.Now.AddDays(30))
                .ToList();

            if (expiring.Count > 0)
                lines.Add(Warn("aether: сертификат записи " + string.Join(", ", expiring.Select(f => f.Name)) + " скоро истекает — движок перевыпустит его сам."));

            if (diag.Identity.Any(f => f.Exists && !f.Valid))
                lines.Add(Warn("aether: среди файлов записей есть испорченные — можно сбросить регистрацию в карточке WARP или `zy aether reset`."));
        }
        else
        {
            lines.Add(Bad($"aether не найден: {aether}. Бесплатный WARP недоступен."));
        }

        return lines;
    }

    /// <summary>
    /// Версия движка aether из его же вывода <c>--version</c>; <c>null</c> — не ответил.
    /// </summary>
    /// <remarks>
    /// Запуск с ожиданием пары секунд: Диагностика не должна висеть, если бинарник
    /// чужой сборки или запуск прерван. Версия видна человеку в строке проверки и в
    /// отчёте поддержки (docs/aether.md, этап 7).
    /// </remarks>
    private static string? AetherVersion(string path)
    {
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = path,
                ArgumentList = { "--version" },
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });

            if (process is null)
                return null;

            if (!process.WaitForExit(2000))
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception) { }
                return null;
            }

            var said = process.StandardOutput.ReadToEnd().Trim();

            return said.Length > 0 && !said.Contains('\n') ? said : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static IReadOnlyList<DoctorCheck> Zapret(AppSettings settings)
    {
        var paths = ZapretPaths.Discover();

        if (paths is null)
            return [Warn("Установка Zapret не найдена — десинк недоступен.")];

        var lines = new List<DoctorCheck> { Ok($"Установка: {paths.Root}") };

        lines.Add(File.Exists(paths.ExecutablePath)
            ? Ok("winws2.exe на месте.")
            : Bad($"winws2.exe не найден: {paths.ExecutablePath}. Возможно, антивирус увёз "
                + "его в карантин — WinDivert рядом с ним помечается как RiskTool."));

        try
        {
            int count = ZapretPaths.PresetFiles.Count;

            lines.Add(count > 0
                ? Ok($"Пресетов: {count}.")
                : Warn("Пресетов не найдено."));
        }
        catch (Exception ex)
        {
            lines.Add(Warn("Пресеты не читаются: " + ex.GetBaseException().Message));
        }

        // Выбранный пресет мог исчезнуть: настройки переживают обновление,
        // а состав папки — нет. Без этой проверки супервизор поднимется
        // без десинка, сказав об этом только в журнал.
        if (settings.PresetName is { } chosen)
        {
            lines.Add(ZapretPaths.FindPreset(chosen) is not null
                ? Ok($"Выбран пресет: {chosen}.")
                : Bad($"Выбранного пресета «{chosen}» здесь нет — десинк не запустится."));
        }
        else
        {
            lines.Add(Warn("Пресет не выбран — десинк не запустится."));
        }

        // Второй обход рядом — GoodbyeDPI, служба Zapret от Flowseal, чужой
        // winws. Свой winws2 узнаём по номеру процесса из состояния надзора.
        try
        {
            var others = OtherBypassScan.Find(Ours());

            if (others.Count == 0)
            {
                lines.Add(Ok("Другого обхода рядом не видно."));
            }

            foreach (var other in others)
            {
                lines.Add(other.Running
                    ? Bad($"Работает ещё один обход: {other.Name} ({other.Where}). Два перехватчика "
                        + "на одном трафике мешают друг другу — десинк может не работать ни у одного. "
                        + "Закройте его, пока работает Zephyron.")
                    : Warn($"{other.Name} поднимется при старте Windows: {other.Where}. Сейчас не работает, "
                        + "но после перезагрузки встанет рядом с Zephyron. Если он больше не нужен — "
                        + "отключите службу (services.msc) или удалите ту сборку."));
            }
        }
        catch (Exception ex)
        {
            lines.Add(Warn("Не удалось проверить, нет ли другого обхода: " + ex.GetBaseException().Message));
        }

        return lines;
    }

    /// <summary>Номера процессов нашего надзора: свой winws2 и sing-box не чужие.</summary>
    private static HashSet<int> Ours() =>
        (SupervisorState.Load(SupervisorState.DefaultPath)?.Services ?? [])
            .Where(s => s.ProcessId is not null)
            .Select(s => s.ProcessId!.Value)
            .ToHashSet();

    /// <summary>
    /// Чужой VPN рядом: поднятый туннель — поломка, запущенный клиент — оговорка.
    /// </summary>
    /// <remarks>
    /// Владелец 01.10: туннель Zapret KVN рядом — и каждое новое имя разрешалось
    /// по 12 с, трафик шёл то в туннель, то мимо. Различие поломки и оговорки —
    /// в <see cref="OtherVpnScan"/>.
    /// </remarks>
    private static IReadOnlyList<DoctorCheck> OtherVpns()
    {
        var lines = new List<DoctorCheck>();

        try
        {
            var clients = OtherVpnScan.Clients(Ours());
            var tunnels = OtherVpnScan.Tunnels(new SingBoxOptions().TunInterfaceName);
            var names = string.Join(", ", clients.Select(c => c.Name));

            foreach (var tunnel in tunnels)
            {
                lines.Add(Bad($"Поднят чужой туннель: {tunnel.Name} ({tunnel.Description})"
                    + (clients.Count > 0 ? $", рядом запущены: {names}" : string.Empty)
                    + ". Два туннеля спорят за маршруты: трафик идёт то через один, то через другой, "
                    + "имена разрешаются с задержкой, а замеры и проверки врут. "
                    + "Отключитесь в том клиенте, пока работает Zephyron."));
            }

            // Служба вроде happd работает и при закрытом клиенте — оговорку
            // даёт только сам клиент, иначе она висела бы у владельца всегда.
            var open = clients.Where(c => !c.Service).ToList();

            if (tunnels.Count == 0 && open.Count > 0)
            {
                lines.Add(Warn($"Запущен VPN-клиент: {string.Join(", ", open.Select(c => c.Name))}. "
                    + "Своего туннеля он сейчас не держит, но если подключиться в нём в режиме TUN, "
                    + "туннель встанет рядом с нашим и они будут мешать друг другу."));
            }

            if (tunnels.Count == 0 && open.Count == 0)
                lines.Add(Ok("Других VPN-клиентов рядом не видно."));
        }
        catch (Exception ex)
        {
            lines.Add(Warn("Не удалось проверить, нет ли другого VPN: " + ex.GetBaseException().Message));
        }

        return lines;
    }

    private static IReadOnlyList<DoctorCheck> Rules(AppSettings settings)
    {
        var lines = new List<DoctorCheck>();

        try
        {
            var engine = RuleSetLoader.LoadFor(settings);

            var problems = RuleSetExpander.Expand(engine.RuleSet, ZapretPaths.Discover()?.Root).ToList();

            // Адреса правила программы копятся, пока она ходит в сеть: пустой список у
            // программы, которую ещё не запускали, — не поломка (отчёт 22.11: java.exe
            // и лаунчер стояли красным у человека, у которого всё работало).
            int learning = problems.RemoveAll(ProgramRoutes.IsStillLearning);

            int own = engine.RuleSet.Rules.Count(r => r.Source == RuleSource.User);

            lines.Add(Ok($"Режим «{settings.DescribeMode()}», правил {engine.RuleSet.Rules.Count}"
                + (own > 0 ? $", из них ваших {own}." : ".")));

            // Ненайденный список не совпадает ни с чем, оставаясь на вид живым:
            // правило есть, а трафик мимо.
            if (learning > 0)
                lines.Add(Ok($"Адреса программ ещё копятся: {learning} — заполнятся, когда программа выйдет в сеть."));

            lines.Add(problems.Count == 0
                ? Ok("Все списки на месте.")
                : Bad($"Списков не нашлось: {problems.Count}. Эти правила не действуют — "
                    + string.Join("; ", problems.Take(3))));

            var conflicts = RouteConflicts.Find(engine.RuleSet);

            lines.Add(conflicts.Count == 0
                ? Ok("Правила друг друга не перекрывают.")
                : Warn($"Правил, перекрытых другими: {conflicts.Count}. Побеждает то, "
                    + $"до которого очередь доходит раньше; например {conflicts[0].Loser.Value} "
                    + $"перекрыто {conflicts[0].Winner.Value}."));
        }
        catch (Exception ex)
        {
            lines.Add(Bad("Правила не читаются: " + ex.GetBaseException().Message));
        }

        // Свои маршруты против пинов — то же, что карточка «Маршрутов» и zy routes.
        // 21.09 час разбора «почему инста не грузится» кончился тем, что имя
        // прибито в hosts и потому выведено из-под десинка.
        try
        {
            var clashes = RouteClashes.FromRules(UserRulesFile.Load().Entries, HostsEditor.Pins().Keys.ToList(),
                desyncPins: HostsEditor.DesyncPins());

            foreach (var clash in clashes)
                lines.Add(Warn($"{clash.Name}: {clash.Outcome}"));
        }
        catch (Exception ex)
        {
            lines.Add(Warn("Свои маршруты с пинами не сверились: " + ex.GetBaseException().Message));
        }

        return lines;
    }

    private static IReadOnlyList<DoctorCheck> Proxy(AppSettings settings)
    {
        var lines = new List<DoctorCheck>();

        if (!settings.NeedsProxy)
        {
            lines.Add(Ok($"Режим «{settings.DescribeMode()}»: туннель не нужен."));
            return lines;
        }

        // Выход — подписка, отдельные ключи или WARP (0.9.0): с одними
        // ключами «подписка не задана» было бы ложной тревогой.
        // С 01.10 WARP — не запасной, а выбор пути: включён — подписки на паузе.
        lines.Add(settings.WarpEnabled
            ? Ok("Туннель идёт через WARP; подписки на паузе.")
            : !string.IsNullOrWhiteSpace(settings.SubscriptionUrl)
                ? Ok("Подписка задана.")
                : settings.KeysEnabled
                    ? Ok("Подписки нет, выход — отдельные ключи.")
                    : Bad("Ни подписки, ни ключей, ни WARP, а режим требует туннеля: серверов нет."));

        var path = settings.ProxyConfigPath;

        lines.Add(File.Exists(path)
            ? Ok($"Конфиг собран: {path}")
            : Warn($"{path} не собран — соберётся при первом запуске движков."));

        lines.Add(settings.PreferredServer is { } server
            ? Ok($"Сервер выбран: {server}.")
            : Ok("Сервер подбирается по задержке."));

        return lines;
    }

    private static IReadOnlyList<DoctorCheck> Names(AppSettings settings)
    {
        var lines = new List<DoctorCheck>
        {
            Ok(settings.UseRouterDns ? $"DNS роутера: {settings.RouterDnsAddress}:53, UDP напрямую через LAN."
                : settings.DnsCryptActive is { } crypt
                    ? $"DNS движка: {DnsCrypt.Describe(crypt).Title} через dnscrypt-proxy, {DnsCrypt.Address}:{DnsCrypt.Port}."
                : $"Апстрим туннеля: {settings.DnsServer}, путь — {DnsRoutes.Word(settings.DnsVia)}."),
        };

        if (EngineDns(SupervisorState.Load(SupervisorState.DefaultPath)) is { } dns)
            lines.Add(dns);

        try
        {
            var found = SystemResolvers.Discover();

            lines.Add(found.Count > 0
                ? Ok($"Резолверы системы: {string.Join(", ", found)}")
                : Warn("Резолверы системы не нашлись."));
        }
        catch (Exception ex)
        {
            lines.Add(Warn("Резолверы системы не читаются: " + ex.GetBaseException().Message));
        }

        try
        {
            if (HostsEditor.WhoReplaced() is { } who)
            {
                lines.Add(Bad($"Файл hosts переписан: {who}. Изменённый hosts он считает "
                    + "признаком заражения и вернул файл к своему умолчанию — вместе "
                    + "со всеми пинами."));
            }
            else
            {
                int pins = HostsEditor.Pins().Count;

                lines.Add(pins == 0
                    ? Ok("Прибитых имён нет.")
                    : Ok($"Прибито имён: {pins}."));
            }
        }
        catch (Exception ex)
        {
            lines.Add(Warn("Файл hosts не читается: " + ex.GetBaseException().Message));
        }

        lines.AddRange(TunnelNames(settings));
        lines.AddRange(ForeignHosts(settings));
        lines.AddRange(VirtualAdapterDns());
        lines.AddRange(InterceptedResolver(settings));

        var guards = SecuritySoftware.Running();

        if (guards.Count > 0)
        {
            lines.Add(Warn($"Работает {string.Join(", ", guards.Select(g => g.Name))}. "
                + "Его сетевой фильтр встаёт на тот же слой, что и наш, и обесценивает "
                + "десинк, ничего об этом не сообщая."));
        }

        return lines;
    }

    private static IReadOnlyList<DoctorCheck> ForeignHosts(AppSettings settings)
    {
        try
        {
            var (engine, _) = RuleSetExpander.LoadFor(settings);
            var found = HostsEditor.FindForeign(null,
                name => engine.Evaluate(Zephyron.Core.Connections.ConnectionEvent.Describe(name)).Rule?.ToString());

            return found.Count == 0
                ? []
                : [Warn($"В hosts вне нашего блока строк, которые мешают маршрутам или не действуют: {found.Count}. "
                    + "Например: " + found[0].Text + " — " + found[0].Reason + ".",
                    "Открыть hosts", OpenHostsPage)];
        }
        catch (Exception)
        {
            return [];
        }
    }

    private static readonly string[] VirtualMarkers = ["Radmin", "Hamachi", "ZeroTier", "Tailscale", "TAP-"];

    private static IReadOnlyList<DoctorCheck> VirtualAdapterDns()
    {
        try
        {
            var ups = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up
                    && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
                .Select(n => (n.Name, n.Description, (IReadOnlyList<System.Net.IPAddress>)n.GetIPProperties().DnsAddresses.ToList()));

            return VirtualDnsFirst(ups) is { } warn ? [warn] : [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>
    /// Адаптеры по порядку, в котором их отдаёт Windows (метрику интерфейса .NET не показывает —
    /// порядок приближённый): если первый с DNS-серверами — виртуальный, Windows спрашивает сначала его.
    /// </summary>
    internal static DoctorCheck? VirtualDnsFirst(
        IEnumerable<(string Name, string Description, IReadOnlyList<System.Net.IPAddress> Dns)> adapters)
    {
        // Свой туннель в счёт не идёт: его DNS — наш же.
        var first = adapters.FirstOrDefault(a => a.Dns.Any(d => !System.Net.IPAddress.IsLoopback(d))
            && !new[] { "sing-tun", "wintun", "zephyron" }.Any(m => a.Description.Contains(m, StringComparison.OrdinalIgnoreCase)));

        if (first.Name is null
            || !VirtualMarkers.Any(m => first.Name.Contains(m, StringComparison.OrdinalIgnoreCase)
                || first.Description.Contains(m, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        return Warn($"DNS виртуального адаптера «{first.Name}» Windows спрашивает первым — "
            + "имена могут разрешаться медленнее или неверно.");
    }

    /// <remarks>
    /// С шифрованным DNS (DNSCrypt) движок резолвер из настроек не спрашивает вовсе — подмена
    /// его ответов ни на что не влияет. 23.11 у владельца проверка горела красным при работающем DNSCrypt.
    /// </remarks>
    internal static IReadOnlyList<DoctorCheck> InterceptedResolver(AppSettings settings)
    {
        if (settings.UseRouterDns || settings.DnsCryptActive is not null || DnsTrust.IsIntercepted(settings.DnsServer) != true)
            return [];

        var better = DnsTrust.CleanAlternative();

        // Движок спрашивает резолвер по DoH, а подмену замер видит в обычном DNS (UDP): она бьёт только по запасному
        // пути через TCP, когда DoH закрыт. 06.12 «ошибка» горела красным при работающем DoH — это предупреждение.
        return [Warn($"Провайдер подменяет обычные ответы {settings.DnsServer}. Сейчас движок спрашивает его шифрованно, "
            + "и это не мешает; если шифрованный путь закроют, адреса придут подменённые — надёжнее "
            + (better ?? "резолвер, который на вкладке DNS отмечен чистым") + ".")];
    }

    /// <summary>≥10 ответов 503 от общих доменов Cloudflare за 10 минут — они перегружены.</summary>
    private static IReadOnlyList<DoctorCheck> TelegramOverload()
    {
        int n = TgWsProxyHealth.RecentCf503(TimeSpan.FromMinutes(10));

        return n < 10
            ? []
            : [Warn($"Общие домены Cloudflare перегружены: {n} ответов 503 за 10 минут. "
                + "Telegram может подвисать — поднимите собственный воркер Cloudflare на вкладке «TG Proxy».",
                "Открыть TG Proxy", OpenTgProxyPage)];
    }

    /// <summary>Только «Гибрид» с поднятым туннелем: иначе имя «через VPN» подставного адреса не ждёт.</summary>
    private static IReadOnlyList<DoctorCheck> TunnelNames(AppSettings settings)
    {
        try
        {
            var state = SupervisorState.Load(SupervisorState.DefaultPath);

            if (settings.Mode != OperatingMode.Selective || state is null || !state.IsSupervisorAlive()
                || !state.Services.Any(s => s.Name == "sing-box")
                || TunnelEndpoints.TunRoutes(settings.ProxyConfigPath) is null)
            {
                return [];
            }

            var engine = RuleSetLoader.LoadFor(settings);

            RuleSetExpander.Expand(engine.RuleSet, ZapretPaths.Discover()?.Root);

            var names = TunnelNameCheck.Names(engine.RuleSet, HostsEditor.Pins().Keys);

            if (names.Count == 0)
                return [];

            var answers = names.Select(n =>
            {
                try { return (n, (IReadOnlyList<System.Net.IPAddress>)System.Net.Dns.GetHostAddresses(n)); }
                catch (Exception) { return (n, (IReadOnlyList<System.Net.IPAddress>)[]); }
            }).ToList();

            var verdict = TunnelNameCheck.Judge(answers, TunnelEndpoints.FakeRange(settings.ProxyConfigPath), SystemResolvers.Discover());

            return [verdict.Ok ? Ok(verdict.Text) : Bad(verdict.Text)];
        }
        catch (Exception ex)
        {
            return [Warn("Имена «через VPN» не проверились: " + ex.GetBaseException().Message)];
        }
    }

    private static IReadOnlyList<DoctorCheck> Browsers()
    {
        var lines = new List<DoctorCheck>();

        try
        {
            var issues = BrowserSetup.Scan();

            if (issues.Count == 0)
                lines.Add(Ok("Браузеры настроены так, что обходу ничего не мешает: свой DNS и QUIC выключены, TLS 1.3 включён."));

            // Одна кнопка на все строки: правка идёт по всем закрытым браузерам разом.
            foreach (var issue in issues)
            {
                lines.Add(issue.Fixable
                    ? Warn($"{issue.Browser}: {issue.What}.", "Исправить", "fix:browsers")
                    : Warn($"{issue.Browser}: {issue.What}. Поменять может только тот, кто это настроил (администратор или вы в настройках браузера)."));
            }
        }
        catch (Exception ex)
        {
            lines.Add(Warn("Настройки браузеров не читаются: " + ex.GetBaseException().Message));
        }

        try
        {
            var roots = RussianRoot.Find();

            if (roots.Count == 0)
                lines.Add(Ok("Сертификата НУЦ Минцифры в системе нет."));

            foreach (var root in roots)
            {
                // Окно своего хранилища: сертификаты компьютера — в certlm.msc
                // и только с правами администратора, пользователя — в certmgr.msc.
                // Удаляет человек сам: хранилище доверия — системная настройка
                // безопасности, и у удаления есть цена (сайты банков).
                var console = root.ForAllUsers ? "certlm.msc" : "certmgr.msc";

                lines.Add(Warn($"Установлен сертификат «{root.Subject}» — {root.Place.ToLowerInvariant()}"
                    + (root.ForAllUsers ? ", для всех пользователей" : "") + ". "
                    + "Владелец его ключа может выпустить сертификат на любой сайт, и браузер "
                    + "примет его без предупреждения: это путь к перехвату HTTPS. Цена удаления: "
                    + "сайты банков на сертификатах НУЦ (Сбербанк, ВТБ и другие с августа 2026) "
                    + $"перестанут открываться в Chrome и Edge. Удалить: в окне «{root.Place}» → "
                    + "«Сертификаты» → правой кнопкой по нему → «Удалить».",
                    "Открыть сертификаты",
                    console));
            }
        }
        catch (Exception ex)
        {
            lines.Add(Warn("Хранилище сертификатов не читается: " + ex.GetBaseException().Message));
        }

        // Перехват HTTPS антивирусом: обход тогда видит не браузер, а его соединения.
        using (var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(6)))
        {
            var caught = TlsInterception.CheckAsync(cancel.Token).GetAwaiter().GetResult();

            lines.Add(caught is null
                ? Ok("Защищённые соединения никто не вскрывает: сертификат Google приходит от Google.")
                : Warn($"{caught.Product ?? "Какая-то программа"} вскрывает защищённые соединения (сертификат Google подписан «{caught.Issuer}»). "
                    + "Из-за этого обход и туннель могут не работать: сайты открывает уже она, а не браузер. "
                    + $"Выключить: {caught.Advice}."));
        }

        return lines;
    }

    /// <summary>
    /// Движки от прошлого запуска, оставшиеся без присмотра.
    /// </summary>
    /// <remarks>
    /// Самая незаметная из неисправностей и потому первая, о которой стоит
    /// сказать. Осиротевший sing-box держит TUN-адаптер, осиротевший winws2 —
    /// WinDivert; новый движок поднимается процессом и не проходит проверку,
    /// а окно показывает «запущен, но не отвечает», не называя причины.
    /// Видно её было только в журнале супервизора.
    /// </remarks>
    private static IReadOnlyList<DoctorCheck> Orphans(SupervisorState? state)
    {
        try
        {
            var ours = state?.Services
                .Select(s => s.ProcessId)
                .Where(id => id is not null)
                .Select(id => id!.Value)
                .ToHashSet() ?? [];

            var strays = new[] { "sing-box", "winws2", "winws" }
                .SelectMany(System.Diagnostics.Process.GetProcessesByName)
                .Where(p => !ours.Contains(p.Id))
                .Select(p => $"{p.ProcessName} (PID {p.Id})")
                .ToList();

            if (strays.Count == 0)
            {
                // Адаптер при живом sing-box — его собственный, а не брошенный.
                // Без этой оговорки строка звала «сиротой» рабочий zephyron0
                // рядом с «sing-box: работает» (владелец, 26.09): чужих движков
                // здесь уже нет, значит живой — наш.
                bool ownTun = System.Diagnostics.Process.GetProcessesByName("sing-box").Length > 0;
                var ghost = ownTun ? null : Ghost();

                return ghost is null
                    ? [Ok("Движков и адаптеров от прошлых запусков нет.")]
                    : [Bad($"В системе остался адаптер туннеля от прошлого запуска: {ghost}. Пока он есть, "
                        + "новый туннель не поднимется. Программа пробует убрать его сама при запуске; "
                        + "если Windows его не отпускает (так бывает после сбоя) — перезагрузите компьютер, "
                        + "и туннель заработает. Десинк работает и без него.")];
            }

            return [Bad($"Движки без присмотра: {string.Join(", ", strays)}. Они держат "
                    + "TUN-адаптер и WinDivert, и новый движок не поднимется — он будет "
                    + "числиться запущенным и не отвечать. Остановите движки и запустите "
                    + "заново: запуск из окна убирает такие сам.")];
        }
        catch (Exception ex)
        {
            return [Warn("Процессы не перечисляются: " + ex.GetBaseException().Message)];
        }
    }

    /// <summary>
    /// Туннельный адаптер, переживший свой движок.
    /// </summary>
    /// <remarks>
    /// Ищется по описанию, а не по имени: брошенный адаптер теряет имя
    /// <c>zephyron0</c> и остаётся в системе обычным Ethernet со своим
    /// номером, сохраняя описание «sing-tun Tunnel». Убитый жёстко sing-box
    /// его за собой не убирает — wintun рассчитывает на спокойный выход.
    /// </remarks>
    private static string? Ghost()
    {
        try
        {
            return System.Net.NetworkInformation.NetworkInterface
                .GetAllNetworkInterfaces()
                .Where(a => a.Description.Contains("sing-tun", StringComparison.OrdinalIgnoreCase))
                .Select(a => $"{a.Name} ({a.Description})")
                .FirstOrDefault();
        }
        catch (Exception)
        {
            // Не смогли посмотреть — молчим: догадка хуже отсутствия строки.
            return null;
        }
    }

    private static IReadOnlyList<DoctorCheck> Supervisor()
    {
        var state = SupervisorState.Load(SupervisorState.DefaultPath);
        bool alive = state is not null && state.IsSupervisorAlive();

        var lines = new List<DoctorCheck>(Orphans(alive ? state : null));

        if (!alive)
        {
            lines.Add(Warn("Движки не запущены — обход не работает, трафик идёт напрямую."));
            return lines;
        }

        foreach (var service in state!.Services)
        {
            lines.Add(service.Health switch
            {
                ServiceHealth.Healthy => Ok($"{service.Name}: работает."),

                // Самый коварный случай: процесс жив, а проверка не проходит.
                // Назвать его «работает» значит уверять в исправности молчащей
                // трубы.
                ServiceHealth.Degraded => Warn($"{service.Name}: запущен, но не отвечает."),
                ServiceHealth.Dead => Bad($"{service.Name}: процесс умер."),

                // Попытки исчерпаны — поломка, и с причиной, а не оговорка «остановлен».
                ServiceHealth.Faulted => Bad(service.LastError is { Length: > 0 } last
                    ? $"{service.Name}: не поднимается — {last}"
                    : $"{service.Name}: не поднимается, попытки перезапуска исчерпаны."),
                _ => Warn($"{service.Name}: остановлен."),
            });
        }

        return lines;
    }
}
