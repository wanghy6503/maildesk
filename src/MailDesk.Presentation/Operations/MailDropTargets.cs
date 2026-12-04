using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Operations;

/// <summary>
/// 把討論串拖到資料夾窗格的項目上：游標顯示會執行的動作，放開時送出對應的操作。
/// </summary>
/// <remarks>
/// 只有屬於目標帳號的討論串被處理，其他的由策略略過（原因是屬於其他帳號）；
/// 都不屬於目標帳號時目標不接受。寄件備份、草稿、跨帳號的檢視與目前的檢視都不接受，
/// 星號檢視例外，它接受並加上星號。從草稿的檢視拖曳不接受任何目標。
/// 只能在介面執行緒上呼叫。
/// </remarks>
public sealed class MailDropTargets
{
    private readonly IMailOperationFacts _facts;
    private readonly WorkspaceContext _workspace;
    private readonly MailCommandBindings _bindings;

    /// <param name="facts">拖曳的討論串所屬帳號的事實。</param>
    /// <param name="workspace">工作脈絡；目前的檢視不接受拖放，草稿的檢視不能拖出任何東西。</param>
    /// <param name="bindings">執行拖放產生的動作。</param>
    public MailDropTargets(IMailOperationFacts facts, WorkspaceContext workspace, MailCommandBindings bindings)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(bindings);
        _facts = facts;
        _workspace = workspace;
        _bindings = bindings;
    }

    /// <summary>
    /// 放到這個項目上會執行的動作，供拖曳中的游標顯示；不接受時為 <see langword="null"/>。
    /// </summary>
    /// <param name="dragged">拖曳的討論串，依清單順序。</param>
    /// <param name="destination">資料夾窗格中游標所在的項目。</param>
    public MailActionKind? ActionFor(IReadOnlyList<ThreadId> dragged, NavigationItemViewModel destination)
    {
        ArgumentNullException.ThrowIfNull(dragged);
        ArgumentNullException.ThrowIfNull(destination);
        if (dragged.Count == 0 || destination.IsCurrent || DraggingFromDrafts())
        {
            return null;
        }

        if (destination is not FolderNodeViewModel node)
        {
            // 跨帳號的檢視只有星號接受拖放；它不是集合，所以直接送出加上星號
            return destination.View.Kind == MailboxViewKind.Starred ? MailActionKind.Star : null;
        }

        AccountId account = node.View.Account!.Value;
        if (!dragged.Any(thread => _facts.AccountOf(thread) == account)
            || _facts.Account(account) is not { } facts
            || facts.Find(node.Id) is not { } collection)
        {
            return null;
        }

        return MailActionAvailability.DropAction(collection, facts.UsesLabels);
    }

    /// <summary>
    /// 拖曳中游標旁的說明：放到這個項目上會執行的動作；搬移類的動作加上目的地的名稱。不接受時為 <see langword="null"/>。
    /// </summary>
    public string? HintFor(IReadOnlyList<ThreadId> dragged, NavigationItemViewModel destination)
    {
        if (ActionFor(dragged, destination) is not { } kind)
        {
            return null;
        }

        string action = MailOperationText.ActionName(kind);
        return kind is MailActionKind.MoveToFolder or MailActionKind.MoveToLabel
            ? StringTable.For<MailOperationStrings>().Format("Drop.Hint", action, destination.Name)
            : action;
    }

    /// <summary>放開拖曳；目標不接受時不做任何事。</summary>
    public void Drop(IReadOnlyList<ThreadId> dragged, NavigationItemViewModel destination)
    {
        if (ActionFor(dragged, destination) is null)
        {
            return;
        }

        MailAction action = destination is FolderNodeViewModel node
            ? new MailAction(MailActionKind.DropOn, node.Id)
            : new MailAction(MailActionKind.Star);
        _bindings.Run(action, dragged);
    }

    /// <summary>草稿不隨討論串搬移，所以草稿的檢視中拖曳沒有作用對象。</summary>
    private bool DraggingFromDrafts()
    {
        MailboxView view = _workspace.CurrentView;
        AccountFacts? owner = view.Account is { } account ? _facts.Account(account) : null;
        return MailViewPlacements.Of(view, owner) == MailViewPlacement.Drafts;
    }
}

/// <summary>拖曳時懸停在收合的資料夾上一段時間後展開它，讓使用者放到子資料夾中。</summary>
/// <remarks>只能在介面執行緒上呼叫；計時器的回呼會轉回建立時的同步內容。</remarks>
public sealed class DropHoverExpansion : IDisposable
{
    /// <summary>懸停多久之後展開。</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(650);

    private readonly TimeProvider _time;
    private readonly SynchronizationContext _ui;
    private FolderNodeViewModel? _hovered;
    private ITimer? _timer;

    public DropHoverExpansion(TimeProvider time, SynchronizationContext uiContext)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(uiContext);
        _time = time;
        _ui = uiContext;
    }

    /// <summary>游標移到一個項目上；離開資料夾窗格或結束拖曳時傳入 <see langword="null"/>。</summary>
    public void Hover(FolderNodeViewModel? node)
    {
        if (ReferenceEquals(_hovered, node))
        {
            return;
        }

        _hovered = node;
        _timer?.Dispose();
        _timer = null;
        if (node is { IsExpanded: false, Children.Count: > 0 })
        {
            _timer = _time.CreateTimer(_ => _ui.Post(_ => Expand(node), null), null, Delay, Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private void Expand(FolderNodeViewModel node)
    {
        if (ReferenceEquals(_hovered, node))
        {
            node.IsExpanded = true;
        }
    }
}
