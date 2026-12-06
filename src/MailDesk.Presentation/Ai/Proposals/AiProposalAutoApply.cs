using MailDesk.Core.Ai.Proposals;

namespace MailDesk.Presentation.Ai.Proposals;

/// <summary>
/// 「在本次對話內記住」的自動採用：新的提案落在記住的範圍內（同一個用戶端、對話、帳號與種類的整理類）時，
/// 以原本的參數交給 <see cref="AiProposalExecutor"/> 採用；其他提案一律留給使用者確認。
/// </summary>
/// <remarks>
/// 提案的事件在寫入的執行緒上引發，這裡先轉到建立時指定的同步內容（介面執行緒）再執行。
/// 這是除了使用者的確認之外唯一呼叫執行者的地方。
/// </remarks>
public sealed class AiProposalAutoApply : IDisposable
{
    private readonly IAiProposalStore _store;
    private readonly AiProposalExecutor _executor;
    private readonly SynchronizationContext _ui;
    private readonly Action<Exception> _onFailure;
    private bool _disposed;

    /// <param name="store">提案的保存；訂閱新的提案。</param>
    /// <param name="executor">執行者。</param>
    /// <param name="uiContext">介面執行緒的同步內容。</param>
    /// <param name="onFailure">非預期的例外（記錄用）。</param>
    public AiProposalAutoApply(IAiProposalStore store, AiProposalExecutor executor, SynchronizationContext uiContext, Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(executor);
        ArgumentNullException.ThrowIfNull(uiContext);
        ArgumentNullException.ThrowIfNull(onFailure);
        _store = store;
        _executor = executor;
        _ui = uiContext;
        _onFailure = onFailure;
        _store.Submitted += OnSubmitted;
    }

    /// <summary>最近一次自動採用的工作；供測試等待，這個工作本身不會失敗。</summary>
    public Task Current { get; private set; } = Task.CompletedTask;

    public void Dispose()
    {
        _disposed = true;
        _store.Submitted -= OnSubmitted;
    }

    private void OnSubmitted(object? sender, AiProposalSubmittedEventArgs e) => _ui.Post(_ => Current = ApplyAsync(e.Proposal), null);

    private async Task ApplyAsync(AiProposal proposal)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await _executor.ApplyRememberedAsync(proposal, CancellationToken.None).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // 自動採用的失敗不得成為未觀察的例外；提案仍可以在清單中處理
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _onFailure(exception);
        }
    }
}
