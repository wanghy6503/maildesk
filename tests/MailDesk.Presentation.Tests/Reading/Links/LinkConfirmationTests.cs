using MailDesk.Core.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Shell;

namespace MailDesk.Presentation.Tests.Reading.Links;

public sealed class LinkConfirmationTests
{
    private readonly RecordingConfirmationPresenter _presenter = new();
    private readonly RecordingOpener _opener = new();
    private readonly RecordingClipboard _clipboard = new();
    private readonly InMemorySettingsStore _settings = new();
    private readonly LinkConfirmation _links;

    public LinkConfirmationTests() =>
        _links = new LinkConfirmation(new ConfirmationService(_presenter), _opener, _clipboard, new TrustedLinkDomains(_settings));

    [Theory]
    [InlineData("https://example.com/")]
    [InlineData("mailto:alice@example.com")]
    public async Task A_navigation_the_user_did_not_start_is_ignored_without_asking(string address)
    {
        LinkOutcome outcome = await _links.HandleAsync(new LinkRequest(address, IsUserInitiated: false));

        Assert.Equal(LinkOutcome.Ignored, outcome);
        Assert.Empty(_presenter.Shown);
        Assert.Empty(_opener.Opened);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("maildesk://delete")]
    [InlineData("ms-settings:")]
    public async Task Other_protocols_are_ignored_even_when_the_user_clicked(string address)
    {
        LinkOutcome outcome = await _links.HandleAsync(new LinkRequest(address, IsUserInitiated: true));

        Assert.Equal(LinkOutcome.Ignored, outcome);
        Assert.Empty(_presenter.Shown);
        Assert.Empty(_opener.Opened);
    }

    [Fact]
    public async Task Opening_hands_the_real_address_to_the_system_browser_after_confirmation()
    {
        Task<LinkOutcome> handling = _links.HandleAsync(new LinkRequest("https://example.com/a b?c=1", IsUserInitiated: true));

        Answer(ConfirmationChoice.Primary);

        Assert.Equal(LinkOutcome.Opened, await handling);
        Assert.Equal(["https://example.com/a%20b?c=1"], _opener.Opened.Select(uri => uri.AbsoluteUri));
        Assert.Empty(_settings.Writes);
    }

    [Fact]
    public async Task Dont_ask_again_is_saved_and_the_next_link_to_that_domain_opens_without_asking()
    {
        Task<LinkOutcome> first = _links.HandleAsync(new LinkRequest("https://news.example.com/1", IsUserInitiated: true));
        Answer(ConfirmationChoice.Primary, dontAskAgain: true);
        await first;

        LinkOutcome second = await _links.HandleAsync(new LinkRequest("https://news.example.com/2", IsUserInitiated: true));

        Assert.Equal(LinkOutcome.Opened, second);
        Assert.Single(_presenter.Shown);
        Assert.Equal(2, _opener.Opened.Count);
        Assert.Equal(["news.example.com"], _settings.Read(TrustedLinkDomains.SectionName, new LinkSettings()).TrustedDomains);
    }

    [Fact]
    public async Task Dont_ask_again_covers_only_that_exact_domain()
    {
        new TrustedLinkDomains(_settings).Add("example.com");

        Task<LinkOutcome> handling = _links.HandleAsync(new LinkRequest("https://mail.example.com/", IsUserInitiated: true));

        Assert.Single(_presenter.Shown);
        Answer(ConfirmationChoice.Cancel);
        Assert.Equal(LinkOutcome.Cancelled, await handling);
    }

    [Fact]
    public async Task A_link_from_junk_mail_is_confirmed_even_for_a_trusted_domain_and_cannot_be_remembered()
    {
        new TrustedLinkDomains(_settings).Add("example.com");

        Task<LinkOutcome> handling = _links.HandleAsync(new LinkRequest("https://example.com/", IsUserInitiated: true, FromJunkMail: true));

        Assert.Null(_presenter.Shown.Single().Dialog.DontAskAgainText);
        Answer(ConfirmationChoice.Primary, dontAskAgain: true);
        Assert.Equal(LinkOutcome.Opened, await handling);
        Assert.Equal(1, _settings.Writes[TrustedLinkDomains.SectionName]);
    }

    [Fact]
    public async Task A_link_whose_text_shows_another_domain_is_confirmed_even_for_a_trusted_domain_and_cannot_be_remembered()
    {
        new TrustedLinkDomains(_settings).Add("evil.example");

        Task<LinkOutcome> handling = _links.HandleAsync(new LinkRequest("https://evil.example/", IsUserInitiated: true, LinkText: "https://bank.example/"));

        ConfirmationDialog dialog = _presenter.Shown.Single().Dialog;
        Assert.Null(dialog.DontAskAgainText);
        Assert.Contains("bank.example", dialog.Message, StringComparison.Ordinal);
        Answer(ConfirmationChoice.Primary, dontAskAgain: true);
        await handling;
        Assert.Equal(["evil.example"], _settings.Read(TrustedLinkDomains.SectionName, new LinkSettings()).TrustedDomains);
    }

    [Fact]
    public async Task Copy_link_puts_the_real_address_on_the_clipboard_and_opens_nothing()
    {
        Task<LinkOutcome> handling = _links.HandleAsync(new LinkRequest("https://xn--fiqz9s.example/page", IsUserInitiated: true));

        Answer(ConfirmationChoice.Secondary, dontAskAgain: true);

        Assert.Equal(LinkOutcome.Copied, await handling);
        Assert.Equal(["https://xn--fiqz9s.example/page"], _clipboard.Texts);
        Assert.Empty(_opener.Opened);
        Assert.Empty(_settings.Writes);
    }

    [Fact]
    public async Task Cancelling_does_nothing()
    {
        Task<LinkOutcome> handling = _links.HandleAsync(new LinkRequest("https://example.com/", IsUserInitiated: true));

        Answer(ConfirmationChoice.Cancel);

        Assert.Equal(LinkOutcome.Cancelled, await handling);
        Assert.Empty(_opener.Opened);
        Assert.Empty(_clipboard.Texts);
    }

    [Fact]
    public async Task A_mailto_link_is_never_opened_and_its_primary_action_copies_the_address()
    {
        Task<LinkOutcome> handling = _links.HandleAsync(new LinkRequest("mailto:alice@example.com?subject=Hi", IsUserInitiated: true));

        Answer(ConfirmationChoice.Primary, dontAskAgain: true);

        Assert.Equal(LinkOutcome.Copied, await handling);
        Assert.Equal(["alice@example.com"], _clipboard.Texts);
        Assert.Empty(_opener.Opened);
        Assert.Empty(_settings.Writes);
    }

    [Fact]
    public async Task With_a_composer_a_mailto_link_opens_a_new_message_with_its_fields_without_asking()
    {
        var composer = new RecordingComposer();
        var links = new LinkConfirmation(new ConfirmationService(_presenter), _opener, _clipboard, new TrustedLinkDomains(_settings), composer);

        LinkOutcome outcome = await links.HandleAsync(new LinkRequest("mailto:alice@example.com?subject=Hi&cc=bob@example.org", IsUserInitiated: true));

        Assert.Equal(LinkOutcome.Composed, outcome);
        MailtoMessage message = Assert.Single(composer.Messages);
        Assert.Equal("Hi", message.Subject);
        Assert.Empty(_presenter.Shown);
        Assert.Empty(_opener.Opened);
    }

    [Fact]
    public async Task When_the_composer_cannot_open_a_message_the_mailto_link_falls_back_to_copying_the_address()
    {
        var composer = new RecordingComposer { Succeeds = false };
        var links = new LinkConfirmation(new ConfirmationService(_presenter), _opener, _clipboard, new TrustedLinkDomains(_settings), composer);

        Task<LinkOutcome> handling = links.HandleAsync(new LinkRequest("mailto:alice@example.com", IsUserInitiated: true));
        Answer(ConfirmationChoice.Primary);

        Assert.Equal(LinkOutcome.Copied, await handling);
        Assert.Equal(["alice@example.com"], _clipboard.Texts);
    }

    [Fact]
    public async Task A_mailto_navigation_the_user_did_not_start_never_reaches_the_composer()
    {
        var composer = new RecordingComposer();
        var links = new LinkConfirmation(new ConfirmationService(_presenter), _opener, _clipboard, new TrustedLinkDomains(_settings), composer);

        Assert.Equal(LinkOutcome.Ignored, await links.HandleAsync(new LinkRequest("mailto:alice@example.com", IsUserInitiated: false)));
        Assert.Empty(composer.Messages);
    }

    [Fact]
    public async Task Failures_of_the_browser_and_the_clipboard_are_reported()
    {
        _opener.Succeeds = false;
        _clipboard.Succeeds = false;

        Task<LinkOutcome> open = _links.HandleAsync(new LinkRequest("https://example.com/", IsUserInitiated: true));
        Answer(ConfirmationChoice.Primary);
        Assert.Equal(LinkOutcome.OpenFailed, await open);

        Task<LinkOutcome> copy = _links.HandleAsync(new LinkRequest("https://example.com/", IsUserInitiated: true));
        Answer(ConfirmationChoice.Secondary);
        Assert.Equal(LinkOutcome.CopyFailed, await copy);
    }

    private void Answer(ConfirmationChoice choice, bool dontAskAgain = false) =>
        _presenter.Shown.Last().Result.SetResult(new ConfirmationResult(choice, dontAskAgain));

    private sealed class RecordingComposer : IMailtoComposer
    {
        public List<MailtoMessage> Messages { get; } = [];

        public bool Succeeds { get; set; } = true;

        public Task<bool> ComposeAsync(MailtoMessage message)
        {
            if (Succeeds)
            {
                Messages.Add(message);
            }

            return Task.FromResult(Succeeds);
        }
    }

    private sealed class RecordingOpener : IExternalLinkOpener
    {
        public List<Uri> Opened { get; } = [];

        public bool Succeeds { get; set; } = true;

        public bool TryOpen(Uri address)
        {
            Opened.Add(address);
            return Succeeds;
        }
    }

    private sealed class RecordingClipboard : ITextClipboard
    {
        public List<string> Texts { get; } = [];

        public bool Succeeds { get; set; } = true;

        public bool TrySetText(string text)
        {
            Texts.Add(text);
            return Succeeds;
        }
    }
}
