using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Sync.Outbound;
using Microsoft.Extensions.Logging;
using MailService = MailDesk.Core.Accounts.MailService;

namespace MailDesk.Infrastructure.Sync;

/// <summary>
/// 一個帳號的同步執行者：依序處理工作的迴圈，也是唯一使用該帳號 IMAP 命令連線的元件。
/// 以 IMAP 配接器執行同步規劃器產生的步驟，把結果與規劃器算出的檢查點在同一個交易中寫入郵件儲存；
/// 管理命令、IDLE 與下載三條連線、錯誤分類後的重試與退避、帳號狀態與進度的發布，以及孤兒的清除。
/// </summary>
/// <remarks>
/// <para>
/// 工作的優先順序：使用者的立即同步優先於 IDLE 通知（與沒有 IDLE 時的輪詢），IDLE 通知優先於排程的完整一輪（掃描與回補）。
/// 執行中的步驟不被中斷：完整的一輪在每個步驟之間檢查較優先的工作，所以優先的工作最多等一個步驟（一個網路命令與它的寫入）。
/// 每件工作之前與步驟之間，依序先送出操作日誌、資料夾命令，再執行寄出類工作（草稿同步、寄件副本）。
/// </para>
/// <para>
/// 資料正確性的規則都在規劃器：步驟失敗時不套用、不寫檢查點，捨棄這一輪；斷線時套用並寫入已收到的部分再捨棄這一輪；
/// 檢查點的值一律取自 <see cref="FolderRound.Apply"/> 的輸出，與最後一批資料在同一個交易中寫入。
/// </para>
/// <para>所有計時（退避、期限、排程、去抖動）都以注入的 <see cref="TimeProvider"/> 取得。</para>
/// </remarks>
public sealed partial class AccountSyncActor : IAccountSyncActor
{
    /// <summary>列出資料夾的間隔；每次建立命令連線後的第一輪、遇到不認得的標籤或不存在的資料夾時也列出。</summary>
    public static readonly TimeSpan FolderListingInterval = TimeSpan.FromMinutes(10);

    /// <summary>閒置超過這麼久的連線，第一個命令以網路類錯誤失敗時立即重新連線並重做，不計入失敗次數。</summary>
    public static readonly TimeSpan StaleConnectionAge = TimeSpan.FromSeconds(60);

    /// <summary>停止之後，進行中的命令最多再給這麼久，之後中斷連線。</summary>
    public static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(2);

    private readonly AccountId _account;
    private readonly MailSyncDependencies _deps;
    private readonly Action<AccountSyncStatus> _publish;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly SyncCheckpointStore _checkpoints;
    private readonly TransactionSizer _writeSizer = new();
    private readonly TransactionSizer _purgeSizer = new();
    private readonly CredentialRetryPolicy _credentialRetry = new();
    private readonly DownloadLane _downloads;
    private readonly IDisposable? _localChanges;
    private readonly IDisposable? _holdReleased;
    private readonly IAccountOutboundWork[] _outboundWorks;
    private readonly RemoteSearchCommands _remoteCommands;

    // 其他執行緒送來的要求，以 _gate 保護
    private readonly Lock _gate = new();
    private readonly List<string> _quickRequests = [];
    private readonly List<DownloadWork> _commandDownloads = [];
    private readonly List<FolderCommandWork> _folderCommands = [];
    private readonly List<RemoteSearchWork> _remoteSearches = [];
    private TaskCompletionSource _signal = NewSignal();

    // 有操作日誌時建構就是 true：啟動後列出資料夾，第一個步驟就要核對送出中的操作並送出日誌中等待的操作
    private bool _operationsPending;

    // 有寄出類工作時建構就是 true：啟動後第一次有機會時就讓它們核對上一次執行中斷的工作
    private bool _outboundPending;
    private bool _syncNowRequested;
    private bool _resetRequested;
    private bool _settingsChanged;
    private bool _connectionsMayBeStale;
    private bool _idleUnavailable;
    private MailError? _outgoingAuthenticationFailure;
    private int _running;

    // 只由迴圈使用
    private readonly Dictionary<FolderId, FolderSyncState> _folderStates = [];
    private readonly Dictionary<string, OpenedFolder> _openedValidity = new(StringComparer.Ordinal);
    private readonly HashSet<FolderId> _operationSyncedFolders = [];
    private readonly HashSet<FolderId> _outboundSyncedFolders = [];
    private DateTimeOffset? _operationsDueAt;
    private DateTimeOffset? _outboundDueAt;
    private bool _outboundListed;
    private int _outboundCommands;
    private bool _operationsAwaitListing;
    private CancellationToken _stop;
    private CancellationToken _abort;
    private DateTimeOffset _startedAt;
    private AccountConnectionSettings? _settings;
    private ImapSession? _command;
    private long _lastActivity;
    private bool _currentCommandStale;
    private IdleWatcher? _idle;
    private bool _pollInsteadOfIdle;
    private IReadOnlyList<SyncFolder>? _folders;
    private IReadOnlyDictionary<string, FolderServerState>? _listedStatus;
    private LabelDirectory? _labels;
    private DateTimeOffset? _lastListingAt;
    private bool _listingDue = true;
    private DateTimeOffset? _nextFullRoundAt;
    private DateTimeOffset? _nextPollAt;
    private DateTimeOffset? _lastFullRoundCompletedAt;
    private DateTimeOffset? _retryAt;
    private bool _waitingForNetwork;
    private AccountSyncState? _blocked;
    private int _failures;
    private int _serverFailures;
    private bool _protocolRetried;
    private bool _staleRetried;
    private AccountSyncStatus _status;

    /// <param name="account">帳號。</param>
    /// <param name="dependencies">共用的元件。</param>
    /// <param name="publish">發布帳號狀態的改變；在執行者的執行緒上依序呼叫，必須立即返回。</param>
    public AccountSyncActor(AccountId account, MailSyncDependencies dependencies, Action<AccountSyncStatus> publish)
    {
        ArgumentNullException.ThrowIfNull(dependencies);
        ArgumentNullException.ThrowIfNull(publish);
        _account = account;
        _deps = dependencies;
        _publish = publish;
        _time = dependencies.Time;
        _logger = dependencies.Loggers.CreateLogger<AccountSyncActor>();
        _checkpoints = new SyncCheckpointStore(dependencies.Reader);
        _downloads = new DownloadLane(account.Value, () => Volatile.Read(ref _settings), dependencies.Sessions, _time, _logger, RunOnCommandConnection);
        _status = new AccountSyncStatus { Account = account, State = AccountSyncState.Connecting };
        _operationsPending = dependencies.Operations is not null;
        _localChanges = dependencies.Operations is null ? null : dependencies.Changes?.Subscribe(LocalChangeCommitted);
        _outboundWorks = CreateOutboundWorks(dependencies.Outbound);
        _remoteCommands = new RemoteSearchCommands(dependencies.Reader, dependencies.Writer, dependencies.Store, account);
        _outboundPending = _outboundWorks.Length > 0;

        // 還原後的暫停中略過的郵件操作與寄出類工作，在解除時喚醒
        _holdReleased = dependencies.RestoreHold?.Subscribe(state =>
        {
            if (!state.IsHeld)
            {
                WakeOperations();
                WakeOutbound();
            }
        });
    }

    /// <summary>目前的帳號狀態。</summary>
    public AccountSyncStatus Status => Volatile.Read(ref _status);

    private DateTimeOffset Now => _time.GetUtcNow();

    public void SyncNow() => Request(() => _syncNowRequested = true);

    public void Retry() => Request(() => _resetRequested = true);

    public void SettingsChanged() => Request(() => _settingsChanged = true);

    public void ConnectionsMayBeStale() => Request(() => _connectionsMayBeStale = true);

    public void OutgoingAuthenticationFailed(MailError failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        Request(() => _outgoingAuthenticationFailure = failure);
    }

    public Task<T> RunDownloadAsync<T>(DownloadPriority priority, Func<ImapSession, CancellationToken, Task<T>> work, CancellationToken cancellationToken) =>
        _downloads.EnqueueAsync(priority, work, cancellationToken);

    public async Task RunAsync(CancellationToken stopToken)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
        {
            throw new InvalidOperationException("A sync actor runs only once; create a new actor to restart.");
        }

        using var abort = new CancellationTokenSource(Timeout.InfiniteTimeSpan, _time);
        using CancellationTokenRegistration onStop = stopToken.Register(() => abort.CancelAfter(ShutdownGrace));
        _stop = stopToken;
        _abort = abort.Token;
        _startedAt = Now;
        try
        {
            while (!stopToken.IsCancellationRequested)
            {
                await IterateAsync();
            }
        }
        catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
        {
            // 停止：不再開始新的步驟
        }
        finally
        {
            await ShutdownAsync();
        }
    }

    /// <summary>釋放下載連線與 IDLE 連線；在 <see cref="RunAsync"/> 結束之後呼叫（它結束時已釋放，這裡只確保沒有執行時也釋放）。</summary>
    public async ValueTask DisposeAsync()
    {
        _localChanges?.Dispose();
        _holdReleased?.Dispose();
        DisposeOutboundWorks();
        await StopIdleAsync();
        await _downloads.DisposeAsync();
    }

    /// <summary>IDLE 連線的通知（去抖動之後）：排一次該資料夾的快速同步。</summary>
    private void QuickSyncRequested(string folderPath) => Request(() =>
    {
        if (!_quickRequests.Contains(folderPath, StringComparer.Ordinal))
        {
            _quickRequests.Add(folderPath);
        }
    });

    private void IdleUnavailable() => Request(() => _idleUnavailable = true);

    private void RunOnCommandConnection(DownloadWork work) => Request(() => _commandDownloads.Add(work));

    private void Request(Action record)
    {
        lock (_gate)
        {
            record();
            _signal.TrySetResult();
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>迴圈的一次：處理控制要求，然後依狀態等待、或執行一件最優先的工作。</summary>
    private async Task IterateAsync()
    {
        await ProcessControlRequestsAsync();
        if (_blocked is not null)
        {
            await WaitAsync(null);
            return;
        }

        if (_settings is null && !await LoadSettingsAsync())
        {
            return;
        }

        if (_waitingForNetwork)
        {
            if (!_deps.Network.IsAvailable)
            {
                await WaitAsync(null);
                return;
            }

            _waitingForNetwork = false;
        }

        if (_retryAt is { } retryAt && Now < retryAt)
        {
            await WaitAsync(retryAt);
            return;
        }

        _retryAt = null;
        SyncWork work = NextWork(Now);
        if (work.Kind == SyncWorkKind.Wait)
        {
            Publish(AccountSyncState.Synced);
            await WaitAsync(work.Until);
            return;
        }

        try
        {
            await EnsureConnectedAsync();

            // 每一件工作之前先把可以執行的操作送出（恢復連線後的第一個步驟也因此是送出日誌中的操作）
            await RunOperationsAsync();

            // 資料夾命令排在操作之後、同步的步驟之前：使用者正在等結果
            await RunFolderCommandsAsync();

            // 寄出類工作（草稿同步、寄件副本）排在操作日誌與資料夾命令之後
            await RunOutboundAsync();
            switch (work.Kind)
            {
                case SyncWorkKind.FullRound:
                    await RunFullRoundAsync(work.RetryAllFolders);
                    break;
                case SyncWorkKind.QuickSync:
                    await RunQuickSyncAsync(work.FolderPath!);
                    break;
                case SyncWorkKind.Downloads:
                    await RunCommandDownloadsAsync();
                    break;
                case SyncWorkKind.RemoteSearch:
                    await RunRemoteSearchAsync();
                    break;
                case SyncWorkKind.Operations:
                case SyncWorkKind.FolderCommands:
                case SyncWorkKind.Outbound:
                    // 操作、資料夾命令與寄出類工作已經在上面執行了
                    break;
            }

            RoundSucceeded();
        }
        catch (AccountFailureException failure)
        {
            await HandleAccountFailureAsync(failure);
        }
        catch (RoundInterruptedException)
        {
            // 下一次迴圈處理中斷這一輪的要求；這一輪寫入的資料與檢查點都已提交
        }
    }

    /// <summary>
    /// 處理控制要求：設定改變與重試離開需要使用者處理的狀態並重新連線；睡眠恢復與網路恢復只重設退避並捨棄連線；
    /// IDLE 無法使用時改為輪詢。需要使用者處理或等待重試時，快速同步與命令連線上的下載都不執行。
    /// </summary>
    private async Task ProcessControlRequestsAsync()
    {
        bool settingsChanged;
        bool reset;
        bool stale;
        bool idleUnavailable;
        bool syncNow;
        MailError? outgoingFailure;
        lock (_gate)
        {
            outgoingFailure = _outgoingAuthenticationFailure;
            _outgoingAuthenticationFailure = null;
            settingsChanged = _settingsChanged;
            reset = _resetRequested;
            stale = _connectionsMayBeStale;
            idleUnavailable = _idleUnavailable;
            syncNow = _syncNowRequested;
            _settingsChanged = false;
            _resetRequested = false;
            _connectionsMayBeStale = false;
            _idleUnavailable = false;
        }

        // 回到連線中：捨棄連線後立即以完整的一輪重新連線（也重新啟動 IDLE），不等下一次排程
        if (settingsChanged || reset)
        {
            _blocked = null;
            _credentialRetry.Reset();
            ResetBackoff();
            if (settingsChanged)
            {
                Volatile.Write(ref _settings, null);
            }

            await DropConnectionsAsync();
            _nextFullRoundAt = null;
        }
        else if (stale && _blocked is null)
        {
            ResetBackoff();
            await DropConnectionsAsync();
            _nextFullRoundAt = null;
        }

        // 寄送的驗證失敗已經用完重試（或憑證無法取得）：帳號與同步自己遇到時一樣進入需要使用者處理的狀態。
        // 同一批要求中有設定改變或重試時以使用者的動作為準；已經需要使用者處理時不改變原因
        if (outgoingFailure is not null && !settingsChanged && !reset && _blocked is null)
        {
            FailureHandling handling = SyncFailurePolicy.Classify(outgoingFailure, FailureScope.Account);
            if (handling is FailureHandling.CredentialRetry or FailureHandling.NeedsSetup or FailureHandling.NeedsReauthorization or FailureHandling.NeedsAttention)
            {
                LogAccountFailure(outgoingFailure, handling);
                await DropConnectionsAsync();
                Block(SyncFailurePolicy.AccountStateFor(handling, retriesExhausted: true), outgoingFailure);
            }
        }

        if (idleUnavailable && !_pollInsteadOfIdle)
        {
            _pollInsteadOfIdle = true;
            await StopIdleAsync();
            _nextPollAt ??= Now + SyncRoundSchedule.QuickPollInterval;
        }

        if (_blocked is not null)
        {
            // 需要使用者處理時沒有連線：立即同步、快速同步與命令連線上的下載都不執行
            lock (_gate)
            {
                _syncNowRequested = false;
                _quickRequests.Clear();
            }

            FailCommandDownloads(_status.Error);
            FailFolderCommands(_status.Error);
            FailRemoteSearches(_status.Error);
        }
        else if (syncNow)
        {
            // 使用者的立即同步也結束等待中的重試
            _retryAt = null;
            _waitingForNetwork = false;
        }
        else if (_retryAt is not null || _waitingForNetwork)
        {
            lock (_gate)
            {
                _quickRequests.Clear();
            }

            FailCommandDownloads(_status.Error);
            FailFolderCommands(_status.Error);
            FailRemoteSearches(_status.Error);
        }
    }

    /// <summary>讀取連線設定，並先取得一次憑證：設定無法使用時需要設定，機密無法解密時需要重新授權。</summary>
    private async Task<bool> LoadSettingsAsync()
    {
        AccountSettingsReadResult result = await _deps.Settings.ReadAsync(_account, _abort);
        if (!result.IsLoaded)
        {
            SettingsUnavailable(_logger, _account.Value, result.Status);
            Block(AccountSyncState.NeedsSetup, null);
            return false;
        }

        try
        {
            await _deps.Credentials.GetAsync(result.Settings, MailService.Incoming, _abort);
        }
        catch (MailErrorException exception)
        {
            FailureHandling handling = SyncFailurePolicy.Classify(exception.Error, FailureScope.Account);
            if (handling is FailureHandling.NeedsSetup or FailureHandling.NeedsReauthorization or FailureHandling.NeedsAttention)
            {
                LogAccountFailure(exception.Error, handling);
                Block(SyncFailurePolicy.AccountStateFor(handling, retriesExhausted: true), exception.Error);
                return false;
            }

            // 權杖端點暫時無法連線等：建立連線時會再遇到並依退避處理
        }

        Volatile.Write(ref _settings, result.Settings);
        return true;
    }

    /// <summary>
    /// 下一件工作：使用者的立即同步、命令連線上的下載、待送出的郵件操作、快速同步、到期的完整一輪或輪詢；都沒有時等待。
    /// </summary>
    private SyncWork NextWork(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_syncNowRequested)
            {
                _syncNowRequested = false;
                return new SyncWork(SyncWorkKind.FullRound, RetryAllFolders: true);
            }

            // 使用者正在等資料夾命令的結果，排在背景的下載與同步之前
            if (_folderCommands.Count > 0)
            {
                return new SyncWork(SyncWorkKind.FolderCommands);
            }

            if (_commandDownloads.Count > 0)
            {
                return new SyncWork(SyncWorkKind.Downloads);
            }

            // 遠端搜尋同樣是使用者正在等的工作；它要以列出的資料夾找到路徑，還沒列出時由完整一輪的步驟之間執行
            if (_folders is not null && _remoteSearches.Count > 0)
            {
                return new SyncWork(SyncWorkKind.RemoteSearch);
            }

            // 還沒列出資料夾時無法把操作的資料夾識別碼對應到路徑：先做完整的一輪，操作在它的步驟之間執行
            if (_folders is not null && (_operationsPending || (_operationsDueAt is { } due && now >= due)))
            {
                return new SyncWork(SyncWorkKind.Operations);
            }

            // 寄出類工作同樣需要列出的資料夾；它們排在操作之後、快速同步與排程的一輪之前
            if (_folders is not null && (_outboundPending || (_outboundDueAt is { } outboundDue && now >= outboundDue)))
            {
                return new SyncWork(SyncWorkKind.Outbound);
            }

            while (_quickRequests.Count > 0)
            {
                string path = _quickRequests[0];
                _quickRequests.RemoveAt(0);
                if (FolderByPath(path) is not null)
                {
                    return new SyncWork(SyncWorkKind.QuickSync, FolderPath: path);
                }
            }
        }

        if (_folders is null || _nextFullRoundAt is not { } full || now >= full)
        {
            return new SyncWork(SyncWorkKind.FullRound);
        }

        if (_nextPollAt is { } poll && now >= poll)
        {
            if (IdleFolder() is { } folder)
            {
                return new SyncWork(SyncWorkKind.QuickSync, FolderPath: folder.Path);
            }

            _nextPollAt = null;
        }

        DateTimeOffset until = _nextPollAt is { } nextPoll && nextPoll < full ? nextPoll : full;
        if (_operationsDueAt is { } retry && retry < until)
        {
            until = retry;
        }

        if (_outboundDueAt is { } outboundNext && outboundNext < until)
        {
            until = outboundNext;
        }

        return new SyncWork(SyncWorkKind.Wait, Until: until);
    }

    /// <summary>等到 <paramref name="until"/>（沒有時一直等），或有新的要求為止。</summary>
    private async Task WaitAsync(DateTimeOffset? until)
    {
        Task signal;
        lock (_gate)
        {
            if (_signal.Task.IsCompleted)
            {
                _signal = NewSignal();
            }

            signal = _signal.Task;
            if (_syncNowRequested || _resetRequested || _settingsChanged || _connectionsMayBeStale || _idleUnavailable || _outgoingAuthenticationFailure is not null
                || (_blocked is null && _retryAt is null && !_waitingForNetwork
                    && (_quickRequests.Count > 0 || _commandDownloads.Count > 0 || _folderCommands.Count > 0 || _remoteSearches.Count > 0 || _operationsPending || _outboundPending)))
            {
                return;
            }
        }

        TimeSpan delay = Timeout.InfiniteTimeSpan;
        if (until is { } deadline)
        {
            delay = deadline - Now;
            if (delay <= TimeSpan.Zero)
            {
                return;
            }
        }

        // 每次等待都取消自己的計時，等待不會在停止之前累積
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(_stop);
        await Task.WhenAny(signal, Task.Delay(delay, _time, wait.Token));
        await wait.CancelAsync();
        _stop.ThrowIfCancellationRequested();
    }

    /// <summary>可中斷的等待（資料夾層級的重試之間）；停止時擲出 <see cref="OperationCanceledException"/>。</summary>
    private Task DelayAsync(TimeSpan delay) => Task.Delay(delay, _time, _stop);

    /// <summary>需要時建立命令連線；成功時結束驗證失敗的事件，下一輪先列出資料夾。</summary>
    private async Task EnsureConnectedAsync()
    {
        if (_command is { IsConnected: true })
        {
            return;
        }

        await DisposeCommandAsync();
        Publish(AccountSyncState.Connecting);
        try
        {
            _command = await _deps.Sessions.ConnectAsync(_settings!, ImapConnectionPurpose.Command, _abort);
        }
        catch (MailErrorException exception)
        {
            throw new AccountFailureException(exception.Error, staleConnection: false, exception);
        }

        _credentialRetry.Reset();
        _lastActivity = _time.GetTimestamp();

        // 恢復連線：日誌中送出中的操作要先核對，等待中的要送出，這是恢復後的第一個步驟；
        // 寄出類工作也在恢復後核對連線中斷時進行到一半的工作（例如回覆遺失的附加）
        WakeOperations();
        WakeOutbound();
        _operationsDueAt = null;
        _listingDue = true;
        _pollInsteadOfIdle = false;
        _nextPollAt = null;
        _openedValidity.Clear();
        _downloads.RetryDedicatedConnection();
        Connected(_logger, _account.Value, _command.Capabilities.CondStore, _command.Capabilities.QResync, _command.Capabilities.Idle);
    }

    /// <summary>一件工作成功完成：退避歸零。</summary>
    private void RoundSucceeded()
    {
        _failures = 0;
        _serverFailures = 0;
        _protocolRetried = false;
        _staleRetried = false;
    }

    private void ResetBackoff()
    {
        RoundSucceeded();
        _retryAt = null;
        _waitingForNetwork = false;
    }

    /// <summary>進入需要使用者處理的狀態；只有對應的動作（修改設定、重新登入、放行憑證、重試）會離開。</summary>
    private void Block(AccountSyncState state, MailError? error)
    {
        _blocked = state;
        _retryAt = null;
        Publish(state, error);
    }

    private void ScheduleRetry(TimeSpan delay, MailError error)
    {
        _retryAt = Now + delay;
        Publish(AccountSyncState.Offline, error, _retryAt);
    }

    /// <summary>
    /// 帳號層級的失敗：捨棄連線，依錯誤的處理方式重試、退避，或進入需要使用者處理的狀態。
    /// 閒置超過 60 秒的連線上第一個命令的網路類錯誤立即重新連線並重做，不計入失敗。
    /// </summary>
    private async Task HandleAccountFailureAsync(AccountFailureException failure)
    {
        MailError error = failure.Error;
        _nextFullRoundAt = null;
        await DropConnectionsAsync();
        lock (_gate)
        {
            _quickRequests.Clear();
        }

        FailCommandDownloads(error);
        FailFolderCommands(error);
        FailureHandling handling = SyncFailurePolicy.Classify(error, FailureScope.Account);
        LogAccountFailure(error, handling);
        if (handling == FailureHandling.Backoff && failure.StaleConnection && !_staleRetried)
        {
            _staleRetried = true;
            return;
        }

        // 立即重新連線重做時，遠端搜尋的工作留在佇列中（被切斷的那一件已經排回最前面）
        FailRemoteSearches(error);

        switch (handling)
        {
            case FailureHandling.Backoff:
                _failures++;
                if (!_deps.Network.IsAvailable)
                {
                    // 作業系統回報沒有網路時不重試，直到網路恢復
                    _waitingForNetwork = true;
                    Publish(AccountSyncState.Offline, error);
                    return;
                }

                ScheduleRetry(SyncBackoff.Account(_failures, _deps.Random()), error);
                return;
            case FailureHandling.CredentialRetry:
                CredentialRetryDecision decision = _credentialRetry.Rejected(Now, _settings?.Incoming.Authentication == AuthenticationMethod.OAuth2);
                switch (decision.Action)
                {
                    case CredentialRetryAction.RetryNow:
                        return;
                    case CredentialRetryAction.RetryLater:
                        ScheduleRetry(decision.Delay, error);
                        return;
                    default:
                        Block(AccountSyncState.NeedsReauthorization, error);
                        return;
                }

            case FailureHandling.RetryWithBackoff:
                if (++_serverFailures <= SyncFailurePolicy.ServerFailureRetries)
                {
                    ScheduleRetry(SyncBackoff.Account(_serverFailures, _deps.Random()), error);
                }
                else
                {
                    Block(AccountSyncState.NeedsAttention, error);
                }

                return;
            case FailureHandling.RetryOnNewConnection:
                if (!_protocolRetried)
                {
                    _protocolRetried = true;
                    return;
                }

                Block(AccountSyncState.NeedsAttention, error);
                return;
            default:
                Block(SyncFailurePolicy.AccountStateFor(handling, retriesExhausted: true), error);
                return;
        }
    }

    /// <summary>捨棄所有連線（IDLE、下載、命令）；下一件工作重新連線。</summary>
    private async Task DropConnectionsAsync()
    {
        await StopIdleAsync();
        _downloads.CloseConnection();
        await DisposeCommandAsync();
    }

    private async Task DisposeCommandAsync()
    {
        if (_command is { } session)
        {
            _command = null;
            _openedValidity.Clear();
            await session.DisposeAsync();
        }
    }

    private async Task StopIdleAsync()
    {
        if (_idle is { } idle)
        {
            _idle = null;
            await idle.DisposeAsync();
        }
    }

    /// <summary>結束：IDLE 以 DONE 結束，下載停止，命令連線在 2 秒內登出。</summary>
    private async Task ShutdownAsync()
    {
        await StopIdleAsync();
        await _downloads.DisposeAsync();
        List<DownloadWork> pending;
        lock (_gate)
        {
            pending = [.. _commandDownloads];
            _commandDownloads.Clear();
        }

        foreach (DownloadWork work in pending)
        {
            work.Cancel();
        }

        CancelFolderCommands();
        CancelRemoteSearches();
        await DisposeCommandAsync();
    }

    /// <summary>命令連線無法使用時，交給它的下載以目前的錯誤結束。</summary>
    private void FailCommandDownloads(MailError? error)
    {
        List<DownloadWork> pending;
        lock (_gate)
        {
            pending = [.. _commandDownloads];
            _commandDownloads.Clear();
        }

        foreach (DownloadWork work in pending)
        {
            work.Fail(new MailErrorException(error ?? new MailError(MailErrorReason.Unreachable, "DOWNLOAD account not connected")));
        }
    }

    /// <summary>發布帳號狀態；與上一次相同時不發布。</summary>
    private void Publish(AccountSyncState state, MailError? error = null, DateTimeOffset? nextAttemptAt = null, SyncActivity? activity = null)
    {
        FolderId[] failing = [.. _folderStates.Where(entry => entry.Value.Failures > 0).Select(entry => entry.Key).OrderBy(id => id.Value)];
        AccountSyncStatus previous = _status;
        var status = new AccountSyncStatus
        {
            Account = _account,
            State = state,
            Activity = state == AccountSyncState.Syncing ? activity : null,
            LastFullRoundCompletedAt = _lastFullRoundCompletedAt,
            Error = error,
            NextAttemptAt = nextAttemptAt,
            FailingFolders = failing,
        };
        if (status with { FailingFolders = previous.FailingFolders } == previous && failing.SequenceEqual(previous.FailingFolders))
        {
            return;
        }

        Volatile.Write(ref _status, status);
        _publish(status);
    }

    /// <summary>重新發布目前的狀態（例如無法同步的資料夾改變了）。</summary>
    private void Republish() => Publish(_status.State, _status.Error, _status.NextAttemptAt, _status.Activity);

    private void LogAccountFailure(MailError error, FailureHandling handling) =>
        AccountFailed(_logger, _account.Value, error.Category, error.Reason, error.Diagnostic, handling);

    /// <summary>一件工作的種類。</summary>
    private enum SyncWorkKind
    {
        Wait,
        FullRound,
        QuickSync,
        Downloads,
        Operations,
        FolderCommands,
        Outbound,
        RemoteSearch,
    }

    /// <summary>這條連線上一次開啟某個資料夾的結果：世代，以及是不是以讀寫（SELECT）開啟的。</summary>
    private readonly record struct OpenedFolder(uint UidValidity, bool Writable);

    /// <summary>下一件工作。</summary>
    private readonly record struct SyncWork(SyncWorkKind Kind, bool RetryAllFolders = false, string? FolderPath = null, DateTimeOffset? Until = null);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Account {AccountId}: command connection established (CONDSTORE {CondStore}, QRESYNC {QResync}, IDLE {Idle})")]
    private static partial void Connected(ILogger logger, long accountId, bool condStore, bool qResync, bool idle);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account {AccountId}: {Category}/{Reason} ({Diagnostic}); handled as {Handling}")]
    private static partial void AccountFailed(ILogger logger, long accountId, MailErrorCategory category, MailErrorReason reason, string? diagnostic, FailureHandling handling);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account {AccountId}: connection settings cannot be used ({Status}); the account needs to be set up again")]
    private static partial void SettingsUnavailable(ILogger logger, long accountId, AccountSettingsStatus status);
}
