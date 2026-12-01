using Zephyron.Gui.Views;
using Xunit;

namespace Zephyron.Gui.Tests;

/// <summary>«Обзор»: время работы и схема путей по состоянию.</summary>
public sealed class HomeStateTests
{
    [Theory]
    [InlineData(HomeState.Off, "Выключен")]
    [InlineData(HomeState.Running, "Работает: ")]
    [InlineData(HomeState.Failed, "Работает: ")]
    public void The_uptime_label_follows_the_state(HomeState state, string start)
    {
        Sta.Run(() =>
        {
            var view = new StatusView();

            view.Present(state, "пояснение", HomeState.Off, HomeState.Off);

            Assert.StartsWith(start, view.Uptime.Text);
        });
    }

    [Fact]
    public void The_page_is_one_column_that_shrinks()
    {
        Sta.Run(() =>
        {
            var view = new StatusView();
            view.Measure(new System.Windows.Size(1500, 900));
            view.Arrange(new System.Windows.Rect(0, 0, 1500, 900));
            view.UpdateLayout();
            // 700, а не 760: владелец 01.12 просил карточки «Обзора» чуть уже.
            Assert.Equal(700, view.Page.ActualWidth, 1);

            view.Measure(new System.Windows.Size(600, 900));
            view.Arrange(new System.Windows.Rect(0, 0, 600, 900));
            view.UpdateLayout();
            Assert.Equal(600, view.Page.ActualWidth, 1);
        });
    }
}
