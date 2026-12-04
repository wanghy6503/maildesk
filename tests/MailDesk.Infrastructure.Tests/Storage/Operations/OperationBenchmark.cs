using System.Diagnostics;
using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Operations;

/// <summary>
/// 粗略的提交量測：一萬封的合成資料上，一次封存 50 個討論串（讀取作用對象的事實、寫入批次與操作、
/// 重算被動到的郵件與討論串、發布變更集）應該在 100 毫秒內。
/// 只在明確要求時執行，結果寫在測試輸出；直接執行測試組件才看得到輸出：
/// <c>MailDesk.Infrastructure.Tests.exe --filter-class "*OperationBenchmark" --explicit only --show-live-output on</c>。
/// </summary>
public sealed class OperationBenchmark
{
    private const int MessageCount = 10_000;
    private const int ThreadsPerBatch = 50;
    private const int BatchSize = 50;

    /// <summary>提交的預算：使用者的操作不應該讓介面等。</summary>
    private static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(100);

    [Fact(Explicit = true)]
    public async Task Archiving_fifty_threads_commits_within_the_budget_on_ten_thousand_messages()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId inbox = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        FolderId archive = await fixture.CollectionAsync(account, "Archive", CollectionRole.Archive);
        await SeedAsync(fixture, account, inbox);

        List<(long Thread, long Message, long Uid)> targets = fixture.Query<(long, long, long)>(
            """
            SELECT m.thread_id, m.id, p.uid FROM message m JOIN placement p ON p.message_id = m.id
            WHERE p.folder_id = @inbox AND m.thread_id IN (SELECT id FROM thread ORDER BY id LIMIT @threads)
            """,
            new { inbox = inbox.Value, threads = ThreadsPerBatch });
        Assert.True(targets.Count >= ThreadsPerBatch, $"the synthetic data has only {targets.Count} copies to archive");

        var stopwatch = Stopwatch.StartNew();
        await fixture.WriteAsync(
            t =>
            {
                long batch = fixture.Operations.CreateBatch(t, "Archive", ThreadsPerBatch, OperationSource.User);
                fixture.Operations.Append(t, batch, new PlannedOperation(
                    account,
                    inbox,
                    new MoveIntent(archive),
                    [.. targets.Select(x => new OperationTarget(new MessageId(x.Message), new ConfirmedCopy(inbox, 1, (uint)x.Uid)))]));
            },
            ChangeOrigin.LocalAction);
        TimeSpan elapsed = stopwatch.Elapsed;

        TestContext.Current.TestOutputHelper?.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"archiving {ThreadsPerBatch} thread(s) ({targets.Count} target copies) over {MessageCount} messages committed in {elapsed.TotalMilliseconds:F1} ms"));
        Assert.True(elapsed < Budget, $"the commit took {elapsed.TotalMilliseconds:F1} ms, over the {Budget.TotalMilliseconds:F0} ms budget");
        fixture.AssertConsistent();
    }

    /// <summary>每三封一串、每封一份在收件匣的副本的合成資料。</summary>
    private static async Task SeedAsync(MailFixture fixture, AccountId account, FolderId inbox)
    {
        for (int start = 0; start < MessageCount; start += BatchSize)
        {
            int first = start;
            await fixture.WriteAsync(t =>
            {
                for (int i = first; i < first + BatchSize; i++)
                {
                    IncomingMessage message = TestMail.Message(
                        $"<m{i}@bench>",
                        subject: $"Subject {i / 3}",
                        from: $"sender{i % 50}@example.com",
                        received: MailFixture.Start.AddMinutes(-i),
                        inReplyTo: i % 3 == 0 ? null : [$"<m{i - 1}@bench>"],
                        references: i % 3 == 0 ? null : [$"<m{i - (i % 3)}@bench>", $"<m{i - 1}@bench>"],
                        parts: [new MessagePart("1", "text/plain", PartRole.Body)]);
                    StoredMessage stored = fixture.Store.WriteMessage(t, account, message);
                    fixture.Store.UpsertPlacement(t, stored.Id, inbox, 1, i + 1, PlacementFlagSet.Seen);
                }
            });
        }
    }
}
