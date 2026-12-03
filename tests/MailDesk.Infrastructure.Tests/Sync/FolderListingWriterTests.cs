using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Sync;

/// <summary>列出資料夾的寫入：伺服器沒有列出的集合何時刪除，特別是 Gmail 在 IMAP 中隱藏的標籤。</summary>
public sealed class FolderListingWriterTests
{
    [Fact]
    public async Task A_label_hidden_from_imap_that_messages_carry_is_kept_while_unlisted_unused_labels_and_folders_are_removed()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync(usesLabels: true);
        FolderId all = await fixture.CollectionAsync(account, "[Gmail]/All Mail", CollectionRole.All);
        FolderId inbox = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox, CollectionKind.Label);
        FolderId unusedLabel = await fixture.CollectionAsync(account, "Gone", CollectionRole.General, CollectionKind.Label);
        FolderId oldFolder = await fixture.CollectionAsync(account, "Old", CollectionRole.General);
        var directory = new LabelDirectory(
            new Dictionary<string, FolderId> { ["INBOX"] = inbox },
            new Dictionary<GmailSystemLabel, FolderId> { [GmailSystemLabel.Inbox] = inbox },
            "/");
        var summary = new FullMessageSummary
        {
            Uid = 7,
            Flags = ImapFlagSet.Seen,
            GmailMessageId = 1_234_567,
            GmailThreadId = 7_654_321,
            Envelope = new ImapEnvelope { Subject = "Hello", MessageId = "m1@example.com", From = [new EnvelopeAddress(null, "alice@example.com")] },
            Labels = [GmailLabel.Classify("\\Inbox"), GmailLabel.Classify("Hidden/Label")],
        };

        // 寫入郵件時以不認得的名稱建立標籤（它在 IMAP 中隱藏，伺服器不會列出它）
        var writer = new FolderSyncWriter(fixture.Store, account, all, uidValidity: 3, directory);
        StoredMessage stored = await fixture.WriteAsync(t => writer.WriteMessage(t, summary, IncomingMessageMapper.Map(summary)));
        long hidden = fixture.Query<long>("SELECT id FROM folder WHERE account_id = @account AND path = 'Hidden/Label'", new { account = account.Value }).Single();

        var listing = new FolderListing(
            [Folder("INBOX", FolderTreatment.Label, CollectionRole.Inbox, GmailSystemLabel.Inbox), Folder("[Gmail]/All Mail", FolderTreatment.Synced, CollectionRole.All)],
            UsesLabels: true);
        FolderListingResult result = await fixture.WriteAsync(t => FolderListingWriter.Write(t, fixture.Store, account, listing));

        Assert.Equal(new[] { unusedLabel.Value, oldFolder.Value }.Order(), result.Removed.Select(id => id.Value).Order());
        Assert.Equal([all], result.Folders.Select(folder => folder.Id));
        Assert.Equal([new FolderId(hidden)], result.Labels!.Resolve([GmailLabel.Classify("Hidden/Label")]).Labels);
        Assert.Equal(
            new[] { inbox.Value, hidden }.Order(),
            fixture.Query<long>("SELECT label_id FROM message_label WHERE message_id = @id ORDER BY label_id", new { id = stored.Id.Value }));

        // 再列出一次：保留的標籤不會被刪除後又在下次寫入時重新建立
        FolderListingResult again = await fixture.WriteAsync(t => FolderListingWriter.Write(t, fixture.Store, account, listing));
        Assert.Empty(again.Removed);
        Assert.Equal([new FolderId(hidden)], again.Labels!.Resolve([GmailLabel.Classify("Hidden/Label")]).Labels);
        fixture.AssertConsistent();
    }

    private static RemoteFolder Folder(string path, FolderTreatment treatment, CollectionRole role, GmailSystemLabel? system = null) =>
        new() { Path = path, Delimiter = '/', Treatment = treatment, Role = role, SystemLabel = system };
}
