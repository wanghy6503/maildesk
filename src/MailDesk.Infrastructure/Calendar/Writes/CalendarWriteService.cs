using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Calendar.Editing;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Calendar.Sync;
using MailDesk.Infrastructure.Dav;

namespace MailDesk.Infrastructure.Calendar.Writes;

/// <summary>
/// <see cref="ICalendarWrites"/> 的實作：檢查之後在一個交易中更新本機的顯示並新增意圖，再叫醒帳號的同步送出。
/// 只寫入擁有者是自己、可寫入的行事曆；內容無法安全地修改時不寫入，意圖直接列入需要處理。
/// </summary>
public sealed class CalendarWriteService : ICalendarWrites, IDisposable
{
    private readonly CalendarStore _store;
    private readonly ICalendarDirectory _directory;
    private readonly ICalendarSyncTrigger? _trigger;

    public CalendarWriteService(CalendarStore store, ICalendarDirectory directory, ICalendarSyncTrigger? trigger = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(directory);
        _store = store;
        _directory = directory;
        _trigger = trigger;
        _store.ChangesChanged += OnChangesChanged;
    }

    public event EventHandler? Changed;

    public async Task<CalendarCopy?> FindMyCopyAsync(AccountId account, string invitation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        IReadOnlyList<string> addresses = await _store.GetMyAddressesAsync(account, cancellationToken).ConfigureAwait(false);
        if (Invited(invitation, addresses) is not { } invited)
        {
            return null;
        }

        if (await ChooseCopyAsync(account, invited.Uid, cancellationToken).ConfigureAwait(false) is not { } copy)
        {
            return null;
        }

        return new CalendarCopy(
            copy.Resource,
            copy.Calendar.Id,
            copy.Calendar.Name,
            CalendarCopyFreshness.IsOutdated(copy.Text, invitation, addresses),
            copy.HasUnsyncedChange);
    }

    public async Task<IReadOnlyList<CalendarInfo>> GetWritableCalendarsAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<CalendarInfo> all = await _directory.GetCalendarsAsync(cancellationToken).ConfigureAwait(false);
        return [.. all.Where(calendar => calendar.Account == account && calendar.Ownership == CalendarOwnership.Mine && !calendar.IsReadOnly)];
    }

    public async Task<CalendarWriteResult> AddToCalendarAsync(CalendarAddRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if ((await _store.GetSettingsAsync(request.Account, cancellationToken).ConfigureAwait(false))?.Enabled != true)
        {
            return new CalendarWriteResult(CalendarWriteOutcome.NotSyncing);
        }

        StoredCalendar? calendar = await _store.GetCalendarAsync(request.Calendar, cancellationToken).ConfigureAwait(false);
        if (calendar is null || calendar.Account != request.Account || !calendar.AcceptsWrites)
        {
            return new CalendarWriteResult(CalendarWriteOutcome.CalendarNotWritable);
        }

        IReadOnlyList<string> addresses = await _store.GetMyAddressesAsync(request.Account, cancellationToken).ConfigureAwait(false);
        if (Invited(request.Invitation, addresses) is not { } invited)
        {
            return new CalendarWriteResult(CalendarWriteOutcome.InvitationUnreadable);
        }

        IReadOnlyList<StoredCopy> copies = await _store.FindCopiesAsync(request.Account, invited.Uid, cancellationToken).ConfigureAwait(false);
        if (copies.Any(copy => copy.Calendar.Id == calendar.Id))
        {
            return new CalendarWriteResult(CalendarWriteOutcome.AlreadyInCalendar);
        }

        string resourceName = DavResourceNames.Create(DavServiceKind.CalDav);
        CalendarIntentPayload payload = Payload(request.Invitation, request.Answer, invited, request.SourceMessage, resourceName);
        CalendarEditResult edit = CalendarIntentEdits.Add(request.Invitation, addresses, request.Answer);
        switch (edit.Status)
        {
            case CalendarEditStatus.Edited:
                (CalendarChangeId change, CalendarResourceId resource) = await _store.QueueAddAsync(calendar, resourceName, edit.Text!, payload, cancellationToken).ConfigureAwait(false);
                _trigger?.ChangesQueued(request.Account);
                return new CalendarWriteResult(CalendarWriteOutcome.Queued, change, resource);
            case CalendarEditStatus.NotAnAttendee:
                return new CalendarWriteResult(CalendarWriteOutcome.NotAnAttendee);
            default:
                CalendarChangeId problem = await _store.RecordProblemAsync(
                    request.Account, calendar.Id, null, CalendarIntentKinds.Add, payload, CalendarAttentionReason.UnsafeContent, cancellationToken).ConfigureAwait(false);
                return new CalendarWriteResult(CalendarWriteOutcome.UnsafeContent, problem);
        }
    }

    public async Task<CalendarWriteResult> WriteBackAnswerAsync(CalendarAnswerRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if ((await _store.GetSettingsAsync(request.Account, cancellationToken).ConfigureAwait(false))?.Enabled != true)
        {
            return new CalendarWriteResult(CalendarWriteOutcome.NotSyncing);
        }

        IReadOnlyList<string> addresses = await _store.GetMyAddressesAsync(request.Account, cancellationToken).ConfigureAwait(false);
        if (Invited(request.Invitation, addresses) is not { } invited)
        {
            return new CalendarWriteResult(CalendarWriteOutcome.InvitationUnreadable);
        }

        // 主辦人是自己時不寫回答案（那是主辦人的版本，不是來賓的回覆）
        if (invited.Components.Select(component => component.Organizer?.Address).FirstOrDefault(address => !string.IsNullOrEmpty(address)) is { } organizer
            && addresses.Contains(organizer, StringComparer.OrdinalIgnoreCase))
        {
            return new CalendarWriteResult(CalendarWriteOutcome.OrganizerIsMe);
        }

        if (await ChooseCopyAsync(request.Account, invited.Uid, cancellationToken).ConfigureAwait(false) is not { } copy)
        {
            return new CalendarWriteResult(CalendarWriteOutcome.NoCopy);
        }

        // 擁有者不明或唯讀的副本不寫入
        if (!copy.Calendar.AcceptsWrites)
        {
            return new CalendarWriteResult(CalendarWriteOutcome.CalendarNotWritable);
        }

        CalendarIntentPayload payload = Payload(request.Invitation, request.Answer, invited, request.SourceMessage, null);
        CalendarEditResult edit = CalendarIntentEdits.Answer(copy.Text, request.Invitation, addresses, request.Answer);
        switch (edit.Status)
        {
            case CalendarEditStatus.Edited:
                CalendarChangeId? change = await _store.QueueAnswerAsync(copy, payload, cancellationToken).ConfigureAwait(false);
                if (change is null)
                {
                    return new CalendarWriteResult(CalendarWriteOutcome.NoCopy);
                }

                _trigger?.ChangesQueued(request.Account);
                return new CalendarWriteResult(CalendarWriteOutcome.Queued, change, copy.Resource);
            case CalendarEditStatus.NotAnAttendee:
                return new CalendarWriteResult(CalendarWriteOutcome.NotAnAttendee);
            default:
                CalendarChangeId problem = await _store.RecordProblemAsync(
                    request.Account, copy.Calendar.Id, copy.Resource, CalendarIntentKinds.Answer, payload, CalendarAttentionReason.UnsafeContent, cancellationToken).ConfigureAwait(false);
                return new CalendarWriteResult(CalendarWriteOutcome.UnsafeContent, problem, copy.Resource);
        }
    }

    public Task<bool> HasUnsyncedChangesAsync(CalendarResourceId resource, CancellationToken cancellationToken = default) =>
        _store.HasUnsyncedAsync(resource, cancellationToken);

    public async Task<IReadOnlyList<CalendarWriteProblem>> GetProblemsAsync(CancellationToken cancellationToken = default)
    {
        var problems = new List<CalendarWriteProblem>();
        foreach (StoredProblem problem in await _store.GetProblemsAsync(cancellationToken).ConfigureAwait(false))
        {
            StoredChange change = problem.Change;
            bool editing = CalendarIntentKinds.IsEditing(change.Kind);
            CalendarIntentPayload? payload = editing ? null : TryPayload(change.Payload);
            problems.Add(new CalendarWriteProblem(
                new CalendarChangeId(change.Id),
                change.Account,
                KindOf(change.Kind),
                Reason(problem.Reason),
                editing ? CalendarEditIntents.SummaryOf(change.Kind, change.Payload) : payload?.Summary ?? string.Empty,
                problem.At,
                payload?.Message is { } message ? new MessageId(message) : null)
            {
                ServerDetail = problem.Reason == CalendarAttentionReason.Rejected ? problem.Detail : null,
                DivergedFields = [.. (problem.DivergedFields ?? []).Select(Field)],
            });
        }

        return problems;
    }

    public async Task RetryAsync(CalendarChangeId change, CancellationToken cancellationToken = default)
    {
        StoredChange? stored = await _store.GetChangeAsync(change, cancellationToken).ConfigureAwait(false);
        await _store.RetryAsync(change, cancellationToken).ConfigureAwait(false);
        if (stored is not null)
        {
            _trigger?.ChangesQueued(stored.Account);
        }
    }

    public Task DiscardAsync(CalendarChangeId change, CancellationToken cancellationToken = default) =>
        _store.DiscardAsync(change, cancellationToken);

    public void Dispose() => _store.ChangesChanged -= OnChangesChanged;

    /// <summary>
    /// 帳號中我的副本：擁有者是自己的行事曆中相同 <c>UID</c> 的資源，優先取可寫入的第一份。
    /// 擁有者不明或他人的副本不是我的副本。
    /// </summary>
    private async Task<StoredCopy?> ChooseCopyAsync(AccountId account, string uid, CancellationToken cancellationToken)
    {
        IReadOnlyList<StoredCopy> copies = await _store.FindCopiesAsync(account, uid, cancellationToken).ConfigureAwait(false);
        List<StoredCopy> mine = [.. copies.Where(copy => copy.Calendar.Ownership == CalendarOwnership.Mine)];
        return mine.FirstOrDefault(copy => copy.Calendar.AcceptsWrites) ?? mine.FirstOrDefault();
    }

    /// <summary>邀請代表的那一組事件（第一個 <c>UID</c>）；無法解讀時為 <see langword="null"/>。</summary>
    private static CalendarEventGroup? Invited(string invitation, IReadOnlyList<string> addresses) =>
        CalendarResourceParser.Parse(invitation, addresses) is { Status: CalendarResourceStatus.Readable, Groups: [var first, ..] } ? first : null;

    private static CalendarIntentPayload Payload(string invitation, Core.Invites.InviteAnswer answer, CalendarEventGroup invited, MessageId? message, string? resourceName) =>
        new(
            invitation,
            answer,
            invited.Uid,
            (invited.Components.FirstOrDefault(component => component.RecurrenceId is null) ?? invited.Components[0]).Summary,
            message?.Value,
            resourceName);

    private static CalendarIntentPayload? TryPayload(string json)
    {
        try
        {
            return CalendarIntentPayload.Parse(json);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static CalendarWriteProblemReason Reason(CalendarAttentionReason reason) => reason switch
    {
        CalendarAttentionReason.UnsafeContent => CalendarWriteProblemReason.UnsafeContent,
        CalendarAttentionReason.NotAttendee => CalendarWriteProblemReason.NotAnAttendee,
        CalendarAttentionReason.DifferentEvent => CalendarWriteProblemReason.DifferentEvent,
        CalendarAttentionReason.NotWritable => CalendarWriteProblemReason.NotWritable,
        CalendarAttentionReason.CopyDeleted => CalendarWriteProblemReason.CopyDeleted,
        CalendarAttentionReason.CalendarDeleted => CalendarWriteProblemReason.CalendarDeleted,
        CalendarAttentionReason.Rejected => CalendarWriteProblemReason.Rejected,
        CalendarAttentionReason.Diverged => CalendarWriteProblemReason.Diverged,
        _ => CalendarWriteProblemReason.RepeatedConflicts,
    };

    /// <summary>意圖的種類對應寫入的種類（以種類明確分派，不由內容推斷）。</summary>
    internal static CalendarWriteKind KindOf(string kind) => kind switch
    {
        CalendarIntentKinds.Add => CalendarWriteKind.AddToCalendar,
        CalendarIntentKinds.Create => CalendarWriteKind.Create,
        CalendarIntentKinds.Edit => CalendarWriteKind.Edit,
        // 移除被取消的事件是刪除我的副本或其中的一次
        CalendarIntentKinds.Delete or CalendarIntentKinds.Cancel => CalendarWriteKind.Delete,
        CalendarIntentKinds.Split => CalendarWriteKind.Split,
        CalendarIntentKinds.Restore => CalendarWriteKind.Restore,
        _ => CalendarWriteKind.WriteBackAnswer,
    };

    /// <summary>引擎的欄位對應契約的欄位。</summary>
    internal static CalendarEditableField Field(CalendarFieldKind field) => field switch
    {
        CalendarFieldKind.Summary => CalendarEditableField.Summary,
        CalendarFieldKind.Location => CalendarEditableField.Location,
        CalendarFieldKind.Description => CalendarEditableField.Description,
        CalendarFieldKind.Time => CalendarEditableField.Time,
        CalendarFieldKind.Transparency => CalendarEditableField.Transparency,
        CalendarFieldKind.Guests => CalendarEditableField.Guests,
        CalendarFieldKind.Alarms => CalendarEditableField.Alarms,
        CalendarFieldKind.Recurrence => CalendarEditableField.Recurrence,
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
    };

    private void OnChangesChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);
}
