using System.Globalization;
using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Reading;

/// <summary>產生邀請卡片時需要的閱讀區狀態。</summary>
/// <param name="Thread">閱讀區顯示中的討論串：較新的版本在同一個討論串時可以就地前往。</param>
/// <param name="CanOpenThread">可以開啟其他討論串（較新的版本在其他討論串時才能前往）。</param>
/// <param name="Busy">回覆正在送出。</param>
/// <param name="Note">上一次回覆或匯出的結果說明；沒有時為 <see langword="null"/>。</param>
internal sealed record ReadingInviteContext(ThreadId? Thread, bool CanOpenThread, bool Busy, string? Note)
{
    /// <summary>「同時加入行事曆」勾選中（預設勾選）。</summary>
    public bool AddToCalendar { get; init; } = true;

    /// <summary>使用者在這張卡片上選擇的行事曆；沒有選擇過時為 <see langword="null"/>（使用預設）。</summary>
    public CalendarId? ChosenCalendar { get; init; }

    /// <summary>可以前往行事曆檢視（有導覽時才提供「在行事曆中檢視」）。</summary>
    public bool CanShowInCalendar { get; init; }

    /// <summary>上一次回覆時行事曆寫入的結果說明；沒有時為 <see langword="null"/>。</summary>
    public string? CalendarNote { get; init; }

    /// <summary>可以執行卡片上與行事曆有關的動作（接受或拒絕提議、從行事曆移除）。</summary>
    public bool CanActOnCalendar { get; init; }

    /// <summary>可以提議新時間（有時間的選擇與寄出提議的服務）。</summary>
    public bool CanProposeNewTime { get; init; }
}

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

    /// <summary>「同時加入行事曆」最多列出幾個行事曆（閱讀頁協定的上限）。</summary>
    public const int MaxCalendars = 50;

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
            Calendar = Calendar(invite, context),
            Commands = Commands(invite, context),
        };
    }

    /// <summary>
    /// 與行事曆有關的按鈕：可以回覆的邀請（我是與會者）提供「提議新時間」；主辦人收到的提議而且行事曆中有那個事件時提供「接受提議」與「拒絕提議」；
    /// 取消的邀請而且行事曆中有我的副本時提供「從行事曆移除」。
    /// </summary>
    private List<ReadingInviteCommand> Commands(MessageInvite invite, ReadingInviteContext context)
    {
        List<ReadingInviteCommand> commands = [];
        CalendarInvite item = invite.Invite;
        if (context.CanProposeNewTime && item.Method == InviteMethod.Request && invite.ReplyTarget is { IsAttendee: true })
        {
            commands.Add(new ReadingInviteCommand(ReadingInviteAction.ProposeNewTime, _text["CommandProposeNewTime"]));
        }

        if (context.CanActOnCalendar && item.Method == InviteMethod.Counter && invite.OrganizerIsMe && invite.Calendar?.Copy is not null)
        {
            commands.Add(new ReadingInviteCommand(ReadingInviteAction.AcceptProposal, _text["CommandAcceptProposal"]));
            commands.Add(new ReadingInviteCommand(ReadingInviteAction.DeclineProposal, _text["CommandDeclineProposal"]));
        }

        if (context.CanActOnCalendar && item.Method == InviteMethod.Cancel && !invite.OrganizerIsMe && invite.Calendar?.Copy is not null)
        {
            commands.Add(new ReadingInviteCommand(ReadingInviteAction.RemoveFromCalendar, _text["CommandRemoveFromCalendar"]));
        }

        return commands;
    }

    /// <summary>提議新時間的對話框的預設值：事件的標題與邀請的時間。</summary>
    public static Calendar.Editing.CalendarProposalRequest ProposalRequest(CalendarInvite invite)
    {
        ArgumentNullException.ThrowIfNull(invite);
        InviteTime time = invite.Time;
        return time.IsAllDay
            ? new(invite.Summary, CalendarTime.OnDate(DateOnly.FromDateTime(time.Start.DateTime)), CalendarTime.OnDate(DateOnly.FromDateTime(time.End.DateTime)))
            : new(invite.Summary, CalendarTime.At(time.Start), CalendarTime.At(time.End));
    }

    /// <summary>
    /// 回覆時要加入的行事曆：卡片上選擇的，否則是預設的，都必須在卡片列出的行事曆中；都不在時是列出的第一個。
    /// 沒有可加入的行事曆時為 <see langword="null"/>。
    /// </summary>
    public static CalendarId? ChosenCalendar(InviteCalendar calendar, CalendarId? chosen)
    {
        List<CalendarId> listed = [.. calendar.Calendars.Take(MaxCalendars).Select(item => item.Id)];
        return chosen is { } id && listed.Contains(id) ? id
            : calendar.DefaultCalendar is { } preset && listed.Contains(preset) ? preset
            : listed.Count > 0 ? listed[0] : null;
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
        InviteMethod.Counter => ReadingInviteMethod.Counter,
        InviteMethod.DeclineCounter => ReadingInviteMethod.DeclineCounter,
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

        // 提議新時間：誰提議改成什麼時間，加上提議的說明；拒絕提議：說明事件維持原來的時間
        if (item.Method == InviteMethod.Counter)
        {
            string who = item.Attendees.Count > 0 ? Clip(NameOf(item.Attendees[0].Person), MaxName) : _text["NoTitle"];
            notes.Add(_text.Format("NoteProposal", who, When(item.Time)));
            if (item.Comment.Trim().Length > 0)
            {
                notes.Add(_text.Format("NoteProposalComment", Clip(item.Comment, MaxText)));
            }
        }
        else if (item.Method == InviteMethod.DeclineCounter)
        {
            notes.Add(_text["NoteDeclineCounter"]);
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

        if (context.CalendarNote is { Length: > 0 } calendarNote)
        {
            notes.Add(Clip(calendarNote, MaxText));
        }

        return notes;
    }

    /// <summary>行事曆的區塊：已在行事曆中、衝突、同時加入行事曆；都沒有時為 <see langword="null"/>，卡片與沒有行事曆時相同。</summary>
    private ReadingInviteCalendar? Calendar(MessageInvite invite, ReadingInviteContext context)
    {
        if (invite.Calendar is not { } calendar)
        {
            return null;
        }

        ReadingInviteCopy? copy = calendar.Copy is { } mine
            ? new ReadingInviteCopy(
                _text.Format("CalendarCopy", Clip(mine.CalendarName, MaxName)),
                mine.HasUnsyncedChange ? _text["CalendarUnsynced"] : null,
                mine.IsOutdated ? _text["CalendarOutdated"] : null,
                context.CanShowInCalendar ? _text["CalendarShow"] : null)
            : null;
        ReadingInviteConflicts? conflicts = calendar.ConflictCount > 0 && calendar.Conflicts.Count > 0
            ? new ReadingInviteConflicts(
                calendar.ConflictCount == 1
                    ? _text["ConflictsOne"]
                    : calendar.ConflictCount > calendar.Conflicts.Count
                        ? _text.Format("ConflictsMore", calendar.ConflictCount, calendar.Conflicts.Count)
                        : _text.Format("ConflictsMany", calendar.ConflictCount),
                [.. calendar.Conflicts.Select(item => new ReadingInviteConflict(
                    item.Summary.Trim().Length > 0 ? Clip(item.Summary, MaxText) : _text["NoTitle"],
                    Range(TimeZoneInfo.ConvertTime(item.StartsAt, time.LocalTimeZone).DateTime, TimeZoneInfo.ConvertTime(item.EndsAt, time.LocalTimeZone).DateTime)))])
            : null;
        ReadingInviteAddition? add = null;
        if (invite.ReplyTarget is not null && calendar.Copy is null && calendar.Calendars.Count > 0 && ChosenCalendar(calendar, context.ChosenCalendar) is { } chosen)
        {
            add = new ReadingInviteAddition(
                _text["AddToCalendar"],
                context.AddToCalendar,
                _text["AddToCalendarChoice"],
                [.. calendar.Calendars.Take(MaxCalendars).Select(item => new ReadingInviteCalendarChoice(
                    item.Id.Value.ToString(CultureInfo.InvariantCulture),
                    item.Name.Trim().Length > 0 ? Clip(item.Name, MaxName) : _text["NoTitle"],
                    item.Id == chosen))]);
        }

        return copy is null && conflicts is null && add is null ? null : new ReadingInviteCalendar { Copy = copy, Conflicts = conflicts, Add = add };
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
