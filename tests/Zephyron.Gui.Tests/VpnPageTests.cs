using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Zephyron.Core;
using Zephyron.Gui.Views;
using Xunit;

namespace Zephyron.Gui.Tests;

/// <summary>
/// Страница VPN: блоки подписок и групп меняются по месту, серверы показаны не все сразу, поиск их отбирает.
/// </summary>
/// <remarks>
/// 19.10 у владельца: свернул папку пула — окно упало при замене элемента списка. Теперь блоки — те же
/// объекты между пересборками (SubRow/PoolRow извещают сами), а сервер подписки на сотни строк не рисуется разом.
/// </remarks>
public sealed class VpnPageTests
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    private static ServerRow Server(string tag) => new(
        tag, "Подписка", tag, "EE", Visibility.Collapsed, null, Visibility.Collapsed,
        "Vless", "1.2.3.4:443", "100 мс", Brushes.Gray, "выбрать", true, true);

    private static T Field<T>(VpnView view, string name) =>
        (T)typeof(VpnView).GetField(name, Private)!.GetValue(view)!;

    private static void Set(VpnView view, string name, object value) =>
        typeof(VpnView).GetField(name, Private)!.SetValue(view, value);

    private static Window Host(VpnView view)
    {
        var window = new Window
        {
            Width = 1000, Height = 700, Left = -4000, Top = 0,
            ShowInTaskbar = false, WindowStyle = WindowStyle.None,
            Content = view,
        };

        window.Show();
        window.UpdateLayout();
        Pump();

        return window;
    }

    [Fact]
    public void Folding_a_pool_keeps_the_same_row_in_the_list()
    {
        Sta.Run(() =>
        {
            var view = new VpnView();
            var window = Host(view);

            var pool = new PoolRow
            {
                Pool = new ServerPool("p1", "Россия", ["A", "B", "C"]),
                Servers = [Server("A"), Server("B"), Server("C")],
            };

            Set(view, "_poolRows", new List<PoolRow> { pool });

            var show = typeof(VpnView).GetMethod("ShowPage", Private)!;
            var items = Field<ObservableCollection<PoolRow>>(view, "_poolItems");

            foreach (var open in new[] { true, false, true, false })
            {
                pool.Open = open;
                show.Invoke(view, null);
                window.UpdateLayout();
                Pump();

                Assert.Single(items);
                Assert.Same(pool, items[0]);
                Assert.Equal(open ? Visibility.Visible : Visibility.Collapsed, pool.ServersShown);
            }

            // Закрыть нельзя: закрытие последнего окна гасит общее приложение тестов.
            window.Hide();
        });
    }

    [Fact]
    public void A_big_subscription_shows_ten_servers_and_search_filters_them()
    {
        Sta.Run(() =>
        {
            var view = new VpnView();
            var window = Host(view);

            var row = new SubRow
            {
                Entry = new SubscriptionEntry { Name = "Большая", Url = "https://example.test/sub" },
                Open = true,
                Servers = [.. Enumerable.Range(1, 25).Select(n => Server($"Сервер {n}"))],
            };

            Set(view, "_rows", new List<SubRow> { row });

            var show = typeof(VpnView).GetMethod("ShowPage", Private)!;
            var items = Field<ObservableCollection<SubRow>>(view, "_subItems");

            show.Invoke(view, null);

            Assert.Equal(10, row.Shown.Count);
            Assert.Equal(15, row.MoreCount);
            Assert.Equal("Ещё 15 серверов", row.MoreText);
            Assert.Single(items);

            // Поиск: подписка раскрывается сама, показываются совпавшие.
            row.Open = false;
            ((System.Windows.Controls.TextBox)view.FindName("SubSearch")).Text = "Сервер 7";
            Pump();

            Assert.True(row.Searching);
            Assert.Single(row.Shown);
            Assert.Equal(Visibility.Visible, row.ServersShown);

            // Ничего не совпало — подписки в списке нет, и сказано об этом.
            ((System.Windows.Controls.TextBox)view.FindName("SubSearch")).Text = "нет такого";
            Pump();

            Assert.Empty(items);
            Assert.Equal(Visibility.Visible, ((FrameworkElement)view.FindName("SubsEmpty")).Visibility);

            window.Hide();
        });
    }

    [Fact]
    public void A_server_row_shows_a_pill_instead_of_the_button_when_it_is_the_current_one()
    {
        var row = Server("A") with { NowShown = Visibility.Visible, CanChoose = true };

        Assert.Equal(Visibility.Visible, row.PillShown);
        Assert.Equal("идёт сейчас", row.PillText);
        Assert.Equal(Visibility.Collapsed, row.ChooseButtonShown);

        var other = Server("B");

        Assert.Equal(Visibility.Collapsed, other.PillShown);
        Assert.Equal(Visibility.Visible, other.ChooseButtonShown);
    }
}
