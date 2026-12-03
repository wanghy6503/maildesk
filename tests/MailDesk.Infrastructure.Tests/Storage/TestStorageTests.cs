using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Storage;

/// <summary>測試替身本身要遵守寫入者的契約，否則以它驗證的元件結論不可靠。</summary>
public sealed class TestStorageTests
{
    [Fact]
    public async Task Participants_run_before_commit_in_registration_order_and_share_transaction_state()
    {
        var order = new List<string>();
        using var storage = new TestStorage(new Participant("first", order), new Participant("second", order));

        await storage.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, transaction => transaction.State<List<string>>().Add("work"), TestContext.Current.CancellationToken);

        Assert.Equal(["first:work", "second:work"], order);
    }

    [Fact]
    public async Task Failure_rolls_back_and_publishes_nothing()
    {
        using var storage = new TestStorage();

        Task failed = storage.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, transaction =>
        {
            InsertAccount(transaction);
            transaction.Changes.AccountChanged(new AccountId(1));
            throw new InvalidOperationException("boom");
        }, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() => failed);
        Assert.Equal(0L, await storage.ReadAsync((c, t) => Count(c, t), TestContext.Current.CancellationToken));
        Assert.Empty(storage.Published);
    }

    [Fact]
    public async Task Commits_with_changes_are_published_in_order_and_empty_commits_are_not()
    {
        using var storage = new TestStorage();
        var received = new List<long>();
        using IDisposable subscription = storage.Subscribe(set => received.Add(set.Sequence));

        await storage.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, transaction =>
        {
            InsertAccount(transaction);
            transaction.Changes.AccountChanged(new AccountId(1));
        }, TestContext.Current.CancellationToken);
        await storage.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, _ => { }, TestContext.Current.CancellationToken);
        await storage.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, transaction => transaction.Changes.AccountChanged(new AccountId(1)), TestContext.Current.CancellationToken);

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
