using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Mime;

/// <summary>一封郵件的資料中無法正常解讀的地方。郵件仍然以其他可用的值寫入。</summary>
public enum MessageDataIssue
{
    /// <summary>伺服器沒有回傳 ENVELOPE：主旨是空字串，位址、Message-ID 與 Date 都沒有。</summary>
    EnvelopeMissing,

    /// <summary>伺服器沒有回傳 BODYSTRUCTURE：郵件沒有 MIME 部分，之後只能下載完整原始內容。</summary>
    BodyStructureMissing,

    /// <summary>部分編號不是以點分隔的數字；這個部分無法下載，不寫入。</summary>
    InvalidPartSpecifier,

    /// <summary>部分編號與前面的部分重複；只保留第一個。</summary>
    DuplicatePartSpecifier,

    /// <summary>MIME 結構的巢狀層數超過上限；更深的部分不寫入。</summary>
    StructureTooDeep,

    /// <summary>沒有任何子部分的多部分。</summary>
    EmptyMultipart,

    /// <summary><c>multipart/related</c> 的 <c>start</c> 參數找不到對應的部分；改以第一個部分為根。</summary>
    RelatedStartNotFound,

    /// <summary>內文部分宣告的字元集不認得；字元集保留宣告的值，解碼時先試 UTF-8 再以 Latin-1。</summary>
    UnrecognizedCharset,

    /// <summary>不認得的 Content-Transfer-Encoding；內容會原樣保存，大小不估計解碼。</summary>
    UnrecognizedTransferEncoding,

    /// <summary>檔名中有無法解碼的部分（例如不認得字元集的 RFC 2231 編碼）；保留可讀的原文。</summary>
    UndecodedFileName,
}

/// <summary>一個資料問題。只帶有協定資料（部分編號、字元集或傳輸編碼的名稱），不含位址、主旨、檔名與內文，可以直接寫入日誌。</summary>
/// <param name="Issue">問題的種類。</param>
/// <param name="Section">相關的部分編號；與部分無關時為 <see langword="null"/>。</param>
/// <param name="Detail">相關的協定值（例如不認得的字元集名稱），已去除不可列印的字元並限制長度；沒有時為 <see langword="null"/>。</param>
public sealed record MessageDataProblem(MessageDataIssue Issue, string? Section = null, string? Detail = null);

/// <summary><see cref="IncomingMessageMapper.Map"/> 的結果。</summary>
/// <param name="Message">寫入儲存的郵件。</param>
/// <param name="PreviewSnippet">
/// 由伺服器預覽文字產生的摘要；內文下載之前作為郵件的摘要（新建立的郵件以 <c>MailStore.SetSnippet</c> 寫入）。
/// 伺服器沒有提供時為 <see langword="null"/>。
/// </param>
/// <param name="Problems">無法正常解讀的地方；空的表示沒有問題。呼叫端以郵件的 UID 與這些問題記錄日誌。</param>
public sealed record MessageMapping(IncomingMessage Message, string? PreviewSnippet, IReadOnlyList<MessageDataProblem> Problems);
