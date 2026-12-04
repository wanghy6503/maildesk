using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Operations;

/// <summary>
/// 郵件操作與復原在帳號狀態與作用對象之外的可用性：工作脈絡把 <see cref="ICommandContext.FindUnavailableReason"/>
/// 轉給它，命令列、選單、快速動作與命令面板因此得到同一個原因。
/// </summary>
/// <remarks>
/// 只看目前的檢視與作用對象所屬的帳號；需要讀取郵件才知道的條件（是否已讀、是否在收件匣、
/// 帳號有沒有封存資料夾）不影響可用性，執行之後才以略過的原因回報。
/// 只能在介面執行緒上建立與呼叫。
/// </remarks>
public sealed class MailCommandAvailability : IDisposable
{
    private readonly IMailOperationFacts _facts;
    private readonly WorkspaceContext _workspace;
    private readonly IUndoHistory? _undo;
    private readonly SynchronizationContext _ui;
    private readonly StringTable _text = StringTable.For<CommandStrings>();

    /// <param name="facts">作用對象所屬帳號的事實。</param>
    /// <param name="workspace">工作脈絡；可用性依它目前的檢視。</param>
    /// <param name="undo">
    /// 復原堆疊；<c>edit.undo</c> 依它決定可用性。沒有操作日誌時（以範例資料啟動）傳 <see langword="null"/>，
    /// 這時 <c>edit.undo</c> 一律不可用。
    /// </param>
    /// <param name="uiContext">復原堆疊的變更要轉送到的同步內容，通常是介面執行緒的同步內容。</param>
    public MailCommandAvailability(
        IMailOperationFacts facts,
        WorkspaceContext workspace,
        IUndoHistory? undo,
        SynchronizationContext uiContext)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(uiContext);
        _facts = facts;
        _workspace = workspace;
        _undo = undo;
        _ui = uiContext;
        if (_undo is not null)
        {
            _undo.Changed += OnUndoChanged;
        }
    }

    /// <summary>命令的可用性可能已經改變，介面要重新取得它；一律在介面執行緒上引發。</summary>
    public event EventHandler? Changed;

    /// <summary><see cref="MailActionUnavailableReason"/> 的每個值在資源檔中的索引鍵。</summary>
    public static string ReasonKey(MailActionUnavailableReason reason) => "Unavailable." + reason;

    /// <summary>命令此刻的額外不可用原因；可用或不是這一組命令時為 <see langword="null"/>。</summary>
    /// <remarks>
    /// 作用對象所屬的帳號都不能操作（已停用）時，原因是帳號的狀態，先於檢視的條件：
    /// 選取同一批郵件時換到哪個檢視都不會讓命令變得可用。
    /// </remarks>
    public string? FindUnavailableReason(string commandId, CommandTarget? target)
    {
        if (commandId == CommandIds.Undo)
        {
            return _undo?.CanUndo == true ? null : _text["Unavailable.NothingToUndo"];
        }

        if (MailCommandActions.Of(commandId) is not { } kind || target is null)
        {
            return null;
        }

        IReadOnlyList<ThreadId> threads = MailCommandActions.ThreadsOf(target);
        IReadOnlyDictionary<AccountId, AccountFacts> accounts = _facts.AccountsOf(threads);
        if (accounts.Count > 0 && !accounts.Values.Any(account => account.CanOperate))
        {
            return _text["Unavailable.AccountsDisabled"];
        }

        return MailActionAvailability.Evaluate(kind, _workspace.CurrentView, accounts) is { } reason
            ? _text[ReasonKey(reason)]
            : null;
    }

    /// <summary>
    /// 目前的檢視相對於它所屬帳號的位置，例如右鍵選單在垃圾郵件的檢視中放「不是垃圾郵件」；
    /// 資料夾或標籤的檢視所屬的帳號已不存在時為 <see langword="null"/>。
    /// </summary>
    public MailViewPlacement? CurrentPlacement()
    {
        MailboxView view = _workspace.CurrentView;
        AccountFacts? owner = view.Account is { } account ? _facts.Account(account) : null;
        return MailViewPlacements.Of(view, owner);
    }

    public void Dispose()
    {
        if (_undo is not null)
        {
            _undo.Changed -= OnUndoChanged;
        }
    }

    // 復原堆疊可能在任何執行緒上改變；介面的可用性要在介面執行緒上重新取得
    private void OnUndoChanged(object? sender, EventArgs e) =>
        _ui.Post(_ => Changed?.Invoke(this, EventArgs.Empty), null);
}
