using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Restore;
using MailDesk.Core.Sending;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Sync;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sending.Transport;

/// <summary>
/// 寄送工作者（主機服務）：在背景依帳號逐筆提交待送出的寄送。
/// </summary>
/// <remarks>
/// <para>
/// 啟動時先把上一次執行結束時仍在提交中的寄送改為結果待確認（不自動重送），再開始處理。每個帳號是一個邏輯佇列：
/// 同一帳號一次只提交一筆、依建立的順序；不同帳號可以同時提交。每筆先以 <see cref="SubmissionService.BeginAsync"/>
/// 寫入提交中，再交給傳輸，結果一定以 <see cref="SubmissionService.RecordResultAsync"/> 寫入（它不接受取消）。
/// </para>
/// <para>
/// 不開始提交的情形：網路不可用；帳號需要重新授權、需要設定或已停用；帳號的連線設定無法使用；SMTP 驗證被拒之後的等待中。
/// 驗證被拒時寄送回到待送出而不計次，依同步的規則等 30 秒、再等 120 秒各重試一次，第三次被拒（或憑證無法取得）時
/// 回報給帳號狀態，由帳號進入需要重新授權等狀態，使用者完成對應的動作之後再提交。
/// </para>
/// <para>
/// 喚醒的時機：寄送的變動、帳號狀態改變、網路恢復、最早的下次嘗試時間與驗證重試的等待到期（以注入的時間來源計時）。
/// 關閉時不再開始新的提交；正在提交的寄送最多等 <see cref="ShutdownGrace"/>，仍未完成時中斷連線並結束，
/// 那筆寄送留在提交中，下次啟動時成為結果待確認。
/// </para>
/// <para>設定檔由備份還原而在暫停中時不開始任何提交（待送出的寄送留在待送出），暫停解除時喚醒。</para>
/// </remarks>
public sealed partial class SendingWorker : IHostedService, IAsyncDisposable
{
    /// <summary>關閉時等待正在提交的寄送完成的上限。</summary>
    public static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(10);

    /// <summary>讀取帳號的連線設定失敗（資料庫錯誤）之後，這麼久之後再試。</summary>
    public static readonly TimeSpan UnexpectedFailureDelay = TimeSpan.FromMinutes(1);

    private const string QueuedAccountsSql = $"SELECT DISTINCT account_id FROM submission WHERE state = '{SubmissionSql.Queued}' ORDER BY account_id";

    private readonly SubmissionService _submissions;
    private readonly SubmissionChangeNotifier _changes;
    private readonly ISubmissionTransport _transport;
    private readonly IAccountSettingsStore _settings;
    private readonly IStorageReader _reader;
    private readonly INetworkAvailability _network;
    private readonly IMailSyncService? _accounts;
    private readonly Action<AccountId, MailError>? _reportAuthenticationFailure;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly IRestoreHold? _restoreHold;

    private readonly Lock _gate = new();
    private readonly Dictionary<AccountId, Lane> _lanes = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationTokenSource _abort = new();
    private TaskCompletionSource _signal = NewSignal();
    private IDisposable? _accountSubscription;
    private IDisposable? _networkSubscription;
    private IDisposable? _holdSubscription;
    private Task _loop = Task.CompletedTask;
    private int _state;

    /// <param name="submissions">寄送的生命週期：復原、可以開始的寄送、開始與寫入結果。</param>
    /// <param name="changes">寄送改變的通知。</param>
    /// <param name="transport">把寄送交給伺服器。</param>
    /// <param name="settings">帳號的連線設定。</param>
    /// <param name="reader">唯讀的資料庫讀取；找出有待送出寄送的帳號。</param>
    /// <param name="network">網路可用性。</param>
    /// <param name="accounts">帳號的狀態；沒有時不依帳號狀態擋住提交（驗證失敗之後的等待只在帳號狀態改變時結束）。</param>
    /// <param name="reportAuthenticationFailure">
    /// 驗證被拒而重試已經用完、或憑證無法取得時，把錯誤交給帳號狀態；沒有時只記錄。在工作者的執行緒上呼叫，必須立即返回。
    /// </param>
    /// <param name="timeProvider">計時與現在時間。</param>
    /// <param name="logger">日誌。</param>
    /// <param name="restoreHold">還原後的暫停；暫停中不開始任何提交。沒有時（不會由還原建立的環境）不檢查。</param>
    public SendingWorker(
        SubmissionService submissions,
        SubmissionChangeNotifier changes,
        ISubmissionTransport transport,
        IAccountSettingsStore settings,
        IStorageReader reader,
        INetworkAvailability network,
        IMailSyncService? accounts,
        Action<AccountId, MailError>? reportAuthenticationFailure,
        TimeProvider timeProvider,
        ILogger<SendingWorker> logger,
        IRestoreHold? restoreHold = null)
    {
        ArgumentNullException.ThrowIfNull(submissions);
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _submissions = submissions;
        _changes = changes;
        _transport = transport;
        _settings = settings;
        _reader = reader;
        _network = network;
        _accounts = accounts;
        _reportAuthenticationFailure = reportAuthenticationFailure;
        _time = timeProvider;
        _logger = logger;
        _restoreHold = restoreHold;
    }

    private DateTimeOffset Now => _time.GetUtcNow();

    /// <summary>
    /// 主機啟動（資料庫移轉之後）：把提交中的寄送改為結果待確認，然後開始在背景處理。傳回的工作在復原寫入之後完成。
    /// </summary>
    /// <exception cref="InvalidOperationException">已經啟動過。</exception>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _state, 1, 0) != 0)
        {
            throw new InvalidOperationException("The sending worker starts only once.");
        }

        int recovered = await _submissions.RecoverInterruptedAsync(cancellationToken);
        if (recovered > 0)
        {
            Recovered(_logger, recovered);
        }

        _changes.Changed += OnSubmissionsChanged;
        _accountSubscription = _accounts?.Subscribe(OnAccountStatus);
        _networkSubscription = _network.Subscribe(OnNetworkChanged);
        _holdSubscription = _restoreHold?.Subscribe(_ => Wake());
        _loop = Task.Run(DispatchLoopAsync, CancellationToken.None);
    }

    /// <summary>
    /// 主機停止：不再開始新的提交，正在提交的寄送最多等 <see cref="ShutdownGrace"/>（或 <paramref name="cancellationToken"/> 被取消為止），
    /// 仍未完成時中斷連線。完成時沒有任何進行中的提交。
    /// </summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _state, 2) != 1)
        {
            return;
        }

        _changes.Changed -= OnSubmissionsChanged;
        _accountSubscription?.Dispose();
        _networkSubscription?.Dispose();
        _holdSubscription?.Dispose();
        await _stop.CancelAsync();
        await _loop;

        Task running;
        lock (_gate)
        {
            running = Task.WhenAll(_lanes.Values.Select(lane => lane.Running).OfType<Task>());
        }

        if (!running.IsCompleted)
        {
            using var grace = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task timeout = Task.Delay(ShutdownGrace, _time, grace.Token);
            if (await Task.WhenAny(running, timeout) != running)
            {
                ShutdownAborting(_logger, ShutdownGrace);
                await _abort.CancelAsync();
            }

            await grace.CancelAsync();
            await running;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None);
        _stop.Dispose();
        _abort.Dispose();
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>主迴圈：找出可以開始的寄送並開始，然後等到被喚醒或最早的到期時間。</summary>
    private async Task DispatchLoopAsync()
    {
        CancellationToken stop = _stop.Token;
        while (!stop.IsCancellationRequested)
        {
            Task signal;
            lock (_gate)
            {
                if (_signal.Task.IsCompleted)
                {
                    _signal = NewSignal();
                }

                signal = _signal.Task;
            }

            DateTimeOffset? wakeAt;
            try
            {
                wakeAt = await DispatchAsync(stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // 讀取失敗（例如資料庫暫時被鎖住）不能結束工作者；記錄後稍後再試
            catch (Exception exception)
#pragma warning restore CA1031
            {
                DispatchFailed(_logger, exception);
                wakeAt = Now + UnexpectedFailureDelay;
            }

            TimeSpan delay = wakeAt is { } at ? at - Now : Timeout.InfiniteTimeSpan;
            if (delay != Timeout.InfiniteTimeSpan && delay <= TimeSpan.Zero)
            {
                continue;
            }

            using var wait = CancellationTokenSource.CreateLinkedTokenSource(stop);
            await Task.WhenAny(signal, Task.Delay(delay, _time, wait.Token));
            await wait.CancelAsync();
        }
    }

    /// <summary>為每個有待送出寄送、而且現在可以提交的帳號開始一筆；傳回需要再看一次的最早時間。</summary>
    private async Task<DateTimeOffset?> DispatchAsync(CancellationToken stop)
    {
        // 還原後的暫停中不開始任何提交；解除時的喚醒讓迴圈再看一次
        if (_restoreHold?.IsHeld == true)
        {
            return null;
        }

        List<AccountId> accounts = await _reader.ReadAsync(
            (connection, transaction) => SubmissionSql.Query(connection, transaction, QueuedAccountsSql, r => new AccountId(r.GetInt64(0))),
            stop);
        DateTimeOffset? wakeAt = null;
        foreach (AccountId account in accounts)
        {
            Lane lane;
            lock (_gate)
            {
                lane = LaneOf(account);
                if (lane.Running is not null || lane.AwaitingAccount)
                {
                    continue;
                }

                if (lane.HeldUntil is { } held)
                {
                    if (held > Now)
                    {
                        wakeAt = Earliest(wakeAt, held);
                        continue;
                    }

                    lane.HeldUntil = null;
                }
            }

            if (!_network.IsAvailable || IsBlocked(_accounts?.StatusOf(account)?.State))
            {
                continue;
            }

            StartableSubmissions startable = await _submissions.ReadStartableAsync(account, stop);
            if (startable.NextAttemptAt is { } next)
            {
                wakeAt = Earliest(wakeAt, next);
            }

            if (startable.Ready.Count == 0 || stop.IsCancellationRequested)
            {
                continue;
            }

            SubmissionId submission = startable.Ready[0];
            lock (_gate)
            {
                lane.Running = Task.Run(() => SubmitAsync(account, lane, submission), CancellationToken.None);
            }
        }

        return wakeAt;
    }

    /// <summary>提交一筆寄送；任何結果都寫入，結束時喚醒主迴圈。</summary>
    private async Task SubmitAsync(AccountId account, Lane lane, SubmissionId submission)
    {
        try
        {
            if (_stop.IsCancellationRequested)
            {
                return;
            }

            AccountSettingsReadResult settings = await _settings.ReadAsync(account, CancellationToken.None);
            if (!settings.IsLoaded)
            {
                // 帳號的同步執行者同樣讀不到設定而進入需要設定；等帳號狀態改變再試
                SettingsUnavailable(_logger, account.Value, settings.Status);
                lock (_gate)
                {
                    lane.AwaitingAccount = true;
                }

                return;
            }

            // 開始之後一定要寫入結果，所以開始本身不因關閉而取消；已經在關閉時不開始
            if (_stop.IsCancellationRequested)
            {
                return;
            }

            SubmissionStart start = await _submissions.BeginAsync(submission, CancellationToken.None);
            if (start is not SubmissionStarted { Ticket: var ticket })
            {
                NotStarted(_logger, submission.Value, start.GetType().Name);
                return;
            }

            SubmissionResult result;
            try
            {
                result = await _transport.SubmitAsync(ticket, settings.Settings, _abort.Token);
            }
            catch (OperationCanceledException) when (_abort.IsCancellationRequested)
            {
                // 關閉時中斷：寄送留在提交中，下次啟動時成為結果待確認
                LeftSubmitting(_logger, submission.Value);
                return;
            }
#pragma warning disable CA1031 // 傳輸不該擲出例外；擲出時無法確定內容有沒有開始傳送，只能當成結果不明，絕不自動重送
            catch (Exception exception)
#pragma warning restore CA1031
            {
                TransportFailed(_logger, exception, submission.Value);
                result = new SubmissionOutcomeUnknown(new SubmissionError(null, SmtpSubmissionClassifier.UnexpectedReason, exception.GetType().Name));
            }

            if (result is SubmissionRetryableFailure { NetworkUnavailable: false, Error.Category: nameof(MailErrorCategory.Network) } retryable && !_network.IsAvailable)
            {
                // 系統沒有網路：回到待送出等待連線，不計入嘗試次數
                result = retryable with { NetworkUnavailable = true };
            }

            AfterResult(account, lane, settings.Settings, result);
            SubmissionCommandResult recorded = await _submissions.RecordResultAsync(submission, result);
            ResultRecorded(_logger, submission.Value, account.Value, result.GetType().Name, recorded.Status, recorded.State);
        }
#pragma warning disable CA1031 // 一筆寄送的失敗（例如寫入者已關閉）不能結束工作者
        catch (Exception exception)
#pragma warning restore CA1031
        {
            SubmissionFailed(_logger, exception, submission.Value);
            lock (_gate)
            {
                lane.HeldUntil = Now + UnexpectedFailureDelay;
            }
        }
        finally
        {
            lock (_gate)
            {
                lane.Running = null;
            }

            Wake();
        }
    }

    /// <summary>驗證失敗的重試與回報；伺服器接受時結束這段驗證失敗的事件。</summary>
    private void AfterResult(AccountId account, Lane lane, AccountConnectionSettings settings, SubmissionResult result)
    {
        if (result is SubmissionAccepted)
        {
            lock (_gate)
            {
                lane.Credentials.Reset();
            }

            return;
        }

        if (result is not SubmissionAuthenticationFailure { Error: var error })
        {
            return;
        }

        // 驗證失敗的錯誤細節一律由分類過的連線錯誤建立，原因就是錯誤原因的名稱
        MailError mailError = Enum.TryParse(error.Reason, out MailErrorReason reason)
            ? new MailError(reason, error.Code)
            : new MailError(MailErrorReason.CredentialRejected, error.Code);
        bool report;
        lock (_gate)
        {
            if (mailError.Reason == MailErrorReason.CredentialRejected)
            {
                CredentialRetryDecision decision = lane.Credentials.Rejected(Now, settings.Outgoing.Authentication == AuthenticationMethod.OAuth2);
                report = decision.Action == CredentialRetryAction.GiveUp;
                if (decision.Action == CredentialRetryAction.RetryLater)
                {
                    lane.HeldUntil = Now + decision.Delay;
                }
            }
            else
            {
                report = true;
            }

            if (report)
            {
                lane.AwaitingAccount = true;
            }
        }

        if (!report)
        {
            return;
        }

        AuthenticationGivenUp(_logger, account.Value, mailError.Category, mailError.Reason, mailError.Diagnostic);
        try
        {
            _reportAuthenticationFailure?.Invoke(account, mailError);
        }
#pragma warning disable CA1031 // 帳號狀態的回報失敗不影響寄送；寄送照樣回到待送出並等待
        catch (Exception exception)
#pragma warning restore CA1031
        {
            ReportFailed(_logger, exception, account.Value);
        }
    }

    /// <summary>
    /// 帳號狀態改變：進入需要使用者處理的狀態時由狀態本身擋住提交（驗證失敗的事件結束、不再等待回報生效）；
    /// 離開時（使用者重新登入、修改設定、啟用）解除所有等待。只有狀態的種類改變才喚醒。
    /// </summary>
    private void OnAccountStatus(AccountSyncStatus status)
    {
        bool changed;
        lock (_gate)
        {
            Lane lane = LaneOf(status.Account);
            AccountSyncState? previous = lane.LastState;
            changed = previous != status.State;
            lane.LastState = status.State;
            if (changed && IsBlocked(status.State))
            {
                lane.AwaitingAccount = false;
                lane.Credentials.Reset();
            }
            else if (changed && IsBlocked(previous))
            {
                lane.AwaitingAccount = false;
                lane.HeldUntil = null;
            }
        }

        if (changed)
        {
            Wake();
        }
    }

    private void OnSubmissionsChanged(object? sender, EventArgs e) => Wake();

    private void OnNetworkChanged(bool available)
    {
        if (available)
        {
            Wake();
        }
    }

    private void Wake()
    {
        lock (_gate)
        {
            _signal.TrySetResult();
        }
    }

    private static bool IsBlocked(AccountSyncState? state) =>
        state is AccountSyncState.NeedsReauthorization or AccountSyncState.NeedsSetup or AccountSyncState.Disabled;

    private static DateTimeOffset Earliest(DateTimeOffset? current, DateTimeOffset candidate) =>
        current is { } value && value <= candidate ? value : candidate;

    private Lane LaneOf(AccountId account)
    {
        if (!_lanes.TryGetValue(account, out Lane? lane))
        {
            lane = new Lane();
            _lanes[account] = lane;
        }

        return lane;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} submission(s) were still submitting when the application last ended; they await the user's decision")]
    private static partial void Recovered(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "The sending worker could not read the queued submissions; it tries again later")]
    private static partial void DispatchFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The connection settings of account {AccountId} are unusable ({Status}); its submissions wait for the account to change")]
    private static partial void SettingsUnavailable(ILogger logger, long accountId, AccountSettingsStatus status);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Submission {SubmissionId} did not start: {Start}")]
    private static partial void NotStarted(ILogger logger, long submissionId, string start);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Submission {SubmissionId} was left submitting because the application is closing; the next start marks it unknown")]
    private static partial void LeftSubmitting(ILogger logger, long submissionId);

    [LoggerMessage(Level = LogLevel.Error, Message = "The transport of submission {SubmissionId} threw unexpectedly; the outcome is recorded as unknown")]
    private static partial void TransportFailed(ILogger logger, Exception exception, long submissionId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Submission {SubmissionId} of account {AccountId}: {Outcome} recorded as {Status} ({State})")]
    private static partial void ResultRecorded(ILogger logger, long submissionId, long accountId, string outcome, SubmissionCommandStatus status, SubmissionState? state);

    [LoggerMessage(Level = LogLevel.Error, Message = "Submission {SubmissionId} failed unexpectedly in the sending worker")]
    private static partial void SubmissionFailed(ILogger logger, Exception exception, long submissionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "SMTP authentication of account {AccountId} failed without further retries: {Category}/{Reason} ({Diagnostic}); sending waits for the account")]
    private static partial void AuthenticationGivenUp(ILogger logger, long accountId, MailErrorCategory category, MailErrorReason reason, string? diagnostic);

    [LoggerMessage(Level = LogLevel.Error, Message = "Reporting the SMTP authentication failure of account {AccountId} to the account status failed")]
    private static partial void ReportFailed(ILogger logger, Exception exception, long accountId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Submissions still running after {Grace} are interrupted because the application is closing")]
    private static partial void ShutdownAborting(ILogger logger, TimeSpan grace);

    /// <summary>一個帳號的邏輯佇列；欄位以 <see cref="_gate"/> 保護。</summary>
    private sealed class Lane
    {
        /// <summary>正在提交的那一筆；同一帳號一次只有一筆。</summary>
        public Task? Running { get; set; }

        /// <summary>驗證被拒之後的等待：到這個時間之前不開始。</summary>
        public DateTimeOffset? HeldUntil { get; set; }

        /// <summary>等待帳號狀態改變：驗證重試已經用完、憑證無法取得或連線設定無法使用。</summary>
        public bool AwaitingAccount { get; set; }

        /// <summary>最後看到的帳號狀態。</summary>
        public AccountSyncState? LastState { get; set; }

        /// <summary>SMTP 驗證失敗的重試，與同步的規則相同。</summary>
        public CredentialRetryPolicy Credentials { get; } = new();
    }
}
