using System.Globalization;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Status;

namespace MailDesk.Presentation.Attention;

/// <summary>
/// 帳號的需要處理：無法同步而需要使用者動手的帳號（需要重新設定、需要重新登入、憑證不受信任、供應者的政策、
/// 超過重試上限的錯誤）各一個項目，連線錯誤持續超過 <see cref="OfflineThreshold"/> 的帳號另一個可以略過的項目。
/// 主要的動作是帳號狀態建議的第一個動作（重新登入、檢視憑證、查看說明、重試……）。
/// </summary>
/// <remarks>
/// <para>
/// 同步服務沒有記錄離線從何時開始，所以持續時間在這裡從看到帳號離線的時刻起算（連線中與離線之間的重試算同一段），
/// 重新啟動後重新計時。離線的項目可以略過；略過的紀錄在帳號再次連上（同步中或已同步）時清除，之後再持續離線才再出現。
/// </para>
/// <para>還原後暫停的帳號不在這裡，由還原後的暫停自己的項目說明。只能在介面執行緒上使用；同步與帳號目錄的通知會轉到建立時的同步內容。</para>
/// </remarks>
public sealed class AccountAttentionSource : IDisposable
{
    /// <summary>登記項目的來源名稱。</summary>
    public const string Source = "accounts";

    /// <summary>帳號無法同步的項目種類；實體是帳號識別碼。</summary>
    public const string SyncKind = "account.sync";

    /// <summary>連線錯誤持續太久的項目種類；實體是帳號識別碼。</summary>
    public const string OfflineKind = "account.offline";

    /// <summary>離線持續超過這段時間才成為需要處理的項目。</summary>
    public static readonly TimeSpan OfflineThreshold = TimeSpan.FromMinutes(30);

    private readonly AttentionService _attention;
    private readonly IMailSyncService _sync;
    private readonly IMailboxDirectory _directory;
    private readonly Action<AccountId, AccountAction> _execute;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext _ui;
    private readonly Action<Exception> _onFailure;
    private readonly Dictionary<AccountId, AccountSyncStatus> _statuses = [];
    private readonly Dictionary<AccountId, (AccountSyncState State, string MessageKey, DateTimeOffset Since)> _states = [];
    private readonly Dictionary<AccountId, DateTimeOffset> _offlineSince = [];
    private IReadOnlyList<Account>? _accounts;
    private IDisposable? _subscription;
    private ITimer? _timer;
    private bool _started;
    private bool _disposed;

    /// <param name="attention">登記項目的地方。</param>
    /// <param name="sync">帳號的同步狀態。</param>
    /// <param name="directory">帳號的名稱與帳號清單。</param>
    /// <param name="execute">執行帳號的動作（例如 <see cref="SyncStatusViewModel.Execute"/>：重試直接呼叫同步服務，其餘以命令執行）。</param>
    /// <param name="time">離線持續的時間與項目的發生時間。</param>
    /// <param name="ui">介面執行緒的同步內容。</param>
    /// <param name="onFailure">讀取帳號清單失敗時呼叫（已在介面執行緒上）。</param>
    public AccountAttentionSource(
        AttentionService attention,
        IMailSyncService sync,
        IMailboxDirectory directory,
        Action<AccountId, AccountAction> execute,
        TimeProvider time,
        SynchronizationContext ui,
        Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(attention);
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(execute);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(onFailure);
        _attention = attention;
        _sync = sync;
        _directory = directory;
        _execute = execute;
        _time = time;
        _ui = ui;
        _onFailure = onFailure;
    }

    /// <summary>最近一次讀取帳號清單；供呼叫端等待，這個工作本身不會失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>開始追蹤帳號的狀態與帳號清單。只呼叫一次。</summary>
    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;

        // 先訂閱再讀現況：之間發布的狀態以通知補上
        _subscription = _sync.Subscribe(status => _ui.Post(_ => Apply(status), null));
        _directory.Changed += OnDirectoryChanged;
        foreach (AccountSyncStatus status in _sync.Statuses)
        {
            Track(status);
        }

        LoadAccounts();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _subscription?.Dispose();
        _directory.Changed -= OnDirectoryChanged;
        _timer?.Dispose();
        _attention.Withdraw(Source);
    }

    private void OnDirectoryChanged(object? sender, EventArgs e) => _ui.Post(_ => LoadAccounts(), null);

    private void LoadAccounts()
    {
        if (!_disposed)
        {
            CurrentLoad = LoadAccountsAsync();
        }
    }

    private async Task LoadAccountsAsync()
    {
        try
        {
            MailboxDirectory directory = await _directory.GetAsync(CancellationToken.None);
            if (_disposed)
            {
                return;
            }

            _accounts = [.. directory.Accounts.Select(entry => entry.Account).Where(account => !account.IsLocalArchive)];
            Publish();
        }
#pragma warning disable CA1031 // 讀不到帳號清單時維持原本的項目；交給呼叫端記錄
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _onFailure(exception);
        }
    }

    /// <summary>狀態改變時才重新登記；同步中的進度通知很頻繁，但不改變需要處理的項目。</summary>
    private void Apply(AccountSyncStatus status)
    {
        if (!_disposed && Track(status))
        {
            Publish();
        }
    }

    /// <summary>記下帳號的最新狀態；需要處理的項目可能因此改變時傳回真。</summary>
    private bool Track(AccountSyncStatus status)
    {
        _statuses[status.Account] = status;
        string messageKey = AccountStatusProjection.Project(status).MessageKey;
        DateTimeOffset now = _time.GetUtcNow();
        if (status.State == AccountSyncState.Offline)
        {
            _offlineSince.TryAdd(status.Account, now);
        }
        else if (status.State != AccountSyncState.Connecting)
        {
            _offlineSince.Remove(status.Account);
        }

        if (_states.TryGetValue(status.Account, out var previous) && previous.State == status.State && previous.MessageKey == messageKey)
        {
            return false;
        }

        _states[status.Account] = (status.State, messageKey, now);
        return true;
    }

    private void Publish()
    {
        if (_accounts is not { } accounts)
        {
            return;
        }

        DateTimeOffset now = _time.GetUtcNow();
        List<AttentionItem> items = [];
        List<string> unresolved = [];
        DateTimeOffset? nextDue = null;
        foreach (Account account in accounts)
        {
            string offlineKey = AttentionItem.KeyOf(OfflineKind, Entity(account.Id));
            if (!_statuses.TryGetValue(account.Id, out AccountSyncStatus? status))
            {
                // 還不知道狀態：不能當作連線已經恢復
                unresolved.Add(offlineKey);
                continue;
            }

            AccountStatusView view = AccountStatusProjection.Project(status);
            switch (status.State)
            {
                case AccountSyncState.NeedsSetup or AccountSyncState.NeedsReauthorization or AccountSyncState.NeedsAttention:
                    items.Add(Item(SyncKind, account, view, AccountStatusText.Message(view), _states[account.Id].Since, dismissState: null));
                    break;

                case AccountSyncState.Offline or AccountSyncState.Connecting when _offlineSince.TryGetValue(account.Id, out DateTimeOffset since):
                    DateTimeOffset due = since + OfflineThreshold;
                    if (status.State == AccountSyncState.Offline && now >= due)
                    {
                        string message = AttentionStrings.Format("Account.Offline", AccountStatusText.Message(view));
                        items.Add(Item(OfflineKind, account, view, message, since, dismissState: view.MessageKey));
                    }
                    else
                    {
                        unresolved.Add(offlineKey);
                        nextDue = nextDue is { } earlier && earlier < due ? earlier : due;
                    }

                    break;

                case AccountSyncState.Connecting:
                    // 啟動時的第一次連線：還不知道會不會成功
                    unresolved.Add(offlineKey);
                    break;
            }
        }

        _attention.Replace(Source, items, unresolved);
        Schedule(nextDue, now);
    }

    private AttentionItem Item(string kind, Account account, AccountStatusView view, string description, DateTimeOffset since, string? dismissState)
    {
        AccountId id = account.Id;
        AccountAction action = view.Actions.Count > 0 ? view.Actions[0] : AccountAction.Retry;
        return new AttentionItem(
            kind,
            Entity(id),
            string.IsNullOrWhiteSpace(account.Name) ? account.Address : account.Name,
            description,
            since,
            AttentionSeverity.Error,
            AttentionPriority.AccountCannotSync,
            AttentionAction.Of(AccountStatusText.Item(action).Label, () => _execute(id, action)))
        {
            DismissState = dismissState,
        };
    }

    /// <summary>為最早到達門檻的離線帳號設一個計時器；到時重新登記。</summary>
    private void Schedule(DateTimeOffset? due, DateTimeOffset now)
    {
        _timer?.Dispose();
        _timer = null;
        if (due is { } at)
        {
            TimeSpan wait = at - now;
            _timer = _time.CreateTimer(
                _ => _ui.Post(_ => { if (!_disposed) { Publish(); } }, null),
                null,
                wait < TimeSpan.Zero ? TimeSpan.Zero : wait,
                Timeout.InfiniteTimeSpan);
        }
    }

    private static string Entity(AccountId account) => account.Value.ToString(CultureInfo.InvariantCulture);
}
