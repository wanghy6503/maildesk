using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Storage.Mail;
using SQLitePCL;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>
/// 範圍與虛擬檢視、垃圾桶與垃圾郵件的排除與擴大、只有存在的郵件參與、排序與鍵集分頁、結果列的時間與摘要、
/// 時間預算，以及簡繁通用的三種比對。
/// </summary>
public sealed class LocalSearchScopeTests : IDisposable
{
    private readonly LocalSearchFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task The_scope_is_threads_with_a_membership_in_its_collections_and_in_and_account_intersect_it()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync("a@example.com", "A");
        FolderId archive = await _fixture.CollectionAsync(a, "Archive", CollectionRole.Archive);
        (AccountId b, FolderId inboxB) = await _fixture.AccountAsync("b@example.com", "B");

        // 收件匣中的討論串：符合的回覆只在封存中，討論串仍在收件匣的範圍內
        StoredMessage root = await _fixture.DeliverAsync(a, inbox, new SearchMessage("開始") { MessageId = "<root@example.com>", Minute = 1 });
        await _fixture.DeliverAsync(a, archive, new SearchMessage("回覆 報價") { MessageId = "<reply@example.com>", InReplyTo = "<root@example.com>", Minute = 2 });
        StoredMessage archived = await _fixture.DeliverAsync(a, archive, new SearchMessage("報價 封存") { Minute = 3, Flags = PlacementFlagSet.Seen | PlacementFlagSet.Flagged });
        StoredMessage otherAccount = await _fixture.DeliverAsync(b, inboxB, new SearchMessage("報價 B") { Minute = 4, Flags = PlacementFlagSet.None });

        var inboxView = new MailboxView(MailboxViewKind.Folder, a, inbox);
        Assert.Equal([root.Thread.Value], await _fixture.ThreadsAsync("報價", inboxView));
        Assert.Equal([archived.Thread.Value, root.Thread.Value], await _fixture.ThreadsAsync("報價", new MailboxView(MailboxViewKind.Folder, a, archive)));
        Assert.Equal([otherAccount.Thread.Value, root.Thread.Value], await _fixture.ThreadsAsync("報價", new MailboxView(MailboxViewKind.UnifiedInbox)));
        Assert.Equal([archived.Thread.Value], await _fixture.ThreadsAsync("報價", new MailboxView(MailboxViewKind.Starred)));
        Assert.Equal([archived.Thread.Value, root.Thread.Value], await _fixture.ThreadsAsync("報價", new MailboxView(MailboxViewKind.AllMail, a)));

        // in: 與 account: 與範圍取交集：收件匣的討論串中，在封存有符合的郵件
        Assert.Equal([root.Thread.Value], await _fixture.ThreadsAsync("報價 in:archive", inboxView));
        Assert.Empty(await _fixture.ThreadsAsync("報價 in:inbox", inboxView));
        Assert.Empty(await _fixture.ThreadsAsync("報價 account:b@example.com", inboxView));
        Assert.Equal([otherAccount.Thread.Value], await _fixture.ThreadsAsync("報價 account:b@example.com", new MailboxView(MailboxViewKind.UnifiedInbox)));

        // 清單的篩選沿用為範圍的條件
        Assert.Equal([otherAccount.Thread.Value], await _fixture.ThreadsAsync("報價", new MailboxView(MailboxViewKind.UnifiedInbox) { Filter = ThreadFilter.Unread }));
        Assert.Equal([archived.Thread.Value], await _fixture.ThreadsAsync("報價", new MailboxView(MailboxViewKind.AllMail) { Filter = ThreadFilter.Starred }));
    }

    [Fact]
    public async Task Messages_only_in_trash_or_spam_are_excluded_unless_the_scope_the_query_or_the_option_points_to_them()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        FolderId trash = await _fixture.CollectionAsync(a, "Trash", CollectionRole.Trash);
        FolderId junk = await _fixture.CollectionAsync(a, "Junk", CollectionRole.Junk);
        StoredMessage inInbox = await _fixture.DeliverAsync(a, inbox, new SearchMessage("報價 收件") { Minute = 1 });
        StoredMessage onlyTrash = await _fixture.DeliverAsync(a, trash, new SearchMessage("報價 刪除") { Minute = 2 });
        StoredMessage onlySpam = await _fixture.DeliverAsync(a, junk, new SearchMessage("報價 垃圾") { Minute = 3 });
        StoredMessage both = await _fixture.DeliverAsync(a, inbox, new SearchMessage("報價 兩處") { Minute = 4 });
        await _fixture.CopyAsync(both.Id, trash);

        // 討論串在收件匣，但符合的那封只在垃圾桶
        StoredMessage root = await _fixture.DeliverAsync(a, inbox, new SearchMessage("開始") { MessageId = "<root@example.com>", Minute = 5 });
        await _fixture.DeliverAsync(a, trash, new SearchMessage("刪掉的報價") { InReplyTo = "<root@example.com>", Minute = 6 });

        var inboxView = new MailboxView(MailboxViewKind.Folder, a, inbox);
        Assert.Equal([both.Thread.Value, inInbox.Thread.Value], await _fixture.ThreadsAsync("報價", inboxView));
        Assert.Equal([both.Thread.Value, inInbox.Thread.Value], await _fixture.ThreadsAsync("報價"));

        // 範圍是垃圾桶，或查詢不在否定之下指向它們
        Assert.Equal([root.Thread.Value, both.Thread.Value, onlyTrash.Thread.Value], await _fixture.ThreadsAsync("報價", new MailboxView(MailboxViewKind.Folder, a, trash)));
        Assert.Equal([root.Thread.Value, both.Thread.Value], await _fixture.ThreadsAsync("報價 in:trash", inboxView));
        Assert.Equal([both.Thread.Value, inInbox.Thread.Value], await _fixture.ThreadsAsync("報價 -in:spam", inboxView));

        // 也搜尋垃圾桶與垃圾郵件：範圍加上它們，排除取消
        Assert.Equal(
            [root.Thread.Value, both.Thread.Value, onlySpam.Thread.Value, onlyTrash.Thread.Value, inInbox.Thread.Value],
            await _fixture.ThreadsAsync("報價", inboxView with { SearchIncludesTrashAndSpam = true }));
    }

    [Fact]
    public async Task Orphans_deleted_ids_and_superseded_draft_copies_do_not_take_part()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        FolderId drafts = await _fixture.CollectionAsync(a, "Drafts", CollectionRole.Drafts);
        StoredMessage kept = await _fixture.DeliverAsync(a, inbox, new SearchMessage("麒麟 保留") { Minute = 1 });
        StoredMessage orphan = await _fixture.DeliverAsync(a, inbox, new SearchMessage("麒麟 孤兒") { Minute = 2 });
        await _fixture.RemoveAsync(orphan.Id, inbox);

        // 索引中有一列，但郵件已經不存在
        _fixture.Execute("INSERT INTO search_unigram (rowid, subject, sender, recipients, body, attachments) VALUES (999999, ' 麒  麟 ', '', '', '', '')");

        // 本機草稿與它在伺服器上的副本：伺服器副本被取代，只有本機草稿郵件參與
        await _fixture.DraftAsync(a, "麒麟 草稿", "<shared@example.com>");
        StoredMessage serverCopy = await _fixture.DeliverAsync(a, drafts, new SearchMessage("麒麟 伺服器副本") { MessageId = "<shared@example.com>", Minute = 3, Flags = PlacementFlagSet.Seen | PlacementFlagSet.Draft });
        long draftThread = _fixture.Storage.Connection.QuerySingle<long>("SELECT thread_id FROM message WHERE subject = '麒麟 草稿'");

        Assert.Equal(1L, _fixture.Storage.Connection.QuerySingle<long>("SELECT is_superseded FROM message WHERE id = @id", new { id = serverCopy.Id.Value }));
        Assert.Equal([kept.Thread.Value, draftThread], await _fixture.ThreadsAsync("麒麟"));
        Assert.Empty(await _fixture.ThreadsAsync("孤兒"));
        Assert.Empty(await _fixture.ThreadsAsync("伺服器副本"));
    }

    [Fact]
    public async Task Results_are_ordered_by_the_newest_matching_message_and_paged_by_key()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        var expected = new List<long>();
        for (int i = 0; i < 250; i++)
        {
            // 每三個討論串同一分鐘：相同時討論串識別碼大的在前
            StoredMessage stored = await _fixture.DeliverAsync(a, inbox, new SearchMessage($"翡翠 {i}") { Minute = i / 3 });
            expected.Add(stored.Thread.Value);
        }

        long[] order = [.. expected.Select((thread, i) => (thread, minute: i / 3)).OrderByDescending(x => x.minute).ThenByDescending(x => x.thread).Select(x => x.thread)];

        using var query = (ISearchThreadListQuery)_fixture.Source.Open(LocalSearchFixture.Everywhere("翡翠"));
        ThreadListPage first = await query.LoadMoreAsync(100, LocalSearchFixture.Token);
        ThreadListPage second = await query.LoadMoreAsync(100, LocalSearchFixture.Token);
        ThreadListPage third = await query.LoadMoreAsync(100, LocalSearchFixture.Token);

        Assert.Equal((100, true), (first.Items.Count, first.HasMore));
        Assert.Equal((100, true), (second.Items.Count, second.HasMore));
        Assert.Equal((50, false), (third.Items.Count, third.HasMore));
        Assert.Equal(order, first.Items.Concat(second.Items).Concat(third.Items).Select(i => i.Id.Value).ToArray());
        Assert.All([first, second, third], page => Assert.Equal(query.Generation, page.Generation));
    }

    [Fact]
    public async Task A_result_row_shows_the_time_and_snippet_of_the_newest_matching_message()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        StoredMessage matching = await _fixture.DeliverAsync(a, inbox, new SearchMessage("專案") { MessageId = "<old@example.com>", Body = "琥珀色的報告初稿", Minute = 1 });
        await _fixture.DeliverAsync(a, inbox, new SearchMessage("Re: 專案") { InReplyTo = "<old@example.com>", Body = "收到，謝謝", Minute = 30, Flags = PlacementFlagSet.None });
        StoredMessage between = await _fixture.DeliverAsync(a, inbox, new SearchMessage("琥珀 其他") { Body = "另一封", Minute = 10 });

        SearchOutcome outcome = await _fixture.SearchAsync("琥珀");

        // 舊的符合郵件決定位置與時間：比較新但不符合的回覆不算
        Assert.Equal([between.Thread.Value, matching.Thread.Value], outcome.Ids);
        ThreadSummary row = outcome.Items[1];
        Assert.Equal(LocalSearchFixture.Start.AddMinutes(1), row.LastActivity);
        Assert.Equal("琥珀色的報告初稿", row.Snippet);
        Assert.Equal(2, row.MessageCount);
        Assert.True(row.IsUnread);
        Assert.Equal("專案", row.Subject);
    }

    [Fact]
    public async Task An_invalid_query_is_not_run_and_reports_the_term_and_the_reason()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        await _fixture.DeliverAsync(a, inbox, new SearchMessage("報價") { Minute = 1 });

        SearchOutcome outcome = await _fixture.SearchAsync("報價 after:2026-02-30 in:nowhere");

        Assert.Empty(outcome.Items);
        Assert.Equal(SearchResultState.Invalid, outcome.Status.State);
        Assert.Null(outcome.Status.Coverage);
        Assert.Equal([SearchErrorReason.InvalidDate, SearchErrorReason.UnknownLocation], outcome.Status.Parse!.Errors.Select(e => e.Reason));
    }

    [Fact]
    public async Task Corrections_are_reported_with_the_results()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        long thread = (await _fixture.DeliverAsync(a, inbox, new SearchMessage("報價 foo:bar") { Minute = 1 })).Thread.Value;

        SearchOutcome outcome = await _fixture.SearchAsync("(報價 foo:bar");

        Assert.Equal([thread], outcome.Ids);
        Assert.Equal(SearchResultState.Completed, outcome.Status.State);
        Assert.Equal(
            [SearchCorrectionKind.UnclosedParenthesis, SearchCorrectionKind.UnknownField],
            outcome.Status.Parse!.Corrections.Select(c => c.Kind));
    }

    [Fact]
    public async Task A_first_page_over_the_time_budget_is_incomplete_and_can_run_again_without_a_budget()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        long thread = (await _fixture.DeliverAsync(a, inbox, new SearchMessage("報價") { Minute = 1 })).Thread.Value;
        _fixture.CreateSource(budget: TimeSpan.Zero);
        using var query = (ISearchThreadListQuery)_fixture.Source.Open(LocalSearchFixture.Everywhere("報價"));
        var states = new List<SearchResultState>();
        query.StatusChanged += (_, status) => states.Add(status.State);

        ThreadListPage incomplete = await query.LoadMoreAsync(100, LocalSearchFixture.Token);

        Assert.Empty(incomplete.Items);
        Assert.False(incomplete.HasMore);
        Assert.Equal(SearchResultState.Incomplete, query.Status.State);
        Assert.Null(query.Status.Coverage);

        // 沒有完成的第一頁不算已經載入：重新執行從清單的開頭開始
        query.DisableTimeBudget();
        ThreadListPage page = await query.LoadMoreAsync(100, LocalSearchFixture.Token);

        Assert.Equal([thread], page.Items.Select(i => i.Id.Value));
        Assert.Equal(SearchResultState.Completed, query.Status.State);
        Assert.NotNull(query.Status.Coverage);
        Assert.Equal([SearchResultState.Incomplete, SearchResultState.Searching, SearchResultState.Completed], states);
    }

    [Fact]
    public async Task The_time_budget_interrupts_a_running_statement()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        await _fixture.DeliverAsync(a, inbox, new SearchMessage("報價") { Minute = 1 });
        using var query = (ISearchThreadListQuery)_fixture.Source.Open(LocalSearchFixture.Everywhere("報價"));

        // 讀取交易中的第一個敘述執行到一半時讓時間超過預算：預算的計時器在執行中的敘述裡到期，中斷它
        bool expired = false;
        sqlite3 handle = _fixture.Storage.Connection.Handle!;
        raw.sqlite3_progress_handler(handle, 1, _ =>
        {
            if (!expired && _fixture.Marking.InQuery)
            {
                expired = true;
                _fixture.Clock.Advance(TimeSpan.FromSeconds(3));
            }

            return 0;
        }, null);
        ThreadListPage page;
        try
        {
            page = await query.LoadMoreAsync(100, LocalSearchFixture.Token);
        }
        finally
        {
            raw.sqlite3_progress_handler(handle, 0, null, null);
        }

        Assert.True(expired);
        Assert.Empty(page.Items);
        Assert.Equal(SearchResultState.Incomplete, query.Status.State);

        // 連線之後照常可以使用
        query.DisableTimeBudget();
        Assert.Single((await query.LoadMoreAsync(100, LocalSearchFixture.Token)).Items);
    }

    [Fact]
    public async Task Cancelling_a_load_interrupts_the_query()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        await _fixture.DeliverAsync(a, inbox, new SearchMessage("報價") { Minute = 1 });
        using var query = (ISearchThreadListQuery)_fixture.Source.Open(LocalSearchFixture.Everywhere("報價"));
        using var cancellation = new CancellationTokenSource();
        sqlite3 handle = _fixture.Storage.Connection.Handle!;
        raw.sqlite3_progress_handler(handle, 1, _ =>
        {
            if (_fixture.Marking.InQuery)
            {
                cancellation.Cancel();
            }

            return 0;
        }, null);
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await query.LoadMoreAsync(100, cancellation.Token));
        }
        finally
        {
            raw.sqlite3_progress_handler(handle, 0, null, null);
        }

        Assert.Single((await query.LoadMoreAsync(100, LocalSearchFixture.Token)).Items);
    }

    [Fact]
    public async Task Text_matches_the_original_in_the_main_index_the_normalized_value_in_the_main_index_and_the_variants()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        StoredMessage simplified = await _fixture.DeliverAsync(a, inbox, new SearchMessage("软件更新通知") { Minute = 1 });
        StoredMessage traditional = await _fixture.DeliverAsync(a, inbox, new SearchMessage("軟體更新通知") { Minute = 2 });
        StoredMessage bodyOnly = await _fixture.DeliverAsync(a, inbox, new SearchMessage("其他") { Body = "新的软件版本", Minute = 3 });
        await _fixture.WriteVariantsAsync(simplified.Id, subject: "軟體更新通知");
        await _fixture.WriteVariantsAsync(bodyOnly.Id, subject: string.Empty, body: "新的軟體版本");

        // 功能關閉：只比對原文
        Assert.Equal([bodyOnly.Thread.Value, simplified.Thread.Value], await _fixture.ThreadsAsync("软件"));
        Assert.Equal([traditional.Thread.Value], await _fixture.ThreadsAsync("軟體"));

        _fixture.Normalizer.Enabled = true;

        // 簡體輸入：主要索引符合原文（簡體原文）、主要索引符合正規化值（繁體原文）、變體索引符合正規化值
        Assert.Equal([bodyOnly.Thread.Value, traditional.Thread.Value, simplified.Thread.Value], await _fixture.ThreadsAsync("软件"));

        // 台灣用語輸入（正規化與原文相同）：簡體原文的郵件由變體索引找到
        Assert.Equal([bodyOnly.Thread.Value, traditional.Thread.Value, simplified.Thread.Value], await _fixture.ThreadsAsync("軟體"));

        // 欄位詞項比對兩種索引的同一個欄位
        Assert.Equal([traditional.Thread.Value, simplified.Thread.Value], await _fixture.ThreadsAsync("subject:软件"));
        Assert.Equal([bodyOnly.Thread.Value], await _fixture.ThreadsAsync("body:軟體"));
    }

    [Fact]
    public async Task Names_are_compared_with_the_original_and_the_normalized_value_but_not_the_variants()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        StoredMessage message = await _fixture.DeliverAsync(a, inbox, new SearchMessage("通知")
        {
            From = new EmailAddress("張大千", "chang@example.com"),
            Cc = [new EmailAddress("張小美", "mei@example.org")],
            Minute = 1,
        });

        Assert.Empty(await _fixture.ThreadsAsync("from:张"));
        _fixture.Normalizer.Enabled = true;

        Assert.Equal([message.Thread.Value], await _fixture.ThreadsAsync("from:张"));
        Assert.Equal([message.Thread.Value], await _fixture.ThreadsAsync("cc:张"));
        Assert.Equal([message.Thread.Value], await _fixture.ThreadsAsync("张大千"));
    }
}
