using System.Drawing;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Threading;
using Zephyron.Supervisor;
using Application = System.Windows.Application;

namespace Zephyron.Gui;

/// <summary>
/// Значок в трее: состояние обхода и две кнопки к нему.
/// </summary>
/// <remarks>
/// <para>
/// Отвечает на вопрос, ради которого окно чаще всего и открывали, — идёт ли
/// обход, — не открывая окна вовсе. Состояние читается из того же файла,
/// что показывает «Главная», поэтому разойтись им негде.
/// </para>
/// <para>
/// «Выйти» закрывает только интерфейс: движки живут отдельным процессом
/// и переживают закрытие окна. Это сказано прямо в самом пункте — иначе
/// человек уверен, что выключил обход, а тот работает.
/// </para>
/// </remarks>
internal sealed class TrayIcon : IDisposable
{
    /// <summary>Ключ, по которому программа запускается сразу в трей.</summary>
    public const string Switch = "--tray";

    /// <summary>
    /// Сообщение, которым оболочка объявляет, что область уведомлений создана.
    /// </summary>
    /// <remarks>
    /// Рассылается всем окнам верхнего уровня — и при первом создании панели
    /// задач, и после перезапуска проводника.
    /// </remarks>
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string message);

    private static readonly int TaskbarCreated = RegisterWindowMessage("TaskbarCreated");

    /// <summary>Пропустить сообщение сквозь защиту уровней целостности (UIPI).</summary>
    private const int MessageAllow = 1;

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool ChangeWindowMessageFilterEx(nint window, int message, int action, nint info);

    /// <summary>
    /// Окно, слушающее рассылку о создании панели задач.
    /// </summary>
    /// <remarks>
    /// Своё, потому что в режиме <c>--tray</c> никакого другого окна у нас нет
    /// вовсе: программа поднимается значком и живёт без него.
    /// </remarks>
    private sealed class ShellWatcher : NativeWindow
    {
        private readonly Action _restored;

        public ShellWatcher(Action restored)
        {
            _restored = restored;
            CreateHandle(new CreateParams());

            // Программа работает от администратора, а проводник — нет: без разрешения Windows молча
            // отбрасывает TaskbarCreated как сообщение снизу вверх, и значок не возвращался после
            // перезапуска проводника или позднего старта панели задач (после обновления Windows).
            if (TaskbarCreated != 0 && Handle != nint.Zero)
                ChangeWindowMessageFilterEx(Handle, TaskbarCreated, MessageAllow, nint.Zero);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == TaskbarCreated)
                _restored();

            base.WndProc(ref m);
        }
    }

    private readonly NotifyIcon _icon;

    /// <summary>Знак программы без метки — запасной, если метку нарисовать не вышло.</summary>
    private readonly Icon _base;

    /// <summary>Знак с меткой состояния — по одному на состояние и цвет, собранные один раз.</summary>
    private readonly Dictionary<string, (Icon Icon, nint Handle)> _badged = [];

    private string? _badge;
    private TrayMenu? _menu;
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(2) };
    private ShellWatcher? _shell;

    /// <summary>Сколько раз ещё перевыставить значок после запуска.</summary>
    /// <remarks>
    /// Считается вниз по тикам опроса; ноль означает, что попытки исчерпаны
    /// и значок больше не трогаем.
    /// </remarks>
    private int _readds = 2;

    private bool _busy;

    private Action<string, string>? _exitReplaced;

    /// <summary>Трей сам гасит движки — «Останавливается…», а не «Работает» до последней секунды.</summary>
    private bool _stopping;

    /// <summary>Значок, пока он жив: через него предлагают перезапуск, когда окна не видно.</summary>
    public static TrayIcon? Current { get; private set; }

    /// <summary>Что предложено уведомлением; <c>null</c> — уведомление не про перезапуск.</summary>
    private string? _offered;

    /// <summary>Страница, которую открывает нажатие на уведомление (<see cref="Notify"/>); <c>null</c> — никакая.</summary>
    private string? _link;

    public TrayIcon()
    {
        Current = this;

        // Меню — своё окно WPF (TrayMenu), а не ContextMenuStrip. Системное
        // меню WinForms не видит словаря ресурсов, и цвета ему приходилось
        // зашивать второй раз — первой тёмной палитрой, так что при любой
        // другой теме меню оставалось чужим (владелец 24.09).
        _base = OwnIcon();
        _icon = new NotifyIcon
        {
            Icon = _base,
            Text = "Zephyron",
            Visible = true,
        };

        // Любой кнопкой — меню: в нём и состояние, и путь к окну. Двойной
        // щелчок по-прежнему открывает окно сразу.
        _icon.MouseUp += (_, e) =>
        {
            if (e.Button is MouseButtons.Left or MouseButtons.Right)
                OpenMenu();
        };

        _icon.DoubleClick += (_, _) => Show();

        // Сервер отвалился и надзор сам поставил другой — сказать, а не только записать
        // в журнал: окно в трее, человек в игре, и смену иначе не видно.
        _exitReplaced = (title, text) => Notify(title, text, link: null);
        Zephyron.Supervisor.SingBoxService.ExitReplaced += _exitReplaced;

        _icon.BalloonTipClicked += (_, _) =>
        {
            if (_link is { } link)
            {
                _link = null;
                OpenLink(link);
                return;
            }

            RestartFromNotice();
        };

        _icon.BalloonTipClosed += (_, _) =>
        {
            _offered = null;
            _link = null;
        };

        // Оболочка объявляет о создании области уведомлений один раз. Мы
        // запускаемся автозапуском в ту же секунду, что и проводник, и если
        // наше окно появилось позже рассылки, сообщения мы не получим никогда —
        // а повторять добавление значка нечему. Так он и пропадал: при запуске
        // руками виден, при входе в систему нет.
        try
        {
            _shell = new ShellWatcher(Readd);
        }
        catch (Exception)
        {
            // Без наблюдателя значок переживёт всё, кроме перезапуска
            // проводника. Это хуже, чем с ним, но лучше, чем не открыться.
        }

        _refresh.Tick += (_, _) => Update();
        _refresh.Start();

        Update();
    }

    /// <summary>
    /// Добавляет значок заново.
    /// </summary>
    /// <remarks>
    /// Через снятие и возврат видимости: это заставляет систему удалить
    /// запись и создать её снова. Просто выставить <c>Visible = true</c>
    /// у уже видимого значка не делает ничего, а нам нужно именно повторное
    /// добавление — первое могло не дойти.
    /// </remarks>
    private void Readd()
    {
        try
        {
            _icon.Visible = false;
            _icon.Visible = true;
        }
        catch (Exception)
        {
            // Значок — удобство. Из-за него не падаем.
        }
    }

    /// <summary>
    /// Значок программы.
    /// </summary>
    /// <remarks>
    /// Берётся из самой программы, а не из файла рядом: поставка — один
    /// исполняемый файл, и класть возле него отдельный .ico значит вернуть
    /// в папку лишнее. Значок вшивается при сборке (Assets\app.ico), так что
    /// новый виден только после build.cmd. Не нашёлся — стандартный значок
    /// приложений Windows: некрасиво, но работает.
    /// </remarks>
    private static Icon OwnIcon()
    {
        try
        {
            if (Environment.ProcessPath is { } exe && Icon.ExtractAssociatedIcon(exe) is { } own)
                return own;
        }
        catch (Exception)
        {
            // Значок обязателен: без него в трее остаётся пустое место,
            // и это выглядит как поломка, а не как отсутствие картинки.
        }

        return SystemIcons.Application;
    }

    private string? _subscriptionNotice;

    /// <summary>Супервизор, о падении которого уже сказали: одно уведомление на падение.</summary>
    private int? _lostNoticed;

    private void Update()
    {
        EngineControl.SyncTelegramProxyIfSupervisorChanged();

        // Супервизор упал сам — движки ушли с ним (задание Windows), и обход
        // выключен. Перезапускать сами не вправе, но молчать — тоже: человек
        // считал бы, что обход работает.
        if (EngineControl.Lost && EngineControl.Supervisor is { } lost && lost != _lostNoticed)
        {
            _lostNoticed = lost;
            Notify("Движки остановились", "Супервизор завершился сам, обход выключен. Запустите движки снова из окна или меню.", link: null);
        }

        var notice = SubscriptionRefreshNotice.Load();
        if (notice is not null && notice.Id != _subscriptionNotice
            && SupervisorState.Load(SupervisorState.DefaultPath) is { } live
            && live.IsSupervisorAlive() && live.SupervisorProcessId == notice.SupervisorProcessId)
        {
            _subscriptionNotice = notice.Id;
            // Заголовок уведомления Windows режет на 63 знаках — прежний текст
            // в 85 знаков обрывался на полуслове.
            RestartOffer.Show("Подписка перечитана: серверы в ней сменились");
        }

        // Две попытки в первые шесть секунд, и только они.
        //
        // Рассылки от оболочки может не быть вовсе: при входе в систему она
        // уходит раньше, чем мы успеваем завести окно. Узнать, дошёл ли значок,
        // система не даёт — NotifyIcon не отдаёт наружу ответ Shell_NotifyIcon,
        // — поэтому добавляем вслепую и ровно дважды. Больше нельзя: каждое
        // добавление гасит и зажигает значок, и десяток таких подряд человек
        // увидит миганием.
        if (_readds > 0)
        {
            _readds--;
            Readd();
        }

        var status = TrayStatus.Read(_busy, _stopping);

        // Меню перерисовывается, только пока его видно: спрятанному
        // незачем, а открытое обязано показывать живое состояние.
        if (_menu is { IsVisible: true })
            _menu.Render(status);

        // Подсказка ограничена шестьюдесятью тремя знаками: Windows режет
        // длиннее молча, поэтому здесь коротко и по делу.
        _icon.Text = "Zephyron — " + status.Headline;

        ShowBadge(StateOf(status));
    }

    /// <summary>
    /// Состояние метки на значке — та же форма, что знак состояния в окне
    /// (StateMark): кольцо — выключен, дуга — запуск, диск — работает,
    /// ромб — частично, треугольник — сбой.
    /// </summary>
    /// <remarks>Форма, а не только цвет: значок в трее мелкий, цвета на нём различают не все.</remarks>
    internal static FieldMode StateOf(TrayStatus status) =>
        status.Starting || status.Stopping || status.Busy ? FieldMode.Starting
        : !status.Running ? FieldMode.Off
        : status.AllHealthy ? FieldMode.Running
        : status.Tunnel is ServiceHealth.Dead or ServiceHealth.Faulted
            || status.Desync is ServiceHealth.Dead or ServiceHealth.Faulted ? FieldMode.Failed
        : FieldMode.Degraded;

    private void ShowBadge(FieldMode state)
    {
        // Ключ с цветами: смена темы перерисовывает метку и при прежнем состоянии.
        string key = BadgeKey(state);

        if (key == _badge)
            return;

        _badge = key;

        try
        {
            _icon.Icon = Badged(state);
        }
        catch (Exception)
        {
            // Метка — удобство: без неё значок остаётся знаком программы.
            _icon.Icon = _base;
        }

        // Держим только показанную метку: живой подбор цвета темы иначе копил бы
        // HICON на каждый оттенок до выхода (предел GDI на процесс — 10 000).
        foreach (var stale in _badged.Where(e => e.Key != key).ToList())
        {
            stale.Value.Icon.Dispose();
            DestroyIcon(stale.Value.Handle);
            _badged.Remove(stale.Key);
        }
    }

    /// <summary>Цвет ключа темы приложения; окна и словаря нет — нейтральный серый.</summary>
    private static Color ThemeColor(string key)
    {
        if (Application.Current?.TryFindResource(key) is System.Windows.Media.SolidColorBrush brush)
            return Color.FromArgb(brush.Color.A, brush.Color.R, brush.Color.G, brush.Color.B);

        return Color.Gray;
    }

    // Цвета — из темы, как у окна: те же ключи, что у StateMark. Окно может
    // быть закрыто, но словарь приложения живёт всё время работы.
    private static string ColorKey(FieldMode state) => state switch
    {
        FieldMode.Starting => "Accent",
        FieldMode.Running => "Success",
        FieldMode.Degraded => "Warn",
        FieldMode.Failed => "Danger",
        _ => "Faint",
    };

    /// <summary>Ключ метки: состояние + ARGB её цвета и обводки (Backdrop).</summary>
    internal static string BadgeKey(FieldMode state) =>
        $"{state}{ThemeColor(ColorKey(state)).ToArgb():X}{ThemeColor("Backdrop").ToArgb():X}";

    /// <summary>Знак программы с меткой состояния в правом нижнем углу — один раз на состояние и цвет.</summary>
    private Icon Badged(FieldMode state)
    {
        var color = ThemeColor(ColorKey(state));
        string cache = BadgeKey(state);

        if (_badged.TryGetValue(cache, out var made))
            return made.Icon;

        using var bitmap = new Bitmap(32, 32);

        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.DrawIcon(_base, new Rectangle(0, 0, 32, 32));

            // Обводка цветом подложки темы отделяет метку от знака на любой панели задач.
            using var ring = new SolidBrush(ThemeColor("Backdrop"));
            using var fill = new SolidBrush(color);
            using var pen = new Pen(color, 2f);
            g.FillEllipse(ring, 15, 15, 17, 17);

            switch (state)
            {
                case FieldMode.Off:
                    g.DrawEllipse(pen, 20, 20, 8, 8);
                    break;

                case FieldMode.Starting:
                    g.DrawArc(pen, 20, 20, 8, 8, -90, 270);
                    break;

                case FieldMode.Running:
                    g.FillEllipse(fill, 18, 18, 12, 12);
                    break;

                case FieldMode.Degraded:
                    g.FillPolygon(fill, new System.Drawing.Point[] { new System.Drawing.Point(24, 17), new System.Drawing.Point(31, 24), new System.Drawing.Point(24, 31), new System.Drawing.Point(17, 24) });
                    break;

                default:
                    g.FillPolygon(fill, new System.Drawing.Point[] { new System.Drawing.Point(24, 17), new System.Drawing.Point(31, 30), new System.Drawing.Point(17, 30) });
                    break;
            }
        }

        var handle = bitmap.GetHicon();
        var icon = Icon.FromHandle(handle);
        _badged[cache] = (icon, handle);

        return icon;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint handle);

    /// <summary>Меню сейчас открывается — второй щелчок ждёт, а не открывает его ещё раз.</summary>
    private bool _opening;

    private void OpenMenu()
    {
        // Show() у окна прокачивает сообщения, пока создаёт его, и щелчок
        // по значку посреди этого входил сюда второй раз — повторный Show()
        // того же окна. Так ли упало у пользователя 02.10, не проверено.
        if (_opening)
            return;

        _opening = true;

        try
        {
            _menu ??= new TrayMenu(Toggle, ChooseMode, Show, Quit, OpenSection, RestartEngines);
            _menu.Render(TrayStatus.Read(_busy, _stopping));

            try
            {
                _menu.PopUp();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                // 02.10, у пользователя 0.11.1: «Корневой элемент Visual для
                // VisualTarget не может иметь родительский элемент» из
                // Window.Show() — окно меню, живущее всё время работы, WPF
                // заново показать отказался, и программа падала целиком.
                // Почему окно так испортилось, не выяснено; меню без
                // состояния, так что его не жалко собрать заново.
                Discard(_menu);

                _menu = new TrayMenu(Toggle, ChooseMode, Show, Quit, OpenSection, RestartEngines);
                _menu.Render(TrayStatus.Read(_busy, _stopping));
                _menu.PopUp();
            }
        }
        finally
        {
            _opening = false;
        }
    }

    private static void Discard(TrayMenu menu)
    {
        try
        {
            menu.Close();
        }
        catch (Exception)
        {
            // Окно и так сломано — закрыть его не обязательно.
        }
    }

    /// <summary>Окно на нужном разделе («vpn», «check»).</summary>
    private static void OpenSection(string section)
    {
        Show();
        Application.Current.Windows.OfType<MainWindow>().FirstOrDefault()?.Open(section);
    }

    /// <summary>Перезапуск движков кнопкой из меню.</summary>
    private async void RestartEngines()
    {
        if (_busy || !EngineControl.IsRunning)
            return;

        _busy = true;
        Update();

        try
        {
            var outcome = await EngineControl.RestartAsync("меню трея: перезапуск", CancellationToken.None);

            if (!outcome.Ok)
                Notify("Движки не запустились", outcome.Message, null);
        }
        catch (Exception ex)
        {
            Notify("Перезапустить не вышло", ex.GetBaseException().Message, null);
        }
        finally
        {
            _busy = false;
            Update();
        }
    }

    private async void Toggle()
    {
        if (_busy)
            return;

        // Не по одному файлу состояния: он появляется, лишь когда движки
        // подняты, и посреди подъёма трей предлагал запустить второй раз.
        _busy = true;
        _stopping = EngineControl.IsRunning;
        Update();

        try
        {
            if (await EngineControl.ToggleAsync("меню трея", CancellationToken.None) is { Ok: false } outcome)
                Notify(_stopping ? "Движки не остановились" : "Движки не запустились", outcome.Message, null);
        }
        catch (Exception ex)
        {
            Notify(_stopping ? "Движки не остановились" : "Движки не запустились", ex.GetBaseException().Message, null);
        }
        finally
        {
            _busy = false;
            _stopping = false;
            Update();
        }
    }

    /// <summary>
    /// Режим из меню: записать его и сразу перезапустить движки.
    /// </summary>
    /// <remarks>
    /// Перезапуском, а не просьбой перезапустить: переключатель в трее
    /// и просили (обсуждение №17), чтобы семь шагов через окно свести к одному.
    /// Остановленные движки поднимаются: человек выбрал, как работать сейчас,
    /// а не «запомни на потом». Тот же режим ещё раз — ничего не трогает.
    /// </remarks>
    private async void ChooseMode(Zephyron.Core.Rules.WorkMode mode)
    {
        if (_busy)
            return;

        _busy = true;
        Update();

        try
        {
            var outcome = await EngineControl.ChooseModeAsync(mode, "меню трея", CancellationToken.None);

            if (!outcome.Ok)
                Notify("Движки не запустились", outcome.Message, null);
        }
        catch (Exception ex)
        {
            Notify("Режим не сменился", ex.GetBaseException().Message, null);
        }
        finally
        {
            _busy = false;
            Update();
        }
    }

    /// <summary>
    /// Предлагает перезапуск уведомлением Windows: нажатие перезапускает движки.
    /// </summary>
    /// <remarks>
    /// Для того, что выучено в фоне (<see cref="RestartOffer"/>): адреса игры
    /// из «Наблюдения», адреса голоса Discord. Плашка в окне такого не доносила:
    /// окно в трее, человек в игре — плашку не видит никто, а в режиме
    /// <c>--tray</c> окна нет вовсе. Игрок в Rainbow Six (чат 14.10) перезапускал
    /// руками, не зная, что предложение было.
    /// </remarks>
    public void OfferRestart(string what)
    {
        if (!EngineControl.IsRunning)
            return;

        _offered = what;
        _link = null;

        // Заголовок уведомления Windows режет на 63 знаках.
        _icon.ShowBalloonTip(
            15_000,
            what.Length > 63 ? what[..62] + "…" : what,
            "Движки работают со старой настройкой. Нажмите, чтобы перезапустить: "
                + "соединения оборвутся на пару секунд.",
            ToolTipIcon.Info);
    }

    /// <summary>
    /// Уведомление Windows с делом, а не с перезапуском: нажатие открывает <paramref name="link"/>.
    /// </summary>
    /// <remarks>
    /// Для конца срока подписки (15.10): напоминание должно дойти и тогда, когда
    /// окно в трее, — как предложение перезапуска. Нажатие ведёт на страницу
    /// подписки, если поставщик её назвал: там и продлевают.
    /// </remarks>
    public void Notify(string title, string text, string? link) =>
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            _offered = null;
            _link = link;

            _icon.ShowBalloonTip(
                15_000,
                title.Length > 63 ? title[..62] + "…" : title,
                text,
                ToolTipIcon.Info);
        });

    private static void OpenLink(string url) => Links.Open(url);

    private async void RestartFromNotice()
    {
        if (_offered is not { } what || _busy)
            return;

        // До ответа — снять: уведомление об итоге тоже нажимается, и второе
        // нажатие перезапустило бы ещё раз.
        _offered = null;
        _busy = true;
        Update();

        try
        {
            var outcome = await EngineControl.RestartAsync($"уведомление в трее: {what}", CancellationToken.None);

            _icon.ShowBalloonTip(
                8_000,
                outcome.Ok ? "Движки перезапущены" : "Перезапустить не вышло",
                outcome.Ok
                    ? "Уже открытые соединения ходят по-старому: игру или вкладку перезайдите."
                    : outcome.Message,
                outcome.Ok ? ToolTipIcon.Info : ToolTipIcon.Warning);
        }
        catch (Exception ex)
        {
            // Окно может быть скрыто — без этого неудавшийся перезапуск остался бы незамеченным.
            Notify("Перезапустить не вышло", ex.GetBaseException().Message, link: null);
        }
        finally
        {
            _busy = false;
            Update();
        }
    }

    /// <summary>Показывает окно, создавая его, если программа поднялась в трей.</summary>
    public static void Show() => Application.Current.Dispatcher.Invoke(() =>
    {
        // По типу, а не по MainWindow: в режиме --tray первым окном создаётся
        // меню трея, и WPF сам назначает главным его. Тогда «Открыть окно»
        // показывало бы то же меню.
        var window = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault() ?? new MainWindow();
        Application.Current.MainWindow = window;

        window.Show();

        // Из свёрнутого — в то состояние, в котором окно закрывали (MainWindow пишет флаг).
        if (window.WindowState == WindowState.Minimized)
        {
            bool maximized;

            try
            {
                maximized = Zephyron.Core.AppSettings.Load(Zephyron.Core.AppSettings.DefaultPath).WindowMaximized;
            }
            catch (Exception)
            {
                maximized = false;
            }

            window.WindowState = maximized ? WindowState.Maximized : WindowState.Normal;
        }

        window.Activate();
    });

    /// <summary>
    /// Закрывает интерфейс, по просьбе — вместе с движками.
    /// </summary>
    /// <remarks>
    /// Остановка ждётся до конца, а не пускается вдогонку: программа,
    /// закрывшаяся раньше, чем погасли движки, оставила бы супервизор
    /// без присмотра, и следующий запуск упёрся бы в занятый TUN.
    /// </remarks>
    /// <summary>
    /// Выход тем же путём, что в меню трея, — для меню у «Остановить» на «Обзоре».
    /// </summary>
    /// <remarks>
    /// Значка может не быть (окно запущено без трея) — тогда выход тот же,
    /// только без строки «Останавливаю…» в меню трея.
    /// </remarks>
    public static async void Exit(bool stopEngines)
    {
        if (_quitting)
            return;

        if (Current is { } tray)
        {
            tray.Quit(stopEngines);
            return;
        }

        _quitting = true;

        if (stopEngines)
        {
            try
            {
                await EngineControl.StopAsync("меню у «Остановить»: выход с остановкой", CancellationToken.None);
            }
            catch (Exception)
            {
                // Как и в трее: выходим всё равно.
            }
        }

        App.Exiting = true;
        Application.Current.Shutdown();
    }

    // Второй выход, пока первый ждёт остановки движков, пошёл бы в StopAsync снова.
    private static bool _quitting;

    private async void Quit(bool stopEngines)
    {
        if (_quitting)
            return;

        _quitting = true;

        if (stopEngines)
        {
            _busy = true;
            _stopping = true;
            Update();

            try
            {
                await EngineControl.StopAsync("меню трея: выход с остановкой", CancellationToken.None);
            }
            catch (Exception)
            {
                // Не погасли — выходим всё равно: держать интерфейс открытым
                // ради несостоявшейся остановки незачем, а движки видны
                // в диспетчере задач.
            }
        }

        App.Exiting = true;
        Application.Current.Shutdown();
    }

    public void Dispose()
    {
        if (Current == this)
            Current = null;

        // Событие статическое: без отписки значок жил бы, пока жив процесс.
        Zephyron.Supervisor.SingBoxService.ExitReplaced -= _exitReplaced;

        _refresh.Stop();
        _menu?.Close();

        // Скрыть до удаления обязательно: иначе значок остаётся висеть
        // в панели до наведения мышью, и программа выглядит незакрытой.
        _icon.Visible = false;
        _icon.Dispose();

        // Значки с меткой собраны из HICON — их освобождает только DestroyIcon.
        foreach (var (icon, handle) in _badged.Values)
        {
            icon.Dispose();
            DestroyIcon(handle);
        }

        _badged.Clear();

        // Окно наблюдателя — тоже окно, и оставленное висеть оно держит
        // процесс живым после того, как всё остальное закрыто.
        _shell?.DestroyHandle();
        _shell = null;
    }
}
