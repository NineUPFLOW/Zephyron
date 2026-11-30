using System.Windows;
using System.Windows.Controls;
using Zephyron.Core;
using Zephyron.Core.Rules;
using Zephyron.Proxy;

namespace Zephyron.Gui.Views;

/// <summary>
/// «Параметры VPN» отдельным окном (владелец 21.09: настройки не должны оттеснять список подписок).
/// </summary>
/// <remarks>
/// Простые строки видны всегда; то, что нужно опытным (kill switch, проверка серверов, группы,
/// дробление, память замеров), лежит в блоке с AdvVisible. Каждая запись перечитывает настройки
/// перед сохранением: окно живёт, пока его не закрыли, и чужую правку (вкладка, консоль) нельзя
/// затирать устаревшим снимком.
/// </remarks>
public partial class TunnelSettingsWindow : Window
{
    /// <summary>Что-нибудь изменилось, и движки стоит перезапустить.</summary>
    public bool Changed { get; private set; }

    public TunnelSettingsWindow()
    {
        InitializeComponent();
        StatusLook.Attach(StatusBox, Status, StatusMark);

        // Не выше рабочей области экрана: при масштабе интерфейса низ с кнопкой уходил под панель задач.
        MaxHeight = Math.Min(MaxHeight, SystemParameters.WorkArea.Height - 40);

        Show(AppSettings.Load(AppSettings.DefaultPath));
    }

    /// <summary>Пояснение под строкой — пустое прячется целиком.</summary>
    private static void Line(TextBlock line, string text)
    {
        line.Text = text;
        line.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Show(AppSettings settings)
    {
        var engines = settings.Engines;

        MeasureOnStart.IsChecked = settings.MeasureOnStart;
        StableSwitch.IsChecked = settings.StableFirst;
        RefreshNoLive.IsChecked = settings.RefreshSubscriptionWhenNoLiveExits;

        HideVpn.IsChecked = settings.HideVpnFromRussianApps;

        // Сказать, когда включённое ничего не делает: «без исключений» отбрасывает все правила «напрямую».
        Line(HideVpnLine, !engines.Tunnel
            ? "Работает, пока туннель включён."
            : engines.IgnoreExclusions && settings.HideVpnFromRussianApps
                ? "Сейчас не работает: включено «Всё через VPN, без исключений»."
                : string.Empty);

        Replace.IsChecked = settings.ReplaceSilentServer;

        // Замену ищет проверка текущего сервера; выключена — сказать, а не молчать.
        Line(ReplaceLine, TunnelPaths.Of(settings) == TunnelPath.Warp
            ? "Сейчас выход — WARP; выбор сервера действует, когда туннель идёт через VPN."
            : settings.ExitCheckSeconds <= 0
                ? "Проверка текущего сервера выключена, замену искать некому. Включите её ниже."
                : string.Empty);

        // Выбор «не пускать» — kill switch (весь трафик) либо выключенный обход; иначе — обход.
        bool stop = settings.KillSwitch || !settings.BypassWhenTunnelDead;
        KillStop.IsChecked = stop;
        KillDirect.IsChecked = !stop;

        KillNote.Text = settings.KillSwitch
            ? "Пока VPN не работает, мимо него не уйдёт ничего, кроме самой программы и локальной сети."
            : stop
                ? "Сайты из «Через VPN» подождут, пока VPN вернётся — провайдер их не увидит."
                : "Если выходы не отвечают три проверки подряд, трафик пойдёт мимо VPN, с домашнего адреса. "
                    + "Вернётся в VPN сам, как только выход оживёт.";

        Verify.IsChecked = settings.VerifyTraffic;

        Russian.IsChecked = engines.IgnoreExclusions;

        // Без туннеля везти некуда: живой выключатель обещал бы действие, которого не будет.
        Russian.IsEnabled = engines.Tunnel;

        bool selective = settings.SelectiveRouting == true;
        Selective.IsChecked = selective;

        Line(SelectiveLine, selective
            ? TunnelPaths.Of(settings) == TunnelPath.Warp ? "Сейчас не работает: туннель идёт через WARP, группы работают с VPN." : string.Empty
            : settings.Pools.Count > 0
                ? $"Заведённые группы ({settings.Pools.Count}) сохранены, но не действуют: сайты идут через любые серверы."
                : string.Empty);

        DeadPool.IsChecked = settings.DeadPoolToDefault;
        DeadPool.IsEnabled = selective;

        FakeIpMemory.IsChecked = settings.FakeIpMemory;

        ShowChecks(settings);
    }

    /// <summary>Показ идёт — изменение выбора не запись.</summary>
    private bool _showingChecks;

    /// <summary>Ставит выпадающие списки проверки серверов по настройкам.</summary>
    /// <remarks>
    /// Значение, которого нет в списке (правлено руками в файле), ставит ближайшее —
    /// иначе список показал бы пустоту при работающей настройке.
    /// </remarks>
    private void ShowChecks(AppSettings settings)
    {
        _showingChecks = true;

        try
        {
            Choose(ExitCheckChoice, settings.ExitCheckSeconds);
            Choose(FullCheckChoice, settings.FullCheckMinutes);
            Choose(MemoryChoice, settings.ServerMemoryDays);
            Choose(PingTimeoutChoice, settings.PingTimeoutSeconds);

            ShowMemory();

            FragmentChoice.SelectedItem = FragmentChoice.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => (string)i.Tag == settings.TlsFragment.ToString()) ?? FragmentChoice.Items[0];

            // Адрес проверки: два известных — пунктами, прочее — «другой адрес» с полем;
            // пустой или негодный в файле — Cloudflare, как и считает Ping.
            var url = Ping.UrlOf(settings);
            string tag = url == Ping.Cloudflare ? "cloudflare" : url == Ping.Google ? "google" : "own";

            PingChoice.SelectedItem = PingChoice.Items.OfType<ComboBoxItem>().First(i => (string)i.Tag == tag);
            PingOwnRow.Visibility = tag == "own" ? Visibility.Visible : Visibility.Collapsed;
            PingOwn.Text = tag == "own" ? url : string.Empty;
        }
        finally
        {
            _showingChecks = false;
        }

        static void Choose(ComboBox box, int value) =>
            box.SelectedItem = box.Items.OfType<ComboBoxItem>()
                .OrderBy(i => Math.Abs(int.Parse((string)i.Tag) - value))
                .First();
    }

    private void OnCheckSetting(object sender, SelectionChangedEventArgs e)
    {
        if (_showingChecks || !IsLoaded)
            return;

        static int Value(ComboBox box) =>
            box.SelectedItem is ComboBoxItem { Tag: string tag } ? int.Parse(tag) : -1;

        Save(s => s with
        {
            ExitCheckSeconds = Value(ExitCheckChoice) is >= 0 and var sec ? sec : s.ExitCheckSeconds,
            FullCheckMinutes = Value(FullCheckChoice) is > 0 and var min ? min : s.FullCheckMinutes,
            ServerMemoryDays = Value(MemoryChoice) is >= 0 and var days ? days : s.ServerMemoryDays,
            PingTimeoutSeconds = Value(PingTimeoutChoice) is > 0 and var wait ? wait : s.PingTimeoutSeconds,
        }, "Проверка серверов изменена.");
    }

    /// <summary>Что сейчас в памяти замеров: сколько серверов и самая давняя проверка.</summary>
    private void ShowMemory()
    {
        var memory = ServerHealthCache.Load();

        MemoryLine.Text = memory.OldestCheck() is { } oldest
            ? $"Серверов в памяти: {memory.Count}, самая давняя проверка — {oldest.ToLocalTime():dd.MM в HH:mm}."
            : "Пока пусто: серверы ещё не проверялись.";
    }

    /// <summary>«Стереть» — вся память замеров разом.</summary>
    private void OnClearMemory(object sender, RoutedEventArgs e)
    {
        try
        {
            ServerMemory.ClearAll();
            ShowMemory();

            Changed = true;
            Status.Text = "Память замеров очищена: задержки появятся после следующего замера, "
                + "список серверов станет прежним после следующего запуска движков.";
        }
        catch (Exception ex)
        {
            Status.Text = "Очистить не удалось: " + ex.GetBaseException().Message;
        }
    }

    /// <summary>
    /// Записывает выбор движков через <see cref="AppSettings.With(EngineChoice)"/>, а не правкой полей:
    /// тот пишет заодно и выведенный режим, на языке которого говорят конфиг, отчёты и консоль.
    /// </summary>
    private void Choose(Func<EngineChoice, EngineChoice> change, string said) =>
        Save(s => s.With(change(s.Engines)), said);

    private void OnRussian(object sender, RoutedEventArgs e) =>
        Choose(c => c with { IgnoreExclusions = Russian.IsChecked == true },
            Russian.IsChecked == true
                ? "Всё пойдёт через туннель, исключения не работают."
                : "Исключения снова работают: «напрямую» и «десинк» идут мимо туннеля.");

    private void OnHideVpn(object sender, RoutedEventArgs e) =>
        Save(s => s with { HideVpnFromRussianApps = HideVpn.IsChecked == true },
            HideVpn.IsChecked == true
                ? "У российских приложений будет домашний адрес: двенадцать имён пойдут напрямую."
                : "Имена, по которым приложения узнают адрес, снова идут по общим правилам.");

    private void OnReplace(object sender, RoutedEventArgs e) =>
        Save(s => s with { ReplaceSilentServer = Replace.IsChecked == true },
            Replace.IsChecked == true
                ? "Для выбранного сервера будет искаться замена, пока он молчит."
                : "Выбранный сервер не заменяется: пока он молчит, туннель ждёт его.");

    private void OnFakeIpMemory(object sender, RoutedEventArgs e) =>
        Save(s => s with { FakeIpMemory = FakeIpMemory.IsChecked == true },
            FakeIpMemory.IsChecked == true
                ? "Подставные адреса имён «через VPN» сохранятся после перезапуска движков."
                : "После перезапуска движков подставные адреса выдаются заново.");

    private void OnSelective(object sender, RoutedEventArgs e) =>
        Save(s => s with { SelectiveRouting = Selective.IsChecked == true },
            Selective.IsChecked == true
                ? "Группы серверов включены: они на вкладке VPN, ниже подписок."
                : "Группы серверов выключены: сайты «через VPN» идут через любые серверы.");

    private void OnDeadPool(object sender, RoutedEventArgs e) =>
        Save(s => s with { DeadPoolToDefault = DeadPool.IsChecked == true },
            DeadPool.IsChecked == true
                ? "Молчащая группа передаст свои сайты общему выходу."
                : "Молчащая группа ждёт: её сайты не открываются, пока она молчит.");

    private void OnVerify(object sender, RoutedEventArgs e)
    {
        bool on = Verify.IsChecked == true;

        Save(s => s with { VerifyTraffic = on },
            on
                ? "Проверка трафика включена: молчащий туннель будет заметен."
                : "Проверка трафика выключена: о туннеле судят по открытому порту.");
    }

    /// <summary>«Не пускать»: kill switch (он работает при «Весь трафик через VPN») и обход выключен.</summary>
    private void OnKillStop(object sender, RoutedEventArgs e) =>
        Save(s => s with { KillSwitch = s.Engines.TunnelTakesAll, BypassWhenTunnelDead = false },
            "Пока VPN не работает, сайты напрямую не пойдут.");

    private void OnKillDirect(object sender, RoutedEventArgs e) =>
        Save(s => s with { KillSwitch = false, BypassWhenTunnelDead = true },
            "Если VPN не работает, трафик пойдёт напрямую.");

    private void OnStable(object sender, RoutedEventArgs e) =>
        Save(s => s with { StableFirst = StableSwitch.IsChecked == true },
            StableSwitch.IsChecked == true
                ? "Стабильные серверы выше: мигающие — в конце списка."
                : "Только по отклику: нестабильные серверы наравне с остальными.");

    private void OnFragment(object sender, SelectionChangedEventArgs e)
    {
        if (_showingChecks || !IsLoaded
            || FragmentChoice.SelectedItem is not ComboBoxItem { Tag: string tag }
            || !Enum.TryParse<TlsFragment>(tag, out var mode))
        {
            return;
        }

        Save(s => s with { TlsFragment = mode },
            mode switch
            {
                TlsFragment.Records => "Начало TLS-соединения с сервером будет разбито на несколько записей.",
                TlsFragment.Packets => "Начало TLS-соединения с сервером будет разбито на несколько пакетов, подключение станет медленнее.",
                _ => "Дробление выключено: соединение с сервером начинается напрямую.",
            });
    }

    private void OnPingChoice(object sender, SelectionChangedEventArgs e)
    {
        if (_showingChecks || !IsLoaded || PingChoice.SelectedItem is not ComboBoxItem { Tag: string tag })
            return;

        // «Другой адрес» — сперва поле: пишется по «Запомнить», когда адрес введён.
        if (tag == "own")
        {
            PingOwnRow.Visibility = Visibility.Visible;
            PingOwn.Focus();
            Status.Text = "Введите адрес и нажмите «Запомнить».";
            return;
        }

        var url = tag == "google" ? Ping.Google : Ping.Cloudflare;

        Save(s => s with { PingUrl = url == Ping.Cloudflare ? null : url }, $"Адрес проверки — {url}.");
    }

    private void OnPingOwn(object sender, RoutedEventArgs e)
    {
        var url = PingOwn.Text.Trim();

        if (!Ping.IsUrl(url))
        {
            Status.Text = "Нужен полный адрес на http или https, например http://cp.cloudflare.com/generate_204.";
            return;
        }

        Save(s => s with { PingUrl = url }, $"Адрес проверки — {url}.");
    }

    private void OnPingOwnKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
            OnPingOwn(sender, e);
    }

    private void OnMeasureOnStart(object sender, RoutedEventArgs e)
    {
        bool on = MeasureOnStart.IsChecked == true;

        Save(s => s with { MeasureOnStart = on },
            on
                ? "Серверы будут замеряться сами через минуту после запуска программы."
                : "Серверы замеряются только кнопкой «Замерить все».");
    }

    private void OnRefreshNoLive(object sender, RoutedEventArgs e)
    {
        bool on = RefreshNoLive.IsChecked == true;

        Save(s => s with { RefreshSubscriptionWhenNoLiveExits = on },
            on
                ? "Когда живых серверов не останется, подписка перечитается сама, но не чаще раза в 30 минут."
                : "Подписка перечитывается как раньше: при запуске движков, на вкладке VPN и по кнопке «Обновить».");
    }

    /// <summary>
    /// Пишет изменение и говорит о нём. Настройки перечитываются перед каждой записью, а не держатся в поле.
    /// </summary>
    private void Save(Func<AppSettings, AppSettings> change, string said)
    {
        try
        {
            var next = change(AppSettings.Load(AppSettings.DefaultPath));

            next.Save(AppSettings.DefaultPath);
            Show(next);

            Changed = true;
            Status.Text = said + " Вступит в силу после следующего запуска движков.";
        }
        catch (Exception ex)
        {
            // Переключатель уже щёлкнули — показываем то, что реально записано.
            try
            {
                Show(AppSettings.Load(AppSettings.DefaultPath));
            }
            catch (Exception)
            {
            }

            Status.Text = "Не записалось: " + ex.GetBaseException().Message;
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
