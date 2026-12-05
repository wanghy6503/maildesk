using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Operations;

/// <summary>介面以既有的資料回答郵件操作需要的事實，以及依帳號狀態的可用性。</summary>
public sealed class OperationFactsTests
{
    private static readonly StringTable Commands = Ops.CommandText;

    [Fact]
    public async Task The_facts_come_from_the_folder_tree_and_the_loaded_rows()
    {
        using var facts = await FactsHarness.CreateAsync(Mail.Thread(1), Mail.Thread(2, account: Mail.Personal));

        Assert.Equal(Mail.Work, facts.Facts.AccountOf(Ops.T(1)));
        Assert.Equal(Mail.Personal, facts.Facts.AccountOf(Ops.T(2)));
        Assert.Null(facts.Facts.AccountOf(Ops.T(9)));

        AccountFacts work = facts.Facts.Account(Mail.Work)!;
        Assert.False(work.UsesLabels);
        Assert.True(work.CanOperate);
        Assert.Equal(Ops.Receipts, work.Find(Ops.Receipts)!.Id);
        Assert.Equal(Ops.Archive, work.WithRole(FolderRole.Archive)!.Id);

        AccountFacts personal = facts.Facts.Account(Mail.Personal)!;
        Assert.True(personal.UsesLabels);
        Assert.True(personal.Find(Ops.News)!.IsLabel);
        Assert.Equal(Ops.CollectionsOf(Ops.Personal).Select(folder => folder.Id), facts.Facts.Collections(Mail.Personal).Select(folder => folder.Id));
        Assert.Null(facts.Facts.Account(new AccountId(99)));
        Assert.Empty(facts.Facts.Collections(new AccountId(99)));
    }

    [Fact]
    public async Task A_disabled_account_cannot_be_operated()
    {
        using var facts = await FactsHarness.CreateAsync(Mail.Thread(1));

        facts.Sync.Publish(Mail.Work, AccountSyncState.Disabled);

        Assert.False(facts.Facts.Account(Mail.Work)!.CanOperate);
        Assert.True(facts.Changes > 0);
    }

    [Fact]
    public async Task When_every_account_of_the_target_is_disabled_mail_commands_give_the_account_reason()
    {
        using var culture = new UiCultureScope("zh-TW");
        var facts = new FakeOperationFacts().With(Ops.FolderAccount(canOperate: false), 1).With(Ops.LabelAccount(), 2);
        using var availability = new MailCommandAvailability(facts, new WorkspaceContext(Ops.FolderView(Ops.Archive)), new FakeUndoHistory(), new InlineSynchronizationContext());

        Assert.Equal(Commands["Unavailable.AccountsDisabled"], availability.FindUnavailableReason(CommandIds.Archive, Target(1)));
        Assert.Equal(Commands["Unavailable.AccountsDisabled"], availability.FindUnavailableReason(CommandIds.MessageDelete, new CommandTarget(CommandTargetKind.SingleMessage, [new MessageTarget(Ops.T(1), null)])));

        // 至少一個討論串屬於可以操作的帳號時，其餘的在執行後略過
        Assert.Null(availability.FindUnavailableReason(CommandIds.MarkRead, Target(1, 2)));
    }

    [Fact]
    public void Without_an_undo_history_undo_is_never_available()
    {
        using var culture = new UiCultureScope("zh-TW");
        using var availability = new MailCommandAvailability(new FakeOperationFacts(), new WorkspaceContext(Ops.Unified), null, new InlineSynchronizationContext());

        Assert.Equal("沒有可以復原的操作", availability.FindUnavailableReason(CommandIds.Undo, null));
    }

    [Theory]
    [InlineData(13L, MailViewPlacement.Junk)]
    [InlineData(12L, MailViewPlacement.Trash)]
    [InlineData(16L, MailViewPlacement.GeneralFolder)]
    public void The_current_placement_follows_the_role_of_the_view(long folder, MailViewPlacement expected)
    {
        var facts = new FakeOperationFacts().With(Ops.FolderAccount(), 1);
        using var availability = new MailCommandAvailability(facts, new WorkspaceContext(Ops.FolderView(new FolderId(folder))), null, new InlineSynchronizationContext());

        Assert.Equal(expected, availability.CurrentPlacement());
    }

    [Fact]
    public async Task Labels_are_counted_from_where_the_messages_are()
    {
        var reader = new FakeThreadReader();
        reader.Threads[Ops.T(1)] = Content(1, [Ops.LabelInbox, Ops.Travel]);
        reader.Threads[Ops.T(2)] = Content(2, [Ops.Travel, Ops.News]);
        reader.Threads[Ops.T(3)] = Content(3, []);
        var labels = new ThreadLocationLabels(reader, new FakeOperationFacts().With(Ops.LabelAccount(), 1, 2, 3));

        IReadOnlyDictionary<FolderId, int> counts = await labels.CountAsync(Ops.Ids(1, 2, 3, 4), TestContext.Current.CancellationToken);

        Assert.Equal(2, counts[Ops.Travel]);
        Assert.Equal(1, counts[Ops.News]);

        // 有角色的標籤不在標籤選擇器中
        Assert.False(counts.ContainsKey(Ops.LabelInbox));
    }

    /// <summary>
    /// 郵件位置的顯示名稱可能與資料夾窗格的名稱不同（上層被隱藏的標籤以完整路徑顯示）或與另一個標籤同名；
    /// 計數只看識別碼，帶有的標籤不會被算成沒有、沒有的也不會被算成帶有。
    /// </summary>
    [Fact]
    public async Task A_location_name_that_matches_another_label_does_not_change_the_count()
    {
        var reader = new FakeThreadReader();
        reader.Threads[Ops.T(1)] = Content(1, [Ops.Travel], locations: ["新聞"]);
        var labels = new ThreadLocationLabels(reader, new FakeOperationFacts().With(Ops.LabelAccount(), 1));

        IReadOnlyDictionary<FolderId, int> counts = await labels.CountAsync(Ops.Ids(1), TestContext.Current.CancellationToken);

        Assert.Equal(1, counts[Ops.Travel]);
        Assert.False(counts.ContainsKey(Ops.News));
    }

    [Fact]
    public async Task Deleting_one_message_permanently_names_that_message_on_the_button()
    {
        using var culture = new UiCultureScope("zh-TW");
        using var harness = new OperationHarness(Ops.FolderView(Ops.Trash));

        Task<OperationOutcome?> run = harness.Service.RunAsync(new MailAction(MailActionKind.Delete, message: new MessageId(5)), Ops.Ids(1), TestContext.Current.CancellationToken);

        ConfirmationDialog dialog = harness.Confirmation.Shown[0].Dialog;
        Assert.Equal("永久刪除這封郵件", dialog.PrimaryText);
        Assert.Equal(ConfirmationChoice.Cancel, dialog.DefaultChoice);
        Assert.Contains("無法復原", dialog.Message, StringComparison.Ordinal);
        Assert.Empty(harness.Operations.Calls);

        harness.Confirmation.Shown[0].Result.SetResult(ConfirmationResult.Cancelled);

        Assert.Null(await run);
    }

    private static CommandTarget Target(params long[] ids) =>
        new(CommandTargetKind.SelectedConversations, [.. ids.Select(id => (object)Ops.T(id))]);

    private static ThreadContent Content(long id, IReadOnlyList<FolderId> collections, IReadOnlyList<string>? locations = null) => new(
        Ops.T(id),
        Mail.Personal,
        "主旨",
        [
            new ThreadMessage(new MessageId(id * 10), new EmailAddress("寄件者", "sender@example.com"), [], [], FixedTimeProvider.Thursday, false, false, [], BodyAvailability.HeadersOnly)
            {
                Collections = collections,
                Locations = locations ?? [],
            },
        ]);

    /// <summary>以資料夾樹、清單與同步狀態接上的事實。</summary>
    private sealed class FactsHarness : IDisposable
    {
        private FactsHarness()
        {
            Directory.Value = Ops.DirectoryOf(Ops.Work, Ops.Personal);
            SyncStatusViewModel status = Mail.Sync(Sync);
            List = new ThreadListViewModel(Workspace, Source, Directory, status, TimeProvider.System, new InlineSynchronizationContext());
            Facts = new WorkspaceOperationFacts(Directory, List, null, status, new InlineSynchronizationContext());
            Facts.Changed += (_, _) => Changes++;
        }

        public WorkspaceContext Workspace { get; } = new(Ops.Unified);

        public FakeDirectory Directory { get; } = new();

        public FakeThreadSource Source { get; } = new();

        public FakeMailSyncService Sync { get; } = new();

        public ThreadListViewModel List { get; }

        public WorkspaceOperationFacts Facts { get; }

        public int Changes { get; private set; }

        public static async Task<FactsHarness> CreateAsync(params ThreadSummary[] threads)
        {
            var harness = new FactsHarness();
            harness.Source.Data = _ => threads;
            await harness.List.ActivateAsync(TestContext.Current.CancellationToken);
            await harness.Facts.ActivateAsync(TestContext.Current.CancellationToken);
            return harness;
        }

        public void Dispose()
        {
            Facts.Dispose();
            List.Dispose();
        }
    }
}
