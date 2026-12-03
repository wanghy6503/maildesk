using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace MailDesk.Infrastructure.Tests.Storage.Lists;

/// <summary>
/// 清單實際執行的成員關係查詢，每一個都沿著清單排序的索引讀取：計畫使用 <c>thread_folder_by_order</c>，
/// 而且沒有為排序建立暫存 B 樹。查詢文字由資料庫的追蹤取得（參數已代入），所以檢查的是真正執行的敘述。
/// </summary>
public sealed class ThreadListQueryPlanTests : IDisposable
{
    private const string MembershipQueryPrefix = "SELECT thread_id, last_message_at, unread_count FROM thread_folder";

    private readonly ListFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Every_membership_query_reads_the_list_order_index_without_a_temporary_sort()
    {
        AccountId a = await _fixture.Mail.AddAccountAsync("a@example.com");
        AccountId b = await _fixture.Mail.AddAccountAsync("b@example.com");
        FolderId aInbox = await _fixture.Mail.CollectionAsync(a, "INBOX", CollectionRole.Inbox);
        FolderId bInbox = await _fixture.Mail.CollectionAsync(b, "INBOX", CollectionRole.Inbox);
        for (int i = 0; i < 6; i++)
        {
            await _fixture.DeliverAsync(a, aInbox, $"a{i}", i, i % 2 == 0 ? PlacementFlagSet.None : PlacementFlagSet.Seen);
            await _fixture.DeliverAsync(b, bInbox, $"b{i}", i);
        }

        List<string> statements = await TraceAsync(async () =>
        {
            foreach (ThreadFilter filter in Enum.GetValues<ThreadFilter>())
            {
                var view = new MailboxView(MailboxViewKind.UnifiedInbox) { Filter = filter };
                (IThreadListQuery query, _, _) = await _fixture.OpenAsync(view, count: 2);
                using (query)
                {
                    await query.LoadMoreAsync(2, TestContext.Current.CancellationToken);

                    // 重新查詢界線以內的範圍，並探查界線之後是否還有
                    await _fixture.DeliverAsync(a, aInbox, $"new-{filter}", 100);
                    _fixture.Settle();
                }
            }
        });

        List<string> membership = [.. statements.Where(s => s.StartsWith(MembershipQueryPrefix, StringComparison.Ordinal)).Distinct()];
        Assert.Contains(membership, s => s.Contains(") < (", StringComparison.Ordinal) && s.Contains("LIMIT", StringComparison.Ordinal));
        Assert.Contains(membership, s => s.Contains(") >= (", StringComparison.Ordinal));
        Assert.All(membership, sql =>
        {
            string plan = Plan(sql);
            TestContext.Current.TestOutputHelper?.WriteLine($"{sql}{Environment.NewLine}  -> {plan}");
            Assert.True(plan.Contains("INDEX thread_folder_by_order (folder_id=? AND (last_message_at,thread_id)", StringComparison.Ordinal), $"{sql}{Environment.NewLine}{plan}");
            Assert.False(plan.Contains("TEMP B-TREE", StringComparison.Ordinal), $"{sql}{Environment.NewLine}{plan}");
        });
    }

    /// <summary>執行 <paramref name="work"/> 期間記錄連線上開始執行的每個敘述（參數已代入）。</summary>
    private async Task<List<string>> TraceAsync(Func<Task> work)
    {
        var statements = new List<string>();
        sqlite3 handle = _fixture.Mail.Connection.Handle!;
        raw.sqlite3_trace(handle, (strdelegate_trace)((_, sql) => statements.Add(sql)), null);
        try
        {
            await work();
        }
        finally
        {
            raw.sqlite3_trace(handle, (strdelegate_trace)null!, null);
        }

        return statements;
    }

    private string Plan(string sql)
    {
        using SqliteCommand command = _fixture.Mail.Connection.CreateCommand();
#pragma warning disable CA2100 // 追蹤取得的、由清單自己產生的敘述
        command.CommandText = "EXPLAIN QUERY PLAN " + sql;
#pragma warning restore CA2100
        using SqliteDataReader reader = command.ExecuteReader();
        var details = new List<string>();
        while (reader.Read())
        {
            details.Add(reader.GetString(3));
        }

        return string.Join(Environment.NewLine, details);
    }
}
