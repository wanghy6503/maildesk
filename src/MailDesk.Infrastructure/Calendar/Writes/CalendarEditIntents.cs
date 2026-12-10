using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.Editing;

namespace MailDesk.Infrastructure.Calendar.Writes;

/// <summary>建立事件的意圖：新資源的名稱、事件的 <c>UID</c> 與建立意圖時產生的原文（之後原樣送出）。</summary>
/// <param name="Uid">事件的 <c>UID</c>（亂數產生）。</param>
/// <param name="ResourceName">新資源的名稱（亂數產生）。</param>
/// <param name="Text">新資源的原文。</param>
/// <param name="Now">建立意圖的時刻。</param>
/// <param name="Summary">事件的標題（需要處理時顯示）。</param>
public sealed record CalendarCreateIntent(string Uid, string ResourceName, string Text, DateTimeOffset Now, string Summary);

/// <summary>修改的意圖（只有這一次或所有的發生）：目標、範圍、看到的值與改成的值，以及讀出時的系列開始。</summary>
/// <param name="Uid">事件的 <c>UID</c>。</param>
/// <param name="Occurrence">目標：重複事件的那一次；不重複時為 <see langword="null"/>。</param>
/// <param name="Scope">範圍。</param>
/// <param name="Seen">看到的值。</param>
/// <param name="Changed">改成的值。</param>
/// <param name="SeriesStart">讀出時的系列開始；不重複時為 <see langword="null"/>。</param>
/// <param name="Now">建立意圖的時刻：寫入的時間戳記，重新套用時不變。</param>
/// <param name="Force">以我的修改覆寫：不比較看到的值。</param>
/// <param name="Summary">事件的標題（需要處理時顯示）。</param>
public sealed record CalendarEditIntent(
    string Uid,
    CalendarTime? Occurrence,
    CalendarEditScope Scope,
    CalendarEventFields Seen,
    CalendarEventFields Changed,
    CalendarTime? SeriesStart,
    DateTimeOffset Now,
    bool Force,
    string Summary)
{
    /// <summary>交給引擎的編輯。</summary>
    public CalendarEventUpdate Update => new(Uid, Occurrence, Scope, Seen, Changed, SeriesStart);
}

/// <summary>刪除的意圖：目標、範圍與看到的值（伺服器上的事件在這之後被修改時不刪除）。</summary>
/// <param name="Uid">事件的 <c>UID</c>。</param>
/// <param name="Occurrence">目標；不重複時為 <see langword="null"/>。</param>
/// <param name="Scope">範圍。</param>
/// <param name="Seen">看到的值。</param>
/// <param name="Now">建立意圖的時刻。</param>
/// <param name="Force">以我的修改覆寫：不比較看到的值。</param>
/// <param name="Summary">事件的標題。</param>
public sealed record CalendarDeleteIntent(string Uid, CalendarTime? Occurrence, CalendarEditScope Scope, CalendarEventFields Seen, DateTimeOffset Now, bool Force, string Summary);

/// <summary>
/// 分割的意圖（這一次及之後）：與修改相同的內容，加上剩下的部分的 <c>UID</c>、新資源的名稱與建立意圖時剩下的部分的原文
/// （新資源在送出之前的本機內容；送出時以伺服器目前的原系列重新計算）。
/// </summary>
/// <param name="Uid">原系列的 <c>UID</c>。</param>
/// <param name="Occurrence">目標：分割的那一次。</param>
/// <param name="Seen">看到的值。</param>
/// <param name="Changed">改成的值。</param>
/// <param name="SeriesStart">讀出時的系列開始。</param>
/// <param name="Now">建立意圖的時刻。</param>
/// <param name="Force">以我的修改覆寫。</param>
/// <param name="Summary">事件的標題。</param>
/// <param name="NewUid">剩下的部分的 <c>UID</c>（亂數產生）。</param>
/// <param name="NewResourceName">剩下的部分的資源名稱（亂數產生）。</param>
/// <param name="Remainder">建立意圖時剩下的部分的原文。</param>
public sealed record CalendarSplitIntent(
    string Uid,
    CalendarTime Occurrence,
    CalendarEventFields Seen,
    CalendarEventFields Changed,
    CalendarTime? SeriesStart,
    DateTimeOffset Now,
    bool Force,
    string Summary,
    string NewUid,
    string NewResourceName,
    string Remainder)
{
    /// <summary>交給引擎的編輯。</summary>
    public CalendarEventUpdate Update => new(Uid, Occurrence, CalendarEditScope.ThisAndFollowing, Seen, Changed, SeriesStart);
}

/// <summary>
/// 復原或重做的意圖：一個資源預期的內容（動作之後的快照）與要寫入的目標的內容（動作之前的快照），不存在時為 <see langword="null"/>，
/// 以及預期不存在（要重新建立）時資源原來的網址。同一個項目涉及兩個資源時（分割的復原與重做），<see cref="Then"/> 是第二個資源：
/// 第一個是建設性的（恢復、重新建立），第二個是破壞性的（刪除、截止），第一個確認之後才送出第二個（意圖的步驟），
/// 第一個放棄或已分歧時第二個也不送出，以免之後的發生從伺服器消失。
/// </summary>
/// <param name="Expected">預期伺服器目前的內容；不存在時為 <see langword="null"/>。</param>
/// <param name="Target">要寫入的內容；要刪除資源時為 <see langword="null"/>。</param>
/// <param name="Href">重新建立時資源原來的網址；不需要重新建立時為 <see langword="null"/>。</param>
/// <param name="Now">建立意圖的時刻。</param>
/// <param name="Force">
/// 以我的修改覆寫：不比較預期的內容，直接寫入目標的內容。兩個資源時只用於列入需要處理的那一步：第一步確認時清除，第二個資源照常比較。
/// </param>
/// <param name="Summary">事件的標題。</param>
public sealed record CalendarRestoreIntent(string? Expected, string? Target, string? Href, DateTimeOffset Now, bool Force, string Summary)
{
    /// <summary>第二個資源（意圖的相關資源）的預期與目標；只有一個資源時為 <see langword="null"/>。</summary>
    public CalendarRestorePart? Then { get; init; }

    /// <summary>第一個資源的預期與目標。</summary>
    public CalendarRestorePart First => new(Expected, Target, Href);
}

/// <summary>復原的一個資源：預期的內容、目標的內容，以及要重新建立時的網址（不存在時都是 <see langword="null"/>）。</summary>
/// <param name="Expected">預期伺服器目前的內容。</param>
/// <param name="Target">要寫入的內容；要刪除資源時為 <see langword="null"/>。</param>
/// <param name="Href">重新建立時資源原來的網址。</param>
public sealed record CalendarRestorePart(string? Expected, string? Target, string? Href);

/// <summary>
/// 移除被取消的事件（來賓收到主辦人的取消）：整個事件或某一次。不比較看到的值，也不改序號與時間戳記，不寄任何邀請。
/// </summary>
/// <param name="Uid">事件的 <c>UID</c>。</param>
/// <param name="Occurrence">被取消的那一次；整個事件時為 <see langword="null"/>。</param>
/// <param name="Now">建立意圖的時刻。</param>
/// <param name="Summary">事件的標題。</param>
public sealed record CalendarCancelIntent(string Uid, CalendarTime? Occurrence, DateTimeOffset Now, string Summary);

/// <summary>
/// 編輯的意圖內容在 <c>calendar_change.payload</c> 中的 JSON：每種意圖各自的形式，欄位值完整往返
/// （時間的三種形式與原時區的位移、時區、來賓、提醒、重複規則）。讀取時內容不是這裡寫出的形式就擲出 <see cref="JsonException"/>。
/// </summary>
public static class CalendarEditIntents
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    public static string Write(CalendarCreateIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        return JsonSerializer.Serialize(new CreateDocument(intent.Uid, intent.ResourceName, intent.Text, intent.Now, intent.Summary), Options);
    }

    public static string Write(CalendarEditIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        return JsonSerializer.Serialize(
            new EditDocument(intent.Uid, TimeText(intent.Occurrence), intent.Scope, Document(intent.Seen), Document(intent.Changed), TimeText(intent.SeriesStart), intent.Now, intent.Force, intent.Summary),
            Options);
    }

    public static string Write(CalendarDeleteIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        return JsonSerializer.Serialize(
            new DeleteDocument(intent.Uid, TimeText(intent.Occurrence), intent.Scope, Document(intent.Seen), intent.Now, intent.Force, intent.Summary),
            Options);
    }

    public static string Write(CalendarSplitIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        return JsonSerializer.Serialize(
            new SplitDocument(
                intent.Uid,
                TimeText(intent.Occurrence),
                Document(intent.Seen),
                Document(intent.Changed),
                TimeText(intent.SeriesStart),
                intent.Now,
                intent.Force,
                intent.Summary,
                intent.NewUid,
                intent.NewResourceName,
                intent.Remainder),
            Options);
    }

    public static string Write(CalendarRestoreIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        return JsonSerializer.Serialize(
            new RestoreDocument(intent.Expected, intent.Target, intent.Href, intent.Now, intent.Force, intent.Summary)
            {
                Then = intent.Then is { } then ? new PartDocument(then.Expected, then.Target, then.Href) : null,
            },
            Options);
    }

    public static string Write(CalendarCancelIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        return JsonSerializer.Serialize(new CancelDocument(intent.Uid, TimeText(intent.Occurrence), intent.Now, intent.Summary), Options);
    }

    /// <exception cref="JsonException">內容不是建立的意圖。</exception>
    public static CalendarCreateIntent ReadCreate(string json)
    {
        CreateDocument document = Read<CreateDocument>(json);
        return new CalendarCreateIntent(Required(document.Uid), Required(document.ResourceName), Required(document.Text), document.Now, document.Summary ?? string.Empty);
    }

    /// <exception cref="JsonException">內容不是修改的意圖。</exception>
    public static CalendarEditIntent ReadEdit(string json)
    {
        EditDocument document = Read<EditDocument>(json);
        return new CalendarEditIntent(
            Required(document.Uid),
            OptionalTime(document.Occurrence),
            document.Scope,
            Fields(document.Seen),
            Fields(document.Changed),
            OptionalTime(document.SeriesStart),
            document.Now,
            document.Force,
            document.Summary ?? string.Empty);
    }

    /// <exception cref="JsonException">內容不是刪除的意圖。</exception>
    public static CalendarDeleteIntent ReadDelete(string json)
    {
        DeleteDocument document = Read<DeleteDocument>(json);
        return new CalendarDeleteIntent(Required(document.Uid), OptionalTime(document.Occurrence), document.Scope, Fields(document.Seen), document.Now, document.Force, document.Summary ?? string.Empty);
    }

    /// <exception cref="JsonException">內容不是分割的意圖。</exception>
    public static CalendarSplitIntent ReadSplit(string json)
    {
        SplitDocument document = Read<SplitDocument>(json);
        return new CalendarSplitIntent(
            Required(document.Uid),
            Time(Required(document.Occurrence)),
            Fields(document.Seen),
            Fields(document.Changed),
            OptionalTime(document.SeriesStart),
            document.Now,
            document.Force,
            document.Summary ?? string.Empty,
            Required(document.NewUid),
            Required(document.NewResourceName),
            Required(document.Remainder));
    }

    /// <exception cref="JsonException">內容不是復原的意圖。</exception>
    public static CalendarRestoreIntent ReadRestore(string json)
    {
        RestoreDocument document = Read<RestoreDocument>(json);
        return new CalendarRestoreIntent(document.Expected, document.Target, document.Href, document.Now, document.Force, document.Summary ?? string.Empty)
        {
            Then = document.Then is { } then ? new CalendarRestorePart(then.Expected, then.Target, then.Href) : null,
        };
    }

    /// <exception cref="JsonException">內容不是移除被取消的事件的意圖。</exception>
    public static CalendarCancelIntent ReadCancel(string json)
    {
        CancelDocument document = Read<CancelDocument>(json);
        return new CalendarCancelIntent(Required(document.Uid), OptionalTime(document.Occurrence), document.Now, document.Summary ?? string.Empty);
    }

    /// <summary>
    /// 同一筆意圖改為以我的修改覆寫（強制）；種類不是修改、刪除、分割或復原時為 <see langword="null"/>。
    /// </summary>
    /// <exception cref="JsonException">內容不是那個種類的意圖。</exception>
    public static string? WithForce(string kind, string json) => kind switch
    {
        CalendarIntentKinds.Edit => Write(ReadEdit(json) with { Force = true }),
        CalendarIntentKinds.Delete => Write(ReadDelete(json) with { Force = true }),
        CalendarIntentKinds.Split => Write(ReadSplit(json) with { Force = true }),
        CalendarIntentKinds.Restore => Write(ReadRestore(json) with { Force = true }),
        _ => null,
    };

    /// <summary>需要處理時顯示的事件標題；內容無法讀取時是空字串。</summary>
    public static string SummaryOf(string kind, string json)
    {
        try
        {
            return kind switch
            {
                CalendarIntentKinds.Create => ReadCreate(json).Summary,
                CalendarIntentKinds.Edit => ReadEdit(json).Summary,
                CalendarIntentKinds.Delete => ReadDelete(json).Summary,
                CalendarIntentKinds.Split => ReadSplit(json).Summary,
                CalendarIntentKinds.Restore => ReadRestore(json).Summary,
                CalendarIntentKinds.Cancel => ReadCancel(json).Summary,
                _ => string.Empty,
            };
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// 時間的文字形式：確切的時刻是 <c>I:</c> 加上帶原時區位移的往返格式、全天是 <c>D:yyyy-MM-dd</c>、浮動是 <c>F:</c> 加上牆上時間（到 100 奈秒）。
    /// </summary>
    internal static string TimeText(CalendarTime time) => time.Kind switch
    {
        CalendarTimeKind.Instant => "I:" + time.Instant!.Value.ToString("o", CultureInfo.InvariantCulture),
        CalendarTimeKind.Date => "D:" + time.Date!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        _ => "F:" + time.Floating!.Value.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture),
    };

    /// <exception cref="JsonException">不是 <see cref="TimeText(CalendarTime)"/> 寫出的形式。</exception>
    internal static CalendarTime Time(string text)
    {
        if (text.Length > 2 && text[1] == ':')
        {
            string value = text[2..];
            switch (text[0])
            {
                case 'I' when DateTimeOffset.TryParseExact(value, "o", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset instant):
                    return CalendarTime.At(instant);
                case 'D' when DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date):
                    return CalendarTime.OnDate(date);
                case 'F' when DateTime.TryParseExact(value, "yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime wall):
                    return CalendarTime.FloatingAt(wall);
            }
        }

        throw new JsonException("A calendar time in an intent cannot be read.");
    }

    private static string? TimeText(CalendarTime? time) => time is { } value ? TimeText(value) : null;

    private static CalendarTime? OptionalTime(string? text) => text is null ? null : Time(text);

    private static T Read<T>(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException("The intent payload is empty.");
    }

    private static string Required(string? value) => value ?? throw new JsonException("A required value of the intent is missing.");

    private static FieldsDocument Document(CalendarEventFields fields) => new(
        fields.Summary,
        fields.Location,
        fields.Description,
        TimeText(fields.Start),
        TimeText(fields.End),
        fields.TimeZone,
        fields.Transparency,
        [.. fields.Guests.Select(guest => new GuestDocument(guest.Person.Name, guest.Person.Address, guest.Role, guest.Participation))],
        [.. fields.Alarms.Select(alarm => alarm.Offset.Ticks)],
        fields.Recurrence is { } rule
            ? new RuleDocument(
                rule.Frequency,
                rule.Interval,
                (int)rule.Weekdays,
                rule.MonthDay,
                rule.NthWeekday?.Ordinal,
                rule.NthWeekday?.Day,
                rule.Month,
                rule.Count,
                TimeText(rule.Until))
            : null);

    private static CalendarEventFields Fields(FieldsDocument? document)
    {
        if (document is null)
        {
            throw new JsonException("The fields of the intent are missing.");
        }

        return new CalendarEventFields
        {
            Summary = document.Summary ?? string.Empty,
            Location = document.Location ?? string.Empty,
            Description = document.Description ?? string.Empty,
            Start = Time(Required(document.Start)),
            End = Time(Required(document.End)),
            TimeZone = document.TimeZone,
            Transparency = document.Transparency,
            Guests = [.. (document.Guests ?? []).Select(guest => new CalendarAttendee(new InvitePerson(guest.Name, Required(guest.Address)), guest.Role, guest.Participation))],
            Alarms = [.. (document.Alarms ?? []).Select(ticks => new CalendarAlarm(TimeSpan.FromTicks(ticks)))],
            Recurrence = document.Recurrence is { } rule
                ? new CalendarRecurrenceRule
                {
                    Frequency = rule.Frequency,
                    Interval = rule.Interval,
                    Weekdays = (CalendarWeekdays)rule.Weekdays,
                    MonthDay = rule.MonthDay,
                    NthWeekday = rule.NthOrdinal is { } ordinal && rule.NthDay is { } day ? new CalendarNthWeekday(ordinal, day) : null,
                    Month = rule.Month,
                    Count = rule.Count,
                    Until = OptionalTime(rule.Until),
                }
                : null,
        };
    }

    private sealed record CreateDocument(string? Uid, string? ResourceName, string? Text, DateTimeOffset Now, string? Summary);

    private sealed record EditDocument(
        string? Uid,
        string? Occurrence,
        CalendarEditScope Scope,
        FieldsDocument? Seen,
        FieldsDocument? Changed,
        string? SeriesStart,
        DateTimeOffset Now,
        bool Force,
        string? Summary);

    private sealed record DeleteDocument(string? Uid, string? Occurrence, CalendarEditScope Scope, FieldsDocument? Seen, DateTimeOffset Now, bool Force, string? Summary);

    private sealed record SplitDocument(
        string? Uid,
        string? Occurrence,
        FieldsDocument? Seen,
        FieldsDocument? Changed,
        string? SeriesStart,
        DateTimeOffset Now,
        bool Force,
        string? Summary,
        string? NewUid,
        string? NewResourceName,
        string? Remainder);

    private sealed record RestoreDocument(string? Expected, string? Target, string? Href, DateTimeOffset Now, bool Force, string? Summary)
    {
        public PartDocument? Then { get; init; }
    }

    private sealed record PartDocument(string? Expected, string? Target, string? Href);

    private sealed record CancelDocument(string? Uid, string? Occurrence, DateTimeOffset Now, string? Summary);

    private sealed record FieldsDocument(
        string? Summary,
        string? Location,
        string? Description,
        string? Start,
        string? End,
        string? TimeZone,
        CalendarTransparency Transparency,
        IReadOnlyList<GuestDocument>? Guests,
        IReadOnlyList<long>? Alarms,
        RuleDocument? Recurrence);

    private sealed record GuestDocument(string? Name, string? Address, CalendarAttendeeRole Role, InviteParticipation Participation);

    private sealed record RuleDocument(
        CalendarFrequency Frequency,
        int Interval,
        int Weekdays,
        int? MonthDay,
        int? NthOrdinal,
        DayOfWeek? NthDay,
        int? Month,
        int? Count,
        string? Until);
}
