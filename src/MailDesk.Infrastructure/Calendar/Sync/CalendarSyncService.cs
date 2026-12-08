using MailDesk.Core.Accounts;
using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Restore;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Dav;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Sync;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Calendar.Sync;

/// <summary>通知同步有新的待送出的意圖。</summary>
public interface ICalendarSyncTrigger
{
    /// <summary>帳號有新的待送出的意圖：叫醒它的同步。</summary>
    void ChangesQueued(AccountId account);
}

/// <summary>
/// 行事曆同步：開啟與關閉、每個開啟的帳號一個依序的迴圈（不與郵件的同步執行者共用），每一輪重新列出行事曆、
/// 逐一同步（同步報告、退回 <c>getctag</c> 與 <c>getetag</c> 的比對、<c>calendar-multiget</c> 每批 50 個），再依建立的順序送出意圖。
/// </summary>
/// <remarks>
/// <para>
/// 時機：開啟後立即；之後每 15 分鐘；開啟行事曆檢視而上次同步超過 2 分鐘；使用者立即同步；收到含行事曆部分的新郵件（同一個帳號每分鐘最多一次）；
/// 有待送出的意圖；網路恢復與系統從睡眠恢復。錯誤只影響行事曆同步：網路與伺服器的暫時錯誤依退避重試（<c>Retry-After</c> 最多 1 小時），
/// 帳密被拒依驗證的重試規則之後需要重新登入，一個行事曆的資料錯誤不影響其他行事曆。
/// </para>
/// <para>
/// 還原後的暫停期間不同步也不送出，解除時開始。帳號移除或停用時（以變更集得知）停止它的迴圈；資料由帳號的刪除連帶刪除。
/// 日誌只記錄帳號與行事曆的識別碼、步驟、狀態碼、數量與耗時。
/// </para>
/// </remarks>
public sealed partial class CalendarSyncService : ICalendarSync, ICalendarSyncTrigger, IAccountCredentialsListener, IHostedService, IAsyncDisposable
{
    /// <summary>成功之後到下一輪的間隔。</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    /// <summary>開啟行事曆檢視時，上次同步超過這個時間才同步。</summary>
    public static readonly TimeSpan ViewStaleness = TimeSpan.FromMinutes(2);

    /// <summary>收到含行事曆部分的新郵件時，同一個帳號兩次同步的最短間隔。</summary>
    public static readonly TimeSpan MailThrottle = TimeSpan.FromMinutes(1);

    /// <summary><c>Retry-After</c> 的上限。</summary>
    public static readonly TimeSpan RetryAfterCeiling = TimeSpan.FromHours(1);

    /// <summary>以 <c>calendar-multiget</c> 讀取時每批的數量。</summary>
    public const int MultigetBatchSize = 50;

    /// <summary>帳密被拒之後的重試間隔：之後仍被拒就需要重新登入。</summary>
    private static readonly TimeSpan[] CredentialRetries = [TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(120)];

    /// <summary>帳密被拒的重試算在同一段事件中的期間。</summary>
    private static readonly TimeSpan CredentialEpisode = TimeSpan.FromMinutes(10);

    private readonly CalendarStore _store;
    private readonly DavConnector _connector;
    private readonly ICalendarAccountAccess _access;
    private readonly CalendarChangeSender _sender;
    private readonly IChangeSetFeed? _feed;
    private readonly IRestoreHold? _hold;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Func<double> _random;
    private readonly Lock _gate = new();
    private readonly Dictionary<long, AccountState> _accounts = [];
    private readonly CancellationTokenSource _shutdown = new();
    private IDisposable? _feedSubscription;
    private IDisposable? _holdSubscription;
    private bool _started;
    private bool _disposed;

    public CalendarSyncService(
        CalendarStore store,
        DavConnector connector,
        ICalendarAccountAccess access,
        CalendarChangeSender sender,
        TimeProvider time,
        ILogger<CalendarSyncService> logger,
        IChangeSetFeed? feed = null,
        IRestoreHold? hold = null,
        Func<double>? random = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(connector);
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _store = store;
        _connector = connector;
        _access = access;
        _sender = sender;
        _time = time;
        _logger = logger;
        _feed = feed;
        _hold = hold;
        _random = random ?? Random.Shared.NextDouble;
    }

    public event EventHandler? StatusChanged;

    /// <summary>開始同步所有開啟的帳號（應用程式啟動、資料庫移轉之後）。只有第一次呼叫有作用。</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_started || _disposed)
            {
                return;
            }

            _started = true;
        }

        _feedSubscription = _feed?.Subscribe(OnChangeSet);
        _holdSubscription = _hold?.Subscribe(_ => WakeAll(resetBackoff: false));
        foreach (AccountId account in await _store.GetEnabledAccountsAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await _store.IsAccountActiveAsync(account, cancellationToken).ConfigureAwait(false))
            {
                EnsureLoop(account);
            }
        }
    }

    public async Task<bool> IsEnabledAsync(AccountId account, CancellationToken cancellationToken = default) =>
        (await _store.GetSettingsAsync(account, cancellationToken).ConfigureAwait(false))?.Enabled == true;

    public async Task<CalendarEnableResult> EnableAsync(AccountId account, Uri? userUrl, string? confirmedHost, CancellationToken cancellationToken = default)
    {
        if (userUrl is not null && !(userUrl.IsAbsoluteUri && userUrl.Scheme == Uri.UriSchemeHttps))
        {
            return new CalendarEnableResult(CalendarEnableOutcome.HttpsRequired);
        }

        CalendarAccountSettings? settings = await _store.GetSettingsAsync(account, cancellationToken).ConfigureAwait(false);
        if (settings is null)
        {
            return new CalendarEnableResult(CalendarEnableOutcome.AccountUnavailable);
        }

        if (settings.Enabled)
        {
            return new CalendarEnableResult(CalendarEnableOutcome.AlreadyEnabled);
        }

        if (_hold?.IsHeld == true)
        {
            return new CalendarEnableResult(CalendarEnableOutcome.PausedAfterRestore);
        }

        CalendarAccountConnection connection = await _access.GetAsync(account, cancellationToken).ConfigureAwait(false);
        if (connection.Failure is { } failure || connection.Authentication is null)
        {
            return new CalendarEnableResult(connection.Failure ?? CalendarEnableOutcome.AccountUnavailable);
        }

        DavDiscovery discovery;
        try
        {
            discovery = await _connector.DiscoverAsync(
                new DavDiscoveryRequest(DavServiceKind.CalDav, userUrl ?? connection.Endpoint, connection.Domain) { CollectionProperties = CalDavCalendars.Properties, ConfirmedHost = confirmedHost },
                connection.Authentication,
                connection.TrustedCertificates,
                cancellationToken).ConfigureAwait(false);
        }
        catch (DavException ex)
        {
            CalendarEnableOutcome outcome = EnableFailure(ex);
            EnableFailed(_logger, account.Value, ex.Failure);
            return new CalendarEnableResult(outcome) { Certificate = ex.Error.Certificate, Host = ex.Host };
        }

        IReadOnlyList<ListedCalendar> calendars = CalDavCalendars.From(discovery, connection.Provider, connection.Address);
        if (!await _store.EnableAsync(account, new CalendarAccountSettings(true, discovery.Start, userUrl), calendars, cancellationToken).ConfigureAwait(false))
        {
            return new CalendarEnableResult(CalendarEnableOutcome.AccountUnavailable);
        }

        if (IsStarted)
        {
            EnsureLoop(account);
        }

        RaiseStatus();
        return new CalendarEnableResult(CalendarEnableOutcome.Enabled, calendars.Count);
    }

    public Task<CalendarDisableImpact> GetDisableImpactAsync(AccountId account, CancellationToken cancellationToken = default) =>
        _store.GetDisableImpactAsync(account, cancellationToken);

    public async Task DisableAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        await StopLoopAsync(account).ConfigureAwait(false);
        AccountState state = State(account);
        await state.Round.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _store.DisableAsync(account, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            state.Round.Release();
        }

        lock (_gate)
        {
            _accounts.Remove(account.Value);
        }

        RaiseStatus();
    }

    public void SyncNow(AccountId? account = null)
    {
        foreach (AccountState state in Targets(account))
        {
            state.ResetBackoff(clearBlock: true);
            state.Wake.Set();
        }
    }

    /// <summary>重新授權之後立即以新的帳密重試，解除帳密被拒與需要重新登入的狀態。</summary>
    public void CredentialsReplaced(AccountId account) => SyncNow(account);

    public void ViewOpened()
    {
        DateTimeOffset now = _time.GetUtcNow();
        foreach (AccountState state in Targets(null))
        {
            if (state.LastCompletedAt is not { } last || now - last > ViewStaleness)
            {
                state.Wake.Set();
            }
        }
    }

    public void CalendarMailArrived(AccountId account)
    {
        DateTimeOffset now = _time.GetUtcNow();
        foreach (AccountState state in Targets(account))
        {
            if (state.TryThrottleMail(now, MailThrottle))
            {
                state.Wake.Set();
            }
        }
    }

    public void ConnectivityRestored() => WakeAll(resetBackoff: true);

    public void ChangesQueued(AccountId account)
    {
        foreach (AccountState state in Targets(account))
        {
            state.Wake.Set();
        }
    }

    public IReadOnlyList<CalendarSyncStatus> GetStatuses()
    {
        lock (_gate)
        {
            return [.. _accounts.Values.Select(state => state.Status())];
        }
    }

    /// <summary>
    /// 立即執行一輪（不經過排程）並傳回之後的狀態：重新列出行事曆、同步每個行事曆、送出待送出的意圖。
    /// 同一個帳號同時只有一輪；迴圈正在執行時等它結束。連續失敗與帳密被拒的計數照常累積（使用者的立即同步是 <see cref="SyncNow"/>）。
    /// </summary>
    public async Task<CalendarSyncStatus> RunOnceAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        AccountState state = State(account);
        await RunRoundAsync(state, cancellationToken).ConfigureAwait(false);
        return state.Status();
    }

    /// <summary>主機停止時停止所有迴圈；進行中的請求被取消，已寫入的資料保留。</summary>
    public async Task StopAsync(CancellationToken cancellationToken) => await DisposeAsync().ConfigureAwait(false);

    public async ValueTask DisposeAsync()
    {
        List<AccountState> states;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            states = [.. _accounts.Values];
        }

        _feedSubscription?.Dispose();
        _holdSubscription?.Dispose();
        await _shutdown.CancelAsync().ConfigureAwait(false);
        foreach (AccountState state in states)
        {
            await state.StopAsync().ConfigureAwait(false);
        }

        _shutdown.Dispose();
    }

    private bool IsStarted
    {
        get
        {
            lock (_gate)
            {
                return _started && !_disposed;
            }
        }
    }

    private AccountState State(AccountId account)
    {
        lock (_gate)
        {
            if (!_accounts.TryGetValue(account.Value, out AccountState? state))
            {
                state = new AccountState(account);
                _accounts[account.Value] = state;
            }

            return state;
        }
    }

    private List<AccountState> Targets(AccountId? account)
    {
        lock (_gate)
        {
            return account is { } one
                ? _accounts.TryGetValue(one.Value, out AccountState? state) ? [state] : []
                : [.. _accounts.Values];
        }
    }

    private void WakeAll(bool resetBackoff)
    {
        foreach (AccountState state in Targets(null))
        {
            if (resetBackoff)
            {
                state.ResetBackoff(clearBlock: false);
            }

            state.Wake.Set();
        }
    }

    private void EnsureLoop(AccountId account)
    {
        AccountState state = State(account);
        lock (_gate)
        {
            if (_disposed || state.Loop is not null)
            {
                return;
            }

            state.Cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
            CancellationToken token = state.Cancellation.Token;
            state.Loop = Task.Run(() => LoopAsync(state, token), CancellationToken.None);
        }

        LoopStarted(_logger, account.Value);
    }

    private async Task StopLoopAsync(AccountId account)
    {
        AccountState? state;
        lock (_gate)
        {
            _accounts.TryGetValue(account.Value, out state);
        }

        if (state is not null)
        {
            await state.StopAsync().ConfigureAwait(false);
            LoopStopped(_logger, account.Value);
        }
    }

    private async Task LoopAsync(AccountState state, CancellationToken cancellationToken)
    {
        int crashes = 0;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                if (_hold?.IsHeld == true)
                {
                    state.SetState(CalendarSyncState.PausedAfterRestore, null);
                    RaiseStatus();
                    await state.Wake.WaitAsync(Timeout.InfiniteTimeSpan, _time, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (state.IsBlocked)
                {
                    await state.Wake.WaitAsync(Timeout.InfiniteTimeSpan, _time, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                // 退避中只有使用者立即同步與網路恢復可以提前；其他的叫醒（開啟檢視、新郵件、新意圖、暫停解除）等完剩下的時間
                if (state.BackoffRemaining(_time.GetUtcNow()) is { } remaining)
                {
                    await state.Wake.WaitAsync(remaining, _time, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                TimeSpan? delay;
                try
                {
                    delay = await RunRoundAsync(state, cancellationToken).ConfigureAwait(false);
                    crashes = 0;
                }
#pragma warning disable CA1031 // 迴圈不能因為未預期的例外而結束：記錄之後依重新啟動的間隔再試，與郵件同步的監督者相同
                catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    crashes++;
                    delay = SyncBackoff.Restart(crashes);
                    RoundCrashed(_logger, state.Account.Value, crashes, ex);
                    state.Failed(CalendarSyncState.Waiting, new MailError(MailErrorReason.ServerFailure, "unexpected"), _time.GetUtcNow() + delay.Value);
                    RaiseStatus();
                }

                if (delay is null)
                {
                    break;
                }

                await state.Wake.WaitAsync(delay.Value, _time, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 停止或結束應用程式
        }
    }

    /// <summary>執行一輪並更新狀態；傳回到下一輪的等待時間，同步已關閉或帳號已不存在時為 <see langword="null"/>（迴圈結束）。</summary>
    private async Task<TimeSpan?> RunRoundAsync(AccountState state, CancellationToken cancellationToken)
    {
        await state.Round.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            state.SetState(CalendarSyncState.Syncing, null);
            RaiseStatus();
            long started = _time.GetTimestamp();
            RoundResult result;
            try
            {
                result = await RoundAsync(state.Account, cancellationToken).ConfigureAwait(false);
            }
            catch (DavException ex)
            {
                result = Classify(ex);
            }

            TimeSpan? delay = Apply(state, result);
            long elapsed = (long)_time.GetElapsedTime(started).TotalMilliseconds;
            RoundFinished(_logger, state.Account.Value, result.Kind, result.Error?.Reason, elapsed);
            RaiseStatus();
            return delay;
        }
        finally
        {
            state.Round.Release();
        }
    }

    private async Task<RoundResult> RoundAsync(AccountId account, CancellationToken cancellationToken)
    {
        CalendarAccountSettings? settings = await _store.GetSettingsAsync(account, cancellationToken).ConfigureAwait(false);
        if (settings is not { Enabled: true, ServiceUrl: { } service } || !await _store.IsAccountActiveAsync(account, cancellationToken).ConfigureAwait(false))
        {
            return RoundResult.Disabled;
        }

        if (_hold?.IsHeld == true)
        {
            return RoundResult.Held;
        }

        CalendarAccountConnection connection = await _access.GetAsync(account, cancellationToken).ConfigureAwait(false);
        if (connection.Authentication is not { } authentication)
        {
            return connection.Failure == CalendarEnableOutcome.AuthorizationRequired
                ? new RoundResult(RoundKind.NeedsSignIn, new MailError(MailErrorReason.ScopeNotGranted, "calendar-access"))
                : new RoundResult(RoundKind.Failed, new MailError(MailErrorReason.ProtocolDisabled, "calendar-account"));
        }

        // 每一輪從保存的起點重新探索：新增與消失的行事曆、還原之後設定開啟但還沒有行事曆的帳號都由此處理
        DavDiscovery discovery = await _connector.DiscoverAsync(
            new DavDiscoveryRequest(DavServiceKind.CalDav, service, null) { CollectionProperties = CalDavCalendars.Properties },
            authentication,
            connection.TrustedCertificates,
            cancellationToken).ConfigureAwait(false);
        await _store.ReconcileAsync(account, CalDavCalendars.From(discovery, connection.Provider, connection.Address), cancellationToken).ConfigureAwait(false);

        using DavClient client = _connector.Open(DavServiceKind.CalDav, discovery.Start, authentication, connection.TrustedCertificates);
        MailError? calendarError = null;
        foreach (StoredCalendar calendar in await _store.GetCalendarsAsync(account, cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await SyncCalendarAsync(client, calendar, cancellationToken).ConfigureAwait(false);
            }
            catch (DavException ex) when (ex.Failure == DavFailure.NotFound)
            {
                CalendarVanished(_logger, account.Value, calendar.Id.Value);
                await _store.DeleteCalendarAsync(calendar.Id, cancellationToken).ConfigureAwait(false);
            }
            catch (DavException ex) when (!IsAccountLevel(ex.Failure))
            {
                // 一個行事曆的資料錯誤不影響其他行事曆
                CalendarFailed(_logger, account.Value, calendar.Id.Value, ex.Failure, ex.StatusCode);
                calendarError = ex.Error;
            }
        }

        if (_hold?.IsHeld == true)
        {
            return RoundResult.Held;
        }

        CalendarSendResult sent = await _sender.SendAsync(account, client, cancellationToken).ConfigureAwait(false);
        return sent.Stop switch
        {
            CalendarSendStop.Transient => new RoundResult(RoundKind.Transient, sent.Error, sent.RetryAfter),
            CalendarSendStop.CredentialRejected => new RoundResult(RoundKind.CredentialRejected, sent.Error),
            CalendarSendStop.Held => RoundResult.Held,
            _ => calendarError is null ? RoundResult.Succeeded : new RoundResult(RoundKind.CalendarFailed, calendarError),
        };
    }

    private async Task SyncCalendarAsync(DavClient client, StoredCalendar calendar, CancellationToken cancellationToken)
    {
        long started = _time.GetTimestamp();
        IReadOnlyDictionary<Uri, string> known = await _store.GetKnownETagsAsync(calendar.Id, cancellationToken).ConfigureAwait(false);
        DavChanges changes = await client.GetChangesAsync(
            new DavCollectionState(calendar.Href, calendar.SyncToken, calendar.CTag, calendar.SupportsSyncReport),
            known,
            cancellationToken).ConfigureAwait(false);
        Dictionary<string, string?> listed = changes.Changed.ToDictionary(member => member.Href.AbsoluteUri, member => member.ETag, StringComparer.Ordinal);
        var removed = new List<Uri>(changes.Removed);
        int fetched = 0;
        await foreach (IReadOnlyList<DavFetchedResource> batch in client.FetchAsync(calendar.Href, [.. changes.Changed.Select(member => member.Href)], MultigetBatchSize, cancellationToken).ConfigureAwait(false))
        {
            var resources = new List<ServerResource>(batch.Count);
            foreach (DavFetchedResource item in batch)
            {
                if (item.Status == DavFetchStatus.Missing)
                {
                    removed.Add(item.Href);
                    continue;
                }

                // 讀取的回應沒有 ETag 時用列出時的；都沒有就無法在之後比對與寫回，這一輪略過，下一輪再取
                if ((item.ETag ?? listed.GetValueOrDefault(item.Href.AbsoluteUri)) is not { } etag)
                {
                    continue;
                }

                resources.Add(new ServerResource(item.Href, etag, item.Status == DavFetchStatus.Fetched ? item.Content : null));
            }

            await _store.WriteServerResourcesAsync(calendar.Id, calendar.Account, resources, cancellationToken).ConfigureAwait(false);
            fetched += resources.Count;
        }

        int deleted = await _store.RemoveServerResourcesAsync(calendar.Id, removed, cancellationToken).ConfigureAwait(false);
        await _store.SaveSyncStateAsync(calendar.Id, changes.SyncToken, changes.CTag, changes.SyncCollectionSupported, cancellationToken).ConfigureAwait(false);
        long elapsed = (long)_time.GetElapsedTime(started).TotalMilliseconds;
        CalendarSynced(_logger, calendar.Account.Value, calendar.Id.Value, changes.Source, fetched, deleted, elapsed);
    }

    /// <summary>依這一輪的結果更新狀態，傳回到下一輪的等待時間；迴圈要結束時為 <see langword="null"/>。</summary>
    private TimeSpan? Apply(AccountState state, RoundResult result)
    {
        DateTimeOffset now = _time.GetUtcNow();
        switch (result.Kind)
        {
            case RoundKind.Succeeded:
                state.Succeeded(now);
                return Interval;
            case RoundKind.Disabled:
                state.SetState(CalendarSyncState.Disabled, null);
                return null;
            case RoundKind.Held:
                state.SetState(CalendarSyncState.PausedAfterRestore, null);
                return Timeout.InfiniteTimeSpan;
            case RoundKind.CalendarFailed:
                state.Failed(CalendarSyncState.Idle, result.Error, now + Interval);
                return Interval;
            case RoundKind.Transient:
                {
                    int failures = state.ConsecutiveFailures + 1;
                    TimeSpan delay = result.RetryAfter is { } after && after > TimeSpan.Zero
                        ? after < RetryAfterCeiling ? after : RetryAfterCeiling
                        : SyncBackoff.Account(failures, _random());
                    state.Failed(CalendarSyncState.Waiting, result.Error, now + delay);
                    return delay;
                }

            case RoundKind.CredentialRejected:
                {
                    int attempt = state.CredentialRejected(now, CredentialEpisode);
                    bool token = _access.UsesAccessToken(state.Account);
                    if (attempt == 1 || token)
                    {
                        // access token 被拒時丟棄快取；下一次的請求取得新的權杖（密碼類帳號沒有作用）
                        _access.RejectToken(state.Account);
                    }

                    // access token 被拒的第一次立即以新的權杖重做這一輪，不計入帳密被拒的重試；之後才等 30 秒、120 秒
                    int retry = token ? attempt - 1 : attempt;
                    if (retry == 0)
                    {
                        state.Failed(CalendarSyncState.Waiting, result.Error, now);
                        return TimeSpan.Zero;
                    }

                    if (retry <= CredentialRetries.Length)
                    {
                        TimeSpan delay = CredentialRetries[retry - 1];
                        state.Failed(CalendarSyncState.Waiting, result.Error, now + delay);
                        return delay;
                    }

                    state.Failed(CalendarSyncState.NeedsSignIn, result.Error, null);
                    state.Block();
                    return Timeout.InfiniteTimeSpan;
                }

            case RoundKind.NeedsSignIn:
                state.Failed(CalendarSyncState.NeedsSignIn, result.Error, null);
                state.Block();
                return Timeout.InfiniteTimeSpan;
            default:
                state.Failed(CalendarSyncState.Failed, result.Error, null);
                state.Block();
                return Timeout.InfiniteTimeSpan;
        }
    }

    private static RoundResult Classify(DavException ex) => ex.Failure switch
    {
        DavFailure.Network or DavFailure.ServerUnavailable => new RoundResult(RoundKind.Transient, ex.Error, ex.RetryAfter),
        DavFailure.CredentialRejected when ex.Error.Reason == MailErrorReason.ScopeNotGranted => new RoundResult(RoundKind.NeedsSignIn, ex.Error),
        DavFailure.CredentialRejected => new RoundResult(RoundKind.CredentialRejected, ex.Error),
        _ => new RoundResult(RoundKind.Failed, ex.Error),
    };

    /// <summary>影響整個帳號的失敗（連線、驗證、來源與憑證）；其他失敗只影響發生的那個行事曆。</summary>
    private static bool IsAccountLevel(DavFailure failure) => failure is DavFailure.Network or DavFailure.ServerUnavailable
        or DavFailure.CredentialRejected or DavFailure.CertificateUntrusted or DavFailure.HttpsRequired or DavFailure.OutsideOrigin
        or DavFailure.TooManyRedirects;

    private static CalendarEnableOutcome EnableFailure(DavException ex) => ex.Failure switch
    {
        DavFailure.HttpsRequired => CalendarEnableOutcome.HttpsRequired,
        DavFailure.Network or DavFailure.ServerUnavailable => CalendarEnableOutcome.Unreachable,
        DavFailure.CredentialRejected when ex.Error.Reason == MailErrorReason.ScopeNotGranted => CalendarEnableOutcome.AuthorizationRequired,
        DavFailure.CredentialRejected => CalendarEnableOutcome.CredentialRejected,
        DavFailure.CertificateUntrusted => CalendarEnableOutcome.CertificateUntrusted,
        DavFailure.HostConfirmationRequired => CalendarEnableOutcome.HostConfirmationRequired,
        _ => CalendarEnableOutcome.ServiceNotFound,
    };

    private void OnChangeSet(ChangeSet changes)
    {
        if (changes.Accounts.Count == 0)
        {
            return;
        }

        // 處理常式在寫入者的執行緒上：只排入檢查，不等待
        AccountId[] accounts = [.. changes.Accounts];
        _ = Task.Run(() => CheckAccountsAsync(accounts), CancellationToken.None);
    }

    /// <summary>帳號移除、停用或啟用之後：停止或開始它的迴圈。</summary>
    private async Task CheckAccountsAsync(AccountId[] accounts)
    {
        try
        {
            foreach (AccountId account in accounts)
            {
                bool enabled = (await _store.GetSettingsAsync(account, _shutdown.Token).ConfigureAwait(false))?.Enabled == true
                    && await _store.IsAccountActiveAsync(account, _shutdown.Token).ConfigureAwait(false);
                if (enabled && IsStarted)
                {
                    // 帳號的設定改變（例如重新輸入密碼或重新授權）之後，需要重新登入的停止解除並再試一次
                    EnsureLoop(account);
                    foreach (AccountState state in Targets(account).Where(state => state.IsBlocked))
                    {
                        state.ResetBackoff(clearBlock: true);
                        state.Wake.Set();
                    }
                }
                else if (!enabled)
                {
                    await StopLoopAsync(account).ConfigureAwait(false);
                    lock (_gate)
                    {
                        _accounts.Remove(account.Value);
                    }

                    RaiseStatus();
                }
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
            // 結束應用程式
        }
        catch (ObjectDisposedException)
        {
            // 結束應用程式時儲存已經關閉
        }
    }

    private void RaiseStatus() => StatusChanged?.Invoke(this, EventArgs.Empty);

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar sync loop started for account {AccountId}")]
    private static partial void LoopStarted(ILogger logger, long accountId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar sync loop stopped for account {AccountId}")]
    private static partial void LoopStopped(ILogger logger, long accountId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Calendar sync round of account {AccountId} failed unexpectedly ({Crashes} in a row); retrying later")]
    private static partial void RoundCrashed(ILogger logger, long accountId, int crashes, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Enabling calendar sync for account {AccountId} failed: {Failure}")]
    private static partial void EnableFailed(ILogger logger, long accountId, DavFailure failure);

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar sync round of account {AccountId} ended with {Result} ({Reason}) in {ElapsedMs} ms")]
    private static partial void RoundFinished(ILogger logger, long accountId, RoundKind result, MailErrorReason? reason, long elapsedMs);

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar {CalendarId} of account {AccountId} synced ({Source}): {Fetched} fetched, {Removed} removed in {ElapsedMs} ms")]
    private static partial void CalendarSynced(ILogger logger, long accountId, long calendarId, DavChangeSource source, int fetched, int removed, long elapsedMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Calendar {CalendarId} of account {AccountId} could not be synced: {Failure} (status {Status})")]
    private static partial void CalendarFailed(ILogger logger, long accountId, long calendarId, DavFailure failure, int? status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar {CalendarId} of account {AccountId} no longer exists on the server and was removed")]
    private static partial void CalendarVanished(ILogger logger, long accountId, long calendarId);

    private enum RoundKind
    {
        Succeeded,
        Disabled,
        Held,
        CalendarFailed,
        Transient,
        CredentialRejected,
        NeedsSignIn,
        Failed,
    }

    private sealed record RoundResult(RoundKind Kind, MailError? Error = null, TimeSpan? RetryAfter = null)
    {
        public static RoundResult Succeeded { get; } = new(RoundKind.Succeeded);

        public static RoundResult Disabled { get; } = new(RoundKind.Disabled);

        public static RoundResult Held { get; } = new(RoundKind.Held);
    }

    /// <summary>一個帳號的迴圈與狀態；狀態的欄位以自己的鎖保護。</summary>
    private sealed class AccountState(AccountId account)
    {
        private readonly Lock _lock = new();
        private CalendarSyncState _state = CalendarSyncState.Idle;
        private DateTimeOffset? _lastCompleted;
        private MailError? _error;
        private int _failures;
        private DateTimeOffset? _next;
        private bool _blocked;
        private DateTimeOffset? _backoffUntil;
        private int _credentialFailures;
        private DateTimeOffset? _credentialEpisode;
        private DateTimeOffset? _lastMailSync;

        public AccountId Account { get; } = account;

        public WakeSignal Wake { get; } = new();

        /// <summary>同一個帳號同時只有一輪。</summary>
        public SemaphoreSlim Round { get; } = new(1, 1);

        public CancellationTokenSource? Cancellation { get; set; }

        public Task? Loop { get; set; }

        public DateTimeOffset? LastCompletedAt
        {
            get
            {
                lock (_lock)
                {
                    return _lastCompleted;
                }
            }
        }

        public int ConsecutiveFailures
        {
            get
            {
                lock (_lock)
                {
                    return _failures;
                }
            }
        }

        public bool IsBlocked
        {
            get
            {
                lock (_lock)
                {
                    return _blocked;
                }
            }
        }

        public CalendarSyncStatus Status()
        {
            lock (_lock)
            {
                return new CalendarSyncStatus(Account, _state)
                {
                    LastCompletedAt = _lastCompleted,
                    Error = _error,
                    ConsecutiveFailures = _failures,
                    NextAttemptAt = _next,
                };
            }
        }

        public void SetState(CalendarSyncState state, DateTimeOffset? next)
        {
            lock (_lock)
            {
                _state = state;
                _next = next;
            }
        }

        public void Succeeded(DateTimeOffset now)
        {
            lock (_lock)
            {
                _state = CalendarSyncState.Idle;
                _lastCompleted = now;
                _error = null;
                _failures = 0;
                _next = now + Interval;
                _backoffUntil = null;
                _credentialFailures = 0;
                _credentialEpisode = null;
            }
        }

        public void Failed(CalendarSyncState state, MailError? error, DateTimeOffset? next)
        {
            lock (_lock)
            {
                _state = state;
                _error = error;
                _failures++;
                _next = next;
                _backoffUntil = state == CalendarSyncState.Waiting ? next : null;
            }
        }

        /// <summary>帳密被拒：傳回這段事件中的第幾次（與第一次相隔超過期間時重新計算）。</summary>
        public int CredentialRejected(DateTimeOffset now, TimeSpan episode)
        {
            lock (_lock)
            {
                if (_credentialEpisode is not { } first || now - first > episode)
                {
                    _credentialEpisode = now;
                    _credentialFailures = 0;
                }

                return ++_credentialFailures;
            }
        }

        public void Block()
        {
            lock (_lock)
            {
                _blocked = true;
            }
        }

        /// <summary>重設退避（連續失敗的計數與預定的重試時間）；<paramref name="clearBlock"/> 時也解除需要使用者動作的停止。</summary>
        public void ResetBackoff(bool clearBlock)
        {
            lock (_lock)
            {
                _failures = 0;
                _backoffUntil = null;
                if (clearBlock)
                {
                    _blocked = false;
                    _credentialFailures = 0;
                    _credentialEpisode = null;
                }
            }
        }

        /// <summary>退避中時到預定重試的剩餘時間；沒有在退避或已經到期時為 <see langword="null"/>。</summary>
        public TimeSpan? BackoffRemaining(DateTimeOffset now)
        {
            lock (_lock)
            {
                return _backoffUntil is { } until && until > now ? until - now : null;
            }
        }

        public bool TryThrottleMail(DateTimeOffset now, TimeSpan throttle)
        {
            lock (_lock)
            {
                if (_lastMailSync is { } last && now - last < throttle)
                {
                    return false;
                }

                _lastMailSync = now;
                return true;
            }
        }

        public async Task StopAsync()
        {
            CancellationTokenSource? cancellation;
            Task? loop;
            lock (_lock)
            {
                cancellation = Cancellation;
                loop = Loop;
                Cancellation = null;
                Loop = null;
            }

            if (cancellation is null)
            {
                return;
            }

            await cancellation.CancelAsync().ConfigureAwait(false);
            if (loop is not null)
            {
                await loop.ConfigureAwait(false);
            }

            cancellation.Dispose();
        }
    }
}

/// <summary>叫醒等待中的迴圈：等待在計時到期、被叫醒或取消時結束；等待之前的叫醒不會遺失。</summary>
internal sealed class WakeSignal
{
    private readonly Lock _gate = new();
    private TaskCompletionSource _signal = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Set()
    {
        lock (_gate)
        {
            _signal.TrySetResult();
        }
    }

    public async Task WaitAsync(TimeSpan timeout, TimeProvider time, CancellationToken cancellationToken)
    {
        Task signaled;
        lock (_gate)
        {
            signaled = _signal.Task;
        }

        if (!signaled.IsCompleted)
        {
            using var delay = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task timer = Task.Delay(timeout, time, delay.Token);
            await Task.WhenAny(signaled, timer).ConfigureAwait(false);
            await delay.CancelAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }

        lock (_gate)
        {
            if (_signal.Task.IsCompleted)
            {
                _signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
    }
}
