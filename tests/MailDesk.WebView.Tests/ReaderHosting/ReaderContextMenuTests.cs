using System.Globalization;
using MailDesk.Desktop.Reading;

namespace MailDesk.WebView.Tests.ReaderHosting;

/// <summary>右鍵選單的項目，不需要瀏覽器。</summary>
public sealed class ReaderContextMenuTests
{
    [Fact]
    public void A_web_link_offers_open_and_copy_link()
    {
        IReadOnlyList<ReaderMenuItem> items = InEnglish(() => ReaderContextMenu.ItemsFor("https://example.com/a?b=1", "Example", null));

        Assert.Equal(
            [
                new ReaderMenuItem(ReaderMenuCommand.OpenLink, "Open link", "https://example.com/a?b=1", "Example"),
                new ReaderMenuItem(ReaderMenuCommand.CopyLink, "Copy link", "https://example.com/a?b=1"),
            ],
            items);
    }

    [Fact]
    public void A_mailto_link_only_offers_to_copy_the_address()
    {
        IReadOnlyList<ReaderMenuItem> items = InEnglish(() => ReaderContextMenu.ItemsFor("mailto:alice@example.com?subject=Hi", "Write to Alice", null));

        Assert.Equal([new ReaderMenuItem(ReaderMenuCommand.CopyAddress, "Copy address", "alice@example.com")], items);
    }

    [Fact]
    public void Selected_text_offers_copy_also_inside_a_link()
    {
        IReadOnlyList<ReaderMenuItem> items = InEnglish(() => ReaderContextMenu.ItemsFor("https://example.com/", "Example", "Exam"));

        Assert.Equal(
            [ReaderMenuCommand.OpenLink, ReaderMenuCommand.CopyLink, ReaderMenuCommand.CopyText],
            items.Select(item => item.Command));
        Assert.Equal(new ReaderMenuItem(ReaderMenuCommand.CopyText, "Copy", "Exam"), items[2]);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("about:srcdoc#section")]
    [InlineData("maildesk://delete")]
    public void Links_with_other_protocols_have_no_actions(string link) =>
        Assert.Empty(ReaderContextMenu.ItemsFor(link, "text", null));

    [Fact]
    public void Nothing_to_act_on_gives_no_items() =>
        Assert.Empty(ReaderContextMenu.ItemsFor(null, null, string.Empty));

    private static T InEnglish<T>(Func<T> action)
    {
        CultureInfo previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        try
        {
            return action();
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
