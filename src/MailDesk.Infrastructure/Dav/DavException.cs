using MailDesk.Core.Accounts;

namespace MailDesk.Infrastructure.Dav;

/// <summary>DAV 操作失敗的具體原因；介面依它說明，重試與退避依 <see cref="DavException.Error"/> 的類別。</summary>
public enum DavFailure
{
    /// <summary>網址不是 https，或轉址到非 https 的網址；請求沒有送出。</summary>
    HttpsRequired,

    /// <summary>網址（含轉址的目標）不屬於服務的來源（探索起點的可註冊網域，或同一個 IP 位址）；請求沒有送出。</summary>
    OutsideOrigin,

    /// <summary>轉址超過上限。</summary>
    TooManyRedirects,

    /// <summary>伺服器的憑證不受信任，而且不是帳號放行的憑證；錯誤附有憑證資訊。</summary>
    CertificateUntrusted,

    /// <summary>無法連線、連線中斷或逾時。</summary>
    Network,

    /// <summary>伺服器拒絕帳密或權杖（401）。</summary>
    CredentialRejected,

    /// <summary>伺服器拒絕存取（403）。</summary>
    Forbidden,

    /// <summary>網址不存在（404、410），例如通訊錄或行事曆已在伺服器刪除。</summary>
    NotFound,

    /// <summary>伺服器暫時無法服務（5xx、408、429）；可能附有 <see cref="DavException.RetryAfter"/>。</summary>
    ServerUnavailable,

    /// <summary>其他不預期的狀態碼。</summary>
    UnexpectedStatus,

    /// <summary>回應無法解讀：不是合法的 XML、含有文件類型宣告，或缺少必要的元素。</summary>
    InvalidResponse,

    /// <summary>回應本文超過上限，讀取已中止。</summary>
    ResponseTooLarge,

    /// <summary>探索找不到這種服務：沒有主體或首頁集合。</summary>
    ServiceNotFound,

    /// <summary>
    /// DNS 服務紀錄指向的主機與電子郵件不屬於同一個可註冊網域（DNS 的回應沒有驗證，可能被竄改）：送出任何帳密之前停下，
    /// 由使用者確認那台主機（<see cref="DavException.Host"/>），確認後帶著它重新探索。
    /// </summary>
    HostConfirmationRequired,
}

/// <summary>
/// DAV 操作的失敗。<see cref="Error"/> 是錯誤分類（類別決定重試與退避），<see cref="Failure"/> 是給介面說明的具體原因。
/// 訊息只含原因與狀態碼，不含網址、帳密或伺服器的回應內容，可以直接寫入日誌。
/// </summary>
public sealed class DavException : Exception
{
    public DavException(DavFailure failure, MailError error, Exception? innerException = null)
        : base($"{failure}: {error ?? throw new ArgumentNullException(nameof(error))}", innerException)
    {
        Failure = failure;
        Error = error;
    }

    public DavFailure Failure { get; }

    public MailError Error { get; }

    /// <summary>伺服器回應的狀態碼；沒有收到回應時為 <see langword="null"/>。</summary>
    public int? StatusCode { get; init; }

    /// <summary>伺服器以 <c>Retry-After</c> 要求的等待時間；沒有時為 <see langword="null"/>。上限由呼叫端決定。</summary>
    public TimeSpan? RetryAfter { get; init; }

    /// <summary>需要使用者確認的主機（<see cref="DavFailure.HostConfirmationRequired"/>，ASCII 形式）；其他情形為 <see langword="null"/>。</summary>
    public string? Host { get; init; }
}
