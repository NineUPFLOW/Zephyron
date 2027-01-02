using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Zephyron.Core;
using Zephyron.Core.Rules;
using Zephyron.Core.Updates;
using Zephyron.Gui.Views;
using Zephyron.Supervisor;

namespace Zephyron.Gui;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // «Главная» из разметки — первая из удерживаемых (KeptSections).
        if (Section.Content is StatusView home)
            _kept["status"] = home;
        // Стартовая высота — не выше рабочей области. Без MaxHeight: он не даёт
        // развёрнутому окну занять экран (08.11, окно «как бы на весь экран»).
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 40);

        // Горячие клавиши разделов (OnPreviewKeyDown) — в подсказке пункта, иначе о них не узнать.
        RefreshNavTips();

        // Форма окна по ширине и высоте: узкое — меню значками, низкое — теснее (ApplyShape).
        Root.SizeChanged += (_, _) => ApplyShape();

        // Стекло карточек берёт кусок размытого фона по месту в этой сетке:
        // на ней лежит сам фон, и координаты у них общие.
        Glass.Root = Root;

        // Живой фон темы ставится слою кистью напрямую, мимо словаря ресурсов
        // (BackdropVideo): кисть с проигрывателем словарь заморозил бы.
        BackdropVideo.Attach(BackdropLayer);
        Closed += (_, _) => BackdropVideo.Detach(BackdropLayer);

        Themes.Swapped += ShowPlacedArt;
        Closed += (_, _) => Themes.Swapped -= ShowPlacedArt;
        // Разметка окна вызывает несколько SizeChanged подряд. Не строим кисти
        // на каждом из них в первом кадре, а объединяем вызовы после первичной
        // отрисовки. Это убирает стартовый stall и сохраняет обновление темы.
        Root.SizeChanged += (_, _) => QueuePlacedArt();
        Loaded += (_, _) => QueuePlacedArt();
        var windowDispatcher = Dispatcher;
        Loaded += (_, _) => windowDispatcher.BeginInvoke(
            DispatcherPriority.ContextIdle,
            new Action(() => UiStallWatch.Start(windowDispatcher)));

        VersionLabel.Text = Version();
        FootVersion.Text = "Zephyron v" + Version();
        Motion.Mark(Mark);
        ShowUpdateBadge();
        ShowOnboardingIfNeeded();
        Loaded += (_, _) => ShowWhatsNewIfDue();

        // Состояние обхода и значения у пунктов меню — по таймеру состояния.
        _topDot.Tick += (_, _) => ShowTopDot();
        Loaded += (_, _) =>
        {
            ShowTopDot();
            _topDot.Start();
            RefreshRouteCount();
        };
        Closed += (_, _) => _topDot.Stop();

        // Заголовок рисует само окно (WindowChrome); Windows — цвет рамки темой (TitleBar).
        TitleBar.SetThemed(this, true);
        SourceInitialized += (_, _) =>
        {
            AllowDropFromExplorer();
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(OnWndProc);
        };

        // «Простой / Продвинутый»: переключатель в заголовке и пункты только для опытных.
        ShowUiMode(App.Advanced);
        App.AdvancedChanged += OnAdvancedChanged;
        Closed += (_, _) => App.AdvancedChanged -= OnAdvancedChanged;

        _toastTimer.Tick += (_, _) => HideToast();
        _noticeTimer.Tick += (_, _) =>
        {
            _noticeTimer.Stop();
            Notice.Visibility = Visibility.Collapsed;
        };

        // Развёрнутое окно запоминается (окно из трея создаётся заново — читаем при создании).
        try
        {
            // Сохранённое место (config\window.json) важнее флага в настройках: оно помнит и монитор.
            if (WindowPlacement.TryLoad(out var placedMax))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                SourceInitialized += (_, _) => WindowPlacement.Apply(this);

                if (placedMax)
                    WindowState = WindowState.Maximized;
            }
            else if (AppSettings.Load(AppSettings.DefaultPath).WindowMaximized)
            {
                WindowState = WindowState.Maximized;
            }
        }
        catch (Exception)
        {
            // Настройки не прочитались — обычный размер.
        }

        StateChanged += (_, _) =>
        {
            SaveMaximized();
            FitMaximized();
        };
        Loaded += (_, _) => FitMaximized();
        MouseLeave += (_, _) => MaxButton.Tag = null;

        // Подписка на статическое событие держала бы закрытое окно живым:
        // с 15.10 окно в трее закрывается по-настоящему (Release).
        _onUpdate = () => Dispatcher.InvokeAsync(() =>
        {
            ShowUpdateBadge();
            OfferUpdateOnce();
        });
        UpdateNotice.Changed += _onUpdate;

        Closed += (_, _) =>
        {
            _closed = true;
            UpdateNotice.Changed -= _onUpdate;

            if (ReferenceEquals(Glass.Root, Root))
                Glass.Root = null;

            Glass.Release(Root);

            // WPF keeps the first shown window in Application.MainWindow even
            // after it was closed.  The tray creates a fresh window later, so
            // retaining the closed one only wastes memory and breaks the
            // close/open lifecycle.
            var application = Application.Current;
            if (application is not null)
            {
                var closed = new WeakReference<MainWindow>(this);

                void ClearMainWindow()
                {
                    if (!closed.TryGetTarget(out var window))
                        return;

                    if (ReferenceEquals(application.MainWindow, window))
                        application.MainWindow = null;
                }

                if (application.Dispatcher.CheckAccess())
                    ClearMainWindow();
                else
                    application.Dispatcher.Invoke(DispatcherPriority.Send, ClearMainWindow);
            }

            // Break page-to-window chains before the closed visual tree is
            // handed back to WPF. Pages cancel their work on Unloaded, but a
            // queued callback or a static visual helper can otherwise retain
            // the whole shell until the dispatcher is torn down.
            UpdateProgressWindow.CancelAll();
            foreach (var child in OwnedWindows.Cast<Window>().ToArray())
            {
                try { child.Close(); } catch (Exception) { }
            }

            Section.Content = null;
            RoutesHost.Content = null;
            OnboardingHost.Content = null;
            foreach (var status in _kept.Values.OfType<StatusView>())
                status.ReleaseForClose();
            _kept.Clear();
            BackdropLayer.Fill = null;
            PlacedGround.Fill = PlacedArt.Fill = null;

        };

        // Запуск в трей: окно появится позже — тогда и предложим.
        IsVisibleChanged += (_, _) => OfferUpdateOnce();

        // Живой фон темы играет, только пока окно видно: в трее и свёрнутым
        // он перерисовывал бы окно впустую.
        // Запуск MediaPlayer не должен конкурировать с первым кадром окна.
        // Обновление фона объединяется и уходит после первичной отрисовки.
        IsVisibleChanged += (_, _) => QueueBackdropUpdate();
        StateChanged += (_, _) => QueueBackdropUpdate();

        // Свернули или скрыли — таймер состояния не читает файл (ShowTopDot).
        IsVisibleChanged += (_, _) => ShowTopDot();
        StateChanged += (_, _) => ShowTopDot();

        _release.Tick += (_, _) => Release();

        _settle.Tick += (_, _) =>
        {
            _settle.Stop();
            GiveBackMemory();
        };
        _trim.Tick += (_, _) => GiveBackMemory();
        _trim.Start();
        Closed += (_, _) =>
        {
            _settle.Stop();
            _trim.Stop();

            // Закрытое окно не держится таймерами: включённый таймер роняет его в корень Dispatcher.
            _release.Stop();
            _toastTimer.Stop();
            _noticeTimer.Stop();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
                _release.Stop();
        };

        // Раз за запуск программы, а не за окно: окно теперь создаётся заново
        // при каждом открытии из трея.
        if (!_startedOnce)
        {
            _startedOnce = true;
            _ = CheckForUpdateAsync();
            _ = WarmRoutesAsync();
        }
    }

    private readonly Action _onUpdate;

    /// <summary>Проверка обновления и прогрев «Маршрутов» уже запускались в этом процессе.</summary>
    private static bool _startedOnce;

    // Queued update callbacks must not resurrect a closed tray window.
    private bool _closed;

    /// <summary>
    /// Сколько окно, спрятанное в трей, ждёт, прежде чем закрыться по-настоящему.
    /// </summary>
    /// <remarks>
    /// Владелец 15.10 («1 2 делай»): окно в трее держало ~300 МБ своей памяти
    /// (замер того же дня: 315 МБ частной памяти при 399 МБ рабочего набора),
    /// а в трее программа проводит почти всё время. Закрытое окно создаётся
    /// заново из значка (TrayIcon.Show) — так уже работал автозапуск в трей.
    /// Минута — чтобы «спрятать и сразу открыть» не платило пересозданием.
    /// </remarks>
    private static readonly TimeSpan ReleaseAfter = TimeSpan.FromMinutes(1);

    private readonly DispatcherTimer _release = new() { Interval = ReleaseAfter };

    /// <summary>
    /// Через сколько после перехода между разделами отдать освободившуюся память.
    /// </summary>
    /// <remarks>
    /// Замер 23.11: живых объектов окна 30–60 МБ, а сборщик держал за ними до 150 МБ —
    /// каждый проход по разделам добавлял к частной памяти 25–30 МБ, за пару часов
    /// окно доходило до 365 МБ. Разделы читают списки и каталоги, и мусора от
    /// перехода много; сборка Aggressive уплотняет кучу и возвращает системе всё
    /// свободное. Пауза — пока человек смотрит на раздел, а не листает их.
    /// </remarks>
    private static readonly TimeSpan SettleAfter = TimeSpan.FromSeconds(4);

    private readonly DispatcherTimer _settle = new() { Interval = SettleAfter };

    /// <summary>Отдаёт системе свободное после работы самих разделов (замеры, журналы) — раз в десять минут.</summary>
    private readonly DispatcherTimer _trim = new() { Interval = TimeSpan.FromMinutes(10) };

    /// <summary>Полная сборка с уплотнением и возвратом свободной памяти системе — вне потока окна.</summary>
    /// <remarks>Дважды: между сборками финализаторы отпускают неуправляемое (картинки, кисти WPF), и вторая собирает их обёртки.</remarks>
    /// <param name="trim">
    /// Окно закрыто, программа в трее: ещё и выгрузить страницы из памяти (EmptyWorkingSet). Замер 23.11:
    /// в трее живых объектов 13 МБ, а частная память — 140 МБ (код, шрифты и данные отрисовки), и почти
    /// всё это до открытия окна не нужно. Понадобится — Windows подгрузит страницы обратно.
    /// </param>
    internal static void GiveBackMemory(bool trim = false) =>
        Task.Run(() =>
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

            if (trim)
            {
                using var self = System.Diagnostics.Process.GetCurrentProcess();
                EmptyWorkingSet(self.Handle);
            }
        });

    [System.Runtime.InteropServices.DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr process);

    /// <summary>Окно закрывается по-настоящему — крестик это не отменяет.</summary>
    private bool _releasing;

    /// <summary>Закрыть спрятанное окно и отдать его память.</summary>
    private void Release()
    {
        _release.Stop();

        // Вернулось на экран или держит открытое дочернее окно — не трогаем.
        if (IsVisible || OwnedWindows.Cast<Window>().Any(w => w.IsVisible))
            return;

        _releasing = true;
        Close();

        // «Маршруты» живут в статическом поле, чтобы заходы не строили их
        // заново, — и держали бы закрытое окно и свои данные.
        RoutesView.Release();

        // Отдать системе, а не только освободить: без сборки с уплотнением
        // занятое так и висело бы за процессом до следующей сборки мусора.
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => GiveBackMemory(trim: true)));
    }

    /// <summary>
    /// Один раз в фоне проходит то, что «Маршруты» читают при открытии.
    /// </summary>
    /// <remarks>
    /// Замер 28.09: первое открытие «Маршрутов» — ~380 мс на главном потоке,
    /// из них 231 мс строки по каталогу (холодное чтение сотен списков
    /// и первая компиляция кода); второе — ~95 мс. Прогрев делает первое
    /// открытие вторым. Через три секунды после запуска, чтобы не спорить
    /// с самим запуском окна; неудача молчит — раздел просто прочитает сам.
    /// </remarks>
    private static async Task WarmRoutesAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3));

            await Task.Run(() =>
            {
                var settings = AppSettings.Load(AppSettings.DefaultPath);
                var zapretRoot = Zephyron.Zapret.ZapretPaths.Discover()?.Root;
                var userRules = Zephyron.Core.Rules.UserRulesFile.Load();

                var engine = Zephyron.Core.Rules.RuleSetLoader.LoadFor(settings);

                Zephyron.Zapret.RuleSetExpander.Expand(engine.RuleSet, zapretRoot);

                foreach (var service in Zephyron.Core.Services.ServiceCatalog.All)
                    Zephyron.Zapret.ServiceRouting.Describe(service, engine, zapretRoot, userRules);
            });
        }
        catch (Exception)
        {
        }
    }

    /// <summary>
    /// Тихо спрашивает GitHub о новой версии — если это разрешено.
    /// </summary>
    /// <remarks>
    /// Из окна, а не из супервизора: тот запускается автозапуском без окна,
    /// и сказать о находке ему некому. Неудача молчит — нет сети сейчас,
    /// спросим при следующем запуске.
    /// </remarks>
    private static async Task CheckForUpdateAsync()
    {
        try
        {
            await UpdateNotice.CheckAsync(AppSettings.Load(AppSettings.DefaultPath), CancellationToken.None);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>«Загрузить обновление» в заголовке и «NEW» внизу меню, пока новая версия не поставлена.</summary>
    private void ShowUpdateBadge()
    {
        var shown = UpdateNotice.Available is not null ? Visibility.Visible : Visibility.Collapsed;
        UpdateBar.Visibility = shown;
        NewBadge.Visibility = shown;
    }

    private void OnUpdateBar(object sender, RoutedEventArgs e)
    {
        if (UpdateNotice.Available is { } release)
            ShowUpdateWindow(release);
    }

    /// <summary>Окно обновления уже предлагалось в этом запуске программы — не окна (окно пересоздаётся, Release).</summary>
    private static bool _updateOffered;

    /// <summary>
    /// Показывает «Доступно обновление» один раз за запуск — когда окно на виду.
    /// </summary>
    /// <remarks>
    /// Владелец 06.10: «сделаем такое окно если найдены обновления» — по образцу
    /// Zapret GUI. Не поверх мастера первого запуска и не о версии, которую
    /// пропустили («Пропустить версию» и «не сейчас» карточки пишут одно поле,
    /// DismissedUpdate). Окно, начавшее работу в трее, спросит при первом показе.
    /// </remarks>
    private void OfferUpdateOnce()
    {
        if (_closed || _updateOffered || !IsVisible || WindowState == WindowState.Minimized)
            return;

        var release = UpdateNotice.Available;
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        if (!settings.OnboardingDone || !UpdateNotice.ShouldOffer(release, settings))
            return;

        _updateOffered = true;

        // Автообновление (владелец 14.11): найденное при запуске ставится само, тем же путём,
        // что кнопка «Обновить» в окне.
        if (settings.AutoInstallUpdates)
        {
            Journal.Write("обновление", $"автообновление: ставлю {release!.Version}");
            Open("status");
            var weak = new WeakReference<MainWindow>(this);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (weak.TryGetTarget(out var window) && !window._closed && window.IsVisible)
                    (window.Section.Content as StatusView)?.Updates.Install(askFirst: false);
            }),
                DispatcherPriority.Loaded);
            return;
        }

        // Следующим ходом очереди: из IsVisibleChanged модальное окно
        // поднимать рано — главное ещё не дорисовано.
        var owner = new WeakReference<MainWindow>(this);
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (owner.TryGetTarget(out var window) && !window._closed && window.IsVisible)
                window.ShowUpdateWindow(release!);
        }), DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Окно «Доступно обновление» и то, что человек в нём выбрал.</summary>
    public void ShowUpdateWindow(ReleaseInfo release)
    {
        if (_closed || !IsVisible)
            return;

        var window = new UpdateWindow(release) { Owner = this };
        window.ShowDialogDimmed();

        switch (window.Choice)
        {
            case UpdateChoice.Skip:
                try
                {
                    (AppSettings.Load(AppSettings.DefaultPath) with { DismissedUpdate = release.Version })
                        .Save(AppSettings.DefaultPath);
                }
                catch (Exception)
                {
                    // Не сохранилось — окно предложит снова при следующем запуске.
                }

                (Section.Content as StatusView)?.RefreshUpdate();
                break;

            case UpdateChoice.Install:
                // Ставит карточка «Обновление» на «Обзоре»: там прогресс
                // закачки и ошибки, и путь установки один.
                Open("status");
                var chosen = window.Chosen ?? release;
                var owner = new WeakReference<MainWindow>(this);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (owner.TryGetTarget(out var main) && !main._closed && main.IsVisible)
                        (main.Section.Content as StatusView)?.Updates.Install(chosen, askFirst: false);
                }),
                    DispatcherPriority.Loaded);
                break;
        }
    }

    /// <summary>
    /// Подменяет «Обзор» мастером первого запуска, пока он не пройден.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Разметка ставит в <c>Section</c> <see cref="StatusView"/> статически —
    /// это верно для всех, кто уже настроился. Здесь она перекрывается ровно
    /// для тех, у кого <see cref="AppSettings.OnboardingDone"/> ещё не стоит:
    /// свежая установка либо файл настроек, который ещё не читали.
    /// </para>
    /// <para>
    /// Заменяется в конструкторе, а не в обработчике «Главной»: пункт «Главная»
    /// уже отмечен выбранным в разметке, и его переключатель за время
    /// разбора XAML событий не поднимает — <c>OnSection</c> в этот момент
    /// видит <c>Section</c> ещё не созданным и ничего не делает.
    /// </para>
    /// <para>
    /// Уходит навсегда, стоит уйти на любой другой раздел и вернуться: клик
    /// по «Главной» снова показывает обычную <see cref="StatusView"/>.
    /// Мастер — это то, что видно один раз при входе, а не отдельный
    /// постоянный режим «Главной». Открыть его заново можно из «Ещё».
    /// </para>
    /// </remarks>
    private void ShowOnboardingIfNeeded()
    {
        var settings = AppSettings.TryLoad(AppSettings.DefaultPath, out var read);

        // Файл есть, но не прочитался — это не свежая установка. До 30.09
        // такой случай показывал мастер: владелец видел его дважды при
        // настройках, где он давно пройден. Мастер — для тех, у кого файла
        // нет или флаг не стоит; причина — в журнал, чтобы в следующий раз
        // было видно, откуда он взялся.
        if (read == AppSettings.ReadResult.Unreadable)
        {
            Journal.Write("окно", $"настройки не прочитались ({Path.GetFullPath(AppSettings.DefaultPath)}) — мастер первого запуска не показан");
            return;
        }

        if (settings.OnboardingDone)
            return;

        Journal.Write("окно", read == AppSettings.ReadResult.Missing
            ? "мастер первого запуска: файла настроек нет"
            : "мастер первого запуска: в настройках он не пройден");

        ShowOnboarding();
    }

    private OnboardingView? _onboarding;

    /// <summary>Мастер на всю область под заголовком; меню и переключатель режима на это время убраны.</summary>
    private void ShowOnboarding()
    {
        if (_onboarding is not null)
            return;

        var onboarding = _onboarding = new OnboardingView();
        onboarding.Completed += (_, _) =>
        {
            CloseOnboarding();
            NavStatus.IsChecked = true;
            StatusView.AfterWizard = true;
            var status = new StatusView();
            ShowPage(status);
            Motion.Page(status);
        };

        OnboardingHost.Content = onboarding;
        OnboardingHost.Visibility = Visibility.Visible;
        SideBar.Visibility = ModeSwitch.Visibility = Visibility.Collapsed;
    }

    private void CloseOnboarding()
    {
        _onboarding = null;
        OnboardingHost.Content = null;
        OnboardingHost.Visibility = Visibility.Collapsed;
        SideBar.Visibility = ModeSwitch.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// Открывает мастер первого запуска заново — по кнопке из «Ещё».
    /// </summary>
    /// <remarks>
    /// Отмечает «Обзор» выбранной в меню прежде, чем подменить содержимое
    /// мастером: без этого пункт меню продолжал бы показывать «Ещё»
    /// выбранным, хотя видно уже другое, — тот же разнобой, что был бы
    /// у любого раздела, подменённого в обход <c>OnSection</c>.
    /// </remarks>
    public void RestartOnboarding()
    {
        NavStatus.IsChecked = true;
        ShowOnboarding();
    }

    /// <summary>
    /// Крестик прячет окно в трей, а не закрывает программу.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Движки живут отдельным процессом и переживают закрытие окна: закрыв
    /// его по-настоящему, человек остался бы с работающим обходом и без
    /// единого признака этого на экране. Значок в трее и есть такой признак.
    /// </para>
    /// <para>
    /// Сворачивание при этом остаётся обычным — окно уходит на панель задач,
    /// а не в трей. Прятать его и туда, и туда значит отобрать привычное
    /// поведение ради второго способа сделать то же самое.
    /// </para>
    /// </remarks>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        WindowPlacement.Save(this);

        if (!App.Exiting && !_releasing)
        {
            e.Cancel = true;
            Hide();

            // Через минуту в трее — закрыть по-настоящему (Release, 15.10).
            _release.Start();

            return;
        }

        // Cancel network work before WPF starts closing owned windows. This
        // avoids a queued update-progress callback retaining the shell.
        UpdateProgressWindow.CancelAll();
        foreach (var status in _kept.Values.OfType<StatusView>())
            status.ReleaseForClose();

        base.OnClosing(e);
    }

    private const int WmCopyGlobalData = 0x0049;
    private const int WmCopyData = 0x004A;
    private const int WmDropFiles = 0x0233;

    /// <summary>Пропустить сообщение сквозь защиту уровней.</summary>
    private const int MessageAllow = 1;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeWindowMessageFilterEx(
        nint window, int message, int action, nint info);

    /// <summary>
    /// Разрешает ронять файлы из проводника в это окно.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Без этого перетаскивание не работает вовсе, и не по нашей вине: окно
    /// поднято администратором, проводник — нет, а Windows не пропускает
    /// сообщения снизу вверх между уровнями. Со стороны это выглядит так,
    /// будто файл просто не берётся: ни отказа, ни объяснения.
    /// </para>
    /// <para>
    /// Снимается фильтр ровно на три сообщения переноса, а не на все:
    /// открывать окно с полными правами всему подряд ради удобства
    /// не стоит. Отказ не проверяется — перетаскивание удобство, а не
    /// единственный путь: рядом есть кнопка «Открыть папку».
    /// </para>
    /// </remarks>
    private void AllowDropFromExplorer()
    {
        try
        {
            var handle = new WindowInteropHelper(this).Handle;

            foreach (int message in new[] { WmDropFiles, WmCopyData, WmCopyGlobalData })
                ChangeWindowMessageFilterEx(handle, message, MessageAllow, nint.Zero);
        }
        catch (Exception)
        {
            // На системах, где вызова нет, останется кнопка «Открыть папку».
        }
    }

    /// <summary>
    /// Показывает выбранный раздел.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Каждый раз новый объект, а не сохранённый. Разделы читают состояние
    /// системы — движки, подписку, hosts, — и оно меняется, пока окно открыто.
    /// Возвращать сохранённый вид значило бы показывать снимок прошлого
    /// захода, не сказав об этом.
    /// </para>
    /// <para>
    /// Цена известна: замер серверов, начатый в одном разделе, прервётся при
    /// уходе в другой. Это честнее, чем оставлять его гоняться в невидимом
    /// разделе, тратя трафик подписки.
    /// </para>
    /// <para>
    /// Исключение — «Маршруты» (13.10, <see cref="RoutesView.Shared"/>): они
    /// перечитывают всё при каждом показе и обновляют только изменившиеся
    /// карточки, так что снимка прошлого захода не показывают, а сотню карточек
    /// заново на каждый заход строить незачем.
    /// </para>
    /// </remarks>
    private void OnSection(object sender, RoutedEventArgs e)
    {
        // Отрабатывает и при разборе разметки, когда Section ещё не создан:
        // IsChecked="True" у первого пункта поднимает событие раньше времени.
        // С 0.16 меню стоит в разметке после раздела — значит, и «Ещё» к этому
        // мгновению может быть ещё не разобрано: «Главная» показана разметкой.
        if (Section is null || NavList is null || sender is not RadioButton { Tag: string name })
            return;

        // Для сторожа подвисаний: к разделу, который открывают, и привязывается
        // задержка — создание раздела и есть частая её причина.
        UiStallWatch.Section = (sender as RadioButton)?.Content as string ?? name;

        // Выбран ровно один пункт: RadioButton без общей группы сам соседей не снимает.
        foreach (var item in Items().Where(i => !ReferenceEquals(i, sender)))
            item.IsChecked = false;

        // Ушли из «Маршрутов» — их могли править: пересчитать число у пункта меню.
        if (_section == "routes" && name != "routes")
            RefreshRouteCount();

        _section = name;

        // Мусор ушедшего раздела — системе, когда человек остановится на новом.
        _settle.Stop();
        _settle.Start();

        // Ушли из мастера в другой раздел — он закрыт, как «Пропустить».
        if (_onboarding is { } wizard)
        {
            wizard.Leave();
            CloseOnboarding();
        }

        // «Маршруты» — своим местом: уход их прячет, а не отцепляет (21.10,
        // RoutesView.Shared). Без анимации (владелец, 28.09): список из сотни
        // строк, и его появление по частям только мешает искать.
        if (name == "routes")
        {
            RoutesView.Shared(RoutesHost);
            Section.Content = null;
            Section.Visibility = Visibility.Collapsed;
            RoutesHost.Visibility = Visibility.Visible;
            return;
        }

        // Частые разделы (Ctrl+1…5) строятся один раз на окно: сборка страницы из разметки —
        // ~270 мс и мегабайты мусора на каждый заход, и быстрое листание раздувало память окна
        // до сотен МБ (замер 26.11). Уход их отцепляет (Unloaded гасит таймеры), возврат —
        // Loaded перечитывает состояние. Редкие разделы, как прежде, — новые.
        if (KeptSections.Contains(name) && _kept.TryGetValue(name, out var kept))
        {
            ShowPage(kept);
            Motion.Page(kept);
            return;
        }

        FrameworkElement page = name switch
        {
            "vpn" => new VpnView(),
            "desync" => new DesyncView(),
            "tgproxy" => new TgProxyView(),
            "check" => new CheckView(),
            "dns" => new DnsView(),
            "hosts" => new HostsView(),
            "watch" => new WatchView(),
            "doctor" => new DoctorView(),
            "look" => new AppearanceView(),
            "more" => new MoreView(),
            _ => new StatusView(),
        };

        if (KeptSections.Contains(name))
            _kept[name] = page;

        ShowPage(page);
        Motion.Page(page);
    }

    /// <summary>Разделы, которые окно держит, а не строит заново (см. OnSection).</summary>
    private static readonly HashSet<string> KeptSections = ["status", "vpn", "desync", "tgproxy"];

    private readonly Dictionary<string, FrameworkElement> _kept = new(StringComparer.Ordinal);

    /// <summary>Tag открытого раздела.</summary>
    private string _section = "status";

    /// <summary>Переходит в раздел по его имени (Tag пункта меню); неизвестное имя игнорируется.</summary>
    public void GoTo(string name)
    {
        if (Items().FirstOrDefault(i => i.Tag as string == name) is { } item)
            item.IsChecked = true;
    }

    /// <summary>Раздел — на место разделов; спрятанные «Маршруты» остаются в окне.</summary>
    private void ShowPage(FrameworkElement page)
    {
        RoutesHost.Visibility = Visibility.Collapsed;
        Section.Visibility = Visibility.Visible;
        Section.Content = page;
    }

    /// <summary>
    /// Место раздела — им же будет страница «Главной»: для миниатюры в редакторе
    /// тем, чтобы она клала картинку на страницу тех же размеров (21.10, «миниатюра врёт»).
    /// </summary>
    /// <remarks>
    /// Размер всей области, а не <c>Section</c>: при открытых «Маршрутах»
    /// <c>Section</c> спрятан (21.10).
    /// </remarks>
    internal Size PageSize => SectionArea.RenderSize;

    /// <summary>
    /// Открывает раздел по имени из <c>Tag</c> пункта меню — для быстрых
    /// действий «Главной».
    /// </summary>
    /// <remarks>
    /// Отмечает пункт меню, а не подменяет содержимое напрямую: переход
    /// идёт тем же <see cref="OnSection"/>, и меню не показывает одно,
    /// когда видно другое.
    /// </remarks>
    public void Open(string section)
    {
        foreach (var item in Items())
        {
            if (item.Tag as string == section)
            {
                item.IsChecked = true;
                return;
            }
        }
    }

    /// <summary>Разделы по Ctrl+1…5 — в порядке бокового меню.</summary>
    private static readonly string[] Numbered = ["status", "vpn", "desync", "routes", "tgproxy"];

    /// <summary>
    /// Горячие клавиши: Ctrl+1…5 — разделы, Ctrl+Enter — запустить или остановить,
    /// F5 — проверить снова (на «Проверке блокировок»), Ctrl+F — поиск раздела.
    /// </summary>
    /// <remarks>
    /// Окном целиком, в Preview: поле ввода в фокусе иначе съело бы Ctrl+цифру.
    /// Своих команд у окна нет — клавиши зовут то же, что кнопки.
    /// </remarks>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);

        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        var page = (RoutesHost.Visibility == Visibility.Visible ? RoutesHost.Content : Section.Content) as FrameworkElement;

        if (ctrl && e.Key is >= Key.D1 and <= Key.D5)
            Open(Numbered[e.Key - Key.D1]);
        else if (ctrl && e.Key == Key.Enter && _onboarding is null)
        {
            _ = TogglePowerAsync("Ctrl+Enter");
        }
        else if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None && page is CheckView check)
            check.Rerun();
        else if (ctrl && e.Key == Key.F && page?.FindName("Search") is TextBox search)
        {
            search.Focus();
            search.SelectAll();
        }
        else
            return;

        e.Handled = true;
    }

    /// <summary>Все пункты бокового меню.</summary>
    private IEnumerable<RadioButton> Items() => NavList.Children.OfType<RadioButton>();

    /// <summary>
    /// Журнал — вкладка «Диагностики»: открывает её. Показать именно вкладку «Журнал»
    /// сможет сам раздел, когда у него появится такая вкладка.
    /// </summary>
    public void OpenLog()
    {
        Open("doctor");
        (Section.Content as DoctorView)?.ShowJournal();
    }

    private readonly DispatcherTimer _topDot = new() { Interval = TimeSpan.FromSeconds(3) };

    /// <summary>Номер текущего чтения состояния: ответ старшего чтения не перебивает свежий.</summary>
    private int _topDotStamp;

    /// <summary>
    /// Состояние обхода для кнопки и значений меню — по файлу состояния супервизора, как на «Обзоре»:
    /// своего мнения о движках у меню нет. Раз в три секунды, и только у окна на виду.
    /// </summary>
    /// <remarks>
    /// Сам файл читает фоновый поток: <see cref="SupervisorState.Load"/> умеет ждать в повторах,
    /// и раньше такой спящий цикл подвешивал поток интерфейса (идея «Чтение state.json на потоке
    /// интерфейса», сверка I-007 02.01). Логика значка не поменялась — уехал с потока только ввод-вывод.
    /// </remarks>
    private void ShowTopDot()
    {
        // Скрытому в трей и свёрнутому окну читать файл состояния каждые три секунды незачем.
        if (!IsVisible || WindowState == WindowState.Minimized)
            return;

        var stamp = ++_topDotStamp;

        Task.Run(() => ReadStateKey())
            .ContinueWith(t =>
            {
                // Тиканье каждые три секунды чтения друг друга не ждёт: устаревший ответ — мимо.
                if (t.IsFaulted || stamp != _topDotStamp)
                    return;

                ApplyTopState(t.Result);
            },
            TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Ключ цвета состояния из файла супервизора — для фонового потока (ShowTopDot).</summary>
    private static string ReadStateKey()
    {
        try
        {
            var state = SupervisorState.Load(SupervisorState.DefaultPath);

            return state is null || !state.IsSupervisorAlive() || state.Services.Count == 0 ? "Faint"
                : state.Services.All(s => s.Health == ServiceHealth.Healthy) ? "Success"
                : state.Services.Any(s => s.Health is ServiceHealth.Dead or ServiceHealth.Faulted) ? "Danger"
                : "Warn";
        }
        catch (Exception)
        {
            return "Faint";
        }
    }

    /// <summary>Применяет прочитанный ключ состояния к значку и меню — только в потоке интерфейса.</summary>
    private void ApplyTopState(string key)
    {
        _dotMode = ModeOf(key);

        // Состояния ещё нет, а запуск идёт (трей, автозапуск, Ctrl+Enter с другой страницы): кнопка
        // говорит «Запускается…», а не «Включить обход» — иначе щелчок по ней гасил поднимающиеся движки.
        if (_dotMode == FieldMode.Off && EngineControl.Coming)
            _dotMode = FieldMode.Starting;

        // Настройки вернули к тем, с которыми подняты движки, — ждать нечего. Прежде здесь
        // сверялся только режим, и после смены маршрута или DNS метка гасла сама (EngineInputs).
        if (_restartPending && !EngineInputs.Differs())
        {
            _restartPending = false;

            // Висящее предложение перезапуска больше не о чем — убираем и его.
            if (Toast.Visibility == Visibility.Visible && ToastAct.Visibility == Visibility.Visible && ToastAct.IsEnabled)
                HideToast();
        }

        // Движки остановлены или поднимаются заново (трей, автоподбор, меню «Выключить») —
        // новый запуск уже берёт свежие настройки, ждать перезапуска нечего.
        if (_dotMode is FieldMode.Off or FieldMode.Starting)
            _restartPending = false;

        ShowState();
    }

    /// <summary>
    /// Картинка темы, уложенная руками в редакторе (место и размер — доли окна, <see cref="SideArtLayout.Place"/>):
    /// края растворены, под ней градиент из фона в её цвет. Не уложена — фон темы как есть (BackdropLayer).
    /// </summary>
    /// <remarks>Владелец 02.12: «настройку как раньше, чтоб полностью настраивать, как помещать картинку».</remarks>
    private void ShowPlacedArt()
    {
        if (TryFindResource(HomePlacement.Key) is HomePlacement placed
            && TryFindResource("SideArt") is ImageBrush { ImageSource: System.Windows.Media.Imaging.BitmapSource image }
            && image.PixelHeight > 0 && Root.ActualWidth > 0 && Root.ActualHeight > 0)
        {
            double aspect = (double)image.PixelWidth / image.PixelHeight;
            var (left, top, width, height) = Zephyron.Core.Themes.SideArtLayout.Place(Root.ActualWidth, Root.ActualHeight, aspect, placed.X, placed.Y, placed.Size);
            var place = new Rect(left, top, width, height);

            PlacedGround.Fill = TryFindResource(HomePlacement.GroundKey) as Brush;

            if (!ReferenceEquals(_placedArtImage, image) || _placedArtBrush is null || _placedArtRect != place)
            {
                _placedArtImage = image;
                _placedArtRect = place;
                _placedArtBrush = new ImageBrush(image)
                {
                    Stretch = Stretch.Fill,
                    ViewportUnits = BrushMappingMode.Absolute,
                    Viewport = place,
                };
                _placedArtMask = HomePlacement.Feather(place);
            }

            PlacedArt.Fill = _placedArtBrush;
            PlacedArt.OpacityMask = _placedArtMask;
            PlacedGround.Visibility = PlacedArt.Visibility = Visibility.Visible;
        }
        else
        {
            _placedArtImage = null;
            _placedArtBrush = null;
            _placedArtMask = null;
            _placedArtRect = Rect.Empty;
            PlacedGround.Visibility = PlacedArt.Visibility = Visibility.Collapsed;
            PlacedGround.Fill = PlacedArt.Fill = null;
            PlacedArt.OpacityMask = null;
        }
    }

    private bool _placedArtQueued;
    private System.Windows.Media.Imaging.BitmapSource? _placedArtImage;
    private ImageBrush? _placedArtBrush;
    private Brush? _placedArtMask;
    private Rect _placedArtRect;

    private void QueuePlacedArt()
    {
        if (_placedArtQueued || Dispatcher.HasShutdownStarted)
            return;

        _placedArtQueued = true;
        var weak = new WeakReference<MainWindow>(this);
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            if (weak.TryGetTarget(out var window))
            {
                window._placedArtQueued = false;
                window.ShowPlacedArt();
            }
        }));
    }

    private bool _backdropUpdateQueued;

    private void QueueBackdropUpdate()
    {
        if (_backdropUpdateQueued || Dispatcher.HasShutdownStarted)
            return;

        _backdropUpdateQueued = true;
        var weak = new WeakReference<MainWindow>(this);
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            if (weak.TryGetTarget(out var window))
            {
                window._backdropUpdateQueued = false;
                BackdropVideo.Update();
            }
        }));
    }

    /// <summary>Режим слоя и знака по ключу цвета состояния (ShowTopDot).</summary>
    internal static FieldMode ModeOf(string key) => key switch
    {
        "Success" => FieldMode.Running,
        "Warn" => FieldMode.Degraded,
        "Danger" => FieldMode.Failed,
        _ => FieldMode.Off,
    };

    /// <summary>Режим от файла состояния (ShowTopDot) — пока «Главная» не навязала свой.</summary>
    private FieldMode _dotMode;

    private FieldMode? _fieldOverride;
    private DateTime _fieldOverrideUntil;

    /// <summary>
    /// Сколько навязанный «Запуск» держится, если «Главная» так и не сняла его: дольше
    /// её терпения к запуску (StatusView.StartupPatience, 90 с) — она продлевает его каждым тиком.
    /// </summary>
    private static readonly TimeSpan OverrideLife = TimeSpan.FromSeconds(120);

    /// <summary>Часы срока навязанного режима; тесты подменяют.</summary>
    internal Func<DateTime> Now = () => DateTime.UtcNow;

    /// <summary>
    /// «Главная» сообщает слою и знаку своё: <paramref name="mode"/> — навязанный режим
    /// (Starting на время запуска), <c>null</c> — вернуть режим по файлу состояния.
    /// </summary>
    internal void FieldPulse(FieldMode? mode)
    {
        _fieldOverride = mode;
        _fieldOverrideUntil = mode is null ? default : Now() + OverrideLife;
        ShowState();
    }

    /// <summary>Действующий режим: навязанный (не старше OverrideLife) или от файла состояния.</summary>
    private FieldMode EffectiveMode()
    {
        if (_fieldOverride is not null && Now() > _fieldOverrideUntil)
            _fieldOverride = null;

        return _fieldOverride ?? _dotMode;
    }

    /// <summary>Кнопка обхода и значения у пунктов меню — по действующему режиму.</summary>
    private void ShowState()
    {
        var mode = EffectiveMode();
        bool on = mode != FieldMode.Off;

        if (!_powerBusy)
        {
            // Движки поднимаются сами (автозапуск, трей, автоподбор): кнопка говорит это и крутится,
            // но остаётся нажимаемой — запуск можно прервать.
            bool starting = mode == FieldMode.Starting;
            PowerButton.Tag = starting ? "busy" : null;
            PowerButton.IsChecked = on;
            PowerButton.Content = starting ? "Запускается…" : on ? "Выключить обход" : "Включить обход";
            PowerButton.ToolTip = starting ? "Обход запускается. Нажмите, чтобы выключить · Ctrl+Enter" : $"{PowerButton.Content} · Ctrl+Enter";
        }

        bool pending = _restartPending && on && mode != FieldMode.Starting;
        RestartButton.ToolTip = pending ? _pendingSummary : null;
        RestartButton.Content = pending ? "Перезапустить: есть изменения" : "Перезапустить обход";

        AppSettings settings;

        try
        {
            settings = AppSettings.Load(AppSettings.DefaultPath);
        }
        catch (Exception)
        {
            return;
        }

        bool up = on || EngineControl.Coming;

        SetNavValue(NavVpn, up && settings.NeedsProxy ? "Вкл" : "Выкл", up && settings.NeedsProxy);
        SetNavValue(NavDesync, up && settings.NeedsDesync ? "Вкл" : "Выкл", up && settings.NeedsDesync);
        SetNavValue(NavTg, settings.TelegramProxy ? "Вкл" : "Выкл", settings.TelegramProxy);
        SetNavValue(NavDns, up ? (settings.UseRouterDns ? "Роутер" : DnsView.ShortName(settings)) : null, true);
        SetNavValue(NavRoutes, _routeCount is { } n and > 0 ? $"{n} {RouteWord(n)}" : null, true);
        RefreshNavTips();
    }

    private readonly Dictionary<RadioButton, (string? Text, bool On)> _navValues = [];

    // ----- Форма окна -----------------------------------------------------------------------

    /// <summary>Уже этой ширины заголовок теснит подписи: версия уходит, отступы меньше.</summary>
    private const double NarrowBelow = 1100;

    private bool? _narrow;

    /// <summary>
    /// Под размер окна подстраивается только заголовок: боковое меню всегда как в эталоне —
    /// 350 px со всеми подписями (владелец 01.12: меню при изменении окна не меняется).
    /// Работает, только когда порог пройден.
    /// </summary>
    private void ApplyShape()
    {
        double w = Root.ActualWidth;

        if (w <= 0)
            return;

        bool narrow = w < NarrowBelow;

        if (narrow == _narrow)
            return;

        _narrow = narrow;

        VersionLabel.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        ModeSwitch.Margin = new Thickness(0, 0, narrow ? 16 : 40, 0);
        UpdateBar.Padding = new Thickness(narrow ? 18 : 36, 0, narrow ? 18 : 36, 0);
        CloseButton.Margin = new Thickness(0, 0, narrow ? 8 : 25, 0);
    }

    /// <summary>Подсказки пунктов меню с горячей клавишей: «VPN · Ctrl+2».</summary>
    private void RefreshNavTips()
    {
        foreach (var item in Items())
        {
            int key = Array.IndexOf(Numbered, item.Tag as string);
            item.ToolTip = key >= 0 ? $"{item.Content} · Ctrl+{key + 1}" : null;
        }
    }

    /// <summary>Значение справа у пункта: акцентом, если включено, слабо — если нет; <c>null</c> — без значения.</summary>
    private void SetNavValue(RadioButton item, string? text, bool on)
    {
        if (_navValues.TryGetValue(item, out var seen) && seen == (text, on))
            return;

        _navValues[item] = (text, on);

        if (text is null)
        {
            Slots.SetValue(item, null);
            return;
        }

        var label = new TextBlock { Text = text, FontSize = 16 };
        label.SetResourceReference(TextBlock.ForegroundProperty, on ? "Accent" : "Faint");
        Slots.SetValue(item, label);
    }

    private static string RouteWord(int n) => (n % 100 is >= 11 and <= 14 ? 0 : n % 10) switch
    {
        1 => "маршрут",
        2 or 3 or 4 => "маршрута",
        _ => "маршрутов",
    };

    /// <summary>Сколько маршрутов у человека: считается при открытии окна и после правок, не по таймеру.</summary>
    private int? _routeCount;

    /// <summary>Значения у пунктов меню заново: сменили DNS.</summary>
    internal void RefreshNav() => ShowState();

    /// <summary>Пересчитывает число маршрутов для пункта меню (вне потока окна).</summary>
    public void RefreshRouteCount() => _ = RefreshRouteCountAsync(new WeakReference<MainWindow>(this));

    private static async Task RefreshRouteCountAsync(WeakReference<MainWindow> weak)
    {
        try
        {
            var count = await Task.Run(() =>
                Zephyron.Core.Services.ServiceCatalog.All.Count + UserRulesFile.Load().Entries.Count(e => e.Enabled));

            if (weak.TryGetTarget(out var window) && window.IsLoaded)
            {
                window._routeCount = count;
                window.ShowState();
            }
        }
        catch (Exception)
        {
            // Число — подпись у пункта меню: не посчиталось — пункт остаётся без неё.
        }
    }

    private void SaveMaximized()
    {
        // Свёрнутое не пишем: после разворота из панели задач вернётся прежнее.
        if (WindowState == WindowState.Minimized)
            return;

        WindowPlacement.Save(this);

        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);
            bool max = WindowState == WindowState.Maximized;

            if (settings.WindowMaximized != max)
                (settings with { WindowMaximized = max }).Save(AppSettings.DefaultPath);
        }
        catch (Exception)
        {
            // Не записалось — окно запомнит размер в следующий раз.
        }
    }

    /// <summary>Сколько уведомление висит, прежде чем уйти само.</summary>
    private static readonly TimeSpan ToastLife = TimeSpan.FromSeconds(14);

    private readonly DispatcherTimer _toastTimer = new();

    /// <summary>
    /// Предлагает перезапустить движки — если им есть что перезапускать.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Почти всё, что меняется в окне, вступает в силу перезапуском: маршрут,
    /// пресет, резолвер, сервер. Сказать об этом строкой в глубине раздела
    /// значит не сказать вовсе — её прочитают после того, как решат, что
    /// программа не работает.
    /// </para>
    /// <para>
    /// При остановленных движках уведомление не показывается: перезапускать
    /// нечего, и предложение сделать это было бы предложением без смысла.
    /// </para>
    /// <para>
    /// Само не перезапускает никогда. Движки несут весь трафик машины, и решать
    /// за человека, когда его оборвать, программа не вправе.
    /// </para>
    /// </remarks>
    public void OfferRestart(string what)
    {
        var state = SupervisorState.Load(SupervisorState.DefaultPath);

        if (state is null || !state.IsSupervisorAlive())
            return;

        // Изменение вернуло настройки к тем, с которыми движки подняты, — ждать нечего (EngineInputs).
        if (!EngineInputs.Differs())
            return;

        var sections = EngineInputs.PendingSummary();
        _pendingSummary = sections.Length == 0 ? null : $"Ждут перезапуска — {sections}";
        ToastTitle.Text = _pendingSummary ?? $"{what}. Изменения вступят в силу после перезапуска обхода";

        ToastAct.IsEnabled = true;
        ToastAct.Visibility = Visibility.Visible;
        ToastLater.Content = "Не сейчас";
        AutomationProperties.SetLiveSetting(Toast, AutomationLiveSetting.Polite);

        // Пока движки на старой настройке, панель не уходит сама; после «Не сейчас»
        // перезапуск остаётся в меню у кнопки обхода (ShowState) до перезапуска или остановки.
        _restartPending = true;
        ShowState();

        // Угасание от прошлого «Позже» могло ещё идти — снимаем, иначе оно
        // спрятало бы только что показанное.
        Toast.BeginAnimation(OpacityProperty, null);
        Toast.Visibility = Visibility.Visible;
        Motion.Arrive(Toast, dy: 8, ms: 180);
        _toastTimer.Stop();
        _toastArmed = false;
    }

    /// <summary>Движки ещё работают по старой настройке: слово в полосе — «Ждёт перезапуска».</summary>
    private bool _restartPending;
    private string? _pendingSummary;

    /// <summary>Отсчёт до ухода тоста идёт (его останавливает «Перезапускаю…» и наведённая мышь).</summary>
    private bool _toastArmed;

    private void ArmToast()
    {
        _toastArmed = true;
        _toastTimer.Stop();
        _toastTimer.Interval = ToastLife;
        _toastTimer.Start();
    }

    private void OnToastEnter(object sender, MouseEventArgs e) => _toastTimer.Stop();

    private void OnToastLeave(object sender, MouseEventArgs e)
    {
        if (_toastArmed && Toast.Visibility == Visibility.Visible)
            ArmToast();
    }

    private void OnToastLater(object sender, RoutedEventArgs e) => HideToast();

    /// <summary>
    /// Уведомление после обновления — звезда и канал, один раз на версию
    /// и только тем, кто скрыл карточку на «Обзоре» (UpdateGreeting).
    /// </summary>
    /// <remarks>
    /// Версия запоминается при каждом запуске, где она сменилась, — и когда
    /// уведомление показано, и когда нет (после мастера первого запуска):
    /// иначе следующий запуск той же версии принял бы её за новую.
    /// </remarks>
    private void ShowWhatsNewIfDue() => ShowWhatsNewIfDueAsync(new WeakReference<MainWindow>(this));

    private static async void ShowWhatsNewIfDueAsync(WeakReference<MainWindow> weak)
    {
        try
        {
            // Чуть погодя: при запуске окно и так двигается, и диалог потерялся бы среди прочего.
            await Task.Delay(TimeSpan.FromSeconds(1.5));

            // Окно спрятано в трее (автозапуск) — диалог не всплывает сам: покажется при следующем открытии.
            if (weak.TryGetTarget(out var window) && window.IsVisible)
                WhatsNewWindow.ShowIfDue(window);
        }
        catch (Exception)
        {
            // Не прочиталось или не записалось — без уведомления: программе оно не нужно.
        }
    }

    private static void OpenLink(string url) => Links.Open(url);

    private void HideToast()
    {
        _toastArmed = false;
        _toastTimer.Stop();
        Motion.Leave(Toast);
    }

    /// <summary>
    /// Останавливает движки и поднимает их заново.
    /// </summary>
    /// <remarks>
    /// Пауза между остановкой и запуском не для красоты: супервизор
    /// освобождает TUN и снимает фильтр не мгновенно, и запуск, начатый
    /// сразу, наткнулся бы на ещё живой адаптер.
    /// </remarks>
    private async void OnToastRestart(object sender, RoutedEventArgs e)
    {
        if (_powerBusy)
            return;

        ToastAct.IsEnabled = false;
        ToastTitle.Text = "Перезапускаю обход…";
        _toastArmed = false;
        _toastTimer.Stop();

        // Кнопка обхода говорит то же, что панель: перезапуск идёт.
        PowerBusy("Перезапускаю…");

        EngineOutcome outcome;
        try
        {
            outcome = await EngineControl.RestartAsync("«Перезапустить» в нижней панели", CancellationToken.None);
        }
        catch (Exception ex)
        {
            // async void: необработанное исключение уронило бы приложение.
            outcome = new(false, "Перезапуск не удался: " + ex.GetBaseException().Message);
        }
        finally
        {
            PowerBusy(null);
            ShowTopDot();
        }

        if (!outcome.Ok)
        {
            ToastTitle.Text = outcome.Message;
            ToastAct.IsEnabled = true;
            AutomationProperties.SetLiveSetting(Toast, AutomationLiveSetting.Assertive);

            return;
        }

        // Перезапуск применил настройку, но не к уже открытой вкладке: браузер держит прежние
        // соединения (HTTP/2, QUIC) и ответы DNS (совет из вики Zapret GUI, 27.09).
        ToastTitle.Text = "Обход перезапущен. Открытые вкладки браузера обновите через Ctrl+F5";
        _restartPending = false;
        ShowState();
        ToastAct.Visibility = Visibility.Collapsed;
        ToastLater.Content = "Хорошо";
        AutomationProperties.SetLiveSetting(Toast, AutomationLiveSetting.Polite);

        ArmToast();
    }

    // ----- Заголовок окна -------------------------------------------------------------------

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>Крестик прячет окно в трей (OnClosing), программа не закрывается.</summary>
    private void OnCloseWindow(object sender, RoutedEventArgs e) => Close();

    /// <summary>Развёрнутое окно выступает за экран на рамку изменения размера: отступ, чтобы заголовок не срезало.</summary>
    private void FitMaximized() =>
        Root.Margin = WindowState == WindowState.Maximized ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);

    private const int WmNcHitTest = 0x0084;
    private const int WmNcLButtonDown = 0x00A1;
    private const int WmNcLButtonUp = 0x00A2;
    private const int HtMaxButton = 9;

    /// <summary>
    /// Кнопка «Развернуть» для Windows 11 — HTMAXBUTTON: по наведению на неё открываются раскладки привязки окна.
    /// </summary>
    /// <remarks>
    /// Нажатие приходит не мышью WPF, а как неклиентское, поэтому разворачивает окно само (WM_NCLBUTTONUP).
    /// </remarks>
    private nint OnWndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        switch (msg)
        {
            case WmNcHitTest when OverMaxButton(lParam):
                MaxButton.Tag = "Hot";
                handled = true;

                return HtMaxButton;

            case WmNcHitTest:
                MaxButton.Tag = null;
                break;

            case WmNcLButtonDown when wParam == HtMaxButton:
                handled = true;
                break;

            case WmNcLButtonUp when wParam == HtMaxButton:
                handled = true;
                OnMaximize(MaxButton, new RoutedEventArgs());
                break;
        }

        return 0;
    }

    private bool OverMaxButton(nint lParam)
    {
        if (!MaxButton.IsVisible || MaxButton.ActualWidth <= 0)
            return false;

        // lParam — экранные координаты (пары знаковых 16 бит), как и PointToScreen.
        int x = (short)(lParam.ToInt64() & 0xFFFF), y = (short)((lParam.ToInt64() >> 16) & 0xFFFF);

        var a = MaxButton.PointToScreen(new Point(0, 0));
        var b = MaxButton.PointToScreen(new Point(MaxButton.ActualWidth, MaxButton.ActualHeight));

        return x >= Math.Min(a.X, b.X) && x < Math.Max(a.X, b.X) && y >= Math.Min(a.Y, b.Y) && y < Math.Max(a.Y, b.Y);
    }

    private void OnUiMode(object sender, RoutedEventArgs e) => App.SetAdvanced(ReferenceEquals(sender, UiAdvanced));

    private void ShowUiMode(bool advanced)
    {
        UiSimple.IsChecked = !advanced;
        UiAdvanced.IsChecked = advanced;
    }

    private void OnAdvancedChanged(bool advanced)
    {
        Dispatcher.InvokeAsync(() =>
        {
            ShowUiMode(advanced);
            ApplyShape();

            // Открыта страница только для опытных, а включили простой — на «Обзор».
            if (!advanced && _section is "hosts" or "watch" or "dns")
                GoTo("status");
        });
    }

    // ----- Кнопка обхода и меню режима --------------------------------------------------------

    private bool _powerBusy;

    /// <summary>
    /// Кнопка обхода занята делом: подпись говорит каким («Перезапускаю…»), обводка крутится;
    /// <c>null</c> — дело кончено, подпись вернёт <see cref="ShowState"/>.
    /// </summary>
    /// <remarks>
    /// Отчёт пользователя 29.11: «Перезапустить» нажимали трижды за минуту — бледная кнопка
    /// без слов не говорила, идёт ли перезапуск.
    /// </remarks>
    private void PowerBusy(string? doing)
    {
        _powerBusy = doing is not null;
        PowerButton.IsEnabled = doing is null;
        PowerButton.Tag = doing is null ? null : "busy";
        PowerBusyAnimation(PowerButton, doing is not null);

        if (doing is not null)
        {
            PowerButton.Content = doing;
            PowerButton.ToolTip = doing;
        }
    }

    private async void OnPower(object sender, RoutedEventArgs e) => await TogglePowerAsync("кнопка в боковом меню");

    private static TranslateTransform? PowerSpecularTransform(ToggleButton button) =>
        button.Template.FindName("SpecularMove", button) as TranslateTransform;

    /// <summary>Visible transition feedback that remains available when decorative motion is disabled.</summary>
    private static void PowerBusyAnimation(ToggleButton button, bool active)
    {
        if (button.Template.FindName("Specular", button) is not Border specular
            || PowerSpecularTransform(button) is not { } move)
            return;

        var spin = button.Template.FindName("Spin", button) as RotateTransform;
        specular.BeginAnimation(UIElement.OpacityProperty, null);
        move.BeginAnimation(TranslateTransform.XProperty, null);
        move.BeginAnimation(TranslateTransform.YProperty, null);
        spin?.BeginAnimation(RotateTransform.AngleProperty, null);

        if (!active)
        {
            specular.Opacity = 0;
            move.X = 0;
            move.Y = 0;
            return;
        }

        specular.Opacity = 0;
        var shine = new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromMilliseconds(900),
            RepeatBehavior = RepeatBehavior.Forever,
        };
        shine.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        shine.KeyFrames.Add(new EasingDoubleKeyFrame(0.52, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(320))));
        shine.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(900))));
        specular.BeginAnimation(UIElement.OpacityProperty, shine);

        move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-180, 180,
            TimeSpan.FromMilliseconds(900))
        {
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
        });

        spin?.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360,
            TimeSpan.FromMilliseconds(1200)) { RepeatBehavior = RepeatBehavior.Forever });
    }

    private void OnPowerMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not ToggleButton button || button.ActualWidth <= 0 || button.ActualHeight <= 0)
            return;

        var move = PowerSpecularTransform(button);
        if (move is null)
            return;

        var point = e.GetPosition(button);
        move.BeginAnimation(TranslateTransform.XProperty, null);
        move.BeginAnimation(TranslateTransform.YProperty, null);
        move.X = Math.Clamp(point.X - button.ActualWidth / 2, -button.ActualWidth / 2, button.ActualWidth / 2);
        move.Y = Math.Clamp(point.Y - button.ActualHeight / 2, -button.ActualHeight / 2, button.ActualHeight / 2);
    }

    private void OnPowerMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is not ToggleButton button || PowerSpecularTransform(button) is not { } move)
            return;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
    }

    /// <summary>Включить обход или выключить: та же логика, что в трее, и Ctrl+Enter.</summary>
    private async Task TogglePowerAsync(string who)
    {
        if (_powerBusy)
            return;

        bool stopping = EffectiveMode() != FieldMode.Off || EngineControl.IsRunning;
        PowerBusy(stopping ? "Выключаю…" : "Запускаю…");
        // Пока операция идёт, намерение уже принято. Показываем включённое
        // состояние и для запуска, иначе подпись «Запускаю…» соседствует с
        // видом выключенной кнопки.
        PowerButton.IsChecked = true;

        // Сборка списков и конфигурации может занять несколько секунд. Отдаём
        // первый кадр WPF до этой работы, чтобы обводка и подпись появлялись
        // сразу после щелчка, а не только после завершения подготовки.
        await Dispatcher.Yield(DispatcherPriority.Render);

        try
        {
            var outcome = await EngineControl.ToggleAsync(who, CancellationToken.None);

            if (!outcome.Ok)
                Notify(outcome.Message);
        }
        catch (Exception ex)
        {
            Notify((stopping ? "Остановить не удалось: " : "Запустить не удалось: ") + ex.GetBaseException().Message);
        }
        finally
        {
            PowerBusy(null);
            ShowTopDot();
        }
    }

    /// <remarks>
    /// Второе нажатие закрывает меню (владелец 01.12). Пока меню открыто, стрелка не ловит мышь:
    /// щелчок по ней — щелчок мимо меню, оно закрывается само (StaysOpen="False") и не
    /// открывается тут же снова тем же Click, как было.
    /// </remarks>
    private void OnModeMenuOpened(object? sender, EventArgs e)
    {
        PowerMoreButton.Tag = "open";
        PowerMoreButton.IsHitTestVisible = false;
    }

    private void OnModeMenuClosed(object? sender, EventArgs e)
    {
        PowerMoreButton.Tag = null;
        PowerMoreButton.IsHitTestVisible = true;
    }

    private void OnPowerMore(object sender, RoutedEventArgs e)
    {
        // С клавиатуры (Enter, пробел) кнопка нажимается и при открытом меню — тогда закрываем.
        if (ModeMenu.IsOpen)
        {
            ModeMenu.IsOpen = false;
            return;
        }

        try
        {
            var settings = AppSettings.Load(AppSettings.DefaultPath);
            var current = Zephyron.Core.Rules.WorkModes.Of(settings.Engines);

            foreach (var radio in new[] { ModeDesync, ModeTunnel, ModeRoute })
            {
                var mode = Enum.Parse<Zephyron.Core.Rules.WorkMode>((string)radio.Tag);
                radio.IsChecked = current == mode;
                radio.IsEnabled = current == mode || Zephyron.Core.Rules.WorkModes.CanChoose(settings, mode);
            }
        }
        catch (Exception)
        {
            // Настройки не прочитались — меню покажет режимы как есть.
        }

        RestartButton.IsEnabled = EngineControl.IsRunning;
        ModeMenu.IsOpen = true;
    }

    private async void OnMode(object sender, RoutedEventArgs e)
    {
        ModeMenu.IsOpen = false;

        if (sender is not RadioButton { Tag: string tag } || _powerBusy)
            return;

        var mode = Enum.Parse<Zephyron.Core.Rules.WorkMode>(tag);
        PowerBusy("Меняю режим…");

        try
        {
            var outcome = await EngineControl.ChooseModeAsync(mode, "боковое меню", CancellationToken.None);

            Notify(outcome.Ok ? $"Режим «{Zephyron.Core.Rules.WorkModes.Name(mode)}»" : outcome.Message);
        }
        catch (Exception ex)
        {
            Notify("Режим не сменился: " + ex.GetBaseException().Message);
        }
        finally
        {
            PowerBusy(null);
            ShowTopDot();
        }
    }

    private async void OnRestart(object sender, RoutedEventArgs e)
    {
        ModeMenu.IsOpen = false;

        if (_powerBusy || !EngineControl.IsRunning)
            return;

        PowerBusy("Перезапускаю…");

        try
        {
            var outcome = await EngineControl.RestartAsync("боковое меню: перезапуск", CancellationToken.None);

            if (outcome.Ok)
                _restartPending = false;

            Notify(outcome.Ok ? "Обход перезапущен — соединения обновятся за пару секунд" : outcome.Message);
        }
        catch (Exception ex)
        {
            Notify("Перезапустить не удалось: " + ex.GetBaseException().Message);
        }
        finally
        {
            PowerBusy(null);
            ShowTopDot();
        }
    }

    /// <summary>Выход с остановкой обхода — как «Выйти и выключить» в трее.</summary>
    private void OnQuit(object sender, RoutedEventArgs e)
    {
        ModeMenu.IsOpen = false;
        TrayIcon.Exit(stopEngines: true);
    }

    // ----- Низ меню ---------------------------------------------------------------------------

    private void OnDonate(object sender, RoutedEventArgs e) => DonateMenu.Show(sender);

    private void OnTelegram(object sender, RoutedEventArgs e) => OpenLink(About.Telegram);

    /// <summary>«Нашли баг?» — страница ошибок проекта (отчёт для неё собирает «Диагностика»).</summary>
    private void OnBug(object sender, RoutedEventArgs e) => BugWindow.Show(this);

    // ----- Затемнение и короткие сообщения ----------------------------------------------------

    private int _scrims;

    /// <summary>
    /// Затемняет окно, пока открыто модальное окно: <c>SetScrim(true)</c> перед <c>ShowDialog</c>,
    /// <c>SetScrim(false)</c> после. Считает вложенные — слой уходит, когда закрыто последнее.
    /// </summary>
    public void SetScrim(bool on)
    {
        _scrims = Math.Max(0, _scrims + (on ? 1 : -1));
        Scrim.Visibility = _scrims > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(4) };

    /// <summary>Короткое сообщение внизу по центру; уходит само.</summary>
    public void Notify(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        NoticeText.Text = text;
        Notice.Visibility = Visibility.Visible;
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    internal static string Version()
    {
        var version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion.Split('+')[0]
            ?? "—";

        return Build() is { } build ? $"{version} ({build})" : version;
    }

    /// <summary>
    /// Номер сборки — только у собранного своими руками.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Нужен затем, что версия при разработке не меняется днями, а собирают
    /// по десять раз за вечер: глядя на «0.5.8», не отличить свежую сборку
    /// от той, что осталась с прошлого захода. Отсюда и вопросы вроде
    /// «я пересобрал, а изменилось ли что-нибудь».
    /// </para>
    /// <para>
    /// Файл пишет <c>build.cmd</c> и только он. В поставку номер попасть
    /// не может по построению: <c>pack.cmd</c> собирает архив из свежей
    /// публикации, где этого файла нет, — то есть скрывать его отдельно
    /// не требуется, достаточно не создавать.
    /// </para>
    /// </remarks>
    private static string? Build()
    {
        try
        {
            var path = Path.Combine(Zephyron.Core.InstallRoot.AppFolder, "build-number.txt");

            if (!File.Exists(path))
                return null;

            var number = File.ReadAllText(path).Trim();

            return number.Length is > 0 and < 12 ? number : null;
        }
        catch (Exception)
        {
            // Номер сборки — удобство разработчика. Его отсутствие
            // не повод не показать окно.
            return null;
        }
    }

}
