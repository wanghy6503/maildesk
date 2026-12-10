using System.Globalization;
using System.Resources;
using System.Text;
using MailDesk.Core.Calendar;

namespace MailDesk.Infrastructure.Calendar.Invitations;

/// <summary>邀請郵件的主旨的種類。</summary>
internal enum InvitationSubject
{
    Request,
    Update,
    Cancel,
    Counter,
    DeclineCounter,
}

/// <summary>
/// 邀請郵件的主旨與純文字摘要（時間、地點與描述），以介面語言的文化取用與格式化，時間以本機時區顯示
/// （全天的事件只有日期，浮動的時間照原樣）。
/// </summary>
internal sealed class InvitationText(CultureInfo culture, TimeZoneInfo localZone)
{
    private static readonly ResourceManager Resources = new(typeof(InvitationText).Namespace + ".InvitationStrings", typeof(InvitationText).Assembly);

    public CultureInfo Culture { get; } = culture;

    /// <summary>主旨：種類的前綴加上標題（沒有標題時是「沒有標題」）。</summary>
    public string Subject(InvitationSubject kind, string title) =>
        Format($"Subject{kind}", title.Trim().Length > 0 ? title.Trim() : Get("NoTitle"));

    /// <summary>
    /// 內文：開頭的說明（例如已取消）、時間、地點，空一行之後是說明與描述。沒有的部分略過。
    /// </summary>
    public string Summary(string? lead, CalendarTime start, CalendarTime? end, string location, string description, string? comment = null)
    {
        var text = new StringBuilder();
        if (lead is { Length: > 0 })
        {
            text.Append(lead).Append('\n');
        }

        text.Append(Format("When", Range(start, end))).Append('\n');
        if (location.Trim().Length > 0)
        {
            text.Append(Format("Where", location.Trim())).Append('\n');
        }

        if (comment?.Trim() is { Length: > 0 } note)
        {
            text.Append('\n').Append(Format("Comment", note)).Append('\n');
        }

        if (description.Trim().Length > 0)
        {
            text.Append('\n').Append(description.Trim()).Append('\n');
        }

        return text.ToString().TrimEnd('\n');
    }

    /// <summary>以介面語言取用的一段文字。</summary>
    public string Get(string key) =>
        Resources.GetString(key, Culture) ?? throw new MissingManifestResourceException($"The resource '{key}' is not defined in '{Resources.BaseName}'.");

    private string Format(string key, params object[] values) => string.Format(Culture, Get(key), values);

    private string Range(CalendarTime start, CalendarTime? end)
    {
        if (start.Date is { } first)
        {
            DateOnly last = end?.Date is { } exclusive ? exclusive.AddDays(-1) : first;
            string from = first.ToString("D", Culture);
            return last <= first ? from : Format("TimeRange", from, last.ToString("D", Culture));
        }

        DateTime begin = Wall(start);
        if (end is not { } finish || finish.Date is not null || Wall(finish) <= begin)
        {
            return begin.ToString("f", Culture);
        }

        DateTime until = Wall(finish);
        return Format("TimeRange", begin.ToString("f", Culture), until.ToString(until.Date == begin.Date ? "t" : "f", Culture));
    }

    private DateTime Wall(CalendarTime time) => time.Instant is { } instant
        ? TimeZoneInfo.ConvertTime(instant, localZone).DateTime
        : time.Floating ?? time.Date!.Value.ToDateTime(TimeOnly.MinValue);
}
