using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Invites;

/// <summary>邀請答案的資料表：答案只能是三種之一、UID 不能是空的、SEQUENCE 不是負數、郵件必須存在，郵件刪除時答案一併刪除。</summary>
public sealed class InviteSchemaTests : IDisposable
{
    private readonly MailStore _store = new(TimeProvider.System);
    private readonly TestStorage _storage;

    public InviteSchemaTests() => _storage = new TestStorage(_store);

    public void Dispose() => _storage.Dispose();

    [Theory]
    [InlineData("INSERT INTO invite_response (message_id, uid, sequence, response, responded_at) VALUES (@id, 'u', 0, 'maybe', 0)")]
    [InlineData("INSERT INTO invite_response (message_id, uid, sequence, response, responded_at) VALUES (@id, '', 0, 'accepted', 0)")]
    [InlineData("INSERT INTO invite_response (message_id, uid, sequence, response, responded_at) VALUES (@id, 'u', -1, 'accepted', 0)")]
    [InlineData("INSERT INTO invite_response (message_id, uid, sequence, response, responded_at) VALUES (@id + 1000, 'u', 0, 'accepted', 0)")]
    public async Task Rows_that_break_an_invariant_are_rejected(string sql)
    {
        long message = await MessageAsync();

        Assert.Throws<SqliteException>(() => _storage.Connection.Execute(sql, new { id = message }));
    }

    [Fact]
    public async Task An_answer_is_deleted_with_its_message()
    {
        long message = await MessageAsync();
        _storage.Connection.Execute("INSERT INTO invite_response (message_id, uid, sequence, response, responded_at) VALUES (@id, 'u', 2, 'tentative', 0)", new { id = message });

        _storage.Connection.Execute("DELETE FROM message WHERE id = @id", new { id = message });

        Assert.Equal(0, _storage.Connection.ExecuteScalar<int>("SELECT count(*) FROM invite_response"));
    }

    private Task<long> MessageAsync() =>
        _storage.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            t =>
            {
                AccountId account = _store.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
                return _store.WriteMessage(t, account, new IncomingMessage { MessageIdHeader = "<m@example.org>", Subject = "邀請" }).Id.Value;
            },
            TestContext.Current.CancellationToken);
}
