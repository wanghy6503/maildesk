using System.Text;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.LocalArchive;

/// <summary>匯出資料夾的格式。</summary>
public enum FolderExportFormat
{
    /// <summary>每封郵件一個 EML 檔，寫到選擇的資料夾。</summary>
    EmlFiles,

    /// <summary>一個 mbox 檔（mboxrd：以 <c>From </c> 開頭的行，包含前面已有 <c>&gt;</c> 的，都再加上一個 <c>&gt;</c>）。</summary>
    Mbox,
}

/// <summary>匯出資料夾的進度。</summary>
/// <param name="Processed">已處理（寫出或略過）的郵件數。</param>
/// <param name="Total">資料夾中要匯出的郵件數。</param>
public readonly record struct FolderExportProgress(int Processed, int Total);

/// <summary>匯出資料夾的結果。</summary>
/// <param name="Exported">寫出的郵件數。</param>
/// <param name="Skipped">缺少完整原始內容而且無法下載、因此略過的郵件數。</param>
/// <param name="Cancelled">使用者取消：EML 檔中已寫出的保留、寫到一半的刪除；mbox 檔整個不留下。</param>
/// <param name="Files">寫出的檔案（EML 檔為每封一個，mbox 為一個；取消的 mbox 沒有）。</param>
public sealed record FolderExportResult(int Exported, int Skipped, bool Cancelled, IReadOnlyList<string> Files);

/// <summary>
/// 匯出原始郵件。一律使用完整原始內容（伺服器上的原件，或本機封存的原始檔），尚未下載時先下載；
/// 永遠不把重新組合的 MIME 部分當成原始郵件匯出。檔案先寫到目的地旁的暫存檔，完整之後才改為正式的名稱，
/// 失敗或取消時不留下寫到一半的檔案。所有方法都可以從任何執行緒呼叫。
/// </summary>
public interface IMessageExport
{
    /// <summary>
    /// 把一封郵件的完整原始內容寫成 <paramref name="path"/>（已存在時取代）。無法取得完整原始內容（例如離線）時不寫入任何檔案，
    /// 以結果說明原因與尚未下載的部分。
    /// </summary>
    /// <param name="message">郵件。</param>
    /// <param name="path">檔案的絕對路徑；由使用者在對話框中選擇。</param>
    /// <param name="cancellationToken">取消；不留下任何檔案。</param>
    /// <exception cref="OperationCanceledException">被取消。</exception>
    Task<RawExportResult> ExportMessageAsync(MessageId message, string path, CancellationToken cancellationToken = default);

    /// <summary>
    /// 匯出一個資料夾或標籤中的所有郵件，依收信時間由舊到新。缺少完整原始內容的先下載，無法下載的略過並計數。
    /// EML 檔的檔名由主旨產生（<see cref="ExportFileNames.ForSubject"/>），同一個資料夾中已有同名檔案時加上序號。
    /// </summary>
    /// <param name="collection">資料夾或標籤。</param>
    /// <param name="format">格式。</param>
    /// <param name="destination">EML 檔：要寫入的資料夾（必須存在）；mbox：檔案的絕對路徑（已存在時取代）。</param>
    /// <param name="fallbackName">主旨是空的時候的檔名（介面語言的「郵件」）。</param>
    /// <param name="progress">進度。</param>
    /// <param name="cancellationToken">在郵件之間與寫入中取消。</param>
    Task<FolderExportResult> ExportFolderAsync(
        FolderId collection,
        FolderExportFormat format,
        string destination,
        string fallbackName,
        IProgress<FolderExportProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>匯出檔名的規則。純函式。</summary>
public static class ExportFileNames
{
    /// <summary>檔名（不含副檔名）最多的字元數。</summary>
    public const int MaxLength = 120;

    /// <summary>EML 檔的副檔名。</summary>
    public const string EmlExtension = ".eml";

    /// <summary>Windows 的裝置名稱：檔名在第一個句點之前的部分是其中之一時，不論副檔名都指向裝置而不是檔案。</summary>
    private static readonly string[] Reserved =
    [
        "CON", "PRN", "AUX", "NUL",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    ];

    /// <summary>
    /// 由主旨產生檔名（不含副檔名）：移除檔名不允許的字元、控制字元與雙向格式字元，連續的空白合併成一個，去掉前後的空白與結尾的句點，
    /// 最長 <see cref="MaxLength"/> 個字元（不把代理字組從中間切開）；結果是空的，或第一個句點之前是裝置名稱時使用 <paramref name="fallback"/>。
    /// </summary>
    /// <param name="subject">主旨；沒有時為 <see langword="null"/>。</param>
    /// <param name="fallback">介面語言的「郵件」。</param>
    public static string ForSubject(string? subject, string fallback)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fallback);
        var name = new StringBuilder();
        bool space = false;
        foreach (char c in subject ?? string.Empty)
        {
            if (IsBidirectionalFormat(c))
            {
                continue;
            }

            if (char.IsWhiteSpace(c) || char.IsControl(c) || IsInvalid(c))
            {
                space = name.Length > 0;
                continue;
            }

            if (space)
            {
                name.Append(' ');
                space = false;
            }

            name.Append(c);
        }

        string result = name.ToString();
        if (result.Length > MaxLength)
        {
            int length = char.IsHighSurrogate(result[MaxLength - 1]) ? MaxLength - 1 : MaxLength;
            result = result[..length];
        }

        result = result.TrimEnd(' ', '.');
        string device = result.Split('.')[0].TrimEnd(' ');
        return result.Length == 0 || Array.Exists(Reserved, reserved => string.Equals(reserved, device, StringComparison.OrdinalIgnoreCase))
            ? fallback
            : result;
    }

    /// <summary>
    /// 資料夾中還沒有被使用的檔名：<paramref name="name"/> 加副檔名；已被使用時依序加上「 (2)」「 (3)」⋯。
    /// 比對不分大小寫（Windows 的檔名不分大小寫）。
    /// </summary>
    /// <param name="name">不含副檔名的名稱。</param>
    /// <param name="extension">副檔名，含句點。</param>
    /// <param name="taken">已被使用的檔名（含副檔名）；判斷時視為不分大小寫。</param>
    public static string Unique(string name, string extension, Func<string, bool> taken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(extension);
        ArgumentNullException.ThrowIfNull(taken);
        string candidate = name + extension;
        for (int number = 2; taken(candidate); number++)
        {
            candidate = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{name} ({number}){extension}");
        }

        return candidate;
    }

    private static bool IsInvalid(char c) => c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*';

    /// <summary>雙向格式字元：可以讓另存對話框與檔案總管顯示的檔名（包括副檔名）與實際的不同。</summary>
    private static bool IsBidirectionalFormat(char c) => c is '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');
}
