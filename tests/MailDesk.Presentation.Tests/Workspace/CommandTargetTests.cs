using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Workspace;

public sealed class CommandTargetTests
{
    private static readonly MailboxView Projects = new(MailboxViewKind.Folder, new AccountId(1), new FolderId(107));

    [Theory]
    [InlineData(FocusRegion.List)]
    [InlineData(FocusRegion.Reading)]
    public void Selected_threads_are_the_selection_when_the_last_content_region_is_the_list_or_reading(FocusRegion region)
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(4));
        workspace.Toggle(T(2));
        workspace.Focus.NotifyFocused(region, null);
        workspace.Focus.NotifyFocused(FocusRegion.CommandBar, null);

        Assert.Equal(Ids(2, 4), workspace.TargetThreads);
        Assert.Null(workspace.TargetThread);
    }

    [Theory]
    [InlineData(FocusRegion.Navigation)]
    [InlineData(FocusRegion.Assistant)]
    public void Mail_targets_do_not_exist_when_the_last_content_region_is_navigation_or_the_assistant(FocusRegion region)
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(4));
        workspace.Focus.NotifyFocused(region, null);

        Assert.Empty(workspace.TargetThreads);
        Assert.Null(workspace.TargetThread);
        Assert.Null(workspace.TargetMessage);
    }

    [Fact]
    public void Selected_threads_need_at_least_one_selected_thread()
    {
        WorkspaceContext workspace = Loaded(5);

        Assert.Empty(workspace.TargetThreads);
        Assert.Null(workspace.TargetThread);
        Assert.Null(workspace.TargetMessage);
    }

    [Fact]
    public void A_single_thread_is_the_selection_when_exactly_one_is_selected()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(3));

        Assert.Equal(T(3), workspace.TargetThread);
        Assert.Equal(Ids(3), workspace.TargetThreads);
    }

    [Fact]
    public void A_single_message_is_the_focused_message_in_the_reading_region()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(3));
        workspace.Focus.NotifyFocused(FocusRegion.Reading, "message");
        workspace.SetFocusedMessage(new MessageId(31));

        Assert.Equal(new MessageTarget(T(3), new MessageId(31)), workspace.TargetMessage);
    }

    [Fact]
    public void Otherwise_a_single_message_is_the_last_message_of_the_only_selected_thread()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(3));
        workspace.SetFocusedMessage(new MessageId(31));

        Assert.Equal(new MessageTarget(T(3), null), workspace.TargetMessage);

        workspace.Focus.NotifyFocused(FocusRegion.Reading, null);
        workspace.SetFocusedMessage(null);
        Assert.Equal(new MessageTarget(T(3), null), workspace.TargetMessage);
    }

    [Fact]
    public void Changing_the_selection_forgets_the_focused_message()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(3));
        workspace.Focus.NotifyFocused(FocusRegion.Reading, null);
        workspace.SetFocusedMessage(new MessageId(31));

        workspace.NextConversation();

        Assert.Equal(new MessageTarget(T(4), null), workspace.TargetMessage);
    }

    [Fact]
    public void The_focused_message_of_a_retained_thread_is_still_a_target()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Click(T(3));
        workspace.Focus.NotifyFocused(FocusRegion.Reading, null);
        workspace.Remove(RemovalReason.OtherSource, 3);
        workspace.SetFocusedMessage(new MessageId(31));

        Assert.Equal(new MessageTarget(T(3), new MessageId(31)), workspace.TargetMessage);
        Assert.Null(workspace.TargetThread);
    }

    [Fact]
    public void A_folder_is_the_current_folder_when_the_last_content_region_is_navigation()
    {
        WorkspaceContext workspace = Loaded(5, Projects);

        Assert.Null(workspace.TargetFolder);

        workspace.Focus.NotifyFocused(FocusRegion.Navigation, null);
        Assert.Equal(new FolderId(107), workspace.TargetFolder);

        workspace.NavigateTo(new MailboxView(MailboxViewKind.Starred));
        Assert.Null(workspace.TargetFolder);
    }
}
