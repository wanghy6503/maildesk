using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using static MailDesk.Core.Tests.Operations.MailActionFacts;

namespace MailDesk.Core.Tests.Operations;

/// <summary>
/// 動作實際執行的動作：介面以它說明結果，例如收件匣的「從這個檢視移除」回報「已封存」、
/// 拖到垃圾桶回報「已刪除」，而不是使用者按下的那個命令。
/// </summary>
public sealed class MailActionResolutionTests
{
    public static TheoryData<string, MailActionKind> RemoveFromViewRows => new()
    {
        { "unified inbox", MailActionKind.Archive },
        { "folder", MailActionKind.Archive },
        { "archive folder", MailActionKind.Delete },
        { "starred", MailActionKind.Unstar },
        { "all mail view", MailActionKind.Delete },
        { "search", MailActionKind.Archive },
        { "gmail label", MailActionKind.RemoveLabel },
        { "gmail all mail", MailActionKind.Delete },
    };

    [Theory]
    [MemberData(nameof(RemoveFromViewRows))]
    public void Removing_from_a_view_resolves_to_the_action_the_view_defines(string view, MailActionKind expected)
    {
        (MailboxView mailboxView, AccountFacts account) = view switch
        {
            "unified inbox" => (UnifiedInbox, FolderAccount()),
            "folder" => (FolderView(Work), FolderAccount()),
            "archive folder" => (FolderView(Archive), FolderAccount()),
            "starred" => (StarredView, FolderAccount()),
            "all mail view" => (AllMailView, FolderAccount()),
            "search" => (SearchResults, FolderAccount()),
            "gmail label" => (LabelView(News), LabelAccount()),
            "gmail all mail" => (AllMailFolderView, LabelAccount()),
            _ => throw new ArgumentOutOfRangeException(nameof(view)),
        };

        Assert.Equal(expected, MailActionPlanner.ResolveKind(new MailAction(MailActionKind.RemoveFromView), mailboxView, account));
    }

    [Fact]
    public void Removing_from_a_view_that_defines_no_removal_resolves_to_nothing()
    {
        Assert.Null(MailActionPlanner.ResolveKind(new MailAction(MailActionKind.RemoveFromView), SentView, FolderAccount()));
        Assert.Null(MailActionPlanner.ResolveKind(new MailAction(MailActionKind.RemoveFromView), FolderView(Trash), FolderAccount()));
    }

    [Fact]
    public void Deleting_in_the_trash_view_resolves_to_deleting_for_good()
    {
        Assert.Equal(
            MailActionKind.DeletePermanently,
            MailActionPlanner.ResolveKind(new MailAction(MailActionKind.Delete), FolderView(Trash), FolderAccount()));
        Assert.Equal(
            MailActionKind.Delete,
            MailActionPlanner.ResolveKind(new MailAction(MailActionKind.Delete), UnifiedInbox, FolderAccount()));
    }

    [Fact]
    public void A_drop_resolves_to_the_action_its_target_performs()
    {
        Assert.Equal(MailActionKind.Delete, MailActionPlanner.ResolveKind(new MailAction(MailActionKind.DropOn, Trash), UnifiedInbox, FolderAccount()));
        Assert.Equal(MailActionKind.MarkJunk, MailActionPlanner.ResolveKind(new MailAction(MailActionKind.DropOn, Junk), UnifiedInbox, FolderAccount()));
        Assert.Equal(MailActionKind.MoveToFolder, MailActionPlanner.ResolveKind(new MailAction(MailActionKind.DropOn, Work), UnifiedInbox, FolderAccount()));
        Assert.Equal(MailActionKind.MoveToLabel, MailActionPlanner.ResolveKind(new MailAction(MailActionKind.DropOn, GmailInbox), AllMailView, LabelAccount()));
    }

    [Fact]
    public void A_view_or_drop_target_of_another_account_resolves_to_nothing()
    {
        Assert.Null(MailActionPlanner.ResolveKind(new MailAction(MailActionKind.RemoveFromView), LabelView(News), FolderAccount()));
        Assert.Null(MailActionPlanner.ResolveKind(new MailAction(MailActionKind.DropOn, Work), UnifiedInbox, LabelAccount()));
    }

    [Fact]
    public void Other_actions_resolve_to_themselves()
    {
        Assert.Equal(MailActionKind.Archive, MailActionPlanner.ResolveKind(new MailAction(MailActionKind.Archive), UnifiedInbox, LabelAccount()));
        Assert.Equal(MailActionKind.MarkRead, MailActionPlanner.ResolveKind(new MailAction(MailActionKind.MarkRead), StarredView, FolderAccount()));
    }
}
