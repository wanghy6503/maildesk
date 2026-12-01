using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Workspace;

/// <summary>建立已載入項目的工作脈絡與識別碼的簡寫。</summary>
internal static class WorkspaceTesting
{
    public static readonly MailboxView Inbox = new(MailboxViewKind.UnifiedInbox);

    public static ThreadId T(long id) => new(id);

    public static List<ThreadId> Ids(params long[] ids) => [.. ids.Select(id => new ThreadId(id))];

    /// <summary>目前檢視已載入 1 到 <paramref name="count"/> 號討論串的工作脈絡。</summary>
    public static WorkspaceContext Loaded(int count, MailboxView? view = null)
    {
        var workspace = new WorkspaceContext(view ?? Inbox);
        workspace.SetItems(Ids([.. Enumerable.Range(1, count).Select(i => (long)i)]), []);
        return workspace;
    }

    public static void Remove(this WorkspaceContext workspace, RemovalReason reason, params long[] ids)
    {
        HashSet<ThreadId> gone = [.. ids.Select(id => new ThreadId(id))];
        workspace.SetItems(
            [.. workspace.Items.Where(id => !gone.Contains(id))],
            [.. gone.Select(id => new ThreadRemoval(id, reason))]);
    }

    /// <summary>記錄工作脈絡要求的焦點移動，並像外殼一樣在移動後回報。</summary>
    public static List<FocusTarget> FollowFocus(this WorkspaceContext workspace)
    {
        var requests = new List<FocusTarget>();
        workspace.Focus.FocusRequested += (_, target) =>
        {
            requests.Add(target);
            workspace.Focus.NotifyFocused(target.Region, target.Element);
        };
        return requests;
    }
}
