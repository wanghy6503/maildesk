using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Calendar.Storage;

/// <summary>伺服器列出的一個行事曆（探索或每一輪重新列出），以及由它決定的屬性。</summary>
/// <param name="Href">集合的網址（正規化的絕對網址）。</param>
/// <param name="Name">名稱（<c>displayname</c>，沒有時是網址的最後一段）。</param>
/// <param name="Description">說明；沒有時是空字串。</param>
/// <param name="ServerColor">伺服器的顏色 <c>#RRGGBB</c>；沒有或無法解讀時為 <see langword="null"/>。</param>
/// <param name="IsReadOnly">不能寫入。</param>
/// <param name="Ownership">擁有者。</param>
/// <param name="UserAddresses">行事曆使用者位址。</param>
/// <param name="TimeZone">伺服器的時區識別；沒有時為 <see langword="null"/>。</param>
/// <param name="Capabilities">能力描述。</param>
/// <param name="SupportsSyncReport">先嘗試同步報告。</param>
public sealed record ListedCalendar(
    Uri Href,
    string Name,
    string Description,
    string? ServerColor,
    bool IsReadOnly,
    CalendarOwnership Ownership,
    IReadOnlyList<string> UserAddresses,
    string? TimeZone,
    CalendarCapabilities Capabilities,
    bool SupportsSyncReport);

/// <summary>保存的行事曆。</summary>
public sealed record StoredCalendar(
    CalendarId Id,
    AccountId Account,
    Uri Href,
    string Name,
    string? ServerColor,
    bool IsReadOnly,
    CalendarOwnership Ownership,
    CalendarCapabilities Capabilities,
    string? SyncToken,
    string? CTag,
    bool SupportsSyncReport,
    DateTimeOffset? LastSyncedAt,
    int SortOrder)
{
    /// <summary>可以寫入我的回覆與新的事件：擁有者是自己、不是唯讀、能力描述允許寫入。</summary>
    public bool AcceptsWrites => Ownership == CalendarOwnership.Mine && !IsReadOnly && Capabilities.CanWrite;
}

/// <summary>一筆待送出（或需要處理）的意圖。</summary>
/// <param name="Id">識別碼。</param>
/// <param name="Account">帳號。</param>
/// <param name="Calendar">行事曆；行事曆已刪除時為 <see langword="null"/>。</param>
/// <param name="Resource">資源（分割時是原系列）；資源已刪除時為 <see langword="null"/>。</param>
/// <param name="Kind">種類（<see cref="Writes.CalendarIntentKinds"/>）。</param>
/// <param name="Payload">內容的 JSON（依種類區分）。</param>
/// <param name="Attempts">連續衝突的輪數。</param>
public sealed record StoredChange(long Id, AccountId Account, CalendarId? Calendar, CalendarResourceId? Resource, string Kind, string Payload, int Attempts)
{
    /// <summary>
    /// 步驟：分割是 0（剩下的部分還沒有建立）與 1（已經建立）；兩個資源的復原是 0（建設性的那一個）與 1（破壞性的那一個）；其他種類一律是 0。
    /// </summary>
    public int Step { get; init; }

    /// <summary>相關的資源：分割的剩下的部分、兩個資源的復原的第二個；其他種類或資源已刪除時為 <see langword="null"/>。</summary>
    public CalendarResourceId? RelatedResource { get; init; }

    /// <summary>
    /// 這一步已送出寫入（寫入之前標示）：之後是早已套用時，這筆意圖的寫入可能已經在伺服器上完成，記錄的邀請照常寄出。
    /// </summary>
    public bool Written { get; init; }

    /// <summary>建立意圖時資源的版本（診斷用）；新資源沒有。</summary>
    public string? BaseETag { get; init; }
}

/// <summary>保存的資源：伺服器最後確認的原文與版本，以及本機的內容。</summary>
public sealed record StoredResource(
    CalendarResourceId Id,
    CalendarId Calendar,
    Uri Href,
    string? ETag,
    string? Content,
    string? LocalContent,
    long Revision)
{
    /// <summary>本機已刪除：待送出的意圖讓這個資源在本機沒有事件（或還沒有建立就被刪除、只有需要處理的意圖）。</summary>
    public bool LocalDeleted { get; init; }

    /// <summary>本機顯示的內容：本機已刪除時為 <see langword="null"/>，否則是本機內容，沒有時是伺服器的原文。</summary>
    public string? Display => LocalDeleted ? null : LocalContent ?? Content;
}

/// <summary>資源的狀態在資料表中的名稱。</summary>
internal static class CalendarResourceStatusNames
{
    public static string Name(CalendarResourceStatus status) => status switch
    {
        CalendarResourceStatus.Readable => "readable",
        CalendarResourceStatus.Unreadable => "unreadable",
        CalendarResourceStatus.TooLarge => "too_large",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };
}
