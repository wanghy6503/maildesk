using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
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
}

public sealed partial class CalendarStore
{
    private const string ChangeColumns =
        "SELECT id AS Id, account_id AS Account, calendar_id AS Calendar, resource_id AS Resource, kind AS Kind, payload AS Payload, attempts AS Attempts FROM calendar_change";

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
                           EXISTS (SELECT 1 FROM calendar_change x WHERE x.resource_id = r.id AND x.state = 'pending')
                    FROM calendar_resource r JOIN calendar c ON c.id = r.calendar_id
                    WHERE c.account_id = @Account AND r.status = 'readable'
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
                long changeId = InsertChange(transaction, calendar.Account, calendar.Id, new CalendarResourceId(id), CalendarIntentKinds.Add, payload, null, null, now);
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
        IReadOnlyList<string> addresses = await GetMyAddressesAsync(copy.Calendar.Account, cancellationToken).ConfigureAwait(false);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            (StoredResource? stored, List<StoredChange> pending) = await _reader.ReadAsync(
                (connection, transaction) =>
                {
                    StoredResource? row = ReadResource(connection, transaction, copy.Resource.Value);
                    return (row, row is null ? [] : PendingChanges(connection, transaction, "resource_id = @Key", copy.Resource.Value));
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
            ProjectedContent projection = CalendarResourceContent.Project(stored.Content, false, withNew, addresses, _spans);
            string? local = stored.Content is null && projection.Local is null ? stored.LocalContent : projection.Local;
            PreparedContent display = stored.Content is null && projection.Local is null && local is not null
                ? CalendarResourceContent.Prepare(local, addresses, _spans)
                : projection.Display;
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

                    long id = InsertChange(transaction, copy.Calendar.Account, copy.Calendar.Id, copy.Resource, CalendarIntentKinds.Answer, payload, stored.ETag, null, now);
                    ReplaceDisplay(transaction, copy.Resource.Value, copy.Calendar.Id.Value, local, display, now);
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
    public async Task<CalendarChangeId> RecordProblemAsync(
        AccountId account,
        CalendarId? calendar,
        CalendarResourceId? resource,
        string kind,
        CalendarIntentPayload payload,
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
            (connection, transaction) => PendingChanges(connection, transaction, "account_id = @Key", account.Value),
            cancellationToken);

    /// <summary>一筆意圖；不存在時為 <see langword="null"/>。</summary>
    public Task<StoredChange?> GetChangeAsync(CalendarChangeId change, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync(
            (connection, transaction) => connection.QuerySingleOrDefault<ChangeRow>(ChangeColumns + " WHERE id = @Id", new { Id = change.Value }, transaction)?.ToStored(),
            cancellationToken);

    /// <summary>
    /// 意圖被放棄並列入需要處理：本機的顯示回到伺服器的版本（重新投影其他的意圖）；加入行事曆的新資源還沒有建立時一併刪除。
    /// </summary>
    public async Task MarkAttentionAsync(CalendarChangeId change, CalendarAttentionReason reason, string? detail, CancellationToken cancellationToken = default)
    {
        long now = Now();
        (long? resource, bool removed, long account) = await _writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction =>
            {
                List<(long? Resource, long Account)> rows = transaction.Query(
                    "SELECT resource_id, account_id FROM calendar_change WHERE id = @Id",
                    reader => (reader.Int64OrNull(0), reader.GetInt64(1)),
                    ("@Id", change.Value));
                if (rows.Count == 0)
                {
                    return (null, false, 0L);
                }

                (long? Resource, long Account) row = rows[0];

                transaction.Execute(
                    "UPDATE calendar_change SET state = 'attention', attention_reason = @Reason, attention_at = @Now, last_error = @Detail WHERE id = @Id",
                    ("@Reason", ReasonName(reason)),
                    ("@Now", now),
                    ("@Detail", detail),
                    ("@Id", change.Value));
                bool deleted = row.Resource is { } id && RemoveUncreated(transaction, id);
                return (row.Resource, deleted, row.Account);
            },
            cancellationToken).ConfigureAwait(false);
        IntentAbandoned(_logger, change.Value, account, reason);
        await AfterResourceChangeAsync(resource, removed, cancellationToken).ConfigureAwait(false);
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
    public async Task ConfirmAsync(CalendarChangeId change, CalendarResourceId resource, Uri href, string etag, string content, CancellationToken cancellationToken = default)
    {
        await _writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction =>
            {
                transaction.Execute(
                    "UPDATE calendar_resource SET href = @Href, etag = @ETag, content = @Content WHERE id = @Id",
                    ("@Href", href.AbsoluteUri),
                    ("@ETag", etag),
                    ("@Content", content),
                    ("@Id", resource.Value));
                transaction.Execute("DELETE FROM calendar_change WHERE id = @Id", ("@Id", change.Value));
            },
            cancellationToken).ConfigureAwait(false);
        IntentSent(_logger, change.Value);
        await RecomputeAsync(resource, cancellationToken).ConfigureAwait(false);
        RaiseChanges();
    }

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
                transaction.Execute(
                    """
                    UPDATE calendar_change SET state = 'attention', attention_reason = 'copy_deleted', attention_at = @Now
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
    public Task<IReadOnlyList<(StoredChange Change, CalendarAttentionReason Reason, DateTimeOffset At, string? Detail)>> GetProblemsAsync(CancellationToken cancellationToken = default) =>
        _reader.ReadAsync<IReadOnlyList<(StoredChange, CalendarAttentionReason, DateTimeOffset, string?)>>(
            (connection, transaction) =>
            [
                .. connection.Query<ProblemRow>(
                    """
                    SELECT id AS Id, account_id AS Account, calendar_id AS Calendar, resource_id AS Resource, kind AS Kind, payload AS Payload,
                           attempts AS Attempts, attention_reason AS Reason, attention_at AS At, last_error AS Detail
                    FROM calendar_change WHERE state = 'attention' ORDER BY attention_at DESC, id DESC
                    """,
                    transaction: transaction).Select(row => (
                        new ChangeRow(row.Id, row.Account, row.Calendar, row.Resource, row.Kind, row.Payload, row.Attempts).ToStored(),
                        ParseReason(row.Reason),
                        DateTimeOffset.FromUnixTimeMilliseconds(row.At),
                        row.Detail)),
            ],
            cancellationToken);

    /// <summary>再試一次：回到待送出、連續衝突的輪數歸零，並重新投影本機的顯示。</summary>
    public async Task RetryAsync(CalendarChangeId change, CancellationToken cancellationToken = default)
    {
        long? resource = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => transaction.Int64OrNull(
                """
                UPDATE calendar_change SET state = 'pending', attention_reason = NULL, attention_at = NULL, attempts = 0
                WHERE id = @Id AND state = 'attention' RETURNING resource_id
                """,
                ("@Id", change.Value)),
            cancellationToken).ConfigureAwait(false);
        await AfterResourceChangeAsync(resource, false, cancellationToken).ConfigureAwait(false);
        RaiseChanges();
    }

    /// <summary>放棄意圖：刪除它，本機的顯示回到伺服器的版本；加入行事曆的新資源還沒有建立時一併刪除。</summary>
    public async Task DiscardAsync(CalendarChangeId change, CancellationToken cancellationToken = default)
    {
        (long? resource, bool removed) = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                List<long?> rows = transaction.Query("SELECT resource_id FROM calendar_change WHERE id = @Id", reader => reader.Int64OrNull(0), ("@Id", change.Value));
                if (rows.Count == 0)
                {
                    return ((long?)null, false);
                }

                transaction.Execute("DELETE FROM calendar_change WHERE id = @Id", ("@Id", change.Value));
                return (rows[0], rows[0] is { } id && RemoveUncreated(transaction, id));
            },
            cancellationToken).ConfigureAwait(false);
        await AfterResourceChangeAsync(resource, removed, cancellationToken).ConfigureAwait(false);
        RaiseChanges();
    }

    /// <summary>資源有待送出的意圖。</summary>
    public Task<bool> HasUnsyncedAsync(CalendarResourceId resource, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync(
            (connection, transaction) => connection.ExecuteScalar<long>(
                "SELECT EXISTS (SELECT 1 FROM calendar_change WHERE resource_id = @Id AND state = 'pending')",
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
              AND NOT EXISTS (SELECT 1 FROM calendar_change WHERE resource_id = @Id AND state = 'pending')
            """,
            ("@Id", resource)) > 0;

    private static long InsertChange(
        IWriteTransaction transaction,
        AccountId account,
        CalendarId? calendar,
        CalendarResourceId? resource,
        string kind,
        CalendarIntentPayload payload,
        string? baseETag,
        CalendarAttentionReason? reason,
        long now) =>
        transaction.Int64(
            """
            INSERT INTO calendar_change (account_id, calendar_id, resource_id, kind, payload, base_etag, state, attention_reason, attention_at, created_at)
            VALUES (@Account, @Calendar, @Resource, @Kind, @Payload, @Base, @State, @Reason, @At, @Now) RETURNING id
            """,
            ("@Account", account.Value),
            ("@Calendar", calendar?.Value),
            ("@Resource", resource?.Value),
            ("@Kind", kind),
            ("@Payload", payload.Serialize()),
            ("@Base", baseETag),
            ("@State", reason is null ? "pending" : "attention"),
            ("@Reason", reason is { } value ? ReasonName(value) : null),
            ("@At", reason is null ? null : now),
            ("@Now", now));

    private static List<StoredChange> PendingChanges(SqliteConnection connection, SqliteTransaction transaction, string condition, long key) =>
        [.. connection.Query<ChangeRow>(ChangeColumns + " WHERE " + condition + " AND state = 'pending' ORDER BY id", new { Key = key }, transaction).Select(row => row.ToStored())];

    internal static string ReasonName(CalendarAttentionReason reason) => reason switch
    {
        CalendarAttentionReason.UnsafeContent => "unsafe_content",
        CalendarAttentionReason.NotAttendee => "not_attendee",
        CalendarAttentionReason.DifferentEvent => "different_event",
        CalendarAttentionReason.NotWritable => "not_writable",
        CalendarAttentionReason.CopyDeleted => "copy_deleted",
        CalendarAttentionReason.CalendarDeleted => "calendar_deleted",
        CalendarAttentionReason.Rejected => "rejected",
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
        _ => CalendarAttentionReason.Conflicts,
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar intent {ChangeId} ({Kind}) queued for account {AccountId}")]
    private static partial void IntentQueued(ILogger logger, long changeId, long accountId, string kind);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Calendar intent {ChangeId} of account {AccountId} needs attention: {Reason}")]
    private static partial void IntentAbandoned(ILogger logger, long changeId, long accountId, CalendarAttentionReason reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar intent {ChangeId} written to the server")]
    private static partial void IntentSent(ILogger logger, long changeId);

    private sealed record ChangeRow(long Id, long Account, long? Calendar, long? Resource, string Kind, string Payload, long Attempts)
    {
        public StoredChange ToStored() => new(
            Id,
            new AccountId(Account),
            Calendar is { } calendar ? new CalendarId(calendar) : null,
            Resource is { } resource ? new CalendarResourceId(resource) : null,
            Kind,
            Payload,
            (int)Attempts);
    }

    private sealed record ProblemRow(long Id, long Account, long? Calendar, long? Resource, string Kind, string Payload, long Attempts, string Reason, long At, string? Detail);
}
