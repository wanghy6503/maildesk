using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Protocols.Imap;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sync;

/// <summary>
/// IDLE 連線：在一個資料夾上 IDLE，收到任何通知時以 300 毫秒去抖動後通知同步執行者；它自己不抓取資料。
/// 連線失敗時依帳號的退避公式重新連線，重新連上之後也通知一次（中斷期間的變化 IDLE 看不到）。
/// 伺服器沒有 IDLE、或因連線數上限拒絕這條連線時通知同步執行者改為輪詢，然後結束；這不是帳號的錯誤。
/// </summary>
internal sealed partial class IdleWatcher : IAsyncDisposable
{
    /// <summary>通知的去抖動時間。</summary>
    public static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);

    private readonly long _account;
    private readonly Core.Accounts.AccountConnectionSettings _settings;
    private readonly string _folderPath;
    private readonly IImapSessionFactory _sessions;
    private readonly TimeProvider _time;
    private readonly Func<double> _random;
    private readonly ILogger _logger;
    private readonly Action<string> _changed;
    private readonly Action _unavailable;
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationTokenSource _abort;
    private readonly Lock _gate = new();
    private ITimer? _debounce;
    private Task? _loop;

    public IdleWatcher(
        long account,
        Core.Accounts.AccountConnectionSettings settings,
        string folderPath,
        IImapSessionFactory sessions,
        TimeProvider time,
        Func<double> random,
        ILogger logger,
        Action<string> changed,
        Action unavailable)
    {
        _account = account;
        _settings = settings;
        _folderPath = folderPath;
        _sessions = sessions;
        _time = time;
        _random = random;
        _logger = logger;
        _changed = changed;
        _unavailable = unavailable;
        _abort = new CancellationTokenSource(Timeout.InfiniteTimeSpan, time);
    }

    /// <summary>IDLE 的資料夾路徑。</summary>
    public string FolderPath => _folderPath;

    public void Start() => _loop = Task.Run(RunAsync);

    /// <summary>停止：IDLE 以 DONE 結束、連線登出；超過 2 秒仍在進行的命令被中斷。</summary>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _abort.CancelAfter(AccountSyncActor.ShutdownGrace);
        if (_loop is not null)
        {
            await _loop;
        }

        lock (_gate)
        {
            _debounce?.Dispose();
            _debounce = null;
        }

        _stop.Dispose();
        _abort.Dispose();
    }

    private async Task RunAsync()
    {
        CancellationToken stop = _stop.Token;
        CancellationToken abort = _abort.Token;
        int failures = 0;
        while (!stop.IsCancellationRequested)
        {
            ImapSession? session = null;
            try
            {
                session = await _sessions.ConnectAsync(_settings, ImapConnectionPurpose.Idle, abort);
                if (!session.Capabilities.Idle)
                {
                    _unavailable();
                    return;
                }

                await session.ExamineAsync(_folderPath, abort);
                if (failures > 0)
                {
                    // 中斷期間的變化 IDLE 看不到，請同步執行者補一次快速同步
                    _changed(_folderPath);
                }

                failures = 0;
                await session.IdleAsync(OnNotification, stop, abort);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (MailErrorException exception) when (exception.Error.Reason == MailErrorReason.TooManyConnections)
            {
                IdleConnectionRefused(_logger, _account);
                _unavailable();
                return;
            }
#pragma warning disable CA1031 // IDLE 連線的任何失敗都只影響通知，記錄後依退避重新連線
            catch (Exception exception)
#pragma warning restore CA1031
            {
                failures++;
                MailError? error = (exception as MailErrorException)?.Error;
                TimeSpan delay = SyncBackoff.Account(failures, _random());
                IdleFailed(_logger, _account, error?.Category, error?.Reason, error?.Diagnostic ?? exception.GetType().Name, delay);
                await DelayAsync(delay, stop);
            }
            finally
            {
                if (session is not null)
                {
                    await session.DisposeAsync();
                }
            }
        }
    }

    private async Task DelayAsync(TimeSpan delay, CancellationToken stop)
    {
        try
        {
            await Task.Delay(delay, _time, stop);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // 停止時迴圈自然結束
        }
    }

    /// <summary>在讀取回應的執行緒上呼叫：只重新開始去抖動的計時，不使用連線。</summary>
    private void OnNotification(IdleNotification notification)
    {
        lock (_gate)
        {
            if (_stop.IsCancellationRequested)
            {
                return;
            }

            _debounce?.Dispose();
            _debounce = _time.CreateTimer(_ => _changed(_folderPath), null, Debounce, Timeout.InfiniteTimeSpan);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account {AccountId}: the IDLE connection failed ({Category}/{Reason}, {Diagnostic}); it reconnects in {Delay}")]
    private static partial void IdleFailed(ILogger logger, long accountId, MailErrorCategory? category, MailErrorReason? reason, string diagnostic, TimeSpan delay);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId}: the server refused an IDLE connection for its connection limit; the folder is polled instead")]
    private static partial void IdleConnectionRefused(ILogger logger, long accountId);
}
