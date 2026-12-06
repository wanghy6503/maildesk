using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Ai.Proposals;

/// <summary>
/// 外部代理（MCP）的提案到達時，在通知列說明「外部代理「名稱」提出 N 項待確認的動作」並提供「開啟提案清單」。
/// 每個來源（MCP 工作階段）一則通知：同一個來源的新提案更新同一則（N 是它目前待確認的數目），不重複堆疊；
/// 它的提案都處理完（採用、拒絕或過期）時移除。助手的提案在對話中就地確認，不發布通知。
/// </summary>
/// <remarks>
/// 提案的事件在寫入的執行緒上引發，這裡先轉到建立時指定的同步內容再處理；使用者關閉過的通知在同一個來源再有新的提案時重新出現。
/// </remarks>
public sealed class AiProposalNotice : IDisposable
{
    /// <summary>通知識別碼的前置字串，後面接 MCP 工作階段的識別。</summary>
    public const string NotificationIdPrefix = "ai.proposals.mcp.";

    private readonly IAiProposalStore _store;
    private readonly NotificationBarService _notifications;
    private readonly SynchronizationContext _ui;
    private readonly Func<Task> _openList;
    private readonly Action<Exception> _onFailure;
    private readonly HashSet<string> _published = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <param name="store">提案的保存；訂閱新的提案與狀態的改變。</param>
    /// <param name="notifications">內容區頂端的通知列。</param>
    /// <param name="uiContext">介面執行緒的同步內容。</param>
    /// <param name="openList">開啟提案清單視窗。</param>
    /// <param name="onFailure">讀取提案或開啟清單時非預期的例外（已在介面執行緒上）。</param>
    public AiProposalNotice(IAiProposalStore store, NotificationBarService notifications, SynchronizationContext uiContext, Func<Task> openList, Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(uiContext);
        ArgumentNullException.ThrowIfNull(openList);
        ArgumentNullException.ThrowIfNull(onFailure);
        _store = store;
        _notifications = notifications;
        _ui = uiContext;
        _openList = openList;
        _onFailure = onFailure;
        _store.Submitted += OnSubmitted;
        _store.Changed += OnChanged;
    }

    /// <summary>最近一次重新整理的工作；供呼叫端等待，這個工作本身不會失敗。</summary>
    public Task Current { get; private set; } = Task.CompletedTask;

    /// <summary>一個 MCP 工作階段的通知識別碼。</summary>
    public static string NotificationId(string sessionId) => NotificationIdPrefix + sessionId;

    /// <summary>依目前待確認的提案重新發布或移除通知（例如啟動時，把上次留下的外部代理提案告訴使用者）。只能在介面執行緒上呼叫。</summary>
    public Task RefreshAsync() => Current = RefreshAsync(arrivedFrom: null);

    public void Dispose()
    {
        _disposed = true;
        _store.Submitted -= OnSubmitted;
        _store.Changed -= OnChanged;
    }

    private void OnSubmitted(object? sender, AiProposalSubmittedEventArgs e)
    {
        if (e.Proposal.Origin.Client == AiClientKind.Mcp)
        {
            string session = e.Proposal.Origin.SessionId;
            _ui.Post(_ => Current = RefreshAsync(session), null);
        }
    }

    private void OnChanged(object? sender, AiProposalsChangedEventArgs e) => _ui.Post(_ => Current = RefreshAsync(arrivedFrom: null), null);

    /// <param name="arrivedFrom">剛有新提案的來源；它的通知即使被使用者關閉過也重新出現。</param>
    private async Task RefreshAsync(string? arrivedFrom)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            IReadOnlyList<AiProposal> open = await _store.ListOpenAsync(CancellationToken.None);
            if (_disposed)
            {
                return;
            }

            var current = new HashSet<string>(StringComparer.Ordinal);
            foreach (IGrouping<string, AiProposal> source in open.Where(p => p.Origin.Client == AiClientKind.Mcp && !p.IsApplying).GroupBy(p => p.Origin.SessionId))
            {
                current.Add(source.Key);
                AiProposal latest = source.MaxBy(p => p.CreatedAt)!;
                _notifications.Publish(new Notification(
                    NotificationId(source.Key),
                    NotificationSeverity.Info,
                    AiProposalStrings.Format("Notice.Title", AiProposalText.DisplayName(latest.Origin), source.Count()),
                    AiProposalStrings.Get("Notice.Message"))
                {
                    Actions = [new FeedbackAction(AiProposalStrings.Get("Notice.Open"), _openList, _onFailure)],
                    ShowAgainAfterDismissed = source.Key == arrivedFrom,
                });
            }

            foreach (string session in _published.Where(session => !current.Contains(session)).ToList())
            {
                _notifications.Remove(NotificationId(session));
            }

            _published.Clear();
            _published.UnionWith(current);
        }
#pragma warning disable CA1031 // 重新整理失敗不得成為未觀察的例外；交給呼叫端記錄，通知維持原狀
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _onFailure(exception);
        }
    }
}
