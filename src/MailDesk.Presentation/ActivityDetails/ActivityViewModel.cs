using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Attention;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Status;

namespace MailDesk.Presentation.ActivityDetails;

/// <summary>
/// 還沒送到伺服器的變更與失敗的變更：活動明細的內容、標題列的需要處理、狀態列的「N 個變更等待送出」，
/// 以及閱讀區的行內通知與待同步標示所依據的狀態。
/// </summary>
/// <remarks>
/// <para>
/// 日誌、帳號目錄或帳號的同步狀態改變時重新讀取；讀取進行中的多次通知合併成讀取結束後的再一次，
/// 所以短時間內的大量變更只會多讀一次。同步進度的通知不改變帳號的狀態，不會引起讀取。
/// 沒有操作日誌時（以範例資料啟動）這裡永遠是空的，狀態列與需要處理也不會有任何項目。
/// </para>
/// <para>只能在介面執行緒上呼叫；日誌與帳號目錄的通知先轉回建立時指定的同步內容。</para>
/// </remarks>
public sealed class ActivityViewModel : ObservableObject, IDisposable
{
    /// <summary>需要處理的來源名稱。</summary>
    public const string AttentionSource = "operations";

    /// <summary>失敗的批次的需要處理項目的種類；實體是批次識別碼。</summary>
    public const string AttentionKind = "operations.batch";

    private readonly IOperationActivity? _activity;
    private readonly IMailboxDirectory _directory;
    private readonly SyncStatusViewModel _sync;
    private readonly StatusBarService _statusBar;
    private readonly AttentionService _attention;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext _ui;
    private readonly Action<Exception> _onFailure;
    private Dictionary<AccountId, AccountSyncState?> _states = [];
    private CancellationToken _cancellation = CancellationToken.None;
    private bool _running;
    private bool _again;
    private bool _isOpen;
    private bool _disposed;

    /// <param name="activity">操作日誌的活動明細；沒有日誌時為 <see langword="null"/>。</param>
    /// <param name="directory">帳號目錄；帳號的名稱與狀態列要看的帳號取自它。</param>
    /// <param name="sync">帳號的同步狀態；等待送出的顯示條件與停用的帳號依它判斷。</param>
    /// <param name="statusBar">狀態列；等待送出的變更寫入它的 <see cref="StatusBarService.PendingChanges"/>。</param>
    /// <param name="attention">標題列的需要處理；每個失敗的批次一個項目。</param>
    /// <param name="timeProvider">時間來源；建立時間以它的本地時區顯示。</param>
    /// <param name="uiContext">日誌與帳號目錄的通知要轉送到的同步內容，通常是介面執行緒的同步內容。</param>
    /// <param name="onFailure">讀取、重試、放棄或顯示郵件失敗時呼叫（已在介面執行緒上）。</param>
    public ActivityViewModel(
        IOperationActivity? activity,
        IMailboxDirectory directory,
        SyncStatusViewModel sync,
        StatusBarService statusBar,
        AttentionService attention,
        TimeProvider timeProvider,
        SynchronizationContext uiContext,
        Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentNullException.ThrowIfNull(statusBar);
        ArgumentNullException.ThrowIfNull(attention);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(uiContext);
        ArgumentNullException.ThrowIfNull(onFailure);
        _activity = activity;
        _directory = directory;
        _sync = sync;
        _statusBar = statusBar;
        _attention = attention;
        _time = timeProvider;
        _ui = uiContext;
        _onFailure = onFailure;
    }

    /// <summary>內容重新讀取之後引發（已在介面執行緒上）。</summary>
    public event EventHandler? Changed;

    /// <summary>最近一次讀到的批次，依帳號、再依建立的順序。</summary>
    public IReadOnlyList<ActivityBatch> Batches { get; private set; } = [];

    /// <summary>活動明細的內容：每個有變更的帳號一組，依帳號的順序。</summary>
    public ObservableCollection<ActivityAccountGroup> Groups { get; } = [];

    /// <summary>有任何等待送出或失敗的變更。</summary>
    public bool HasItems => Groups.Count > 0;

    /// <summary>活動明細是否展開；狀態列的活動面板與它雙向繫結，標題列的需要處理以 <see cref="Open"/> 打開它。</summary>
    public bool IsOpen
    {
        get => _isOpen;
        set => SetProperty(ref _isOpen, value);
    }

    /// <summary>活動明細中「等待送出的變更」這一段的標題。</summary>
    public string ChangesTitle { get; } = ActivityText.ChangesTitle;

    /// <summary>沒有任何變更等待送出或失敗時的說明。</summary>
    public string ChangesEmptyText { get; } = ActivityText.ChangesEmpty;

    /// <summary>最近一次讀取；供呼叫端等待。讀取的失敗交給建構時的 <c>onFailure</c>，這個工作本身不會失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// 切到看得到這些討論串的檢視並選取它們（「顯示郵件」）；沒有設定時這個動作不做任何事。
    /// </summary>
    public Func<MailboxView, IReadOnlyList<ThreadId>, CancellationToken, Task>? ShowThreads { get; set; }

    /// <summary>
    /// 討論串內容的讀取；「顯示郵件」以它判斷受影響的郵件是否只在垃圾桶或垃圾郵件中。
    /// 沒有設定時「顯示郵件」一律切到帳號的所有郵件。
    /// </summary>
    public IThreadReader? Threads { get; init; }

    /// <summary>使用者啟動了不可用的動作（不能重試的批次）時，以它說明原因；沒有設定時不說明。</summary>
    public Action<string>? ShowUnavailableReason { get; set; }

    /// <summary>讀取一次並開始追蹤日誌、帳號目錄與帳號狀態的改變。只呼叫一次。</summary>
    public Task ActivateAsync(CancellationToken cancellationToken)
    {
        _cancellation = cancellationToken;
        _directory.Changed += OnSourceChanged;
        _sync.StatusChanged += OnStatusChanged;
        if (_activity is not null)
        {
            _activity.Changed += OnSourceChanged;
        }

        Refresh();
        return CurrentLoad;
    }

    /// <summary>打開活動明細；標題列的需要處理以它到達失敗批次的重試與放棄。</summary>
    public void Open() => IsOpen = true;

    /// <summary>這個討論串有還沒送到伺服器的變更（等待中的批次以它為目標；不含失敗的）。</summary>
    public bool IsPendingSync(ThreadId thread) =>
        Batches.Any(batch => batch.State == ActivityBatchState.Pending && batch.Threads.Contains(thread));

    /// <summary>待同步圖示的說明文字：變更還沒送到伺服器，加上帳號目前的狀態。</summary>
    public string PendingSyncText(AccountId? account) =>
        ActivityText.PendingSync(account is { } id ? _sync.For(id).Message : null);

    /// <summary>
    /// 重試一個批次中失敗的操作。不能重試的批次只以 <see cref="ShowUnavailableReason"/> 說明原因，不寫入日誌。
    /// </summary>
    public async Task RetryAsync(ActivityBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.State != ActivityBatchState.Failed)
        {
            return;
        }

        if (!batch.CanRetry)
        {
            ShowUnavailableReason?.Invoke(ActivityText.RetryUnavailable);
            return;
        }

        if (_activity is { } activity)
        {
            await Guard(() => activity.RetryAsync(batch.Batch, _cancellation).AsTask());
        }
    }

    /// <summary>放棄一個批次：取消它失敗的操作與相依於它們的操作，介面回到已確認狀態。</summary>
    public async Task AbandonAsync(long batch)
    {
        if (_activity is { } activity)
        {
            await Guard(() => activity.AbandonAsync(batch, _cancellation).AsTask());
        }
    }

    /// <summary>
    /// 顯示一列受影響的郵件：關閉活動明細，切到看得到這些討論串的檢視並選取它們。
    /// 受影響的郵件可能分散在多個集合，也可能已經離開原本的檢視，所以通常切到那個帳號的所有郵件；
    /// 但所有郵件不含只在垃圾桶或垃圾郵件中的郵件，這些討論串全都只在同一個垃圾桶或垃圾郵件資料夾中時改切到那個資料夾。
    /// </summary>
    public async Task ShowMessagesAsync(ActivityBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (ShowThreads is not { } show || batch.Threads.Count == 0)
        {
            return;
        }

        IsOpen = false;
        await Guard(async () => await show(await ViewForAsync(batch), batch.Threads, _cancellation));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _directory.Changed -= OnSourceChanged;
        _sync.StatusChanged -= OnStatusChanged;
        if (_activity is not null)
        {
            _activity.Changed -= OnSourceChanged;
        }

        _attention.Withdraw(AttentionSource);
        _statusBar.PendingChanges = null;
    }

    /// <summary>需要處理的項目的鍵。</summary>
    public static string AttentionItem(long batch) =>
        Attention.AttentionItem.KeyOf(AttentionKind, batch.ToString(CultureInfo.InvariantCulture));

    private void OnSourceChanged(object? sender, EventArgs e) => _ui.Post(_ => Refresh(), null);

    /// <summary>只有帳號的狀態（不是進度或說明）改變時才重新讀取：同步中的進度通知很頻繁。</summary>
    private void OnStatusChanged(object? sender, EventArgs e)
    {
        if (!_states.All(entry => _sync.For(entry.Key).State == entry.Value))
        {
            Refresh();
        }
    }

    /// <summary>重新讀取一次；已經在讀取時只記下要再讀一次，通知因此合併。</summary>
    private void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        if (_running)
        {
            _again = true;
            return;
        }

        _running = true;
        CurrentLoad = RunAsync();
    }

    private async Task RunAsync()
    {
        try
        {
            do
            {
                _again = false;
                await LoadAsync();
            }
            while (_again && !_disposed);
        }
        catch (OperationCanceledException)
        {
            // 視窗關閉
        }
#pragma warning disable CA1031 // 讀取失敗的回報方式由呼叫端決定；不讓它成為未觀察的例外
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _onFailure(exception);
        }
        finally
        {
            _running = false;
        }
    }

    private async Task LoadAsync()
    {
        MailboxDirectory directory = await _directory.GetAsync(_cancellation);
        IReadOnlyList<ActivityBatch> batches = _activity is null ? [] : await _activity.GetBatchesAsync(_cancellation);
        List<AccountId> accounts = [.. directory.Accounts.Select(entry => entry.Account.Id)];
        _states = accounts.ToDictionary(account => account, account => _sync.For(account).State);
        int waiting = 0;
        if (_activity is not null)
        {
            foreach (AccountId account in accounts.Where(ShowsWaiting))
            {
                waiting += await _activity.CountUnfinishedAsync(account, _cancellation);
            }
        }

        if (_disposed)
        {
            return;
        }

        Batches = batches;
        Dictionary<AccountId, string> names = directory.Accounts.ToDictionary(entry => entry.Account.Id, entry => entry.Account.Name);
        RebuildGroups(names);
        UpdateAttention(names);
        _statusBar.PendingChanges = waiting > 0 ? ActivityText.PendingChanges(waiting) : null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void RebuildGroups(Dictionary<AccountId, string> names)
    {
        TimeZoneInfo zone = _time.LocalTimeZone;
        Groups.Clear();
        foreach (IGrouping<AccountId, ActivityBatch> account in Batches.GroupBy(batch => batch.Account))
        {
            Groups.Add(new ActivityAccountGroup(
                account.Key,
                names.GetValueOrDefault(account.Key),
                [.. account.Select(batch => new ActivityBatchViewModel(this, batch, zone))]));
        }

        OnPropertyChanged(nameof(HasItems));
    }

    /// <summary>
    /// 每個失敗的批次一個需要處理的項目（跨帳號的批次只算一次）：標題是動作與討論串數，說明是失敗的原因與帳號，
    /// 主要的動作打開活動明細（重試與放棄在那裡）。只在停用的帳號中失敗的批次不計入，停用是使用者的選擇。
    /// </summary>
    private void UpdateAttention(Dictionary<AccountId, string> names) => _attention.Replace(
        AttentionSource,
        [
            .. Batches
                .Where(batch => batch.State == ActivityBatchState.Failed && !IsDisabled(batch.Account))
                .GroupBy(batch => batch.Batch)
                .Select(group => AttentionItemOf(group.First(), names)),
        ]);

    private Attention.AttentionItem AttentionItemOf(ActivityBatch batch, Dictionary<AccountId, string> names) => new(
        AttentionKind,
        batch.Batch.ToString(CultureInfo.InvariantCulture),
        ActivityText.Batch(batch),
        names.GetValueOrDefault(batch.Account) is { Length: > 0 } account
            ? AttentionStrings.Format("Operations.Description", ActivityText.Reason(batch.LastError) ?? ActivityText.State(batch.State), account)
            : ActivityText.Reason(batch.LastError) ?? ActivityText.State(batch.State),
        batch.CreatedAt,
        AttentionSeverity.Error,
        AttentionPriority.Normal,
        AttentionAction.Of(AttentionStrings.Get("Operations.Action"), Open));

    /// <summary>
    /// 狀態列只計算不是同步中或已同步的帳號：同步中或已同步的帳號正在把變更送出，狀態列顯示同步的進度就夠了。
    /// 還不知道狀態的帳號（同步服務還沒發布）也計入，它們的變更同樣還沒送出。
    /// </summary>
    private bool ShowsWaiting(AccountId account) =>
        _sync.For(account).State is not (AccountSyncState.Syncing or AccountSyncState.Synced);

    private bool IsDisabled(AccountId account) => _sync.For(account).State == AccountSyncState.Disabled;

    /// <summary>
    /// 「顯示郵件」要切到的檢視。還存在的受影響討論串全都只在垃圾桶或垃圾郵件中（所有郵件看不到它們），
    /// 而且都在同一個這種資料夾時，是那個資料夾；其他情形（有任何一個在所有郵件看得到、分散在垃圾桶與垃圾郵件、
    /// 沒有讀取來源）是帳號的所有郵件。
    /// </summary>
    private async Task<MailboxView> ViewForAsync(ActivityBatch batch)
    {
        var allMail = new MailboxView(MailboxViewKind.AllMail, batch.Account);
        if (Threads is not { } reader)
        {
            return allMail;
        }

        MailboxDirectory directory = await _directory.GetAsync(_cancellation);
        List<MailFolder> discarded =
        [
            .. directory.Accounts
                .Where(entry => entry.Account.Id == batch.Account)
                .SelectMany(entry => Flatten(entry.Folders))
                .Where(folder => folder.Role is FolderRole.Trash or FolderRole.Junk),
        ];

        MailFolder? target = null;
        foreach (ThreadId thread in batch.Threads)
        {
            if (await reader.GetThreadAsync(thread, _cancellation) is not { } content)
            {
                // 已經不存在的討論串在哪個檢視都找不到，不影響要切到哪裡
                continue;
            }

            if (content.Messages.Any(message => !message.OnlyInJunkOrTrash))
            {
                return allMail;
            }

            List<MailFolder> holding = [.. discarded.Where(folder => content.Messages.Any(message => message.Collections.Contains(folder.Id)))];
            if (holding.Count != 1 || (target is not null && target.Id != holding[0].Id))
            {
                return allMail;
            }

            target = holding[0];
        }

        return target is null
            ? allMail
            : new MailboxView(target.IsLabel ? MailboxViewKind.Label : MailboxViewKind.Folder, batch.Account, target.Id);
    }

    private static IEnumerable<MailFolder> Flatten(IEnumerable<MailFolder> folders) =>
        folders.SelectMany(folder => Flatten(folder.Children).Prepend(folder));

    private async Task Guard(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (OperationCanceledException)
        {
            // 視窗關閉
        }
#pragma warning disable CA1031 // 失敗的回報方式由呼叫端決定；按鈕的命令不能讓例外成為未觀察的例外
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _onFailure(exception);
        }
    }
}
