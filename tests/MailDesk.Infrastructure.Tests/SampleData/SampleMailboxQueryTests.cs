using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.SampleData;

namespace MailDesk.Infrastructure.Tests.SampleData;

public sealed class SampleMailboxQueryTests
{
    private static readonly AccountId Work = new(1);
    private static readonly FolderId WorkInbox = new(101);
    private static readonly MailboxView AllMail = new(MailboxViewKind.AllMail);

    private readonly SampleMailbox _mailbox = new(FixedTimeProvider.At(2026, 12, 24, 15, 30));
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Loading_more_extends_the_list_page_by_page_in_order_without_gaps()
    {
        using IThreadListQuery query = _mailbox.Open(AllMail);
        var loaded = new List<ThreadSummary>();
        ThreadListPage page;
        do
        {
            page = await query.LoadMoreAsync(30, _cancellationToken);
            Assert.True(page.Items.Count <= 30);
            loaded.AddRange(page.Items);
        }
        while (page.HasMore);

        List<ThreadSummary> expected = await LoadAll(_mailbox.Open(AllMail));
        Assert.Equal(expected.Select(t => t.Id), loaded.Select(t => t.Id));
        Assert.Equal(loaded.Count, loaded.Select(t => t.Id).Distinct().Count());
        Assert.Equal(
            loaded.OrderByDescending(t => t.LastActivity).ThenByDescending(t => t.Id.Value).Select(t => t.Id),
            loaded.Select(t => t.Id));
    }

    [Fact]
    public void Each_opened_query_has_a_larger_generation()
    {
        using IThreadListQuery first = _mailbox.Open(AllMail);
        using IThreadListQuery second = _mailbox.Open(AllMail);
        using IThreadListQuery third = _mailbox.Open(new MailboxView(MailboxViewKind.Starred));

        Assert.True(second.Generation > first.Generation);
        Assert.True(third.Generation > second.Generation);
    }

    [Fact]
    public async Task Results_carry_the_generation_of_their_query()
    {
        using IThreadListQuery query = _mailbox.Open(AllMail);
        ThreadListChange? change = null;
        query.Changed += (_, c) => change = c;

        ThreadListPage page = await query.LoadMoreAsync(10, _cancellationToken);
        _mailbox.UpdateThread(page.Items[0].Id, t => t with { IsStarred = !t.IsStarred });

        Assert.Equal(query.Generation, page.Generation);
        Assert.Equal(query.Generation, change!.Generation);
    }

    [Theory]
    [InlineData(ThreadFilter.Unread)]
    [InlineData(ThreadFilter.Starred)]
    [InlineData(ThreadFilter.HasAttachments)]
    public async Task Filters_keep_exactly_the_matching_threads(ThreadFilter filter)
    {
        List<ThreadSummary> all = await LoadAll(_mailbox.Open(AllMail));
        Func<ThreadSummary, bool> matches = filter switch
        {
            ThreadFilter.Unread => t => t.IsUnread,
            ThreadFilter.Starred => t => t.IsStarred,
            _ => t => t.HasAttachments,
        };

        List<ThreadSummary> filtered = await LoadAll(_mailbox.Open(AllMail with { Filter = filter }));

        Assert.NotEmpty(filtered);
        Assert.Equal(all.Where(matches).Select(t => t.Id), filtered.Select(t => t.Id));
    }

    [Theory]
    [InlineData("INVOICE")]
    [InlineData("張郁庭")]
    [InlineData("Example.NET")]
    [InlineData("合約")]
    [InlineData("rate limit")]
    public async Task Search_matches_sender_subject_and_snippet_without_regard_to_case(string text)
    {
        List<ThreadSummary> all = await LoadAll(_mailbox.Open(AllMail));
        bool Matches(ThreadSummary t) =>
            t.Subject.Contains(text, StringComparison.OrdinalIgnoreCase)
            || (t.Snippet?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false)
            || t.Senders.Any(s => s.Address.Contains(text, StringComparison.OrdinalIgnoreCase)
                || (s.DisplayName?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false));

        List<ThreadSummary> found = await LoadAll(_mailbox.Open(AllMail with { SearchText = text }));

        Assert.NotEmpty(found);
        Assert.Equal(all.Where(Matches).Select(t => t.Id), found.Select(t => t.Id));
    }

    [Fact]
    public async Task Search_without_matches_is_empty()
    {
        List<ThreadSummary> found = await LoadAll(_mailbox.Open(AllMail with { SearchText = "zzz-no-such-text" }));

        Assert.Empty(found);
    }

    [Fact]
    public async Task Folder_views_and_account_scope_select_the_right_threads()
    {
        List<ThreadSummary> inbox = await LoadAll(_mailbox.Open(new MailboxView(MailboxViewKind.Folder, Work, WorkInbox)));
        List<ThreadSummary> workUnified = await LoadAll(_mailbox.Open(new MailboxView(MailboxViewKind.UnifiedInbox, Work)));
        List<ThreadSummary> unified = await LoadAll(_mailbox.Open(new MailboxView(MailboxViewKind.UnifiedInbox)));

        Assert.NotEmpty(inbox);
        Assert.All(inbox, t => Assert.Contains(WorkInbox, _mailbox.FoldersOf(t.Id)));
        Assert.Equal(inbox.Select(t => t.Id), workUnified.Select(t => t.Id));
        Assert.Contains(unified, t => t.Account != Work);
        Assert.True(unified.Count > inbox.Count);
    }

    [Fact]
    public async Task Directory_counts_match_the_folder_contents()
    {
        MailboxDirectory directory = await _mailbox.GetAsync(_cancellationToken);
        MailFolder inbox = directory.Accounts[0].Folders.Single(f => f.Role == FolderRole.Inbox);
        List<ThreadSummary> threads = await LoadAll(_mailbox.Open(new MailboxView(MailboxViewKind.Folder, Work, inbox.Id)));
        List<ThreadSummary> unified = await LoadAll(_mailbox.Open(new MailboxView(MailboxViewKind.UnifiedInbox)));

        Assert.Equal(new FolderCounts(threads.Count(t => t.IsUnread), threads.Count), inbox.Counts);
        Assert.Equal(
            new FolderCounts(unified.Count(t => t.IsUnread), unified.Count),
            directory.CrossAccountCounts[MailboxViewKind.UnifiedInbox]);
    }

    [Fact]
    public async Task A_new_thread_inside_the_loaded_range_is_reported_as_added_at_the_top()
    {
        using IThreadListQuery query = _mailbox.Open(AllMail);
        ThreadListPage page = await query.LoadMoreAsync(20, _cancellationToken);
        var changes = new List<ThreadListChange>();
        query.Changed += (_, change) => changes.Add(change);

        ThreadSummary fresh = NewThread(9001, page.Items[0].LastActivity.AddMinutes(1));
        _mailbox.AddThread(fresh, [WorkInbox]);

        ThreadListChange added = Assert.Single(changes);
        Assert.Equal(fresh.Id, Assert.Single(added.Added).Id);
        Assert.Equal(fresh.Id, added.Order[0]);
        Assert.Equal(page.Items.Select(t => t.Id), added.Order.Skip(1));
        Assert.Empty(added.Removed);
    }

    [Fact]
    public async Task An_update_is_reported_with_the_new_summary()
    {
        using IThreadListQuery query = _mailbox.Open(AllMail);
        ThreadListPage page = await query.LoadMoreAsync(20, _cancellationToken);
        ThreadListChange? change = null;
        query.Changed += (_, c) => change = c;

        _mailbox.UpdateThread(page.Items[3].Id, t => t with { IsStarred = !t.IsStarred });

        ThreadSummary updated = Assert.Single(change!.Updated);
        Assert.Equal(page.Items[3].Id, updated.Id);
        Assert.NotEqual(page.Items[3].IsStarred, updated.IsStarred);
        Assert.Equal(page.Items.Select(t => t.Id), change.Order);
    }

    [Fact]
    public async Task A_newer_time_moves_the_thread_and_reports_the_new_order()
    {
        using IThreadListQuery query = _mailbox.Open(AllMail);
        ThreadListPage page = await query.LoadMoreAsync(20, _cancellationToken);
        ThreadListChange? change = null;
        query.Changed += (_, c) => change = c;

        ThreadId moved = page.Items[5].Id;
        _mailbox.UpdateThread(moved, t => t with { LastActivity = page.Items[0].LastActivity.AddMinutes(5) });

        Assert.Equal(moved, change!.Order[0]);
        Assert.Equal(page.Items.Count, change.Order.Count);
        Assert.Empty(change.Added);
        Assert.Empty(change.Removed);
    }

    [Theory]
    [InlineData(RemovalReason.LocalAction)]
    [InlineData(RemovalReason.OtherSource)]
    public async Task A_removal_is_reported_with_its_reason(RemovalReason reason)
    {
        using IThreadListQuery query = _mailbox.Open(AllMail);
        ThreadListPage page = await query.LoadMoreAsync(20, _cancellationToken);
        ThreadListChange? change = null;
        query.Changed += (_, c) => change = c;

        _mailbox.RemoveThread(page.Items[2].Id, reason);

        Assert.Equal(new ThreadRemoval(page.Items[2].Id, reason), Assert.Single(change!.Removed));
        Assert.DoesNotContain(page.Items[2].Id, change.Order);
    }

    [Fact]
    public async Task Leaving_a_filtered_view_through_an_update_is_a_removal_from_another_source()
    {
        using IThreadListQuery query = _mailbox.Open(AllMail with { Filter = ThreadFilter.Unread });
        ThreadListPage page = await query.LoadMoreAsync(10, _cancellationToken);
        ThreadListChange? change = null;
        query.Changed += (_, c) => change = c;

        _mailbox.UpdateThread(page.Items[0].Id, t => t with { IsUnread = false });

        Assert.Equal(new ThreadRemoval(page.Items[0].Id, RemovalReason.OtherSource), Assert.Single(change!.Removed));
    }

    [Fact]
    public async Task Changes_beyond_the_loaded_range_are_not_reported()
    {
        using IThreadListQuery query = _mailbox.Open(AllMail);
        await query.LoadMoreAsync(10, _cancellationToken);
        List<ThreadSummary> all = await LoadAll(_mailbox.Open(AllMail));
        var changes = new List<ThreadListChange>();
        query.Changed += (_, change) => changes.Add(change);

        _mailbox.UpdateThread(all[^1].Id, t => t with { IsStarred = !t.IsStarred });

        Assert.Empty(changes);
    }

    [Fact]
    public async Task A_query_reports_nothing_before_it_loads_or_after_it_is_disposed()
    {
        IThreadListQuery query = _mailbox.Open(AllMail);
        var changes = new List<ThreadListChange>();
        query.Changed += (_, change) => changes.Add(change);
        ThreadSummary first = (await LoadAll(_mailbox.Open(AllMail)))[0];

        _mailbox.UpdateThread(first.Id, t => t with { IsStarred = !t.IsStarred });
        await query.LoadMoreAsync(10, _cancellationToken);
        query.Dispose();
        _mailbox.UpdateThread(first.Id, t => t with { IsStarred = !t.IsStarred });

        Assert.Empty(changes);
    }

    [Fact]
    public async Task The_directory_announces_changes()
    {
        MailboxDirectory before = await _mailbox.GetAsync(_cancellationToken);
        int notifications = 0;
        _mailbox.Changed += (_, _) => notifications++;

        _mailbox.AddThread(NewThread(9002, DateTimeOffset.UnixEpoch.AddYears(56), isUnread: true), [WorkInbox]);
        MailboxDirectory after = await _mailbox.GetAsync(_cancellationToken);

        Assert.Equal(1, notifications);
        FolderCounts inboxBefore = before.Accounts[0].Folders.Single(f => f.Id == WorkInbox).Counts;
        FolderCounts inboxAfter = after.Accounts[0].Folders.Single(f => f.Id == WorkInbox).Counts;
        Assert.Equal(new FolderCounts(inboxBefore.Unread + 1, inboxBefore.Total + 1), inboxAfter);
    }

    [Fact]
    public async Task Thread_content_lists_messages_from_oldest_to_newest_with_bodies_when_downloaded()
    {
        ThreadSummary thread = _mailbox.Threads.First(t => t.MessageCount > 2 && t.Snippet is not null);
        ThreadSummary headersOnly = _mailbox.Threads.First(t => t.Snippet is null);

        ThreadContent? content = await _mailbox.GetThreadAsync(thread.Id, _cancellationToken);
        ThreadContent? withoutBodies = await _mailbox.GetThreadAsync(headersOnly.Id, _cancellationToken);

        Assert.Equal(thread.MessageCount, content!.Messages.Count);
        Assert.Equal(content.Messages.OrderBy(m => m.Date).Select(m => m.Id), content.Messages.Select(m => m.Id));
        Assert.Equal(thread.LastActivity, content.Messages[^1].Date);
        Assert.NotNull(await _mailbox.GetBodyAsync(content.Messages[^1].Id, _cancellationToken));
        Assert.All(withoutBodies!.Messages, m => Assert.Equal(BodyAvailability.HeadersOnly, m.Body));
        Assert.Null(await _mailbox.GetBodyAsync(withoutBodies.Messages[0].Id, _cancellationToken));
        Assert.Null(await _mailbox.GetThreadAsync(new ThreadId(-1), _cancellationToken));
    }

    private static ThreadSummary NewThread(long id, DateTimeOffset time, bool isUnread = false) => new(
        new ThreadId(id),
        Work,
        [new EmailAddress("測試寄件者", "tester@example.com")],
        [],
        "新進的郵件",
        "內容",
        time,
        1,
        isUnread,
        IsStarred: false,
        HasAttachments: false,
        HasDraft: false,
        IsPendingSync: false,
        NeedsAttention: false);

    private async Task<List<ThreadSummary>> LoadAll(IThreadListQuery query)
    {
        using (query)
        {
            ThreadListPage page = await query.LoadMoreAsync(int.MaxValue, _cancellationToken);
            return [.. page.Items];
        }
    }
}
