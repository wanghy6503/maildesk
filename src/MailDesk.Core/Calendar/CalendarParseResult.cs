namespace MailDesk.Core.Calendar;

/// <summary>行事曆資源解析的狀態。</summary>
public enum CalendarResourceStatus
{
    /// <summary>可以解讀：至少有一組事件元件。</summary>
    Readable,

    /// <summary>無法解讀：格式錯誤、沒有 <c>UID</c> 或沒有可以使用的事件。</summary>
    Unreadable,

    /// <summary>原文超過上限，不讀取內容。</summary>
    TooLarge,
}

/// <summary>一個行事曆資源（伺服器上的一個 <c>.ics</c>）解析的結果。</summary>
public sealed record CalendarParseResult
{
    private CalendarParseResult(CalendarResourceStatus status, IReadOnlyList<CalendarEventGroup> groups)
    {
        Status = status;
        Groups = groups;
    }

    /// <summary>狀態。</summary>
    public CalendarResourceStatus Status { get; }

    /// <summary>
    /// 依 <c>UID</c> 分組的事件元件，依每個 <c>UID</c> 第一次出現的順序。一個資源通常只有一組；多個 <c>UID</c>（不符合規範）時每個各成一組。
    /// 無法解讀或太大時是空的。
    /// </summary>
    public IReadOnlyList<CalendarEventGroup> Groups { get; }

    /// <summary>可以解讀的結果。</summary>
    public static CalendarParseResult Readable(IReadOnlyList<CalendarEventGroup> groups)
    {
        ArgumentNullException.ThrowIfNull(groups);
        if (groups.Count == 0)
        {
            throw new ArgumentException("A readable resource has at least one group.", nameof(groups));
        }

        return new CalendarParseResult(CalendarResourceStatus.Readable, groups);
    }

    /// <summary>無法解讀。</summary>
    public static CalendarParseResult Unreadable { get; } = new(CalendarResourceStatus.Unreadable, []);

    /// <summary>太大。</summary>
    public static CalendarParseResult TooLarge { get; } = new(CalendarResourceStatus.TooLarge, []);
}
