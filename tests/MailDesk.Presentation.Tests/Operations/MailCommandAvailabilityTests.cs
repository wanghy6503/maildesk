using System.Resources;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Operations;

public sealed class MailCommandAvailabilityTests
{
    // 命令的資源檔是內部型別，測試以它的名稱取得同一份資源
    private static readonly StringTable Text =
        new(new ResourceManager("MailDesk.Presentation.Commands.CommandStrings", typeof(CommandRegistry).Assembly));

    [Fact]
    public void Every_reason_the_strategy_can_give_has_its_own_text_in_both_languages()
    {
        foreach (string culture in new[] { "zh-TW", "en-US" })
        {
            using UiCultureScope scope = new(culture);

            string[] texts = [.. Enum.GetValues<MailActionUnavailableReason>().Select(reason => Text[MailCommandAvailability.ReasonKey(reason)])];

            Assert.Equal(8, texts.Length);
            Assert.Equal(texts.Length, texts.Distinct(StringComparer.Ordinal).Count());
            Assert.All(texts, text => Assert.False(string.IsNullOrWhiteSpace(text)));
        }
    }

    [Theory]
    [InlineData(CommandIds.Archive, MailActionUnavailableReason.AlreadyInArchiveView)]
    [InlineData(CommandIds.RemoveFromView, null)]
    public void Archive_is_unavailable_in_the_archive_view(string commandId, MailActionUnavailableReason? expected)
    {
        using Availability availability = Availability.Folders(Ops.FolderView(Ops.Archive));

        Assert.Equal(Reason(expected), availability.Of(commandId, Ops.Ids(1)));
    }

    [Fact]
    public void Mark_as_junk_is_unavailable_in_the_junk_view()
    {
        using Availability availability = Availability.Folders(Ops.FolderView(Ops.Junk));

        Assert.Equal(Reason(MailActionUnavailableReason.AlreadyInJunkView), availability.Of(CommandIds.MarkJunk, Ops.Ids(1)));
        Assert.Null(availability.Of(CommandIds.MarkNotJunk, Ops.Ids(1)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deleting_permanently_is_only_available_in_the_bin_and_in_junk(bool junk)
    {
        using Availability inside = Availability.Folders(Ops.FolderView(junk ? Ops.Junk : Ops.Trash));
        using Availability outside = Availability.Folders(Ops.FolderView(Ops.Inbox));

        Assert.Null(inside.Of(CommandIds.DeletePermanently, Ops.Ids(1)));
        Assert.Equal(
            Reason(MailActionUnavailableReason.OnlyInTrashOrJunkView),
            outside.Of(CommandIds.DeletePermanently, Ops.Ids(1)));
    }

    [Fact]
    public void Moving_mail_is_unavailable_in_the_drafts_view_because_drafts_stay_put()
    {
        using Availability availability = Availability.Folders(Ops.FolderView(Ops.Drafts));

        Assert.Equal(Reason(MailActionUnavailableReason.DraftsView), availability.Of(CommandIds.Archive, Ops.Ids(1)));
        Assert.Equal(Reason(MailActionUnavailableReason.DraftsView), availability.Of(CommandIds.Move, Ops.Ids(1)));
        Assert.Null(availability.Of(CommandIds.MarkRead, Ops.Ids(1)));
        Assert.Null(availability.Of(CommandIds.ToggleStar, Ops.Ids(1)));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(14)]
    [InlineData(12)]
    [InlineData(13)]
    public void Remove_from_view_has_no_meaning_in_sent_junk_or_the_bin(long folder)
    {
        using Availability availability = Availability.Folders(Ops.FolderView(new FolderId(folder)));

        bool defined = folder == Ops.Inbox.Value;
        Assert.Equal(
            defined ? null : Reason(MailActionUnavailableReason.NoRemoveInView),
            availability.Of(CommandIds.RemoveFromView, Ops.Ids(1)));
    }

    [Fact]
    public void Labels_need_an_account_that_uses_them()
    {
        using Availability folders = Availability.Folders(Ops.Unified);
        using Availability labels = new(new FakeOperationFacts().With(Ops.LabelAccount(), 1), Ops.Unified);

        Assert.Equal(Reason(MailActionUnavailableReason.NoLabelAccount), folders.Of(CommandIds.Label, Ops.Ids(1)));
        Assert.Null(labels.Of(CommandIds.Label, Ops.Ids(1)));
    }

    [Fact]
    public void Move_and_labels_need_the_selection_to_belong_to_one_account()
    {
        using Availability availability = new(
            new FakeOperationFacts().With(Ops.FolderAccount(), 1).With(Ops.LabelAccount(), 2),
            Ops.Unified);

        Assert.Equal(Reason(MailActionUnavailableReason.MultipleAccounts), availability.Of(CommandIds.Move, Ops.Ids(1, 2)));
        Assert.Equal(Reason(MailActionUnavailableReason.MultipleAccounts), availability.Of(CommandIds.Label, Ops.Ids(1, 2)));
        Assert.Null(availability.Of(CommandIds.Archive, Ops.Ids(1, 2)));
        Assert.Null(availability.Of(CommandIds.Move, Ops.Ids(1)));
    }

    [Fact]
    public void A_single_message_command_is_judged_by_the_account_of_its_conversation()
    {
        using Availability availability = Availability.Folders(Ops.FolderView(Ops.Archive));
        var target = new CommandTarget(CommandTargetKind.SingleMessage, [new MessageTarget(Ops.T(1), new MessageId(7))]);

        Assert.Null(availability.Service.FindUnavailableReason(CommandIds.MessageDelete, target));
        Assert.Equal(
            Reason(MailActionUnavailableReason.AlreadyInArchiveView),
            availability.Service.FindUnavailableReason(CommandIds.Archive, target));
    }

    [Fact]
    public void Undo_is_unavailable_while_the_stack_is_empty()
    {
        using Availability availability = Availability.Folders(Ops.Unified);

        Assert.Equal(Text["Unavailable.NothingToUndo"], availability.Service.FindUnavailableReason(CommandIds.Undo, null));

        availability.Undo.Push(MailActionKind.Archive, FakeMailOperations.Changed(new MailAction(MailActionKind.Archive), Ops.Ids(1)));

        Assert.Null(availability.Service.FindUnavailableReason(CommandIds.Undo, null));
    }

    [Fact]
    public void A_change_to_the_undo_stack_reaches_the_interface_thread()
    {
        var queue = new QueuedSynchronizationContext();
        using Availability availability = new(new FakeOperationFacts(), Ops.Unified, queue);
        int changes = 0;
        availability.Service.Changed += (_, _) => changes++;

        availability.Undo.Push(MailActionKind.Archive, FakeMailOperations.Changed(new MailAction(MailActionKind.Archive), Ops.Ids(1)));

        Assert.Equal(0, changes);
        Assert.Equal(1, queue.Pending);

        queue.RunAll();

        Assert.Equal(1, changes);

        availability.Undo.Clear();
        queue.RunAll();

        Assert.Equal(2, changes);
    }

    [Fact]
    public void A_command_that_is_not_a_mail_operation_has_no_extra_reason()
    {
        using Availability availability = Availability.Folders(Ops.FolderView(Ops.Archive));

        Assert.Null(availability.Of(CommandIds.ListOpen, Ops.Ids(1)));
        Assert.Null(availability.Of(CommandIds.Compose, Ops.Ids(1)));
    }

    [Fact]
    public void Without_a_target_the_view_conditions_are_not_judged()
    {
        using Availability availability = Availability.Folders(Ops.FolderView(Ops.Archive));

        Assert.Null(availability.Service.FindUnavailableReason(CommandIds.Archive, null));
    }

    private static string? Reason(MailActionUnavailableReason? reason) =>
        reason is { } value ? Text[MailCommandAvailability.ReasonKey(value)] : null;

    /// <summary>一組事實、一個檢視與接在上面的可用性服務。</summary>
    private sealed class Availability : IDisposable
    {
        public Availability(FakeOperationFacts facts, MailboxView view, SynchronizationContext? ui = null)
        {
            Service = new MailCommandAvailability(facts, new WorkspaceContext(view), Undo, ui ?? new InlineSynchronizationContext());
        }

        public MailCommandAvailability Service { get; }

        public FakeUndoHistory Undo { get; } = new();

        /// <summary>1、2、3 號討論串都屬於以資料夾分類的帳號。</summary>
        public static Availability Folders(MailboxView view) =>
            new(new FakeOperationFacts().With(Ops.FolderAccount(), 1, 2, 3), view);

        public string? Of(string commandId, IReadOnlyList<ThreadId> threads) =>
            Service.FindUnavailableReason(commandId, new CommandTarget(CommandTargetKind.SelectedConversations, [.. threads.Cast<object>()]));

        public void Dispose() => Service.Dispose();
    }
}
