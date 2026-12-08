using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Calendar;

/// <summary>展開需要的一個資源：原文與它的版本，以及解讀「我」需要的帳號位址。</summary>
/// <param name="Id">資源的識別碼。</param>
/// <param name="Calendar">所在的行事曆。</param>
/// <param name="Account">所屬的帳號。</param>
/// <param name="ETag">伺服器的版本；展開的快取以資源與版本為鍵，版本改變時失效。</param>
/// <param name="Text">原文。</param>
/// <param name="MyAddresses">帳號的所有身分的位址，用來找出「我」在與會者中的回覆狀態。</param>
/// <param name="HasUnsyncedChange">資源有尚未同步到伺服器的變更。</param>
public sealed record CalendarResourceSnapshot(
    CalendarResourceId Id,
    CalendarId Calendar,
    AccountId Account,
    string ETag,
    string Text,
    IReadOnlyList<string> MyAddresses,
    bool HasUnsyncedChange);

/// <summary>資源改變或被刪除的通知；展開的快取以它失效。</summary>
/// <param name="Resources">改變或被刪除的資源。</param>
public sealed class CalendarResourcesChangedEventArgs(IReadOnlyCollection<CalendarResourceId> Resources) : EventArgs
{
    public IReadOnlyCollection<CalendarResourceId> Resources { get; } = Resources;
}

/// <summary>
/// 資源的來源：以資料庫實作（行事曆的儲存），展開與查詢服務只透過它讀取。
/// 系列跨度存在儲存中，所以範圍的篩選不需要解析原文。
/// </summary>
public interface ICalendarResourceSource
{
    /// <summary>資源改變或被刪除時引發；可能在任何執行緒上引發。</summary>
    event EventHandler<CalendarResourcesChangedEventArgs>? Changed;

    /// <summary>
    /// 系列跨度與視窗重疊的資源（沒有結束的系列只比較開始）。可以解讀的資源才會傳回。
    /// </summary>
    /// <param name="window">時間視窗。</param>
    /// <param name="calendars">只取這些行事曆的資源。</param>
    /// <param name="cancellationToken">取消讀取。</param>
    Task<IReadOnlyList<CalendarResourceSnapshot>> GetOverlappingAsync(
        CalendarWindow window,
        IReadOnlyCollection<CalendarId> calendars,
        CancellationToken cancellationToken = default);
}

/// <summary>一個系列（或不重複的事件）的跨度：第一次發生的開始到最後一次發生的結束。</summary>
/// <param name="Start">最早可能的開始時刻。</param>
/// <param name="End">最晚可能的結束時刻；無限的系列（或超過展開上限而無法確定）為 <see langword="null"/>。</param>
public readonly record struct CalendarSeriesSpan(DateTimeOffset Start, DateTimeOffset? End);

/// <summary>
/// 計算資源中每個 <c>UID</c> 的系列跨度；由展開引擎實作，行事曆的儲存在寫入資源時呼叫並保存結果，範圍查詢以它篩選。
/// </summary>
/// <remarks>
/// 全天與浮動的時間沒有確切的時刻，它們的跨度以最早的時區（UTC+14）計算開始、最晚的時區（UTC−12）計算結束，
/// 所以本機時區改變之後，保存的跨度仍然涵蓋那些事件，不需要重新計算。跨度只用來篩選，寬一點只會多展開，不會漏掉。
/// </remarks>
public interface ICalendarSeriesSpans
{
    /// <summary>每個 <c>UID</c> 的跨度。原文無法解讀時傳回空的對照表。</summary>
    /// <param name="text">資源的原文。</param>
    IReadOnlyDictionary<string, CalendarSeriesSpan> Compute(string text);
}
