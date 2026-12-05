using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Storage.Mail;

/// <summary>可以手動前進的時間來源。</summary>
internal sealed class ManualTime(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>以 <see cref="TestStorage"/> 與登錄為交易參與者的 <see cref="MailStore"/> 組成的測試環境。</summary>
internal sealed class MailFixture : IDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    public MailFixture()
    {
        Time = new ManualTime(Start);
        Store = new MailStore(Time);
        Operations = new OperationLog(Time);
        Drafts = new DraftStore(Store, Time);
        Storage = new TestStorage(Store);
    }

    public ManualTime Time { get; }

    public MailStore Store { get; }

    /// <summary>操作日誌；郵件儲存是同一個交易的參與者，所以日誌的寫入也在提交前重算。</summary>
    public OperationLog Operations { get; }

    /// <summary>草稿儲存；本機草稿郵件經由同一個郵件儲存寫入，所以草稿的寫入也在提交前重算。</summary>
    public DraftStore Drafts { get; }

    public TestStorage Storage { get; }

    public SqliteConnection Connection => Storage.Connection;

    /// <summary>最後一次發布的變更集。</summary>
    public ChangeSet LastChanges => Storage.Published[^1];

    public Task<T> WriteAsync<T>(Func<IWriteTransaction, T> work, ChangeOrigin origin = ChangeOrigin.Sync) =>
        Storage.ExecuteAsync(WritePriority.Sync, origin, work, TestContext.Current.CancellationToken);

    public Task WriteAsync(Action<IWriteTransaction> work, ChangeOrigin origin = ChangeOrigin.Sync) =>
        Storage.ExecuteAsync(WritePriority.Sync, origin, work, TestContext.Current.CancellationToken);

    public T Scalar<T>(string sql, object? parameters = null) => Connection.ExecuteScalar<T>(sql, parameters)!;

    public List<T> Query<T>(string sql, object? parameters = null) => Connection.Query<T>(sql, parameters).AsList();

    public Task<AccountId> AddAccountAsync(string address = "me@example.com", bool usesLabels = false) =>
        WriteAsync(t =>
        {
            AccountId account = Store.AddAccount(t, new NewAccount(address, "Me", usesLabels ? AccountProvider.Gmail : AccountProvider.Imap));
            Store.SetUsesLabels(t, account, usesLabels);
            return account;
        });

    public Task<FolderId> CollectionAsync(AccountId account, string path, CollectionRole role = CollectionRole.General, CollectionKind kind = CollectionKind.Folder) =>
        WriteAsync(t => Store.UpsertCollection(t, account, kind, path, "/", role));

    /// <summary>寫入郵件並在同一個交易中加入一份副本。</summary>
    public Task<StoredMessage> DeliverAsync(AccountId account, FolderId folder, IncomingMessage message, long uid, PlacementFlagSet flags = PlacementFlagSet.None, long uidValidity = 1) =>
        WriteAsync(t =>
        {
            StoredMessage stored = Store.WriteMessage(t, account, message);
            Store.UpsertPlacement(t, stored.Id, folder, uidValidity, uid, flags);
            return stored;
        });

    /// <summary>討論串在各集合的成員關係：集合 → (郵件數, 未讀數, 最後時間)。</summary>
    public Dictionary<long, (long Count, long Unread, long Last)> Memberships(ThreadId thread) =>
        Query<(long, long, long, long)>(
                "SELECT folder_id, message_count, unread_count, last_message_at FROM thread_folder WHERE thread_id = @id", new { id = thread.Value })
            .ToDictionary(r => r.Item1, r => (r.Item2, r.Item3, r.Item4));

    /// <summary>集合的計數：(討論串數, 未讀討論串數)。</summary>
    public (long Threads, long Unread) Counts(FolderId folder) =>
        Query<(long, long)>("SELECT thread_count, unread_thread_count FROM folder WHERE id = @id", new { id = folder.Value }).Single();

    /// <summary>帳號的檢視集合：(星號, 所有郵件)。</summary>
    public (FolderId Starred, FolderId AllMail) Views(AccountId account)
    {
        Dictionary<string, long> views = Query<(string, long)>(
            "SELECT role, id FROM folder WHERE account_id = @id AND kind = 'view'", new { id = account.Value }).ToDictionary(r => r.Item1, r => r.Item2);
        return (new FolderId(views["starred"]), new FolderId(views["all_mail"]));
    }

    /// <summary>以從頭計算的結果檢查資料庫，有任何不一致就失敗。</summary>
    public void AssertConsistent()
    {
        List<string> problems = MailOracle.Verify(Connection);
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    public void Dispose() => Storage.Dispose();
}

/// <summary>建立測試用郵件的輔助方法。</summary>
internal static class TestMail
{
    public static IncomingMessage Message(
        string? messageId,
        string subject = "Subject",
        string from = "alice@example.com",
        string[]? to = null,
        string[]? cc = null,
        DateTimeOffset? date = null,
        DateTimeOffset? received = null,
        string[]? inReplyTo = null,
        string[]? references = null,
        string? providerMessageId = null,
        string? providerThreadId = null,
        MessagePart[]? parts = null) =>
        new()
        {
            MessageIdHeader = messageId,
            Subject = subject,
            Addresses = new MessageAddresses
            {
                From = [new EmailAddress(null, from)],
                To = [.. (to ?? ["me@example.com"]).Select(a => new EmailAddress(null, a))],
                Cc = [.. (cc ?? []).Select(a => new EmailAddress(null, a))],
            },
            Date = date ?? MailFixture.Start,
            ReceivedAt = received ?? MailFixture.Start,
            InReplyTo = inReplyTo ?? [],
            References = references ?? [],
            ProviderMessageId = providerMessageId,
            ProviderThreadId = providerThreadId,
            Parts = parts ?? [],
        };

    /// <summary>由一個種子產生 64 個小寫十六進位字元的雜湊。</summary>
    public static string Hash(int seed) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(BitConverter.GetBytes(seed)));
}
