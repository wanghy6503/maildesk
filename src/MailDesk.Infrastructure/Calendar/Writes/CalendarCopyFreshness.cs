using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.ICalendar;

namespace MailDesk.Infrastructure.Calendar.Writes;

/// <summary>
/// 副本是否比邀請舊：邀請針對的元件（整個系列，或只針對的那幾次）在副本中的對應元件，序號較小，或序號相同而時間戳記較舊，
/// 而且來賓看得到的內容（時間、重複規則、<c>EXDATE</c>、<c>RDATE</c>、狀態、標題、地點）不同。
/// </summary>
/// <remarks>
/// 只看主辦人的版本資訊（序號與時間戳記），所以來賓自己寫入的回覆狀態不會讓副本看起來較新或較舊。
/// 副本中沒有對應元件（例如只針對某一次、副本沒有那一次的例外）時不算較舊：寫入答案時會以邀請的元件新增。
/// </remarks>
internal static class CalendarCopyFreshness
{
    private static readonly string[] RuleProperties = ["RRULE", "EXDATE", "RDATE"];

    public static bool IsOutdated(string copy, string invitation, IReadOnlyList<string> myAddresses)
    {
        if (CalendarResourceParser.Parse(invitation, myAddresses) is not { Status: CalendarResourceStatus.Readable, Groups: [var invited, ..] })
        {
            return false;
        }

        if (CalendarResourceParser.Parse(copy, myAddresses) is not { Status: CalendarResourceStatus.Readable } parsed
            || parsed.Groups.FirstOrDefault(group => group.Uid == invited.Uid) is not { } mine)
        {
            return false;
        }

        bool series = invited.Components.Any(component => component.RecurrenceId is null);
        foreach (CalendarEventComponent offered in invited.Components.Where(component => series ? component.RecurrenceId is null : component.RecurrenceId is not null))
        {
            CalendarEventComponent? existing = mine.Components.FirstOrDefault(component => component.RecurrenceId == offered.RecurrenceId);
            if (existing is null || !IsNewer(offered, existing))
            {
                continue;
            }

            if (VisiblyDifferent(offered, existing)
                || (offered.RecurrenceId is null && !RuleLines(invitation, invited.Uid).SetEquals(RuleLines(copy, invited.Uid))))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsNewer(CalendarEventComponent offered, CalendarEventComponent existing) =>
        offered.Sequence > existing.Sequence
        || (offered.Sequence == existing.Sequence && offered.Stamp is { } offeredStamp && existing.Stamp is { } existingStamp && offeredStamp > existingStamp);

    private static bool VisiblyDifferent(CalendarEventComponent offered, CalendarEventComponent existing) =>
        offered.Start != existing.Start
        || offered.End != existing.End
        || offered.Status != existing.Status
        || offered.IsRecurring != existing.IsRecurring
        || !string.Equals(offered.Summary, existing.Summary, StringComparison.Ordinal)
        || !string.Equals(offered.Location, existing.Location, StringComparison.Ordinal);

    /// <summary>
    /// 系列的事件（沒有 <c>RECURRENCE-ID</c>）中重複規則的屬性行（展開摺行之後的整行），供比較是否相同。
    /// 只看最上層的事件，不看其中的提醒等子元件。
    /// </summary>
    private static HashSet<string> RuleLines(string text, string uid)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        List<string>? block = null;
        int nested = 0;
        foreach (string line in Unfolded(text))
        {
            if (block is null)
            {
                if (line.Equals("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase))
                {
                    block = [];
                    nested = 0;
                }

                continue;
            }

            if (line.StartsWith("BEGIN:", StringComparison.OrdinalIgnoreCase))
            {
                nested++;
            }
            else if (line.StartsWith("END:", StringComparison.OrdinalIgnoreCase))
            {
                if (nested == 0)
                {
                    if (block.Any(item => Named(item, "UID") && Value(item) == uid) && !block.Any(item => Named(item, "RECURRENCE-ID")))
                    {
                        result.UnionWith(block.Where(item => RuleProperties.Any(name => Named(item, name))));
                    }

                    block = null;
                    continue;
                }

                nested--;
            }
            else if (nested == 0)
            {
                block.Add(line);
            }
        }

        return result;
    }

    private static bool Named(string line, string name) =>
        line.StartsWith(name, StringComparison.OrdinalIgnoreCase) && line.Length > name.Length && line[name.Length] is ':' or ';';

    private static string Value(string line)
    {
        int colon = line.IndexOf(':', StringComparison.Ordinal);
        return colon < 0 ? string.Empty : line[(colon + 1)..].Trim();
    }

    private static IEnumerable<string> Unfolded(string text)
    {
        string? current = null;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Length > 0 && (line[0] == ' ' || line[0] == '\t') && current is not null)
            {
                current += line[1..];
                continue;
            }

            if (current is not null)
            {
                yield return current;
            }

            current = line;
        }

        if (current is not null)
        {
            yield return current;
        }
    }
}
