using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;

namespace MailDesk.Core.Tests.Operations;

/// <summary>
/// 操作日誌的契約：目標的來源、相依、原本的值與計畫的結構。策略與日誌各自實作，兩者以這些型別交接，
/// 所以單一操作內能檢查的規則在建構時就擋下。
/// </summary>
public sealed class OperationPlanTests
{
    private static readonly AccountId Account = new(1);
    private static readonly FolderId Inbox = new(10);
    private static readonly FolderId Archive = new(11);
    private static readonly FolderId Trash = new(12);
    private static readonly MessageId First = new(100);
    private static readonly MessageId Second = new(101);

    [Fact]
    public void Copies_and_bounds_reject_values_that_cannot_name_a_message_on_the_server()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConfirmedCopy(Inbox, 0, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConfirmedCopy(Inbox, 7, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PendingCopy(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlannedCopy(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new EmptyFolderIntent(0));
    }

    [Fact]
    public void Copies_are_equal_when_they_name_the_same_copy()
    {
        Assert.Equal(new ConfirmedCopy(Inbox, 7, 5), new ConfirmedCopy(Inbox, 7, 5));
        Assert.NotEqual<CopyRef>(new ConfirmedCopy(Inbox, 7, 5), new ConfirmedCopy(Inbox, 8, 5));
        Assert.Equal(new PendingCopy(3), new PendingCopy(3));
        Assert.NotEqual<CopyRef>(new PendingCopy(3), new PlannedCopy(3));
    }

    [Fact]
    public void An_operation_on_confirmed_copies_carries_their_epoch_and_depends_on_nothing()
    {
        var operation = new PlannedOperation(Account, Inbox, new MoveIntent(Archive), [Confirmed(First, 5), Confirmed(Second, 6)]);

        Assert.Equal(7u, operation.Epoch);
        Assert.Null(operation.DependsOn);
    }

    [Fact]
    public void An_operation_on_pending_copies_has_no_epoch_and_depends_on_their_move()
    {
        var operation = new PlannedOperation(
            Account,
            Archive,
            new SetFlagIntent(MailFlagKind.Seen, true),
            [new OperationTarget(First, new PendingCopy(42)) { Previous = false }]);

        Assert.Null(operation.Epoch);
        Assert.Equal(new PendingCopy(42), operation.DependsOn);
    }

    [Fact]
    public void A_message_may_have_two_lawful_copies_in_one_folder_but_a_copy_is_named_once()
    {
        _ = new PlannedOperation(Account, Inbox, new MoveIntent(Archive), [Confirmed(First, 5), Confirmed(First, 6)]);

        Assert.Throws<ArgumentException>(() => new PlannedOperation(Account, Inbox, new MoveIntent(Archive), [Confirmed(First, 5), Confirmed(First, 5)]));
        Assert.Throws<ArgumentException>(() => new PlannedOperation(Account, Inbox, new MoveIntent(Archive), []));
    }

    [Fact]
    public void Every_target_comes_from_the_same_folder_and_epoch_or_the_same_move()
    {
        Assert.Throws<ArgumentException>(() => new PlannedOperation(
            Account, Inbox, new MoveIntent(Archive), [Confirmed(First, 5), new OperationTarget(Second, new ConfirmedCopy(Inbox, 8, 6))]));
        Assert.Throws<ArgumentException>(() => new PlannedOperation(
            Account, Inbox, new MoveIntent(Archive), [new OperationTarget(First, new ConfirmedCopy(Trash, 7, 5))]));
        Assert.Throws<ArgumentException>(() => new PlannedOperation(
            Account, Archive, new MoveIntent(Trash), [new OperationTarget(First, new PendingCopy(1)), new OperationTarget(Second, new PendingCopy(2))]));
        Assert.Throws<ArgumentException>(() => new PlannedOperation(
            Account, Archive, new MoveIntent(Trash), [new OperationTarget(First, new PendingCopy(1)), Confirmed(Second, 6)]));
    }

    [Fact]
    public void Flags_and_labels_record_each_previous_value_and_other_operations_record_none()
    {
        Assert.Throws<ArgumentException>(() => new PlannedOperation(
            Account, Inbox, new SetFlagIntent(MailFlagKind.Flagged, true), [Confirmed(First, 5)]));
        Assert.Throws<ArgumentException>(() => new PlannedOperation(
            Account, Inbox, new SetLabelIntent(new FolderId(20), false), [Confirmed(First, 5)]));
        Assert.Throws<ArgumentException>(() => new PlannedOperation(
            Account, Inbox, new MoveIntent(Archive), [Confirmed(First, 5) with { Previous = true }]));
        Assert.Throws<ArgumentException>(() => new PlannedOperation(
            Account, Inbox, new SetFlagIntent(MailFlagKind.Seen, true), [Confirmed(First, 5) with { Previous = false, PreviousLabels = [Inbox] }]));

        var trashing = new PlannedOperation(Account, Archive, new MoveIntent(Trash), [new OperationTarget(First, new ConfirmedCopy(Archive, 3, 9)) { PreviousLabels = [Inbox] }]);
        Assert.Equal([Inbox], trashing.Targets[0].PreviousLabels);
    }

    [Fact]
    public void A_move_needs_another_folder_and_emptying_a_folder_targets_confirmed_copies_up_to_its_bound()
    {
        Assert.Throws<ArgumentException>(() => new PlannedOperation(Account, Inbox, new MoveIntent(Inbox), [Confirmed(First, 5)]));

        _ = new PlannedOperation(Account, Inbox, new EmptyFolderIntent(5), [Confirmed(First, 5)]);
        Assert.Throws<ArgumentException>(() => new PlannedOperation(Account, Inbox, new EmptyFolderIntent(4), [Confirmed(First, 5)]));
        Assert.Throws<ArgumentException>(() => new PlannedOperation(Account, Inbox, new EmptyFolderIntent(9), [new OperationTarget(First, new PendingCopy(1))]));
    }

    [Fact]
    public void A_planned_copy_names_an_earlier_move_of_the_same_account_into_the_operations_folder()
    {
        PlannedOperation moveBack = new(Account, Trash, new MoveIntent(Archive), [new OperationTarget(First, new ConfirmedCopy(Trash, 4, 2))]);
        PlannedOperation relabel = new(Account, Archive, new SetLabelIntent(Inbox, true), [new OperationTarget(First, new PlannedCopy(0)) { Previous = false }]);

        var plan = new OperationPlan([moveBack, relabel], [new ThreadId(1)], [], []);
        Assert.Equal(new PlannedCopy(0), plan.Operations[1].DependsOn);

        Assert.Throws<ArgumentException>(() => new OperationPlan([relabel, moveBack], [new ThreadId(1)], [], []));
        PlannedOperation flag = new(Account, Inbox, new SetFlagIntent(MailFlagKind.Seen, true), [Confirmed(Second, 5) with { Previous = false }]);
        Assert.Throws<ArgumentException>(() => new OperationPlan([flag, relabel with { }], [new ThreadId(1)], [], []));
        PlannedOperation elsewhere = new(Account, Inbox, new SetLabelIntent(Inbox, true), [new OperationTarget(First, new PlannedCopy(0)) { Previous = false }]);
        Assert.Throws<ArgumentException>(() => new OperationPlan([moveBack, elsewhere], [new ThreadId(1)], [], []));
        PlannedOperation otherAccount = new(new AccountId(2), Archive, new SetLabelIntent(Inbox, true), [new OperationTarget(First, new PlannedCopy(0)) { Previous = false }]);
        Assert.Throws<ArgumentException>(() => new OperationPlan([moveBack, otherAccount], [new ThreadId(1)], [], []));
    }

    [Fact]
    public void Each_thread_is_changed_unchanged_or_skipped_and_operations_exist_exactly_when_something_changed()
    {
        PlannedOperation archive = new(Account, Inbox, new MoveIntent(Archive), [Confirmed(First, 5)]);

        var plan = new OperationPlan([archive], [new ThreadId(1)], [new ThreadId(2)], [new SkippedThread(new ThreadId(3), SkipReason.NoArchiveFolder)]);
        Assert.Equal([new ThreadId(2)], plan.Unchanged);

        Assert.Throws<ArgumentException>(() => new OperationPlan([archive], [new ThreadId(1)], [new ThreadId(1)], []));
        Assert.Throws<ArgumentException>(() => new OperationPlan([archive], [new ThreadId(1)], [], [new SkippedThread(new ThreadId(1), SkipReason.NoInbox)]));
        Assert.Throws<ArgumentException>(() => new OperationPlan([], [new ThreadId(1)], [], []));
        Assert.Throws<ArgumentException>(() => new OperationPlan([archive], [], [new ThreadId(1)], []));
        Assert.Empty(new OperationPlan([], [], [new ThreadId(1)], []).Operations);
    }

    [Theory]
    [InlineData(MailActionKind.MoveToFolder)]
    [InlineData(MailActionKind.MoveToLabel)]
    [InlineData(MailActionKind.AddLabel)]
    [InlineData(MailActionKind.RemoveLabel)]
    [InlineData(MailActionKind.DropOn)]
    public void Actions_with_a_destination_need_one(MailActionKind kind)
    {
        Assert.Equal(Archive, new MailAction(kind, Archive).Target);
        Assert.Throws<ArgumentException>(() => new MailAction(kind));
    }

    [Fact]
    public void Other_actions_take_no_destination_and_only_message_commands_name_a_message()
    {
        Assert.Throws<ArgumentException>(() => new MailAction(MailActionKind.Archive, Archive));

        foreach (MailActionKind kind in new[] { MailActionKind.MarkUnread, MailActionKind.Star, MailActionKind.Unstar, MailActionKind.Delete, MailActionKind.DeletePermanently })
        {
            Assert.Equal(First, new MailAction(kind, message: First).Message);
        }

        foreach (MailActionKind kind in new[] { MailActionKind.MarkRead, MailActionKind.Archive, MailActionKind.MarkJunk, MailActionKind.RemoveFromView })
        {
            Assert.Throws<ArgumentException>(() => new MailAction(kind, message: First));
        }
    }

    [Fact]
    public void Account_facts_find_collections_by_identifier_and_role()
    {
        var facts = new AccountFacts(Account, usesLabels: false, canOperate: true, [
            new CollectionFacts(Inbox, FolderRole.Inbox, IsLabel: false),
            new CollectionFacts(Archive, FolderRole.Archive, IsLabel: false),
            new CollectionFacts(new FolderId(30), FolderRole.General, IsLabel: false),
            new CollectionFacts(new FolderId(31), FolderRole.General, IsLabel: false),
        ]);

        Assert.Equal(Archive, facts.WithRole(FolderRole.Archive)?.Id);
        Assert.Null(facts.WithRole(FolderRole.Trash));
        Assert.Null(facts.WithRole(FolderRole.General));
        Assert.Equal(FolderRole.Inbox, facts.Find(Inbox)?.Role);
        Assert.Null(facts.Find(Trash));
    }

    [Fact]
    public void Account_facts_reject_a_collection_listed_twice_or_a_role_held_twice()
    {
        Assert.Throws<ArgumentException>(() => new AccountFacts(Account, false, true, [
            new CollectionFacts(Inbox, FolderRole.Inbox, false), new CollectionFacts(Inbox, FolderRole.General, false)]));
        Assert.Throws<ArgumentException>(() => new AccountFacts(Account, false, true, [
            new CollectionFacts(Inbox, FolderRole.Trash, false), new CollectionFacts(Trash, FolderRole.Trash, false)]));
    }

    [Fact]
    public void Message_facts_hold_confirmed_or_pending_copies_but_never_planned_ones()
    {
        _ = new CopyFacts(new ConfirmedCopy(Inbox, 7, 5), Inbox, seen: true, flagged: false);
        _ = new CopyFacts(new PendingCopy(4), Archive, seen: false, flagged: false);

        Assert.Throws<ArgumentException>(() => new CopyFacts(new PlannedCopy(0), Archive, false, false));
        Assert.Throws<ArgumentException>(() => new CopyFacts(new ConfirmedCopy(Inbox, 7, 5), Archive, false, false));
    }

    private static OperationTarget Confirmed(MessageId message, uint uid) => new(message, new ConfirmedCopy(Inbox, 7, uid));
}
