using Xunit;

namespace Zephyron.Gui.Tests;

/// <summary>Вставка длиннее предела поля пароля перехватывается, а не роняет окно.</summary>
public sealed class PasswordPasteTests
{
    [Theory]
    [InlineData(0, 100, false)]
    [InlineData(0, PasswordPaste.Limit, false)]
    [InlineData(0, PasswordPaste.Limit + 1, true)]
    [InlineData(59_000, 2_000, true)]
    [InlineData(0, 70_000, true)]
    public void Long_text_does_not_go_into_the_field(int current, int incoming, bool tooLong) =>
        Assert.Equal(tooLong, PasswordPaste.TooLong(current, incoming));

    [Fact]
    public void The_limit_stays_below_what_the_field_holds() =>
        Assert.True(PasswordPaste.Limit < 65_536);

    /// <summary>Сотни ключей подряд — больше предела: так они и приходят из файла подписки.</summary>
    [Fact]
    public void Five_hundred_keys_do_not_fit()
    {
        var keys = string.Join(" ", Enumerable.Range(0, 500).Select(i => $"vless://{Guid.NewGuid()}@server{i}.example.com:443?security=reality&sni=www.example.com&fp=chrome&pbk={new string('a', 43)}#Server-{i}"));

        Assert.True(PasswordPaste.TooLong(0, keys.Length));
    }
}
