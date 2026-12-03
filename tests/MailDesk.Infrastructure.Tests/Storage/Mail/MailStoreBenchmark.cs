using System.Diagnostics;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Mail;

/// <summary>
/// 粗略的寫入量測：以每個交易 50 封寫入一萬封郵件（每封一到兩份副本、平均每串三封），含提交前的重算。
/// 只在明確要求時執行，結果寫在測試輸出；直接執行測試組件才看得到輸出：
/// <c>MailDesk.Infrastructure.Tests.exe --filter-class "*MailStoreBenchmark" --explicit only --show-live-output on</c>。
/// </summary>
public sealed class MailStoreBenchmark
{
    private const int MessageCount = 10_000;
    private const int BatchSize = 50;

    [Fact(Explicit = true)]
    public async Task Writes_ten_thousand_messages_in_batches_of_fifty_in_memory()
    {
        using var fixture = new MailFixture();
        TimeSpan elapsed = await MeasureAsync(fixture.Store, work => fixture.WriteAsync(work));

        Report("memory", elapsed);
        fixture.AssertConsistent();
    }

    [Fact(Explicit = true)]
    public async Task Writes_ten_thousand_messages_in_batches_of_fifty_to_a_wal_file()
    {
        var store = new MailStore(new ManualTime(MailFixture.Start));
        using var database = new FileMailDatabase(store);

        TimeSpan elapsed = await MeasureAsync(store, work =>
        {
            database.Execute(work);
            return Task.CompletedTask;
        });

        Report("WAL file", elapsed);
        Assert.Empty(MailOracle.Verify(database.Connection));
    }

    private static async Task<TimeSpan> MeasureAsync(MailStore store, Func<Action<IWriteTransaction>, Task> write)
    {
        AccountId account = default;
        FolderId inbox = default;
        FolderId archive = default;
        await write(t =>
        {
            account = store.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
            inbox = store.UpsertCollection(t, account, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
            archive = store.UpsertCollection(t, account, CollectionKind.Folder, "Archive", "/", CollectionRole.Archive);
        });

        var random = new Random(1);
        var stopwatch = Stopwatch.StartNew();
        for (int start = 0; start < MessageCount; start += BatchSize)
        {
            int first = start;
            await write(t =>
            {
                for (int i = first; i < first + BatchSize; i++)
                {
                    // 每三封一串：第一封之後的郵件回覆前一封
                    IncomingMessage message = TestMail.Message(
                        $"<m{i}@bench>",
                        subject: $"Subject {i / 3}",
                        from: $"sender{i % 50}@example.com",
                        received: MailFixture.Start.AddMinutes(-i),
                        inReplyTo: i % 3 == 0 ? null : [$"<m{i - 1}@bench>"],
                        references: i % 3 == 0 ? null : [$"<m{i - (i % 3)}@bench>", $"<m{i - 1}@bench>"],
                        parts: [new MessagePart("1", "text/plain", PartRole.Body), new MessagePart("2", "text/html", PartRole.Body)]);
                    StoredMessage stored = store.WriteMessage(t, account, message);
                    store.UpsertPlacement(t, stored.Id, inbox, 1, i + 1, random.Next(2) == 0 ? PlacementFlagSet.Seen : PlacementFlagSet.None);
                    if (random.Next(2) == 0)
                    {
                        store.UpsertPlacement(t, stored.Id, archive, 1, i + 1, PlacementFlagSet.Seen);
                    }
                }
            });
        }

        return stopwatch.Elapsed;
    }

    private static void Report(string target, TimeSpan elapsed) =>
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{target}: {MessageCount} messages in {MessageCount / BatchSize} transactions: {elapsed.TotalSeconds:F2} s "
            + $"({MessageCount / elapsed.TotalSeconds:F0} messages/s, {elapsed.TotalMilliseconds / (MessageCount / BatchSize):F1} ms per transaction)");
}
