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

    /// <summary>
    /// 草稿：寫入一份草稿，等它上傳、新副本也被同步確認之後保存下一個修訂，照常上傳，不自己暫停；
    /// 由測試在代理看到新修訂的 APPEND 時（送達伺服器之前或伺服器保存之後）強制終止。
    /// </summary>
    public const string DraftUpload = "draft-upload";

    /// <summary>草稿：同 <see cref="DraftUpload"/>，新修訂的 APPEND 成功之後，記下新副本的交易提交之前暫停。</summary>
    public const string DraftPauseInBind = "draft-pause-in-bind";

    /// <summary>
    /// 草稿的重新啟動：執行到草稿以目前的修訂同步、它的副本在已確認狀態中、沒有上傳中的列與墓碑，而且同步完成，
    /// 輸出 <see cref="Done"/> 後正常結束。
    /// </summary>
    public const string DraftResume = "draft-resume";

    /// <summary>
    /// 寄件副本：同步執行者帶著寄件副本工作。同步完成後凍結一封郵件、以產品的 SMTP 傳輸寄到測試的 SMTP 伺服器並寫入已接受，
    /// 跳過核對之前的等待，照常核對與附加，不自己暫停；由測試在代理看到寄件副本的 APPEND 時（送達伺服器之前或伺服器保存之後）強制終止。
    /// 需要另外兩個參數：SMTP 伺服器的主機與連接埠。
    /// </summary>
    public const string SentCopyAppend = "sent-copy-append";

    /// <summary>
    /// 寄件副本的重新啟動：啟動時的寄送復原與寄送工作者照常執行，執行到寄件副本完成、它的副本在已確認狀態中，而且同步完成，
    /// 輸出 <see cref="Done"/> 後正常結束。需要另外兩個參數：SMTP 伺服器的主機與連接埠。
    /// </summary>
    public const string SentCopyResume = "sent-copy-resume";

    /// <summary>寄件副本情境的郵件已被 SMTP 伺服器接受（之後核對與附加寄件副本）。</summary>
    public const string Submitted = "submitted";

    /// <summary>寄件副本情境寄出的郵件（Message-ID，不含角括號）。</summary>
    public const string SentMessage = "crash-sent@example.com";

    /// <summary>寄件備份資料夾。</summary>
    public const string Sent = "Sent";

    /// <summary>第一次同步完成。</summary>
    public const string Synced = "synced";

    /// <summary>意圖已提交。</summary>
    public const string IntentWritten = "intent-written";

    /// <summary>停在情境的位置，等待被強制終止。</summary>
    public const string Paused = "paused";

    /// <summary>重新啟動的情境完成。</summary>
    public const string Done = "done";

    /// <summary>草稿的下一個修訂已保存（之後上傳它）。</summary>
    public const string DraftSaved = "draft-saved";

    /// <summary>搬移的來源資料夾。</summary>
    public const string Source = "INBOX";

    /// <summary>搬移的目的資料夾。</summary>
    public const string Destination = "Archive";

    /// <summary>被搬移的郵件（Message-ID，不含角括號）。</summary>
    public static IReadOnlyList<string> MovedMessages { get; } = ["seed-2@example.com", "seed-3@example.com"];

    /// <summary>被標為已讀的郵件。</summary>
    public const string FlaggedMessage = "seed-1@example.com";

    /// <summary>草稿情境的草稿（Message-ID，不含角括號）。</summary>
    public const string DraftMessage = "crash-draft@example.com";

    /// <summary>草稿資料夾。</summary>
    public const string Drafts = "Drafts";
}
