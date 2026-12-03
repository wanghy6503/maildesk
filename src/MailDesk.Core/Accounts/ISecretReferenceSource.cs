namespace MailDesk.Core.Accounts;

/// <summary>
/// 參照機密的一個來源，例如帳號的連線設定、OAuth 用戶端登錄。啟動後的機密清理列舉所有登錄的來源，
/// 只刪除沒有任何來源參照的機密；之後新增的機密種類（例如 AI 的金鑰）以登錄自己的來源加入。
/// </summary>
public interface ISecretReferenceSource
{
    /// <summary>這個來源目前參照的所有機密。</summary>
    /// <remarks>無法完整讀取時擲出例外，不得回傳部分的結果：機密清理因此這次不刪除任何機密。</remarks>
    Task<IReadOnlySet<SecretId>> ListReferencedSecretsAsync(CancellationToken cancellationToken = default);
}
