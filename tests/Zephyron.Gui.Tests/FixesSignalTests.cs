using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Xunit;
using Zephyron.Core;
using Zephyron.Gui.Views;
using Zephyron.Supervisor;

namespace Zephyron.Gui.Tests;

/// <summary>Исправления редизайна «Сигнал»: ореол после Lite, срок «Запуска», текст «Сбой», тон событий, метка трея, черта, слой частиц.</summary>
public sealed class FixesSignalTests
{
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void Close(MainWindow window)
    {
        App.Exiting = true;

        try
        {
            window.Close();
        }
        finally
        {
            App.Exiting = false;
        }
    }

    /// <summary>Кнопка обхода в боковом меню показывает «включён» — режим не «Выключен».</summary>
    private static bool PowerOn(MainWindow window) => ((System.Windows.Controls.Primitives.ToggleButton)window.FindName("PowerButton")).IsChecked == true;

    private static void ShowState(MainWindow window) =>
        typeof(MainWindow).GetMethod("ShowState", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);

    // 1
    [Fact]
    public void Glow_returns_after_starting_in_Lite() => Sta.Run(() =>
    {
        try
        {
            Motion.Use(new AppSettings { Effects = EffectsProfile.Lite });

            var btn = new Button { Content = "x" };
            Glow.SetRadius(btn, 10);
            var window = new Window { Content = btn, ShowActivated = false };
            window.Show();
            Pump();

            try
            {
                Assert.Null(btn.Effect);

                Motion.Use(new AppSettings { Effects = EffectsProfile.Balanced });
                Pump();

                Assert.True(btn.Effect is DropShadowEffect, "ореол не вернулся после Lite");
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            Motion.Use(new AppSettings());
        }
    });

    // 2
    [Fact]
    public void FieldPulse_Starting_outlives_StartupPatience_until_released() => Sta.Run(() =>
    {
        Motion.Use(new AppSettings { Effects = EffectsProfile.Full });

        var window = new MainWindow { ShowActivated = false };
        var t0 = DateTime.UtcNow;
        var now = t0;
        window.Now = () => now;

        try
        {
            window.FieldPulse(FieldMode.Starting);

            // Дольше прежних 30 с и дольше терпения «Главной» (90 с) — без продлений.
            now = t0.AddSeconds(95);
            ShowState(window);
            Assert.True(PowerOn(window));

            // Тик ShowStarting продлевает срок.
            window.FieldPulse(FieldMode.Starting);
            now = t0.AddSeconds(200);
            ShowState(window);
            Assert.True(PowerOn(window));

            window.FieldPulse(null);
            Assert.False(PowerOn(window));
        }
        finally
        {
            Close(window);
        }
    });

    [Fact]
    public void Power_button_shows_committed_state_while_starting() => Sta.Run(() =>
    {
        Motion.Use(new AppSettings { Animations = false, Effects = EffectsProfile.Lite });
        var window = new MainWindow { ShowActivated = false };
        var button = (System.Windows.Controls.Primitives.ToggleButton)window.FindName("PowerButton");
        var busy = typeof(MainWindow).GetMethod("PowerBusy", BindingFlags.Instance | BindingFlags.NonPublic)!;
        window.ApplyTemplate();
        button.ApplyTemplate();

        try
        {
            busy.Invoke(window, ["Запускаю…"]);
            button.IsChecked = true;

            Assert.Equal("busy", button.Tag);
            Assert.Equal("Запускаю…", button.Content);
            Assert.True(button.IsChecked);
            Assert.False(button.IsEnabled);
            var specular = button.Template.FindName("Specular", button) as System.Windows.Controls.Border;
            Assert.NotNull(specular);
            Assert.True(specular!.HasAnimatedProperties);

            busy.Invoke(window, [null]);
            Assert.Null(button.Tag);
            Assert.True(button.IsEnabled);
            Assert.False(specular.HasAnimatedProperties);
        }
        finally
        {
            Close(window);
            Motion.Use(new AppSettings());
        }
    });

    [Fact]
    public void AutoPick_write_summary_keeps_the_real_refusal_reason()
    {
        var text = AutoPickWindow.WriteOutcomeSummary(1,
            ["часть выключена в «Маршрутах» — не трогаю", "перекрыто правилом config/lists/youtube.txt"]);

        Assert.Contains("не записано 2", text);
        Assert.Contains("часть выключена", text);
        Assert.Contains("перекрыто правилом", text);
        Assert.DoesNotContain("перекрыты другими правилами", text);
    }

    [Fact]
    public void Preset_survey_can_be_limited_to_YouTube()
    {
        var targets = new[]
        {
            new PickTarget("YouTube", "www.youtube.com"),
            new PickTarget("YouTube", "rr1---sn-video.googlevideo.com", "видеопоток YouTube"),
            new PickTarget("Discord", "discord.com"),
        };

        var only = PresetSurveyWindow.FilterYouTubeOnly(targets, onlyYouTube: true);

        Assert.Equal(2, only.Count);
        Assert.All(only, target => Assert.Equal("YouTube", target.Group));
        Assert.Equal(3, PresetSurveyWindow.FilterYouTubeOnly(targets, onlyYouTube: false).Count);
    }

    // 2б: уход «Главной» снимает навязанный режим, хотя в Unloaded окна у неё уже нет.
    [Fact]
    public void Leaving_home_releases_the_forced_mode() => Sta.Run(() =>
    {
        Motion.Use(new AppSettings { Effects = EffectsProfile.Full });

        var window = new MainWindow { ShowActivated = false };
        var section = (ContentControl)window.FindName("Section");
        window.Show();
        Pump();

        try
        {
            Assert.IsType<StatusView>(section.Content);

            window.FieldPulse(FieldMode.Starting);
            Assert.True(PowerOn(window));

            section.Content = null;
            Pump();

            Assert.False(PowerOn(window));
        }
        finally
        {
            Close(window);
        }
    });

    [Fact]
    public void Diagnostics_starts_the_ChatGPT_probe_on_open()
    {
        Assert.True(DoctorView.StartsChatProbeOnLoad);
    }

    // 3
    [Fact]
    public void Failed_hint_names_the_dead_engines_and_does_not_soften() => Sta.Run(() =>
    {
        var services = new[]
        {
            new ServiceState { Name = "winws2", Health = ServiceHealth.Dead },
            new ServiceState { Name = "sing-box", Health = ServiceHealth.Dead },
        };

        var hint = StatusView.BrokenHint(services);
        Assert.Contains("winws2", hint);
        Assert.Contains("sing-box", hint);
        Assert.Contains("не работа", hint);
        Assert.Contains("обхода нет", hint);
        Assert.DoesNotContain("не полностью", hint);

        var faulted = StatusView.BrokenHint([new ServiceState { Name = "sing-box", Health = ServiceHealth.Faulted }]);
        Assert.Contains("sing-box", faulted);
        Assert.Contains("супервизор перестал его поднимать", faulted);

        var view = new StatusView();
        view.Present(HomeState.Failed, hint, HomeState.Failed, HomeState.Failed);
        Assert.Equal(hint, ((TextBlock)view.FindName("Problem")).Text);
    });

    // 5
    [Fact]
    public void Tray_badge_key_follows_theme_colors() => Sta.Run(() =>
    {
        var resources = Application.Current.Resources;
        var before = TrayIcon.BadgeKey(FieldMode.Running);

        resources["Success"] = new SolidColorBrush(Color.FromRgb(1, 2, 3));

        try
        {
            Assert.NotEqual(before, TrayIcon.BadgeKey(FieldMode.Running));
        }
        finally
        {
            resources.Remove("Success");
        }

        Assert.Equal(before, TrayIcon.BadgeKey(FieldMode.Running));
    });

    // 6
    [Fact]
    public void Nav_lists_the_prototype_items_in_order_and_advanced_ones_hide_without_a_gap() => Sta.Run(() =>
    {
        var window = new MainWindow { ShowActivated = false };
        window.Show();
        Pump();

        try
        {
            var list = (StackPanel)window.FindName("NavList");
            var tags = list.Children.OfType<RadioButton>().Select(r => (string)r.Tag).ToArray();

            Assert.Equal(["status", "vpn", "desync", "routes", "tgproxy", "check", "hosts", "watch", "dns", "doctor", "look", "more"], tags);

            App.SetAdvanced(false);
            Pump();
            var shown = list.Children.OfType<RadioButton>().Where(r => r.Visibility == Visibility.Visible).Select(r => (string)r.Tag).ToArray();
            Assert.Equal(["status", "vpn", "desync", "routes", "tgproxy", "check", "doctor", "look", "more"], shown);
        }
        finally
        {
            Close(window);
        }
    });
}
