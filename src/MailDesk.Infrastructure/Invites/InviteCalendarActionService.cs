using System.Globalization;
using System.Text;
using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Calendar.Editing;
using MailDesk.Infrastructure.Calendar.Invitations;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Storage;

namespace MailDesk.Infrastructure.Invites;

/// <summary>
/// 提議新時間（來賓：從行事曆的事件或邀請郵件）、接受與拒絕收到的提議（主辦人）、把被取消的事件從行事曆移除（來賓）。
/// 提議與拒絕記錄為要寄的邀請郵件，由寄送服務恰好寄出一次；接受以一般的編輯改時間，更新由那次寫入的邀請寄出；
/// 移除以移除被取消的事件的服務排入。我在行事曆中的副本只有接受與移除會改變。
/// </summary>
public sealed class InviteCalendarActionService : IInviteCalendarActions, ICalendarProposals
{
    private readonly IMessageInvites _invites;
    private readonly IStorageReader _reader;
    private readonly CalendarStore _store;
    private readonly ICalendarEditing _editing;
    private readonly CalendarInvitationSender _outbox;
    private readonly ICalendarCancellations? _cancellations;
    private readonly TimeProvider _time;
    private readonly CultureInfo? _culture;

    /// <param name="invites">郵件中的邀請：卡片的狀態與行事曆檔的原文。</param>
    /// <param name="reader">郵件所在的帳號。</param>
    /// <param name="store">行事曆的資源與我的位址。</param>
    /// <param name="editing">事件的讀取與修改（接受提議、判斷我的角色）。</param>
    /// <param name="outbox">寄送服務：記錄提議與拒絕。</param>
    /// <param name="timeProvider">時間戳記與摘要的本機時區。</param>
    /// <param name="culture">主旨與摘要的語言；沒有時是每次動作時的介面文化。</param>
    /// <param name="cancellations">移除被取消的事件；沒有時卡片不能移除。</param>
    public InviteCalendarActionService(
        IMessageInvites invites,
        IStorageReader reader,
        CalendarStore store,
        ICalendarEditing editing,
        CalendarInvitationSender outbox,
        TimeProvider timeProvider,
        CultureInfo? culture = null,
        ICalendarCancellations? cancellations = null)
    {
        ArgumentNullException.ThrowIfNull(invites);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(editing);
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _invites = invites;
        _reader = reader;
        _store = store;
        _editing = editing;
        _outbox = outbox;
        _cancellations = cancellations;
        _time = timeProvider;
        _culture = culture;
    }

    private ProposalItip Itip => new(new InvitationText(_culture ?? CultureInfo.CurrentUICulture, _time.LocalTimeZone), _time);

    /// <inheritdoc/>
    public async Task<CalendarProposalOutcome> ProposeAsync(CalendarResourceId resource, CalendarTime? occurrence, CalendarProposal proposal, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        StoredResource? stored = await _store.GetResourceAsync(resource, cancellationToken).ConfigureAwait(false);
        if (stored?.Display is not { } text
            || await _store.GetCalendarAsync(stored.Calendar, cancellationToken).ConfigureAwait(false) is not { } calendar
            || await _editing.LoadAsync(resource, occurrence, cancellationToken).ConfigureAwait(false) is not { } target)
        {
            return CalendarProposalOutcome.EventNotFound;
        }

        if (target.Role != CalendarEventRole.Guest)
        {
            return CalendarProposalOutcome.NotAllowed;
        }

        IReadOnlyList<string> mine = await _store.GetMyAddressesAsync(calendar.Account, cancellationToken).ConfigureAwait(false);
        return await RecordAsync(calendar.Account, () => Itip.Counter(text, target.Uid, target.IsRecurring ? target.Occurrence : null, mine, proposal), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<CalendarProposalOutcome> ProposeAsync(MessageId message, CalendarProposal proposal, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        if (await LoadAsync(message, cancellationToken).ConfigureAwait(false) is not { } loaded)
        {
            return CalendarProposalOutcome.EventNotFound;
        }

        if (loaded.Invite.Invite is not { Method: InviteMethod.Request, IsCancelled: false } || loaded.Invite.OrganizerIsMe)
        {
            return CalendarProposalOutcome.NotAllowed;
        }

        IReadOnlyList<string> mine = await _store.GetMyAddressesAsync(loaded.Account, cancellationToken).ConfigureAwait(false);
        return await RecordAsync(loaded.Account, () => Itip.Counter(loaded.Text, loaded.Invite.Invite.Uid, null, mine, proposal), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<CalendarEventEditResult?> AcceptProposalAsync(MessageId message, CancellationToken cancellationToken = default)
    {
        if (await LoadAsync(message, cancellationToken).ConfigureAwait(false) is not { } loaded
            || loaded.Invite is not { Invite.Method: InviteMethod.Counter, OrganizerIsMe: true, Calendar.Copy: { } copy })
        {
            return null;
        }

        if (Proposed(loaded) is not { } proposed)
        {
            return new CalendarEventEditResult(CalendarEditOutcome.EventNotFound);
        }

        EditableCalendarEvent? target = await _editing.LoadAsync(copy.Resource, proposed.Occurrence, cancellationToken).ConfigureAwait(false);
        if (target is null)
        {
            return new CalendarEventEditResult(CalendarEditOutcome.EventNotFound);
        }

        if (target.Role != CalendarEventRole.Organizer)
        {
            return new CalendarEventEditResult(CalendarEditOutcome.NotAllowed);
        }

        CalendarEventFields changed = target.Fields with
        {
            Start = proposed.Start,
            End = proposed.End,
            TimeZone = proposed.Start.Kind == CalendarTimeKind.Date ? null : target.Fields.TimeZone,
        };
        CalendarEditScope scope = proposed.Occurrence is not null && target.IsRecurring ? CalendarEditScope.ThisOccurrence : CalendarEditScope.AllOccurrences;
        return await _editing.UpdateAsync(new CalendarUpdateRequest(target.Resource, target.Occurrence, scope, target.Fields, changed), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<CalendarProposalOutcome> DeclineProposalAsync(MessageId message, CancellationToken cancellationToken = default)
    {
        if (await LoadAsync(message, cancellationToken).ConfigureAwait(false) is not { } loaded)
        {
            return CalendarProposalOutcome.EventNotFound;
        }

        if (loaded.Invite is not { Invite.Method: InviteMethod.Counter, OrganizerIsMe: true })
        {
            return CalendarProposalOutcome.NotAllowed;
        }

        IReadOnlyList<string> mine = await _store.GetMyAddressesAsync(loaded.Account, cancellationToken).ConfigureAwait(false);
        return await RecordAsync(loaded.Account, () => Itip.DeclineCounter(loaded.Text, mine), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<CalendarEventEditResult?> RemoveCancelledAsync(MessageId message, CancellationToken cancellationToken = default)
    {
        if (_cancellations is null
            || await LoadAsync(message, cancellationToken).ConfigureAwait(false) is not { } loaded
            || loaded.Invite is not { Invite.Method: InviteMethod.Cancel, OrganizerIsMe: false, Calendar.Copy: { } copy })
        {
            return null;
        }

        CalendarTime? occurrence = null;
        if (loaded.Invite.Invite.IsSingleOccurrence)
        {
            if (Proposed(loaded)?.Occurrence is not { } cancelled)
            {
                return new CalendarEventEditResult(CalendarEditOutcome.EventNotFound);
            }

            occurrence = cancelled;
        }

        return await _cancellations.RemoveCancelledAsync(copy.Resource, occurrence, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>記錄要寄的邀請郵件；組成失敗時傳回原因。</summary>
    private async Task<CalendarProposalOutcome> RecordAsync(
        AccountId account,
        Func<(CalendarInvitationPlan? Plan, CalendarProposalOutcome Outcome)> build,
        CancellationToken cancellationToken)
    {
        (CalendarInvitationPlan? plan, CalendarProposalOutcome outcome) = Build(build);
        if (plan is null)
        {
            return outcome;
        }

        return await _outbox.RecordAsync(account, plan, cancellationToken).ConfigureAwait(false) is null
            ? CalendarProposalOutcome.NoRecipient
            : CalendarProposalOutcome.Queued;
    }

    private static (CalendarInvitationPlan? Plan, CalendarProposalOutcome Outcome) Build(Func<(CalendarInvitationPlan? Plan, CalendarProposalOutcome Outcome)> build)
    {
        try
        {
            return build();
        }
        catch (FormatException)
        {
            // 原文的值無法讀取
            return (null, CalendarProposalOutcome.EventNotFound);
        }
    }

    /// <summary>郵件中的事件的時間與 <c>RECURRENCE-ID</c>（提議的時間，或被取消的那一次）；無法解讀時為 <see langword="null"/>。</summary>
    private (CalendarTime Start, CalendarTime End, CalendarTime? Occurrence)? Proposed(Loaded loaded)
    {
        var context = new CalendarEditContext([], null, _time.GetUtcNow(), CalendarWritable: true);
        try
        {
            if (EditableResource.Load(loaded.Text, loaded.Invite.Invite.Uid, context).Resource is not { } resource)
            {
                return null;
            }

            EventComponent main = resource.Master ?? resource.Exceptions[0];
            ComponentTimes times = resource.Times[main.Block];
            return (times.Start, times.End, times.RecurrenceId);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private async Task<Loaded?> LoadAsync(MessageId message, CancellationToken cancellationToken)
    {
        if (await _invites.GetAsync(message, cancellationToken).ConfigureAwait(false) is not { } invite)
        {
            return null;
        }

        long? account = await _reader.ReadAsync(
            (connection, transaction) => connection.ExecuteScalar<long?>("SELECT account_id FROM message WHERE id = @id", new { id = message.Value }, transaction),
            cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        if (account is not { } owner || !await _invites.ExportAsync(message, buffer, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        string text = Encoding.UTF8.GetString(buffer.ToArray()).TrimStart('﻿');
        return new Loaded(invite, new AccountId(owner), text);
    }

    private sealed record Loaded(MessageInvite Invite, AccountId Account, string Text);
}
