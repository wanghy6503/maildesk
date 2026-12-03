using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Mail;

/// <summary>退訂標頭（List-Unsubscribe、List-Unsubscribe-Post）在建立郵件時寫入，之後不再改變。</summary>
public sealed class UnsubscribeHeaderTests : IDisposable
{
    private const string Unsubscribe = "<mailto:leave@example.com?subject=unsubscribe>, <https://lists.example.com/u/opaque-1>";
    private const string OneClick = "List-Unsubscribe=One-Click";

    private readonly MailFixture _mail = new();

    public void Dispose() => _mail.Dispose();

    [Fact]
    public async Task New_message_stores_both_unsubscribe_headers_as_given()
    {
        AccountId account = await _mail.AddAccountAsync();
        FolderId inbox = await _mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox);

        StoredMessage stored = await _mail.DeliverAsync(account, inbox, Message("list-1@example.com", Unsubscribe, OneClick), uid: 1);

        Assert.Equal((Unsubscribe, OneClick), Headers(stored.Id));
    }

    [Fact]
    public async Task Message_without_unsubscribe_headers_stores_nulls()
    {
        AccountId account = await _mail.AddAccountAsync();
        FolderId inbox = await _mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox);

        StoredMessage stored = await _mail.DeliverAsync(account, inbox, Message("plain-1@example.com", null, null), uid: 1);

        Assert.Equal((null, null), Headers(stored.Id));
    }

    [Fact]
    public async Task Existing_message_keeps_its_headers_when_a_copy_arrives_with_different_values()
    {
        AccountId account = await _mail.AddAccountAsync();
        FolderId inbox = await _mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        FolderId archive = await _mail.CollectionAsync(account, "Archive", CollectionRole.Archive);
        StoredMessage first = await _mail.DeliverAsync(account, inbox, Message("list-2@example.com", Unsubscribe, null), uid: 1);

        StoredMessage second = await _mail.DeliverAsync(account, archive, Message("list-2@example.com", "<mailto:other@example.org>", OneClick), uid: 5);

        Assert.False(second.Created);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal((Unsubscribe, null), Headers(first.Id));
    }

    private static IncomingMessage Message(string messageId, string? unsubscribe, string? post) => new()
    {
        MessageIdHeader = $"<{messageId}>",
        Subject = "Weekly digest",
        Date = new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero),
        Addresses = new MessageAddresses { From = [new EmailAddress("Lists", "news@lists.example.com")] },
        ListUnsubscribe = unsubscribe,
        ListUnsubscribePost = post,
    };

    private (string? Unsubscribe, string? Post) Headers(MessageId message) =>
        _mail.Query<(string?, string?)>(
                "SELECT list_unsubscribe, list_unsubscribe_post FROM message WHERE id = @id",
                new { id = message.Value })
            .Single();
}
