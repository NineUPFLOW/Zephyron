using System.Windows;
using System.Windows.Controls;

namespace Zephyron.Gui;

/// <summary>
/// Вставка в <see cref="PasswordBox"/> длиннее его предела.
/// </summary>
/// <remarks>
/// Внутри PasswordBox — SecureString с жёстким пределом 65 536 знаков: вставка длиннее
/// (подписка целиком, сотни ключей) роняла окно исключением «Capacity exceeds maximum capacity».
/// Такая вставка перехватывается до поля и уходит обработчику окна.
/// </remarks>
public static class PasswordPaste
{
    /// <summary>Предел с запасом ниже 65 536.</summary>
    public const int Limit = 60_000;

    /// <summary>Не влезет ли текст в поле.</summary>
    public static bool TooLong(int current, int incoming) => (long)current + incoming > Limit;

    /// <param name="tooLong">Получает весь вставленный текст, когда в поле он не влезет.</param>
    public static void Guard(PasswordBox box, Action<string> tooLong) =>
        DataObject.AddPastingHandler(box, (_, e) =>
        {
            if (!e.DataObject.GetDataPresent(DataFormats.UnicodeText)
                || e.DataObject.GetData(DataFormats.UnicodeText) is not string text
                || !TooLong(box.Password.Length, text.Length))
            {
                return;
            }

            e.CancelCommand();
            tooLong(text);
        });
}
