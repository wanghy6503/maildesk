namespace MailDesk.Core.Compose.Identities;

/// <summary>
/// 簽名內容的來源。撰寫檢視切換寄件身分時，以它取得新身分預設簽名的內容來替換草稿中的簽名；
/// 容器中沒有實作時撰寫檢視不插入簽名（只在新身分沒有預設簽名時移除舊的預設簽名）。
/// </summary>
public interface ISignatureSource
{
    /// <summary>簽名序列化的 HTML 與純文字；簽名不存在時為 <see langword="null"/>。</summary>
    /// <param name="signature">簽名。</param>
    /// <param name="cancellationToken">取消讀取；取消時擲出 <see cref="OperationCanceledException"/>。</param>
    Task<SignatureContent?> GetAsync(SignatureId signature, CancellationToken cancellationToken = default);
}
