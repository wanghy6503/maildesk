using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Reading.Safety;

/// <summary>
/// 閱讀區卡片上的退訂與安全提示：有退訂方式的郵件卡片提供「退訂」，回覆地址的可註冊網域與寄件者不同時標頭有警示
/// （討論串中的每封郵件各自檢查，摺疊時也有），內容管線算出含有文字與網址不符的連結時標頭另外標示。
/// </summary>
public sealed class ReadingSafetyCardTests : IDisposable
{
    private const string OneClickPost = "List-Unsubscribe=One-Click";
    private static readonly EmailAddress Me = new("林雨晴", "me@example.com");
    private static readonly EmailAddress Shop = new("好物商店", "news@mail.shop.example.com");

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;
    private readonly WorkspaceContext _workspace = new(Inbox);
    private readonly FakeThreadSource _source = new();
    private readonly FakeDirectory _directory = new();
    private readonly FakeThreadReader _reader = new();
    private readonly FakeBodySource _bodies = new();
    private readonly FakeRenderer _renderer = new();
    private readonly ManualTimeProvider _time = new(FixedTimeProvider.Thursday);
    private readonly UnsubscribeHarness _unsubscribe = new();

    public void Dispose() => _culture.Dispose();

    [Fact]
    public async Task A_message_with_an_unsubscribe_method_has_the_unsubscribe_action_first()
    {
        Thread(1, [
            Message(11, Shop, unsubscribe: "<https://lists.shop.example.com/u>", post: OneClickPost),
            Message(12, Me, unread: true),
            Message(13, Shop, unsubscribe: "<mailto:leave@shop.example.com>", draft: true)]);

        using Opened opened = await OpenAsync(1);

        Assert.Equal([ReadingCardAction.Unsubscribe], Card(opened, 11).Actions.Select(action => action.Action));
        Assert.Null(Card(opened, 11).Actions[0].UnavailableReason);
        Assert.Empty(Card(opened, 12).Actions);
        Assert.Empty(Card(opened, 13).Actions);
    }

    [Fact]
    public async Task The_unsubscribe_action_comes_before_the_message_commands()
    {
        Thread(1, [Message(11, Shop, unsubscribe: "<https://lists.shop.example.com/u>")]);

        using Opened opened = await OpenAsync(1, commands: true);

        Assert.Equal(
            [ReadingCardAction.Unsubscribe, ReadingCardAction.Reply, ReadingCardAction.ReplyAll, ReadingCardAction.Forward, ReadingCardAction.More],
            Card(opened, 11).Actions.Select(action => action.Action));
    }

    [Fact]
    public async Task Without_the_unsubscribe_actions_no_card_offers_it()
    {
        Thread(1, [Message(11, Shop, unsubscribe: "<https://lists.shop.example.com/u>", post: OneClickPost)]);

        using Opened opened = await OpenAsync(1, unsubscribe: false);

        Assert.Empty(Card(opened, 11).Actions);
    }

    [Fact]
    public async Task Pressing_unsubscribe_uses_the_method_of_that_message_and_the_account_of_the_thread()
    {
        Thread(1, [
            Message(11, Shop, unsubscribe: "<mailto:leave@shop.example.com?subject=stop>"),
            Message(12, Shop, unsubscribe: "<https://lists.shop.example.com/page>")]);
        using Opened opened = await OpenAsync(1);

        await opened.Reading.CardActionAsync(new MessageId(11), ReadingCardAction.Unsubscribe, _cancellationToken);
        Task web = opened.Reading.CardActionAsync(new MessageId(12), ReadingCardAction.Unsubscribe, _cancellationToken);
        _unsubscribe.Answer(ConfirmationChoice.Primary);
        await web;

        (AccountId? account, Core.Compose.MailtoMessage? mailto) = Assert.Single(_unsubscribe.Launcher.NewMessages);
        Assert.Equal(Mail.Work, account);
        Assert.Equal("stop", mailto!.Subject);
        Assert.Equal([new Uri("https://lists.shop.example.com/page")], _unsubscribe.Opener.Opened);
    }

    [Fact]
    public async Task Every_message_in_the_thread_is_checked_for_a_reply_to_outside_the_sender_organisation()
    {
        Thread(1, [
            Message(11, Shop, replyTo: [new EmailAddress(null, "claims@prize.example.org")]),
            Message(12, Shop, replyTo: [new EmailAddress(null, "support@shop.example.com")]),
            Message(13, Shop, replyTo: [new EmailAddress(null, "a@prize.example.org"), new EmailAddress(null, "b@lottery.example.net")]),
            Message(14, Me)]);

        using Opened opened = await OpenAsync(1);

        ReadingCard collapsed = Card(opened, 11);
        Assert.False(collapsed.Expanded);
        Assert.Equal([new ReadingCardWarning(ReadingCardWarningKind.ReplyTo, "回覆地址（claims@prize.example.org）與寄件者的網域不同")], collapsed.Warnings);
        Assert.Empty(Card(opened, 12).Warnings);
        Assert.Equal([new ReadingCardWarning(ReadingCardWarningKind.ReplyTo, "2 個回覆地址（a@prize.example.org 等）與寄件者的網域不同")], Card(opened, 13).Warnings);
        Assert.Empty(Card(opened, 14).Warnings);
    }

    [Fact]
    public async Task A_message_with_deceptive_links_is_marked_once_its_content_has_been_processed()
    {
        _renderer.Render = request => new RenderedMessage(request.Message)
        {
            FrameContent = "<p>內文</p>",
            FrameCsp = "default-src 'none'",
            DeceptiveLinkCount = request.Message == new MessageId(12) ? 2 : 0,
        };
        Thread(1, [Message(11, Shop, unread: true), Message(12, Shop, replyTo: [new EmailAddress(null, "x@prize.example.org")])]);

        using Opened opened = await OpenAsync(1);

        Assert.Empty(Card(opened, 11).Warnings);
        Assert.Equal(
            [
                new ReadingCardWarning(ReadingCardWarningKind.ReplyTo, "回覆地址（x@prize.example.org）與寄件者的網域不同"),
                new ReadingCardWarning(ReadingCardWarningKind.DeceptiveLinks, "含有文字與實際網址不符的連結"),
            ],
            Card(opened, 12).Warnings);
    }

    [Fact]
    public async Task The_warnings_are_in_english_when_the_interface_is()
    {
        using CultureScope english = CultureScope.English();
        Thread(1, [Message(11, Shop, replyTo: [new EmailAddress(null, "claims@prize.example.org")])]);

        using Opened opened = await OpenAsync(1);

        Assert.Equal("The reply-to address (claims@prize.example.org) is in a different domain from the sender", Assert.Single(Card(opened, 11).Warnings).Text);
    }

    private static ReadingCard Card(Opened opened, long message) =>
        opened.Reading.Items.OfType<ReadingCardItem>().Select(item => item.Card).Single(card => card.Message.Value == message);

    private static ThreadMessage Message(
        long id,
        EmailAddress from,
        bool unread = false,
        bool draft = false,
        string? unsubscribe = null,
        string? post = null,
        IReadOnlyList<EmailAddress>? replyTo = null) => new(
        new MessageId(id),
        from,
        [from == Me ? Shop : Me],
        [],
        FixedTimeProvider.Thursday.AddMinutes(id - 100),
        unread,
        draft,
        [],
        BodyAvailability.Available)
        {
            Snippet = "摘要",
            ListUnsubscribe = unsubscribe,
            ListUnsubscribePost = post,
            ReplyTo = replyTo ?? [],
        };

    private void Thread(long id, IReadOnlyList<ThreadMessage> messages)
    {
        _reader.Threads[T(id)] = new ThreadContent(T(id), Mail.Work, "本週優惠", messages);
        foreach (ThreadMessage message in messages)
        {
            _bodies.Available(message.Id.Value, $"內文 {message.Id.Value}");
        }
    }

    private async Task<Opened> OpenAsync(long thread, bool unsubscribe = true, bool commands = false)
    {
        _source.Data = _ => Mail.Threads(3);
        var list = new ThreadListViewModel(_workspace, _source, _directory, Mail.NoSync(), _time, new InlineSynchronizationContext());
        await list.ActivateAsync(_cancellationToken);
        var reading = new ReadingViewModel(
            _workspace,
            list,
            _reader,
            _directory,
            _bodies,
            _renderer,
            new FakeWatcher(),
            new FakeRemoteContent(),
            new ConfirmationService(new RecordingConfirmationPresenter()),
            new FakeAttachmentFiles(),
            _time,
            new InlineSynchronizationContext(),
            new FakeContentService(),
            unsubscribe: unsubscribe ? _unsubscribe.Actions : null);
        if (commands)
        {
            reading.MessageCommands = new AvailableCommands();
        }

        _workspace.Click(T(thread));
        await reading.CurrentLoad;
        return new Opened(list, reading);
    }

    /// <summary>每個逐封命令都可用的執行者。</summary>
    private sealed class AvailableCommands : IReadingMessageCommands
    {
        public string? FindUnavailableReason(string commandId, ThreadId thread, MessageId message) => null;

        public void Execute(string commandId, ThreadId thread, MessageId message)
        {
        }

        public void ShowMenu(ThreadId thread, MessageId message)
        {
        }
    }

    private sealed record Opened(ThreadListViewModel List, ReadingViewModel Reading) : IDisposable
    {
        public void Dispose()
        {
            Reading.Dispose();
            List.Dispose();
        }
    }
}
