using System.Globalization;
using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Calendar;
using MailDesk.Infrastructure.Calendar.Editing;
using MailDesk.Infrastructure.Calendar.Expansion;
using MailDesk.Infrastructure.Calendar.ICalendar;
using NodaTime;

namespace MailDesk.Infrastructure.Tests.Calendar.Editing;

/// <summary>編輯引擎的測試共用的情境、時間、讀回與逐行比對。</summary>
internal static class EditingTesting
{
    public static readonly string[] Me = ["me@example.com"];

    public static readonly InvitePerson Organizer = new("Me", "me@example.com");

    /// <summary>建立意圖的時刻（寫入的時間戳記）。</summary>
    public static readonly DateTimeOffset Now = new(2026, 12, 10, 8, 30, 15, TimeSpan.Zero);

    public const string NowStamp = "20261210T083015Z";

    public static CalendarEditContext Context(bool writable = true, bool force = false, bool placeholder = false, int maxAlarms = 5, IReadOnlyList<string>? me = null) =>
        new(me ?? Me, Organizer, Now, writable, maxAlarms, placeholder, force);

    public static CalendarTime At(string value) => CalendarTime.At(DateTimeOffset.Parse(value, CultureInfo.InvariantCulture));

    public static CalendarTime Day(int year, int month, int day) => CalendarTime.OnDate(new DateOnly(year, month, day));

    public static CalendarTime Floating(int year, int month, int day, int hour, int minute = 0) => CalendarTime.FloatingAt(new DateTime(year, month, day, hour, minute, 0));

    /// <summary>某個時區中的牆上時間的時刻（位移是那個時區在那個時刻的位移）。</summary>
    public static CalendarTime Zoned(string zone, int year, int month, int day, int hour, int minute = 0)
    {
        ZonedDateTime zoned = DateTimeZoneProviders.Tzdb[zone].AtStrictly(new LocalDateTime(year, month, day, hour, minute));
        return CalendarTime.At(zoned.ToDateTimeOffset());
    }

    /// <summary>讀出事件；不存在時測試失敗。</summary>
    public static CalendarEventSnapshot Read(string text, string uid, CalendarTime? occurrence = null, CalendarEditContext? context = null) =>
        CalendarEventEditor.Read(text, uid, occurrence, context ?? Context()) ?? throw new InvalidOperationException("The event was not read.");

    /// <summary>以讀出的值為看到的值，改成 <paramref name="change"/> 的結果，套用一次編輯。</summary>
    public static (CalendarApplyResult Result, CalendarEventUpdate Update) Edit(
        string text, string uid, CalendarTime? occurrence, CalendarEditScope scope, Func<CalendarEventFields, CalendarEventFields> change, CalendarEditContext? context = null)
    {
        CalendarEventSnapshot snapshot = Read(text, uid, occurrence, context);
        var update = new CalendarEventUpdate(uid, snapshot.Occurrence, scope, snapshot.Fields, change(snapshot.Fields), snapshot.SeriesStart);
        return (CalendarEventEditor.Update(text, update, context ?? Context()), update);
    }

    /// <summary>
    /// 已套用並寫入；同一筆編輯在結果上重新套用時是早已套用（不再寫入）。傳回新的原文。
    /// </summary>
    public static string Applied(CalendarApplyResult result, CalendarEventUpdate update, CalendarEditContext? context = null)
    {
        Assert.Equal(CalendarApplyStatus.Applied, result.Status);
        string text = Readable(result.Text);
        CalendarApplyResult again = CalendarEventEditor.Update(text, update, context ?? Context());
        Assert.Equal(CalendarApplyStatus.AlreadyApplied, again.Status);
        Assert.Null(again.Text);
        return text;
    }

    /// <summary>輸出可以由既有的解析讀取（CRLF 分行、結尾有 CRLF）；傳回輸出。</summary>
    public static string Readable(string? text)
    {
        Assert.NotNull(text);
        Assert.Equal(CalendarResourceStatus.Readable, CalendarResourceParser.Parse(text, Me).Status);
        Assert.EndsWith("END:VCALENDAR\r\n", text, StringComparison.Ordinal);
        string unbroken = text.Replace("\r\n", string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', unbroken);
        Assert.DoesNotContain('\r', unbroken);
        return text;
    }

    /// <summary>原文的每一個邏輯行，保留它的實體行（摺行的 CRLF 與續行開頭的空白都在其中）。</summary>
    public static List<string> LogicalLines(string text)
    {
        List<string> lines = [];
        foreach (string physical in text.Split("\r\n"))
        {
            if (physical.Length > 0 && physical[0] is ' ' or '\t')
            {
                lines[^1] += "\r\n" + physical;
            }
            else if (physical.Length > 0)
            {
                lines.Add(physical);
            }
        }

        return lines;
    }

    /// <summary>
    /// 逐行比對（最長共同子序列）：去掉的行與加入的行（摺行接回）。沒有出現在其中的行在前後兩份中逐字相同（包括摺行）而且順序不變。
    /// </summary>
    public static (List<string> Removed, List<string> Added) Diff(string before, string after)
    {
        List<string> a = LogicalLines(before);
        List<string> b = LogicalLines(after);
        int[,] lengths = new int[a.Count + 1, b.Count + 1];
        for (int i = a.Count - 1; i >= 0; i--)
        {
            for (int j = b.Count - 1; j >= 0; j--)
            {
                lengths[i, j] = a[i] == b[j] ? lengths[i + 1, j + 1] + 1 : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);
            }
        }

        List<string> removed = [];
        List<string> added = [];
        int x = 0;
        int y = 0;
        while (x < a.Count && y < b.Count)
        {
            if (a[x] == b[y])
            {
                x++;
                y++;
            }
            else if (lengths[x + 1, y] >= lengths[x, y + 1])
            {
                removed.Add(Unfold(a[x++]));
            }
            else
            {
                added.Add(Unfold(b[y++]));
            }
        }

        removed.AddRange(a.Skip(x).Select(Unfold));
        added.AddRange(b.Skip(y).Select(Unfold));
        return (removed, added);
    }

    /// <summary>只有預期的行被去掉與加入（不論順序），其他行逐字相同。</summary>
    public static void AssertChanged(string before, string after, IEnumerable<string> removed, IEnumerable<string> added)
    {
        (List<string> actualRemoved, List<string> actualAdded) = Diff(before, after);
        Assert.Equal(removed.Order(StringComparer.Ordinal), actualRemoved.Order(StringComparer.Ordinal));
        Assert.Equal(added.Order(StringComparer.Ordinal), actualAdded.Order(StringComparer.Ordinal));
    }

    public static string Unfold(string logical) => logical.Replace("\r\n ", string.Empty, StringComparison.Ordinal).Replace("\r\n\t", string.Empty, StringComparison.Ordinal);

    /// <summary>以既有的解析讀回；必須可以解讀。</summary>
    public static CalendarEventGroup Parsed(string text, string uid)
    {
        CalendarParseResult parsed = CalendarResourceParser.Parse(text, Me);
        Assert.Equal(CalendarResourceStatus.Readable, parsed.Status);
        return Assert.Single(parsed.Groups, group => group.Uid == uid);
    }

    /// <summary>以既有的展開讀回視窗中的發生（浮動與全天以 <paramref name="zone"/> 解讀）。</summary>
    public static IReadOnlyList<CalendarOccurrence> Occurrences(string text, string from, string to, string zone = "UTC")
    {
        var resource = new CalendarResourceSnapshot(new CalendarResourceId(1), new CalendarId(1), new AccountId(1), "etag", text, Me, false);
        var window = new CalendarWindow(DateTimeOffset.Parse(from, CultureInfo.InvariantCulture), DateTimeOffset.Parse(to, CultureInfo.InvariantCulture));
        return CalendarResourceExpander.Expand(resource, window, DateTimeZoneProviders.Tzdb[zone], TestContext.Current.CancellationToken).Occurrences;
    }

    /// <summary>每次發生的開始在它原時區的牆上時間（計時的），全天是日期的午夜，浮動是牆上時間。</summary>
    public static List<DateTime> Walls(IEnumerable<CalendarOccurrence> occurrences) => [.. occurrences.Select(occurrence => occurrence.Start.Kind switch
    {
        CalendarTimeKind.Instant => occurrence.Start.Instant!.Value.DateTime,
        CalendarTimeKind.Floating => occurrence.Start.Floating!.Value,
        _ => occurrence.Start.Date!.Value.ToDateTime(TimeOnly.MinValue),
    })];

    /// <summary>每次發生的開始的 UTC。</summary>
    public static List<DateTime> Utc(IEnumerable<CalendarOccurrence> occurrences) => [.. occurrences.Select(occurrence => occurrence.StartsAt.UtcDateTime)];

    public static DateTime W(int year, int month, int day, int hour = 0, int minute = 0) => new(year, month, day, hour, minute, 0);

    /// <summary>以元件的行組成一份行事曆檔（CRLF 換行）。</summary>
    public static string Text(params string[] lines) => CalendarSamples.Text(lines);

    /// <summary>一個事件的行：UID 與時間戳記之外是 <paramref name="lines"/>。</summary>
    public static string[] Event(string uid, params string[] lines) => CalendarSamples.Event(uid, lines);
}
