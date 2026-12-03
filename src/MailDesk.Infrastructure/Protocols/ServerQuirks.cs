namespace MailDesk.Infrastructure.Protocols;

/// <summary>
/// 依收信主機與歡迎訊息判定的伺服器特例。判定集中在 <see cref="Detect"/>；處理分散在連線建立與同步執行者，
/// 但都只讀這裡的結果，不另外比對主機或文字。以能力判定的特例（例如 MESSAGELIMIT）在伺服器能力中，
/// 以回應判定的特例（例如 LIST 回應 NO）在錯誤的分類中，適用於所有伺服器的作法（例如開啟資料夾前的 NOOP）直接實作在配接器。
/// </summary>
public sealed record ServerQuirks
{
    /// <summary>沒有任何特例。</summary>
    public static readonly ServerQuirks None = new();

    /// <summary>
    /// 不啟用 QRESYNC（iCloud）：它的 VANISHED 回應格式錯誤，依它刪除副本會造成誤刪，所以改走只有 CONDSTORE 的路徑，
    /// 刪除由存在核對取得。
    /// </summary>
    public bool DisableQuickResync { get; init; }

    /// <summary>登入後送出 ID 表明用戶端（Coremail）：它在收到 ID 之前拒絕開啟資料夾。其他伺服器不送 ID。</summary>
    public bool SendClientId { get; init; }

    /// <summary>
    /// 搬移後回報的 COPYUID 不可靠（Yahoo）：寫入伺服器的搬移必須以 Message-ID 核對新的 UID。同步只讀取，不使用這一項。
    /// </summary>
    public bool UnreliableCopyUid { get; init; }

    /// <summary>判定適用的特例。</summary>
    /// <param name="incomingHost">設定中的收信主機。測試連到本機的伺服器時仍傳入設定中的主機，判定才與實際使用時相同。</param>
    /// <param name="greeting">伺服器的歡迎訊息（第一行回應）；沒有取得時為 <see langword="null"/>。</param>
    public static ServerQuirks Detect(string incomingHost, string? greeting)
    {
        ArgumentNullException.ThrowIfNull(incomingHost);

        // 主機名稱不分大小寫，結尾的點表示絕對名稱，不影響比對
        string host = incomingHost.Trim().TrimEnd('.');
        return new ServerQuirks
        {
            DisableQuickResync = host.EndsWith(".mail.me.com", StringComparison.OrdinalIgnoreCase),
            SendClientId = greeting?.Contains("Coremail", StringComparison.OrdinalIgnoreCase) == true,
            UnreliableCopyUid = host.EndsWith(".mail.yahoo.com", StringComparison.OrdinalIgnoreCase),
        };
    }
}
