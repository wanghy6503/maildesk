using System.Security.Cryptography;
using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Calendar.Editing;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Calendar.Sync;
using MailDesk.Infrastructure.Dav;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Calendar.Writes;

/// <summary>上次成功建立事件的行事曆（設定的區段）。</summary>
public sealed class CalendarEditingChoices
{
    /// <summary>行事曆在本機的識別碼；沒有時為 <see langword="null"/>。</summary>
    public long? DefaultCalendar { get; init; }
}

/// <summary>
/// 事件的建立、修改與刪除（<see cref="ICalendarEditing"/>）與行事曆的復原與重做（<see cref="ICalendarUndo"/>）：
/// 檢查同步是否開啟、行事曆是否可寫入、角色與範圍，在本機顯示的內容上先以引擎判斷（本機的顯示已不是看到的值時是事件不存在），
/// 再在一個交易中更新本機的顯示並新增意圖、叫醒帳號的同步送出；成功排入時加入復原堆疊。
/// </summary>
/// <remarks>
/// <para>
/// 修改以引擎在本機顯示的內容上讀出的系列開始一併記在意圖中（以所有的發生移動重複事件的某一次時，重新套用不會再移動一次）；
/// 這一次及之後的目標是系列的第一次時以所有的發生處理。新事件的 <c>UID</c> 與資源的名稱以亂數產生。
/// </para>
/// <para>
/// 復原堆疊在記憶體中、只屬於行事曆，最多 50 個項目，重新啟動後是空的；新的動作清空重做。每個項目記下每個受影響的資源在動作之前與之後
/// 顯示的內容，復原與重做以復原的意圖寫回（伺服器的內容已被其他地方修改時不覆寫，列入需要處理）；動作的寫入在伺服器上確認後，
/// 快照改為伺服器確認的內容，伺服器改寫內容時復原仍然對得上。日誌只記錄識別碼與結果。可以從任何執行緒呼叫。
/// </para>
/// </remarks>
public sealed partial class CalendarEditingService : ICalendarEditing, ICalendarUndo, IDisposable
{
    /// <summary>上次成功建立事件的行事曆記在設定的這個區段。</summary>
    public const string SettingsSection = "calendarEditing";

    /// <summary>復原堆疊的項目上限。</summary>
    public const int UndoLimit = 50;

    private readonly CalendarStore _store;
    private readonly ICalendarDirectory _directory;
    private readonly ISettingsStore _settings;
    private readonly ICalendarSyncTrigger? _trigger;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly CalendarUndoHistory _history = new(UndoLimit);

    public CalendarEditingService(
        CalendarStore store,
        ICalendarDirectory directory,
        ISettingsStore settings,
        TimeProvider time,
        ILogger<CalendarEditingService> logger,
        ICalendarSyncTrigger? trigger = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _store = store;
        _directory = directory;
        _settings = settings;
        _time = time;
        _logger = logger;
        _trigger = trigger;
        _store.WriteConfirmed += OnWriteConfirmed;
    }

    public event EventHandler? Changed;

    public bool CanUndo => _history.CanUndo;

    public bool CanRedo => _history.CanRedo;

    public async Task<EditableCalendarEvent?> LoadAsync(CalendarResourceId resource, CalendarTime? occurrence, CancellationToken cancellationToken = default)
    {
        CalendarResourceView? view = await _store.GetResourceViewAsync(resource, cancellationToken).ConfigureAwait(false);
        if (view?.Display is not { } text || Read(view, text, occurrence, _time.GetUtcNow()) is not { } snapshot)
        {
            return null;
        }

        return new EditableCalendarEvent
        {
            Resource = resource,
            Calendar = view.Calendar.Id,
            Uid = snapshot.Uid,
            Occurrence = snapshot.Occurrence,
            Role = snapshot.Role,
            IsRecurring = snapshot.IsRecurring,
            IsException = snapshot.IsException,
            IsFirstOccurrence = snapshot.IsFirstOccurrence,
            Fields = snapshot.Fields,
            RecurrenceEditable = snapshot.RecurrenceEditable,
            RecurrenceText = snapshot.RecurrenceText,
            AlarmsEditable = snapshot.AlarmsEditable,
            CanSplit = snapshot.CanSplit,
            CanMoveSeriesDates = snapshot.CanMoveSeriesDates,
            MaxAlarms = view.Context.Editing.MaxAlarms,
            ServerSendsInvitations = view.Calendar.Capabilities.ServerSendsInvitations,
            HasUnsyncedChange = view.HasUnsyncedChange,
        };
    }

    public async Task<IReadOnlyList<CalendarInfo>> GetWritableCalendarsAsync(CancellationToken cancellationToken = default)
    {
        HashSet<AccountId> syncing = [.. await _store.GetEnabledAccountsAsync(cancellationToken).ConfigureAwait(false)];
        IReadOnlyList<CalendarInfo> all = await _directory.GetCalendarsAsync(cancellationToken).ConfigureAwait(false);
        return [.. all.Where(calendar => syncing.Contains(calendar.Account) && calendar.Ownership == CalendarOwnership.Mine && !calendar.IsReadOnly)];
    }

    public async Task<CalendarId?> GetDefaultCalendarAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<CalendarInfo> calendars = await GetWritableCalendarsAsync(cancellationToken).ConfigureAwait(false);
        if (calendars.Count == 0)
        {
            return null;
        }

        long? remembered = (_settings.Read<CalendarEditingChoices?>(SettingsSection, null) ?? new CalendarEditingChoices()).DefaultCalendar;
        return calendars.FirstOrDefault(calendar => calendar.Id.Value == remembered)?.Id ?? calendars[0].Id;
    }

    public async Task<CalendarEventEditResult> CreateAsync(CalendarCreateRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        StoredCalendar? calendar = await _store.GetCalendarAsync(request.Calendar, cancellationToken).ConfigureAwait(false);
        if (calendar is null)
        {
            return new CalendarEventEditResult(CalendarEditOutcome.CalendarNotWritable);
        }

        if ((await _store.GetSettingsAsync(calendar.Account, cancellationToken).ConfigureAwait(false))?.Enabled != true)
        {
            return new CalendarEventEditResult(CalendarEditOutcome.NotSyncing);
        }

        if (!calendar.AcceptsWrites)
        {
            return new CalendarEventEditResult(CalendarEditOutcome.CalendarNotWritable);
        }

        DateTimeOffset now = _time.GetUtcNow();
        CalendarIntentContext context = await _store.GetIntentContextAsync(calendar.Id, cancellationToken).ConfigureAwait(false);
        string uid = NewUid();
        CalendarApplyResult created = CalendarEventEditor.Create(request.Fields, uid, context.For(now, force: false));
        if (created is not { Status: CalendarApplyStatus.Applied, Text: { } text })
        {
            // 引擎拒絕新事件只會是行事曆不可寫入或欄位的值不合法
            CalendarEditOutcome outcome = Outcome(created.Status);
            return Finish(CalendarEditKind.Create, new CalendarEventEditResult(outcome == CalendarEditOutcome.NotAllowed ? CalendarEditOutcome.CalendarNotWritable : outcome));
        }

        string name = DavResourceNames.Create(DavServiceKind.CalDav);
        Uri href = CalendarStore.NewResourceHref(calendar.Href, name);
        string payload = CalendarEditIntents.Write(new CalendarCreateIntent(uid, name, text, now, request.Fields.Summary));
        CalendarQueuedEdit queued = await _store.QueueNewResourceAsync(calendar, href, CalendarIntentKinds.Create, payload, cancellationToken).ConfigureAwait(false);
        if (queued is not { Outcome: CalendarEditOutcome.Queued, Change: { } change, Resource: { } resource })
        {
            return Finish(CalendarEditKind.Create, new CalendarEventEditResult(queued.Outcome));
        }

        Remember(calendar.Id);
        long entry = Push([new CalendarUndoPart(calendar.Id, resource, href, null, queued.After, change)]);
        _trigger?.ChangesQueued(calendar.Account);
        return Finish(CalendarEditKind.Create, new CalendarEventEditResult(CalendarEditOutcome.Queued, change, resource) { UndoEntry = entry });
    }

    public async Task<CalendarEventEditResult> UpdateAsync(CalendarUpdateRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await CheckAsync(request.Resource, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return Finish(CalendarEditKind.Update, refused);
        }

        DateTimeOffset now = _time.GetUtcNow();
        string? unsafePayload = null;
        CalendarQueuedEdit queued = await _store.QueueEditAsync(
            request.Resource,
            view =>
            {
                (CalendarEditDecision decision, string? payload) = DecideUpdate(view, request, now);
                unsafePayload = decision.Outcome == CalendarEditOutcome.UnsafeContent ? payload : null;
                return decision;
            },
            cancellationToken).ConfigureAwait(false);
        return Finish(CalendarEditKind.Update, await QueuedAsync(queued, CalendarIntentKinds.Edit, unsafePayload, cancellationToken).ConfigureAwait(false));
    }

    public async Task<CalendarEventEditResult> DeleteAsync(CalendarDeleteRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await CheckAsync(request.Resource, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return Finish(CalendarEditKind.Delete, refused);
        }

        DateTimeOffset now = _time.GetUtcNow();
        string? unsafePayload = null;
        CalendarQueuedEdit queued = await _store.QueueEditAsync(
            request.Resource,
            view =>
            {
                (CalendarEditDecision decision, string? payload) = DecideDelete(view, request, now);
                unsafePayload = decision.Outcome == CalendarEditOutcome.UnsafeContent ? payload : null;
                return decision;
            },
            cancellationToken).ConfigureAwait(false);
        return Finish(CalendarEditKind.Delete, await QueuedAsync(queued, CalendarIntentKinds.Delete, unsafePayload, cancellationToken).ConfigureAwait(false));
    }

    public async Task OverwriteAsync(CalendarChangeId change, CancellationToken cancellationToken = default)
    {
        AccountId? account = await _store.OverwriteAsync(change, cancellationToken).ConfigureAwait(false);
        if (account is { } owner)
        {
            _trigger?.ChangesQueued(owner);
        }
    }

    public Task<CalendarEventEditResult?> UndoAsync(long? entry = null, CancellationToken cancellationToken = default) =>
        ReplayAsync(_history.TakeUndo(entry), undo: true, cancellationToken);

    public Task<CalendarEventEditResult?> RedoAsync(CancellationToken cancellationToken = default) =>
        ReplayAsync(_history.TakeRedo(), undo: false, cancellationToken);

    public void Dispose() => _store.WriteConfirmed -= OnWriteConfirmed;

    /// <summary>
    /// 讀出事件：資源中第一個事件的 <c>UID</c>，那一次不屬於它時試資源中的其他 <c>UID</c>（一個資源有多個 <c>UID</c> 不符合規範，但要能編輯）。
    /// </summary>
    private static CalendarEventSnapshot? Read(CalendarResourceView view, string text, CalendarTime? occurrence, DateTimeOffset now)
    {
        CalendarEditContext context = view.Context.For(now, force: false);
        IEnumerable<string> uids = view.Uid is { } first ? [first, .. UidsOf(text).Where(uid => uid != first)] : UidsOf(text);
        foreach (string uid in uids)
        {
            if (CalendarEventEditor.Read(text, uid, occurrence, context) is { } snapshot)
            {
                return snapshot;
            }
        }

        return null;
    }

    /// <summary>修改：同步、行事曆與資源的檢查在送出之前；這裡在本機顯示的內容上以引擎決定要不要排入。</summary>
    private static (CalendarEditDecision Decision, string? Payload) DecideUpdate(CalendarResourceView view, CalendarUpdateRequest request, DateTimeOffset now)
    {
        if (view.Display is not { } text || Read(view, text, request.Occurrence, now) is not { } snapshot)
        {
            return (CalendarEditDecision.Refuse(CalendarEditOutcome.EventNotFound), null);
        }

        CalendarEditContext context = view.Context.For(now, force: false);
        CalendarEditScope scope = !snapshot.IsRecurring ? CalendarEditScope.AllOccurrences
            : request.Scope == CalendarEditScope.ThisAndFollowing && snapshot.IsFirstOccurrence ? CalendarEditScope.AllOccurrences
            : request.Scope;
        string summary = request.Seen.Summary;
        if (scope == CalendarEditScope.ThisAndFollowing && request.Occurrence is { } occurrence)
        {
            string newUid = NewUid();
            string name = DavResourceNames.Create(DavServiceKind.CalDav);
            var update = new CalendarEventUpdate(snapshot.Uid, occurrence, scope, request.Seen, request.Changed, snapshot.SeriesStart);
            CalendarSplitResult split = CalendarEventEditor.Split(text, update, newUid, context);
            string payload = CalendarEditIntents.Write(
                new CalendarSplitIntent(snapshot.Uid, occurrence, request.Seen, request.Changed, snapshot.SeriesStart, now, false, summary, newUid, name, split.Remainder ?? string.Empty));
            return split is { Status: CalendarApplyStatus.Applied, Remainder: { } remainder }
                ? (CalendarEditDecision.Queue(CalendarIntentKinds.Split, payload, new CalendarNewResource(name, remainder)), payload)
                : (CalendarEditDecision.Refuse(Outcome(split.Status)), payload);
        }

        var edit = new CalendarEditIntent(snapshot.Uid, request.Occurrence, scope, request.Seen, request.Changed, snapshot.SeriesStart, now, false, summary);
        CalendarApplyResult applied = CalendarEventEditor.Update(text, edit.Update, context);
        string written = CalendarEditIntents.Write(edit);
        return applied.Status == CalendarApplyStatus.Applied
            ? (CalendarEditDecision.Queue(CalendarIntentKinds.Edit, written), written)
            : (CalendarEditDecision.Refuse(Outcome(applied.Status)), written);
    }

    /// <summary>刪除：在本機顯示的內容上以引擎決定要不要排入；這一次及之後的目標是系列的第一次時刪除整個系列。</summary>
    private static (CalendarEditDecision Decision, string? Payload) DecideDelete(CalendarResourceView view, CalendarDeleteRequest request, DateTimeOffset now)
    {
        if (view.Display is not { } text || Read(view, text, request.Occurrence, now) is not { } snapshot)
        {
            return (CalendarEditDecision.Refuse(CalendarEditOutcome.EventNotFound), null);
        }

        CalendarEditScope scope = !snapshot.IsRecurring ? CalendarEditScope.AllOccurrences
            : request.Scope == CalendarEditScope.ThisAndFollowing && snapshot.IsFirstOccurrence ? CalendarEditScope.AllOccurrences
            : request.Scope;
        var intent = new CalendarDeleteIntent(snapshot.Uid, request.Occurrence, scope, request.Seen, now, false, request.Seen.Summary);
        CalendarApplyResult applied = CalendarEventEditor.Delete(text, intent.Uid, intent.Occurrence, intent.Scope, intent.Seen, view.Context.For(now, force: false));
        string payload = CalendarEditIntents.Write(intent);
        return applied.Status == CalendarApplyStatus.Applied
            ? (CalendarEditDecision.Queue(CalendarIntentKinds.Delete, payload), payload)
            : (CalendarEditDecision.Refuse(Outcome(applied.Status)), payload);
    }

    /// <summary>修改與刪除之前的檢查：資源存在、帳號開啟同步、行事曆是自己的、可寫入的。可以繼續時為 <see langword="null"/>。</summary>
    private async Task<CalendarEventEditResult?> CheckAsync(CalendarResourceId resource, CancellationToken cancellationToken)
    {
        CalendarResourceView? view = await _store.GetResourceViewAsync(resource, cancellationToken).ConfigureAwait(false);
        if (view is null)
        {
            return new CalendarEventEditResult(CalendarEditOutcome.EventNotFound);
        }

        if ((await _store.GetSettingsAsync(view.Calendar.Account, cancellationToken).ConfigureAwait(false))?.Enabled != true)
        {
            return new CalendarEventEditResult(CalendarEditOutcome.NotSyncing);
        }

        return view.Calendar.AcceptsWrites ? null : new CalendarEventEditResult(CalendarEditOutcome.CalendarNotWritable);
    }

    /// <summary>
    /// 排入修改或刪除之後：成功時加入復原堆疊（分割有原系列與剩下的部分兩個資源）並叫醒同步；原文無法安全地修改時意圖直接列入需要處理。
    /// </summary>
    private async Task<CalendarEventEditResult> QueuedAsync(CalendarQueuedEdit queued, string kind, string? unsafePayload, CancellationToken cancellationToken)
    {
        CalendarResourceView? view = queued.View;
        if (queued.Outcome == CalendarEditOutcome.UnsafeContent && view is not null && unsafePayload is not null)
        {
            CalendarChangeId problem = await _store.RecordProblemAsync(
                view.Calendar.Account, view.Calendar.Id, view.Resource.Id, kind, unsafePayload, CalendarAttentionReason.UnsafeContent, cancellationToken).ConfigureAwait(false);
            return new CalendarEventEditResult(CalendarEditOutcome.UnsafeContent, problem, view.Resource.Id);
        }

        if (queued is not { Outcome: CalendarEditOutcome.Queued, Change: { } change, Resource: { } resource } || view is null)
        {
            return new CalendarEventEditResult(queued.Outcome);
        }

        List<CalendarUndoPart> parts = [new(view.Calendar.Id, resource, view.Resource.Href, queued.Before, queued.After, change)];
        if (queued is { Remainder: { } remainder, RemainderHref: { } href })
        {
            parts.Add(new CalendarUndoPart(view.Calendar.Id, remainder, href, null, queued.RemainderText, change));
        }

        long entry = Push(parts);
        _trigger?.ChangesQueued(view.Calendar.Account);
        return new CalendarEventEditResult(CalendarEditOutcome.Queued, change, resource) { UndoEntry = entry };
    }

    /// <summary>
    /// 復原（以動作之後的快照為預期、之前的為目標）或重做（相反）一個項目：每個資源一筆復原的意圖。復原依記錄的順序（分割先恢復原系列、
    /// 再刪除剩下的部分，失敗時看到重複而不是缺少），重做相反。成功排入時項目移到另一個堆疊；本機的顯示已不是預期的內容時不排入並捨棄項目，
    /// 已經是目標的內容時視為已完成。
    /// </summary>
    private async Task<CalendarEventEditResult?> ReplayAsync(CalendarUndoEntry? entry, bool undo, CancellationToken cancellationToken)
    {
        if (entry is null)
        {
            return null;
        }

        RaiseChanged();
        DateTimeOffset now = _time.GetUtcNow();
        CalendarEventEditResult? first = null;
        CalendarEditOutcome outcome = CalendarEditOutcome.NoChange;
        AccountId? account = null;
        foreach (CalendarUndoPart part in undo ? entry.Parts : entry.Parts.Reverse())
        {
            (string? expected, string? target) = undo ? (part.After, part.Before) : (part.Before, part.After);
            (CalendarEventEditResult result, AccountId? owner) = await RestoreAsync(part, expected, target, now, cancellationToken).ConfigureAwait(false);
            account ??= owner;
            if (result.Outcome == CalendarEditOutcome.Queued)
            {
                part.Pending(result.Change!.Value, result.Resource, undo ? CalendarUndoSide.Before : CalendarUndoSide.After);
                first ??= result;
                outcome = CalendarEditOutcome.Queued;
            }
            else if (result.Outcome != CalendarEditOutcome.NoChange)
            {
                // 不能復原（已在其他地方修改、行事曆已不可寫入）：項目捨棄，不移到另一個堆疊
                UndoRefused(_logger, entry.Id, result.Outcome);
                if (account is { } queuedAccount && outcome == CalendarEditOutcome.Queued)
                {
                    _trigger?.ChangesQueued(queuedAccount);
                }

                RaiseChanged();
                return result;
            }
        }

        if (undo)
        {
            _history.PushRedo(entry);
        }
        else
        {
            _history.PushUndo(entry);
        }

        if (account is { } changed && outcome == CalendarEditOutcome.Queued)
        {
            _trigger?.ChangesQueued(changed);
        }

        RaiseChanged();
        return first ?? new CalendarEventEditResult(outcome);
    }

    /// <summary>一個資源的復原：本機還有這個網址的資源時在它上面排入，沒有時以原來的網址重新建立。</summary>
    private async Task<(CalendarEventEditResult Result, AccountId? Account)> RestoreAsync(CalendarUndoPart part, string? expected, string? target, DateTimeOffset now, CancellationToken cancellationToken)
    {
        StoredCalendar? calendar = await _store.GetCalendarAsync(part.Calendar, cancellationToken).ConfigureAwait(false);
        if (calendar is null || !calendar.AcceptsWrites)
        {
            return (new CalendarEventEditResult(CalendarEditOutcome.CalendarNotWritable), null);
        }

        if ((await _store.GetSettingsAsync(calendar.Account, cancellationToken).ConfigureAwait(false))?.Enabled != true)
        {
            return (new CalendarEventEditResult(CalendarEditOutcome.NotSyncing), null);
        }

        string summary = SummaryOf(target ?? expected);
        string payload = CalendarEditIntents.Write(new CalendarRestoreIntent(expected, target, expected is null ? part.Href.AbsoluteUri : null, now, false, summary));
        CalendarResourceId? existing = await _store.FindResourceAsync(calendar.Id, part.Href, cancellationToken).ConfigureAwait(false);
        CalendarQueuedEdit queued;
        if (existing is not { } resource)
        {
            if (expected is not null)
            {
                return (new CalendarEventEditResult(CalendarEditOutcome.EventNotFound), null);
            }

            if (target is null)
            {
                return (new CalendarEventEditResult(CalendarEditOutcome.NoChange), null);
            }

            queued = await _store.QueueNewResourceAsync(calendar, part.Href, CalendarIntentKinds.Restore, payload, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            queued = await _store.QueueEditAsync(
                resource,
                view =>
                {
                    CalendarApplyResult applied = CalendarEventEditor.Restore(view.Display, expected, target, view.Context.For(now, force: false));
                    return applied.Status == CalendarApplyStatus.Applied
                        ? CalendarEditDecision.Queue(CalendarIntentKinds.Restore, payload)
                        : CalendarEditDecision.Refuse(applied.Status == CalendarApplyStatus.Diverged ? CalendarEditOutcome.EventNotFound : Outcome(applied.Status));
                },
                cancellationToken).ConfigureAwait(false);
        }

        return queued is { Outcome: CalendarEditOutcome.Queued, Change: { } change, Resource: { } queuedResource }
            ? (new CalendarEventEditResult(CalendarEditOutcome.Queued, change, queuedResource), calendar.Account)
            : (new CalendarEventEditResult(queued.Outcome), null);
    }

    private long Push(IReadOnlyList<CalendarUndoPart> parts)
    {
        long entry = _history.Push(parts);
        RaiseChanged();
        return entry;
    }

    private void OnWriteConfirmed(object? sender, CalendarWriteConfirmedEventArgs e) => _history.Confirmed(e.Change, e.Resource, e.Href, e.Content);

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    private void Remember(CalendarId calendar)
    {
        try
        {
            _settings.Write(SettingsSection, new CalendarEditingChoices { DefaultCalendar = calendar.Value });
        }
#pragma warning disable CA1031 // 記不住選擇只影響下一次的預設，不影響已排入的寫入
        catch (Exception exception)
#pragma warning restore CA1031
        {
            ChoiceNotSaved(_logger, exception);
        }
    }

    private CalendarEventEditResult Finish(CalendarEditKind kind, CalendarEventEditResult result)
    {
        EditFinished(_logger, kind, result.Outcome, result.Change?.Value);
        return result;
    }

    /// <summary>引擎的結果對應服務的結果：本機的顯示已不是看到的值（已分歧）或目標不存在時是事件不存在。</summary>
    private static CalendarEditOutcome Outcome(CalendarApplyStatus status) => status switch
    {
        CalendarApplyStatus.Applied => CalendarEditOutcome.Queued,
        CalendarApplyStatus.AlreadyApplied => CalendarEditOutcome.NoChange,
        CalendarApplyStatus.Diverged or CalendarApplyStatus.NotFound => CalendarEditOutcome.EventNotFound,
        CalendarApplyStatus.NotAllowed => CalendarEditOutcome.NotAllowed,
        CalendarApplyStatus.ScopeNotAvailable => CalendarEditOutcome.ScopeNotAvailable,
        CalendarApplyStatus.InvalidFields => CalendarEditOutcome.InvalidFields,
        _ => CalendarEditOutcome.UnsafeContent,
    };

    /// <summary>新事件的 <c>UID</c>：密碼學等級的亂數產生的第 4 版 UUID 加上 <c>@maildesk</c>。</summary>
    private static string NewUid()
    {
        Span<byte> bytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(bytes);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x40);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true).ToString("D") + "@maildesk";
    }

    private static IEnumerable<string> UidsOf(string text) =>
        CalendarResourceParser.Parse(text, []) is { Status: CalendarResourceStatus.Readable } parsed ? parsed.Groups.Select(group => group.Uid) : [];

    /// <summary>快照中第一個事件的標題（系列優先）；沒有時是空字串。</summary>
    private static string SummaryOf(string? text) =>
        text is not null && CalendarResourceParser.Parse(text, []) is { Status: CalendarResourceStatus.Readable, Groups: [var group, ..] }
            ? (group.Components.FirstOrDefault(component => component.RecurrenceId is null) ?? group.Components[0]).Summary
            : string.Empty;

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar {Kind} ended with {Outcome} (intent {ChangeId})")]
    private static partial void EditFinished(ILogger logger, CalendarEditKind kind, CalendarEditOutcome outcome, long? changeId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar undo entry {Entry} could not be replayed: {Outcome}")]
    private static partial void UndoRefused(ILogger logger, long entry, CalendarEditOutcome outcome);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The calendar chosen for new events could not be saved")]
    private static partial void ChoiceNotSaved(ILogger logger, Exception exception);

    /// <summary>日誌中的動作。</summary>
    private enum CalendarEditKind
    {
        Create,
        Update,
        Delete,
    }
}
