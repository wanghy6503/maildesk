using System.Text.Json;
using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Calendar.Editing;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Calendar.Storage;

/// <summary>帳號中有相同 <c>UID</c> 的一份副本。</summary>
/// <param name="Resource">資源。</param>
/// <param name="Calendar">所在的行事曆。</param>
/// <param name="Text">顯示的內容（本機內容，沒有時是原文）。</param>
/// <param name="HasUnsyncedChange">有待送出的意圖。</param>
public sealed record StoredCopy(CalendarResourceId Resource, StoredCalendar Calendar, string Text, bool HasUnsyncedChange);

/// <summary>需要處理的意圖在資料表中的原因。</summary>
public enum CalendarAttentionReason
{
    UnsafeContent,
    NotAttendee,
    DifferentEvent,
    NotWritable,
    CopyDeleted,
    CalendarDeleted,
    Rejected,
    Conflicts,

    /// <summary>他人修改了使用者也修改的欄位，或目標已不存在：沒有寫入，等使用者覆寫或放棄。</summary>
    Diverged,
}

/// <summary>一筆需要處理的意圖。</summary>
/// <param name="Change">意圖。</param>
/// <param name="Reason">原因。</param>
/// <param name="At">列入需要處理的時間。</param>
/// <param name="Detail">診斷用的狀態碼與條件；沒有時為 <see langword="null"/>。</param>
/// <param name="DivergedFields">已分歧時衝突的欄位（目標已不存在時是空的）；其他原因為 <see langword="null"/>。</param>
public sealed record StoredProblem(StoredChange Change, CalendarAttentionReason Reason, DateTimeOffset At, string? Detail, IReadOnlyList<CalendarFieldKind>? DivergedFields);

public sealed partial class CalendarStore
{
    private const string ChangeColumns =
        """
        SELECT id AS Id, account_id AS Account, calendar_id AS Calendar, resource_id AS Resource, kind AS Kind, payload AS Payload, attempts AS Attempts,
               step AS Step, related_resource_id AS Related, base_etag AS BaseETag, written AS Written
        FROM calendar_change
        """;

    /// <summary>
    /// 帳號中 <c>UID</c> 相同的副本（任何一個事件元件的 <c>UID</c> 相同），依行事曆的排列與資源的識別碼。
    /// 只列出可以解讀的資源。
    /// </summary>
    public Task<IReadOnlyList<StoredCopy>> FindCopiesAsync(AccountId account, string uid, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync<IReadOnlyList<StoredCopy>>(
            (connection, transaction) =>
            {
                List<(long Resource, long Calendar, string Text, long Unsynced)> rows = connection.Query<(long, long, string, long)>(
                    """
                    SELECT r.id, r.calendar_id, coalesce(r.local_content, r.content),
                           EXISTS (SELECT 1 FROM calendar_change x WHERE (x.resource_id = r.id OR x.related_resource_id = r.id) AND x.state = 'pending')
                    FROM calendar_resource r JOIN calendar c ON c.id = r.calendar_id
                    WHERE c.account_id = @Account AND r.status = 'readable' AND r.local_deleted = 0
                      AND EXISTS (SELECT 1 FROM calendar_event e WHERE e.resource_id = r.id AND e.uid = @Uid)
                    ORDER BY c.sort_order, c.id, r.id
                    """,
                    new { Account = account.Value, Uid = uid },
                    transaction).AsList();
                var calendars = new Dictionary<long, StoredCalendar>();
                var copies = new List<StoredCopy>(rows.Count);
                foreach ((long resource, long calendar, string text, long unsynced) in rows)
                {
                    if (!calendars.TryGetValue(calendar, out StoredCalendar? stored))
                    {
                        stored = connection.QuerySingle<CalendarRow>(CalendarColumns + " WHERE id = @Id", new { Id = calendar }, transaction).ToStored();
                        calendars[calendar] = stored;
                    }

                    copies.Add(new StoredCopy(new CalendarResourceId(resource), stored, text, unsynced != 0));
                }

                return copies;
            },
            cancellationToken);

    /// <summary>
    /// 新增加入行事曆的意圖：在一個交易中建立等待建立的新資源（網址是集合加上 <paramref name="resourceName"/>，本機內容是 <paramref name="text"/>）
    /// 與一筆待送出的意圖。
    /// </summary>
    public async Task<(CalendarChangeId Change, CalendarResourceId Resource)> QueueAddAsync(
        StoredCalendar calendar,
        string resourceName,
        string text,
        CalendarIntentPayload payload,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        IReadOnlyList<string> addresses = await GetMyAddressesAsync(calendar.Account, cancellationToken).ConfigureAwait(false);
        PreparedContent display = CalendarResourceContent.Prepare(text, addresses, _spans);
        string href = new Uri(calendar.Href, Uri.EscapeDataString(resourceName)).AbsoluteUri;
        long now = Now();
        (long change, long resource) = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                long id = transaction.Int64(
                    """
                    INSERT INTO calendar_resource (calendar_id, href, local_content, status, uid, size, updated_at)
                    VALUES (@Calendar, @Href, @Local, @Status, @Uid, @Size, @Now) RETURNING id
                    """,
                    ("@Calendar", calendar.Id.Value),
                    ("@Href", href),
                    ("@Local", text),
                    ("@Status", CalendarResourceStatusNames.Name(display.Status)),
                    ("@Uid", display.Uid),
                    ("@Size", display.Size),
                    ("@Now", now));
                InsertEvents(transaction, id, calendar.Id.Value, display);
                long changeId = InsertChange(transaction, calendar.Account, calendar.Id, new CalendarResourceId(id), CalendarIntentKinds.Add, payload.Serialize(), null, null, now);
                return (changeId, id);
            },
            cancellationToken).ConfigureAwait(false);
        IntentQueued(_logger, change, calendar.Account.Value, CalendarIntentKinds.Add);
        RaiseResources([new CalendarResourceId(resource)]);
        RaiseChanges();
        return (new CalendarChangeId(change), new CalendarResourceId(resource));
    }

    /// <summary>
    /// 新增寫回回覆狀態的意圖：在一個交易中新增意圖並更新資源的本機內容（原文套用所有待送出的意圖，包含這一筆）。
    /// 期間資源被其他寫入改變時重新計算（最多 3 次）。
    /// </summary>
    /// <returns>新的意圖；資源已不存在時為 <see langword="null"/>。</returns>
    public async Task<CalendarChangeId?> QueueAnswerAsync(StoredCopy copy, CalendarIntentPayload payload, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(copy);
        ArgumentNullException.ThrowIfNull(payload);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            (StoredResource? stored, List<StoredChange> pending, CalendarIntentContext context) = await _reader.ReadAsync(
                (connection, transaction) =>
                {
                    StoredResource? row = ReadResource(connection, transaction, copy.Resource.Value);
                    return (row, row is null ? [] : PendingChanges(connection, transaction, copy.Resource.Value), IntentContext(connection, transaction, copy.Calendar.Id.Value));
                },
                cancellationToken).ConfigureAwait(false);
            if (stored is null)
            {
                return null;
            }

            var withNew = new List<StoredChange>(pending)
            {
                new(long.MaxValue, copy.Calendar.Account, copy.Calendar.Id, copy.Resource, CalendarIntentKinds.Answer, payload.Serialize(), 0),
            };
            ProjectedContent projection = CalendarResourceContent.Project(copy.Resource, stored.Content, false, withNew, context, _spans);
            (string? local, bool deleted, PreparedContent display) = Displayed(stored, projection, context);
            long now = Now();
            long? change = await _writer.ExecuteAsync(
                WritePriority.Interactive,
                ChangeOrigin.LocalAction,
                transaction =>
                {
                    long? revision = transaction.Int64OrNull("SELECT revision FROM calendar_resource WHERE id = @Id", ("@Id", copy.Resource.Value));
                    if (revision != stored.Revision || !PendingIds(transaction, copy.Resource.Value).SequenceEqual(projection.Pending.Take(pending.Count)))
                    {
                        return (long?)null;
                    }

                    long id = InsertChange(transaction, copy.Calendar.Account, copy.Calendar.Id, copy.Resource, CalendarIntentKinds.Answer, payload.Serialize(), stored.ETag, null, now);
                    ReplaceDisplay(transaction, copy.Resource.Value, copy.Calendar.Id.Value, local, deleted, display, now);
                    return id;
                },
                cancellationToken).ConfigureAwait(false);
            if (change is { } created)
            {
                IntentQueued(_logger, created, copy.Calendar.Account.Value, CalendarIntentKinds.Answer);
                RaiseResources([copy.Resource]);
                RaiseChanges();
                return new CalendarChangeId(created);
            }
        }

        throw new InvalidOperationException("The calendar resource kept changing while the answer was queued.");
    }

    /// <summary>新增一筆直接列入需要處理的意圖（內容無法安全地修改等）：沒有寫入，也不改變本機的顯示。</summary>
    public Task<CalendarChangeId> RecordProblemAsync(
        AccountId account,
        CalendarId? calendar,
        CalendarResourceId? resource,
        string kind,
        CalendarIntentPayload payload,
        CalendarAttentionReason reason,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return RecordProblemAsync(account, calendar, resource, kind, payload.Serialize(), reason, cancellationToken);
    }

    /// <summary>新增一筆直接列入需要處理的意圖（內容是已經寫好的 JSON）：沒有寫入，也不改變本機的顯示。</summary>
    public async Task<CalendarChangeId> RecordProblemAsync(
        AccountId account,
        CalendarId? calendar,
        CalendarResourceId? resource,
        string kind,
        string payload,
        CalendarAttentionReason reason,
        CancellationToken cancellationToken = default)
    {
        long now = Now();
        long id = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => InsertChange(transaction, account, calendar, resource, kind, payload, null, reason, now),
            cancellationToken).ConfigureAwait(false);
        IntentAbandoned(_logger, id, account.Value, reason);
        RaiseChanges();
        return new CalendarChangeId(id);
    }

    /// <summary>帳號待送出的意圖，依建立的順序。</summary>
    public Task<IReadOnlyList<StoredChange>> GetPendingAsync(AccountId account, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync<IReadOnlyList<StoredChange>>(
            (connection, transaction) => [.. connection.Query<ChangeRow>(ChangeColumns + " WHERE account_id = @Key AND state = 'pending' ORDER BY id", new { Key = account.Value }, transaction).Select(row => row.ToStored())],
            cancellationToken);

    /// <summary>一筆意圖；不存在時為 <see langword="null"/>。</summary>
    public Task<StoredChange?> GetChangeAsync(CalendarChangeId change, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync(
            (connection, transaction) => connection.QuerySingleOrDefault<ChangeRow>(ChangeColumns + " WHERE id = @Id", new { Id = change.Value }, transaction)?.ToStored(),
            cancellationToken);

    /// <summary>
    /// 意圖被放棄並列入需要處理：本機的顯示回到伺服器的版本（重新投影其他的意圖）。加入行事曆的新資源還沒有建立時一併刪除；
    /// 事件編輯的新資源（建立、分割的剩下的部分、重新建立）保留在本機但不顯示，使用者以我的修改覆寫或再試一次時再出現，放棄時刪除。
    /// </summary>
    public Task MarkAttentionAsync(CalendarChangeId change, CalendarAttentionReason reason, string? detail, CancellationToken cancellationToken = default) =>
        MarkAsync(change, reason, detail, null, cancellationToken);

    /// <summary>
    /// 意圖已分歧並列入需要處理（同 <see cref="MarkAttentionAsync"/>）：<paramref name="fields"/> 是他人改成不同值的欄位，
    /// 目標已不存在（他人刪除或移走那一次）時是空的，這時不能以我的修改覆寫。
    /// </summary>
    public Task MarkDivergedAsync(CalendarChangeId change, IReadOnlyList<CalendarFieldKind> fields, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fields);
        return MarkAsync(change, CalendarAttentionReason.Diverged, fields.Count == 0 ? "missing" : null, fields, cancellationToken);
    }

    private async Task MarkAsync(CalendarChangeId change, CalendarAttentionReason reason, string? detail, IReadOnlyList<CalendarFieldKind>? diverged, CancellationToken cancellationToken)
    {
        long now = Now();
        (long? resource, long? related, bool removed, long account) = await _writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction =>
            {
                List<(long? Resource, long? Related, long Account, string Kind)> rows = transaction.Query(
                    "SELECT resource_id, related_resource_id, account_id, kind FROM calendar_change WHERE id = @Id",
                    reader => (reader.Int64OrNull(0), reader.Int64OrNull(1), reader.GetInt64(2), reader.GetString(3)),
                    ("@Id", change.Value));
                if (rows.Count == 0)
                {
                    return (null, null, false, 0L);
                }

                (long? Resource, long? Related, long Account, string Kind) row = rows[0];

                // 寫入之前記的邀請不寄（已分歧、被拒、行事曆已不可寫入等）；覆寫或再試一次時在下一次寫入之前重新規劃
                transaction.Execute(
                    """
                    UPDATE calendar_change SET state = 'attention', attention_reason = @Reason, attention_at = @Now, last_error = @Detail, diverged_fields = @Fields,
                                               written = 0
                    WHERE id = @Id
                    """,
                    ("@Reason", ReasonName(reason)),
                    ("@Now", now),
                    ("@Detail", detail),
                    ("@Fields", reason == CalendarAttentionReason.Diverged ? FieldsJson(diverged ?? []) : null),
                    ("@Id", change.Value));
                DropAwaiting(transaction, change);
                bool deleted = !CalendarIntentKinds.IsEditing(row.Kind) && row.Resource is { } id && RemoveUncreated(transaction, id);
                return (row.Resource, row.Related, deleted, row.Account);
            },
            cancellationToken).ConfigureAwait(false);
        IntentAbandoned(_logger, change.Value, account, reason);
        await AfterResourceChangeAsync(resource, removed, cancellationToken).ConfigureAwait(false);
        await AfterResourceChangeAsync(related, false, cancellationToken).ConfigureAwait(false);
        RaiseChanges();
    }

    /// <summary>這一輪遇到版本衝突（重新套用之後仍然衝突）：連續的輪數加一；達到 <paramref name="limit"/> 時列入需要處理。</summary>
    /// <returns>是否已列入需要處理。</returns>
    public async Task<bool> RecordConflictAsync(CalendarChangeId change, int limit, CancellationToken cancellationToken = default)
    {
        long attempts = await _writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction => transaction.Int64OrNull(
                "UPDATE calendar_change SET attempts = attempts + 1, last_error = 'conflict' WHERE id = @Id RETURNING attempts",
                ("@Id", change.Value)) ?? 0,
            cancellationToken).ConfigureAwait(false);
        if (attempts < limit)
        {
            return false;
        }

        await MarkAttentionAsync(change, CalendarAttentionReason.Conflicts, "conflict", cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>記錄暫時的錯誤（意圖保留，下一輪再送）。</summary>
    public Task RecordTransientAsync(CalendarChangeId change, string detail, CancellationToken cancellationToken = default) =>
        _writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction => transaction.Execute("UPDATE calendar_change SET last_error = @Detail WHERE id = @Id", ("@Detail", detail), ("@Id", change.Value)),
            cancellationToken);

    /// <summary>
    /// 讀回的伺服器版本（衝突之後或寫入之後）：取代資源的原文與版本，再以它重新投影待送出的意圖。
    /// </summary>
    public async Task UpdateServerCopyAsync(CalendarResourceId resource, string etag, string content, CancellationToken cancellationToken = default)
    {
        await _writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction => transaction.Execute("UPDATE calendar_resource SET etag = @ETag, content = @Content WHERE id = @Id", ("@ETag", etag), ("@Content", content), ("@Id", resource.Value)),
            cancellationToken).ConfigureAwait(false);
        await RecomputeAsync(resource, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 意圖已寫入伺服器：在一個交易中以伺服器確認的網址、版本與原文更新資源並刪除意圖，再重新投影其他待送出的意圖。
    /// </summary>
    public Task ConfirmAsync(CalendarChangeId change, CalendarResourceId resource, Uri href, string etag, string content, CancellationToken cancellationToken = default) =>
        ConfirmWrittenAsync(change, resource, href, etag, content, written: true, cancellationToken);

    /// <summary>
    /// 加入行事曆時發現行事曆中已有相同 <c>UID</c> 的副本：等待建立的新資源刪除，意圖改為寫回那份副本的回覆狀態。
    /// </summary>
    public async Task ConvertAddToAnswerAsync(CalendarChangeId change, CalendarResourceId placeholder, CalendarResourceId copy, string? copyETag, CancellationToken cancellationToken = default)
    {
        await _writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction =>
            {
                transaction.Execute(
                    "UPDATE calendar_change SET kind = 'answer', resource_id = @Copy, base_etag = @ETag, attempts = 0 WHERE id = @Id",
                    ("@Copy", copy.Value),
                    ("@ETag", copyETag),
                    ("@Id", change.Value));
                RemoveUncreated(transaction, placeholder.Value);
            },
            cancellationToken).ConfigureAwait(false);
        RaiseResources([placeholder]);
        await RecomputeAsync(copy, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>新資源的名稱與已有的資源衝突：換成新的名稱（網址）。</summary>
    public Task RenameUncreatedAsync(CalendarResourceId resource, Uri href, CancellationToken cancellationToken = default) =>
        _writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction => transaction.Execute(
                "UPDATE calendar_resource SET href = @Href WHERE id = @Id AND etag IS NULL",
                ("@Href", href.AbsoluteUri),
                ("@Id", resource.Value)),
            cancellationToken);

    /// <summary>資源已在伺服器刪除（寫入時回 404）：在本機刪除；其他待送出的意圖列入需要處理。</summary>
    public async Task DeleteResourceAsync(CalendarResourceId resource, CancellationToken cancellationToken = default)
    {
        long now = Now();
        await _writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction =>
            {
                DropAwaitingOf(transaction, "resource_id = @Id AND state = 'pending'", ("@Id", resource.Value));
                transaction.Execute(
                    """
                    UPDATE calendar_change SET state = 'attention', attention_reason = 'copy_deleted', attention_at = @Now, written = 0
                    WHERE resource_id = @Id AND state = 'pending'
                    """,
                    ("@Now", now),
                    ("@Id", resource.Value));
                transaction.Execute("DELETE FROM calendar_resource WHERE id = @Id", ("@Id", resource.Value));
            },
            cancellationToken).ConfigureAwait(false);
        RaiseResources([resource]);
        RaiseChanges();
    }

    /// <summary>需要處理的意圖，依時間由新到舊。</summary>
    public Task<IReadOnlyList<StoredProblem>> GetProblemsAsync(CancellationToken cancellationToken = default) =>
        _reader.ReadAsync<IReadOnlyList<StoredProblem>>(
            (connection, transaction) =>
            [
                .. connection.Query<ProblemRow>(
                    """
                    SELECT id AS Id, account_id AS Account, calendar_id AS Calendar, resource_id AS Resource, kind AS Kind, payload AS Payload,
                           attempts AS Attempts, step AS Step, related_resource_id AS Related, base_etag AS BaseETag, written AS Written,
                           attention_reason AS Reason, attention_at AS At, last_error AS Detail, diverged_fields AS DivergedFields
                    FROM calendar_change WHERE state = 'attention' ORDER BY attention_at DESC, id DESC
                    """,
                    transaction: transaction).Select(row => new StoredProblem(
                        new ChangeRow(row.Id, row.Account, row.Calendar, row.Resource, row.Kind, row.Payload, row.Attempts, row.Step, row.Related, row.BaseETag, row.Written).ToStored(),
                        ParseReason(row.Reason),
                        DateTimeOffset.FromUnixTimeMilliseconds(row.At),
                        row.Detail,
                        row.DivergedFields is { } fields ? ParseFields(fields) : null)),
            ],
            cancellationToken);

    /// <summary>再試一次：回到待送出、連續衝突的輪數歸零，並重新投影本機的顯示。</summary>
    public async Task RetryAsync(CalendarChangeId change, CancellationToken cancellationToken = default)
    {
        (long? Resource, long? Related)? row = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => transaction.Query(
                """
                UPDATE calendar_change SET state = 'pending', attention_reason = NULL, attention_at = NULL, diverged_fields = NULL, attempts = 0
                WHERE id = @Id AND state = 'attention' RETURNING resource_id, related_resource_id
                """,
                reader => ((long? Resource, long? Related)?)(reader.Int64OrNull(0), reader.Int64OrNull(1)),
                ("@Id", change.Value)).FirstOrDefault(),
            cancellationToken).ConfigureAwait(false);
        await AfterResourceChangeAsync(row?.Resource, false, cancellationToken).ConfigureAwait(false);
        await AfterResourceChangeAsync(row?.Related, false, cancellationToken).ConfigureAwait(false);
        RaiseChanges();
    }

    /// <summary>
    /// 放棄意圖：刪除它，本機的顯示回到伺服器的版本。還沒有建立在伺服器、也沒有其他意圖的新資源一併刪除
    /// （加入行事曆、建立、分割還沒有建立的剩下的部分、重新建立）；已經建立的剩下的部分保留。
    /// </summary>
    public async Task DiscardAsync(CalendarChangeId change, CancellationToken cancellationToken = default)
    {
        (long? resource, bool removed, long? related, bool relatedRemoved) = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                List<(long? Resource, long? Related, string Kind)> rows = transaction.Query(
                    "SELECT resource_id, related_resource_id, kind FROM calendar_change WHERE id = @Id",
                    reader => (reader.Int64OrNull(0), reader.Int64OrNull(1), reader.GetString(2)),
                    ("@Id", change.Value));
                if (rows.Count == 0)
                {
                    return ((long?)null, false, (long?)null, false);
                }

                (long? Resource, long? Related, string Kind) row = rows[0];
                transaction.Execute("DELETE FROM calendar_change WHERE id = @Id", ("@Id", change.Value));
                DropAwaiting(transaction, change);
                bool editing = CalendarIntentKinds.IsEditing(row.Kind);
                bool gone = row.Resource is { } id && (editing ? RemoveOrphan(transaction, id) : RemoveUncreated(transaction, id));
                bool relatedGone = row.Related is { } other && RemoveOrphan(transaction, other);
                return (row.Resource, gone, row.Related, relatedGone);
            },
            cancellationToken).ConfigureAwait(false);
        await AfterResourceChangeAsync(resource, removed, cancellationToken).ConfigureAwait(false);
        await AfterResourceChangeAsync(related, relatedRemoved, cancellationToken).ConfigureAwait(false);
        RaiseChanges();
    }

    /// <summary>資源有待送出的意圖（包括以它為分割的剩下的部分的）。</summary>
    public Task<bool> HasUnsyncedAsync(CalendarResourceId resource, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync(
            (connection, transaction) => connection.ExecuteScalar<long>(
                "SELECT EXISTS (SELECT 1 FROM calendar_change WHERE (resource_id = @Id OR related_resource_id = @Id) AND state = 'pending')",
                new { Id = resource.Value },
                transaction) != 0,
            cancellationToken);

    private async Task AfterResourceChangeAsync(long? resource, bool removed, CancellationToken cancellationToken)
    {
        if (resource is not { } id)
        {
            return;
        }

        if (removed)
        {
            RaiseResources([new CalendarResourceId(id)]);
        }
        else
        {
            await RecomputeAsync(new CalendarResourceId(id), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>還沒有建立在伺服器、也沒有其他待送出意圖的新資源：刪除。傳回是否刪除。</summary>
    private static bool RemoveUncreated(IWriteTransaction transaction, long resource) =>
        transaction.Execute(
            """
            DELETE FROM calendar_resource WHERE id = @Id AND etag IS NULL
              AND NOT EXISTS (SELECT 1 FROM calendar_change WHERE (resource_id = @Id OR related_resource_id = @Id) AND state = 'pending')
            """,
            ("@Id", resource)) > 0;

    /// <summary>
    /// 伺服器上沒有、也沒有任何意圖（待送出或需要處理）參照的資源：刪除。需要處理的意圖的新資源要保留，覆寫或再試一次時才能再送出。
    /// 傳回是否刪除。
    /// </summary>
    private static bool RemoveOrphan(IWriteTransaction transaction, long resource) =>
        transaction.Execute(
            """
            DELETE FROM calendar_resource WHERE id = @Id AND etag IS NULL
              AND NOT EXISTS (SELECT 1 FROM calendar_change WHERE resource_id = @Id OR related_resource_id = @Id)
            """,
            ("@Id", resource)) > 0;

    private static long InsertChange(
        IWriteTransaction transaction,
        AccountId account,
        CalendarId? calendar,
        CalendarResourceId? resource,
        string kind,
        string payload,
        string? baseETag,
        CalendarAttentionReason? reason,
        long now,
        CalendarResourceId? related = null) =>
        transaction.Int64(
            """
            INSERT INTO calendar_change (account_id, calendar_id, resource_id, kind, payload, base_etag, related_resource_id, state, attention_reason, attention_at, created_at)
            VALUES (@Account, @Calendar, @Resource, @Kind, @Payload, @Base, @Related, @State, @Reason, @At, @Now) RETURNING id
            """,
            ("@Account", account.Value),
            ("@Calendar", calendar?.Value),
            ("@Resource", resource?.Value),
            ("@Kind", kind),
            ("@Payload", payload),
            ("@Base", baseETag),
            ("@Related", related?.Value),
            ("@State", reason is null ? "pending" : "attention"),
            ("@Reason", reason is { } value ? ReasonName(value) : null),
            ("@At", reason is null ? null : now),
            ("@Now", now));

    /// <summary>資源的待送出的意圖（它自己的，以及以它為分割的剩下的部分的），依建立的順序。</summary>
    private static List<StoredChange> PendingChanges(SqliteConnection connection, SqliteTransaction? transaction, long resource) =>
        [.. connection.Query<ChangeRow>(
            ChangeColumns + " WHERE (resource_id = @Key OR related_resource_id = @Key) AND state = 'pending' ORDER BY id",
            new { Key = resource },
            transaction).Select(row => row.ToStored())];

    internal static string ReasonName(CalendarAttentionReason reason) => reason switch
    {
        CalendarAttentionReason.UnsafeContent => "unsafe_content",
        CalendarAttentionReason.NotAttendee => "not_attendee",
        CalendarAttentionReason.DifferentEvent => "different_event",
        CalendarAttentionReason.NotWritable => "not_writable",
        CalendarAttentionReason.CopyDeleted => "copy_deleted",
        CalendarAttentionReason.CalendarDeleted => "calendar_deleted",
        CalendarAttentionReason.Rejected => "rejected",
        CalendarAttentionReason.Diverged => "diverged",
        _ => "conflicts",
    };

    private static CalendarAttentionReason ParseReason(string name) => name switch
    {
        "unsafe_content" => CalendarAttentionReason.UnsafeContent,
        "not_attendee" => CalendarAttentionReason.NotAttendee,
        "different_event" => CalendarAttentionReason.DifferentEvent,
        "not_writable" => CalendarAttentionReason.NotWritable,
        "copy_deleted" => CalendarAttentionReason.CopyDeleted,
        "calendar_deleted" => CalendarAttentionReason.CalendarDeleted,
        "rejected" => CalendarAttentionReason.Rejected,
        "diverged" => CalendarAttentionReason.Diverged,
        _ => CalendarAttentionReason.Conflicts,
    };

    /// <summary>已分歧的欄位在資料表中的形式：欄位名稱（小寫開頭）的 JSON 字串陣列。</summary>
    private static string FieldsJson(IEnumerable<CalendarFieldKind> fields) =>
        JsonSerializer.Serialize(fields.Select(field => JsonNamingPolicy.CamelCase.ConvertName(field.ToString())));

    private static IReadOnlyList<CalendarFieldKind> ParseFields(string json)
    {
        try
        {
            return [.. (JsonSerializer.Deserialize<string[]>(json) ?? [])
                .Select(name => Enum.TryParse(name, ignoreCase: true, out CalendarFieldKind kind) ? kind : (CalendarFieldKind?)null)
                .OfType<CalendarFieldKind>()];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar intent {ChangeId} ({Kind}) queued for account {AccountId}")]
    private static partial void IntentQueued(ILogger logger, long changeId, long accountId, string kind);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Calendar intent {ChangeId} of account {AccountId} needs attention: {Reason}")]
    private static partial void IntentAbandoned(ILogger logger, long changeId, long accountId, CalendarAttentionReason reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar intent {ChangeId} written to the server")]
    private static partial void IntentSent(ILogger logger, long changeId);

    private sealed record ChangeRow(long Id, long Account, long? Calendar, long? Resource, string Kind, string Payload, long Attempts, long Step, long? Related, string? BaseETag, long Written)
    {
        public StoredChange ToStored() => new(
            Id,
            new AccountId(Account),
            Calendar is { } calendar ? new CalendarId(calendar) : null,
            Resource is { } resource ? new CalendarResourceId(resource) : null,
            Kind,
            Payload,
            (int)Attempts)
        {
            Step = (int)Step,
            Written = Written != 0,
            RelatedResource = Related is { } related ? new CalendarResourceId(related) : null,
            BaseETag = BaseETag,
        };
    }

    private sealed record ProblemRow(
        long Id,
        long Account,
        long? Calendar,
        long? Resource,
        string Kind,
        string Payload,
        long Attempts,
        long Step,
        long? Related,
        string? BaseETag,
        long Written,
        string Reason,
        long At,
        string? Detail,
        string? DivergedFields);
}
