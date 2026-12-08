using System.Globalization;

namespace MailDesk.Desktop.Performance;

/// <summary>
/// 量測用的開關。兩項都預設關閉：沒有設定對應的環境變數時不建立執行緒、不開啟任何通道，
/// 也不寫入任何量測的日誌。開關只讀環境變數，不進設定檔，使用者的設定檔因此不會意外留下開啟的狀態。
/// </summary>
internal sealed record PerformanceSettings
{
    /// <summary>介面停頓監測的開關與門檻（毫秒）；只設為 <c>1</c> 時使用預設門檻。</summary>
    public const string StallVariable = "MAILDESK_PERF_UI_STALL_MS";

    /// <summary>量測控制通道的具名管道名稱；沒有設定時不建立管道。</summary>
    public const string ControlVariable = "MAILDESK_PERF_CONTROL_PIPE";

    public const int DefaultStallThresholdMilliseconds = 100;

    private const int MinimumStallThresholdMilliseconds = 10;

    /// <summary>兩次取樣之間的間隔；停頓期間不取樣，一次停頓只會記成一筆。</summary>
    public static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>監測開啟時的門檻；關閉時為 <see langword="null"/>。</summary>
    public int? StallThresholdMilliseconds { get; private init; }

    /// <summary>控制通道的管道名稱；關閉時為 <see langword="null"/>。</summary>
    public string? ControlPipeName { get; private init; }

    public bool IsStallMonitoringEnabled => StallThresholdMilliseconds is not null;

    /// <summary>
    /// 由環境變數讀出開關。停頓監測也在 <paramref name="verboseLogging"/> 為 <see langword="true"/> 時開啟，
    /// 這時使用預設門檻；數值無法解析或太小的時候視為沒有設定。
    /// </summary>
    public static PerformanceSettings Read(bool verboseLogging)
    {
        string? stall = Environment.GetEnvironmentVariable(StallVariable);
        int? threshold = ParseThreshold(stall) ?? (verboseLogging ? DefaultStallThresholdMilliseconds : null);
        string? pipe = Environment.GetEnvironmentVariable(ControlVariable);
        return new PerformanceSettings
        {
            StallThresholdMilliseconds = threshold,
            ControlPipeName = string.IsNullOrWhiteSpace(pipe) ? null : pipe.Trim(),
        };
    }

    private static int? ParseThreshold(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            return null;
        }

        return parsed switch
        {
            <= 0 => null,
            1 => DefaultStallThresholdMilliseconds,
            < MinimumStallThresholdMilliseconds => MinimumStallThresholdMilliseconds,
            _ => parsed,
        };
    }
}
