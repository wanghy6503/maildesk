using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Lists;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>
/// 搜尋結果的檢視接上清單：郵件新增或旗標改變時即時更新、索引補上的進度與簡繁通用的版本改變觸發重新查詢、
/// 涵蓋範圍隨重新查詢更新，以及切換查詢時過期的結果不送出。
/// </summary>
public sealed class SearchListLiveTests : IDisposable
{
    private readonly LocalSearchFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task A_new_matching_message_is_added_and_a_message_that_does_not_match_changes_nothing()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        StoredMessage first = await _fixture.DeliverAsync(a, inbox, new SearchMessage("報價 一") { Minute = 1 });
        (ISearchThreadListQuery query, List<ThreadListChange> changes, ListMirror mirror) = await OpenAsync("報價");
        using (query)
        {
            StoredMessage second = await _fixture.DeliverAsync(a, inbox, new SearchMessage("報價 二") { Minute = 2 });
            _fixture.Settle();

            ThreadListChange change = Assert.Single(changes);
            Assert.Equal([second.Thread, first.Thread], change.Order);
            Assert.Equal([second.Thread], change.Added.Select(i => i.Id));
            Assert.Equal(query.Generation, change.Generation);

            await _fixture.DeliverAsync(a, inbox, new SearchMessage("無關") { Minute = 3 });
            _fixture.Settle();

            Assert.Single(changes);
            Assert.Equal([second.Thread, first.Thread], mirror.Ids);
        }
    }

    [Fact]
    public async Task A_flag_change_updates_or_removes_the_result_with_the_reason()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        StoredMessage unread = await _fixture.DeliverAsync(a, inbox, new SearchMessage("報價") { Minute = 1, Flags = PlacementFlagSet.None });
        StoredMessage other = await _fixture.DeliverAsync(a, inbox, new SearchMessage("報價 其他") { Minute = 2, Flags = PlacementFlagSet.None });
        (ISearchThreadListQuery query, List<ThreadListChange> changes, ListMirror mirror) = await OpenAsync("is:unread");
        using (query)
        {
            await _fixture.FlagAsync(unread.Id, inbox, PlacementFlagSet.Seen, ChangeOrigin.LocalAction);
            _fixture.Settle();

            ThreadListChange change = Assert.Single(changes);
            Assert.Equal([new ThreadRemoval(unread.Thread, RemovalReason.LocalAction)], change.Removed);
            Assert.Equal([other.Thread], mirror.Ids);

            await _fixture.FlagAsync(other.Id, inbox, PlacementFlagSet.Flagged);
            _fixture.Settle();

            Assert.Equal(2, changes.Count);
            Assert.True(Assert.Single(changes[1].Updated).IsStarred);
        }
    }

    [Fact]
    public async Task Backfill_progress_notifications_re_run_the_query_and_update_the_coverage()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        StoredMessage message = await _fixture.DeliverAsync(a, inbox, new SearchMessage("蝴蝶蘭") { Body = "內文", Minute = 1 });

        // 移轉之後的狀態：索引與索引狀態都是空的，還找不到這封郵件
        _fixture.Execute("INSERT INTO search_unigram (search_unigram) VALUES ('delete-all')");
        _fixture.Execute("INSERT INTO search_trigram (search_trigram) VALUES ('delete-all')");
        _fixture.Execute("DELETE FROM search_document");
        _fixture.IndexStatus.Report(new SearchIndexProgress(1, 1, IsBackfilling: true));
        (ISearchThreadListQuery query, List<ThreadListChange> changes, ListMirror mirror) = await OpenAsync("蝴蝶蘭");
        using (query)
        {
            var statuses = new List<SearchListStatus>();
            query.StatusChanged += (_, status) => statuses.Add(status);
            Assert.Empty(mirror.Items);
            Assert.Equal(0, query.Status.Coverage!.IndexedBodyCount);

            // 背景補上不發布變更集，只有進度的通知
            int published = _fixture.Storage.Published.Count;
            await _fixture.Index.BackfillAsync(_fixture.Storage, cancellationToken: LocalSearchFixture.Token);
            Assert.Equal(published, _fixture.Storage.Published.Count);
            _fixture.IndexStatus.Report(new SearchIndexProgress(0, 1, IsBackfilling: false));
            _fixture.Settle();

            Assert.Equal([message.Thread], Assert.Single(changes).Added.Select(i => i.Id));
            SearchListStatus status = Assert.Single(statuses);
            Assert.Equal(1, status.Coverage!.IndexedBodyCount);
            Assert.Equal(new SearchIndexProgress(0, 1, false), status.Coverage.IndexProgress);
            Assert.Equal(query.Generation, status.Generation);
        }
    }

    [Fact]
    public async Task Turning_the_normalization_on_re_runs_the_query()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        StoredMessage simplified = await _fixture.DeliverAsync(a, inbox, new SearchMessage("软件") { Minute = 1 });
        await _fixture.WriteVariantsAsync(simplified.Id, subject: "軟體");
        (ISearchThreadListQuery query, List<ThreadListChange> changes, _) = await OpenAsync("軟體");
        using (query)
        {
            _fixture.Normalizer.Switch(enabled: true);
            _fixture.Settle();

            Assert.Equal([simplified.Thread], Assert.Single(changes).Added.Select(i => i.Id));
        }
    }

    [Fact]
    public async Task Loading_more_extends_the_range_and_changes_within_it_are_reported()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        var threads = new List<ThreadId>();
        for (int i = 0; i < 5; i++)
        {
            threads.Add((await _fixture.DeliverAsync(a, inbox, new SearchMessage($"報價 {i}") { Minute = i + 1 })).Thread);
        }

        (ISearchThreadListQuery query, List<ThreadListChange> changes, ListMirror mirror) = await OpenAsync("報價", count: 2);
        using (query)
        {
            Assert.True(mirror.HasMore);
            mirror.Append(await query.LoadMoreAsync(2, LocalSearchFixture.Token));
            Assert.Equal([threads[4], threads[3], threads[2], threads[1]], mirror.Ids);

            // 已載入範圍之外的新討論串不加入；範圍之內的加入
            await _fixture.DeliverAsync(a, inbox, new SearchMessage("報價 舊") { Minute = 0 });
            _fixture.Settle();
            Assert.Empty(changes);

            StoredMessage newest = await _fixture.DeliverAsync(a, inbox, new SearchMessage("報價 新") { Minute = 10 });
            _fixture.Settle();
            Assert.Equal([newest.Thread, threads[4], threads[3], threads[2], threads[1]], mirror.Ids);
            Assert.True(mirror.HasMore);

            // 套用變動後的已載入範圍等於重新開啟的查詢讀出的同樣數量
            using IThreadListQuery fresh = _fixture.Source.Open(LocalSearchFixture.Everywhere("報價"));
            ThreadListPage page = await fresh.LoadMoreAsync(mirror.Items.Count, LocalSearchFixture.Token);
            Assert.Equal(page.Items.Select(Summaries.Describe), mirror.Items.Select(Summaries.Describe));
            Assert.Equal(page.HasMore, mirror.HasMore);
        }
    }

    [Fact]
    public async Task Results_of_a_query_disposed_before_its_read_finished_are_not_delivered()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        await _fixture.DeliverAsync(a, inbox, new SearchMessage("報價") { Minute = 1 });
        var old = (ISearchThreadListQuery)_fixture.Source.Open(LocalSearchFixture.Everywhere("報價"));
        var statuses = new List<SearchListStatus>();
        old.StatusChanged += (_, status) => statuses.Add(status);
        _fixture.Reader.Holding = true;
        Task<ThreadListPage> pending = old.LoadMoreAsync(100, LocalSearchFixture.Token).AsTask();

        // 查詢改變：舊的查詢釋放，新的查詢有較大的世代
        await _fixture.Reader.WaitForHeldAsync();
        old.Dispose();
        _fixture.Reader.Holding = false;
        using var current = (ISearchThreadListQuery)_fixture.Source.Open(LocalSearchFixture.Everywhere("報價 OR 其他"));
        await _fixture.Reader.ReleaseAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Empty(statuses);
        Assert.True(current.Generation > old.Generation);
        Assert.Equal(current.Generation, current.Status.Generation);
        Assert.Single((await current.LoadMoreAsync(100, LocalSearchFixture.Token)).Items);
    }

    [Fact]
    public async Task An_invalid_query_becomes_valid_when_the_folder_it_names_appears()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        (ISearchThreadListQuery query, List<ThreadListChange> changes, _) = await OpenAsync("in:Later");
        using (query)
        {
            Assert.Equal(SearchResultState.Invalid, query.Status.State);

            FolderId later = await _fixture.CollectionAsync(a, "Later");
            StoredMessage message = await _fixture.DeliverAsync(a, later, new SearchMessage("稍後") { Minute = 1 });
            await _fixture.CopyAsync(message.Id, inbox);
            _fixture.Settle();

            Assert.Equal(SearchResultState.Completed, query.Status.State);
            Assert.Equal([message.Thread], Assert.Single(changes).Added.Select(i => i.Id));
        }
    }

    private async Task<(ISearchThreadListQuery Query, List<ThreadListChange> Changes, ListMirror Mirror)> OpenAsync(string text, int count = 50)
    {
        var query = (ISearchThreadListQuery)_fixture.Source.Open(LocalSearchFixture.Everywhere(text));
        var changes = new List<ThreadListChange>();
        var mirror = new ListMirror();
        query.Changed += (_, change) =>
        {
            changes.Add(change);
            mirror.Apply(change);
        };
        mirror.Append(await query.LoadMoreAsync(count, LocalSearchFixture.Token));
        return (query, changes, mirror);
    }
}
