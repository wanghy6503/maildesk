using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Operations;

/// <summary>一個動作在本機完成之後的結果，讓清單與其他介面跟著調整。</summary>
/// <param name="Action">實際執行的動作；帳號之間解析不一致時是請求的動作。</param>
/// <param name="Source">批次的來源。</param>
/// <param name="Threads">請求的作用對象，依清單順序。</param>
/// <param name="Outcome">結果。</param>
public sealed record MailOperationCompleted(
    MailActionKind Action,
    OperationSource Source,
    IReadOnlyList<ThreadId> Threads,
    OperationOutcome Outcome);

/// <summary>
/// 介面執行郵件操作的一個入口：需要確認的先確認，完成之後加入復原堆疊並以短暫通知回報。
/// 命令、快速動作、右鍵選單、拖放與選擇器都經過它，回饋才會一致。
/// </summary>
/// <remarks>
/// <para>
/// 日誌與投影寫入之後 <see cref="IMailOperations.PerformAsync"/> 才完成，所以清單與資料夾窗格
/// 在通知出現時已經能讀到結果，介面不需要自己先把列移除。
/// </para>
/// <para>只能在介面執行緒上呼叫。寫入失敗時例外交給建立時指定的失敗處理，不會被吞掉。</para>
/// </remarks>
public sealed class MailOperationService
{
    private readonly IMailOperations _operations;
    private readonly IUndoHistory _undo;
    private readonly IMailOperationFacts _facts;
    private readonly WorkspaceContext _workspace;
    private readonly ToastService _toasts;
    private readonly ConfirmationService _confirmations;
    private readonly Action<Exception> _onFailure;
    private readonly StringTable _text = StringTable.For<MailOperationStrings>();

    /// <param name="operations">郵件操作的入口。</param>
    /// <param name="undo">復原堆疊。</param>
    /// <param name="facts">作用對象所屬帳號的事實；永久刪除的確認依它判斷動作會變成什麼。</param>
    /// <param name="workspace">工作脈絡；動作在它目前的檢視上執行。</param>
    /// <param name="toasts">短暫通知。</param>
    /// <param name="confirmations">確認對話框。</param>
    /// <param name="onFailure">寫入或復原失敗時呼叫；通知不是錯誤的唯一入口，由呼叫端決定怎麼回報。</param>
    public MailOperationService(
        IMailOperations operations,
        IUndoHistory undo,
        IMailOperationFacts facts,
        WorkspaceContext workspace,
        ToastService toasts,
        ConfirmationService confirmations,
        Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(undo);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(confirmations);
        ArgumentNullException.ThrowIfNull(onFailure);
        _operations = operations;
        _undo = undo;
        _facts = facts;
        _workspace = workspace;
        _toasts = toasts;
        _confirmations = confirmations;
        _onFailure = onFailure;
    }

    /// <summary>一個動作在本機完成之後引發，不論來源；沒有產生任何操作時也引發。</summary>
    public event EventHandler<MailOperationCompleted>? Completed;

    /// <summary>
    /// 執行使用者的一個動作。結果是永久刪除時先確認，取消就什麼都不做；
    /// 完成之後加入復原堆疊，並以短暫通知說明處理的數量、實際的動作與略過的原因。
    /// </summary>
    /// <param name="action">動作。</param>
    /// <param name="threads">作用對象，依清單順序；是空的時不做任何事。</param>
    /// <param name="cancellationToken">寫入開始之前取消時不寫入。</param>
    /// <returns>結果；作用對象是空的或使用者取消確認時為 <see langword="null"/>。</returns>
    public async Task<OperationOutcome?> RunAsync(MailAction action, IReadOnlyList<ThreadId> threads, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(threads);
        if (threads.Count == 0)
        {
            return null;
        }

        if (DeletesPermanently(action, threads) && !await ConfirmPermanentDeleteAsync(action, threads.Count))
        {
            return null;
        }

        OperationOutcome outcome = await _operations.PerformAsync(action, _workspace.CurrentView, threads, OperationSource.User, cancellationToken);
        UndoEntry? entry = _undo.Push(action.Kind, outcome);
        Show(MailOperationText.Completed(action.Kind, outcome), entry?.Batch);
        Raise(action.Kind, OperationSource.User, threads, outcome);
        return outcome;
    }

    /// <summary>
    /// 自動標已讀：來源是自動，不加入復原堆疊，也不顯示通知（使用者沒有要求這個動作）。
    /// </summary>
    public async Task AutoMarkReadAsync(ThreadId thread, CancellationToken cancellationToken)
    {
        var action = new MailAction(MailActionKind.MarkRead);
        OperationOutcome outcome = await _operations.PerformAsync(
            action,
            _workspace.CurrentView,
            [thread],
            OperationSource.Automatic,
            cancellationToken);
        Raise(action.Kind, OperationSource.Automatic, [thread], outcome);
    }

    /// <summary>復原堆疊最上面的項目（<c>edit.undo</c>）；堆疊是空的時只說明沒有可以復原的操作。</summary>
    public Task UndoLatestAsync(CancellationToken cancellationToken) =>
        ShowUndoAsync(_undo.UndoLatestAsync(cancellationToken));

    /// <summary>復原指定的批次（短暫通知的「復原」按鈕）；項目已不在堆疊中時只說明沒有可以復原的操作。</summary>
    public Task UndoAsync(long batch, CancellationToken cancellationToken) =>
        ShowUndoAsync(_undo.UndoAsync(batch, cancellationToken));

    private async Task ShowUndoAsync(ValueTask<UndoOutcome?> undoing)
    {
        UndoOutcome? outcome = await undoing;
        Show(outcome is null ? MailOperationText.NothingToUndo() : MailOperationText.Undone(outcome), batch: null);
    }

    private void Show(string message, long? batch)
    {
        FeedbackAction? undo = batch is { } value
            ? new FeedbackAction(_text["Undo"], () => UndoAsync(value, CancellationToken.None), _onFailure)
            : null;
        _toasts.Show(new Toast(message, undo));
    }

    private void Raise(MailActionKind requested, OperationSource source, IReadOnlyList<ThreadId> threads, OperationOutcome outcome) =>
        Completed?.Invoke(this, new MailOperationCompleted(outcome.Action ?? requested, source, threads, outcome));

    /// <summary>作用對象中有任何一個帳號的這個動作會變成永久刪除（垃圾桶檢視中的刪除也算）。</summary>
    private bool DeletesPermanently(MailAction action, IReadOnlyList<ThreadId> threads) =>
        action.Kind == MailActionKind.DeletePermanently
        || _facts.AccountsOf(threads).Values.Any(account =>
            MailActionPlanner.ResolveKind(action, _workspace.CurrentView, account) == MailActionKind.DeletePermanently);

    /// <summary>
    /// 作用在整個討論串時，執行之前還不知道會刪掉幾封郵件，所以按鈕文字說的是討論串數；
    /// 逐封的刪除只刪那一封，按鈕直接說明。
    /// </summary>
    private async Task<bool> ConfirmPermanentDeleteAsync(MailAction action, int threads)
    {
        ConfirmationResult result = await _confirmations.ConfirmAsync(new ConfirmationRequest(
            _text["Confirm.DeleteTitle"],
            _text["Confirm.DeleteMessage"],
            action.Message is null ? _text.Format("Confirm.DeletePrimary", threads) : _text["Confirm.DeleteOnePrimary"])
        {
            IsDestructive = true,
        });
        return result.Choice == ConfirmationChoice.Primary;
    }
}
