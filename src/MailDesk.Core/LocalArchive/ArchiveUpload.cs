using MailDesk.Core.Mailbox;

namespace MailDesk.Core.LocalArchive;

/// <summary>上傳之前的檢查。</summary>
/// <param name="Messages">可以上傳的本機封存郵件數（選取中不是本機封存的郵件不算）。</param>
/// <param name="AlreadyUploaded">
/// 其中原始內容相同的郵件已經上傳到這個資料夾、或正在上傳的封數；大於零時先警告，使用者確認之後才上傳（伺服器上會有重複的郵件）。
/// </param>
public sealed record ArchiveUploadCheck(int Messages, int AlreadyUploaded);

/// <summary>開始的上傳。</summary>
/// <param name="Request">上傳要求的識別碼；活動明細以它為一列。</param>
/// <param name="Messages">要上傳的郵件數。</param>
public sealed record ArchiveUploadStarted(long Request, int Messages);

/// <summary>
/// 把本機封存的郵件上傳到有伺服器的帳號的資料夾（IMAP APPEND，已讀）。上傳是背景的工作，由目的帳號的同步執行者在連線時執行，
/// 出現在活動明細中、可以重試或放棄，不能復原；本機封存的郵件保留不變。所有方法都可以從任何執行緒呼叫。
/// </summary>
/// <remarks>
/// APPEND 不是冪等的：結果不明（送出之後連線中斷）時，下一次先以 Message-ID 在目的資料夾核對，找到就完成、找不到才再附加，
/// 所以重試不會讓伺服器上出現第二份。
/// </remarks>
public interface IArchiveUpload
{
    /// <summary>上傳之前的檢查：可以上傳的郵件數，以及其中已經上傳到這個資料夾（或正在上傳）的封數。</summary>
    /// <param name="messages">選取的郵件。</param>
    /// <param name="destination">目的帳號的資料夾或標籤。</param>
    /// <param name="cancellationToken">取消。</param>
    Task<ArchiveUploadCheck> CheckAsync(IReadOnlyCollection<MessageId> messages, FolderId destination, CancellationToken cancellationToken = default);

    /// <summary>
    /// 建立上傳要求並請目的帳號開始上傳。選取中不是本機封存的郵件略過。
    /// </summary>
    /// <param name="messages">選取的郵件。</param>
    /// <param name="destination">目的帳號的資料夾或標籤。</param>
    /// <param name="cancellationToken">取消；要求寫入之後不再取消。</param>
    /// <returns>開始的上傳；沒有可以上傳的郵件，或目的地不是有伺服器的帳號的資料夾或標籤時為 <see langword="null"/>。</returns>
    Task<ArchiveUploadStarted?> UploadAsync(IReadOnlyCollection<MessageId> messages, FolderId destination, CancellationToken cancellationToken = default);
}

/// <summary>上傳在活動明細中的名稱與上傳特有的失敗原因（介面以它們對應說明文字）。</summary>
public static class ArchiveUploads
{
    /// <summary>活動明細中上傳要求的動作名稱。</summary>
    public const string ActivityAction = "UploadToAccount";

    /// <summary>要上傳的原始內容已不在內容檔案區；重試也不會成功。</summary>
    public const string ContentMissing = "ArchiveContentMissing";

    /// <summary>上傳的結果不明，而郵件沒有 Message-ID 無法核對；重試可能讓伺服器上出現重複的郵件，由使用者決定。</summary>
    public const string ResultUnknown = "UploadResultUnknown";
}
