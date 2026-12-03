using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Downloads;

/// <summary>
/// 背景預抓：帳號的同步狀態成為已同步，或同步寫入了郵件之後，檢查帳號中待預抓的郵件並以預抓優先級下載它們的內文與小的內嵌部分。
/// </summary>
/// <remarks>
/// <para>
/// 待預抓的郵件：下載完整性為只有標頭、收信時間在 <see cref="ReceivedWindow"/> 內（草稿不限時間）、至少有一份副本不在垃圾郵件與垃圾桶，
/// 而且還有 <see cref="MessageContentDownloader.PrefetchBodyLimit"/> 以下的內文部分或 <see cref="MessageContentDownloader.PrefetchInlineLimit"/>
/// 以下的內嵌部分沒有下載。依收信時間由新到舊，每個步驟 <see cref="StepSize"/> 封。
/// </para>
/// <para>
/// 每個帳號同時只有一個預抓迴圈；迴圈進行中又被觸發時，結束前再檢查一次。每個步驟之前確認帳號的同步狀態是同步中或已同步，
/// 不是時這一輪停止。下載回報帳號層級的狀況（需要連線、帳號沒有在同步、下載連線的驗證或政策錯誤、伺服器暫時無法服務或連線數上限）時，
/// 這一輪立即停止、不計入郵件的退避，並暫停到帳號狀態再成為已同步，所以密碼被改掉時不會為每封郵件送出一次錯誤的登入。
/// 伺服器上沒有可用的副本或其他郵件層級的失敗時，該郵件依 <see cref="PrefetchBackoff"/> 退避，到期時自動再觸發。
/// 時間取自注入的 <see cref="TimeProvider"/>。
/// </para>
/// </remarks>
public sealed partial class ContentPrefetcher : IHostedService, IAsyncDisposable
{
    /// <summary>每個預抓步驟的郵件數。</summary>
    public const int StepSize = 30;

    /// <summary>預抓的收信時間範圍（草稿不限）。</summary>
    public static readonly TimeSpan ReceivedWindow = TimeSpan.FromDays(90);

    private readonly MessageContentDownloader _downloader;
    private readonly IStorageReader _reader;
    private readonly IMailSyncService _sync;
    private readonly IChangeSetFeed _changes;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<AccountId, AccountPrefetch> _accounts = [];
    private readonly CancellationTokenSource _stop = new();
    private IDisposable? _statusSubscription;
    private IDisposable? _changeSubscription;
    private bool _stopping;

    /// <param name="downloader">下載。</param>
    /// <param name="reader">查詢待預抓的郵件。</param>
    /// <param name="sync">帳號的同步狀態。</param>
    /// <param name="changes">寫入的變更集。</param>
    /// <param name="time">退避的時間。</param>
    /// <param name="logger">日誌。</param>
    public ContentPrefetcher(MessageContentDownloader downloader, IStorageReader reader, IMailSyncService sync, IChangeSetFeed changes, TimeProvider time, ILogger<ContentPrefetcher> logger)
    {
        ArgumentNullException.ThrowIfNull(downloader);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _downloader = downloader;
        _reader = reader;
        _sync = sync;
        _changes = changes;
        _time = time;
        _logger = logger;
    }

    /// <summary>開始依帳號的同步狀態與寫入的郵件觸發預抓；已經是已同步的帳號立即檢查。</summary>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_stopping || _statusSubscription is not null)
            {
                return Task.CompletedTask;
            }

            _statusSubscription = _sync.Subscribe(OnStatus);
            _changeSubscription = _changes.Subscribe(OnChanges);
        }

        foreach (AccountSyncStatus status in _sync.Statuses)
        {
            OnStatus(status);
        }

        return Task.CompletedTask;
    }

    /// <summary>停止：不再觸發，進行中的下載被取消，等待所有預抓迴圈結束。</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        List<Task> loops;
        lock (_gate)
        {
            _stopping = true;
            _statusSubscription?.Dispose();
            _changeSubscription?.Dispose();
            _statusSubscription = null;
            _changeSubscription = null;
            loops = [.. _accounts.Values.Select(state => state.Loop).OfType<Task>()];
            foreach (AccountPrefetch state in _accounts.Values)
            {
                state.Retry?.Dispose();
                state.Retry = null;
            }
        }

        await _stop.CancelAsync();
        await Task.WhenAll(loops);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None);
        _stop.Dispose();
    }

    /// <summary>
    /// 檢查並預抓帳號中待預抓的郵件。帳號的預抓迴圈已在進行時，它結束之前會再檢查一次。
    /// 傳回的工作在這個帳號暫時沒有可以預抓的郵件（或這一輪因為帳號層級的狀況而停止）時完成，不擲出例外；停止之後立即完成。
    /// 帳號狀態成為已同步時也以這個方法觸發；它解除帳號層級的狀況造成的暫停。
    /// </summary>
    public Task PrefetchAsync(AccountId account) => Trigger(account, resume: true);

    /// <param name="account">帳號。</param>
    /// <param name="resume">
    /// 解除暫停：一輪預抓因為帳號層級的狀況（需要連線、帳號沒有在同步、驗證或政策等錯誤）停止之後，只有帳號狀態再成為已同步
    /// （或明確的請求）才重新開始；寫入的郵件與退避的到期不觸發，所以不會因為每封新郵件各送出一次錯誤的登入。
    /// </param>
    private Task Trigger(AccountId account, bool resume)
    {
        lock (_gate)
        {
            if (_stopping)
            {
                return Task.CompletedTask;
            }

            if (!_accounts.TryGetValue(account, out AccountPrefetch? state))
            {
                state = new AccountPrefetch();
                _accounts[account] = state;
            }

            if (resume)
            {
                state.Suspended = false;
            }
            else if (state.Suspended)
            {
                return Task.CompletedTask;
            }

            if (state.Loop is { } running)
            {
                state.Pending = true;
                return running;
            }

            state.Loop = Task.Run(() => RunAsync(account, state), CancellationToken.None);
            return state.Loop;
        }
    }

    private void OnStatus(AccountSyncStatus status)
    {
        if (status.State == AccountSyncState.Synced)
        {
            _ = PrefetchAsync(status.Account);
        }
    }

    private void OnChanges(ChangeSet changes)
    {
        if (changes.Origin != ChangeOrigin.Sync)
        {
            return;
        }

        // 同步寫入了郵件：只有同步執行者在執行的帳號才預抓
        foreach (AccountId account in changes.Messages.Select(change => change.Account).Distinct())
        {
            if (IsSyncing(account))
            {
                _ = Trigger(account, resume: false);
            }
        }
    }

    private bool IsSyncing(AccountId account) => _sync.StatusOf(account)?.State is AccountSyncState.Syncing or AccountSyncState.Synced;

    private async Task RunAsync(AccountId account, AccountPrefetch state)
    {
        CancellationToken stop = _stop.Token;

        // 這一輪已經嘗試過的郵件不再選取，所以每一輪一定會結束
        HashSet<MessageId> attempted = [];
        try
        {
            while (true)
            {
                lock (_gate)
                {
                    state.Pending = false;
                }

                // 帳號沒有在同步（停用、離線、需要處理等）時不預抓，觸發的請求也一併放棄；狀態回到已同步時會再觸發
                bool syncing = IsSyncing(account);
                Step step = syncing ? await StepAsync(account, state, attempted, stop) : Step.Interrupted;
                if (step == Step.More)
                {
                    continue;
                }

                lock (_gate)
                {
                    if (step == Step.Interrupted)
                    {
                        // 帳號層級的狀況：之前排入的觸發也放棄，等帳號狀態再成為已同步
                        state.Suspended = true;
                    }

                    if (step == Step.Interrupted || !state.Pending || _stopping)
                    {
                        state.Loop = null;
                        ScheduleRetry(account, state);
                        return;
                    }
                }

                attempted.Clear();
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            lock (_gate)
            {
                state.Loop = null;
            }
        }
#pragma warning disable CA1031 // 預抓的任何未預期例外都不能影響同步與程序；記錄後結束這一輪，下次觸發時重新開始
        catch (Exception exception)
#pragma warning restore CA1031
        {
            PrefetchFailed(_logger, exception, account.Value);
            lock (_gate)
            {
                state.Loop = null;
            }
        }
    }

    /// <summary>預抓一個步驟；傳回接下來要做什麼。</summary>
    private async Task<Step> StepAsync(AccountId account, AccountPrefetch state, HashSet<MessageId> attempted, CancellationToken stop)
    {
        DateTimeOffset now = _time.GetUtcNow();
        List<MessageId> excluded = [.. state.Backoff.Blocked(now), .. attempted];
        List<MessageId> batch = await _reader.ReadAsync(
            (connection, transaction) => DownloadQueries.PrefetchCandidates(
                connection,
                transaction,
                account,
                now - ReceivedWindow,
                excluded,
                MessageContentDownloader.PrefetchBodyLimit,
                MessageContentDownloader.PrefetchInlineLimit,
                StepSize),
            stop);
        if (batch.Count == 0)
        {
            return Step.Done;
        }

        attempted.UnionWith(batch);
        IReadOnlyList<MessageContentResult> results = await _downloader.PrefetchAsync(batch, stop);
        DateTimeOffset finished = _time.GetUtcNow();
        bool interrupted = false;
        foreach (MessageContentResult result in results)
        {
            switch (result.Outcome)
            {
                case ContentOutcome.Completed:
                    state.Backoff.Succeeded(result.Message);
                    break;
                case ContentOutcome.NotOnServer or ContentOutcome.Failed:
                    state.Backoff.Failed(result.Message, finished);
                    break;
                case ContentOutcome.NeedsConnection or ContentOutcome.AccountNotSyncing or ContentOutcome.AccountError:
                    // 帳號層級的狀況（例如下載連線的密碼被拒），不是郵件的問題：不計入退避，這一輪停止，
                    // 等下一次觸發（例如使用者處理之後重新成為已同步），不會為每封郵件送出一次錯誤的登入
                    interrupted = true;
                    break;
            }
        }

        if (interrupted)
        {
            PrefetchInterrupted(_logger, account.Value);
            return Step.Interrupted;
        }

        return Step.More;
    }

    /// <summary>有郵件在退避中時，在最早到期的時間再觸發一次。呼叫時必須持有鎖。</summary>
    private void ScheduleRetry(AccountId account, AccountPrefetch state)
    {
        state.Retry?.Dispose();
        state.Retry = null;
        DateTimeOffset now = _time.GetUtcNow();
        if (!_stopping && state.Backoff.NextRetry(now) is { } next)
        {
            state.Retry = _time.CreateTimer(_ => _ = Trigger(account, resume: false), null, next - now, Timeout.InfiniteTimeSpan);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Prefetching for account {AccountId} paused on an account-level condition until the account is synced again")]
    private static partial void PrefetchInterrupted(ILogger logger, long accountId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Prefetching for account {AccountId} failed unexpectedly; it starts again at the next trigger")]
    private static partial void PrefetchFailed(ILogger logger, Exception exception, long accountId);

    /// <summary>一個預抓步驟之後要做的事。</summary>
    private enum Step
    {
        /// <summary>繼續下一個步驟。</summary>
        More,

        /// <summary>沒有待預抓的郵件了。</summary>
        Done,

        /// <summary>帳號層級的狀況，這一輪停止並暫停到帳號狀態再成為已同步。</summary>
        Interrupted,
    }

    /// <summary>一個帳號的預抓狀態；欄位以鎖保護，退避只由預抓迴圈使用。</summary>
    private sealed class AccountPrefetch
    {
        public Task? Loop { get; set; }

        /// <summary>迴圈進行中又被觸發了。</summary>
        public bool Pending { get; set; }

        /// <summary>上一輪因為帳號層級的狀況停止；只有帳號狀態再成為已同步或明確的請求才重新開始。</summary>
        public bool Suspended { get; set; }

        public ITimer? Retry { get; set; }

        public PrefetchBackoff Backoff { get; } = new();
    }
}
