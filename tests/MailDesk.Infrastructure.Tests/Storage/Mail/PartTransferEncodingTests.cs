using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Mail;

/// <summary>MIME 部分的傳輸編碼隨郵件結構寫入，按部分下載時依它解碼。</summary>
public sealed class PartTransferEncodingTests : IDisposable
{
    private readonly MailFixture _mail = new();

    public void Dispose() => _mail.Dispose();

    [Fact]
    public void Part_encoding_is_a_later_migration_than_the_sync_tables()
    {
        Migration migration = Assert.Single(StorageSchema.Migrations, m => m.Version == 3);
        Assert.Equal("part_encoding", migration.Name);
    }

    [Fact]
    public async Task Each_part_stores_its_transfer_encoding_or_null_when_none_was_declared()
    {
        AccountId account = await _mail.AddAccountAsync();
        FolderId inbox = await _mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        var message = new IncomingMessage
        {
            MessageIdHeader = "<parts-1@example.com>",
            Subject = "Quarterly report",
            Date = new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero),
            Addresses = new MessageAddresses { From = [new EmailAddress("Mei", "mei@example.com")] },
            Parts =
            [
                new MessagePart("1", "text/plain", PartRole.Body) { Charset = "big5", TransferEncoding = "quoted-printable" },
                new MessagePart("2", "application/pdf", PartRole.Attachment) { FileName = "report.pdf", TransferEncoding = "base64" },
                new MessagePart("3", "application/octet-stream", PartRole.Other),
            ],
        };

        StoredMessage stored = await _mail.DeliverAsync(account, inbox, message, uid: 1);

        Assert.Equal(
            [("1", "quoted-printable"), ("2", "base64"), ("3", null)],
            _mail.Query<(string, string?)>(
                "SELECT section, transfer_encoding FROM message_part WHERE message_id = @id ORDER BY section",
                new { id = stored.Id.Value }));
    }
}
