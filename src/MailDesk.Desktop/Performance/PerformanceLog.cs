using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Performance;

/// <summary>
/// 量測的日誌訊息。只記錄毫秒數、數量與標籤；不記錄郵件內容、位址、主旨、檔名或路徑。
/// </summary>
internal static partial class PerformanceLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "UI stall monitoring is on: threshold {ThresholdMilliseconds} ms, sampled every {IntervalMilliseconds} ms")]
    public static partial void StallMonitoringStarted(ILogger logger, int thresholdMilliseconds, int intervalMilliseconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "UI stall of {DurationMilliseconds} ms during '{Activity}'")]
    public static partial void Stall(ILogger logger, long durationMilliseconds, string activity);

    [LoggerMessage(Level = LogLevel.Information, Message = "UI stall monitoring stopped after {Samples} samples: {Stalls} stalls, longest {LongestMilliseconds} ms")]
    public static partial void StallMonitoringStopped(ILogger logger, long samples, long stalls, long longestMilliseconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "The measurement control channel is listening on a named pipe")]
    public static partial void ControlStarted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The measurement control channel failed")]
    public static partial void ControlFailed(ILogger logger, Exception exception);
}
