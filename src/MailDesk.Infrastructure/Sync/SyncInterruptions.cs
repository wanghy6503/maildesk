using MailDesk.Core.Accounts;

namespace MailDesk.Infrastructure.Sync;

/// <summary>
/// 帳號層級的失敗：連線已中斷，或錯誤不屬於單一資料夾。同步執行者捨棄這一輪與連線，依錯誤決定帳號狀態與重試。
/// </summary>
internal sealed class AccountFailureException : Exception
{
    public AccountFailureException(MailError error, bool staleConnection, Exception? innerException = null)
        : base(error.ToString(), innerException)
    {
        Error = error;
        StaleConnection = staleConnection;
    }

    public MailError Error { get; }

    /// <summary>失敗的是閒置超過 60 秒的連線上的第一個命令：NAT 與伺服器常會切斷閒置的連線，立即重新連線並重做，不計入失敗。</summary>
    public bool StaleConnection { get; }
}

/// <summary>資料夾層級的失敗：連線仍然可用，只影響這個資料夾。</summary>
internal sealed class FolderFailureException : Exception
{
    public FolderFailureException(MailError error, Exception? innerException = null)
        : base(error.ToString(), innerException)
    {
        Error = error;
    }

    public MailError Error { get; }
}

/// <summary>
/// 控制要求（立即同步、重試、設定改變、連線可能失效）或執行過的資料夾命令在步驟之間中斷了目前的一輪；
/// 下一次迴圈處理那個要求，或以新列出的資料夾重新開始一輪。
/// </summary>
internal sealed class RoundInterruptedException : Exception
{
    public RoundInterruptedException()
        : base("A control request interrupted the round between steps.")
    {
    }
}
