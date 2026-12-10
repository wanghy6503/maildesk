namespace MailDesk.Core.Invites;

/// <summary>行事曆檔的方法（iTIP 的 <c>METHOD</c>）。</summary>
public enum InviteMethod
{
    /// <summary>邀請或更新（<c>REQUEST</c>）：可以回覆。</summary>
    Request,

    /// <summary>取消（<c>CANCEL</c>）。</summary>
    Cancel,

    /// <summary>與會者的回覆（<c>REPLY</c>）。</summary>
    Reply,

    /// <summary>其他（<c>PUBLISH</c>、<c>REFRESH</c> 或沒有方法）：只顯示事件，不提供回覆。</summary>
    Other,

    /// <summary>與會者提議新時間（<c>COUNTER</c>）：事件的時間是提議的時間，與會者是提議的人。</summary>
    Counter,

    /// <summary>主辦人拒絕提議的時間（<c>DECLINECOUNTER</c>）。</summary>
    DeclineCounter,
}

/// <summary>與會者的答覆狀態（<c>PARTSTAT</c>）。</summary>
public enum InviteParticipation
{
    /// <summary>尚未答覆，或狀態不認得。</summary>
    NeedsAction,

    Accepted,

    Tentative,

    Declined,

    /// <summary>已委派給別人。</summary>
    Delegated,
}

/// <summary>使用者可以送出的答案。</summary>
public enum InviteAnswer
{
    Accepted,

    Tentative,

    Declined,
}

/// <summary>重複的頻率。</summary>
public enum InviteFrequency
{
    Daily,

    Weekly,

    Monthly,

    Yearly,

    /// <summary>以秒、分或小時重複；介面只說明「重複」。</summary>
    Other,
}

/// <summary>重複規則中的一個星期幾。</summary>
/// <param name="Day">星期幾。</param>
/// <param name="Ordinal">第幾個（例如每月第 2 個星期二是 2、最後一個是 -1）；0 表示每一個。</param>
public readonly record struct InviteWeekday(DayOfWeek Day, int Ordinal);

/// <summary>
/// 重複規則的摘要：只保留介面能說明的部分。規則還有其他限制（例如 <c>BYSETPOS</c>、<c>BYMONTH</c>、<c>BYHOUR</c>）時
/// <see cref="HasOtherParts"/> 為真，介面只說明頻率而不列出細節，避免顯示與實際不符的日子。
/// </summary>
/// <param name="Frequency">頻率。</param>
/// <param name="Interval">每隔幾個單位（至少 1）。</param>
public sealed record InviteRecurrence(InviteFrequency Frequency, int Interval)
{
    /// <summary>星期幾（<c>BYDAY</c>），依規則中的順序；沒有時是空的。</summary>
    public IReadOnlyList<InviteWeekday> Weekdays { get; init; } = [];

    /// <summary>每月的第幾天（<c>BYMONTHDAY</c>，負數由月底倒數）；沒有時是空的。</summary>
    public IReadOnlyList<int> MonthDays { get; init; } = [];

    /// <summary>總次數（<c>COUNT</c>）；沒有限制時為 <see langword="null"/>。</summary>
    public int? Count { get; init; }

    /// <summary>
    /// 重複到這一天為止（<c>UNTIL</c>，以本機時區的日期表示；全天的事件是規則上的日期）；沒有期限時為 <see langword="null"/>。
    /// </summary>
    public DateOnly? Until { get; init; }

    /// <summary>規則還有摘要沒有表達的限制。</summary>
    public bool HasOtherParts { get; init; }
}

/// <summary>事件的時間。</summary>
/// <remarks>
/// 有時刻的事件：<see cref="Start"/> 與 <see cref="End"/> 是確切的時刻，位移是原時區在那個時刻的位移
/// （所以 <c>Start.DateTime</c> 是原時區的牆上時間）。浮動時間（沒有時區）視為本機時間，位移是本機在那個時刻的位移。
/// 全天的事件：只有日期有意義（<see cref="Start"/> 與 <see cref="End"/> 的日期，<see cref="End"/> 不含），位移是 0。
/// </remarks>
/// <param name="Start">開始。</param>
/// <param name="End">結束；沒有結束時間也沒有長度時，有時刻的事件等於開始、全天的事件是開始的隔天。</param>
/// <param name="IsAllDay">全天的事件。</param>
/// <param name="TimeZone">
/// 原時區的名稱（檔案中的 <c>TZID</c>）；時間是 UTC、浮動、全天，或時區無法辨識而當作本機時間時為 <see langword="null"/>。
/// </param>
public sealed record InviteTime(DateTimeOffset Start, DateTimeOffset End, bool IsAllDay, string? TimeZone);

/// <summary>主辦人或與會者的名稱與位址。</summary>
/// <param name="Name">名稱（<c>CN</c>）；沒有時為 <see langword="null"/>。</param>
/// <param name="Address">電子郵件位址（<c>mailto:</c> 之後的部分）；值不是 <c>mailto:</c> 時是空字串。</param>
public sealed record InvitePerson(string? Name, string Address);

/// <summary>一位與會者。</summary>
/// <param name="Person">名稱與位址。</param>
/// <param name="Participation">答覆狀態。</param>
public sealed record InviteAttendee(InvitePerson Person, InviteParticipation Participation);

/// <summary>
/// 從郵件的行事曆檔解析出的一個事件。一個檔案可以有同一個 <c>UID</c> 的多個事件（整個系列與個別的發生），
/// 這裡是代表的那一個：整個系列（沒有 <c>RECURRENCE-ID</c>）優先，沒有時是第一個。
/// </summary>
public sealed record CalendarInvite
{
    /// <summary>方法。</summary>
    public required InviteMethod Method { get; init; }

    /// <summary><c>UID</c>；同一個事件的各個版本相同。</summary>
    public required string Uid { get; init; }

    /// <summary><c>SEQUENCE</c>；主辦人每次重大修改加一。沒有時是 0。</summary>
    public required int Sequence { get; init; }

    /// <summary><c>DTSTAMP</c>（UTC）；沒有時為 <see langword="null"/>。<see cref="Sequence"/> 相同時以它比較新舊。</summary>
    public DateTimeOffset? Stamp { get; init; }

    /// <summary>標題（<c>SUMMARY</c>）；沒有時是空字串。</summary>
    public string Summary { get; init; } = string.Empty;

    /// <summary>時間。</summary>
    public required InviteTime Time { get; init; }

    /// <summary>重複規則的摘要；不重複時為 <see langword="null"/>。</summary>
    public InviteRecurrence? Recurrence { get; init; }

    /// <summary>這個事件只是系列中的一次發生（有 <c>RECURRENCE-ID</c>）。</summary>
    public bool IsSingleOccurrence { get; init; }

    /// <summary>地點（<c>LOCATION</c>）；沒有時是空字串。</summary>
    public string Location { get; init; } = string.Empty;

    /// <summary>主辦人；沒有時為 <see langword="null"/>。</summary>
    public InvitePerson? Organizer { get; init; }

    /// <summary>與會者，依檔案中的順序。</summary>
    public IReadOnlyList<InviteAttendee> Attendees { get; init; } = [];

    /// <summary>說明（<c>COMMENT</c>，多個時以換行連接）；沒有時是空字串。提議新時間的說明在這裡。</summary>
    public string Comment { get; init; } = string.Empty;

    /// <summary>事件已取消：方法是取消，或事件的狀態是 <c>CANCELLED</c>。取消的邀請不提供回覆。</summary>
    public bool IsCancelled { get; init; }

    /// <summary>
    /// 這個版本是否比 <paramref name="other"/> 新：<see cref="Sequence"/> 較大，或相同而 <see cref="Stamp"/> 較晚
    /// （沒有 <see cref="Stamp"/> 的視為最舊）。<c>UID</c> 不同時不比較，傳回 <see langword="false"/>。
    /// </summary>
    public bool IsNewerThan(CalendarInvite other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (!string.Equals(Uid, other.Uid, StringComparison.Ordinal))
        {
            return false;
        }

        if (Sequence != other.Sequence)
        {
            return Sequence > other.Sequence;
        }

        return (Stamp ?? DateTimeOffset.MinValue) > (other.Stamp ?? DateTimeOffset.MinValue);
    }
}
