using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Operations;

/// <summary>
/// 本機操作讓選取的討論串離開清單時，選取前進到相鄰的項目；單選與多選相同。
/// 清單在操作寫入之後才從即時查詢收到移除（原因是本機操作），介面不自己先移除列。
/// </summary>
public sealed class RemovalAdvanceTests
{
    [Fact]
    public async Task Archiving_the_single_selected_conversation_moves_the_selection_to_the_next_one()
    {
        using var harness = await LoadAsync();
        harness.Workspace.Click(Ops.T(2));

        Archive(harness);
        harness.Source.Last.Emit(Ops.Ids(1, 3, 4, 5), removed: [new ThreadRemoval(Ops.T(2), RemovalReason.LocalAction)]);

        Assert.Equal(Ops.Ids(3), harness.Workspace.SelectedThreads);
        Assert.Equal(Ops.T(3), harness.Workspace.Lead);
        Assert.Equal(Ops.T(3), harness.Workspace.Anchor);
    }

    [Fact]
    public async Task Archiving_several_selected_conversations_moves_the_selection_after_the_first_of_them()
    {
        using var harness = await LoadAsync();
        harness.Workspace.Click(Ops.T(2));
        harness.Workspace.Toggle(Ops.T(4));

        Archive(harness);
        harness.Source.Last.Emit(
            Ops.Ids(1, 3, 5),
            removed: [new ThreadRemoval(Ops.T(2), RemovalReason.LocalAction), new ThreadRemoval(Ops.T(4), RemovalReason.LocalAction)]);

        Assert.Equal(Ops.Ids(3), harness.Workspace.SelectedThreads);
        Assert.Equal(Ops.T(3), harness.Workspace.Lead);
    }

    [Fact]
    public async Task At_the_end_of_the_list_the_selection_moves_back_to_the_previous_conversation()
    {
        using var harness = await LoadAsync();
        harness.Workspace.Click(Ops.T(4));
        harness.Workspace.Toggle(Ops.T(5));

        Archive(harness);
        harness.Source.Last.Emit(
            Ops.Ids(1, 2, 3),
            removed: [new ThreadRemoval(Ops.T(4), RemovalReason.LocalAction), new ThreadRemoval(Ops.T(5), RemovalReason.LocalAction)]);

        Assert.Equal(Ops.Ids(3), harness.Workspace.SelectedThreads);
    }

    [Fact]
    public async Task A_conversation_removed_by_another_source_does_not_move_the_selection()
    {
        using var harness = await LoadAsync();
        harness.Workspace.Click(Ops.T(2));

        harness.Source.Last.Emit(Ops.Ids(1, 3, 4, 5), removed: [new ThreadRemoval(Ops.T(2), RemovalReason.OtherSource)]);

        Assert.Empty(harness.Workspace.SelectedThreads);
    }

    private static async Task<OperationHarness> LoadAsync()
    {
        var harness = new OperationHarness(Ops.FolderView(Ops.Inbox));
        await harness.LoadAsync([.. Enumerable.Range(1, 5).Select(id => Mail.Thread(id))]);
        harness.Workspace.Focus.NotifyFocused(FocusRegion.List, null);
        return harness;
    }

    private static void Archive(OperationHarness harness)
    {
        harness.Context.Target = new CommandTarget(CommandTargetKind.SelectedConversations, [.. harness.Workspace.TargetThreads.Cast<object>()]);
        Assert.True(harness.Commands.Execute(CommandIds.Archive).IsAvailable);
        Assert.Equal(harness.Workspace.TargetThreads, harness.Operations.Last.Threads);
    }
}
