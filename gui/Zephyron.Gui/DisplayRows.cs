using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace Zephyron.Gui;

// Невиртуализированные группы без выбора. Диктор видит визуальные строки
// и их кнопки напрямую. Промежуточный ItemsControlItemAutomationPeer может
// удерживать шаблон ушедшей страницы через внешний ElementProxy.
public sealed class DisplayRows : ItemsControl
{
    protected override AutomationPeer OnCreateAutomationPeer() => new GroupPeer(this);

    private sealed class GroupPeer(DisplayRows owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
        protected override string GetClassNameCore() => nameof(DisplayRows);
    }
}
