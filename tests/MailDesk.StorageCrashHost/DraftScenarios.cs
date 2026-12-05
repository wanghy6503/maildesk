using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.StorageCrashHost;

/// <summary>
/// 草稿保存的當機情境：建立一份草稿、撰寫檢視開啟它（開啟中）、提交第 2 個修訂，接著保存第 3 個修訂，
/// 在它的交易提交之前（所有交易參與者都已執行），或提交之後暫停，等待被強制終止。
/// </summary>
internal static class DraftScenarios
{
    public static void Run(ProfileLayout layout, bool commitThirdRevision)
    {
        Directory.CreateDirectory(layout.Root);
        new MigrationRunner(new StorageConnectionFactory(layout.DatabaseFile), layout.BackupsDirectory, StorageSchema.Migrations, TimeProvider.System, NullLogger<MigrationRunner>.Instance)
            .Migrate();
        var store = new MailStore(TimeProvider.System);
        var drafts = new DraftStore(store, TimeProvider.System);
        var content = new ContentStore(layout.ContentDirectory, NullLogger<ContentStore>.Instance);
        var pause = new PauseBeforeCommit();
        var writer = new StorageWriter(
            new StorageConnectionFactory(layout.DatabaseFile),
            [store, new SearchIndex(content), pause],
            TimeProvider.System,
            NullLogger<StorageWriter>.Instance);

        DraftId draft = writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, t =>
        {
            AccountId account = store.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
            store.UpsertCollection(t, account, CollectionKind.Folder, "Drafts", "/", CollectionRole.Drafts);
            DraftId created = drafts.Create(t, new NewDraft(account, DraftKind.New, "<crash@example.com>", DraftFormat.Html) { Subject = "First", Document = "{}" });
            DraftStore.Open(t, created);
            return created;
        }).GetAwaiter().GetResult();

        Save(writer, drafts, draft, revision: 1, Protocol.CommittedDraftSubject);
        if (commitThirdRevision)
        {
            Save(writer, drafts, draft, revision: 2, Protocol.LastDraftSubject);
            Pause();
        }

        pause.Armed = true;
        Save(writer, drafts, draft, revision: 2, Protocol.LastDraftSubject);
    }

    private static void Save(StorageWriter writer, DraftStore drafts, DraftId draft, long revision, string subject) =>
        writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, t =>
        {
            var addresses = new DraftAddresses([new EmailAddress(null, "alice@example.com")], [], []);
            DraftSaveOutcome outcome = drafts.Save(t, draft, revision, new DraftContent(null, addresses, subject, DraftFormat.Html, "{}", $"<p>{subject}</p>", subject), userModified: true);
            if (outcome.Status != DraftSaveStatus.Saved)
            {
                throw new InvalidOperationException($"Saving revision {revision + 1} failed: {outcome.Status}");
            }
        }).GetAwaiter().GetResult();

    private static void Pause()
    {
        Console.Out.WriteLine(Protocol.Paused);
        Console.Out.Flush();
        Thread.Sleep(Timeout.Infinite);
    }

    /// <summary>啟動之後的那一次交易在所有參與者都執行完、提交之前暫停。</summary>
    private sealed class PauseBeforeCommit : ITransactionParticipant
    {
        public volatile bool Armed;

        public void BeforeCommit(IWriteTransaction transaction)
        {
            if (Armed)
            {
                Pause();
            }
        }
    }
}
