using System.Text;
using MimeKit;

namespace MailDesk.Infrastructure.Mime;

/// <summary>程式啟動時、建立任何郵件用戶端與解析任何郵件之前要完成的 MIME 設定。</summary>
public static class MimeStartup
{
    /// <summary>單一標頭的長度上限（位元組）。</summary>
    public const int MaxHeaderLength = 1024 * 1024;

    /// <summary>
    /// 登錄字碼頁的編碼提供者，並把 MimeKit 預設解析選項的單一標頭長度上限放寬為 <see cref="MaxHeaderLength"/>。
    /// 重複呼叫沒有副作用。
    /// </summary>
    /// <remarks>
    /// 必須在第一次建立郵件用戶端、第一次用 MimeKit 解碼任何字元集之前呼叫：MimeKit 在第一次用到字元集時決定能用哪些編碼，
    /// 用戶端在第一次開啟資料夾時取用預設的解析選項並固定下來，之後才設定都不會生效。
    /// 預設的 16 KB 上限會讓超過它的標頭（例如數百封郵件的討論串累積的 References）在抓取摘要時整段靜默消失，
    /// 連同一段抓取的其他標頭也一起變成空的，歸入討論串因此失效。
    /// </remarks>
    public static void Configure()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        ParserOptions.Default.MaxHeaderLength = MaxHeaderLength;
    }
}
