using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Search;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Snooze;

/// <summary>
/// 「稍後處理」在清單與導覽上的呈現：清單列以圖示與說明標示稍後處理中的討論串、資料夾窗格的項目顯示它的討論串數、
/// 空的檢視說明只存在這台電腦、從它開始的搜尋以所有郵件為範圍。
/// </summary>
public sealed class SnoozedViewTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    public void Dispose() => _culture.Dispose();

    [Fact]
    public async Task A_row_of_a_snoozed_conversation_is_marked_with_its_wake_up_time()
    {
        DateTimeOffset until = new(2026, 12, 25, 8, 0, 0, TimeSpan.FromHours(8));
        ThreadRowViewModel snoozed = await RowAsync(Mail.Thread(1) with { SnoozedUntil = until });
        ThreadRowViewModel plain = await RowAsync(Mail.Thread(2));

        Assert.True(snoozed.IsSnoozed);
        Assert.StartsWith("稍後處理到 ", snoozed.SnoozedText, StringComparison.Ordinal);
        Assert.Contains("2026", snoozed.SnoozedText, StringComparison.Ordinal);
        Assert.Contains(snoozed.SnoozedText, snoozed.AutomationName, StringComparison.Ordinal);
        Assert.False(plain.IsSnoozed);
        Assert.Equal(string.Empty, plain.SnoozedText);
    }

    [Fact]
    public async Task The_snoozed_item_in_the_folder_pane_counts_its_conversations_and_others_count_unread()
    {
        var directory = new FakeDirectory
        {
            Value = new MailboxDirectory(
                [],
                new Dictionary<MailboxViewKind, FolderCounts>
                {
                    [MailboxViewKind.UnifiedInbox] = new(Unread: 2, Total: 9),
                    [MailboxViewKind.Snoozed] = new(Unread: 1, Total: 4),
                }),
        };
        using var tree = new FolderTreeViewModel(directory, new WorkspaceContext(new MailboxView(MailboxViewKind.UnifiedInbox)), Mail.NoSync(), new InMemorySettingsStore(), new InlineSynchronizationContext());

        await tree.ActivateAsync(_cancellationToken);

        CrossAccountItemViewModel snoozed = tree.CrossAccountItems.Single(item => item.Kind == MailboxViewKind.Snoozed);
        Assert.Equal("稍後處理", snoozed.Name);
        Assert.Equal(4, snoozed.BadgeCount);
        Assert.Equal(2, tree.CrossAccountItems.Single(item => item.Kind == MailboxViewKind.UnifiedInbox).BadgeCount);
    }

    [Fact]
    public async Task An_empty_snoozed_view_says_that_snoozing_is_kept_on_this_computer()
    {
        var workspace = new WorkspaceContext(new MailboxView(MailboxViewKind.Snoozed));
        using var list = new ThreadListViewModel(workspace, new FakeThreadSource { Data = _ => [] }, new FakeDirectory(), Mail.NoSync(), new FixedTimeProvider(FixedTimeProvider.Thursday), new InlineSynchronizationContext());

        await list.ActivateAsync(_cancellationToken);

        Assert.Equal(ThreadListEmptyKind.NoThreads, list.EmptyKind);
        Assert.Equal("沒有稍後處理的郵件", list.EmptyTitle);
        Assert.Contains("只存在這台電腦", list.EmptyDescription, StringComparison.Ordinal);
    }

    [Fact]
    public void A_search_started_from_the_snoozed_view_covers_all_mail_of_the_same_accounts()
    {
        var snoozed = new MailboxView(MailboxViewKind.Snoozed, Mail.Work) { Filter = ThreadFilter.Unread, SearchText = "季報" };

        MailboxView scope = SearchScopes.Of(snoozed);

        Assert.Equal(new MailboxView(MailboxViewKind.AllMail, Mail.Work) { Filter = ThreadFilter.Unread }, scope);
        Assert.Equal(new MailboxView(MailboxViewKind.AllMail), SearchScopes.Of(new MailboxView(MailboxViewKind.Snoozed)));
    }

    private static async Task<ThreadRowViewModel> RowAsync(ThreadSummary summary)
    {
        var workspace = new WorkspaceContext(new MailboxView(MailboxViewKind.AllMail));
        using var list = new ThreadListViewModel(workspace, new FakeThreadSource { Data = _ => [summary] }, new FakeDirectory(), Mail.NoSync(), new FixedTimeProvider(FixedTimeProvider.Thursday), new InlineSynchronizationContext());
        await list.ActivateAsync(TestContext.Current.CancellationToken);
        return list.Rows.Single();
    }
}
