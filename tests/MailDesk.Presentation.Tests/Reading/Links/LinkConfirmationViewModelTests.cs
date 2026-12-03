using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Tests.Commands;

namespace MailDesk.Presentation.Tests.Reading.Links;

public sealed class LinkConfirmationViewModelTests
{
    [Fact]
    public void A_web_link_puts_the_domain_in_the_title_and_the_real_address_in_the_message()
    {
        using var culture = new UiCultureScope("en");

        LinkConfirmationViewModel prompt = Prompt("https://example.com/account?id=7");

        Assert.Equal("Open the link to example.com?", prompt.Title);
        Assert.Equal("Address: https://example.com/account?id=7", prompt.Message);
        Assert.Equal("Open", prompt.PrimaryText);
        Assert.Equal("Copy link", prompt.CopyText);
        Assert.Equal("Don't ask again for this domain", prompt.RememberText);
        Assert.True(prompt.CanRememberDomain);
        Assert.Null(prompt.Warning);
    }

    [Fact]
    public void An_internationalized_domain_shows_its_punycode_name_too()
    {
        using var culture = new UiCultureScope("en");

        LinkConfirmationViewModel prompt = Prompt("https://xn--fiqz9s.example/");

        Assert.Equal("Open the link to 中國.example?", prompt.Title);
        Assert.Equal(
            "Address: https://xn--fiqz9s.example/\nThis is an internationalized domain. Its actual name is xn--fiqz9s.example.",
            prompt.Message);
    }

    [Fact]
    public void Text_pointing_to_another_domain_adds_a_warning_and_removes_dont_ask_again()
    {
        using var culture = new UiCultureScope("en");

        LinkConfirmationViewModel prompt = Prompt("https://login.evil.example/", "www.bank.example");

        Assert.Equal("Caution: the link text shows www.bank.example, but the link goes to login.evil.example.", prompt.Warning);
        Assert.EndsWith(prompt.Warning!, prompt.Message, StringComparison.Ordinal);
        Assert.False(prompt.CanRememberDomain);
        Assert.Null(prompt.RememberText);
    }

    [Fact]
    public void A_link_without_text_is_not_checked_for_a_mismatch()
    {
        LinkConfirmationViewModel prompt = Prompt("https://login.evil.example/", linkText: null);

        Assert.Null(prompt.MismatchedTextDomain);
        Assert.True(prompt.CanRememberDomain);
    }

    [Fact]
    public void A_link_from_junk_mail_never_offers_dont_ask_again()
    {
        LinkConfirmationViewModel prompt = Prompt("https://example.com/", fromJunkMail: true);

        Assert.False(prompt.CanRememberDomain);
        Assert.Null(prompt.ToConfirmationRequest().DontAskAgainText);
    }

    [Fact]
    public void A_mailto_link_only_offers_to_copy_the_address()
    {
        using var culture = new UiCultureScope("en");

        LinkConfirmationViewModel prompt = Prompt("mailto:alice@example.com?subject=Invoice", "bob@example.org");
        ConfirmationRequest request = prompt.ToConfirmationRequest();

        Assert.Equal("Copy the email address?", request.Title);
        Assert.Equal("Address: alice@example.com", request.Message);
        Assert.Equal("Copy address", request.PrimaryText);
        Assert.Null(request.SecondaryText);
        Assert.Null(request.DontAskAgainText);
        Assert.False(prompt.CanRememberDomain);
    }

    [Fact]
    public void The_texts_are_localized()
    {
        using var culture = new UiCultureScope("zh-TW");

        ConfirmationRequest request = Prompt("https://example.com/").ToConfirmationRequest();

        Assert.Equal("開啟 example.com 的連結？", request.Title);
        Assert.Equal(("開啟", "複製連結", "這個網域不再詢問"), (request.PrimaryText, request.SecondaryText, request.DontAskAgainText));
    }

    private static LinkConfirmationViewModel Prompt(string address, string? linkText = null, bool fromJunkMail = false)
    {
        Assert.True(LinkTarget.TryCreate(address, out LinkTarget? target));
        return new LinkConfirmationViewModel(target, linkText, fromJunkMail);
    }
}
