namespace MailDesk.Infrastructure.Dav;

/// <summary>DAV 請求的期限與大小上限。預設值就是產品使用的值；測試以 <see langword="with"/> 縮小。</summary>
public sealed record DavOptions
{
    /// <summary>一個 HTTP 請求的期限，包含連線、TLS 交握與讀完回應本文；轉址的每一段各自計算。</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>一個回應本文的上限（解壓縮之後的位元組數）；超過時中止讀取，視為資料錯誤。</summary>
    public long MaxResponseBytes { get; init; } = 20 * 1024 * 1024;

    /// <summary>一個資源（一張 vCard 或一份 iCalendar）的上限（UTF-8 位元組數）；超過的回報「太大」，不回傳內容。</summary>
    public int MaxResourceBytes { get; init; } = 1024 * 1024;
}
