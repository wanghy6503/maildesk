namespace MailDesk.Core.Reading;

/// <summary>一鍵退訂的結果。</summary>
public enum OneClickUnsubscribeOutcome
{
    /// <summary>伺服器以 2xx 回應：退訂的要求已被接受（寄件者可能還要一段時間才停止寄送）。</summary>
    Succeeded,

    /// <summary>伺服器要求轉址；轉址不被跟隨，視為失敗。</summary>
    Redirected,

    /// <summary>伺服器以 2xx 與轉址以外的狀態回應（<see cref="OneClickUnsubscribeResult.StatusCode"/>）。</summary>
    Refused,

    /// <summary>時間上限內沒有收到回應。</summary>
    TimedOut,

    /// <summary>無法連線（名稱解析、連線或傳輸失敗）。</summary>
    Unreachable,
}

/// <summary>一鍵退訂的結果與伺服器回應的狀態碼。</summary>
/// <param name="Outcome">結果。</param>
/// <param name="StatusCode">伺服器回應的 HTTP 狀態碼；沒有收到回應時為 <see langword="null"/>。</param>
public sealed record OneClickUnsubscribeResult(OneClickUnsubscribeOutcome Outcome, int? StatusCode = null);

/// <summary>
/// 送出一鍵退訂的要求：對網址送出本體為 <c>List-Unsubscribe=One-Click</c> 的 POST
/// （<c>Content-Type: application/x-www-form-urlencoded</c>），不帶 Cookie、認證與 <c>Referer</c>，不跟隨轉址，有時間上限。
/// </summary>
/// <remarks>只在使用者確認之後呼叫；呼叫端負責選出網址（一鍵退訂的網址一定是 <c>https</c>）。</remarks>
public interface IOneClickUnsubscriber
{
    /// <summary>
    /// 送出要求並等待回應的狀態（不讀取回應的內容）。失敗以結果表示，不擲出例外；呼叫端取消時擲出 <see cref="OperationCanceledException"/>。
    /// </summary>
    /// <param name="target">絕對的 <c>http</c>／<c>https</c> 網址，不含使用者名稱與密碼。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="ArgumentException"><paramref name="target"/> 不是絕對的 <c>http</c>／<c>https</c> 網址，或含有使用者名稱與密碼。</exception>
    Task<OneClickUnsubscribeResult> UnsubscribeAsync(Uri target, CancellationToken cancellationToken = default);
}
