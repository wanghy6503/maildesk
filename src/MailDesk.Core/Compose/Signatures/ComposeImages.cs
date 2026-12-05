namespace MailDesk.Core.Compose.Signatures;

/// <summary>
/// 簽名或範本的一張內嵌圖片（內容在內容檔案區）。文件中的圖片節點以 <c>cid</c> 參照 <see cref="ContentId"/>；
/// 插入草稿時複製成草稿的內嵌附件，Content-ID 不變。
/// </summary>
/// <param name="Id">圖片的識別碼（在所有簽名與範本之間唯一）。</param>
/// <param name="ContentId">Content-ID（不含角括號）。</param>
/// <param name="FileName">檔名。</param>
/// <param name="ContentType">MIME 類型。</param>
/// <param name="Size">位元組數。</param>
public sealed record ComposeImage(long Id, string ContentId, string FileName, string ContentType, long Size);

/// <summary>保存簽名或範本時一併加入的新圖片（編輯中貼上或插入的）。</summary>
/// <param name="ContentId">Content-ID（不含角括號）；文件的圖片節點以它參照。在所有簽名、範本與草稿之間應該唯一（以亂數產生）。</param>
/// <param name="FileName">檔名。</param>
/// <param name="ContentType">MIME 類型。</param>
/// <param name="Content">圖片的位元組。</param>
public sealed record ComposeImageInput(string ContentId, string FileName, string ContentType, ReadOnlyMemory<byte> Content);

/// <summary>把簽名或範本的內嵌圖片複製成草稿的內嵌附件的結果。</summary>
/// <param name="Copied">新加入草稿的圖片數（草稿已經有相同 Content-ID 的內嵌附件時不重複加入，也不計入）。</param>
/// <param name="TooLarge">因為加入後附件與內嵌圖片的總和會超過上限而沒有加入的圖片數。</param>
/// <param name="DraftEditable">草稿存在而且是編輯中；為否時什麼都沒有加入。</param>
public sealed record ComposeImageCopyResult(int Copied, int TooLarge, bool DraftEditable)
{
    /// <summary>草稿不存在或不是編輯中。</summary>
    public static ComposeImageCopyResult NotEditable { get; } = new(0, 0, DraftEditable: false);
}
