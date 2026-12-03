using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.Integration.Tests.Protocols;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;
using MimeKit;

namespace MailDesk.Integration.Tests.Mime;

/// <summary>
/// 改變整個程序的 MimeKit 預設解析選項的測試：不與其他測試平行執行（在所有可平行的測試之後才執行），
/// 結束時還原，其他測試看到的仍是 MimeKit 的預設值。
/// </summary>
[CollectionDefinition(nameof(ProcessWideMimeSettings), DisableParallelization = true)]
public sealed class ProcessWideMimeSettings;

/// <summary>
/// 啟動設定放寬單一標頭的長度上限之後，超過預設 16 KB 的 References 在完整摘要中不再消失，
/// 同一段抓取的退訂標頭也還在，對應後的郵件帶有完整的 References。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed class LongHeaderStartupTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task References_over_16_kb_vanish_with_the_default_limit_and_survive_after_startup_configuration()
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Alice Example", "alice@example.com"));
        message.To.Add(new MailboxAddress("Bob Example", "bob@example.org"));
        message.Subject = "Very long thread";
        message.MessageId = "long-thread@example.com";
        foreach (int i in Enumerable.Range(0, 600))
        {
            message.References.Add($"thread-message-{i:D4}@example.com");
        }

        message.Headers.Add("List-Unsubscribe", "<mailto:leave@example.com>");
        message.Body = new TextPart("plain") { Text = "Body\r\n" };
        Assert.True(message.Headers[HeaderId.References]!.Length > 16 * 1024);
        ImapTestAccount account = fixture.CreateAccount();
        await account.SeedAsync("INBOX", [new TestMessage(message, MessageFlags.None, DateTimeOffset.UnixEpoch.AddYears(56))], _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();

        int defaultLimit = ParserOptions.Default.MaxHeaderLength;
        Assert.Equal(16 * 1024, defaultLimit);
        MessageMapping before;
        MessageMapping after;
        try
        {
            before = await FetchAndMapAsync(account, proxy);
            MimeStartup.Configure();
            after = await FetchAndMapAsync(account, proxy);
        }
        finally
        {
            ParserOptions.Default.MaxHeaderLength = defaultLimit;
        }

        Assert.Empty(before.Message.References);
        Assert.Null(before.Message.ListUnsubscribe);
        Assert.Equal(600, after.Message.References.Count);
        Assert.Equal("thread-message-0000@example.com", after.Message.References[0]);
        Assert.Equal("thread-message-0599@example.com", after.Message.References[^1]);
        Assert.Equal("<mailto:leave@example.com>", after.Message.ListUnsubscribe);
        Assert.Equal("long-thread@example.com", after.Message.MessageIdHeader);
        Assert.Empty(after.Problems);
    }

    /// <summary>每次以新的連線抓取：MailKit 的用戶端在第一次開啟資料夾時取用預設的解析選項並固定下來。</summary>
    private async Task<MessageMapping> FetchAndMapAsync(ImapTestAccount account, FaultProxy proxy)
    {
        await using ImapSession session = await account.ConnectAsync(proxy, _cancellationToken);
        await session.ExamineAsync("INBOX", _cancellationToken);
        FetchResult<FullMessageSummary> result = await session.FetchSummariesAsync(new UidRange(1, 1), _cancellationToken);
        Assert.True(result.IsComplete);
        return IncomingMessageMapper.Map(Assert.Single(result.Items));
    }
}
