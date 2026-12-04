using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Status;

/// <summary>
/// 所有帳號的同步狀態：資料夾窗格的帳號節點以 <see cref="For"/> 取得自己的狀態，狀態列的摘要
/// （同步中的工作與需要注意的連線狀態）由這裡推到 <see cref="StatusBarService"/>。
/// </summary>
/// <remarks>
/// 同步服務的通知來自背景執行緒，一律經由建構時指定的同步內容轉到介面執行緒再套用；
/// 其他成員都必須在介面執行緒上呼叫。沒有同步服務時（例如範例資料）不會有任何狀態，帳號節點也就沒有圖示。
/// </remarks>
public sealed class SyncStatusViewModel : ObservableObject, IDisposable
{
    /// <summary>狀態列上每個帳號的同步工作的識別碼前綴。</summary>
    private const string ActivityPrefix = "sync.account.";

    private readonly IMailSyncService? _sync;
    private readonly StatusBarService _statusBar;
    private readonly SynchronizationContext _uiContext;
    private readonly Dictionary<AccountId, AccountStatusViewModel> _accounts = [];
    private readonly Dictionary<AccountId, AccountStatusView> _statuses = [];
    private readonly IDisposable? _subscription;

    /// <param name="sync">同步服務；沒有帳號與同步的模式中為 <see langword="null"/>。</param>
    /// <param name="statusBar">狀態列；同步中的工作與連線警示寫入它。</param>
    /// <param name="uiContext">同步服務的通知要轉送到的同步內容，通常是介面執行緒的同步內容。</param>
    public SyncStatusViewModel(IMailSyncService? sync, StatusBarService statusBar, SynchronizationContext uiContext)
    {
        ArgumentNullException.ThrowIfNull(statusBar);
        ArgumentNullException.ThrowIfNull(uiContext);
        _sync = sync;
        _statusBar = statusBar;
        _uiContext = uiContext;
        if (sync is null)
        {
            return;
        }

        // 先訂閱再讀現況：訂閱與讀取之間發布的狀態會以通知補上，不會漏接
        _subscription = sync.Subscribe(status => _uiContext.Post(_ => Apply(status), null));
        foreach (AccountSyncStatus status in sync.Statuses)
        {
            Apply(status);
        }
    }

    /// <summary>有需要以命令執行的帳號動作時引發；參數是命令的識別字，作用的帳號是 <see cref="ActionAccount"/>。</summary>
    public event EventHandler<string>? CommandRequested;

    /// <summary>任何帳號的狀態改變後引發（已在介面執行緒上）。</summary>
    public event EventHandler? StatusChanged;

    /// <summary>最近一次要求以命令執行動作的帳號；還沒有要求過時為 <see langword="null"/>。</summary>
    public AccountId? ActionAccount { get; private set; }

    /// <summary>已知狀態的帳號數；沒有同步服務時一直是 0。</summary>
    public int KnownAccounts => _statuses.Count;

    /// <summary>取得帳號的狀態呈現模型；同一個帳號一律回傳同一個執行個體。</summary>
    public AccountStatusViewModel For(AccountId account)
    {
        if (!_accounts.TryGetValue(account, out AccountStatusViewModel? view))
        {
            view = new AccountStatusViewModel(this, account);
            view.Update(_statuses.GetValueOrDefault(account));
            _accounts[account] = view;
        }

        return view;
    }

    /// <summary>
    /// 帳號正在做第一次完整的同步：連線中或同步中，而且這次執行還沒有完成過完整的一輪。
    /// </summary>
    /// <param name="account">只看這個帳號；<see langword="null"/> 時只要有任何帳號符合就成立。</param>
    public bool IsInitialSync(AccountId? account = null) => Any(
        account,
        status => status.State is AccountSyncState.Connecting or AccountSyncState.Syncing && status.LastFullRoundCompletedAt is null);

    /// <summary>帳號離線，等待重試或網路恢復。</summary>
    /// <param name="account">只看這個帳號；<see langword="null"/> 時只要有任何帳號符合就成立。</param>
    public bool IsOffline(AccountId? account = null) => Any(account, status => status.State == AccountSyncState.Offline);

    /// <summary>執行帳號的動作：重試與立即同步直接呼叫同步服務，其餘以命令表示。</summary>
    public void Execute(AccountId account, AccountAction action)
    {
        switch (action)
        {
            case AccountAction.Retry:
                _sync?.Retry(account);
                return;
            case AccountAction.SyncNow:
                _sync?.SyncNow(account);
                return;
            default:
                ActionAccount = account;
                CommandRequested?.Invoke(this, AccountStatusText.CommandId(action)!);
                return;
        }
    }

    public void Dispose() => _subscription?.Dispose();

    private bool Any(AccountId? account, Func<AccountStatusView, bool> predicate) => account is { } id
        ? _statuses.TryGetValue(id, out AccountStatusView? status) && predicate(status)
        : _statuses.Values.Any(predicate);

    private void Apply(AccountSyncStatus status)
    {
        AccountStatusView view = AccountStatusProjection.Project(status);
        _statuses[status.Account] = view;
        if (_accounts.TryGetValue(status.Account, out AccountStatusViewModel? account))
        {
            account.Update(view);
        }

        UpdateStatusBar(view);
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 狀態列：每個同步中的帳號是一項工作，其餘狀態不是工作；離線或需要處理時另外顯示連線警示
    /// （警示在狀態列上優先於工作）。
    /// </summary>
    private void UpdateStatusBar(AccountStatusView changed)
    {
        string activityId = ActivityPrefix + changed.Account.Value.ToString(CultureInfo.InvariantCulture);
        if (changed.State == AccountSyncState.Syncing)
        {
            _statusBar.Start(new Activity(activityId, AccountStatusText.ActivityDescription(changed.Activity))
            {
                Progress = AccountStatusText.Progress(changed.Activity),
            });
        }
        else
        {
            _statusBar.Finish(activityId);
        }

        _statusBar.ConnectionAlert =
            _statuses.Values.Any(status => status.State == AccountSyncState.Offline) ? StatusStrings.Table["SummaryOffline"]
            : _statuses.Values.Any(status => AccountStatusText.Icon(status.State) == AccountStatusIcon.NeedsAttention) ? StatusStrings.Table["SummaryNeedsAttention"]
            : null;
    }
}
