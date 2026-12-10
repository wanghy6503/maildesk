using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Lists;

/// <summary>
/// 即時查詢的差異：新增、更新、移除與原因、順序、界線、之後是否還有項目、跨帳號檢視的重新解析、
/// 去抖動的時間與釋放。寫入與讀取都同步執行，時間只在測試推進時前進。
/// </summary>
public sealed class LiveQueryTests : IDisposable
{
    private readonly ListFixture _fixture = new();
    private AccountId _account;
    private FolderId _inbox;
    private FolderId _archive;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task A_new_thread_inside_the_loaded_range_is_added_at_its_position()
    {
        await SetUpAsync();
        StoredMessage t10 = await DeliverAsync("t10", 10);
        StoredMessage t20 = await DeliverAsync("t20", 20);
        StoredMessage t30 = await DeliverAsync("t30", 30);
        (IThreadListQuery query, List<ThreadListChange> changes, ListMirror mirror) = await OpenInboxAsync(count: 2);
        using (query)
        {
            StoredMessage t25 = await DeliverAsync("t25", 25);
            StoredMessage t40 = await DeliverAsync("t40", 40);
            _fixture.Settle();

            ThreadListChange change = Assert.Single(changes);
            Assert.Equal([t40.Thread, t30.Thread, t25.Thread, t20.Thread], change.Order);
            Assert.Equal([t40.Thread, t25.Thread], change.Added.Select(i => i.Id));
            Assert.Empty(change.Updated);
            Assert.Empty(change.Removed);
            Assert.True(change.HasMore);
            Assert.DoesNotContain(t10.Thread, change.Order);
            await Summaries.AssertMatchesFreshAsync(_fixture, InboxView, mirror);
        }
    }

    [Fact]
    public async Task A_new_thread_beyond_the_loaded_range_is_not_added_and_raises_nothing()
    {
        await SetUpAsync();
        await DeliverAsync("t10", 10);
        await DeliverAsync("t20", 20);
        await DeliverAsync("t30", 30);
        (IThreadListQuery query, List<ThreadListChange> changes, ListMirror mirror) = await OpenInboxAsync(count: 2);
        using (query)
        {
            int reads = _fixture.Reader.Reads;
            await DeliverAsync("t5", 5);
            _fixture.Settle();

            Assert.Equal(reads + 1, _fixture.Reader.Reads);
            Assert.Empty(changes);
            await Summaries.AssertMatchesFreshAsync(_fixture, InboxView, mirror);
        }
    }

    [Fact]
    public async Task A_thread_whose_content_changes_is_updated_and_the_others_are_not()
    {
        await SetUpAsync();
        StoredMessage t10 = await DeliverAsync("t10", 10);
        StoredMessage t20 = await DeliverAsync("t20", 20);
        (IThreadListQuery query, List<ThreadListChange> changes, ListMirror mirror) = await OpenInboxAsync();
        using (query)
        {
            await _fixture.FlagAsync(t10, _inbox, PlacementFlagSet.None);
            _fixture.Settle();

            ThreadListChange change = Assert.Single(changes);
            ThreadSummary updated = Assert.Single(change.Updated);
            Assert.Equal(t10.Thread, updated.Id);
            Assert.True(updated.IsUnread);
            Assert.Empty(change.Added);
            Assert.Empty(change.Removed);
            Assert.Equal([t20.Thread, t10.Thread], change.Order);
            await Summaries.AssertMatchesFreshAsync(_fixture, InboxView, mirror);
        }
    }

    [Fact]
    public async Task A_relevant_change_that_leaves_the_loaded_range_as_it_was_raises_nothing()
    {
        await SetUpAsync();
        StoredMessage both = await DeliverAsync("both", 10);
        await _fixture.CopyAsync(both, _archive);
        (IThreadListQuery query, List<ThreadListChange> changes, _) = await OpenInboxAsync();
        using (query)
        {
            // 討論串離開封存，但在收件匣中的內容與位置都沒有改變
            int reads = _fixture.Reader.Reads;
            await _fixture.RemoveAsync(both, _archive);
            _fixture.Settle();

            Assert.Equal(reads + 1, _fixture.Reader.Reads);
            Assert.Empty(changes);
        }
    }

    [Fact]
    public async Task A_thread_that_becomes_newer_moves_to_the_top_and_is_updated()
    {
        await SetUpAsync();
        StoredMessage t10 = await DeliverAsync("t10", 10);
        StoredMessage t20 = await DeliverAsync("t20", 20);
        StoredMessage t30 = await DeliverAsync("t30", 30);
        (IThreadListQuery query, List<ThreadListChange> changes, ListMirror mirror) = await OpenInboxAsync();
        using (query)
        {
            await _fixture.DeliverAsync(_account, _inbox, "reply", 40, replyTo: "t10");
            _fixture.Settle();

            ThreadListChange change = Assert.Single(changes);
            Assert.Equal([t10.Thread, t30.Thread, t20.Thread], change.Order);
            ThreadSummary updated = Assert.Single(change.Updated);
            Assert.Equal(ListFixture.At(40), updated.LastActivity);
            Assert.Equal(2, updated.MessageCount);
            Assert.Empty(change.Added);
            Assert.Empty(change.Removed);
            await Summaries.AssertMatchesFreshAsync(_fixture, InboxView, mirror);
        }
    }

    [Theory]
    [InlineData(ChangeOrigin.LocalAction, RemovalReason.LocalAction)]
    [InlineData(ChangeOrigin.Sync, RemovalReason.OtherSource)]
    [InlineData(ChangeOrigin.Maintenance, RemovalReason.OtherSource)]
    public async Task A_removal_is_attributed_to_the_origin_of_the_change_set(ChangeOrigin origin, RemovalReason reason)
    {
        await SetUpAsync();
        StoredMessage t10 = await DeliverAsync("t10", 10);
        StoredMessage t20 = await DeliverAsync("t20", 20);
        (IThreadListQuery query, List<ThreadListChange> changes, ListMirror mirror) = await OpenInboxAsync();
        using (query)
        {
            await _fixture.RemoveAsync(t10, _inbox, origin);
            _fixture.Settle();

            ThreadListChange change = Assert.Single(changes);
            Assert.Equal([new ThreadRemoval(t10.Thread, reason)], change.Removed);
            Assert.Equal([t20.Thread], change.Order);
            Assert.Empty(change.Added);
            Assert.Empty(change.Updated);
            await Summaries.AssertMatchesFreshAsync(_fixture, InboxView, mirror);
        }
    }

    [Fact]
    public async Task Merged_change_sets_attribute_each_removal_to_the_last_change_set_that_mentioned_the_thread()
    {
        await SetUpAsync();
        StoredMessage first = await DeliverAsync("first", 10);
        StoredMessage second = await DeliverAsync("second", 20);
        StoredMessage stays = await DeliverAsync("stays", 30);
        (IThreadListQuery query, List<ThreadListChange> changes, ListMirror mirror) = await OpenInboxAsync();
        using (query)
        {
            // 四個變更集在同一次去抖動中合併
            await _fixture.FlagAsync(first, _inbox, PlacementFlagSet.None, ChangeOrigin.Sync);
            await _fixture.FlagAsync(second, _inbox, PlacementFlagSet.None, ChangeOrigin.LocalAction);
            await _fixture.RemoveAsync(first, _inbox, ChangeOrigin.LocalAction);
            await _fixture.RemoveAsync(second, _inbox, ChangeOrigin.Sync);
            _fixture.Settle();

            ThreadListChange change = Assert.Single(changes);
            Assert.Equal(
                [new ThreadRemoval(first.Thread, RemovalReason.LocalAction), new ThreadRemoval(second.Thread, RemovalReason.OtherSource)],
                change.Removed.OrderBy(r => r.Thread.Value));
            Assert.Equal([stays.Thread], change.Order);
            await Summaries.AssertMatchesFreshAsync(_fixture, InboxView, mirror);
        }
    }

    [Fact]
    public async Task Removing_the_item_on_the_boundary_keeps_the_boundary_where_it_was()
    {
        await SetUpAsync();
        StoredMessage t10 = await DeliverAsync("t10", 10);
        StoredMessage t20 = await DeliverAsync("t20", 20);
        StoredMessage t30 = await DeliverAsync("t30", 30);
        StoredMessage t40 = await DeliverAsync("t40", 40);
        StoredMessage t50 = await DeliverAsync("t50", 50);
        (IThreadListQuery query, List<ThreadListChange> changes, ListMirror mirror) = await OpenInboxAsync(count: 3);
        using (query)
        {
            await _fixture.RemoveAsync(t30, _inbox);
            _fixture.Settle();
            ThreadListChange removal = Assert.Single(changes);
            Assert.Equal([t50.Thread, t40.Thread], removal.Order);
            Assert.True(removal.HasMore);

            // 界線仍在 30：35 在界線之前，屬於已載入的範圍；界線若退到 40，它就不會出現
            StoredMessage t35 = await DeliverAsync("t35", 35);
            StoredMessage t25 = await DeliverAsync("t25", 25);
            _fixture.Settle();
            ThreadListChange addition = changes[^1];
            Assert.Equal(2, changes.Count);
            Assert.Equal([t35.Thread], addition.Added.Select(i => i.Id));
            Assert.Equal([t50.Thread, t40.Thread, t35.Thread], addition.Order);

            // 載入更多從 30 之後繼續，不跳過也不重複
            ThreadListPage more = await query.LoadMoreAsync(1, TestContext.Current.CancellationToken);
            mirror.Append(more);
            Assert.Equal([t25.Thread], more.Items.Select(i => i.Id));
            Assert.True(more.HasMore);
            ThreadListPage rest = await query.LoadMoreAsync(5, TestContext.Current.CancellationToken);
            mirror.Append(rest);
            Assert.Equal([t20.Thread, t10.Thread], rest.Items.Select(i => i.Id));
            Assert.False(rest.HasMore);
            await Summaries.AssertMatchesFreshAsync(_fixture, InboxView, mirror);
        }
    }

    [Fact]
    public async Task Removing_every_loaded_thread_still_reports_more_and_loading_more_continues_after_the_boundary()
    {
        await SetUpAsync();
        StoredMessage t10 = await DeliverAsync("t10", 10);
        StoredMessage t20 = await DeliverAsync("t20", 20);
        StoredMessage t30 = await DeliverAsync("t30", 30);
        StoredMessage t40 = await DeliverAsync("t40", 40);
        (IThreadListQuery query, List<ThreadListChange> changes, ListMirror mirror) = await OpenInboxAsync(count: 2);
        using (query)
        {
            await _fixture.RemoveAsync(t40, _inbox);
            await _fixture.RemoveAsync(t30, _inbox);
            _fixture.Settle();

            // 清單變空，但界線之後還有討論串：清單依這個結果接著載入下一批，而不是顯示「沒有郵件」
            ThreadListChange emptied = changes[^1];
            Assert.Empty(emptied.Order);
            Assert.True(emptied.HasMore);

            ThreadListPage next = await query.LoadMoreAsync(2, TestContext.Current.CancellationToken);
            mirror.Append(next);
            Assert.Equal([t20.Thread, t10.Thread], next.Items.Select(i => i.Id));
            Assert.False(next.HasMore);
            await Summaries.AssertMatchesFreshAsync(_fixture, InboxView, mirror);
        }
    }

    [Fact]
    public async Task HasMore_changes_when_threads_appear_or_disappear_beyond_the_boundary()
    {
        await SetUpAsync();
        StoredMessage t20 = await DeliverAsync("t20", 20);
        StoredMessage t30 = await DeliverAsync("t30", 30);
        (IThreadListQuery query, List<ThreadListChange> changes, ListMirror mirror) = await OpenInboxAsync();
        using (query)
        {
            Assert.False(mirror.HasMore);

            StoredMessage older = await DeliverAsync("older", 10);
            _fixture.Settle();
            ThreadListChange appeared = Assert.Single(changes);
            Assert.True(appeared.HasMore);
            Assert.Equal([t30.Thread, t20.Thread], appeared.Order);
            Assert.Empty(appeared.Added);
            Assert.Empty(appeared.Updated);
            Assert.Empty(appeared.Removed);

            await _fixture.RemoveAsync(older, _inbox);
            _fixture.Settle();
            Assert.Equal(2, changes.Count);
            Assert.False(changes[^1].HasMore);
            Assert.Empty(changes[^1].Removed);
            await Summaries.AssertMatchesFreshAsync(_fixture, InboxView, mirror);
        }
    }

    [Fact]
    public async Task An_empty_list_shows_threads_that_arrive_later_up_to_the_page_size()
    {
        await SetUpAsync();
        (IThreadListQuery query, List<ThreadListChange> changes, ListMirror mirror) = await OpenInboxAsync(count: 2);
        using (query)
        {
            Assert.Empty(mirror.Items);
            StoredMessage t10 = await DeliverAsync("t10", 10);
            StoredMessage t20 = await DeliverAsync("t20", 20);
            StoredMessage t30 = await DeliverAsync("t30", 30);
            _fixture.Settle();

            ThreadListChange change = Assert.Single(changes);
            Assert.Equal([t30.Thread, t20.Thread], change.Order);
            Assert.True(change.HasMore);
            Assert.Equal([t10.Thread], (await query.LoadMoreAsync(2, TestContext.Current.CancellationToken)).Items.Select(i => i.Id));
        }
    }

    [Fact]
    public async Task Nothing_is_raised_or_read_before_the_first_load_and_the_first_load_sees_the_change()
    {
        await SetUpAsync();
        using IThreadListQuery query = _fixture.Source.Open(InboxView);
        var changes = new List<ThreadListChange>();
        query.Changed += (_, change) => changes.Add(change);

        StoredMessage t10 = await DeliverAsync("t10", 10);
        _fixture.Settle();

        Assert.Empty(changes);
        Assert.Equal(0, _fixture.Reader.Reads);
        Assert.Equal([t10.Thread], (await query.LoadMoreAsync(10, TestContext.Current.CancellationToken)).Items.Select(i => i.Id));
    }

    [Fact]
    public async Task A_unified_inbox_resolves_its_collections_again_when_the_inbox_role_moves_to_another_folder()
    {
        await SetUpAsync();
        FolderId other = await _fixture.Mail.CollectionAsync(_account, "Mail");
        StoredMessage inInbox = await DeliverAsync("in-inbox", 10);
        StoredMessage inOther = await _fixture.DeliverAsync(_account, other, "in-other", 20);
        var view = new MailboxView(MailboxViewKind.UnifiedInbox);
        (IThreadListQuery query, List<ThreadListChange> changes, ListMirror mirror) = await _fixture.OpenAsync(view);
        using (query)
        {
            Assert.Equal([inInbox.Thread], mirror.Ids);

            await _fixture.Mail.WriteAsync(t => _fixture.Store.AssignRole(t, other, CollectionRole.Inbox), ChangeOrigin.LocalAction);
            _fixture.Settle();

            ThreadListChange change = Assert.Single(changes);
            Assert.Equal([inOther.Thread], change.Order);
            Assert.Equal([inOther.Thread], change.Added.Select(i => i.Id));

            // 討論串本身沒有出現在任何變更集中，所以是其他來源
            Assert.Equal([new ThreadRemoval(inInbox.Thread, RemovalReason.OtherSource)], change.Removed);

            // 重新解析之後，新的收件匣中的變動是相關的
            StoredMessage later = await _fixture.DeliverAsync(_account, other, "later", 30);
            _fixture.Settle();
            Assert.Equal([later.Thread, inOther.Thread], changes[^1].Order);
            await Summaries.AssertMatchesFreshAsync(_fixture, view, mirror);
        }
    }

    [Fact]
    public async Task A_change_that_arrives_while_a_re_resolving_requery_is_reading_is_requeried_against_the_new_collections()
    {
        await SetUpAsync();
        FolderId other = await _fixture.Mail.CollectionAsync(_account, "Mail");
        await DeliverAsync("in-inbox", 10);
        StoredMessage inOther = await _fixture.DeliverAsync(_account, other, "in-other", 20);
        var view = new MailboxView(MailboxViewKind.UnifiedInbox);
        (IThreadListQuery query, List<ThreadListChange> changes, ListMirror mirror) = await _fixture.OpenAsync(view);
        using (query)
        {
            // 重新解析的讀取已經取得快照，結果還沒交出時，新的收件匣收到一封信
            _fixture.Reader.HoldingResults = true;
            await _fixture.Mail.WriteAsync(t => _fixture.Store.AssignRole(t, other, CollectionRole.Inbox), ChangeOrigin.LocalAction);
            _fixture.Settle();
            await _fixture.Reader.WaitForHeldAsync();
            StoredMessage arrived = await _fixture.DeliverAsync(_account, other, "arrived", 30);
            _fixture.Reader.HoldingResults = false;
            await _fixture.Reader.ReleaseAsync();
            Assert.Equal([inOther.Thread], Assert.Single(changes).Order);

            // 那封信的變更集在集合尚未確定時到達，所以被視為相關，下一次重新查詢就把它帶進來
            _fixture.Settle();
            Assert.Equal(2, changes.Count);
            Assert.Equal([arrived.Thread, inOther.Thread], changes[^1].Order);
            await Summaries.AssertMatchesFreshAsync(_fixture, view, mirror);
        }
    }

    [Fact]
    public async Task A_unified_inbox_picks_up_a_new_account_and_drops_a_deleted_one()
    {
        await SetUpAsync();
        StoredMessage mine = await DeliverAsync("mine", 10);
        var view = new MailboxView(MailboxViewKind.UnifiedInbox);
        (IThreadListQuery query, List<ThreadListChange> changes, ListMirror mirror) = await _fixture.OpenAsync(view);
        using (query)
        {
            AccountId added = await _fixture.Mail.AddAccountAsync("new@example.com");
            FolderId addedInbox = await _fixture.Mail.CollectionAsync(added, "INBOX", CollectionRole.Inbox);
            StoredMessage theirs = await _fixture.DeliverAsync(added, addedInbox, "theirs", 20);
            _fixture.Settle();
            Assert.Equal([theirs.Thread, mine.Thread], Assert.Single(changes).Order);

            await _fixture.Mail.WriteAsync(t => _fixture.Store.DeleteAccount(t, added), ChangeOrigin.LocalAction);
            _fixture.Settle();
            Assert.Equal(2, changes.Count);
            Assert.Equal([mine.Thread], changes[^1].Order);
            Assert.Equal([new ThreadRemoval(theirs.Thread, RemovalReason.LocalAction)], changes[^1].Removed);
            await Summaries.AssertMatchesFreshAsync(_fixture, view, mirror);
        }
    }

    [Fact]
    public async Task A_folder_view_ignores_changes_to_other_folders_without_reading()
    {
        await SetUpAsync();
        await _fixture.DeliverAsync(_account, _archive, "archived", 5);
        (IThreadListQuery query, List<ThreadListChange> changes, _) = await _fixture.OpenAsync(new MailboxView(MailboxViewKind.Folder, _account, _archive));
        using (query)
        {
            int reads = _fixture.Reader.Reads;
            await DeliverAsync("t10", 10);
            await _fixture.Mail.CollectionAsync(_account, "Elsewhere", CollectionRole.Sent);
            _fixture.Settle();

            Assert.Equal(reads, _fixture.Reader.Reads);
            Assert.Empty(changes);
        }
    }

    [Fact]
    public async Task A_cross_account_view_scoped_to_one_account_ignores_the_other_accounts()
    {
        await SetUpAsync();
        AccountId other = await _fixture.Mail.AddAccountAsync("other@example.com");
        FolderId otherInbox = await _fixture.Mail.CollectionAsync(other, "INBOX", CollectionRole.Inbox);
        (IThreadListQuery query, List<ThreadListChange> changes, _) = await _fixture.OpenAsync(new MailboxView(MailboxViewKind.UnifiedInbox, _account));
        using (query)
        {
            int reads = _fixture.Reader.Reads;
            await _fixture.DeliverAsync(other, otherInbox, "theirs", 10);
            await _fixture.Mail.CollectionAsync(other, "Sent", CollectionRole.Sent);
            _fixture.Settle();

            Assert.Equal(reads, _fixture.Reader.Reads);
            Assert.Empty(changes);
        }
    }

    [Fact]
    public async Task A_requery_waits_for_fifty_milliseconds_without_another_relevant_change()
    {
        await SetUpAsync();
        (IThreadListQuery query, List<ThreadListChange> changes, _) = await OpenInboxAsync();
        using (query)
        {
            int reads = _fixture.Reader.Reads;
            await DeliverAsync("t10", 10);
            _fixture.Time.Advance(TimeSpan.FromMilliseconds(30));
            await DeliverAsync("t20", 20);
            _fixture.Time.Advance(TimeSpan.FromMilliseconds(49));
            Assert.Equal(reads, _fixture.Reader.Reads);
            Assert.Empty(changes);

            _fixture.Time.Advance(TimeSpan.FromMilliseconds(1));
            Assert.Equal(reads + 1, _fixture.Reader.Reads);
            Assert.Equal(2, Assert.Single(changes).Added.Count);
        }
    }

    [Fact]
    public async Task Continuous_relevant_changes_requery_two_hundred_milliseconds_after_the_first()
    {
        await SetUpAsync();
        (IThreadListQuery query, List<ThreadListChange> changes, _) = await OpenInboxAsync();
        using (query)
        {
            int reads = _fixture.Reader.Reads;
            for (int i = 0; i < 5; i++)
            {
                if (i > 0)
                {
                    _fixture.Time.Advance(TimeSpan.FromMilliseconds(40));
                }

                await DeliverAsync($"t{i}", i);
            }

            // 第一個變更集在 0，最後一個在 160：最遲在 200 重新查詢，而不是 210
            Assert.Equal(reads, _fixture.Reader.Reads);
            _fixture.Time.Advance(TimeSpan.FromMilliseconds(39));
            Assert.Equal(reads, _fixture.Reader.Reads);
            _fixture.Time.Advance(TimeSpan.FromMilliseconds(1));
            Assert.Equal(reads + 1, _fixture.Reader.Reads);
            Assert.Equal(5, Assert.Single(changes).Added.Count);

            // 之後的變更集開始新的一輪等待
            await DeliverAsync("t9", 9);
            _fixture.Time.Advance(TimeSpan.FromMilliseconds(49));
            Assert.Equal(reads + 1, _fixture.Reader.Reads);
            _fixture.Time.Advance(TimeSpan.FromMilliseconds(1));
            Assert.Equal(reads + 2, _fixture.Reader.Reads);
        }
    }

    [Fact]
    public async Task A_disposed_query_stops_listening_raises_nothing_and_refuses_to_load()
    {
        await SetUpAsync();
        (IThreadListQuery query, List<ThreadListChange> changes, _) = await OpenInboxAsync();
        int reads = _fixture.Reader.Reads;
        await DeliverAsync("t10", 10);

        query.Dispose();
        await DeliverAsync("t20", 20);
        _fixture.Settle();

        Assert.Equal(reads, _fixture.Reader.Reads);
        Assert.Empty(changes);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await query.LoadMoreAsync(1, TestContext.Current.CancellationToken));
        query.Dispose();
    }

    private static MailboxView InboxView => new(MailboxViewKind.UnifiedInbox);

    private async Task SetUpAsync()
    {
        _account = await _fixture.Mail.AddAccountAsync();
        _inbox = await _fixture.Mail.CollectionAsync(_account, "INBOX", CollectionRole.Inbox);
        _archive = await _fixture.Mail.CollectionAsync(_account, "Archive", CollectionRole.Archive);
    }

    private Task<StoredMessage> DeliverAsync(string name, int minute) => _fixture.DeliverAsync(_account, _inbox, name, minute);

    private Task<(IThreadListQuery Query, List<ThreadListChange> Changes, ListMirror Mirror)> OpenInboxAsync(int count = 50) =>
        _fixture.OpenAsync(InboxView, count);
}
