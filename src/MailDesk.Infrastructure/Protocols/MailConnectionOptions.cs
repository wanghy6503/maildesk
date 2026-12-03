using System.Net;

namespace MailDesk.Infrastructure.Protocols;

/// <summary>IMAP 與 SMTP 連線的期限與測試用的設定。預設值就是產品使用的值；測試以 <see langword="with"/> 縮短期限。</summary>
public sealed record MailConnectionOptions
{
    /// <summary>建立連線的期限：TCP 連線、TLS 交握與伺服器的歡迎訊息合計。</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>命令的期限：這麼久沒有任何資料往來就中斷連線。IDLE 等待通知的期間不適用，由下面兩個期限處理。</summary>
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// IDLE 持續這麼久就送出 DONE 再重新進入 IDLE。NAT 與伺服器常在閒置一段時間後切斷連線，
    /// 而 IDLE 中連線悄悄失效時用戶端完全察覺不到，所以定期重新整理，讓失效的連線在下一個期限被發現。
    /// </summary>
    public TimeSpan IdleRefreshInterval { get; init; } = TimeSpan.FromMinutes(9);

    /// <summary>送出 DONE 之後等待伺服器完成 IDLE 的期限；超過就視為連線已失效，中斷連線並以網路類錯誤結束。</summary>
    public TimeSpan IdleDoneTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// 只供測試與診斷：把連線導向其他位址（例如本機的重播伺服器）。伺服器特例的判定與 TLS 驗證的主機名稱
    /// 仍然使用設定中的主機，所以可以在本機演練以收信主機判定的特例。為 <see langword="null"/> 時直接連到設定的主機。
    /// </summary>
    public Func<string, int, DnsEndPoint>? RedirectConnection { get; init; }
}
