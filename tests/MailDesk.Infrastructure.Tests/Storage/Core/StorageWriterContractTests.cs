using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Storage.Core;

/// <summary>
/// 與測試替身的契約測試相同的情境，在真正的寫入者與讀取端上執行：以替身驗證的元件換成產品的儲存後，
/// 結論仍然成立。
/// </summary>
public sealed class StorageWriterContractTests : IDisposable
{
    private readonly StorageScratch _scratch = new StorageScratch().WithDatabase(StorageSchema.Migrations);

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public async Task Participants_run_before_commit_in_registration_order_and_share_transaction_state()
    {
        var order = new List<string>();
        using StorageWriter writer = _scratch.Writer(participants: [new Participant("first", order), new Participant("second", order)]);

        await writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, transaction => transaction.State<List<string>>().Add("work"), TestContext.Current.CancellationToken);

        Assert.Equal(["first:work", "second:work"], order);
    }

    [Fact]
    public async Task Failure_rolls_back_and_publishes_nothing()
    {
        using StorageWriter writer = _scratch.Writer();
        using StorageReader reader = _scratch.Reader();
        var published = new List<ChangeSet>();
        using IDisposable subscription = writer.Subscribe(published.Add);

        Task failed = writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, transaction =>
        {
            InsertAccount(transaction);
            transaction.Changes.AccountChanged(new AccountId(1));
            throw new InvalidOperationException("boom");
        }, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() => failed);
        Assert.Equal(0L, await reader.ReadAsync((c, t) => Count(c, t), TestContext.Current.CancellationToken));
        Assert.Empty(published);
    }

    [Fact]
    public async Task Commits_with_changes_are_published_in_order_and_empty_commits_are_not()
    {
        using StorageWriter writer = _scratch.Writer();
        var received = new List<long>();
        using IDisposable subscription = writer.Subscribe(set => received.Add(set.Sequence));

        await writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, transaction =>
        {
            InsertAccount(transaction);
            transaction.Changes.AccountChanged(new AccountId(1));
        }, TestContext.Current.CancellationToken);
        await writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, _ => { }, TestContext.Current.CancellationToken);
        await writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, transaction => transaction.Changes.AccountChanged(new AccountId(1)), TestContext.Current.CancellationToken);

        Assert.Equal([1L, 2L], received);
    }

    private static void InsertAccount(IWriteTransaction transaction)
    {
        using SqliteCommand command = transaction.Connection.CreateCommand();
        command.Transaction = transaction.Transaction;
        command.CommandText = "INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES ('a@example.com', 'A', 1, 'imap', 0, 0)";
        command.ExecuteNonQuery();
    }

    private static long Count(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT count(*) FROM account";
        return (long)command.ExecuteScalar()!;
    }

    private sealed class Participant(string name, List<string> order) : ITransactionParticipant
    {
        public void BeforeCommit(IWriteTransaction transaction) =>
            order.Add(name + ":" + string.Join(",", transaction.State<List<string>>()));
    }
}
