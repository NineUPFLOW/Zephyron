namespace Zephyron.Gui;

/// <summary>Состояние обхода одним словом: от него зависят знак в трее, слово в окне и цвет.</summary>
public enum FieldMode
{
    /// <summary>Обход выключен или о здоровье ничего не известно.</summary>
    Off,

    /// <summary>Запуск.</summary>
    Starting,

    /// <summary>Работает.</summary>
    Running,

    /// <summary>Работает частично.</summary>
    Degraded,

    /// <summary>Сбой.</summary>
    Failed,
}
