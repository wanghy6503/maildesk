using System.Text.RegularExpressions;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Core.Sync;
using MailDesk.Integration.Tests.Downloads;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.Integration.Tests.Mime;
using MailDesk.Integration.Tests.Sync;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using static MailDesk.Integration.Tests.RemoteSearch.RemoteSearchIntegration;

namespace MailDesk.Integration.Tests.RemoteSearch;

/// <summary>
/// 遠端搜尋在真實的 IMAP 伺服器上，經由同步執行者的命令連線與下載連線：本機只有標頭的郵件下載內文後成為本機結果、
/// 回補範圍外的命中以完整摘要寫入而之後的回補不重複、中文值以 UTF-8 搜尋、每次 200 封與再找下一段、取消之後沒有後續的抓取、
/// OR 與否定之下的不支援條件不讓遠端漏找。每個測試都確認所有連線只送出讀取類的命令。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed partial class RemoteSearchDovecotTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Mail_with_only_headers_locally_gets_its_body_downloaded_and_becomes_a_local_result()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        await harness.Account.SeedAsync(
            "INBOX",
            [
                new TestMessageBuilder(1).WithSubject("Weekly notes").WithTextBody("The blue heron landed by the pond.").Build(),
                new TestMessageBuilder(2).WithSubject("Other news").WithTextBody("Nothing to see here.").Build(),
            ],
            _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        MessageId heron = await DownloadIntegration.MessageAsync(harness, "seed-1@example.com");
        Assert.Equal(0, await DownloadIntegration.DownloadStateAsync(harness, heron));

        // 本機只有標頭：內文中的詞找不到
        Assert.Empty(await LocalResultsAsync(harness, "heron"));

        (ISearchThreadListQuery query, ThreadListPage first) = await OpenAsync(SourceWithRemote(harness), Everywhere("heron"));
        using (query)
        {
            Assert.Empty(first.Items);
            SearchListStatus status = await WaitAsync(query, s => s.Remote is [{ State: RemoteSearchState.Completed }], "the remote search");

            Assert.Equal(new RemoteSearchStatus(harness.AccountId, RemoteSearchState.Completed, 1, false, RemoteSearchReason.None), status.Remote[0]);
        }

        Assert.Equal(1, await DownloadIntegration.DownloadStateAsync(harness, heron));
        Assert.Equal([1L], await harness.QueryAsync<long>("SELECT body_indexed FROM search_document WHERE message_id = @Id", new { Id = heron.Value }));
        Assert.Equal([await ThreadOfAsync(harness, "seed-1@example.com")], await LocalResultsAsync(harness, "heron"));
        Assert.Contains(harness.Commands(), command => command.StartsWith("UID SEARCH", StringComparison.Ordinal) && command.EndsWith("TEXT heron", StringComparison.Ordinal));
        harness.AssertOnlyReadCommands();
    }

    [Fact]
    public async Task Hits_outside_the_backfilled_range_are_fetched_and_written_and_the_later_backfill_does_not_duplicate_them()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, withRewriter: true);
        await harness.Account.SeedAsync(
            "INBOX",
            [.. Enumerable.Range(1, 10).Select(seed => new TestMessageBuilder(seed).WithSubject(seed is 2 or 4 ? $"kingfisher sighting {seed}" : $"note {seed}").Build())],
            _cancellationToken);

        // 收件匣的回補一直失敗：檢查點已經建立，但已同步的範圍是空的，本機沒有任何郵件
        harness.Rewriter!.Rewrite(line => BackfillOfTen().Replace(line, "$1(BOGUS)"));
        harness.StartActor();
        AccountSyncStatus synced = await harness.WaitForSyncedAsync();
        FolderId inbox = await harness.FolderAsync("INBOX");
        Assert.Equal([inbox], synced.FailingFolders);
        Assert.Equal([(11L, 11L)], await Checkpoint(harness, inbox));
        Assert.Empty(await harness.QueryAsync<long>("SELECT id FROM message"));

        (ISearchThreadListQuery query, _) = await OpenAsync(SourceWithRemote(harness), Everywhere("kingfisher"));
        using (query)
        {
            SearchListStatus status = await WaitAsync(query, s => s.Remote is [{ State: RemoteSearchState.Completed }], "the remote search");
            Assert.Equal(2, status.Remote[0].Fetched);
        }

        // 命中的 UID 以完整摘要寫入（不在已同步的範圍中），內文也下載了；檢查點沒有改變
        Assert.Contains(harness.Commands(), command => command.StartsWith("UID FETCH 2,4 (", StringComparison.Ordinal));
        long seed2 = (await harness.MessageIdOfAsync("seed-2@example.com"))!.Value;
        long seed4 = (await harness.MessageIdOfAsync("seed-4@example.com"))!.Value;
        Assert.Equal([2L, 4L], await harness.QueryAsync<long>("SELECT uid FROM placement WHERE folder_id = @Folder ORDER BY uid", new { Folder = inbox.Value }));
        Assert.Equal([(11L, 11L)], await Checkpoint(harness, inbox));
        Assert.Equal(2, (await LocalResultsAsync(harness, "kingfisher")).Count);
        Assert.Equal([1L, 1L], await harness.QueryAsync<long>("SELECT download_state FROM message ORDER BY id"));

        // 回補恢復：看到同一個 UID 時以識別鍵找回同一封郵件，沒有重複，資料庫與伺服器一致
        harness.Rewriter.Rewrite(null);
        await harness.SyncNowAsync();
        Assert.Equal(10, (await harness.QueryAsync<long>("SELECT count(*) FROM message")).Single());
        Assert.Equal(seed2, await harness.MessageIdOfAsync("seed-2@example.com"));
        Assert.Equal(seed4, await harness.MessageIdOfAsync("seed-4@example.com"));
        Assert.Equal([(11L, 1L)], await Checkpoint(harness, inbox));
        await harness.AssertConsistentAsync();
        harness.AssertOnlyReadCommands();
    }

    [Fact]
    public async Task A_chinese_value_is_searched_with_the_utf8_charset()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        await harness.Account.SeedAsync(
            "INBOX",
            [
                new TestMessageBuilder(1).WithSubject("季度會議").WithTextBody("附件是第三季的報價單，請查收。").Build(),
                new TestMessageBuilder(2).WithSubject("午餐").WithTextBody("明天中午一起吃飯嗎？").Build(),
            ],
            _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        Assert.Empty(await LocalResultsAsync(harness, "請查收"));

        (ISearchThreadListQuery query, _) = await OpenAsync(SourceWithRemote(harness), Everywhere("請查收"));
        using (query)
        {
            SearchListStatus status = await WaitAsync(query, s => s.Remote is [{ State: RemoteSearchState.Completed }], "the remote search");
            Assert.Equal(1, status.Remote[0].Fetched);
        }

        Assert.Contains(harness.Commands(), command => command.StartsWith("UID SEARCH", StringComparison.Ordinal) && command.Contains("CHARSET UTF-8 TEXT", StringComparison.Ordinal));
        Assert.Equal([await ThreadOfAsync(harness, "seed-1@example.com")], await LocalResultsAsync(harness, "請查收"));
        harness.AssertOnlyReadCommands();
    }

    [Fact]
    public async Task At_most_200_messages_are_brought_in_and_searching_for_more_brings_in_the_next_ones()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        await harness.Account.SeedAsync(
            "INBOX",
            [.. Enumerable.Range(1, 230).Select(seed => new TestMessageBuilder(seed).WithSubject($"field log {seed}").WithTextBody($"An osprey was seen at site {seed}.").Build())],
            _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        (ISearchThreadListQuery query, _) = await OpenAsync(SourceWithRemote(harness), Everywhere("osprey"));
        using (query)
        {
            SearchListStatus first = await WaitAsync(query, s => s.Remote is [{ State: RemoteSearchState.Completed }], "the first 200");
            Assert.Equal(new RemoteSearchStatus(harness.AccountId, RemoteSearchState.Completed, 200, true, RemoteSearchReason.None), first.Remote[0]);

            // 依 UID 由大到小：最新的 200 封有內文，最舊的 30 封還沒有
            List<long> headersOnly = await HeadersOnlyUidsAsync(harness);
            Assert.Equal([.. Enumerable.Range(1, 30).Select(uid => (long)uid)], headersOnly);
            int searches = harness.Commands().Count(IsOspreySearch);

            query.SearchServerForMore(harness.AccountId);
            SearchListStatus more = await WaitAsync(query, s => s.Remote is [{ State: RemoteSearchState.Completed, Fetched: 230 }], "the next ones");
            Assert.False(more.Remote[0].HasMore);

            // 再找下一段沿用第一次的命中，不再搜尋
            Assert.Equal(searches, harness.Commands().Count(IsOspreySearch));
        }

        Assert.Empty(await HeadersOnlyUidsAsync(harness));
        harness.AssertOnlyReadCommands();
    }

    [Fact]
    public async Task Nothing_more_is_fetched_after_the_search_is_left()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, withRewriter: true);
        await harness.Account.SeedAsync(
            "INBOX",
            [.. Enumerable.Range(1, 10).Select(seed => new TestMessageBuilder(seed).WithSubject(seed is 3 or 5 or 7 ? $"egret {seed}" : $"note {seed}").Build())],
            _cancellationToken);
        harness.Rewriter!.Rewrite(line => BackfillOfTen().Replace(line, "$1(BOGUS)"));
        harness.StartActor();
        await harness.WaitForSyncedAsync();

        // 搜尋命令已經送出、回應還在路上時離開搜尋
        ProxyRule delayed = harness.Proxy.AddRule(new ProxyRule(command => command.StartsWith("UID SEARCH", StringComparison.Ordinal) && command.EndsWith("egret", StringComparison.Ordinal), ProxyAction.DelayReply(TimeSpan.FromSeconds(1))));
        (ISearchThreadListQuery query, _) = await OpenAsync(SourceWithRemote(harness), Everywhere("egret"));
        await delayed.Fired.WaitAsync(RemoteSearchIntegration.Timeout, _cancellationToken);
        var after = new List<SearchListStatus>();
        query.StatusChanged += (_, status) => after.Add(status);
        query.Dispose();

        // 執行者處理完排入的工作之後才會開始立即同步的一輪，兩輪之後任何後續的工作都已經送出
        await harness.SyncNowAsync();
        await harness.SyncNowAsync();

        Assert.DoesNotContain(harness.Commands(), command => command.StartsWith("UID FETCH 3,5,7", StringComparison.Ordinal));
        Assert.DoesNotContain(harness.Commands(), command => command.Contains("BODY.PEEK[1]", StringComparison.Ordinal));
        Assert.Empty(await harness.QueryAsync<long>("SELECT id FROM message"));
        Assert.Empty(after);
        harness.AssertOnlyReadCommands();
    }

    [Fact]
    public async Task Unsupported_conditions_under_or_and_negation_do_not_make_the_remote_search_miss_mail()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        await harness.Account.SeedAsync(
            "INBOX",
            [
                new TestMessageBuilder(1).WithSubject("Quarter").WithTextBody("A kingfisher dived twice.").WithAttachment("q3.pdf", 2048).Build(),
                new TestMessageBuilder(2).WithSubject("Walk").WithTextBody("A heron stood still.").Build(),
                new TestMessageBuilder(3).WithSubject("Photos").WithTextBody("Another heron, photos attached.").WithAttachment("heron.jpg", 2048).Build(),
                new TestMessageBuilder(4).WithSubject("Unrelated").WithTextBody("Nothing about birds.").WithAttachment("q3.pdf", 2048).Build(),
            ],
            _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        const string Query = "(filename:q3.pdf kingfisher) OR (heron -has:attachment)";
        Assert.Empty(await LocalResultsAsync(harness, Query));

        (ISearchThreadListQuery query, _) = await OpenAsync(SourceWithRemote(harness), Everywhere(Query));
        using (query)
        {
            await WaitAsync(query, s => s.Remote is [{ State: RemoteSearchState.Completed }], "the remote search");
        }

        // 附件的條件在遠端以「全部」取代：遠端以兩個文字條件的 OR 帶回三封，本機再判斷一次，結果是第一與第二封
        Assert.Contains(harness.Commands(), command => command.StartsWith("UID SEARCH", StringComparison.Ordinal) && command.EndsWith("OR TEXT kingfisher TEXT heron", StringComparison.Ordinal));
        Assert.Equal(
            new HashSet<ThreadId> { await ThreadOfAsync(harness, "seed-1@example.com"), await ThreadOfAsync(harness, "seed-2@example.com") },
            (await LocalResultsAsync(harness, Query)).ToHashSet());
        Assert.Equal(0, await DownloadIntegration.DownloadStateAsync(harness, await DownloadIntegration.MessageAsync(harness, "seed-4@example.com")));
        harness.AssertOnlyReadCommands();
    }

    private static bool IsOspreySearch(string command) =>
        command.StartsWith("UID SEARCH", StringComparison.Ordinal) && command.EndsWith("TEXT osprey", StringComparison.Ordinal);

    private static Task<List<(long Next, long Min)>> Checkpoint(SyncHarness harness, FolderId folder) =>
        harness.QueryAsync<(long, long)>("SELECT uid_next, synced_min_uid FROM folder_sync WHERE folder_id = @Folder", new { Folder = folder.Value });

    private static Task<List<long>> HeadersOnlyUidsAsync(SyncHarness harness) =>
        harness.QueryAsync<long>("SELECT p.uid FROM placement p JOIN message m ON m.id = p.message_id WHERE m.download_state = 0 ORDER BY p.uid");

    /// <summary>收件匣第一段回補（10 封郵件的 UID 1 到 10）的完整摘要抓取；改寫成伺服器拒絕的命令。</summary>
    [GeneratedRegex(@"^(\S+ UID FETCH 1:10 )\(.*$")]
    private static partial Regex BackfillOfTen();
}
