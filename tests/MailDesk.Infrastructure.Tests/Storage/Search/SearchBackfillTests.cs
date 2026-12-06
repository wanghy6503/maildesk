using System.Text;
using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Tests.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>
/// 補上以舊規則索引或沒有索引狀態的郵件：新的先、每批 50 封一個背景交易、進度的數字、取消後從剩下的繼續，
/// 以及與增量維護同時進行時的結果和只做增量維護相同。
/// </summary>
public sealed class SearchBackfillTests
{
    private const int MessageCount = 130;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Messages_without_a_status_or_with_another_version_are_rewritten_newest_first_in_background_batches()
    {
        using var fixture = new SearchFixture();
        await PopulateAsync(fixture);
        List<(string, long, string, long)> tokens = fixture.Tokens();
        IndexState[] states = fixture.IndexStates();
        long[] ids = fixture.MessageIds();
        long[] missing = [.. ids.Where((_, i) => i % 3 == 0)];
        long[] otherVersion = [.. ids.Where((_, i) => i % 3 == 1)];
        await fixture.WriteAsync(t =>
        {
            foreach (long id in missing)
            {
                SearchFixture.Execute(t, "DELETE FROM search_unigram WHERE rowid = @id", new { id });
                SearchFixture.Execute(t, "DELETE FROM search_trigram WHERE rowid = @id", new { id });
                SearchFixture.Execute(t, "DELETE FROM search_document WHERE message_id = @id", new { id });
            }

            // 以另一個版本的規則寫成的索引列：內容與目前的規則不同
            foreach (long id in otherVersion)
            {
                SearchFixture.Execute(t, "DELETE FROM search_unigram WHERE rowid = @id", new { id });
                SearchFixture.Execute(t, "DELETE FROM search_trigram WHERE rowid = @id", new { id });
                SearchFixture.Execute(t, "INSERT INTO search_unigram (rowid, subject, sender, recipients, body, attachments) VALUES (@id, ' 過  期 ', '', '', '', '')", new { id });
                SearchFixture.Execute(t, "INSERT INTO search_trigram (rowid, subject, sender, recipients, body, attachments) VALUES (@id, 'stale', '', '', '', '')", new { id });
                SearchFixture.Execute(t, "UPDATE search_document SET index_version = @version WHERE message_id = @id", new { id, version = SearchIndex.CurrentVersion + 1 });
            }
        });
        long[] stale = [.. missing.Concat(otherVersion).OrderDescending()];
        Assert.Equal(87, stale.Length);
        int published = fixture.Storage.Published.Count;
        var writer = new RecordingWriter(fixture.Storage);
        var reports = new List<(SearchIndexProgress Progress, long[] Current)>();

        int rewritten = await fixture.Index.BackfillAsync(writer, new InlineProgress<SearchIndexProgress>(p => reports.Add((p, CurrentIds(fixture)))), Token);

        Assert.Equal(stale.Length, rewritten);
        Assert.Equal([new(stale.Length - 50, MessageCount, true), new(0, MessageCount, false)], reports.Select(r => r.Progress));

        // 第一批是最新的 50 封，較舊的留到下一批
        long[] firstBatch = [.. stale.Take(SearchIndex.BackfillBatchSize)];
        Assert.Equal([.. ids.Except(stale).Concat(firstBatch).Order()], reports[0].Current);
        Assert.Equal(2, writer.Requests.Count);
        Assert.All(writer.Requests, r => Assert.Equal((WritePriority.Background, ChangeOrigin.Maintenance), r));
        Assert.Equal(published, fixture.Storage.Published.Count);

        Assert.Equal(states, fixture.IndexStates());
        Assert.True(tokens.SequenceEqual(fixture.Tokens()), "The backfilled index holds different tokens than the incremental one.");
        Assert.Empty(fixture.Find("過期"));
        Assert.Empty(fixture.Find("stale"));
    }

    [Fact]
    public async Task Cancelled_backfill_keeps_its_committed_batches_and_the_next_run_rewrites_only_the_rest()
    {
        using var fixture = new SearchFixture();
        await PopulateAsync(fixture);
        List<(string, long, string, long)> tokens = fixture.Tokens();
        IndexState[] states = fixture.IndexStates();
        long[] ids = fixture.MessageIds();
        await fixture.ForgetIndexAsync();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var reports = new List<SearchIndexProgress>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Index.BackfillAsync(
            fixture.Storage,
            new InlineProgress<SearchIndexProgress>(p =>
            {
                reports.Add(p);
                cancellation.Cancel();
            }),
            cancellation.Token));

        long[] newest = [.. ids.TakeLast(SearchIndex.BackfillBatchSize)];
        Assert.Equal([new SearchIndexProgress(MessageCount - 50, MessageCount, true)], reports);
        Assert.Equal(newest, fixture.IndexStates().Select(s => s.Message));
        Assert.Equal(newest, fixture.Rowids("search_unigram"));
        Assert.Equal(newest, fixture.Rowids("search_trigram"));

        reports.Clear();
        var writer = new RecordingWriter(fixture.Storage);
        int rest = await fixture.Index.BackfillAsync(writer, new InlineProgress<SearchIndexProgress>(reports.Add), Token);

        Assert.Equal(MessageCount - 50, rest);
        Assert.Equal([new(MessageCount - 100, MessageCount, true), new(0, MessageCount, false)], reports);
        Assert.Equal(2, writer.Requests.Count);
        Assert.Equal(states, fixture.IndexStates());
        Assert.True(tokens.SequenceEqual(fixture.Tokens()), "The resumed backfill holds different tokens than the incremental index.");
    }

    [Fact]
    public async Task Backfill_cancelled_before_it_starts_changes_nothing()
    {
        using var fixture = new SearchFixture();
        await PopulateAsync(fixture);
        await fixture.ForgetIndexAsync();
        var reports = new List<SearchIndexProgress>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Index.BackfillAsync(fixture.Storage, new InlineProgress<SearchIndexProgress>(reports.Add), new CancellationToken(canceled: true)));

        Assert.Empty(reports);
        Assert.Empty(fixture.IndexStates());
    }

    [Fact]
    public async Task An_up_to_date_index_is_checked_in_one_request_and_reported_once()
    {
        using var fixture = new SearchFixture();
        await PopulateAsync(fixture);
        List<(string, long, string, long)> tokens = fixture.Tokens();
        var writer = new RecordingWriter(fixture.Storage);
        var reports = new List<SearchIndexProgress>();

        int rewritten = await fixture.Index.BackfillAsync(writer, new InlineProgress<SearchIndexProgress>(reports.Add), Token);

        Assert.Equal(0, rewritten);
        Assert.Equal([new SearchIndexProgress(0, MessageCount, false)], reports);
        Assert.Single(writer.Requests);
        Assert.True(tokens.SequenceEqual(fixture.Tokens()));
    }

    [Fact]
    public async Task An_empty_database_reports_zero_and_finishes()
    {
        using var fixture = new SearchFixture();
        var reports = new List<SearchIndexProgress>();

        int rewritten = await fixture.Index.BackfillAsync(fixture.Storage, new InlineProgress<SearchIndexProgress>(reports.Add), Token);

        Assert.Equal(0, rewritten);
        Assert.Equal([new SearchIndexProgress(0, 0, false)], reports);
    }

    [Fact]
    public async Task A_batch_that_ends_exactly_at_the_batch_size_is_followed_by_an_empty_check()
    {
        using var fixture = new SearchFixture();
        await PopulateAsync(fixture, count: 100);
        await fixture.ForgetIndexAsync();
        var writer = new RecordingWriter(fixture.Storage);
        var reports = new List<SearchIndexProgress>();

        int rewritten = await fixture.Index.BackfillAsync(writer, new InlineProgress<SearchIndexProgress>(reports.Add), Token);

        Assert.Equal(100, rewritten);
        Assert.Equal([new(50, 100, true), new(0, 100, true), new(0, 100, false)], reports);
        Assert.Equal(3, writer.Requests.Count);
        Assert.Equal(fixture.MessageIds(), fixture.IndexStates().Select(s => s.Message));
    }

    [Fact]
    public async Task Incremental_writes_during_the_backfill_give_the_same_index_as_incremental_maintenance_alone()
    {
        using var backfilled = new SearchFixture();
        using var incremental = new SearchFixture();
        (AccountId account, FolderId inbox) = await PopulateAsync(backfilled);
        await PopulateAsync(incremental);
        long[] ids = backfilled.MessageIds();

        // 宣告了內文但尚未下載的郵件中，最新的一封在第一批就已補上，最舊的一封在最後一批才補上；最舊的郵件會被清除
        long[] notDownloaded = [.. backfilled.Connection.Query<long>(
            "SELECT message_id FROM message_part WHERE role = 'body' AND content_hash IS NULL ORDER BY message_id")];
        var done = new MessageId(notDownloaded[^1]);
        var pending = new MessageId(notDownloaded[0]);
        Assert.True(done.Value >= ids[^SearchIndex.BackfillBatchSize] && pending.Value < ids[^(2 * SearchIndex.BackfillBatchSize)] && pending.Value != ids[0]);
        (StoredContent First, StoredContent Last) backfilledContent = await WriteBodiesAsync(backfilled);
        (StoredContent First, StoredContent Last) incrementalContent = await WriteBodiesAsync(incremental);
        await backfilled.ForgetIndexAsync();
        var writes = new List<Task>();

        await backfilled.Index.BackfillAsync(
            backfilled.Storage,
            new InlineProgress<SearchIndexProgress>(p =>
            {
                // 測試用的儲存在呼叫端的執行緒上立即執行，所以這些寫入在第一批與第二批之間完成
                if (writes.Count == 0)
                {
                    writes.AddRange(Writes(backfilled, account, inbox, done, pending, backfilledContent));
                }
            }),
            Token);
        await Task.WhenAll(writes);
        await Task.WhenAll(Writes(incremental, account, inbox, done, pending, incrementalContent));

        Assert.True(writes.Count > 0);
        Assert.Equal(incremental.IndexStates(), backfilled.IndexStates());
        Assert.True(incremental.Tokens().SequenceEqual(backfilled.Tokens()), "Backfilling during incremental writes holds different tokens than incremental maintenance alone.");
        Assert.Equal([done.Value], backfilled.Find("麒麟"));
        Assert.Equal([pending.Value], backfilled.Find("琥珀"));
        Assert.Single(backfilled.Find("補上期間的新信 新附件"));
        Assert.DoesNotContain(ids[0], backfilled.MessageIds());

        static async Task<(StoredContent, StoredContent)> WriteBodiesAsync(SearchFixture fixture) =>
            (await fixture.Content.WriteAsync(Encoding.UTF8.GetBytes("已補上的郵件下載了麒麟"), Token),
             await fixture.Content.WriteAsync(Encoding.UTF8.GetBytes("尚未補上的郵件下載了琥珀"), Token));

        // 一封比所有郵件都新的新信、一封已補上與一封尚未補上的郵件下載內文，以及最舊的郵件被清除
        static List<Task> Writes(SearchFixture fixture, AccountId account, FolderId inbox, MessageId done, MessageId pending, (StoredContent First, StoredContent Last) content)
        {
            MessagePart[] parts = [new("2", "application/msword", PartRole.Attachment) { FileName = "新附件.docx" }];
            var tasks = new List<Task>
            {
                fixture.DeliverAsync(account, inbox, TestMail.Message("<new@x>", subject: "補上期間的新信", received: MailFixture.Start.AddYears(1), parts: parts), uid: 100_000),
                fixture.WriteAsync(t => fixture.Store.WritePartContent(t, done, "1", content.First.Hash.Value, content.First.Length)),
                fixture.WriteAsync(t => fixture.Store.WritePartContent(t, pending, "1", content.Last.Hash.Value, content.Last.Length)),
                fixture.WriteAsync(t => fixture.Store.RemovePlacement(t, inbox, 1, MessageCount)),
            };
            fixture.Time.Advance(TimeSpan.FromHours(25));
            tasks.Add(fixture.WriteAsync(t => fixture.Store.PurgeOrphans(t, account, fixture.Time.Now - TimeSpan.FromHours(24), limit: 10)));
            return tasks;
        }
    }

    /// <summary>
    /// 以固定的內容寫入郵件，第 i 封的收信時間早於第 i - 1 封（第 0 封最新）：每封都有一個內文部分與一個附件，
    /// 三分之二的內文已下載。每 50 封一個交易，內容檔案在交易之前寫好。
    /// </summary>
    private static async Task<(AccountId Account, FolderId Inbox)> PopulateAsync(SearchFixture fixture, int count = MessageCount)
    {
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        for (int start = 0; start < count; start += 50)
        {
            var batch = new List<(IncomingMessage Message, StoredContent? Body)>();
            for (int i = start; i < Math.Min(start + 50, count); i++)
            {
                MessagePart[] parts =
                [
                    new("1", "text/plain", PartRole.Body) { Charset = "utf-8" },
                    new("2", "application/pdf", PartRole.Attachment) { FileName = $"附件{i}.pdf" },
                ];
                IncomingMessage message = TestMail.Message($"<m{i}@x>", subject: $"主旨{i} 會議 report-{i}", from: $"user{i % 7}@example.org", received: MailFixture.Start.AddMinutes(-i), parts: parts);
                StoredContent? body = i % 3 == 2 ? null : await fixture.Content.WriteAsync(Encoding.UTF8.GetBytes($"第{i}封的內文 invoice {i * 7919}"), Token);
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

    /// <summary>索引狀態是目前版本的郵件，由小到大。</summary>
    private static long[] CurrentIds(SearchFixture fixture) =>
        [.. fixture.IndexStates().Where(s => s.Version == SearchIndex.CurrentVersion).Select(s => s.Message)];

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
