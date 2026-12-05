namespace MailDesk.Core.Compose.Signatures;

/// <summary>簽名清單的一項。</summary>
/// <param name="Id">簽名。</param>
/// <param name="Name">名稱。</param>
public sealed record SignatureSummary(SignatureId Id, string Name);

/// <summary>一份簽名的完整內容。</summary>
/// <param name="Id">簽名。</param>
/// <param name="Name">名稱。</param>
/// <param name="Document">編輯器的文件模型（JSON）。</param>
/// <param name="Html">保存時編輯器序列化的 HTML（以 <c>cid:</c> 參照內嵌圖片）。</param>
/// <param name="Text">保存時編輯器序列化的純文字。</param>
/// <param name="Images">內嵌圖片。</param>
public sealed record SignatureDetails(SignatureId Id, string Name, string Document, string Html, string Text, IReadOnlyList<ComposeImage> Images);

/// <summary>保存一份簽名的內容（整份取代）。</summary>
/// <param name="Name">名稱；前後空白去掉之後不能是空的。</param>
/// <param name="Document">編輯器的文件模型（JSON）；不得含簽名、引文、轉寄標頭等具型別的區塊。</param>
/// <param name="Html">編輯器序列化的 HTML。</param>
/// <param name="Text">編輯器序列化的純文字。</param>
public sealed record SignatureEdit(string Name, string Document, string Html, string Text)
{
    /// <summary>這次加入的新圖片。已保存的圖片不必重送；HTML 不再參照的圖片在保存時刪除。</summary>
    public IReadOnlyList<ComposeImageInput> NewImages { get; init; } = [];
}

/// <summary>
/// 簽名的保存與管理（郵件資料庫），以及撰寫中插入簽名時需要的內嵌圖片複製。
/// </summary>
/// <remarks>
/// 刪除簽名時，以它為預設的身分改為沒有預設簽名；草稿中已插入的簽名內容不變。
/// 失敗以傳回值表示；只有取消擲出 <see cref="OperationCanceledException"/>，參數不合法擲出 <see cref="ArgumentException"/>。
/// </remarks>
public interface ISignatureLibrary
{
    /// <summary>簽名新增、修改或刪除之後（交易已提交）引發；處理常式在寫入的呼叫端的執行緒上執行，必須立即返回。</summary>
    event EventHandler? Changed;

    /// <summary>所有簽名，依名稱（不分大小寫）再依識別碼。</summary>
    Task<IReadOnlyList<SignatureSummary>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>一份簽名的完整內容；不存在時為 <see langword="null"/>。</summary>
    Task<SignatureDetails?> GetAsync(SignatureId signature, CancellationToken cancellationToken = default);

    /// <summary>新增一份簽名。</summary>
    /// <exception cref="ArgumentException">名稱是空的。</exception>
    Task<SignatureId> CreateAsync(SignatureEdit edit, CancellationToken cancellationToken = default);

    /// <summary>整份取代一份簽名的內容；不存在時傳回 <see langword="false"/>。</summary>
    /// <exception cref="ArgumentException">名稱是空的。</exception>
    Task<bool> UpdateAsync(SignatureId signature, SignatureEdit edit, CancellationToken cancellationToken = default);

    /// <summary>刪除一份簽名與它的圖片；不存在時傳回 <see langword="false"/>。</summary>
    Task<bool> DeleteAsync(SignatureId signature, CancellationToken cancellationToken = default);

    /// <summary>讀出一張已保存圖片的位元組（管理介面的編輯器顯示用）；不存在或內容檔案遺失時為 <see langword="null"/>。</summary>
    Task<byte[]?> ReadImageAsync(long image, CancellationToken cancellationToken = default);

    /// <summary>
    /// 把簽名 HTML 參照的內嵌圖片複製成草稿的內嵌附件（Content-ID 不變；草稿已有相同 Content-ID 的內嵌附件時略過）。
    /// 不使草稿成為已修改；之後撰寫檢視經由草稿的變動通知取得新的附件。
    /// </summary>
    Task<ComposeImageCopyResult> CopyImagesToDraftAsync(SignatureId signature, DraftId draft, CancellationToken cancellationToken = default);
}
