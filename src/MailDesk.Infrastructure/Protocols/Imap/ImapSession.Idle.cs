using MailDesk.Core.Accounts;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Protocols.Imap;

/// <summary>IDLE：以兩個期限察覺悄悄失效的連線。</summary>
public sealed partial class ImapSession
{
    /// <summary>
    /// 在開啟的資料夾上 IDLE，直到 <paramref name="stopToken"/> 被取消（送出 DONE 正常結束）或失敗。
    /// 伺服器送來的 EXISTS、EXPUNGE、FETCH、VANISHED 以 <paramref name="onNotification"/> 交給呼叫端；
    /// 通知在讀取回應的執行緒上呼叫，處理常式不能使用這個工作階段，應只記錄或轉交，去抖動與快速同步由同步執行者在命令連線上處理。
    /// </summary>
    /// <remarks>
    /// IDLE 中連線悄悄失效時用戶端完全察覺不到，所以每 <see cref="MailConnectionOptions.IdleRefreshInterval"/> 送出 DONE 再重新進入 IDLE；
    /// DONE 之後 <see cref="MailConnectionOptions.IdleDoneTimeout"/> 內沒有完成，就中斷連線並以 <see cref="MailErrorReason.TimedOut"/> 失敗。
    /// 伺服器沒有 IDLE 時呼叫端改為定期以 <see cref="ExamineAsync"/> 輪詢，這裡不模擬。
    /// </remarks>
    /// <param name="onNotification">接收通知。</param>
    /// <param name="stopToken">取消時送出 DONE、等它完成後正常返回，連線仍可使用（例如關閉應用程式時再登出）。</param>
    /// <param name="cancellationToken">取消時立即中斷連線並擲出 <see cref="OperationCanceledException"/>。</param>
    /// <exception cref="MailErrorException">連線中斷、伺服器結束連線，或 DONE 沒有在期限內完成（連線已中斷）。</exception>
    /// <exception cref="NotSupportedException">伺服器沒有 IDLE。</exception>
    /// <exception cref="InvalidOperationException">沒有開啟資料夾。</exception>
    public async Task IdleAsync(Action<IdleNotification> onNotification, CancellationToken stopToken, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onNotification);
        if (!Capabilities.Idle)
        {
            throw new NotSupportedException("The server does not support IDLE; poll the folder instead.");
        }

        RequireFolder();
        Enter();
        lock (_lock)
        {
            _idleObserver = onNotification;
        }

        try
        {
            while (!stopToken.IsCancellationRequested)
            {
                // done 到期（或被要求停止）時 MailKit 送出 DONE；abort 在 done 之後再等一段時間才到期，DONE 之後一直沒有完成就中斷連線
                using var done = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
                done.CancelAfter(_options.IdleRefreshInterval);
                using var abort = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                using CancellationTokenRegistration watchdog = done.Token.Register(() => abort.CancelAfter(_options.IdleDoneTimeout));
                _observer.BeginCommand();
                try
                {
                    await _client.IdleAsync(done.Token, abort.Token);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    MarkBrokenIfDisconnected();
                    throw;
                }
                catch (OperationCanceledException ex)
                {
                    _broken = true;
                    IdleWatchdogFired(_logger, _options.IdleDoneTimeout);
                    throw new MailErrorException(new MailError(MailErrorReason.TimedOut, "IDLE DONE not completed"), ex);
                }
                catch (Exception ex) when (IsProtocolFailure(ex))
                {
                    MarkBrokenIfDisconnected();
                    MailError error = ImapErrorClassifier.Classify(ex, ImapOperation.Idle, _observer.FailureCodes());
                    OperationFailed(_logger, ImapOperation.Idle, error.Category, error.Reason, error.Diagnostic, IsConnected);
                    throw new MailErrorException(error, ex);
                }
            }
        }
        finally
        {
            lock (_lock)
            {
                _idleObserver = null;
            }

            Exit();
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "IDLE did not complete within {Timeout} after DONE; the connection was dropped as stalled")]
    private static partial void IdleWatchdogFired(ILogger logger, TimeSpan timeout);
}
