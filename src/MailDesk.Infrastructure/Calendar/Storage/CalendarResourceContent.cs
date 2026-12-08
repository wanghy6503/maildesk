using System.Text;
using System.Text.Json;
using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.Writes;

namespace MailDesk.Infrastructure.Calendar.Storage;

/// <summary>一個事件元件在資料表中的一列（已正規化，連同它的系列跨度）。</summary>
internal sealed record CalendarEventRow(CalendarEventComponent Component, long SpanStart, long? SpanEnd);

/// <summary>
/// 資源顯示的內容解析的結果：狀態、第一個 <c>UID</c>、大小與事件元件的列。在寫入交易之外計算，
/// 交易中只寫入列，所以解析與跨度的計算不會佔住唯一的寫入者。
/// </summary>
/// <param name="Status">狀態。</param>
/// <param name="Uid">第一組事件的 <c>UID</c>；無法解讀或太大時為 <see langword="null"/>。</param>
/// <param name="Size">內容的 UTF-8 位元組數；超過上限而沒有讀取內容時是 0（不知道確切的大小）。</param>
/// <param name="Events">事件元件的列。</param>
internal sealed record PreparedContent(CalendarResourceStatus Status, string? Uid, long Size, IReadOnlyList<CalendarEventRow> Events)
{
    public static PreparedContent TooLarge { get; } = new(CalendarResourceStatus.TooLarge, null, 0, []);
}

/// <summary>本機的內容：伺服器的原文套用待送出的意圖之後的結果，以及它的解析。</summary>
/// <param name="Local">與原文不同的本機內容；沒有待送出的意圖或套用之後沒有改變時為 <see langword="null"/>。</param>
/// <param name="Display">解析的是本機內容（沒有時是原文）。</param>
/// <param name="Pending">套用時看到的待送出的意圖；寫入時以它確認期間沒有新的意圖。</param>
internal sealed record ProjectedContent(string? Local, PreparedContent Display, IReadOnlyList<long> Pending);

/// <summary>解析資源的內容、計算系列跨度，以及把待送出的意圖投影到原文上。</summary>
internal static class CalendarResourceContent
{
    /// <summary>查不到跨度的元件當成沒有邊界，範圍查詢一定會包含它。</summary>
    private static readonly long Unbounded = DateTimeOffset.MinValue.ToUnixTimeMilliseconds();

    public static PreparedContent Prepare(string text, IReadOnlyList<string> myAddresses, ICalendarSeriesSpans spans)
    {
        CalendarParseResult parsed = CalendarResourceParser.Parse(text, myAddresses);
        if (parsed.Status == CalendarResourceStatus.TooLarge)
        {
            return PreparedContent.TooLarge;
        }

        long size = Encoding.UTF8.GetByteCount(text);
        if (parsed.Status != CalendarResourceStatus.Readable)
        {
            return new PreparedContent(CalendarResourceStatus.Unreadable, null, size, []);
        }

        IReadOnlyDictionary<string, CalendarSeriesSpan> computed = spans.Compute(text);
        var rows = new List<CalendarEventRow>();
        foreach (CalendarEventGroup group in parsed.Groups)
        {
            (long start, long? end) = computed.TryGetValue(group.Uid, out CalendarSeriesSpan span)
                ? (span.Start.ToUnixTimeMilliseconds(), span.End?.ToUnixTimeMilliseconds())
                : (Unbounded, null);
            rows.AddRange(group.Components.Select(component => new CalendarEventRow(component, start, end is { } e && e < start ? start : end)));
        }

        return new PreparedContent(CalendarResourceStatus.Readable, parsed.Groups[0].Uid, size, rows);
    }

    /// <summary>
    /// 依建立的順序把待送出的意圖套用到原文上（新資源沒有原文）。套用失敗的意圖略過（送出時會被列入需要處理），
    /// 所以本機的顯示永遠是可以解讀的內容。
    /// </summary>
    public static ProjectedContent Project(
        string? content,
        bool tooLarge,
        IReadOnlyList<StoredChange> pending,
        IReadOnlyList<string> myAddresses,
        ICalendarSeriesSpans spans)
    {
        long[] ids = [.. pending.Select(change => change.Id)];
        if (tooLarge)
        {
            return new ProjectedContent(null, PreparedContent.TooLarge, ids);
        }

        string? text = content;
        foreach (StoredChange change in pending)
        {
            CalendarIntentPayload payload;
            try
            {
                payload = CalendarIntentPayload.Parse(change.Payload);
            }
            catch (JsonException)
            {
                continue;
            }

            if (CalendarIntentEdits.Apply(change.Kind, payload, text, myAddresses) is { Status: CalendarEditStatus.Edited, Text: { } edited })
            {
                text = edited;
            }
        }

        string? local = text is not null && !string.Equals(text, content, StringComparison.Ordinal) ? text : null;
        string? display = local ?? content;
        return new ProjectedContent(local, display is null ? new PreparedContent(CalendarResourceStatus.Unreadable, null, 0, []) : Prepare(display, myAddresses, spans), ids);
    }

    public static string StatusName(CalendarEventStatus status) => status switch
    {
        CalendarEventStatus.Tentative => "tentative",
        CalendarEventStatus.Cancelled => "cancelled",
        _ => "confirmed",
    };

    public static string TransparencyName(CalendarTransparency transparency) => transparency == CalendarTransparency.Free ? "free" : "busy";

    public static string ParticipationName(InviteParticipation participation) => participation switch
    {
        InviteParticipation.Accepted => "accepted",
        InviteParticipation.Tentative => "tentative",
        InviteParticipation.Declined => "declined",
        InviteParticipation.Delegated => "delegated",
        _ => "needs_action",
    };

    public static string RoleName(CalendarAttendeeRole role) => role switch
    {
        CalendarAttendeeRole.Optional => "optional",
        CalendarAttendeeRole.Chair => "chair",
        CalendarAttendeeRole.NonParticipant => "non_participant",
        _ => "required",
    };

    public static string? Organizer(InvitePerson? organizer) =>
        organizer is null ? null : JsonSerializer.Serialize(new { name = organizer.Name, address = organizer.Address });

    public static string Attendees(IReadOnlyList<CalendarAttendee> attendees) =>
        JsonSerializer.Serialize(attendees.Select(attendee => new
        {
            name = attendee.Person.Name,
            address = attendee.Person.Address,
            role = RoleName(attendee.Role),
            participation = ParticipationName(attendee.Participation),
        }));
}
