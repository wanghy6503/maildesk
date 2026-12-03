namespace MailDesk.Core.Accounts;

/// <summary>匯入的 OAuth 用戶端無法使用的原因。</summary>
public enum OAuthClientImportProblem
{
    /// <summary>不是 JSON 物件，或看不出是 Google 的用戶端設定檔。</summary>
    NotClientFile,

    /// <summary>設定檔是網頁應用程式（<c>web</c>）或其他類型，不是桌面應用程式（<c>installed</c>）。</summary>
    NotDesktopClient,

    /// <summary>缺少用戶端識別碼。</summary>
    MissingClientId,

    /// <summary>缺少用戶端密鑰。</summary>
    MissingClientSecret,

    /// <summary>用戶端識別碼的格式不對：含有空白或控制字元，或 Microsoft 的應用程式識別碼不是 GUID。</summary>
    InvalidClientId,

    /// <summary>Microsoft 的租用戶不是 GUID 或網域名稱。</summary>
    InvalidTenant,
}

/// <summary>匯入 OAuth 用戶端的結果：成功時是新的登錄，失敗時是原因；失敗不改變原本的登錄。</summary>
public sealed class OAuthClientImportResult
{
    private OAuthClientImportResult(OAuthClientRegistration? registration, OAuthClientImportProblem? problem)
    {
        Registration = registration;
        Problem = problem;
    }

    /// <summary>成功時是新的登錄；它的密鑰參照指向登錄自己的機密，帳號要用 <see cref="IOAuthClientRegistry.CopyForAccountAsync"/> 複製。</summary>
    public OAuthClientRegistration? Registration { get; }

    /// <summary>失敗的原因；成功時為 <see langword="null"/>。</summary>
    public OAuthClientImportProblem? Problem { get; }

    public bool Succeeded => Registration is not null;

    public static OAuthClientImportResult Imported(OAuthClientRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        return new OAuthClientImportResult(registration, null);
    }

    public static OAuthClientImportResult Rejected(OAuthClientImportProblem problem) =>
        Enum.IsDefined(problem)
            ? new OAuthClientImportResult(null, problem)
            : throw new ArgumentOutOfRangeException(nameof(problem), "The import problem is not a defined value.");

    public override string ToString() => Registration is null ? $"Rejected {Problem}" : $"Imported {Registration}";
}

/// <summary>
/// 使用者匯入的 OAuth 用戶端登錄，每個供應者最多一個。用戶端密鑰是機密，登錄只保存它的參照。
/// 帳號不直接參照登錄：新增帳號時以 <see cref="CopyForAccountAsync"/> 取得自己的一份，所以重新匯入不影響既有的帳號。
/// </summary>
public interface IOAuthClientRegistry
{
    /// <summary>目前登錄的用戶端；沒有時為 <see langword="null"/>。</summary>
    Task<OAuthClientRegistration?> GetAsync(OAuthProvider provider, CancellationToken cancellationToken = default);

    /// <summary>
    /// 匯入 Google 的用戶端設定檔（桌面應用程式，<c>installed</c> 類型的 JSON）。只取用其中的用戶端識別碼與密鑰，
    /// 檔案中的網址一律忽略。成功時取代原本的 Google 登錄並刪除舊的密鑰。
    /// </summary>
    /// <param name="clientFileContent">設定檔的內容（呼叫端讀取檔案）。</param>
    /// <param name="cancellationToken">寫入開始之前取消時不改變任何東西，擲出 <see cref="OperationCanceledException"/>。</param>
    /// <returns>內容不是可用的設定檔時是失敗的原因，不改變任何東西。</returns>
    Task<OAuthClientImportResult> ImportGoogleAsync(string clientFileContent, CancellationToken cancellationToken = default);

    /// <summary>匯入 Microsoft 的應用程式（用戶端）識別碼與選用的租用戶，取代原本的 Microsoft 登錄。</summary>
    /// <param name="clientId">應用程式識別碼（GUID）；前後的空白會被去除。</param>
    /// <param name="tenant">租用戶（GUID 或網域名稱）；空白或 <see langword="null"/> 表示 <c>common</c>。</param>
    /// <param name="cancellationToken">寫入開始之前取消時不改變任何東西，擲出 <see cref="OperationCanceledException"/>。</param>
    Task<OAuthClientImportResult> ImportMicrosoftAsync(string clientId, string? tenant, CancellationToken cancellationToken = default);

    /// <summary>
    /// 新增帳號時為帳號複製一份登錄的用戶端：有密鑰時建立一個新的機密存放同樣的值。
    /// 回傳的用戶端放進帳號的連線設定；新增失敗或取消時呼叫端刪除它的密鑰機密（若有）。
    /// </summary>
    /// <returns>沒有登錄這個供應者的用戶端時為 <see langword="null"/>。</returns>
    /// <exception cref="MailErrorException">
    /// 登錄的密鑰不存在（<see cref="MailErrorReason.SecretMissing"/>）或無法解密（<see cref="MailErrorReason.SecretUndecryptable"/>）；
    /// 使用者要重新匯入用戶端。這時沒有建立任何機密。
    /// </exception>
    Task<OAuthClientRegistration?> CopyForAccountAsync(OAuthProvider provider, CancellationToken cancellationToken = default);

    /// <summary>登錄參照的所有機密，供啟動後的機密清理判斷哪些機密仍被參照；讀取失敗時例外交給呼叫端，這次不清理。</summary>
    Task<IReadOnlySet<SecretId>> ListSecretsAsync(CancellationToken cancellationToken = default);
}
