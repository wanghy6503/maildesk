using System.Globalization;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Mailbox;

/// <summary>郵件列上的文字：參與者摘要與時間。依目前的介面文化與格式文化產生。</summary>
public static class ThreadRowText
{
    // 參與者超過這個數量時只列出前幾位，其餘以人數表示
    private const int NamedParticipants = 2;

    /// <summary>
    /// 參與者摘要：一位時顯示名稱；多位時顯示前兩位並以人數表示其餘；
    /// 只有自己寄出的郵件時改為顯示收件者；名稱缺漏時使用地址。
    /// </summary>
    public static string Participants(ThreadSummary thread)
    {
        ArgumentNullException.ThrowIfNull(thread);
        bool toRecipients = thread.Senders.Count == 0;
        IReadOnlyList<EmailAddress> people = toRecipients ? thread.Recipients : thread.Senders;
        if (people.Count == 0)
        {
            return MailboxStrings.Table["NoRecipients"];
        }

        string names = people.Count switch
        {
            1 => Name(people[0]),
            2 => MailboxStrings.Table.Format("ParticipantsTwo", Name(people[0]), Name(people[1])),
            _ => MailboxStrings.Table.Format("ParticipantsMany", Name(people[0]), Name(people[1]), people.Count - NamedParticipants),
        };
        return toRecipients ? MailboxStrings.Table.Format("ParticipantsRecipients", names) : names;
    }

    /// <summary>
    /// 清單上的時間：今天顯示時分；六天內顯示星期；今年內顯示月日；更早顯示年月日。
    /// </summary>
    public static string Time(DateTimeOffset time, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        DateTime local = TimeZoneInfo.ConvertTime(time, zone).DateTime;
        DateOnly today = DateGroup.LocalDate(now, zone);
        DateOnly day = DateOnly.FromDateTime(local);
        int daysAgo = today.DayNumber - day.DayNumber;
        string format = daysAgo == 0 ? "t"
            : daysAgo is > 0 and <= 6 ? "ddd"
            : day.Year == today.Year ? "M"
            : "d";
        return local.ToString(format, CultureInfo.CurrentCulture);
    }

    /// <summary>完整的日期與時間，供工具提示與輔助技術使用。</summary>
    public static string FullTime(DateTimeOffset time, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return TimeZoneInfo.ConvertTime(time, zone).DateTime.ToString("f", CultureInfo.CurrentCulture);
    }

    private static string Name(EmailAddress person) =>
        string.IsNullOrWhiteSpace(person.DisplayName) ? person.Address : person.DisplayName;
}
