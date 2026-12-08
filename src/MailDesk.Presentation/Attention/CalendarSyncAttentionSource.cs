using System.Globalization;
using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Accounts;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Attention;

/// <summary>
/// 行事曆同步的需要處理：需要重新登入、不會因重試而改善的錯誤，或連續失敗超過重試上限的帳號，各一個項目
/// （「行事曆無法同步」與原因；動作是「立即同步」，需要重新登入時是開啟帳號設定）。行事曆寫入的需要處理不在這裡。
/// </summary>
/// <remarks>只能在介面執行緒上使用；同步的通知會轉到建立時的同步內容。</remarks>
public sealed class CalendarSyncAttentionSource : IDisposable
{
    /// <summary>登記項目的來源名稱。</summary>
    public const string Source = "calendarSync";

    /// <summary>帳號的行事曆無法同步；實體是帳號識別碼。</summary>
    public const string SyncKind = "calendar.sync";

    private readonly AttentionService _attention;
    private readonly ICalendarSync _sync;
    private readonly IMailboxDirectory _directory;
    private readonly Action<AccountId> _openAccountSettings;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext _ui;
    private readonly Action<Exception> _onFailure;
    private readonly Dictionary<AccountId, (string Problem, DateTimeOffset Since)> _since = [];
    private Dictionary<AccountId, string> _names = [];
    private bool _started;
    private bool _disposed;

    /// <param name="attention">登記項目的地方。</param>
    /// <param name="sync">行事曆的同步。</param>
    /// <param name="directory">帳號的名稱。</param>
    /// <param name="openAccountSettings">開啟帳號設定（需要重新登入時）。</param>
    /// <param name="time">項目的發生時間。</param>
    /// <param name="ui">介面執行緒的同步內容。</param>
    /// <param name="onFailure">讀取帳號清單失敗時呼叫（已在介面執行緒上）。</param>
    public CalendarSyncAttentionSource(
        AttentionService attention,
        ICalendarSync sync,
        IMailboxDirectory directory,
        Action<AccountId> openAccountSettings,
        TimeProvider time,
        SynchronizationContext ui,
        Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(attention);
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(openAccountSettings);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(onFailure);
        _attention = attention;
        _sync = sync;
        _directory = directory;
        _openAccountSettings = openAccountSettings;
        _time = time;
        _ui = ui;
        _onFailure = onFailure;
    }

    /// <summary>最近一次讀取帳號清單；供呼叫端等待，這個工作本身不會失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>開始追蹤同步狀態與帳號的名稱。只呼叫一次。</summary>
    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;
        _sync.StatusChanged += OnStatusChanged;
        _directory.Changed += OnDirectoryChanged;
        LoadNames();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _sync.StatusChanged -= OnStatusChanged;
        _directory.Changed -= OnDirectoryChanged;
        _attention.Withdraw(Source);
    }

    private void OnStatusChanged(object? sender, EventArgs e) => _ui.Post(_ => { if (!_disposed) { Publish(); } }, null);

    private void OnDirectoryChanged(object? sender, EventArgs e) => _ui.Post(_ => LoadNames(), null);

    private void LoadNames()
    {
        if (!_disposed)
        {
            CurrentLoad = LoadNamesAsync();
        }
    }

    private async Task LoadNamesAsync()
    {
        try
        {
            MailboxDirectory directory = await _directory.GetAsync(CancellationToken.None);
            if (_disposed)
            {
                return;
            }

            _names = directory.Accounts.Select(entry => entry.Account)
                .ToDictionary(account => account.Id, account => string.IsNullOrWhiteSpace(account.Name) ? account.Address : account.Name);
            Publish();
        }
#pragma warning disable CA1031 // 讀不到帳號清單時維持原本的項目；交給呼叫端記錄
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _onFailure(exception);
        }
    }

    private void Publish()
    {
        DateTimeOffset now = _time.GetUtcNow();
        List<AttentionItem> items = [];
        HashSet<AccountId> current = [];
        foreach (CalendarSyncStatus status in _sync.GetStatuses().Where(status => status.NeedsAttention))
        {
            AccountId account = status.Account;
            bool signIn = status.State == CalendarSyncState.NeedsSignIn;
            string problem = signIn ? nameof(CalendarSyncState.NeedsSignIn) : status.Error?.Reason.ToString() ?? status.State.ToString();
            if (!_since.TryGetValue(account, out var known) || known.Problem != problem)
            {
                known = (problem, now);
                _since[account] = known;
            }

            current.Add(account);
            string reason = status.Error is { } error ? AccountWizardText.ErrorReason(error.Reason) : AttentionStrings.Get("CalendarSync.UnknownReason");
            items.Add(new AttentionItem(
                SyncKind,
                account.Value.ToString(CultureInfo.InvariantCulture),
                _names.GetValueOrDefault(account) ?? AttentionStrings.Get("Account.Unknown"),
                signIn ? AttentionStrings.Get("CalendarSync.NeedsSignIn") : AttentionStrings.Format("CalendarSync.Failed", reason),
                known.Since,
                AttentionSeverity.Error,
                AttentionPriority.Normal,
                signIn
                    ? AttentionAction.Of(AttentionStrings.Get("ContactSync.OpenSettings"), () => _openAccountSettings(account))
                    : AttentionAction.Of(AttentionStrings.Get("ContactSync.SyncNow"), () => _sync.SyncNow(account))));
        }

        foreach (AccountId resolved in _since.Keys.Where(account => !current.Contains(account)).ToList())
        {
            _since.Remove(resolved);
        }

        _attention.Replace(Source, items);
    }
}
