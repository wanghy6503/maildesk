using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Tests.Commands;

/// <summary>使用者取的名稱當作選單標題時，每個底線重複一次，才不會被當成快速鍵的標記；其他文字照原樣。</summary>
public sealed class MenuTextTests
{
    [Theory]
    [InlineData("週報_範本", "週報__範本")]
    [InlineData("_開頭與結尾_", "__開頭與結尾__")]
    [InlineData("a__b", "a____b")]
    [InlineData("沒有底線", "沒有底線")]
    [InlineData("", "")]
    public void Every_underscore_in_a_name_is_doubled(string name, string expected) =>
        Assert.Equal(expected, MenuText.Literal(name));
}
