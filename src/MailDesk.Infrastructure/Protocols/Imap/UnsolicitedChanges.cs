namespace MailDesk.Infrastructure.Protocols.Imap;

/// <summary>未經請求的旗標變更：伺服器在其他命令的回應中順帶告知的 FETCH。</summary>
/// <param name="Uid">郵件的 UID。</param>
/// <param name="Flags">新的系統旗標。</param>
/// <param name="Keywords">新的關鍵字。</param>
/// <param name="ModSeq">變更後的 MODSEQ；伺服器沒有回傳時為 <see langword="null"/>。</param>
public sealed record UnsolicitedFlagChange(uint Uid, ImapFlagSet Flags, IReadOnlyList<string> Keywords, ulong? ModSeq);

/// <summary>
/// 一個資料夾在連線上收到的未經請求的變更：其他用戶端造成的刪除與旗標變更、郵件數的變化。
/// 事件處理常式只記錄這些資料、不下命令；呼叫端在每個命令之後以 <see cref="ImapSession.TakeUnsolicitedChanges"/> 取出並套用。
/// </summary>
public sealed record UnsolicitedChanges
{
    /// <summary>資料夾的路徑。</summary>
    public required string FolderPath { get; init; }

    /// <summary>
    /// 被刪除的 UID：VANISHED，以及 UID 可以由序號對應的 EXPUNGE（這條連線抓取過的郵件才知道序號與 UID 的對應），依收到的順序。
    /// </summary>
    public IReadOnlyList<uint> RemovedUids { get; init; } = [];

    /// <summary>
    /// 無法對應到 UID 的 EXPUNGE 數：伺服器只給序號，而這條連線沒有抓取過那封郵件。大於 0 時有郵件被刪除但不知道是哪一封，
    /// 要由存在核對找出來。
    /// </summary>
    public int UnresolvedExpunges { get; init; }

    /// <summary>旗標變更，依收到的順序；同一封郵件可能出現多次，後面的較新。</summary>
    public IReadOnlyList<UnsolicitedFlagChange> FlagChanges { get; init; } = [];

    /// <summary>最後一次得知的郵件數（EXISTS 或 EXPUNGE 之後）；沒有變化時為 <see langword="null"/>。</summary>
    public int? Count { get; init; }
}

/// <summary>IDLE 收到的通知的種類。</summary>
public enum IdleNotificationKind
{
    /// <summary>郵件數改變（EXISTS）；通常是新郵件。</summary>
    CountChanged,

    /// <summary>有郵件被刪除（EXPUNGE，只有序號）。</summary>
    Expunged,

    /// <summary>旗標改變（FETCH）。</summary>
    FlagsChanged,

    /// <summary>有郵件被刪除（VANISHED，帶 UID；QRESYNC 啟用時）。</summary>
    Vanished,
}

/// <summary>IDLE 收到的一個通知。IDLE 連線只發出通知，不抓取資料；去抖動與快速同步由同步執行者處理。</summary>
/// <param name="Kind">種類。</param>
/// <param name="Count">新的郵件數；只有 <see cref="IdleNotificationKind.CountChanged"/> 有。</param>
/// <param name="Uids">相關的 UID：VANISHED 的 UID，或啟用 QRESYNC 時旗標變更的 UID；沒有時是空的。</param>
public sealed record IdleNotification(IdleNotificationKind Kind, int? Count, IReadOnlyList<uint> Uids);
