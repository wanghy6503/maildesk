namespace MailDesk.Core.Calendar;

/// <summary>事件時間的三種表示。</summary>
public enum CalendarTimeKind
{
    /// <summary>確切的時刻：值是 UTC 或帶有可以辨識的時區。</summary>
    Instant,

    /// <summary>全天的日期（沒有時刻）：以日曆日運算，不轉換時區。</summary>
    Date,

    /// <summary>浮動的牆上時間（沒有時區，或時區無法辨識）：顯示時以本機時區解讀，本機時區改變時隨之改變。</summary>
    Floating,
}

/// <summary>
/// 行事曆事件的一個時間點：確切的時刻、全天的日期，或浮動的牆上時間，三者恰好一個有值。
/// </summary>
/// <remarks>
/// 確切的時刻的位移是原時區在那個時刻的位移，所以 <c>Instant.DateTime</c> 是原時區的牆上時間、<c>Instant.UtcDateTime</c> 是 UTC。
/// 由檔內的 <c>VTIMEZONE</c> 建立的時區只在解析它的行程中可以查到，保留位移才能在之後顯示原時區的時間。
/// </remarks>
public readonly record struct CalendarTime
{
    private CalendarTime(DateTimeOffset? instant, DateOnly? date, DateTime? floating)
    {
        Instant = instant;
        Date = date;
        Floating = floating;
    }

    /// <summary>確切的時刻；不是確切的時刻時為 <see langword="null"/>。</summary>
    public DateTimeOffset? Instant { get; }

    /// <summary>全天的日期；不是全天時為 <see langword="null"/>。</summary>
    public DateOnly? Date { get; }

    /// <summary>浮動的牆上時間（<see cref="DateTimeKind.Unspecified"/>）；不是浮動時為 <see langword="null"/>。</summary>
    public DateTime? Floating { get; }

    /// <summary>這個時間的表示。</summary>
    public CalendarTimeKind Kind => Instant is not null ? CalendarTimeKind.Instant : Date is not null ? CalendarTimeKind.Date : CalendarTimeKind.Floating;

    /// <summary>確切的時刻；位移是原時區在那個時刻的位移。</summary>
    public static CalendarTime At(DateTimeOffset instant) => new(instant, null, null);

    /// <summary>全天的日期。</summary>
    public static CalendarTime OnDate(DateOnly date) => new(null, date, null);

    /// <summary>浮動的牆上時間；日期時間的種類一律視為未指定。</summary>
    public static CalendarTime FloatingAt(DateTime wall) => new(null, null, DateTime.SpecifyKind(wall, DateTimeKind.Unspecified));
}
