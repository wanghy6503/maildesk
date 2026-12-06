using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Ai;

/// <summary>
/// 結果快取隨郵件儲存的刪除一起消失：移除帳號、清除孤兒郵件都在郵件儲存自己的交易中刪除對應的結果，
/// 不需要郵件儲存知道 AI 的資料表（外鍵串聯加上觸發程序）。
/// </summary>
public sealed class AiResultCascadeTests : IDisposable
{
    private readonly MailFixture _mail = new();

    public void Dispose() => _mail.Dispose();

    [Fact]
    public async Task Removing_an_account_deletes_its_results_in_the_same_transaction_and_leaves_other_accounts_alone()
    {
        (AccountId removed, StoredMessage first, StoredMessage second) = await ThreadAsync("me@example.com");
        (AccountId kept, StoredMessage other, _) = await ThreadAsync("other@example.com");
        InsertResult("a", removed, first.Id, second.Id);
        InsertResult("b", kept, other.Id);

        long insideTransaction = await _mail.WriteAsync(t =>
        {
            _mail.Store.DeleteAccount(t, removed);
            return (long)new Microsoft.Data.Sqlite.SqliteCommand("SELECT count(*) FROM ai_result", t.Connection, t.Transaction).ExecuteScalar()!;
        });

        Assert.Equal(1L, insideTransaction);
        Assert.Equal(["b"], _mail.Query<string>("SELECT text FROM ai_result"));
        Assert.Equal([other.Id.Value], _mail.Query<long>("SELECT message_id FROM ai_result_source"));
    }

    [Fact]
    public async Task Purging_one_orphaned_message_deletes_every_result_that_used_it()
    {
        (AccountId account, StoredMessage first, StoredMessage second) = await ThreadAsync("me@example.com");
        InsertResult("thread", account, first.Id, second.Id);
        InsertResult("only-first", account, first.Id);
        InsertResult("only-second", account, second.Id);
        FolderId inbox = new(_mail.Scalar<long>("SELECT folder_id FROM placement WHERE message_id = @id", new { id = second.Id.Value }));

        await _mail.WriteAsync(t => _mail.Store.RemovePlacement(t, inbox, 1, 2));
        await _mail.WriteAsync(t => _mail.Store.PurgeOrphans(t, account, MailFixture.Start.AddYears(1), 10));

        Assert.Equal(0L, _mail.Scalar<long>("SELECT count(*) FROM message WHERE id = @id", new { id = second.Id.Value }));
        Assert.Equal(["only-first"], _mail.Query<string>("SELECT text FROM ai_result"));
        Assert.Equal([first.Id.Value], _mail.Query<long>("SELECT message_id FROM ai_result_source"));
        _mail.AssertConsistent();
    }

    private async Task<(AccountId Account, StoredMessage First, StoredMessage Second)> ThreadAsync(string address)
    {
        AccountId account = await _mail.AddAccountAsync(address);
        FolderId inbox = await _mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        StoredMessage first = await _mail.DeliverAsync(account, inbox, TestMail.Message("first-" + address), uid: 1);
        StoredMessage second = await _mail.DeliverAsync(account, inbox, TestMail.Message("second-" + address, inReplyTo: ["first-" + address]), uid: 2);
        Assert.Equal(first.Thread, second.Thread);
        return (account, first, second);
    }

    private void InsertResult(string text, AccountId account, params MessageId[] sources)
    {
        long id = _mail.Scalar<long>(
            """
            INSERT INTO ai_result (cache_key, action, account_id, text, provider_id, model_profile_id, model_profile_version, model_display_name, created_at)
            VALUES (@key, 'summarize', @account, @text, 'p', 'm', 1, 'Model', 0) RETURNING id
            """,
            new { key = TestMail.Hash(text.GetHashCode(StringComparison.Ordinal)), account = account.Value, text });
        foreach (MessageId source in sources)
        {
            _mail.Scalar<long>("INSERT INTO ai_result_source (result_id, message_id) VALUES (@id, @message) RETURNING result_id", new { id, message = source.Value });
        }
    }
}
