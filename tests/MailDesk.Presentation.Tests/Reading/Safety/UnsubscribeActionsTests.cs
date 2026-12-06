using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Reading.Safety;
using MailDesk.Presentation.Tests.Compose;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Reading.Safety;

/// <summary>
/// 「退訂」的三種方式：一鍵退訂（確認對話框顯示網域，結果以短暫通知說明）、以 mailto 開成新信、經連結確認開啟網頁；
/// 垃圾郵件只提供網頁；同一封郵件的退訂進行中時再按不重複。
/// </summary>
public sealed class UnsubscribeActionsTests : IDisposable
{
    private const string OneClickPost = "List-Unsubscribe=One-Click";
    private static readonly AccountId Account = new(3);

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;
    private UnsubscribeHarness _harness = new();

    public void Dispose() => _culture.Dispose();

    [Fact]
    public async Task One_click_asks_first_showing_the_domain_and_sends_only_after_confirmation()
    {
        Task<UnsubscribeOutcome> running = _harness.Actions.UnsubscribeAsync(
            Account,
            Message("<mailto:leave@lists.example.com>, <https://lists.example.com/u/opaque-1>", OneClickPost),
            _cancellationToken);

        ConfirmationDialog dialog = Assert.Single(_harness.Presenter.Shown).Dialog;
        Assert.Equal("要向 lists.example.com 送出退訂要求嗎？", dialog.Title);
        Assert.Equal("MailDesk 會直接向 lists.example.com 送出一鍵退訂的要求，不會開啟網頁，也不會寄出郵件。寄件者可能要幾天才會停止寄送。", dialog.Message);
        Assert.Equal("退訂", dialog.PrimaryText);
        Assert.Null(dialog.DontAskAgainText);
        Assert.Empty(_harness.OneClick.Sent);

        _harness.Answer(ConfirmationChoice.Primary);

        Assert.Equal(UnsubscribeOutcome.Unsubscribed, await running);
        Assert.Equal([new Uri("https://lists.example.com/u/opaque-1")], _harness.OneClick.Sent);
        Assert.Equal("已向 lists.example.com 送出退訂要求", _harness.Toasts.CurrentToast?.Message);
        Assert.Empty(_harness.Launcher.NewMessages);
        Assert.Empty(_harness.Opener.Opened);
    }

    [Fact]
    public async Task While_the_request_is_waiting_a_toast_says_it_is_being_sent()
    {
        _harness.OneClick.Pending = new TaskCompletionSource<OneClickUnsubscribeResult>();
        Task<UnsubscribeOutcome> running = _harness.Actions.UnsubscribeAsync(Account, Message("<https://lists.example.com/u>", OneClickPost), _cancellationToken);
        _harness.Answer(ConfirmationChoice.Primary);
        await ComposeTest.EventuallyAsync(() => _harness.OneClick.Sent.Count == 1);

        Assert.Equal("正在向 lists.example.com 送出退訂要求…", _harness.Toasts.CurrentToast?.Message);

        _harness.OneClick.Pending.SetResult(new OneClickUnsubscribeResult(OneClickUnsubscribeOutcome.Succeeded, 204));
        Assert.Equal(UnsubscribeOutcome.Unsubscribed, await running);
    }

    [Fact]
    public async Task Cancelling_the_confirmation_sends_nothing()
    {
        Task<UnsubscribeOutcome> running = _harness.Actions.UnsubscribeAsync(Account, Message("<https://lists.example.com/u>", OneClickPost), _cancellationToken);

        _harness.Answer(ConfirmationChoice.Cancel);

        Assert.Equal(UnsubscribeOutcome.Cancelled, await running);
        Assert.Empty(_harness.OneClick.Sent);
        Assert.Null(_harness.Toasts.CurrentToast);
    }

    [Theory]
    [InlineData(OneClickUnsubscribeOutcome.Refused, 410, "退訂失敗：lists.example.com 回應了錯誤（410）")]
    [InlineData(OneClickUnsubscribeOutcome.Refused, 500, "退訂失敗：lists.example.com 回應了錯誤（500）")]
    [InlineData(OneClickUnsubscribeOutcome.Redirected, 302, "退訂失敗：lists.example.com 要求轉到其他網址，為了安全沒有跟隨")]
    [InlineData(OneClickUnsubscribeOutcome.TimedOut, null, "退訂失敗：lists.example.com 在 10 秒內沒有回應")]
    [InlineData(OneClickUnsubscribeOutcome.Unreachable, null, "退訂失敗：無法連線到 lists.example.com")]
    public async Task A_failed_request_explains_why_in_a_toast(OneClickUnsubscribeOutcome outcome, int? status, string expected)
    {
        _harness.OneClick.Result = new OneClickUnsubscribeResult(outcome, status);
        Task<UnsubscribeOutcome> running = _harness.Actions.UnsubscribeAsync(Account, Message("<https://lists.example.com/u>", OneClickPost), _cancellationToken);

        _harness.Answer(ConfirmationChoice.Primary);

        Assert.Equal(UnsubscribeOutcome.Failed, await running);
        Assert.Equal(expected, _harness.Toasts.CurrentToast?.Message);
    }

    [Fact]
    public async Task An_internationalised_domain_is_shown_in_unicode_with_its_real_name_too()
    {
        Task<UnsubscribeOutcome> running = _harness.Actions.UnsubscribeAsync(Account, Message("<https://例え.jp/u>", OneClickPost), _cancellationToken);

        ConfirmationDialog dialog = Assert.Single(_harness.Presenter.Shown).Dialog;
        Assert.Equal("要向 例え.jp 送出退訂要求嗎？", dialog.Title);
        Assert.EndsWith("\n實際的網域名稱：xn--r8jz45g.jp", dialog.Message, StringComparison.Ordinal);

        _harness.Answer(ConfirmationChoice.Cancel);
        await running;
    }

    [Fact]
    public async Task Pressing_again_while_it_is_in_progress_does_not_ask_twice()
    {
        ThreadMessage message = Message("<https://lists.example.com/u>", OneClickPost);
        Task<UnsubscribeOutcome> first = _harness.Actions.UnsubscribeAsync(Account, message, _cancellationToken);

        Assert.Equal(UnsubscribeOutcome.InProgress, await _harness.Actions.UnsubscribeAsync(Account, message, _cancellationToken));
        Assert.Single(_harness.Presenter.Shown);

        _harness.Answer(ConfirmationChoice.Cancel);
        Assert.Equal(UnsubscribeOutcome.Cancelled, await first);

        Task<UnsubscribeOutcome> again = _harness.Actions.UnsubscribeAsync(Account, message, _cancellationToken);
        Assert.Equal(2, _harness.Presenter.Shown.Count);
        _harness.Answer(ConfirmationChoice.Cancel);
        await again;
    }

    [Fact]
    public async Task Mailto_opens_a_new_message_from_the_account_of_the_message_without_sending_it()
    {
        UnsubscribeOutcome outcome = await _harness.Actions.UnsubscribeAsync(
            Account,
            Message("<mailto:leave@lists.example.com?subject=unsubscribe>, <https://lists.example.com/u>"),
            _cancellationToken);

        Assert.Equal(UnsubscribeOutcome.Composed, outcome);
        (AccountId? account, Core.Compose.MailtoMessage? mailto) = Assert.Single(_harness.Launcher.NewMessages);
        Assert.Equal(Account, account);
        Assert.Equal([new EmailAddress(null, "leave@lists.example.com")], mailto!.To);
        Assert.Equal("unsubscribe", mailto.Subject);
        Assert.Equal("已開成一封退訂的郵件，按下寄送後才會退訂", _harness.Toasts.CurrentToast?.Message);
        Assert.Empty(_harness.Presenter.Shown);
        Assert.Empty(_harness.OneClick.Sent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Mailto_falls_back_to_the_link_confirmation_when_no_new_message_can_be_opened(bool composer)
    {
        _harness = new UnsubscribeHarness(composer: composer);
        _harness.Launcher.Succeeds = false;

        Task<UnsubscribeOutcome> running = _harness.Actions.UnsubscribeAsync(Account, Message("<mailto:leave@lists.example.com>"), _cancellationToken);
        _harness.Answer(ConfirmationChoice.Primary);

        Assert.Equal(UnsubscribeOutcome.HandedToLink, await running);
        Assert.Equal(["leave@lists.example.com"], _harness.Clipboard.Texts);
    }

    [Fact]
    public async Task A_web_page_goes_through_the_link_confirmation_before_the_browser_opens_it()
    {
        Task<UnsubscribeOutcome> running = _harness.Actions.UnsubscribeAsync(Account, Message("<https://lists.example.com/page>"), _cancellationToken);

        ConfirmationDialog dialog = Assert.Single(_harness.Presenter.Shown).Dialog;
        Assert.Contains("lists.example.com", dialog.Title, StringComparison.Ordinal);
        Assert.NotNull(dialog.DontAskAgainText);
        Assert.Empty(_harness.Opener.Opened);
        _harness.Answer(ConfirmationChoice.Primary);

        Assert.Equal(UnsubscribeOutcome.HandedToLink, await running);
        Assert.Equal([new Uri("https://lists.example.com/page")], _harness.Opener.Opened);
        Assert.Empty(_harness.OneClick.Sent);
    }

    [Fact]
    public async Task Junk_mail_only_gets_the_web_page_and_cannot_remember_the_domain()
    {
        ThreadMessage junk = Message("<mailto:leave@lists.example.com>, <https://lists.example.com/u>", OneClickPost, junk: true);
        Assert.Equal(UnsubscribeMethodKind.Web, _harness.Actions.MethodFor(junk).Kind);

        Task<UnsubscribeOutcome> running = _harness.Actions.UnsubscribeAsync(Account, junk, _cancellationToken);

        ConfirmationDialog dialog = Assert.Single(_harness.Presenter.Shown).Dialog;
        Assert.Null(dialog.DontAskAgainText);
        _harness.Answer(ConfirmationChoice.Primary);
        Assert.Equal(UnsubscribeOutcome.HandedToLink, await running);
        Assert.Empty(_harness.OneClick.Sent);
        Assert.Empty(_harness.Launcher.NewMessages);
        Assert.Equal([new Uri("https://lists.example.com/u")], _harness.Opener.Opened);
    }

    [Fact]
    public async Task Junk_mail_with_only_a_mailto_address_has_no_way_to_unsubscribe()
    {
        ThreadMessage junk = Message("<mailto:leave@lists.example.com>", junk: true);

        Assert.Equal(UnsubscribeMethodKind.None, _harness.Actions.MethodFor(junk).Kind);
        Assert.Equal(UnsubscribeOutcome.NotAvailable, await _harness.Actions.UnsubscribeAsync(Account, junk, _cancellationToken));
        Assert.Empty(_harness.Presenter.Shown);
        Assert.Empty(_harness.Launcher.NewMessages);
    }

    [Fact]
    public void Without_one_click_on_this_computer_mailto_comes_next()
    {
        _harness = new UnsubscribeHarness(oneClick: false);

        UnsubscribeMethod method = _harness.Actions.MethodFor(Message("<https://lists.example.com/u>, <mailto:leave@lists.example.com>", OneClickPost));

        Assert.Equal(new UnsubscribeMethod(UnsubscribeMethodKind.Mail, "mailto:leave@lists.example.com"), method);
    }

    [Fact]
    public async Task A_draft_or_a_message_without_the_header_offers_nothing()
    {
        Assert.Equal(UnsubscribeMethod.None, _harness.Actions.MethodFor(Message("<https://lists.example.com/u>", OneClickPost, draft: true)));
        Assert.Equal(UnsubscribeMethod.None, _harness.Actions.MethodFor(Message(null)));
        Assert.Equal(UnsubscribeOutcome.NotAvailable, await _harness.Actions.UnsubscribeAsync(Account, Message(null), _cancellationToken));
        Assert.Empty(_harness.Presenter.Shown);
    }

    private static ThreadMessage Message(string? unsubscribe, string? post = null, bool junk = false, bool draft = false) => new(
        new MessageId(11),
        new EmailAddress("電子報", "news@lists.example.com"),
        [new EmailAddress(null, "me@example.com")],
        [],
        new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero),
        IsUnread: false,
        IsDraft: draft,
        [],
        BodyAvailability.Available)
    {
        ListUnsubscribe = unsubscribe,
        ListUnsubscribePost = post,
        HasJunkPlacement = junk,
    };
}
