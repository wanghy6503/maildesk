using System.Globalization;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Contacts;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Attention;

/// <summary>
/// 通訊錄同步的需要處理：無法同步的帳號（超過重試上限、不會自動重試的錯誤或需要重新登入）、在伺服器消失而捨棄了修改的通訊錄，
/// 以及需要處理的變更（連續版本衝突：再試一次或放棄；已在伺服器刪除：在這台電腦重新建立或放棄；被拒絕：知道了）。
/// </summary>
/// <remarks>
/// 項目只有一個主要的動作，所以有兩個選擇的變更以確認對話框讓使用者選（主要與次要的按鈕各是一個選擇）。
/// 只能在介面執行緒上使用；同步的通知會轉到建立時的同步內容。
/// </remarks>
public sealed class ContactSyncAttentionSource : IDisposable
{
    /// <summary>登記項目的來源名稱。</summary>
    public const string Source = "contactSync";

    /// <summary>帳號的通訊錄無法同步；實體是帳號識別碼。</summary>
    public const string SyncKind = "contacts.sync";

    /// <summary>在伺服器消失的通訊錄；實體是帳號識別碼。</summary>
    public const string RemovedKind = "contacts.removed";

    /// <summary>需要處理的變更；實體是變更的識別碼。</summary>
    public const string ChangeKind = "contacts.change";

    private readonly AttentionService _attention;
    private readonly IContactSync _sync;
    private readonly IMailboxDirectory _directory;
    private readonly Action<AccountId> _openAccountSettings;
    private readonly Func<ConfirmationService> _confirmations;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext _ui;
    private readonly Action<Exception> _onFailure;
    private readonly Dictionary<AccountId, (ContactSyncStatus Status, DateTimeOffset Since)> _statuses = [];
    private Dictionary<AccountId, string> _names = [];
    private IReadOnlyList<ContactChangeProblem> _problems = [];
    private IDisposable? _subscription;
    private bool _started;
    private bool _disposed;

    /// <param name="attention">登記項目的地方。</param>
    /// <param name="sync">通訊錄的同步。</param>
    /// <param name="directory">帳號的名稱。</param>
    /// <param name="openAccountSettings">開啟帳號設定（需要重新登入時）。</param>
    /// <param name="confirmations">在按下時取得確認的服務（有兩個選擇的變更）。</param>
    /// <param name="time">項目的發生時間。</param>
    /// <param name="ui">介面執行緒的同步內容。</param>
    /// <param name="onFailure">讀取或動作失敗時呼叫（已在介面執行緒上）。</param>
    public ContactSyncAttentionSource(
        AttentionService attention,
        IContactSync sync,
        IMailboxDirectory directory,
        Action<AccountId> openAccountSettings,
        Func<ConfirmationService> confirmations,
        TimeProvider time,
        SynchronizationContext ui,
        Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(attention);
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(openAccountSettings);
        ArgumentNullException.ThrowIfNull(confirmations);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(onFailure);
        _attention = attention;
        _sync = sync;
        _directory = directory;
        _openAccountSettings = openAccountSettings;
        _confirmations = confirmations;
        _time = time;
        _ui = ui;
        _onFailure = onFailure;
    }

    /// <summary>最近一次讀取；供呼叫端等待，這個工作本身不會失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>開始追蹤同步狀態、需要處理的變更與帳號的名稱。只呼叫一次。</summary>
    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;
        _subscription = _sync.Subscribe(status => _ui.Post(_ => Apply(status), null));
        _sync.ProblemsChanged += OnProblemsChanged;
        _directory.Changed += OnDirectoryChanged;
        foreach (ContactSyncStatus status in _sync.Statuses)
        {
            Track(status);
        }

        Reload();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _subscription?.Dispose();
        _sync.ProblemsChanged -= OnProblemsChanged;
        _directory.Changed -= OnDirectoryChanged;
        _attention.Withdraw(Source);
    }

    private void OnProblemsChanged(object? sender, EventArgs e) => _ui.Post(_ => Reload(), null);

    private void OnDirectoryChanged(object? sender, EventArgs e) => _ui.Post(_ => Reload(), null);

    private void Reload()
    {
        if (!_disposed)
        {
            CurrentLoad = ReloadAsync();
        }
    }

    private async Task ReloadAsync()
    {
        try
        {
            MailboxDirectory directory = await _directory.GetAsync(CancellationToken.None);
            IReadOnlyList<ContactChangeProblem> problems = await _sync.GetProblemsAsync(CancellationToken.None);
            if (_disposed)
            {
                return;
            }

            _names = directory.Accounts.Select(entry => entry.Account)
                .ToDictionary(account => account.Id, account => string.IsNullOrWhiteSpace(account.Name) ? account.Address : account.Name);
            _problems = problems;
            Publish();
        }
#pragma warning disable CA1031 // 讀不到時維持原本的項目；交給呼叫端記錄
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _onFailure(exception);
        }
    }

    private void Apply(ContactSyncStatus status)
    {
        if (!_disposed && Track(status))
        {
            Publish();
        }
    }

    /// <summary>記下帳號的最新狀態；需要處理的項目可能因此改變時傳回真。</summary>
    private bool Track(ContactSyncStatus status)
    {
        if (_statuses.TryGetValue(status.Account, out var previous)
            && Problem(previous.Status) == Problem(status) && previous.Status.RemovedAddressBooks.SequenceEqual(status.RemovedAddressBooks))
        {
            _statuses[status.Account] = (status, previous.Since);
            return false;
        }

        _statuses[status.Account] = (status, _time.GetUtcNow());
        return true;
    }

    /// <summary>帳號的同步問題的代碼；沒有問題時為 <see langword="null"/>。</summary>
    private static string? Problem(ContactSyncStatus status) =>
        status.State == ContactSyncState.NeedsSignIn ? nameof(ContactSyncState.NeedsSignIn)
        : status.NeedsAttention ? status.Failure.ToString()
        : null;

    private void Publish()
    {
        List<AttentionItem> items = [];
        foreach ((AccountId account, (ContactSyncStatus status, DateTimeOffset since)) in _statuses)
        {
            string name = _names.GetValueOrDefault(account) ?? AttentionStrings.Get("Account.Unknown");
            if (Problem(status) is not null)
            {
                bool signIn = status.State == ContactSyncState.NeedsSignIn;
                items.Add(new AttentionItem(
                    SyncKind,
                    Entity(account.Value),
                    name,
                    signIn ? AttentionStrings.Get("ContactSync.NeedsSignIn") : AttentionStrings.Format("ContactSync.Failed", ContactSyncText.Failure(status.Failure)),
                    since,
                    AttentionSeverity.Error,
                    AttentionPriority.Normal,
                    signIn
                        ? AttentionAction.Of(AttentionStrings.Get("ContactSync.OpenSettings"), () => _openAccountSettings(account))
                        : AttentionAction.Of(AttentionStrings.Get("ContactSync.SyncNow"), () => _sync.SyncNow(account))));
            }

            if (status.RemovedAddressBooks.Count > 0)
            {
                items.Add(new AttentionItem(
                    RemovedKind,
                    Entity(account.Value),
                    name,
                    AttentionStrings.Format(
                        "ContactSync.Removed",
                        string.Join(AttentionStrings.Get("ContactSync.NameSeparator"), status.RemovedAddressBooks.Select(book => book.Name)),
                        status.RemovedAddressBooks.Sum(book => book.DiscardedChanges)),
                    status.RemovedAddressBooks.Max(book => book.OccurredAt),
                    AttentionSeverity.Warning,
                    AttentionPriority.Normal,
                    AttentionAction.Of(AttentionStrings.Get("ContactSync.Acknowledge"), () => _sync.AcknowledgeRemovedAddressBooks(account))));
            }
        }

        foreach (ContactChangeProblem problem in _problems)
        {
            items.Add(ChangeItem(problem));
        }

        _attention.Replace(Source, items);
    }

    private AttentionItem ChangeItem(ContactChangeProblem problem)
    {
        string title = AttentionStrings.Format(problem.IsGroup ? "ContactSync.GroupTitle" : "ContactSync.ContactTitle", problem.Title);
        string description;
        AttentionAction action;
        switch (problem.Kind)
        {
            case ContactChangeProblemKind.Conflict:
                description = AttentionStrings.Get("ContactSync.Conflict");
                action = new AttentionAction(AttentionStrings.Get("ContactSync.Resolve"), () => ChooseAsync(
                    problem,
                    AttentionStrings.Format("ContactSync.ConflictMessage", title),
                    AttentionStrings.Get("ContactSync.Retry"),
                    () => _sync.RetryAsync(problem.Id)));
                break;
            case ContactChangeProblemKind.DeletedOnServer when problem.CanRecreate:
                description = AttentionStrings.Get("ContactSync.DeletedOnServer");
                action = new AttentionAction(AttentionStrings.Get("ContactSync.Resolve"), () => ChooseAsync(
                    problem,
                    AttentionStrings.Format("ContactSync.RecreateMessage", title),
                    AttentionStrings.Get("ContactSync.Recreate"),
                    () => _sync.RecreateOnThisComputerAsync(problem.Id)));
                break;
            default:
                description = problem.Kind == ContactChangeProblemKind.DeletedOnServer
                    ? AttentionStrings.Get("ContactSync.DeletedOnServer")
                    : problem.StatusCode is { } code
                        ? AttentionStrings.Format("ContactSync.RejectedWithCode", code.ToString(CultureInfo.InvariantCulture))
                        : AttentionStrings.Get("ContactSync.Rejected");
                action = new AttentionAction(AttentionStrings.Get("ContactSync.Acknowledge"), () => _sync.DiscardAsync(problem.Id));
                break;
        }

        return new AttentionItem(ChangeKind, Entity(problem.Id.Value), title, description, problem.OccurredAt, AttentionSeverity.Error, AttentionPriority.Normal, action);
    }

    /// <summary>以確認對話框讓使用者選：主要的動作、放棄這項修改，或取消（項目保留）。</summary>
    private async Task ChooseAsync(ContactChangeProblem problem, string message, string primary, Func<Task> run)
    {
        ConfirmationResult result = await _confirmations().ConfirmAsync(
            new ConfirmationRequest(AttentionStrings.Get("ContactSync.ChooseTitle"), message, primary)
            {
                SecondaryText = AttentionStrings.Get("ContactSync.Discard"),
            });
        switch (result.Choice)
        {
            case ConfirmationChoice.Primary:
                await run();
                break;
            case ConfirmationChoice.Secondary:
                await _sync.DiscardAsync(problem.Id);
                break;
        }
    }

    private static string Entity(long value) => value.ToString(CultureInfo.InvariantCulture);
}
