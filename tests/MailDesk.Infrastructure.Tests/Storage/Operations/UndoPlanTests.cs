using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Storage.Operations;

namespace MailDesk.Infrastructure.Tests.Storage.Operations;

/// <summary>
/// 反向操作的計算（純函式）：每一種操作種類在每一種狀態下取消什麼、反向什麼，
/// 目標部分已套用、部分略過或失敗時只反向已套用的，以及目標副本已不在原處時的略過與計數。
/// </summary>
public sealed class UndoPlanTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly AccountId Account = new(1);
    private static readonly FolderId Inbox = new(10);
    private static readonly FolderId Trash = new(11);
    private static readonly FolderId AllMail = new(12);
    private static readonly FolderId Work = new(13);
    private static readonly MessageId First = new(100);
    private static readonly MessageId Second = new(101);

    /// <summary>設定旗標的來源副本：收件匣第二個世代的 UID 5 與 6。</summary>
    private static readonly HashSet<EffectiveCopy> InInbox =
    [
        new EffectiveCopy(First, Inbox, 2, 5),
        new EffectiveCopy(Second, Inbox, 2, 6),
    ];

    /// <summary>搬移之後在垃圾桶繫結到的副本。</summary>
    private static readonly HashSet<EffectiveCopy> InTrash =
    [
        new EffectiveCopy(First, Trash, 3, 42),
        new EffectiveCopy(Second, Trash, 3, 43),
    ];

    [Theory]
    [InlineData(OperationState.Pending, new[] { 7L })]
    [InlineData(OperationState.Sending, new long[0])]
    [InlineData(OperationState.AwaitingDestination, new long[0])]
    [InlineData(OperationState.Done, new long[0])]
    [InlineData(OperationState.Failed, new[] { 7L })]
    [InlineData(OperationState.Cancelled, new long[0])]
    public void Only_an_operation_that_was_not_sent_or_that_failed_is_cancelled(OperationState state, long[] expected)
    {
        LoggedOperation operation = Flag(state, Target(1, First, 5, previous: false, outcome: TargetOutcome.Applied));

        Assert.Equal(expected, UndoPlan.Cancelled([operation]));
    }

    [Fact]
    public void Operations_are_cancelled_from_the_last_to_the_first()
    {
        LoggedOperation first = Flag(OperationState.Pending, Target(1, First, 5, previous: false)) with { Id = 7 };
        LoggedOperation second = Flag(OperationState.Failed, Target(2, Second, 6, previous: false)) with { Id = 8 };

        Assert.Equal([8L, 7L], UndoPlan.Cancelled([first, second]));
    }

    [Theory]
    [InlineData(OperationState.Pending, new string[0])]
    [InlineData(OperationState.Sending, new string[0])]
    [InlineData(OperationState.AwaitingDestination, new string[0])]
    [InlineData(OperationState.Done, new[] { "Seen=False in 10: 100@2:5" })]
    [InlineData(OperationState.Failed, new[] { "Seen=False in 10: 100@2:5" })]
    [InlineData(OperationState.Cancelled, new string[0])]
    public void A_flag_is_set_back_to_its_previous_value_once_it_has_been_applied(OperationState state, string[] expected)
    {
        LoggedOperation operation = Flag(state, Target(1, First, 5, previous: false, outcome: TargetOutcome.Applied));

        Assert.Equal(expected, Describe(UndoPlan.Reversed([operation], InInbox, [])));
    }

    [Theory]
    [InlineData(OperationState.Pending, new string[0])]
    [InlineData(OperationState.Sending, new string[0])]
    [InlineData(OperationState.AwaitingDestination, new string[0])]
    [InlineData(OperationState.Done, new[] { "label 13=False in 12: 100@2:5" })]
    [InlineData(OperationState.Failed, new[] { "label 13=False in 12: 100@2:5" })]
    [InlineData(OperationState.Cancelled, new string[0])]
    public void A_label_is_set_back_to_its_previous_value_once_it_has_been_applied(OperationState state, string[] expected)
    {
        LoggedOperation operation = Label(state, Target(1, First, 5, previous: false, outcome: TargetOutcome.Applied));

        Assert.Equal(expected, Describe(UndoPlan.Reversed([operation], [new EffectiveCopy(First, AllMail, 2, 5)], [])));
    }

    [Theory]
    [InlineData(OperationState.Pending, new string[0])]
    [InlineData(OperationState.Sending, new[] { "move to 12 in 11: 100<-op7" })]
    [InlineData(OperationState.AwaitingDestination, new[] { "move to 12 in 11: 100<-op7" })]
    [InlineData(OperationState.Done, new[] { "move to 12 in 11: 100@3:42" })]
    [InlineData(OperationState.Failed, new[] { "move to 12 in 11: 100@3:42" })]
    [InlineData(OperationState.Cancelled, new string[0])]
    public void A_move_is_reversed_from_the_bound_copy_or_from_the_pending_one_it_will_produce(OperationState state, string[] expected)
    {
        LoggedTarget target = state is OperationState.Sending or OperationState.AwaitingDestination
            ? Target(1, First, 5)
            : Target(1, First, 5, outcome: TargetOutcome.Applied, bound: new BoundCopy(3, 42));

        Assert.Equal(expected, Describe(UndoPlan.Reversed([Move(state, target)], InTrash, [])));
    }

    [Fact]
    public void Only_the_targets_that_were_applied_are_reversed()
    {
        LoggedOperation operation = Flag(
            OperationState.Done,
            Target(1, First, 5, previous: false, outcome: TargetOutcome.Applied),
            Target(2, Second, 6, previous: false, outcome: TargetOutcome.Skipped),
            Target(3, Second, 7, previous: false, outcome: TargetOutcome.Failed));

        UndoReversal reversal = UndoPlan.Reversed([operation], InInbox, []);

        Assert.Equal(["Seen=False in 10: 100@2:5"], Describe(reversal));
        Assert.Equal(0, reversal.NotRestored);
    }

    [Fact]
    public void Targets_whose_previous_value_already_equals_the_intent_are_not_reversed()
    {
        LoggedOperation operation = Flag(OperationState.Done, Target(1, First, 5, previous: true, outcome: TargetOutcome.Applied));

        Assert.Empty(UndoPlan.Reversed([operation], InInbox, []).Operations);
    }

    [Fact]
    public void The_targets_of_one_operation_become_one_reverse_operation()
    {
        LoggedOperation operation = Label(
            OperationState.Done,
            Target(1, First, 5, previous: false, outcome: TargetOutcome.Applied),
            Target(2, Second, 6, previous: false, outcome: TargetOutcome.Applied));
        HashSet<EffectiveCopy> effective =
        [
            new EffectiveCopy(First, AllMail, 2, 5),
            new EffectiveCopy(Second, AllMail, 2, 6),
        ];

        Assert.Equal(["label 13=False in 12: 100@2:5,101@2:6"], Describe(UndoPlan.Reversed([operation], effective, [])));
    }

    [Fact]
    public void A_target_whose_copy_is_no_longer_in_place_is_left_out_and_counted_once()
    {
        LoggedOperation moved = Move(
            OperationState.Done,
            Target(1, First, 5, outcome: TargetOutcome.Applied, bound: new BoundCopy(3, 42)),
            Target(2, Second, 6, outcome: TargetOutcome.Applied, bound: new BoundCopy(3, 43)));
        LoggedOperation flagged = Flag(OperationState.Done, Target(3, Second, 6, previous: false, outcome: TargetOutcome.Applied));

        UndoReversal reversal = UndoPlan.Reversed([flagged, moved], [new EffectiveCopy(First, Trash, 3, 42)], []);

        Assert.Equal(["move to 12 in 11: 100@3:42"], Describe(reversal));
        Assert.Equal(1, reversal.NotRestored);
    }

    [Fact]
    public void Reversing_a_move_puts_back_the_labels_the_messages_had_and_makes_them_depend_on_it()
    {
        LoggedOperation operation = Move(
            OperationState.Done,
            Target(1, First, 5, outcome: TargetOutcome.Applied, bound: new BoundCopy(3, 42), labels: [Inbox, Work]),
            Target(2, Second, 6, outcome: TargetOutcome.Applied, bound: new BoundCopy(3, 43), labels: [Inbox]));

        Assert.Equal(
            [
                "move to 12 in 11: 100@3:42,101@3:43",
                "label 10=True in 12: 100<-#0,101<-#0",
                "label 13=True in 12: 100<-#0",
            ],
            Describe(UndoPlan.Reversed([operation], InTrash, [Inbox, Work])));
    }

    [Fact]
    public void A_label_that_no_longer_exists_is_not_put_back()
    {
        LoggedOperation operation = Move(
            OperationState.Done,
            Target(1, First, 5, outcome: TargetOutcome.Applied, bound: new BoundCopy(3, 42), labels: [Inbox, Work]));

        Assert.Equal(
            ["move to 12 in 11: 100@3:42", "label 10=True in 12: 100<-#0"],
            Describe(UndoPlan.Reversed([operation], InTrash, [Inbox])));
    }

    [Fact]
    public void A_message_that_is_no_longer_in_the_destination_loses_its_labels_too()
    {
        LoggedOperation operation = Move(
            OperationState.Done,
            Target(1, First, 5, outcome: TargetOutcome.Applied, bound: new BoundCopy(3, 42), labels: [Work]),
            Target(2, Second, 6, outcome: TargetOutcome.Applied, bound: new BoundCopy(3, 43), labels: [Work]));

        UndoReversal reversal = UndoPlan.Reversed([operation], [new EffectiveCopy(Second, Trash, 3, 43)], [Work]);

        Assert.Equal(["move to 12 in 11: 101@3:43", "label 13=True in 12: 101<-#0"], Describe(reversal));
        Assert.Equal(1, reversal.NotRestored);
    }

    [Fact]
    public void Permanent_deletion_and_emptying_a_folder_have_no_reverse()
    {
        LoggedOperation expunged = Flag(OperationState.Done, Target(1, First, 5, outcome: TargetOutcome.Applied)) with
        {
            Kind = OperationKind.Expunge,
            Flag = null,
            Value = null,
        };
        LoggedOperation emptied = expunged with { Kind = OperationKind.EmptyFolder, ThroughUid = 9 };

        Assert.Empty(UndoPlan.Reversed([expunged, emptied], InInbox, []).Operations);
    }

    [Fact]
    public void The_operations_of_a_batch_are_reversed_from_the_last_to_the_first()
    {
        LoggedOperation first = Flag(OperationState.Done, Target(1, First, 5, previous: false, outcome: TargetOutcome.Applied)) with { Id = 7 };
        LoggedOperation second = Flag(OperationState.Done, Target(2, Second, 6, previous: false, outcome: TargetOutcome.Applied)) with { Id = 8 };

        Assert.Equal(
            ["Seen=False in 10: 101@2:6", "Seen=False in 10: 100@2:5"],
            Describe(UndoPlan.Reversed([first, second], InInbox, [])));
    }

    private static LoggedOperation Flag(OperationState state, params LoggedTarget[] targets) => new()
    {
        Id = 7,
        Account = Account,
        Batch = 1,
        Kind = OperationKind.SetFlag,
        State = state,
        Folder = Inbox,
        Epoch = 2,
        Flag = MailFlagKind.Seen,
        Value = true,
        CreatedAt = Start,
        Targets = targets,
    };

    private static LoggedOperation Label(OperationState state, params LoggedTarget[] targets) => new()
    {
        Id = 7,
        Account = Account,
        Batch = 1,
        Kind = OperationKind.SetLabel,
        State = state,
        Folder = AllMail,
        Epoch = 2,
        Value = true,
        Label = Work,
        CreatedAt = Start,
        Targets = targets,
    };

    private static LoggedOperation Move(OperationState state, params LoggedTarget[] targets) => new()
    {
        Id = 7,
        Account = Account,
        Batch = 1,
        Kind = OperationKind.Move,
        State = state,
        Folder = AllMail,
        Epoch = 2,
        Destination = Trash,
        CreatedAt = Start,
        Targets = targets,
    };

    private static LoggedTarget Target(
        long id,
        MessageId message,
        long uid,
        bool? previous = null,
        TargetOutcome? outcome = null,
        BoundCopy? bound = null,
        IReadOnlyList<FolderId>? labels = null) => new()
        {
            Id = id,
            Message = message,
            Uid = uid,
            Previous = previous,
            Outcome = outcome,
            Bound = bound,
            PreviousLabels = labels,
        };

    /// <summary>把反向操作寫成「意圖 in 資料夾: 目標」，表格才能直接讀出每一種組合的結果。</summary>
    private static string[] Describe(UndoReversal reversal) =>
    [
        .. reversal.Operations.Select(operation =>
            $"{Intent(operation.Intent)} in {operation.Folder.Value}: {string.Join(',', operation.Targets.Select(Copy))}"),
    ];

    private static string Intent(OperationIntent intent) => intent switch
    {
        SetFlagIntent flag => $"{flag.Flag}={flag.Value}",
        SetLabelIntent label => $"label {label.Label.Value}={label.Value}",
        MoveIntent move => $"move to {move.Destination.Value}",
        _ => intent.GetType().Name,
    };

    private static string Copy(OperationTarget target) => target.Copy switch
    {
        ConfirmedCopy confirmed => $"{target.Message.Value}@{confirmed.Epoch}:{confirmed.Uid}",
        PendingCopy pending => $"{target.Message.Value}<-op{pending.Operation}",
        PlannedCopy planned => $"{target.Message.Value}<-#{planned.Operation}",
        _ => "?",
    };
}
