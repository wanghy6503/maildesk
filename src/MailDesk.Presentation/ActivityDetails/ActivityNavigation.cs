using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.ActivityDetails;

/// <summary>
/// 活動明細的「顯示郵件」：切到指定的檢視，等第一批載入完成之後選取其中找得到的討論串，並把焦點移到清單。
/// </summary>
/// <remarks>
/// 呼叫端傳入看得到這些討論串的檢視（活動明細傳入帳號的所有郵件；討論串全都只在同一個垃圾桶或垃圾郵件資料夾時是那個資料夾）。
/// 那裡仍然找不到的討論串（已經永久刪除、與其他討論串不在同一處，或在第一批之後才會載入）不選取，其餘的照常選取；
/// 一個都找不到時只切換檢視。
/// 只能在介面執行緒上呼叫。
/// </remarks>
public sealed class ActivityNavigation
{
    private readonly WorkspaceContext _workspace;
    private readonly ThreadListViewModel _list;

    /// <param name="workspace">工作脈絡；檢視與選取都在它上面。</param>
    /// <param name="list">討論串清單；切換檢視之後要等它載入第一批項目。</param>
    public ActivityNavigation(WorkspaceContext workspace, ThreadListViewModel list)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(list);
        _workspace = workspace;
        _list = list;
    }

    /// <summary>切到檢視、選取這些討論串中已載入的，並把焦點移到清單。</summary>
    public async Task ShowAsync(MailboxView view, IReadOnlyList<ThreadId> threads, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(threads);
        _workspace.NavigateTo(view);
        await _list.CurrentLoad.WaitAsync(cancellationToken);

        ThreadId[] found = [.. threads.Where(thread => _workspace.Items.Contains(thread))];
        if (found.Length == 0)
        {
            return;
        }

        _workspace.Click(found[0]);
        foreach (ThreadId thread in found.Skip(1))
        {
            _workspace.Toggle(thread);
        }

        _workspace.Focus.MoveTo(FocusRegion.List);
    }
}
