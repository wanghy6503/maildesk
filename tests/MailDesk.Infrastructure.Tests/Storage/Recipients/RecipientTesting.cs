using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Recipients;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Storage.Recipients;

/// <summary>收件者歷史的一列。</summary>
internal sealed record RecipientRow(string Address, string? DisplayName, long SentCount, long ReceivedCount, long LastSeenAt);

/// <summary>
/// 收件者歷史測試的環境：<see cref="TestStorage"/> 依序登錄郵件儲存與收件者歷史兩個交易參與者，
/// 排名查詢經由同一個儲存讀取。
/// </summary>
internal sealed class RecipientFixture : IDisposable
{
    public const string Me = "me@example.com";

    private int _messageNumber;

    public RecipientFixture()
    {
        Time = new ManualTime(MailFixture.Start);
        Store = new MailStore(Time);
        Storage = new TestStorage(Store, new RecipientHistoryRecorder());
        Reader = new StorageRecipientHistoryReader(Storage);
    }

    public ManualTime Time { get; }

    public MailStore Store { get; }

    public TestStorage Storage { get; }

    public StorageRecipientHistoryReader Reader { get; }

    public SqliteConnection Connection => Storage.Connection;

    public Task<T> WriteAsync<T>(Func<IWriteTransaction, T> work) =>
        Storage.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, work, TestContext.Current.CancellationToken);

    public Task WriteAsync(Action<IWriteTransaction> work) =>
        Storage.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, work, TestContext.Current.CancellationToken);

    public Task<AccountId> AddAccountAsync(string address = Me, bool usesLabels = false) =>
        WriteAsync(t =>
        {
            AccountId account = Store.AddAccount(t, new NewAccount(address, "Me", usesLabels ? AccountProvider.Gmail : AccountProvider.Imap));
            Store.SetUsesLabels(t, account, usesLabels);
            return account;
        });

    public Task<FolderId> CollectionAsync(AccountId account, string path, CollectionRole role = CollectionRole.General, CollectionKind kind = CollectionKind.Folder) =>
        WriteAsync(t => Store.UpsertCollection(t, account, kind, path, "/", role));

    /// <summary>新增帳號與它的收件匣。</summary>
    public async Task<(AccountId Account, FolderId Inbox)> SetupAsync(string address = Me)
    {
        AccountId account = await AddAccountAsync(address);
        return (account, await CollectionAsync(account, "INBOX", CollectionRole.Inbox));
    }

    /// <summary>寫入郵件並在同一個交易中加入一份副本。</summary>
    public Task<StoredMessage> DeliverAsync(AccountId account, FolderId folder, IncomingMessage message, PlacementFlagSet flags = PlacementFlagSet.None, long uidValidity = 1) =>
        WriteAsync(t => Place(t, account, folder, message, flags, uidValidity));

    /// <summary>在呼叫端的交易中寫入郵件與一份副本，UID 自動遞增。</summary>
    public StoredMessage Place(IWriteTransaction transaction, AccountId account, FolderId folder, IncomingMessage message, PlacementFlagSet flags = PlacementFlagSet.None, long uidValidity = 1)
    {
        StoredMessage stored = Store.WriteMessage(transaction, account, message);
        Store.UpsertPlacement(transaction, stored.Id, folder, uidValidity, Interlocked.Increment(ref _messageNumber), flags);
        return stored;
    }

    /// <summary>
    /// 建立一封郵件；每次呼叫有不同的 Message-ID，所以不會被當成另一封郵件的副本。收信時間預設為測試的起點。
    /// </summary>
    public IncomingMessage Mail(
        EmailAddress from,
        EmailAddress[]? to = null,
        EmailAddress[]? cc = null,
        EmailAddress[]? bcc = null,
        DateTimeOffset? received = null,
        string? messageId = null) =>
        new()
        {
            MessageIdHeader = messageId ?? $"<m{Interlocked.Increment(ref _messageNumber)}@example.net>",
            Subject = "Subject",
            Addresses = new MessageAddresses { From = [from], To = to ?? [A(Me)], Cc = cc ?? [], Bcc = bcc ?? [] },
            Date = received ?? MailFixture.Start,
            ReceivedAt = received ?? MailFixture.Start,
        };

    public static EmailAddress A(string address, string? name = null) => new(name, address);

    /// <summary>帳號的收件者歷史，依位址排列。</summary>
    public List<RecipientRow> Rows(AccountId account) =>
        Connection.Query<RecipientRow>(
            "SELECT address AS Address, display_name AS DisplayName, sent_count AS SentCount, received_count AS ReceivedCount, last_seen_at AS LastSeenAt"
            + " FROM recipient WHERE account_id = @id ORDER BY address",
            new { id = account.Value }).AsList();

    /// <summary>一個位址的紀錄；沒有時為 <see langword="null"/>。</summary>
    public RecipientRow? Row(AccountId account, string address) => Rows(account).SingleOrDefault(r => r.Address == address);

    public void Dispose() => Storage.Dispose();
}
