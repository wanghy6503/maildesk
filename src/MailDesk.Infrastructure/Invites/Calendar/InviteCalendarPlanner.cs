using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Calendar;
using MailDesk.Infrastructure.Calendar.Expansion;
using Microsoft.Extensions.Logging;
using NodaTime;
using NodaTime.TimeZones;

namespace MailDesk.Infrastructure.Invites.Calendar;

/// <summary>
/// 邀請卡片的行事曆部分：判斷我的副本、邀請的時段與時間衝突、可以加入的行事曆與預設的選擇，
/// 並在回覆之後決定新增哪一種寫入的意圖（有副本時寫回回覆狀態，否則依使用者的選擇加入行事曆）。
/// 只在帳號開啟了行事曆同步時作用；寫入只新增意圖，由行事曆的同步送出。
/// </summary>
/// <remarks>
/// <para>
/// 每個帳號上次加入時選擇的行事曆記在設定的 <see cref="SettingsSection"/> 區段（行事曆在本機的識別碼），之後卡片以它為預設；
/// 那個行事曆已不可寫入時改用排列第一個可寫入的。
/// </para>
/// <para>日誌只記錄郵件的識別碼與寫入的結果，不記錄邀請的內容、標題與位址。</para>
/// </remarks>
public sealed partial class InviteCalendarPlanner : IDisposable
{
    /// <summary>每個帳號上次選擇的行事曆所在的設定區段。</summary>
    public const string SettingsSection = "inviteCalendars";

    /// <summary>只針對某一次的邀請：在解析的開始前後這個範圍內找那一次發生。</summary>
    private static readonly TimeSpan SingleOccurrenceMargin = TimeSpan.FromDays(1);

    private readonly ICalendarSync _sync;
    private readonly ICalendarWrites _writes;
    private readonly ICalendarOccurrenceQuery _occurrences;
    private readonly ISettingsStore _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<InviteCalendarPlanner> _logger;

    /// <param name="sync">帳號是否開啟了行事曆同步。</param>
    /// <param name="writes">我的副本、可寫入的行事曆與新增意圖。</param>
    /// <param name="occurrences">衝突的查詢。</param>
    /// <param name="settings">每個帳號上次選擇的行事曆。</param>
    /// <param name="timeProvider">現在的時間（已經過去的時段不檢查衝突）與本機時區（展開邀請的時段）。</param>
    /// <param name="logger">日誌。</param>
    public InviteCalendarPlanner(
        ICalendarSync sync,
        ICalendarWrites writes,
        ICalendarOccurrenceQuery occurrences,
        ISettingsStore settings,
        TimeProvider timeProvider,
        ILogger<InviteCalendarPlanner> logger)
    {
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentNullException.ThrowIfNull(writes);
        ArgumentNullException.ThrowIfNull(occurrences);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _sync = sync;
        _writes = writes;
        _occurrences = occurrences;
        _settings = settings;
        _time = timeProvider;
        _logger = logger;
        _writes.Changed += OnChanged;
        _occurrences.Changed += OnChanged;
    }

    /// <summary>行事曆的內容或待送出的寫入改變時引發；可能在任何執行緒上引發。</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// 邀請與帳號的行事曆的關係；帳號沒有開啟行事曆同步時為 <see langword="null"/>。
    /// </summary>
    /// <param name="account">邀請所在的帳號。</param>
    /// <param name="invitation">邀請的行事曆檔原文。</param>
    /// <param name="invite">卡片的邀請（方法、我的答案、能不能回覆）。</param>
    /// <param name="myAddresses">帳號的所有身分的位址（展開時找出我的回覆狀態）。</param>
    /// <param name="cancellationToken">取消。</param>
    public async Task<InviteCalendar?> DescribeAsync(
        AccountId account,
        string invitation,
        MessageInvite invite,
        IReadOnlyList<string> myAddresses,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        ArgumentNullException.ThrowIfNull(invite);
        ArgumentNullException.ThrowIfNull(myAddresses);
        if (!await _sync.IsEnabledAsync(account, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        CalendarCopy? copy = await _writes.FindMyCopyAsync(account, invitation, cancellationToken).ConfigureAwait(false);
        DateTimeOffset now = _time.GetUtcNow();
        InviteOccurrence? occurrence = Occurrence(account, invitation, invite.Invite, myAddresses, now, cancellationToken);
        IReadOnlyList<CalendarOccurrence> conflicts = [];
        if (ChecksConflicts(invite, occurrence, now))
        {
            conflicts = await _occurrences.FindConflictsAsync(
                new CalendarWindow(occurrence!.StartsAt, occurrence.EndsAt),
                new CalendarConflictCriteria(invite.Invite.Uid),
                cancellationToken).ConfigureAwait(false);
        }

        IReadOnlyList<CalendarInfo> calendars = copy is null && invite.ReplyTarget is not null
            ? await _writes.GetWritableCalendarsAsync(account, cancellationToken).ConfigureAwait(false)
            : [];
        return new InviteCalendar
        {
            Copy = copy,
            Occurrence = occurrence,
            Conflicts = [.. conflicts.Take(InviteCalendar.ListedConflicts)],
            ConflictCount = conflicts.Count,
            Calendars = calendars,
            DefaultCalendar = DefaultOf(account, calendars),
        };
    }

    /// <summary>
    /// 回覆寄出之後對行事曆的寫入：有我的副本時寫回我的回覆狀態（任何答案）；沒有副本時，答案不是拒絕而且要求加入時加入那個行事曆，
    /// 成功排入後記住這個帳號的選擇。帳號沒有開啟行事曆同步，或沒有副本也不加入時為 <see langword="null"/>。
    /// </summary>
    public async Task<CalendarWriteResult?> RecordAnswerAsync(
        AccountId account,
        string invitation,
        MessageId message,
        InviteAnswer answer,
        CalendarId? addTo,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        if (!await _sync.IsEnabledAsync(account, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        CalendarWriteResult? result;
        if (await _writes.FindMyCopyAsync(account, invitation, cancellationToken).ConfigureAwait(false) is not null)
        {
            result = await _writes.WriteBackAnswerAsync(new CalendarAnswerRequest(account, invitation, answer, message), cancellationToken).ConfigureAwait(false);
        }
        else if (addTo is { } calendar && answer != InviteAnswer.Declined)
        {
            result = await AddAsync(account, invitation, message, answer, calendar, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            return null;
        }

        LogWritten(message.Value, result.Outcome);
        return result;
    }

    /// <summary>
    /// 不回覆、只把邀請加入預設的行事曆（上次選擇的或第一個可寫入的），以 <paramref name="answer"/> 設定我的回覆狀態。
    /// 帳號沒有開啟行事曆同步、沒有答案或答案是拒絕、沒有可寫入的行事曆時為 <see langword="null"/>。
    /// </summary>
    public async Task<CalendarWriteResult?> AddToDefaultAsync(
        AccountId account,
        string invitation,
        MessageId message,
        InviteAnswer? answer,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        if (answer is not { } chosen || chosen == InviteAnswer.Declined
            || !await _sync.IsEnabledAsync(account, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        IReadOnlyList<CalendarInfo> calendars = await _writes.GetWritableCalendarsAsync(account, cancellationToken).ConfigureAwait(false);
        if (DefaultOf(account, calendars) is not { } calendar)
        {
            return null;
        }

        CalendarWriteResult result = await AddAsync(account, invitation, message, chosen, calendar, cancellationToken).ConfigureAwait(false);
        LogWritten(message.Value, result.Outcome);
        return result;
    }

    public void Dispose()
    {
        _writes.Changed -= OnChanged;
        _occurrences.Changed -= OnChanged;
    }

    /// <summary>
    /// 衝突只在方法是邀請或更新、事件沒有取消、我的答案還不是接受或拒絕時檢查；時段必須還沒有過去、有長度，而且不是全天
    /// （全天的事件在行事曆中也不算衝突，兩邊一致）。
    /// </summary>
    private static bool ChecksConflicts(MessageInvite invite, InviteOccurrence? occurrence, DateTimeOffset now) =>
        invite.Invite is { Method: InviteMethod.Request, IsCancelled: false }
        && invite.Answer is not (InviteAnswer.Accepted or InviteAnswer.Declined)
        && occurrence is { IsAllDay: false } slot
        && slot.EndsAt > now
        && slot.EndsAt > slot.StartsAt;

    private static InviteOccurrence Of(CalendarOccurrence occurrence) =>
        new(occurrence.RecurrenceId, occurrence.StartsAt, occurrence.EndsAt, occurrence.IsAllDay);

    /// <summary>
    /// 邀請的時段：只針對某一次的邀請是解析的開始附近的那一次；其他是現在起的下一次發生（不重複的事件是事件本身，可能已經過去）。
    /// </summary>
    private InviteOccurrence? Occurrence(
        AccountId account,
        string invitation,
        CalendarInvite invite,
        IReadOnlyList<string> myAddresses,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(_time.LocalTimeZone);
        var resource = new CalendarResourceSnapshot(default, default, account, string.Empty, invitation, myAddresses, HasUnsyncedChange: false);
        if (!invite.IsSingleOccurrence)
        {
            return CalendarResourceExpander.Upcoming(resource, now, zone, cancellationToken) is { } next ? Of(next) : null;
        }

        // 全天的事件解析的開始是那一天的 UTC 午夜，展開的是本機的午夜：取最接近的那一次
        var window = new CalendarWindow(invite.Time.Start - SingleOccurrenceMargin, invite.Time.End + SingleOccurrenceMargin);
        CalendarOccurrence? nearest = CalendarResourceExpander.Expand(resource, window, zone, cancellationToken).Occurrences
            .OrderBy(item => (item.StartsAt - invite.Time.Start).Duration())
            .FirstOrDefault();
        return nearest is null ? null : Of(nearest);
    }

    private async Task<CalendarWriteResult> AddAsync(
        AccountId account,
        string invitation,
        MessageId message,
        InviteAnswer answer,
        CalendarId calendar,
        CancellationToken cancellationToken)
    {
        CalendarWriteResult result = await _writes.AddToCalendarAsync(new CalendarAddRequest(account, calendar, invitation, answer, message), cancellationToken).ConfigureAwait(false);
        if (result.Outcome == CalendarWriteOutcome.Queued)
        {
            Remember(account, calendar);
        }

        return result;
    }

    /// <summary>上次選擇的行事曆仍在可加入的清單中時是它，否則是清單的第一個；清單是空的時為 <see langword="null"/>。</summary>
    private CalendarId? DefaultOf(AccountId account, IReadOnlyList<CalendarInfo> calendars)
    {
        if (calendars.Count == 0)
        {
            return null;
        }

        InviteCalendarChoices choices = _settings.Read<InviteCalendarChoices?>(SettingsSection, null) ?? new InviteCalendarChoices();
        return choices.Accounts.TryGetValue(Key(account), out long remembered) && calendars.Any(calendar => calendar.Id.Value == remembered)
            ? new CalendarId(remembered)
            : calendars[0].Id;
    }

    private void Remember(AccountId account, CalendarId calendar)
    {
        try
        {
            InviteCalendarChoices current = _settings.Read<InviteCalendarChoices?>(SettingsSection, null) ?? new InviteCalendarChoices();
            var accounts = new Dictionary<string, long>(current.Accounts, StringComparer.Ordinal) { [Key(account)] = calendar.Value };
            _settings.Write(SettingsSection, new InviteCalendarChoices { Accounts = accounts });
        }
#pragma warning disable CA1031 // 記不住選擇只影響下一次的預設，不影響已排入的寫入
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogChoiceNotSaved(exception);
        }
    }

    private static string Key(AccountId account) => account.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private void OnChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);

    [LoggerMessage(Level = LogLevel.Information, Message = "The calendar write after the invite reply for message {MessageId} ended with {Outcome}")]
    private partial void LogWritten(long messageId, CalendarWriteOutcome outcome);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The calendar chosen for invites could not be saved")]
    private partial void LogChoiceNotSaved(Exception exception);
}

/// <summary>每個帳號上次加入邀請時選擇的行事曆（設定的區段）。</summary>
public sealed class InviteCalendarChoices
{
    /// <summary>帳號的識別碼（十進位文字）對應行事曆在本機的識別碼。</summary>
    public Dictionary<string, long> Accounts { get; init; } = new(StringComparer.Ordinal);
}
