using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Restore;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sync;

/// <summary>
/// 監督者：應用程式啟動（資料庫移轉之後）時為每個啟用的帳號啟動同步執行者，停用、移除帳號或結束應用程式時停止它。
/// 執行者擲出未預期的例外時記錄後以 1 分鐘、5 分鐘、30 分鐘、之後每 30 分鐘的間隔重新啟動它（完成一次完整的一輪後重新計算）；程序不結束。
/// 網路恢復與系統從睡眠恢復時通知所有執行者重設退避並捨棄可能已失效的連線。帳號的狀態只在記憶體中。
/// </summary>
/// <remarks>
/// 設定檔由備份還原而在暫停中時不啟動任何執行者（沒有任何連線），要啟動的帳號發布「還原後暫停」；
/// 暫停解除時啟動所有啟用的帳號。
/// </remarks>
public sealed partial class MailSyncSupervisor : IMailSyncService, IHostedService, IAsyncDisposable
{
    private readonly IStorageReader _reader;
    private readonly AccountSyncActorFactory _createActor;
    private readonly INetworkAvailability _network;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly IRestoreHold? _restoreHold;
    private readonly Lock _gate = new();

    // 啟動帳號的判斷與它發布的狀態依序進行：暫停中發布的「還原後暫停」不會蓋過解除之後啟動時發布的狀態
    private readonly Lock _startGate = new();
    private readonly Dictionary<AccountId, Runner> _runners = [];
    private readonly Dictionary<AccountId, AccountSyncStatus> _statuses = [];
    private readonly List<Action<AccountSyncStatus>> _handlers = [];
    private IDisposable? _networkSubscription;
    private IDisposable? _holdSubscription;
    private bool _stopping;

    /// <param name="reader">讀取帳號與是否啟用。</param>
    /// <param name="createActor">建立一個帳號的同步執行者；每次（重新）啟動都建立新的實例。</param>
    /// <param name="network">網路可用性的變化。</param>
    /// <param name="time">重新啟動的等待。</param>
    /// <param name="logger">日誌。</param>
    /// <param name="restoreHold">還原後的暫停；暫停中不啟動執行者。沒有時（不會由還原建立的環境）不檢查。</param>
    public MailSyncSupervisor(
        IStorageReader reader,
        AccountSyncActorFactory createActor,
        INetworkAvailability network,
        TimeProvider time,
        ILogger<MailSyncSupervisor> logger,
        IRestoreHold? restoreHold = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(createActor);
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _reader = reader;
        _createActor = createActor;
        _network = network;
        _time = time;
        _logger = logger;
        _restoreHold = restoreHold;
    }

    public IReadOnlyList<AccountSyncStatus> Statuses
    {
        get
        {
            lock (_gate)
            {
                return [.. _statuses.Values.OrderBy(status => status.Account.Value)];
            }
        }
    }

    public AccountSyncStatus? StatusOf(AccountId account)
    {
        lock (_gate)
        {
            return _statuses.GetValueOrDefault(account);
        }
    }

    public IDisposable Subscribe(Action<AccountSyncStatus> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_gate)
        {
            _handlers.Add(handler);
        }

        return new Subscription(() =>
        {
            lock (_gate)
            {
                _handlers.Remove(handler);
            }
        });
    }

    /// <summary>
    /// 應用程式啟動：為每個啟用的帳號啟動同步執行者，停用的帳號發布已停用。必須在資料庫移轉之後呼叫。
    /// 還原後的暫停中，啟用的帳號發布「還原後暫停」，解除時才啟動。
    /// 本機封存沒有伺服器，不啟動執行者也不發布狀態。
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // 先訂閱再讀取帳號：讀取之後才解除時，訂閱會再啟動一次所有啟用的帳號（已啟動的不受影響）
        lock (_gate)
        {
            _holdSubscription ??= _restoreHold?.Subscribe(HoldChanged);
        }

        List<(long Id, long Enabled)> accounts = await _reader.ReadAsync(
            (connection, transaction) => connection.Query<(long, long)>("SELECT id, enabled FROM account WHERE kind = 'server' ORDER BY id", transaction: transaction).AsList(),
            cancellationToken);
        lock (_gate)
        {
            _networkSubscription ??= _network.Subscribe(NetworkChanged);
        }

        foreach ((long id, long enabled) in accounts)
        {
            if (enabled != 0)
            {
                await StartAccountAsync(new AccountId(id), cancellationToken);
            }
            else
            {
                Publish(new AccountSyncStatus { Account = new AccountId(id), State = AccountSyncState.Disabled });
            }
        }
    }

    /// <summary>結束應用程式：停止所有同步執行者並等待它們結束。</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        List<Runner> runners;
        lock (_gate)
        {
            _stopping = true;
            _networkSubscription?.Dispose();
            _networkSubscription = null;
            _holdSubscription?.Dispose();
            _holdSubscription = null;
            runners = [.. _runners.Values];
            _runners.Clear();
        }

        foreach (Runner runner in runners)
        {
            await runner.Stop.CancelAsync();
        }

        await Task.WhenAll(runners.Select(runner => runner.Loop));
        foreach (Runner runner in runners)
        {
            runner.Stop.Dispose();
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync(CancellationToken.None);

    /// <summary>
    /// 為帳號啟動同步執行者（新增帳號、啟用帳號）；已在執行時不做任何事。還原後的暫停中不啟動，帳號發布「還原後暫停」，
    /// 解除時與其他啟用的帳號一起啟動。
    /// </summary>
    public Task StartAccountAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        lock (_startGate)
        {
            bool wasHeld;
            lock (_gate)
            {
                if (_stopping || _runners.ContainsKey(account))
                {
                    return Task.CompletedTask;
                }

                wasHeld = _statuses.GetValueOrDefault(account)?.State == AccountSyncState.RestoreHeld;
            }

            if (_restoreHold?.IsHeld == true)
            {
                Publish(new AccountSyncStatus { Account = account, State = AccountSyncState.RestoreHeld });
                return Task.CompletedTask;
            }

            // 解除之後啟動：先換掉「還原後暫停」；執行者一開始就是連線中，同樣的狀態它不會再發布
            if (wasHeld)
            {
                Publish(new AccountSyncStatus { Account = account, State = AccountSyncState.Connecting });
            }

            lock (_gate)
            {
                if (_stopping || _runners.ContainsKey(account))
                {
                    return Task.CompletedTask;
                }

                var runner = new Runner();
                _runners[account] = runner;
                runner.Loop = Task.Run(() => RunAsync(account, runner), CancellationToken.None);
            }
        }

        return Task.CompletedTask;
    }

    public async Task StopAccountAsync(AccountId account, AccountStopReason reason, CancellationToken cancellationToken = default)
    {
        Runner? runner;
        lock (_gate)
        {
            _runners.Remove(account, out runner);
        }

        if (runner is not null)
        {
            await runner.Stop.CancelAsync();
            await runner.Loop;
            runner.Stop.Dispose();
        }

        if (reason == AccountStopReason.Disabled)
        {
            Publish(new AccountSyncStatus { Account = account, State = AccountSyncState.Disabled });
        }
        else
        {
            lock (_gate)
            {
                _statuses.Remove(account);
            }
        }
    }

    public void SyncNow(AccountId account) => ActorOf(account)?.SyncNow();

    public void Retry(AccountId account) => ActorOf(account)?.Retry();

    public void SettingsChanged(AccountId account) => ActorOf(account)?.SettingsChanged();

    /// <summary>
    /// 寄送工作者回報帳號的 SMTP 驗證失敗（重試已經用完，或寄信的憑證無法取得）：帳號依錯誤進入需要重新授權等狀態；
    /// 詳見 <see cref="IAccountSyncActor.OutgoingAuthenticationFailed"/>。帳號的同步執行者沒有在執行時不做任何事。
    /// </summary>
    public void OutgoingAuthenticationFailed(AccountId account, MailError failure) => ActorOf(account)?.OutgoingAuthenticationFailed(failure);

    /// <summary>
    /// 請帳號的同步執行者執行寄出類工作（詳見 <see cref="IAccountSyncActor.WakeOutbound"/>）；
    /// 帳號的執行者沒有在執行（停用、移除或尚未啟動）時不做任何事，執行者下次啟動時會先檢查一次。
    /// </summary>
    public void WakeOutbound(AccountId account) => ActorOf(account)?.WakeOutbound();

    public void SystemResumed()
    {
        foreach (IAccountSyncActor actor in Actors())
        {
            actor.ConnectionsMayBeStale();
        }
    }

    /// <summary>
    /// 在帳號的下載連線上執行一個下載工作（內文與附件的下載政策使用的入口）；詳見 <see cref="IAccountSyncActor.RunDownloadAsync"/>。
    /// </summary>
    /// <exception cref="InvalidOperationException">帳號的同步執行者沒有在執行（停用、移除或尚未啟動）。</exception>
    public Task<T> RunDownloadAsync<T>(AccountId account, DownloadPriority priority, Func<ImapSession, CancellationToken, Task<T>> work, CancellationToken cancellationToken = default) =>
        (ActorOf(account) ?? throw new InvalidOperationException("The account has no running sync actor."))
            .RunDownloadAsync(priority, work, cancellationToken);

    /// <summary>
    /// 在帳號的命令連線上立即執行一個資料夾命令（資料夾與標籤管理的入口）；詳見 <see cref="IAccountSyncActor.RunFolderCommandAsync{T}"/>。
    /// </summary>
    /// <exception cref="MailErrorException">帳號的同步執行者沒有在執行（停用、移除或尚未啟動），命令沒有送出。</exception>
    public Task<T> RunFolderCommandAsync<T>(AccountId account, Func<ImapSession, CancellationToken, Task<T>> command, CancellationToken cancellationToken = default) =>
        ActorOf(account) is { } actor
            ? actor.RunFolderCommandAsync(command, cancellationToken)
            : Task.FromException<T>(new MailErrorException(new MailError(MailErrorReason.Unreachable, "FOLDER COMMAND account not syncing")));

    /// <summary>
    /// 遠端搜尋：在帳號的命令連線上以條件搜尋一個資料夾；詳見 <see cref="IAccountSyncActor.SearchRemoteAsync"/>。
    /// </summary>
    /// <exception cref="MailErrorException">帳號的同步執行者沒有在執行（停用、移除或尚未啟動），命令沒有送出。</exception>
    public Task<RemoteFolderHits> SearchRemoteAsync(AccountId account, FolderId folder, MailKit.Search.SearchQuery query, CancellationToken cancellationToken = default) =>
        ActorOf(account) is { } actor
            ? actor.SearchRemoteAsync(folder, query, cancellationToken)
            : Task.FromException<RemoteFolderHits>(NotSyncing());

    /// <summary>
    /// 遠端搜尋：把命中的 UID 帶進本機；詳見 <see cref="IAccountSyncActor.BringInRemoteHitsAsync"/>。
    /// </summary>
    /// <exception cref="MailErrorException">帳號的同步執行者沒有在執行（停用、移除或尚未啟動），命令沒有送出。</exception>
    public Task<RemoteBringInResult> BringInRemoteHitsAsync(AccountId account, FolderId folder, uint uidValidity, IReadOnlyList<uint> uids, CancellationToken cancellationToken = default) =>
        ActorOf(account) is { } actor
            ? actor.BringInRemoteHitsAsync(folder, uidValidity, uids, cancellationToken)
            : Task.FromException<RemoteBringInResult>(NotSyncing());

    private static MailErrorException NotSyncing() => new(new MailError(MailErrorReason.Unreachable, "REMOTE SEARCH account not syncing"));

    /// <summary>執行一個帳號的同步執行者；它擲出未預期的例外時記錄、等待後以新的實例重新啟動。</summary>
    private async Task RunAsync(AccountId account, Runner runner)
    {
        CancellationToken stop = runner.Stop.Token;

        // 以帳號的種類分流：本機封存沒有伺服器，不論從哪個入口要求啟動都不建立執行者、不發布狀態
        if (await IsLocalArchiveAsync(account, stop))
        {
            return;
        }

        while (!stop.IsCancellationRequested)
        {
            await using IAccountSyncActor actor = _createActor(account, status => OnStatus(runner, status));
            runner.Actor = actor;
            try
            {
                await actor.RunAsync(stop);
                return;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // 執行者的任何未預期例外都不能結束程序；記錄後重新啟動
            catch (Exception exception)
#pragma warning restore CA1031
            {
                runner.Crashes++;
                TimeSpan delay = SyncBackoff.Restart(runner.Crashes);
                ActorCrashed(_logger, exception, account.Value, runner.Crashes, delay);

                // 先開始計時再發布：看到狀態的人推進時間時，計時一定已經存在
                Task restart = Task.Delay(delay, _time, stop);
                Publish(new AccountSyncStatus
                {
                    Account = account,
                    State = AccountSyncState.Offline,
                    NextAttemptAt = _time.GetUtcNow() + delay,
                    LastFullRoundCompletedAt = StatusOf(account)?.LastFullRoundCompletedAt,
                });
                try
                {
                    await restart;
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    return;
                }
            }
        }
    }

    /// <summary>執行者發布的狀態：完成完整的一輪之後，重新啟動的間隔重新計算。</summary>
    private void OnStatus(Runner runner, AccountSyncStatus status)
    {
        if (status.LastFullRoundCompletedAt is not null)
        {
            runner.Crashes = 0;
        }

        Publish(status);
    }

    private void Publish(AccountSyncStatus status)
    {
        Action<AccountSyncStatus>[] handlers;
        lock (_gate)
        {
            _statuses[status.Account] = status;
            handlers = [.. _handlers];
        }

        foreach (Action<AccountSyncStatus> handler in handlers)
        {
            try
            {
                handler(status);
            }
#pragma warning disable CA1031 // 訂閱者的例外記錄後忽略，不影響同步與其他訂閱者
            catch (Exception exception)
#pragma warning restore CA1031
            {
                HandlerFailed(_logger, exception);
            }
        }
    }

    private void NetworkChanged(bool available)
    {
        if (!available)
        {
            return;
        }

        // 網路恢復：重設退避並捨棄可能已失效的連線
        foreach (IAccountSyncActor actor in Actors())
        {
            actor.ConnectionsMayBeStale();
        }
    }

    /// <summary>還原後的暫停解除：在背景啟動所有啟用的帳號（處理常式必須立即返回）。</summary>
    private void HoldChanged(RestoreHoldState state)
    {
        if (!state.IsHeld)
        {
            _ = Task.Run(StartEnabledAccountsAsync, CancellationToken.None);
        }
    }

    private async Task StartEnabledAccountsAsync()
    {
        try
        {
            List<long> enabled = await _reader.ReadAsync(
                (connection, transaction) => connection.Query<long>("SELECT id FROM account WHERE enabled = 1 AND kind = 'server' ORDER BY id", transaction: transaction).AsList(),
                CancellationToken.None);
            foreach (long id in enabled)
            {
                await StartAccountAsync(new AccountId(id));
            }
        }
#pragma warning disable CA1031 // 讀取失敗（例如應用程式正在結束）不能讓背景的工作以未觀察的例外結束；下次啟動時照常啟動
        catch (Exception exception)
#pragma warning restore CA1031
        {
            ReleasedStartFailed(_logger, exception);
        }
    }

    private async Task<bool> IsLocalArchiveAsync(AccountId account, CancellationToken cancellationToken)
    {
        try
        {
            return await _reader.ReadAsync(
                (connection, transaction) => connection.ExecuteScalar<long>(
                    "SELECT EXISTS (SELECT 1 FROM account WHERE id = @Id AND kind = 'local_archive')",
                    new { Id = account.Value },
                    transaction) != 0,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return true;
        }
#pragma warning disable CA1031 // 讀不到帳號的種類時照常建立執行者：執行者自己讀取帳號時的失敗由重新啟動的規則處理
        catch (Exception exception)
#pragma warning restore CA1031
        {
            AccountKindUnreadable(_logger, exception, account.Value);
            return false;
        }
    }

    private IAccountSyncActor? ActorOf(AccountId account)
    {
        lock (_gate)
        {
            return _runners.GetValueOrDefault(account)?.Actor;
        }
    }

    private List<IAccountSyncActor> Actors()
    {
        lock (_gate)
        {
            return [.. _runners.Values.Select(runner => runner.Actor).OfType<IAccountSyncActor>()];
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The sync actor of account {AccountId} failed unexpectedly ({Crashes} time(s) in a row); it restarts in {Delay}")]
    private static partial void ActorCrashed(ILogger logger, Exception exception, long accountId, int crashes, TimeSpan delay);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The kind of account {AccountId} could not be read before starting its sync actor; the actor starts as usual")]
    private static partial void AccountKindUnreadable(ILogger logger, Exception exception, long accountId);

    [LoggerMessage(Level = LogLevel.Error, Message = "An account status handler threw; the status was still delivered to the other handlers")]
    private static partial void HandlerFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The accounts could not be started after the restore hold was released; they start at the next launch")]
    private static partial void ReleasedStartFailed(ILogger logger, Exception exception);

    /// <summary>一個帳號的執行者與它的重新啟動狀態。</summary>
    private sealed class Runner
    {
        private IAccountSyncActor? _actor;

        public CancellationTokenSource Stop { get; } = new();

        public Task Loop { get; set; } = Task.CompletedTask;

        /// <summary>目前的執行者；控制要求從其他執行緒讀取。</summary>
        public IAccountSyncActor? Actor
        {
            get => Volatile.Read(ref _actor);
            set => Volatile.Write(ref _actor, value);
        }

        /// <summary>連續擲出未預期例外的次數；只在執行者沒有執行時遞增。</summary>
        public int Crashes { get; set; }
    }

    private sealed class Subscription(Action dispose) : IDisposable
    {
        private Action? _dispose = dispose;

        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }
}
