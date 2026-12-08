using System.Globalization;
using MailDesk.Core.Accounts;

namespace MailDesk.Infrastructure.Dav;

/// <summary>
/// DAV 失敗與錯誤分類的對應：帳密被拒是驗證類；網路與逾時是網路類；5xx、408、429 是伺服器暫時無法服務；
/// 不能送出的網址與 403 是政策類（重試沒有用）；集合不存在是資料類；無法解讀的回應與其他狀態碼是協定類；
/// 回應太大是資料類（內容無法使用）；找不到服務視為帳號沒有啟用這個協定。診斷只含代碼與狀態碼。
/// </summary>
internal static class DavErrors
{
    public static DavException HttpsRequired() =>
        new(DavFailure.HttpsRequired, new MailError(MailErrorReason.AccessBlocked, "https-required"));

    public static DavException OutsideOrigin() =>
        new(DavFailure.OutsideOrigin, new MailError(MailErrorReason.AccessBlocked, "outside-origin"));

    public static DavException TooManyRedirects() =>
        new(DavFailure.TooManyRedirects, new MailError(MailErrorReason.UnexpectedResponse, "redirects"));

    public static DavException InvalidResponse(string what) =>
        new(DavFailure.InvalidResponse, new MailError(MailErrorReason.UnexpectedResponse, what));

    public static DavException ResponseTooLarge() =>
        new(DavFailure.ResponseTooLarge, new MailError(MailErrorReason.ContentInvalid, "response-too-large"));

    public static DavException ServiceNotFound(string what) =>
        new(DavFailure.ServiceNotFound, new MailError(MailErrorReason.ProtocolDisabled, what));

    public static DavException HostConfirmationRequired(string host) =>
        new(DavFailure.HostConfirmationRequired, new MailError(MailErrorReason.AccessBlocked, "host-confirmation")) { Host = host };

    public static DavException CertificateUntrusted(ServerCertificateInfo certificate, Exception innerException) =>
        new(DavFailure.CertificateUntrusted, new MailError(MailErrorReason.CertificateUntrusted) { Certificate = certificate }, innerException);

    public static DavException Network(MailErrorReason reason, string diagnostic, Exception? innerException = null) =>
        new(DavFailure.Network, new MailError(reason, diagnostic), innerException);

    /// <summary>讀取類請求（PROPFIND、REPORT）得到的非成功狀態碼。</summary>
    public static DavException Status(int status, TimeSpan? retryAfter)
    {
        (DavFailure failure, MailErrorReason reason) = status switch
        {
            401 => (DavFailure.CredentialRejected, MailErrorReason.CredentialRejected),
            403 => (DavFailure.Forbidden, MailErrorReason.AccessBlocked),
            404 or 410 => (DavFailure.NotFound, MailErrorReason.FolderMissing),
            501 => (DavFailure.UnexpectedStatus, MailErrorReason.CommandRejected),
            408 or 429 or >= 500 => (DavFailure.ServerUnavailable, MailErrorReason.ServerUnavailable),
            >= 400 => (DavFailure.UnexpectedStatus, MailErrorReason.CommandRejected),
            _ => (DavFailure.UnexpectedStatus, MailErrorReason.UnexpectedResponse),
        };

        return new DavException(failure, new MailError(reason, "http=" + status.ToString(CultureInfo.InvariantCulture)))
        {
            StatusCode = status,
            RetryAfter = retryAfter,
        };
    }
}
