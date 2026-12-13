using System.IO;
using Xunit;

namespace Zephyron.Gui.Tests;

/// <summary>Сбой моста UIA при открытии всплывашки (отчёт 13.12) — без окна с ошибкой.</summary>
public sealed class UiaBridgeFailureTests
{
    private static Exception Thrown(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            return ex;
        }

        throw new InvalidOperationException("не бросило");
    }

    // Имя как у метода WPF: стек исключения называет его, по нему сбой и узнаётся.
    private static void ForceMsaaToUiaBridge() => throw new FileNotFoundException();

    private static void SomethingElse() => throw new FileNotFoundException();

    [Fact]
    public void Bridge_failure_is_recognised_and_other_missing_files_are_not()
    {
        Assert.True(App.UiaBridgeFailure(Thrown(ForceMsaaToUiaBridge)));
        Assert.False(App.UiaBridgeFailure(Thrown(SomethingElse)));
        Assert.False(App.UiaBridgeFailure(Thrown(() => throw new InvalidOperationException("ForceMsaaToUiaBridge"))));
    }
}
