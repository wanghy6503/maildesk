using MailDesk.Core.Diagnostics;
using MailDesk.Core.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog.Core;
using Serilog.Events;

namespace MailDesk.Infrastructure.Diagnostics;

/// <summary>設定檔的 <see cref="SectionName"/> 區段：詳細記錄的結束時間。</summary>
public sealed record DiagnosticsSettings
{
    public const string SectionName = "diagnostics";

    /// <summary>詳細記錄的結束時間；沒有開啟時為 <see langword="null"/>。</summary>
    public DateTimeOffset? VerboseUntil { get; init; }
}

/// <summary>
/// <see cref="IVerboseLogging"/> 的實作：切換日誌的層級開關（Serilog 的 <see cref="LoggingLevelSwitch"/>），
/// 結束時間保存在設定檔，時間到由計時器恢復資訊層級並清除保存的時間。
/// </summary>
/// <remarks>
/// 主機啟動時（<see cref="StartAsync"/>）套用保存的結束時間：還在時限內就以偵錯層級繼續到原本的結束時間，已經過了就清除。
/// 日誌的寫入不論層級都經過同一個遮罩，所以偵錯層級也不會寫出機密。
/// </remarks>
public sealed partial class VerboseLoggingService : IVerboseLogging, IHostedService, IDisposable
{
    private readonly LoggingLevelSwitch _level;
    private readonly ISettingsStore _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<VerboseLoggingService> _logger;
    private readonly Lock _gate = new();
    private DateTimeOffset? _until;
    private ITimer? _timer;

    /// <param name="level">日誌的層級開關；建立日誌時使用的同一個。</param>
    /// <param name="settings">結束時間的保存位置。</param>
    /// <param name="time">現在的時間與計時器。</param>
    /// <param name="logger">日誌；只記錄開啟與關閉。</param>
    public VerboseLoggingService(LoggingLevelSwitch level, ISettingsStore settings, TimeProvider time, ILogger<VerboseLoggingService> logger)
    {
        ArgumentNullException.ThrowIfNull(level);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _level = level;
        _settings = settings;
        _time = time;
        _logger = logger;
    }

    public event EventHandler? Changed;

    public DateTimeOffset? ActiveUntil
    {
        get
        {
            lock (_gate)
            {
                return _until;
            }
        }
    }

    /// <summary>套用設定檔中保存的結束時間。</summary>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset? saved = _settings.Read<DiagnosticsSettings?>(DiagnosticsSettings.SectionName, null)?.VerboseUntil;
        if (saved is not { } until)
        {
            return Task.CompletedTask;
        }

        if (until > _time.GetUtcNow())
        {
            lock (_gate)
            {
                Activate(until);
            }

            Resumed(_logger, until);
            Changed?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            Save(null);
        }

        return Task.CompletedTask;
    }

    /// <summary>主機停止時不改變保存的結束時間：在時限內重新啟動仍然有效。</summary>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
        }

        return Task.CompletedTask;
    }

    public void Enable()
    {
        DateTimeOffset until = _time.GetUtcNow() + VerboseLoggingPeriod.Duration;
        lock (_gate)
        {
            Save(until);
            Activate(until);
        }

        Enabled(_logger, until);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Disable()
    {
        lock (_gate)
        {
            if (_until is null)
            {
                return;
            }

            Save(null);
            Deactivate();
        }

        Disabled(_logger);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    private void Activate(DateTimeOffset until)
    {
        _until = until;
        _level.MinimumLevel = LogEventLevel.Debug;
        _timer?.Dispose();
        TimeSpan remaining = until - _time.GetUtcNow();
        _timer = _time.CreateTimer(_ => Expire(until), null, remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    private void Deactivate()
    {
        _until = null;
        _level.MinimumLevel = LogEventLevel.Information;
        _timer?.Dispose();
        _timer = null;
    }

#pragma warning disable CA1031 // 計時器的回呼沒有人等待：保存失敗只記錄，層級照樣恢復，下次啟動時過期的時間會被清除
    private void Expire(DateTimeOffset until)
    {
        lock (_gate)
        {
            // 計時器觸發之前使用者又重新開啟了：新的結束時間由新的計時器處理
            if (_until != until)
            {
                return;
            }

            try
            {
                Save(null);
            }
            catch (Exception exception)
            {
                ExpirySaveFailed(_logger, exception);
            }

            Deactivate();
        }

        Expired(_logger);
        Changed?.Invoke(this, EventArgs.Empty);
    }
#pragma warning restore CA1031

    private void Save(DateTimeOffset? until) =>
        _settings.Write(DiagnosticsSettings.SectionName, new DiagnosticsSettings { VerboseUntil = until });

    [LoggerMessage(Level = LogLevel.Information, Message = "Verbose logging enabled until {Until}")]
    private static partial void Enabled(ILogger logger, DateTimeOffset until);

    [LoggerMessage(Level = LogLevel.Information, Message = "Verbose logging resumed after a restart until {Until}")]
    private static partial void Resumed(ILogger logger, DateTimeOffset until);

    [LoggerMessage(Level = LogLevel.Information, Message = "Verbose logging disabled")]
    private static partial void Disabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Verbose logging ended at its scheduled time")]
    private static partial void Expired(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The end of verbose logging could not be saved; the level was restored anyway")]
    private static partial void ExpirySaveFailed(ILogger logger, Exception exception);
}
