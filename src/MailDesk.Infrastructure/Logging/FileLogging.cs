using System.Globalization;
using MailDesk.Infrastructure.Profiles;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting;
using Serilog.Formatting.Display;

namespace MailDesk.Infrastructure.Logging;

/// <summary>
/// 寫入設定檔目錄的診斷日誌。每天一個檔案，單檔超過大小上限時再切分，只保留最近的幾個檔案；
/// 每一行在寫入前都經過遮罩。
/// </summary>
public static class FileLogging
{
    private const long FileSizeLimitBytes = 10 * 1024 * 1024;
    private const int RetainedFileCount = 14;
    private const string OutputTemplate = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext} {Message:lj}{NewLine}{Exception}";

    public static Logger Create(ProfileLayout profile) => Create(profile, new LoggingLevelSwitch(LogEventLevel.Information));

    /// <summary>
    /// 以 <paramref name="level"/> 決定記錄的最低層級：平常是資訊，詳細記錄開啟期間改為偵錯；之後改變它立即生效。
    /// </summary>
    public static Logger Create(ProfileLayout profile, LoggingLevelSwitch level)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(level);

        return new LoggerConfiguration()
            .MinimumLevel.ControlledBy(level)
            .WriteTo.File(
                new RedactingTextFormatter(new MessageTemplateTextFormatter(OutputTemplate, CultureInfo.InvariantCulture)),
                Path.Combine(profile.LogsDirectory, "maildesk-.log"),
                fileSizeLimitBytes: FileSizeLimitBytes,
                rollingInterval: RollingInterval.Day,
                rollOnFileSizeLimit: true,
                retainedFileCountLimit: RetainedFileCount)
            .CreateLogger();
    }

    /// <summary>
    /// 先把整筆事件（訊息、屬性與例外）轉成文字再遮罩，因此不論機密出現在哪個部分都會被處理。
    /// </summary>
    private sealed class RedactingTextFormatter(ITextFormatter inner) : ITextFormatter
    {
        public void Format(LogEvent logEvent, TextWriter output)
        {
            using StringWriter buffer = new(CultureInfo.InvariantCulture);
            inner.Format(logEvent, buffer);
            output.Write(SensitiveDataRedactor.Redact(buffer.ToString()));
        }
    }
}
