using MailDesk.Core.Compose.Signatures;

namespace MailDesk.Core.Compose.Templates;

/// <summary>範本清單的一項。</summary>
/// <param name="Id">範本。</param>
/// <param name="Name">名稱。</param>
/// <param name="Subject">主旨；沒有時是空字串。</param>
public sealed record TemplateSummary(TemplateId Id, string Name, string Subject);

/// <summary>一份範本的完整內容。</summary>
/// <param name="Id">範本。</param>
/// <param name="Name">名稱。</param>
/// <param name="Subject">主旨；沒有時是空字串。</param>
/// <param name="Document">編輯器的文件模型（JSON），範本變數是 <c>templateVariable</c> 節點。</param>
/// <param name="Html">保存時編輯器序列化的 HTML。</param>
/// <param name="Text">保存時編輯器序列化的純文字。</param>
/// <param name="Images">內嵌圖片。</param>
public sealed record TemplateDetails(TemplateId Id, string Name, string Subject, string Document, string Html, string Text, IReadOnlyList<ComposeImage> Images);

/// <summary>保存一份範本的內容（整份取代）。</summary>
/// <param name="Name">名稱；前後空白去掉之後不能是空的。</param>
/// <param name="Subject">主旨；沒有時是空字串。</param>
/// <param name="Document">編輯器的文件模型（JSON）；文字中的 <c>{{名稱}}</c> 先以 <see cref="TemplateDocument.ParseVariables"/> 轉為範本變數節點。</param>
/// <param name="Html">編輯器序列化的 HTML。</param>
/// <param name="Text">編輯器序列化的純文字。</param>
public sealed record TemplateEdit(string Name, string Subject, string Document, string Html, string Text)
{
    /// <summary>這次加入的新圖片。已保存的圖片不必重送；HTML 不再參照的圖片在保存時刪除。</summary>
    public IReadOnlyList<ComposeImageInput> NewImages { get; init; } = [];
}

/// <summary>
/// 範本的保存與管理（郵件資料庫），以及插入範本時需要的內嵌圖片複製。
/// 失敗以傳回值表示；只有取消擲出 <see cref="OperationCanceledException"/>，參數不合法擲出 <see cref="ArgumentException"/>。
/// </summary>
public interface ITemplateLibrary
{
    /// <summary>範本新增、修改或刪除之後（交易已提交）引發；處理常式在寫入的呼叫端的執行緒上執行，必須立即返回。</summary>
    event EventHandler? Changed;

    /// <summary>所有範本，依名稱（不分大小寫）再依識別碼。</summary>
    Task<IReadOnlyList<TemplateSummary>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>一份範本的完整內容；不存在時為 <see langword="null"/>。</summary>
    Task<TemplateDetails?> GetAsync(TemplateId id, CancellationToken cancellationToken = default);

    /// <summary>新增一份範本。</summary>
    /// <exception cref="ArgumentException">名稱是空的。</exception>
    Task<TemplateId> CreateAsync(TemplateEdit edit, CancellationToken cancellationToken = default);

    /// <summary>整份取代一份範本的內容；不存在時傳回 <see langword="false"/>。</summary>
    /// <exception cref="ArgumentException">名稱是空的。</exception>
    Task<bool> UpdateAsync(TemplateId id, TemplateEdit edit, CancellationToken cancellationToken = default);

    /// <summary>刪除一份範本與它的圖片；不存在時傳回 <see langword="false"/>。</summary>
    Task<bool> DeleteAsync(TemplateId id, CancellationToken cancellationToken = default);

    /// <summary>讀出一張已保存圖片的位元組（管理介面的編輯器顯示用）；不存在或內容檔案遺失時為 <see langword="null"/>。</summary>
    Task<byte[]?> ReadImageAsync(long image, CancellationToken cancellationToken = default);

    /// <summary>
    /// 把範本 HTML 參照的內嵌圖片複製成草稿的內嵌附件（Content-ID 不變；草稿已有相同 Content-ID 的內嵌附件時略過）。
    /// 插入範本是使用者的修改，所以加入圖片也使草稿成為已修改。
    /// </summary>
    Task<ComposeImageCopyResult> CopyImagesToDraftAsync(TemplateId id, DraftId draft, CancellationToken cancellationToken = default);
}
