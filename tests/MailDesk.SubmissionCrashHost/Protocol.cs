namespace MailDesk.SubmissionCrashHost;

/// <summary>子程序與測試之間的約定：情境名稱、輸出的訊號與資料庫的位置。測試與子程序參考同一份。</summary>
public static class Protocol
{
    /// <summary>開始提交的交易中、提交之前暫停：提交中的狀態還沒寫入，也還沒有建立任何連線。</summary>
    public const string PauseInBegin = "pause-in-begin";

    /// <summary>開始提交的交易已提交、正在「傳送」時暫停：寄送停在提交中。</summary>
    public const string PauseWhileSubmitting = "pause-while-submitting";

    /// <summary>停在情境的位置，等待被強制終止。</summary>
    public const string Paused = "paused";

    /// <summary>設定檔目錄中郵件資料庫的檔名。</summary>
    public const string DatabaseFile = "mail.db";

    /// <summary>設定檔目錄中內容檔案區的資料夾名稱。</summary>
    public const string ContentDirectory = "content";
}
