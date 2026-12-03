using System.Diagnostics;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Lists;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Lists;

/// <summary>
/// 粗略的清單讀取量測：兩個帳號各五千封（每三封一串、約一半已讀、一半另有封存的副本），以真正的寫入者每個交易 50 封寫入
/// WAL 檔案資料庫，再經由真正的讀取端量測每頁 50 個討論串的第一頁、後續頁與重新查詢已載入範圍的時間（含讀取端排入執行緒集區的成本）。
/// 只在明確要求時執行，結果寫在測試輸出：
/// <c>MailDesk.Infrastructure.Tests.exe --filter-class "*ThreadListBenchmark" --explicit only --show-live-output on</c>。
/// </summary>
public sealed class ThreadListBenchmark
{
    private const int MessagesPerAccount = 5_000;
    private const int BatchSize = 50;
    private const int PageSize = 50;
    private const int FirstPageSamples = 300;
    private const int Warmup = 20;

    [Fact(Explicit = true)]
    public async Task Measures_first_and_following_pages_over_ten_thousand_messages()
    {
        using StorageScratch scratch = new StorageScratch().WithDatabase(StorageSchema.Migrations);
        var time = new ManualTimeProvider(MailFixture.Start);
        var store = new MailStore(time);
        using StorageWriter writer = scratch.Writer(time, participants: store);
        using StorageReader reader = scratch.Reader();
        var source = new ThreadListSource(reader, writer, time, NullLogger<ThreadListSource>.Instance);

        Stopwatch writing = Stopwatch.StartNew();
        AccountId first = await WriteAccountAsync(writer, store, "a@example.com", seed: 1);
        await WriteAccountAsync(writer, store, "b@example.com", seed: 2);
        writing.Stop();
        Report($"wrote {2 * MessagesPerAccount} messages in {writing.Elapsed.TotalSeconds:F1} s");

        FolderId firstInbox = await reader.ReadAsync(
            (connection, transaction) =>
            {
                using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "SELECT id FROM folder WHERE account_id = @account AND role = 'inbox'";
                command.Parameters.AddWithValue("@account", first.Value);
                return new FolderId((long)command.ExecuteScalar()!);
            },
            TestContext.Current.CancellationToken);

        (string Name, MailboxView View)[] views =
        [
            ("one folder", new MailboxView(MailboxViewKind.Folder, first, firstInbox)),
            ("unified inbox, 2 accounts", new MailboxView(MailboxViewKind.UnifiedInbox)),
            ("unified inbox, unread", new MailboxView(MailboxViewKind.UnifiedInbox) { Filter = ThreadFilter.Unread }),
            ("all mail, 2 accounts", new MailboxView(MailboxViewKind.AllMail)),
        ];
        foreach ((string name, MailboxView view) in views)
        {
            await MeasureViewAsync(source, writer, store, time, name, view, first, firstInbox);
        }
    }

    private static async Task MeasureViewAsync(
        ThreadListSource source,
        StorageWriter writer,
        MailStore store,
        ManualTimeProvider time,
        string name,
        MailboxView view,
        AccountId account,
        FolderId inbox)
    {
        var firstPages = new List<double>();
        for (int i = 0; i < Warmup + FirstPageSamples; i++)
        {
            using IThreadListQuery query = source.Open(view);
            long started = Stopwatch.GetTimestamp();
            await query.LoadMoreAsync(PageSize, TestContext.Current.CancellationToken);
            if (i >= Warmup)
            {
                firstPages.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
        }

        // 從頭載入到結尾，每一頁都量
        var followingPages = new List<double>();
        int loaded = 0;
        using (IThreadListQuery query = source.Open(view))
        {
            ThreadListPage page = await query.LoadMoreAsync(PageSize, TestContext.Current.CancellationToken);
            loaded += page.Items.Count;
            while (page.HasMore)
            {
                long started = Stopwatch.GetTimestamp();
                page = await query.LoadMoreAsync(PageSize, TestContext.Current.CancellationToken);
                followingPages.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                loaded += page.Items.Count;
            }
        }

        // 已載入十頁時，一封新信觸發的重新查詢：從計時器到期到變動送達
        var requeries = new List<double>();
        using (IThreadListQuery query = source.Open(view))
        {
            var changed = new SemaphoreSlim(0);
            query.Changed += (_, _) => changed.Release();
            for (int i = 0; i < 10; i++)
            {
                await query.LoadMoreAsync(PageSize, TestContext.Current.CancellationToken);
            }

            for (int i = 0; i < 30; i++)
            {
                await writer.ExecuteAsync(
                    WritePriority.Sync,
                    ChangeOrigin.Sync,
                    t =>
                    {
                        StoredMessage stored = store.WriteMessage(t, account, TestMail.Message($"<new{i}-{name}@bench>", received: MailFixture.Start.AddMinutes(1 + i)));
                        store.UpsertPlacement(t, stored.Id, inbox, 1, 1_000_000 + (i * 10) + name.Length, PlacementFlagSet.None);
                    },
                    TestContext.Current.CancellationToken);
                long started = Stopwatch.GetTimestamp();
                time.Advance(TimeSpan.FromMilliseconds(200));
                await changed.WaitAsync(StorageScratch.Timeout, TestContext.Current.CancellationToken);
                requeries.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
        }

        Report($"{name}: {loaded} threads; first page {Describe(firstPages)}; following pages ({followingPages.Count}) {Describe(followingPages)}; "
            + $"requery of ~{10 * PageSize} loaded {Describe(requeries)}");
    }

    private static async Task<AccountId> WriteAccountAsync(StorageWriter writer, MailStore store, string address, int seed)
    {
        (AccountId account, FolderId inbox, FolderId archive) = await writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            t =>
            {
                AccountId id = store.AddAccount(t, new NewAccount(address, "Me", AccountProvider.Imap));
                return (id,
                    store.UpsertCollection(t, id, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox),
                    store.UpsertCollection(t, id, CollectionKind.Folder, "Archive", "/", CollectionRole.Archive));
            },
            TestContext.Current.CancellationToken);

        var random = new Random(seed);
        for (int start = 0; start < MessagesPerAccount; start += BatchSize)
        {
            int batch = start;
            await writer.ExecuteAsync(
                WritePriority.Sync,
                ChangeOrigin.Sync,
                t =>
                {
                    for (int i = batch; i < batch + BatchSize; i++)
                    {
                        // 每三封一串：第一封之後的郵件回覆前一封；兩個帳號的時間交錯
                        IncomingMessage message = TestMail.Message(
                            $"<{address}-{i}@bench>",
                            subject: $"Subject {i / 3}",
                            from: $"sender{i % 50}@example.com",
                            received: MailFixture.Start.AddMinutes(-(2 * i) - seed),
                            inReplyTo: i % 3 == 0 ? null : [$"<{address}-{i - 1}@bench>"]);
                        StoredMessage stored = store.WriteMessage(t, account, message);
                        store.UpsertPlacement(t, stored.Id, inbox, 1, i + 1, random.Next(2) == 0 ? PlacementFlagSet.Seen : PlacementFlagSet.None);
                        if (random.Next(2) == 0)
                        {
                            store.UpsertPlacement(t, stored.Id, archive, 1, i + 1, PlacementFlagSet.Seen);
                        }
                    }
                },
                TestContext.Current.CancellationToken);
        }

        return account;
    }

    private static string Describe(List<double> samples)
    {
        double[] sorted = [.. samples.Order()];
        double Percentile(double p) => sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(p * sorted.Length) - 1)];
        return $"p50 {Percentile(0.50):F2} ms, p95 {Percentile(0.95):F2} ms, max {sorted[^1]:F2} ms";
    }

    private static void Report(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);
}
