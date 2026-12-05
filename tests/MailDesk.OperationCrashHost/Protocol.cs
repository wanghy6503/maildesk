namespace MailDesk.OperationCrashHost;

/// <summary>子程序與測試之間的約定：情境名稱與輸出的訊號。測試與子程序參考同一份。</summary>
public static class Protocol
{
    /// <summary>寫入搬移的意圖，交易的所有參與者都執行完、提交之前暫停。</summary>
    public const string PauseInIntent = "pause-in-intent";

    /// <summary>寫入搬移的意圖並提交之後暫停（執行者還沒送出）。</summary>
    public const string PauseAfterIntent = "pause-after-intent";

    /// <summary>搬移改為送出中的交易提交之前暫停（命令還沒送出）。</summary>
    public const string PauseInSending = "pause-in-sending";

    /// <summary>
    /// 寫入搬移的意圖後照常執行，不自己暫停；由測試在代理看到搬移命令時（送達伺服器之前或伺服器做完之後）強制終止。
    /// </summary>
    public const string RunMove = "run-move";

    /// <summary>沒有 MOVE 時，記錄「已複製」進度的交易提交之前暫停（伺服器已經複製）。</summary>
    public const string PauseInCopyProgress = "pause-in-copy-progress";

    /// <summary>搬移在伺服器完成、改為等待目的地的交易提交之前暫停。</summary>
    public const string PauseInLeftSource = "pause-in-left-source";

    /// <summary>目的資料夾的新郵件步驟繫結搬移的交易提交之前暫停（檢查點與繫結都在這個交易中）。</summary>
    public const string PauseInBinding = "pause-in-binding";

    /// <summary>寫入標為已讀的意圖後照常執行，寫入結果的交易提交之前暫停（伺服器已經設定旗標）。</summary>
    public const string PauseInFlagResult = "pause-in-flag-result";

    /// <summary>重新啟動：執行到沒有未結束的操作、而且同步完成，輸出 <see cref="Done"/> 後正常結束。</summary>
    public const string Resume = "resume";

    /// <summary>第一次同步完成。</summary>
    public const string Synced = "synced";

    /// <summary>意圖已提交。</summary>
    public const string IntentWritten = "intent-written";

    /// <summary>停在情境的位置，等待被強制終止。</summary>
    public const string Paused = "paused";

    /// <summary>重新啟動的情境完成。</summary>
    public const string Done = "done";

    /// <summary>搬移的來源資料夾。</summary>
    public const string Source = "INBOX";

    /// <summary>搬移的目的資料夾。</summary>
    public const string Destination = "Archive";

    /// <summary>被搬移的郵件（Message-ID，不含角括號）。</summary>
    public static IReadOnlyList<string> MovedMessages { get; } = ["seed-2@example.com", "seed-3@example.com"];

    /// <summary>被標為已讀的郵件。</summary>
    public const string FlaggedMessage = "seed-1@example.com";
}
