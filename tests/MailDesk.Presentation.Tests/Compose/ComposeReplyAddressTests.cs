using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Compose.Recipients;
using MailDesk.Presentation.Tests.Mailbox;
using static MailDesk.Presentation.Tests.Compose.ComposeTest;

namespace MailDesk.Presentation.Tests.Compose;

/// <summary>
/// 回覆時撰寫檢視在收件者旁顯示「回覆地址與寄件者不同」：來源郵件的回覆地址與寄件者的可註冊網域不同時；
/// 那些位址都已不在收件者中時消失。
/// </summary>
public sealed class ComposeReplyAddressTests : IDisposable
{
    private static readonly EmailAddress Sender = new("好物商店", "news@mail.shop.example.com");

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly ComposeHarness _harness = new(WorkAccount);
    private readonly FakeThreadReader _threads = new();

    public void Dispose() => _culture.Dispose();

    [Theory]
    [InlineData(DraftKind.Reply)]
    [InlineData(DraftKind.ReplyAll)]
    public async Task A_reply_to_a_message_whose_reply_to_is_elsewhere_shows_the_warning_beside_the_recipients(DraftKind kind)
    {
        GivenSource([new EmailAddress(null, "claims@prize.example.org")]);

        ComposeViewModel compose = await OpenAsync(State(1, kind, WorkAccount.Id, To("claims@prize.example.org"), "Re: 中獎通知"));

        Assert.True(compose.HasReplyAddressWarning);
        Assert.Equal("回覆地址與寄件者不同", compose.ReplyAddressWarning);
        Assert.Equal("這封回覆會寄到 claims@prize.example.org，原始郵件的寄件者是 news@mail.shop.example.com", compose.ReplyAddressDetail);
    }

    [Fact]
    public async Task The_warning_follows_the_recipients_and_leaves_once_those_addresses_are_removed()
    {
        GivenSource([new EmailAddress(null, "claims@prize.example.org"), new EmailAddress(null, "desk@prize.example.org")]);
        ComposeViewModel compose = await OpenAsync(State(1, DraftKind.ReplyAll, WorkAccount.Id, To("claims@prize.example.org", "desk@prize.example.org"), "Re: 中獎通知"));
        Assert.Equal("這封回覆會寄到 claims@prize.example.org, desk@prize.example.org，原始郵件的寄件者是 news@mail.shop.example.com", compose.ReplyAddressDetail);

        compose.Recipients.To.Remove(compose.Recipients.To.Tokens[0], RecipientChangeSource.User);
        Assert.True(compose.HasReplyAddressWarning);
        Assert.Equal("這封回覆會寄到 desk@prize.example.org，原始郵件的寄件者是 news@mail.shop.example.com", compose.ReplyAddressDetail);

        compose.Recipients.To.Remove(compose.Recipients.To.Tokens[0], RecipientChangeSource.User);
        Assert.False(compose.HasReplyAddressWarning);
        Assert.Null(compose.ReplyAddressWarning);
        Assert.Null(compose.ReplyAddressDetail);

        // 加回到副本（大小寫不同）時再出現
        compose.Recipients.Cc.Add([new EmailAddress(null, "DESK@prize.example.org")], RecipientChangeSource.User);
        Assert.Equal("回覆地址與寄件者不同", compose.ReplyAddressWarning);
        Assert.Equal("這封回覆會寄到 desk@prize.example.org，原始郵件的寄件者是 news@mail.shop.example.com", compose.ReplyAddressDetail);
    }

    [Fact]
    public async Task A_reply_to_in_the_same_organisation_shows_no_warning()
    {
        GivenSource([new EmailAddress(null, "support@shop.example.com")]);

        ComposeViewModel compose = await OpenAsync(State(1, DraftKind.Reply, WorkAccount.Id, To("support@shop.example.com"), "Re: 訂單"));

        Assert.False(compose.HasReplyAddressWarning);
        Assert.Null(compose.ReplyAddressWarning);
        Assert.Null(compose.ReplyAddressDetail);
    }

    [Fact]
    public async Task A_forward_never_shows_the_warning()
    {
        GivenSource([new EmailAddress(null, "claims@prize.example.org")]);

        ComposeViewModel compose = await OpenAsync(State(1, DraftKind.Forward, WorkAccount.Id, subject: "Fwd: 中獎通知"));

        Assert.False(compose.HasReplyAddressWarning);
    }

    [Fact]
    public async Task Without_the_thread_reader_or_the_source_message_there_is_no_warning()
    {
        GivenSource([new EmailAddress(null, "claims@prize.example.org")]);
        DraftEditState reply = State(1, DraftKind.Reply, WorkAccount.Id, To("claims@prize.example.org"), "Re: 中獎通知");

        ComposeViewModel withoutReader = await OpenAsync(reply, threads: false);
        ComposeViewModel sourceGone = await OpenAsync(reply with { Id = new DraftId(2), Source = new MessageId(999) });

        Assert.False(withoutReader.HasReplyAddressWarning);
        Assert.False(sourceGone.HasReplyAddressWarning);
    }

    private void GivenSource(IReadOnlyList<EmailAddress> replyTo) =>
        _threads.Threads[ReplyThread] = new ThreadContent(
            ReplyThread,
            Work,
            "中獎通知",
            [
                new ThreadMessage(Source, Sender, [new EmailAddress(null, "me@example.com")], [], new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.Zero), false, false, [], BodyAvailability.Available)
                {
                    ReplyTo = replyTo,
                },
            ]);

    private async Task<ComposeViewModel> OpenAsync(DraftEditState state, bool threads = true)
    {
        _harness.Drafts.Add(state);
        var compose = new ComposeViewModel(state.Id, threads ? _harness.Services with { Threads = _threads } : _harness.Services);
        Assert.True(await compose.LoadAsync(TestContext.Current.CancellationToken));
        return compose;
    }
}
