using MailDesk.Core.LocalArchive;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Reading.Files;

/// <summary>郵件檔的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class MessageFileStrings
{
    private MessageFileStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<MessageFileStrings>();
}

/// <summary>把郵件檔的獨立閱讀視窗放到畫面上，由介面層實作。只能在介面執行緒上呼叫。</summary>
public interface IMessageFileWindows
{
    /// <summary>
    /// 開啟一個顯示 <paramref name="file"/> 的獨立閱讀視窗：與閱讀區相同的內容管線與瀏覽器政策，來源是記憶體中的檔案
    /// （<see cref="MessageFileReading"/>），視窗提供「匯入到本機封存」「另存」「檢視原始內容」（<see cref="MessageFileActions"/>）。
    /// </summary>
    void Show(MessageFile file);
}

/// <summary>
/// 以獨立閱讀視窗開啟電腦上的郵件檔：讀入與解析交給 <see cref="IMessageFiles"/>（上限 50 MB、讀完立即關閉檔案、不寫入資料庫），
/// 成功時由 <see cref="IMessageFileWindows"/> 開啟視窗；不存在、太大、不是郵件或無法讀取時以通知列說明。
/// </summary>
/// <remarks>只能在介面執行緒上呼叫。</remarks>
public sealed class MessageFileViewer : IMessageFileViewer
{
    /// <summary>無法開啟的說明在通知列中的識別碼：同一時間只有一則，新的取代舊的。</summary>
    public const string ProblemNotificationId = "messageFile.problem";

    private readonly IMessageFiles _files;
    private readonly IMessageFileWindows _windows;
    private readonly NotificationBarService _notifications;
    private readonly StringTable _text = MessageFileStrings.Table;

    /// <param name="files">郵件檔的讀入與解析。</param>
    /// <param name="windows">開啟視窗。</param>
    /// <param name="notifications">無法開啟時的說明。</param>
    public MessageFileViewer(IMessageFiles files, IMessageFileWindows windows, NotificationBarService notifications)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(notifications);
        _files = files;
        _windows = windows;
        _notifications = notifications;
    }

    /// <inheritdoc/>
    public async Task<bool> OpenAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        MessageFileResult result = await _files.OpenAsync(path, cancellationToken).ConfigureAwait(true);
        if (result.File is not { } file)
        {
            string key = "Problem." + (result.Problem ?? MessageFileProblem.Unreadable);
            _notifications.Publish(new Notification(ProblemNotificationId, NotificationSeverity.Warning, _text[key + ".Title"], _text[key + ".Message"])
            {
                ShowAgainAfterDismissed = true,
            });
            return false;
        }

        _notifications.Remove(ProblemNotificationId);
        _windows.Show(file);
        return true;
    }
}
