using Microsoft.Extensions.Logging;

namespace MailDesk.Core.Updates;

/// <summary>
/// 更新的狀態機：檢查、下載、等待重新啟動。實際的動作交給 <see cref="IUpdateBackend"/>。
/// </summary>
/// <remarks>
/// <para>
/// 失敗不擲出例外，只轉為 <see cref="UpdateState.Failed"/> 並記錄原因：更新不是使用者要求的主要工作，
/// 失敗不應該打斷正在進行的事。原因只記在日誌，介面上不顯示網址或例外內容。
/// </para>
/// <para>
/// 下載中與等待重新啟動時不再接受新的檢查，否則找到的版本會與已經下載的對不上。
/// </para>
/// </remarks>
public sealed partial class UpdateService : IUpdateService
{
    private readonly IUpdateBackend _backend;
    private readonly TimeProvider _time;
    private readonly ILogger<UpdateService> _logger;
    private readonly object _gate = new();
    private UpdateStatus _status = UpdateStatus.Initial;

    public UpdateService(IUpdateBackend backend, TimeProvider time, ILogger<UpdateService> logger)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _backend = backend;
        _time = time;
        _logger = logger;
    }

    public event EventHandler? StatusChanged;

    public bool IsAvailable => _backend.IsAvailable;

    public string CurrentVersion => _backend.CurrentVersion;

    public UpdateStatus Status
    {
        get
        {
            lock (_gate)
            {
                return _status;
            }
        }
    }

    public async Task CheckAsync(CancellationToken cancellationToken)
    {
        if (!_backend.IsAvailable || !TryBegin(UpdateState.Checking, state => state is UpdateState.Idle or UpdateState.UpToDate or UpdateState.UpdateAvailable or UpdateState.Failed))
        {
            return;
        }

        try
        {
            string? version = await _backend.CheckAsync(cancellationToken).ConfigureAwait(false);
            LogChecked(_logger, version is null);
            Set(version is null
                ? new UpdateStatus(UpdateState.UpToDate, null, 0, _time.GetUtcNow())
                : new UpdateStatus(UpdateState.UpdateAvailable, version, 0, _time.GetUtcNow()));
        }
        catch (OperationCanceledException)
        {
            // 應用程式正在結束：維持可以再次檢查的狀態
            Set(_status with { State = UpdateState.Idle });
        }
#pragma warning disable CA1031 // 更新檢查失敗不得打斷使用者正在做的事；記錄並以失敗的狀態呈現
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogCheckFailed(_logger, exception);
            Set(new UpdateStatus(UpdateState.Failed, null, 0, _time.GetUtcNow()));
        }
    }

    public async Task DownloadAsync(CancellationToken cancellationToken)
    {
        string? version = Status.AvailableVersion;
        if (!_backend.IsAvailable || version is null || !TryBegin(UpdateState.Downloading, state => state == UpdateState.UpdateAvailable))
        {
            return;
        }

        try
        {
            // 進度要同步回報：System.Progress 會把回呼排到別的執行緒，晚到的百分比會蓋掉下載完成後的狀態
            ImmediateProgress progress = new(percent => Set(Status with { DownloadPercent = Math.Clamp(percent, 0, 100) }));
            await _backend.DownloadAsync(progress, cancellationToken).ConfigureAwait(false);
            LogDownloaded(_logger);
            Set(new UpdateStatus(UpdateState.ReadyToApply, version, 100, Status.LastCheckedAt));
        }
        catch (OperationCanceledException)
        {
            // 應用程式正在結束：回到「有新版本」，下次啟動可以再下載
            Set(new UpdateStatus(UpdateState.UpdateAvailable, version, 0, Status.LastCheckedAt));
        }
#pragma warning disable CA1031 // 下載失敗不得打斷使用者正在做的事；記錄並以失敗的狀態呈現
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogDownloadFailed(_logger, exception);
            Set(new UpdateStatus(UpdateState.Failed, version, 0, Status.LastCheckedAt));
        }
    }

    public bool ApplyAndRestart()
    {
        lock (_gate)
        {
            if (_status.State != UpdateState.ReadyToApply)
            {
                return false;
            }
        }

        try
        {
            _backend.ApplyAfterExit();
            LogApplying(_logger);
            return true;
        }
#pragma warning disable CA1031 // 無法安排套用時維持執行中；記錄並以失敗的狀態呈現
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogApplyFailed(_logger, exception);
            Set(Status with { State = UpdateState.Failed });
            return false;
        }
    }

    /// <summary>目前的狀態允許時改為 <paramref name="next"/>；不允許時不改變狀態並傳回 <see langword="false"/>。</summary>
    private bool TryBegin(UpdateState next, Func<UpdateState, bool> allowed)
    {
        lock (_gate)
        {
            if (!allowed(_status.State))
            {
                return false;
            }

            _status = _status with { State = next, DownloadPercent = 0 };
        }

        StatusChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void Set(UpdateStatus status)
    {
        lock (_gate)
        {
            if (_status == status)
            {
                return;
            }

            _status = status;
        }

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>在回報的那個執行緒上直接執行的進度回呼。</summary>
    private sealed class ImmediateProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Checked for updates (up to date: {UpToDate})")]
    private static partial void LogChecked(ILogger logger, bool upToDate);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Checking for updates failed")]
    private static partial void LogCheckFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "An update was downloaded and will be applied after exit")]
    private static partial void LogDownloaded(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Downloading an update failed")]
    private static partial void LogDownloadFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Applying the downloaded update and restarting")]
    private static partial void LogApplying(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "The downloaded update could not be scheduled; the application keeps running")]
    private static partial void LogApplyFailed(ILogger logger, Exception exception);
}
