using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Reading;

/// <summary>
/// 附件預覽的文字解碼：與內文相同的字元集規則。所有成員都可以從任何執行緒呼叫。
/// </summary>
public interface IAttachmentTextReader
{
    /// <summary>
    /// 附件部分宣告的字元集（MIME 部分記錄的值）。郵件不在信箱中（例如開啟的郵件檔，識別碼不是正數）、部分不存在或沒有宣告時為
    /// <see langword="null"/>，解碼時改依內文的偵測規則。
    /// </summary>
    Task<string?> GetDeclaredCharsetAsync(MessageId message, string section, CancellationToken cancellationToken = default);

    /// <summary>
    /// 依宣告的字元集解碼：開頭有位元組順序記號時依記號；宣告的是 Unicode 以外的字元集、內容卻整段是有效的 UTF-8 時以 UTF-8 解碼；
    /// 沒有宣告或不認得名稱時，是有效的 UTF-8 就以 UTF-8，否則以 windows-1252 解碼。無效的位元組成為 U+FFFD，不擲出例外。
    /// </summary>
    /// <param name="content">附件的位元組（可以是前段）。</param>
    /// <param name="declaredCharset">宣告的字元集；沒有時為 <see langword="null"/>。</param>
    /// <param name="message">郵件的識別碼，只用於日誌。</param>
    /// <param name="section">部分編號，只用於日誌。</param>
    string Decode(ReadOnlySpan<byte> content, string? declaredCharset, MessageId message, string section);
}
