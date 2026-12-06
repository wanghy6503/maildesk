using Dapper;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Ai.Proposals;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Ai.Proposals;

/// <summary>
/// 以產品的寫入者與讀取端（暫存目錄中的資料庫檔案）同時採用同一個提案：只有一個呼叫端取得它，其他的什麼都不改變。
/// </summary>
public sealed class AiProposalConcurrencyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
    private readonly StorageWriter _writer;
    private readonly StorageReader _reader;

    public AiProposalConcurrencyTests()
    {
        Directory.CreateDirectory(_root);
        var connections = new StorageConnectionFactory(Path.Combine(_root, "mail.db"));
        new MigrationRunner(connections, Path.Combine(_root, "backups"), StorageSchema.Migrations, TimeProvider.System, NullLogger<MigrationRunner>.Instance).Migrate();
        _writer = new StorageWriter(connections, [], TimeProvider.System, NullLogger<StorageWriter>.Instance);
        _reader = new StorageReader(connections);
    }

    public void Dispose()
    {
        _writer.Dispose();
        _reader.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task Concurrent_claims_of_one_proposal_succeed_exactly_once()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        long thread = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.Maintenance,
            t =>
            {
                t.Connection.Execute(
                    "INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES ('me@example.com', 'Me', 1, 'imap', 0, 0)",
                    transaction: t.Transaction);
                return t.Connection.ExecuteScalar<long>("INSERT INTO thread (account_id, subject) VALUES (1, 'Hello') RETURNING id", transaction: t.Transaction);
            },
            token);
        var store = new AiProposalStore(_reader, _writer, TimeProvider.System, NullLogger<AiProposalStore>.Instance);
        AiProposalId id = await store.SubmitAsync(
            new AiProposalRequest(new AiProposalOrigin(AiClientKind.Mcp, "s", "Agent"), AiProposalKind.Archive, [new ThreadId(thread)], NoProposalParameters.Instance, null),
            token);

        AiProposal?[] claims = await Task.WhenAll(
            Enumerable.Range(0, 16).Select(_ => Task.Run(() => store.BeginApplyAsync(id, NoProposalParameters.Instance, token), token)));

        Assert.Single(claims, claim => claim is not null);
        AiProposal current = (await store.GetAsync(id, token))!;
        Assert.True(current.IsApplying);
    }
}
