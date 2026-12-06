using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>
/// 涵蓋範圍：範圍內參與搜尋的郵件數與內文已索引的郵件數（以範圍與結構化條件計算，不含全文條件）、
/// 回補尚未完成的帳號，以及索引補上的進度（含補上中）。
/// </summary>
public sealed class SearchCoverageTests : IDisposable
{
    private readonly LocalSearchFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Counts_use_the_scope_and_structured_conditions_but_not_text()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        FolderId archive = await _fixture.CollectionAsync(a, "Archive", CollectionRole.Archive);
        FolderId trash = await _fixture.CollectionAsync(a, "Trash", CollectionRole.Trash);
        await _fixture.DeliverAsync(a, inbox, new SearchMessage("一") { Body = "內文", Minute = 1 });
        await _fixture.DeliverAsync(a, inbox, new SearchMessage("二") { Body = "內文", Minute = 2, Flags = PlacementFlagSet.None });
        await _fixture.DeliverAsync(a, inbox, new SearchMessage("三（只有標頭）") { Minute = 3, Flags = PlacementFlagSet.None });
        await _fixture.DeliverAsync(a, archive, new SearchMessage("不在範圍") { Body = "內文", Minute = 4 });
        await _fixture.DeliverAsync(a, trash, new SearchMessage("只在垃圾桶") { Body = "內文", Minute = 5 });
        var inboxView = new MailboxView(MailboxViewKind.Folder, a, inbox);

        Assert.Equal((3, 2), Counts(await _fixture.SearchAsync(inboxView with { SearchText = "沒有這個詞" })));
        Assert.Equal((2, 1), Counts(await _fixture.SearchAsync(inboxView with { SearchText = "is:unread" })));
        Assert.Equal((2, 1), Counts(await _fixture.SearchAsync(inboxView with { SearchText = "報價 is:unread" })));
        Assert.Equal((3, 2), Counts(await _fixture.SearchAsync(inboxView with { SearchText = "報價 OR is:unread" })));
        Assert.Equal((3, 2), Counts(await _fixture.SearchAsync(inboxView with { SearchText = "-(報價 is:unread)" })));
        Assert.Equal((1, 1), Counts(await _fixture.SearchAsync(inboxView with { SearchText = "-is:unread" })));
        Assert.Equal((0, 0), Counts(await _fixture.SearchAsync(inboxView with { SearchText = "account:nobody@example.net" })));
        Assert.Equal((4, 3), Counts(await _fixture.SearchAsync(LocalSearchFixture.Everywhere("報價"))));
        Assert.Equal((4, 3), Counts(await _fixture.SearchAsync(inboxView with { SearchText = "報價", SearchIncludesTrashAndSpam = true })));
    }

    [Fact]
    public async Task Accounts_whose_backfill_is_not_complete_or_not_started_are_listed()
    {
        (AccountId complete, FolderId completeInbox) = await _fixture.AccountAsync("done@example.com", "Done");
        (AccountId partial, FolderId partialInbox) = await _fixture.AccountAsync("partial@example.com", "Partial");
        (AccountId fresh, _) = await _fixture.AccountAsync("fresh@example.com", "Fresh");
        _fixture.Execute("INSERT INTO folder_sync (folder_id, uid_validity, uid_next, synced_min_uid) VALUES (@folder, 1, 100, 1)", new { folder = completeInbox.Value });
        _fixture.Execute("INSERT INTO folder_sync (folder_id, uid_validity, uid_next, synced_min_uid) VALUES (@folder, 1, 100, 40)", new { folder = partialInbox.Value });

        SearchCoverage all = (await _fixture.SearchAsync(new MailboxView(MailboxViewKind.UnifiedInbox) { SearchText = "x" })).Status.Coverage!;
        SearchCoverage one = (await _fixture.SearchAsync(new MailboxView(MailboxViewKind.Folder, complete, completeInbox) { SearchText = "x" })).Status.Coverage!;

        Assert.Equal(new[] { partial, fresh }, all.AccountsWithIncompleteBackfill);
        Assert.Empty(one.AccountsWithIncompleteBackfill);
    }

    [Fact]
    public async Task During_the_index_backfill_the_coverage_shows_the_progress_and_unindexed_bodies()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        StoredMessage first = await _fixture.DeliverAsync(a, inbox, new SearchMessage("一") { Body = "內文", Minute = 1 });
        await _fixture.DeliverAsync(a, inbox, new SearchMessage("二") { Body = "內文", Minute = 2 });

        // 移轉之後：第一封還沒有以目前的規則索引
        _fixture.Execute("DELETE FROM search_document WHERE message_id = @id", new { id = first.Id.Value });
        _fixture.IndexStatus.Report(new SearchIndexProgress(Pending: 1, Total: 2, IsBackfilling: true));

        SearchCoverage coverage = (await _fixture.SearchAsync("內文")).Status.Coverage!;

        Assert.Equal(2, coverage.MessageCount);
        Assert.Equal(1, coverage.IndexedBodyCount);
        Assert.Equal(new SearchIndexProgress(1, 2, true), coverage.IndexProgress);
    }

    private static (int Messages, int Indexed) Counts(SearchOutcome outcome) =>
        (outcome.Status.Coverage!.MessageCount, outcome.Status.Coverage.IndexedBodyCount);
}
