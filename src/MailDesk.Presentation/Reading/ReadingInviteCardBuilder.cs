using System.Globalization;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Reading;

/// <summary>產生邀請卡片時需要的閱讀區狀態。</summary>
/// <param name="Thread">閱讀區顯示中的討論串：較新的版本在同一個討論串時可以就地前往。</param>
/// <param name="CanOpenThread">可以開啟其他討論串（較新的版本在其他討論串時才能前往）。</param>
/// <param name="Busy">回覆正在送出。</param>
/// <param name="Note">上一次回覆或匯出的結果說明；沒有時為 <see langword="null"/>。</param>
internal sealed record ReadingInviteContext(ThreadId? Thread, bool CanOpenThread, bool Busy, string? Note);

/// <summary>
/// 把郵件中的邀請變成卡片：時間轉為本機時區（全天只顯示日期，原時區與本機不同時另外顯示原時區的時間）、重複的摘要、
/// 地點、主辦人、與會者的前幾位與總數、方法與我的答案。文字都在這裡在地化，並限制在閱讀頁協定的長度之內。
/// </summary>
internal sealed class ReadingInviteCardBuilder(TimeProvider time)
{
    /// <summary>與會者列出幾位，其餘以總數表示。</summary>
    public const int NamedAttendees = 5;

    /// <summary>標題、地點與說明最多的字元數（低於協定的上限，留給其他文字）。</summary>
    private const int MaxText = 500;

    /// <summary>每位與會者的名稱最多的字元數。</summary>
    private const int MaxName = 100;

    private readonly StringTable _text = InviteStrings.Table;

    public ReadingInvite Build(MessageInvite invite, ReadingInviteContext context)
    {
        ArgumentNullException.ThrowIfNull(invite);
        ArgumentNullException.ThrowIfNull(context);
        CalendarInvite item = invite.Invite;
        ReadingInviteMethod method = MethodOf(item);
        return new ReadingInvite
        {
            Method = method,
            MethodText = _text[$"Method{method}"],
            Title = item.Summary.Length > 0 ? Clip(item.Summary, MaxText) : _text["NoTitle"],
            Cancelled = item.IsCancelled,
            Label = _text["Label"],
            Rows = Rows(item),
            Notes = Notes(invite, context),
            AnswersLabel = _text["AnswersLabel"],
            Answers = invite.ReplyTarget is null ? [] :
            [
                new ReadingInviteAnswer(InviteAnswer.Accepted, _text["AnswerAccept"], invite.Answer == InviteAnswer.Accepted),
                new ReadingInviteAnswer(InviteAnswer.Tentative, _text["AnswerTentative"], invite.Answer == InviteAnswer.Tentative),
                new ReadingInviteAnswer(InviteAnswer.Declined, _text["AnswerDecline"], invite.Answer == InviteAnswer.Declined),
            ],
            Busy = context.Busy,
            Newer = invite.Newer is { } newer
                ? new ReadingInviteNewer(
                    _text[newer.IsCancellation ? "NewerCancellation" : "NewerVersion"],
                    newer.Thread == context.Thread || context.CanOpenThread ? _text["NewerGo"] : null)
                : null,
            ExportLabel = _text["ExportLabel"],
        };
    }

    /// <summary>地點是 <c>http</c> 或 <c>https</c> 的網址（整段文字），可以按下開啟。</summary>
    public static bool IsWebLink(string location) =>
        Uri.TryCreate(location.Trim(), UriKind.Absolute, out Uri? uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    /// <summary>回覆的主旨：答案的前綴加上事件的標題（依介面語言）。</summary>
    public string Subject(InviteAnswer answer, CalendarInvite invite) =>
        _text.Format($"Subject{answer}", invite.Summary.Length > 0 ? invite.Summary : _text["NoTitle"]);

    /// <summary>回覆的說明文字：誰以什麼答案回覆了哪個事件。</summary>
    public string Body(InviteAnswer answer, string who, CalendarInvite invite) =>
        _text.Format($"Body{answer}", who, invite.Summary.Length > 0 ? invite.Summary : _text["NoTitle"]);

    /// <summary>按鈕上的答案文字（確認對話框引用它）。</summary>
    public string AnswerLabel(InviteAnswer answer) => _text[answer switch
    {
        InviteAnswer.Accepted => "AnswerAccept",
        InviteAnswer.Tentative => "AnswerTentative",
        _ => "AnswerDecline",
    }];

    private static ReadingInviteMethod MethodOf(CalendarInvite invite) => invite.Method switch
    {
        InviteMethod.Request => invite.Sequence > 0 ? ReadingInviteMethod.Update : ReadingInviteMethod.Request,
        InviteMethod.Cancel => ReadingInviteMethod.Cancel,
        InviteMethod.Reply => ReadingInviteMethod.Reply,
        _ => ReadingInviteMethod.Other,
    };

    private static string Clip(string text, int max)
    {
        string trimmed = text.Trim();
        return trimmed.Length <= max ? trimmed : string.Concat(trimmed.AsSpan(0, max - 1), "…");
    }

    private static string DayName(DayOfWeek day) => CultureInfo.CurrentCulture.DateTimeFormat.GetDayName(day);

    private List<ReadingInviteRow> Rows(CalendarInvite invite)
    {
        var rows = new List<ReadingInviteRow>(6) { new(ReadingInviteRowKind.Time, _text["RowTime"], When(invite.Time)) };
        if (Original(invite.Time) is { } original)
        {
            rows.Add(new ReadingInviteRow(ReadingInviteRowKind.OriginalTime, _text["RowOriginalTime"], original));
        }

        if (invite.Recurrence is { } recurrence)
        {
            rows.Add(new ReadingInviteRow(ReadingInviteRowKind.Recurrence, _text["RowRecurrence"], Recurrence(recurrence)));
        }

        if (invite.Location.Length > 0)
        {
            rows.Add(new ReadingInviteRow(ReadingInviteRowKind.Location, _text["RowLocation"], Clip(invite.Location, MaxText), IsWebLink(invite.Location)));
        }

        if (invite.Organizer is { } organizer && Person(organizer) is { Length: > 0 } organizerText)
        {
            rows.Add(new ReadingInviteRow(ReadingInviteRowKind.Organizer, _text["RowOrganizer"], organizerText));
        }

        if (invite.Attendees.Count > 0)
        {
            IEnumerable<string> names = invite.Attendees.Take(NamedAttendees).Select(attendee => Clip(NameOf(attendee.Person), MaxName));
            rows.Add(new ReadingInviteRow(
                ReadingInviteRowKind.Attendees,
                _text["RowAttendees"],
                _text.Format("AttendeesSummary", string.Join(_text["Separator"], names), invite.Attendees.Count)));
        }

        return rows;
    }

    private List<string> Notes(MessageInvite invite, ReadingInviteContext context)
    {
        CalendarInvite item = invite.Invite;
        var notes = new List<string>(4);
        if (item.IsCancelled)
        {
            notes.Add(_text["NoteCancelled"]);
        }

        if (item.IsSingleOccurrence)
        {
            notes.Add(_text["NoteSingleOccurrence"]);
        }

        if (item.Method == InviteMethod.Reply && item.Attendees.Count > 0)
        {
            InviteAttendee replier = item.Attendees[0];
            notes.Add(_text.Format($"NoteReply{ReplyKey(replier.Participation)}", Clip(NameOf(replier.Person), MaxName)));
        }

        string? block = invite.ReplyBlock switch
        {
            InviteReplyBlock.NoOrganizer => "NoteNoOrganizer",
            InviteReplyBlock.OrganizerIsMe => "NoteOrganizerIsMe",
            InviteReplyBlock.NoIdentity => "NoteNoIdentity",
            _ => null,
        };
        if (block is not null)
        {
            notes.Add(_text[block]);
        }

        if (invite.ReplyTarget is { IsAttendee: false } target)
        {
            notes.Add(_text.Format("NoteNotAttendee", target.IdentityAddress));
        }

        if (context.Note is { Length: > 0 } note)
        {
            notes.Add(Clip(note, MaxText));
        }

        return notes;
    }

    private static string ReplyKey(InviteParticipation participation) => participation switch
    {
        InviteParticipation.Accepted => "Accepted",
        InviteParticipation.Tentative => "Tentative",
        InviteParticipation.Declined => "Declined",
        InviteParticipation.Delegated => "Delegated",
        _ => "None",
    };

    private string NameOf(InvitePerson person) =>
        person.Name ?? (person.Address.Length > 0 ? person.Address : _text["NoTitle"]);

    private string Person(InvitePerson person) => person switch
    {
        { Name: { } name, Address.Length: > 0 } => _text.Format("NameWithAddress", Clip(name, MaxName), person.Address),
        { Name: { } name } => Clip(name, MaxName),
        _ => person.Address,
    };

    /// <summary>本機時區的時間：全天的事件只有日期；同一天的結束只顯示時刻。</summary>
    private string When(InviteTime value)
    {
        if (value.IsAllDay)
        {
            DateOnly first = DateOnly.FromDateTime(value.Start.DateTime);
            DateOnly last = DateOnly.FromDateTime(value.End.DateTime).AddDays(-1);
            string start = first.ToString("D", CultureInfo.CurrentCulture);
            return last <= first ? start : _text.Format("TimeRange", start, last.ToString("D", CultureInfo.CurrentCulture));
        }

        TimeZoneInfo zone = time.LocalTimeZone;
        return Range(TimeZoneInfo.ConvertTime(value.Start, zone).DateTime, TimeZoneInfo.ConvertTime(value.End, zone).DateTime);
    }

    /// <summary>原時區的牆上時間與時區名稱；沒有原時區或它在那個時刻的位移與本機相同時為 <see langword="null"/>。</summary>
    private string? Original(InviteTime value)
    {
        if (value.IsAllDay || value.TimeZone is null || value.Start.Offset == time.LocalTimeZone.GetUtcOffset(value.Start))
        {
            return null;
        }

        return _text.Format("OriginalTime", Range(value.Start.DateTime, value.End.DateTime), Clip(value.TimeZone, MaxName));
    }

    private string Range(DateTime start, DateTime end)
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        if (end <= start)
        {
            return start.ToString("f", culture);
        }

        return _text.Format("TimeRange", start.ToString("f", culture), end.ToString(end.Date == start.Date ? "t" : "f", culture));
    }

    private string Recurrence(InviteRecurrence recurrence)
    {
        string text = Frequency(recurrence);
        if (recurrence.Count is { } count)
        {
            text = _text.Format("RepeatCount", text, count);
        }
        else if (recurrence.Until is { } until)
        {
            text = _text.Format("RepeatUntil", text, until.ToString("D", CultureInfo.CurrentCulture));
        }

        return text;
    }

    /// <summary>頻率與日子的說明；規則有摘要表達不了的限制時只說「重複」或頻率，不列出可能錯誤的日子。</summary>
    private string Frequency(InviteRecurrence recurrence)
    {
        int every = recurrence.Interval;
        bool plain = !recurrence.HasOtherParts;
        switch (recurrence.Frequency)
        {
            case InviteFrequency.Daily when plain:
                return every == 1 ? _text["RepeatDaily"] : _text.Format("RepeatEveryDays", every);
            case InviteFrequency.Weekly when plain:
                return Weekly(recurrence);
            case InviteFrequency.Monthly when plain:
                return Monthly(recurrence);
            case InviteFrequency.Yearly when plain:
                return every == 1 ? _text["RepeatYearly"] : _text.Format("RepeatEveryYears", every);
            default:
                return _text["RepeatOther"];
        }
    }

    private string Weekly(InviteRecurrence recurrence)
    {
        int every = recurrence.Interval;
        if (recurrence.Weekdays.Count == 0 || recurrence.Weekdays.Any(day => day.Ordinal != 0))
        {
            return every == 1 ? _text["RepeatWeekly"] : _text.Format("RepeatEveryWeeks", every);
        }

        string days = string.Join(_text["Separator"], recurrence.Weekdays.Select(day => DayName(day.Day)));
        return every == 1 ? _text.Format("RepeatWeeklyOn", days) : _text.Format("RepeatEveryWeeksOn", every, days);
    }

    private string Monthly(InviteRecurrence recurrence)
    {
        if (recurrence.Interval != 1)
        {
            return _text.Format("RepeatEveryMonths", recurrence.Interval);
        }

        if (recurrence.Weekdays is [{ Ordinal: not 0 } weekday] && recurrence.MonthDays.Count == 0 && OrdinalKey(weekday.Ordinal) is { } ordinal)
        {
            return _text.Format("RepeatMonthlyOnWeekday", _text[ordinal], DayName(weekday.Day));
        }

        if (recurrence.Weekdays.Count == 0 && recurrence.MonthDays is [-1])
        {
            return _text["RepeatMonthlyOnLastDay"];
        }

        if (recurrence.Weekdays.Count == 0 && recurrence.MonthDays.Count > 0 && recurrence.MonthDays.All(day => day > 0))
        {
            return _text.Format("RepeatMonthlyOnDays", string.Join(_text["Separator"], recurrence.MonthDays.Select(day => day.ToString(CultureInfo.CurrentCulture))));
        }

        return _text["RepeatMonthly"];
    }

    private static string? OrdinalKey(int ordinal) => ordinal switch
    {
        >= 1 and <= 5 => $"Ordinal{ordinal.ToString(CultureInfo.InvariantCulture)}",
        -1 => "OrdinalLast",
        _ => null,
    };
}
