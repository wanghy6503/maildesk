using System.Globalization;
using System.Text;
using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>背景重建：與增量維護的結果一致、索引狀態與變體、分批、進度、取消，以及重建期間的寫入。</summary>
public sealed class SearchRebuildTests
{
    private const int Seed = 20261203;

    /// <summary>超過兩個重建批次，最後一批不滿。</summary>
    private const int MessageCount = 450;

    private static readonly string[] Queries =
    [
        "會", "翡", "會議", "發票", "鳳梨酥", "教育訓練", "會議記錄",
        "PO", "Q3", "invoice", "voic", "report", "OVERDUE",
        "example.org", "user7@example", "user12",
        "2026", "123", "45",
        "會議 invoice", "報價 2026", "翡翠 example.net",
    ];

    private static readonly string[] CjkWords = ["會議", "報價單", "發票", "鳳梨酥", "蝴蝶蘭", "翡翠", "會", "記錄", "教育訓練", "請參考附件", "第三季"];

    private static readonly string[] Domains = ["com", "org", "net"];

    private static readonly string[] LatinWords = ["invoice", "report", "Quarterly", "PO-2026", "OVERDUE", "Q3", "ｉｎｖｏｉｃｅ", "café"];

    [Fact]
    public async Task Rebuilt_index_answers_every_query_exactly_like_the_incremental_index()
    {
        using var fixture = new SearchFixture();
        await PopulateAsync(fixture);
        Dictionary<string, long[]> incremental = Answers(fixture);
        List<(string, long, string, long)> incrementalTokens = Tokens(fixture);
        Assert.True(incremental.Values.Count(r => r.Length > 0) >= Queries.Length - 2, $"Seed {Seed}: the data set should match almost every query.");

        await fixture.Index.RebuildAsync(fixture.Storage, cancellationToken: TestContext.Current.CancellationToken);

        AssertSameAnswers(incremental, Answers(fixture), "rebuilt");
        Assert.True(incrementalTokens.SequenceEqual(Tokens(fixture)), $"Seed {Seed}: the rebuilt index holds different tokens than the incremental one.");
        Assert.Equal(fixture.MessageIds(), fixture.Rowids("search_unigram"));
        Assert.Equal(fixture.MessageIds(), fixture.Rowids("search_trigram"));
    }

    [Fact]
    public async Task Rebuild_writes_batches_of_two_hundred_in_background_maintenance_requests_and_reports_progress()
    {
        using var fixture = new SearchFixture();
        await PopulateAsync(fixture);
        int published = fixture.Storage.Published.Count;
        var writer = new RecordingWriter(fixture.Storage);
        var progress = new List<SearchRebuildProgress>();

        await fixture.Index.RebuildAsync(writer, new SynchronousProgress(progress.Add), TestContext.Current.CancellationToken);

        Assert.Equal([new(0, MessageCount), new(200, MessageCount), new(400, MessageCount), new(MessageCount, MessageCount)], progress);
        Assert.Equal(4, writer.Requests.Count);
        Assert.All(writer.Requests, r => Assert.Equal((WritePriority.Background, ChangeOrigin.Maintenance), r));
        Assert.Equal(published, fixture.Storage.Published.Count);
    }

    [Fact]
    public async Task Cancelled_rebuild_leaves_a_partial_index_and_the_next_rebuild_starts_over()
    {
        using var fixture = new SearchFixture();
        await PopulateAsync(fixture);
        Dictionary<string, long[]> incremental = Answers(fixture);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var progress = new SynchronousProgress(p =>
        {
            if (p.Processed == 200)
            {
                cancellation.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Index.RebuildAsync(fixture.Storage, progress, cancellation.Token));

        // 由新到舊重寫，所以部分的索引恰好是最新的 200 封
        long[] newest = [.. fixture.MessageIds().TakeLast(200)];
        Assert.Equal(newest, fixture.Rowids("search_unigram"));
        Assert.Equal(newest, fixture.Rowids("search_trigram"));

        await fixture.Index.RebuildAsync(fixture.Storage, cancellationToken: TestContext.Current.CancellationToken);

        AssertSameAnswers(incremental, Answers(fixture), "rebuilt after cancellation");
    }

    [Fact]
    public async Task Rebuild_cancelled_before_it_starts_changes_nothing()
    {
        using var fixture = new SearchFixture();
        await PopulateAsync(fixture);
        Dictionary<string, long[]> incremental = Answers(fixture);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Index.RebuildAsync(fixture.Storage, cancellationToken: new CancellationToken(canceled: true)));

        AssertSameAnswers(incremental, Answers(fixture), "after a cancelled request");
    }

    [Fact]
    public async Task Writes_between_rebuild_batches_are_kept()
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await PopulateAsync(fixture);
        long[] ids = fixture.MessageIds();

        // 宣告了內文但尚未下載的郵件中，最新的一封在第一批就已重寫，最舊的一封在最後一批才重寫
        long[] notDownloaded = [.. fixture.Connection.Query<long>(
            "SELECT message_id FROM message_part WHERE role = 'body' AND content_hash IS NULL ORDER BY message_id")];
        long rebuilt = notDownloaded[^1];
        long pending = notDownloaded[0];
        Assert.True(rebuilt >= ids[^200] && pending < ids[^400], $"Seed {Seed}: the data set has no undownloaded message in the first and the last batch.");
        StoredContent first = await fixture.Content.WriteAsync(Encoding.UTF8.GetBytes("已重寫的郵件下載了麒麟"), TestContext.Current.CancellationToken);
        StoredContent last = await fixture.Content.WriteAsync(Encoding.UTF8.GetBytes("尚未重寫的郵件下載了琥珀"), TestContext.Current.CancellationToken);
        var writes = new List<Task>();
        var progress = new SynchronousProgress(p =>
        {
            if (p.Processed != 200)
            {
                return;
            }

            // 測試用的儲存在呼叫端的執行緒上立即執行，所以這些寫入在兩個批次之間完成：
            // 一封比游標新的新郵件、一封已重寫的與一封尚未重寫的郵件下載內文
            writes.Add(fixture.DeliverAsync(account, inbox, TestMail.Message("<new@x>", subject: "重建期間的新信", received: MailFixture.Start.AddYears(1)), uid: 100_000));
            writes.Add(fixture.WriteAsync(t => fixture.Store.WritePartContent(t, new MessageId(rebuilt), "1", first.Hash.Value, first.Length)));
            writes.Add(fixture.WriteAsync(t => fixture.Store.WritePartContent(t, new MessageId(pending), "1", last.Hash.Value, last.Length)));
        });

        await fixture.Index.RebuildAsync(fixture.Storage, progress, TestContext.Current.CancellationToken);
        await Task.WhenAll(writes);

        Assert.Equal(3, writes.Count);
        Assert.Single(fixture.Find("重建期間的新信"));
        Assert.Equal([rebuilt], fixture.Find("麒麟"));
        Assert.Equal([pending], fixture.Find("琥珀"));
        Dictionary<string, long[]> afterInterleavedWrites = Answers(fixture);

        await fixture.Index.RebuildAsync(fixture.Storage, cancellationToken: TestContext.Current.CancellationToken);

        AssertSameAnswers(afterInterleavedWrites, Answers(fixture), "rebuilt again");
    }

    [Fact]
    public async Task Rebuild_keeps_only_header_fields_for_messages_whose_body_was_evicted()
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        StoredMessage stored = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", subject: "季度會議", parts: SearchMail.PlainBody), uid: 1);
        await fixture.DownloadAsync(stored.Id, "1", "蝴蝶蘭");
        await fixture.WriteAsync(t => fixture.Store.EvictContent(t, MailFixture.Start.AddDays(1), MailFixture.Start.AddDays(1), limit: 10));
        Assert.Equal([stored.Id.Value], fixture.Find("蝴蝶蘭"));

        await fixture.Index.RebuildAsync(fixture.Storage, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Empty(fixture.Find("蝴蝶蘭"));
        Assert.Equal([stored.Id.Value], fixture.Find("季度會議"));
        Assert.Equal([IndexState.Current(stored.Id.Value, bodyIndexed: false)], fixture.IndexStates());
    }

    [Fact]
    public async Task Rebuild_rewrites_the_index_status_of_every_message_and_clears_the_variants()
    {
        using var fixture = new SearchFixture();
        await PopulateAsync(fixture);
        IndexState[] incremental = fixture.IndexStates();
        Assert.Contains(incremental, s => s.BodyIndexed == 1);
        Assert.Contains(incremental, s => s.BodyIndexed == 0);
        await fixture.WriteAsync(t =>
        {
            SearchFixture.Execute(
                t,
                "UPDATE search_document SET index_version = @version, variants_version = 'engine-1' WHERE message_id IN (SELECT message_id FROM search_document ORDER BY message_id LIMIT 100)",
                new { version = SearchIndex.CurrentVersion + 1 });
            SearchFixture.Execute(t, "DELETE FROM search_document WHERE message_id IN (SELECT message_id FROM search_document ORDER BY message_id DESC LIMIT 100)");
            SearchFixture.Execute(t, "INSERT INTO search_variant_unigram (rowid, subject, body, attachments) SELECT id, ' 軟  體 ', '', '' FROM message LIMIT 10");
            SearchFixture.Execute(t, "INSERT INTO search_variant_trigram (rowid, subject, body, attachments) SELECT id, 'variant', '', '' FROM message LIMIT 10");
        });

        await fixture.Index.RebuildAsync(fixture.Storage, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(incremental, fixture.IndexStates());
        Assert.Empty(fixture.Rowids("search_variant_unigram"));
        Assert.Empty(fixture.Rowids("search_variant_trigram"));
    }

    [Fact]
    public async Task A_cancelled_rebuild_leaves_the_rest_to_the_backfill()
    {
        using var fixture = new SearchFixture();
        await PopulateAsync(fixture);
        Dictionary<string, long[]> incremental = Answers(fixture);
        IndexState[] states = fixture.IndexStates();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var progress = new SynchronousProgress(p =>
        {
            if (p.Processed == 200)
            {
                cancellation.Cancel();
            }
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Index.RebuildAsync(fixture.Storage, progress, cancellation.Token));
        Assert.Equal(fixture.MessageIds().TakeLast(200), fixture.IndexStates().Select(s => s.Message));

        int rewritten = await fixture.Index.BackfillAsync(fixture.Storage, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(MessageCount - 200, rewritten);
        Assert.Equal(states, fixture.IndexStates());
        AssertSameAnswers(incremental, Answers(fixture), "rebuilt and backfilled");
    }

    [Fact]
    public async Task Index_is_maintained_and_rebuilt_through_the_real_writer_and_read_through_the_reader()
    {
        using StorageScratch scratch = new StorageScratch().WithDatabase(StorageSchema.Migrations);
        var store = new MailStore(TimeProvider.System);
        var content = new ContentStore(Path.Combine(scratch.Root, "content"), NullLogger<ContentStore>.Instance);
        var index = new SearchIndex(content);
        using StorageWriter writer = scratch.Writer(participants: [store, index]);
        using StorageReader reader = scratch.Reader();
        CancellationToken token = TestContext.Current.CancellationToken;
        StoredContent body = await content.WriteAsync(Encoding.UTF8.GetBytes("<p>附件是第三季 invoice</p>"), token);
        MessageId[] written = await writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, t =>
        {
            AccountId account = store.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
            FolderId inbox = store.UpsertCollection(t, account, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
            var ids = new MessageId[3];
            for (int i = 0; i < ids.Length; i++)
            {
                ids[i] = store.WriteMessage(t, account, TestMail.Message($"<m{i}@x>", subject: $"報價 {i}", received: MailFixture.Start.AddMinutes(i), parts: SearchMail.HtmlBody)).Id;
                store.UpsertPlacement(t, ids[i], inbox, 1, i + 1, PlacementFlagSet.None);
            }

            store.WritePartContent(t, ids[1], "1", body.Hash.Value, body.Length);
            return ids;
        }, token);

        Task<IReadOnlyList<MessageId>> Find(string text) => reader.ReadAsync((c, t) => SearchQuery.FindMessages(c, t, text, 10), token);
        Assert.Equal([written[2], written[1], written[0]], await Find("報價"));
        Assert.Equal([written[1]], await Find("第三季 invoice"));

        await index.RebuildAsync(writer, cancellationToken: token);

        Assert.Equal([written[2], written[1], written[0]], await Find("報價"));
        Assert.Equal([written[1]], await Find("第三季 invoice"));
    }

    [Fact]
    public async Task Rebuild_of_an_empty_database_reports_zero_and_finishes()
    {
        using var fixture = new SearchFixture();
        var progress = new List<SearchRebuildProgress>();

        await fixture.Index.RebuildAsync(fixture.Storage, new SynchronousProgress(progress.Add), TestContext.Current.CancellationToken);

        Assert.Equal([new SearchRebuildProgress(0, 0)], progress);
    }

    /// <summary>
    /// 以固定種子產生 <see cref="MessageCount"/> 封郵件：中英混排的主旨、寄件者與一到三位收件者，約六成有內文
    /// （其中一部分是 HTML、一部分只宣告了內文而尚未下載）。每 50 封一個交易，內容檔案在交易之前寫好。
    /// </summary>
    private static async Task<(AccountId Account, FolderId Inbox)> PopulateAsync(SearchFixture fixture)
    {
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        var random = new Random(Seed);
        for (int start = 0; start < MessageCount; start += 50)
        {
            var batch = new List<(IncomingMessage Message, StoredContent? Body)>();
            for (int i = start; i < Math.Min(start + 50, MessageCount); i++)
            {
                int kind = random.Next(10);
                bool html = kind < 2;
                MessagePart[] parts = kind < 8 ? (html ? SearchMail.HtmlBody : SearchMail.PlainBody) : [];
                IncomingMessage message = TestMail.Message(
                    $"<m{i}@x>",
                    subject: Words(random, 2, 4),
                    from: Address(random),
                    to: [.. Enumerable.Range(0, random.Next(1, 4)).Select(_ => Address(random))],
                    received: MailFixture.Start.AddMinutes(-i * 7),
                    parts: parts);
                StoredContent? body = null;
                if (kind < 6)
                {
                    string text = Words(random, 10, 30);
                    text = html ? $"<html><body><p>{text.Replace(" ", "</p><p>", StringComparison.Ordinal)}</p><script>var hidden = 1;</script></body></html>" : text;
                    body = await fixture.Content.WriteAsync(Encoding.UTF8.GetBytes(text), TestContext.Current.CancellationToken);
                }

                batch.Add((message, body));
            }

            int first = start;
            await fixture.WriteAsync(t =>
            {
                for (int i = 0; i < batch.Count; i++)
                {
                    StoredMessage stored = fixture.Store.WriteMessage(t, account, batch[i].Message);
                    fixture.Store.UpsertPlacement(t, stored.Id, inbox, 1, first + i + 1, PlacementFlagSet.None);
                    if (batch[i].Body is StoredContent body)
                    {
                        fixture.Store.WritePartContent(t, stored.Id, "1", body.Hash.Value, body.Length);
                    }
                }
            });
        }

        return (account, inbox);
    }

    private static string Words(Random random, int min, int max)
    {
        var builder = new StringBuilder();
        int count = random.Next(min, max + 1);
        for (int i = 0; i < count; i++)
        {
            string word = random.Next(4) switch
            {
                0 or 1 => CjkWords[random.Next(CjkWords.Length)],
                2 => LatinWords[random.Next(LatinWords.Length)],
                _ => random.Next(100_000, 1_000_000).ToString(CultureInfo.InvariantCulture),
            };

            // 一半直接相連，一半以空白分隔，涵蓋中英相連的文字
            if (builder.Length > 0 && random.Next(2) == 0)
            {
                builder.Append(' ');
            }

            builder.Append(word);
        }

        return builder.ToString();
    }

    private static string Address(Random random) => $"user{random.Next(30)}@example.{Domains[random.Next(Domains.Length)]}";

    private static Dictionary<string, long[]> Answers(SearchFixture fixture) => Queries.ToDictionary(q => q, q => fixture.Find(q));

    /// <summary>以 fts5vocab 列出兩個索引中每個詞元的每次出現（詞元、郵件、欄位、位置），可以逐一比對索引內容。</summary>
    private static List<(string, long, string, long)> Tokens(SearchFixture fixture)
    {
        fixture.Connection.Execute(
            """
            CREATE VIRTUAL TABLE IF NOT EXISTS temp.unigram_tokens USING fts5vocab(main, search_unigram, instance);
            CREATE VIRTUAL TABLE IF NOT EXISTS temp.trigram_tokens USING fts5vocab(main, search_trigram, instance);
            """);
        return
        [
            .. fixture.Connection.Query<(string, long, string, long)>(
                """
                SELECT 'u:' || term, doc, col, "offset" FROM temp.unigram_tokens
                UNION ALL
                SELECT 't:' || term, doc, col, "offset" FROM temp.trigram_tokens
                ORDER BY 1, 2, 3, 4
                """),
        ];
    }

    private static void AssertSameAnswers(Dictionary<string, long[]> expected, Dictionary<string, long[]> actual, string label)
    {
        foreach (string query in Queries)
        {
            Assert.True(
                expected[query].SequenceEqual(actual[query]),
                $"Seed {Seed}, query '{query}': incremental [{string.Join(',', expected[query])}], {label} [{string.Join(',', actual[query])}].");
        }
    }

    /// <summary>在呼叫端的執行緒上立即回報，不經由同步內容排程。</summary>
    private sealed class SynchronousProgress(Action<SearchRebuildProgress> report) : IProgress<SearchRebuildProgress>
    {
        public void Report(SearchRebuildProgress value) => report(value);
    }

    /// <summary>記下每個請求的優先級與來源後交給內層的寫入者。</summary>
    private sealed class RecordingWriter(IStorageWriter inner) : IStorageWriter
    {
        public List<(WritePriority, ChangeOrigin)> Requests { get; } = [];

        public Task<T> ExecuteAsync<T>(WritePriority priority, ChangeOrigin origin, Func<IWriteTransaction, T> work, CancellationToken cancellationToken = default)
        {
            Requests.Add((priority, origin));
            return inner.ExecuteAsync(priority, origin, work, cancellationToken);
        }
    }
}
