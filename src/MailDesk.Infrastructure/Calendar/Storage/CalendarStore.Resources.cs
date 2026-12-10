using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Calendar.Storage;

/// <summary>同步讀到的一個資源：網址、版本與原文（太大時沒有）。</summary>
/// <param name="Href">資源的網址（正規化的絕對網址）。</param>
/// <param name="ETag">版本。</param>
/// <param name="Content">原文；超過上限而沒有讀取時為 <see langword="null"/>。</param>
public sealed record ServerResource(Uri Href, string ETag, string? Content);

/// <summary>寫入一批伺服器的資源的結果。</summary>
/// <param name="Readable">可以解讀的資源數。</param>
/// <param name="Unreadable">無法解讀的資源數。</param>
/// <param name="TooLarge">太大而沒有讀取內容的資源數。</param>
public sealed record ServerBatchResult(int Readable, int Unreadable, int TooLarge);

public sealed partial class CalendarStore
{
    /// <summary>資源的欄位（意圖的投影與送出需要的）。</summary>
    private const string ResourceColumns =
        "SELECT id AS Id, calendar_id AS Calendar, href AS Href, etag AS ETag, content AS Content, local_content AS LocalContent, revision AS Revision, local_deleted AS LocalDeleted FROM calendar_resource";

    /// <summary>行事曆中伺服器上已有的資源與它們的版本（等待建立的新資源不在其中）。</summary>
    public Task<IReadOnlyDictionary<Uri, string>> GetKnownETagsAsync(CalendarId calendar, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync<IReadOnlyDictionary<Uri, string>>(
            (connection, transaction) => connection.Query<(string Href, string ETag)>(
                "SELECT href, etag FROM calendar_resource WHERE calendar_id = @Id AND etag IS NOT NULL",
                new { Id = calendar.Value },
                transaction).ToDictionary(row => new Uri(row.Href), row => row.ETag),
            cancellationToken);

    /// <summary>一個資源；不存在時為 <see langword="null"/>。</summary>
    public Task<StoredResource?> GetResourceAsync(CalendarResourceId resource, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync(
            (connection, transaction) => ReadResource(connection, transaction, resource.Value),
            cancellationToken);

    /// <summary>
    /// 在一個交易中寫入一批伺服器的資源：原文、版本與事件元件一起取代（一個網址一列）。
    /// 有待送出的意圖的資源，本機內容是新的原文套用這些意圖的結果（已分歧的修改不套用，待送出的刪除讓它仍不顯示）。解析在交易之外進行。
    /// </summary>
    public async Task<ServerBatchResult> WriteServerResourcesAsync(
        CalendarId calendar,
        AccountId account,
        IReadOnlyList<ServerResource> resources,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resources);
        if (resources.Count == 0)
        {
            return new ServerBatchResult(0, 0, 0);
        }

        CalendarIntentContext context = await GetIntentContextAsync(calendar, cancellationToken).ConfigureAwait(false);
        Dictionary<string, (long Resource, List<StoredChange> Changes)> pending = await PendingByHrefAsync(calendar, cancellationToken).ConfigureAwait(false);
        var prepared = new List<(ServerResource Resource, ProjectedContent Projection)>(resources.Count);
        foreach (ServerResource resource in resources)
        {
            (long id, List<StoredChange> changes) = pending.TryGetValue(resource.Href.AbsoluteUri, out (long, List<StoredChange>) found) ? found : (0L, []);
            prepared.Add((resource, CalendarResourceContent.Project(new CalendarResourceId(id), resource.Content, resource.Content is null, changes, context, _spans)));
        }

        long now = Now();
        (List<long> changed, List<long> stale) = await _writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction =>
            {
                var written = new List<long>();
                var recompute = new List<long>();
                foreach ((ServerResource resource, ProjectedContent projection) in prepared)
                {
                    bool tooLarge = projection.Display.Status == CalendarResourceStatus.TooLarge;
                    long id = WriteResource(
                        transaction,
                        calendar.Value,
                        resource.Href.AbsoluteUri,
                        resource.ETag,
                        tooLarge ? null : resource.Content,
                        projection,
                        now);
                    written.Add(id);
                    if (!PendingIds(transaction, id).SequenceEqual(projection.Pending))
                    {
                        // 讀取之後到寫入之前使用者又新增了意圖：原文已寫入，本機內容在交易之後重新投影
                        recompute.Add(id);
                    }
                }

                return (written, recompute);
            },
            cancellationToken).ConfigureAwait(false);

        foreach (long id in stale)
        {
            await RecomputeAsync(new CalendarResourceId(id), cancellationToken).ConfigureAwait(false);
        }

        RaiseResources([.. changed.Select(id => new CalendarResourceId(id))]);
        var result = new ServerBatchResult(
            prepared.Count(item => item.Projection.Display.Status == CalendarResourceStatus.Readable),
            prepared.Count(item => item.Projection.Display.Status == CalendarResourceStatus.Unreadable),
            prepared.Count(item => item.Projection.Display.Status == CalendarResourceStatus.TooLarge));
        ResourcesWritten(_logger, calendar.Value, result.Readable, result.Unreadable, result.TooLarge);
        return result;
    }

    /// <summary>
    /// 在伺服器已消失的資源：在本機刪除。它們還沒有送出的加入行事曆與寫回回覆狀態的意圖列入需要處理（副本已刪除）；
    /// 有待送出的事件編輯的意圖時保留資源、改為伺服器上沒有它，由送出逐筆判斷（刪除已經完成、修改的目標已不存在、復原可以重新建立）。
    /// 等待建立的新資源不受影響。
    /// </summary>
    public async Task<int> RemoveServerResourcesAsync(CalendarId calendar, IReadOnlyList<Uri> hrefs, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(hrefs);
        if (hrefs.Count == 0)
        {
            return 0;
        }

        long now = Now();
        string list = MailSql.JsonArray(hrefs.Select(href => href.AbsoluteUri));
        (List<long> removed, List<long> kept, int abandoned) = await _writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction =>
            {
                List<long> ids = transaction.Query(
                    "SELECT id FROM calendar_resource WHERE calendar_id = @Calendar AND etag IS NOT NULL AND href IN (SELECT value FROM json_each(@Hrefs))",
                    reader => reader.GetInt64(0),
                    ("@Calendar", calendar.Value),
                    ("@Hrefs", list));
                string idList = MailSql.JsonArray(ids);
                int marked = transaction.Execute(
                    """
                    UPDATE calendar_change SET state = 'attention', attention_reason = 'copy_deleted', attention_at = @Now
                    WHERE resource_id IN (SELECT value FROM json_each(@Ids)) AND state = 'pending' AND kind IN ('add', 'answer')
                    """,
                    ("@Now", now),
                    ("@Ids", idList));
                List<long> editing = [.. ids.Where(id => HasEditingIntents(transaction, id))];
                foreach (long id in editing)
                {
                    LeaveServer(transaction, id);
                }

                List<long> deleted = [.. ids.Except(editing)];
                transaction.Execute("DELETE FROM calendar_resource WHERE id IN (SELECT value FROM json_each(@Ids))", ("@Ids", MailSql.JsonArray(deleted)));
                return (deleted, editing, marked);
            },
            cancellationToken).ConfigureAwait(false);
        foreach (long id in kept)
        {
            await RecomputeAsync(new CalendarResourceId(id), cancellationToken).ConfigureAwait(false);
        }

        RaiseResources([.. removed.Select(id => new CalendarResourceId(id))]);
        if (abandoned > 0)
        {
            RaiseChanges();
        }

        return removed.Count + kept.Count;
    }

    /// <summary>
    /// 以目前的原文與待送出的意圖重新計算資源的本機內容與事件元件。期間有其他寫入改變了資源時重新讀取再算（最多 3 次）。
    /// </summary>
    public async Task RecomputeAsync(CalendarResourceId resource, CancellationToken cancellationToken = default)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            (StoredResource? stored, List<StoredChange> pending, CalendarIntentContext? context, bool tooLarge) = await _reader.ReadAsync(
                (connection, transaction) =>
                {
                    StoredResource? row = ReadResource(connection, transaction, resource.Value);
                    if (row is null)
                    {
                        return ((StoredResource?)null, new List<StoredChange>(), (CalendarIntentContext?)null, false);
                    }

                    bool large = connection.ExecuteScalar<string>("SELECT status FROM calendar_resource WHERE id = @Id", new { Id = resource.Value }, transaction) == "too_large"
                        && row.Content is null && row.LocalContent is null;
                    return ((StoredResource?)row, PendingChanges(connection, transaction, resource.Value), IntentContext(connection, transaction, row.Calendar.Value), large);
                },
                cancellationToken).ConfigureAwait(false);
            if (stored is null || context is null)
            {
                return;
            }

            ProjectedContent projection = CalendarResourceContent.Project(resource, stored.Content, tooLarge, pending, context, _spans);
            (string? local, bool deleted, PreparedContent display) = Displayed(stored, projection, context);
            long now = Now();
            bool written = await _writer.ExecuteAsync(
                WritePriority.Interactive,
                ChangeOrigin.LocalAction,
                transaction =>
                {
                    long? revision = transaction.Int64OrNull("SELECT revision FROM calendar_resource WHERE id = @Id", ("@Id", resource.Value));
                    if (revision != stored.Revision || !PendingIds(transaction, resource.Value).SequenceEqual(projection.Pending))
                    {
                        return false;
                    }

                    ReplaceDisplay(transaction, resource.Value, stored.Calendar.Value, local, deleted, display, now);
                    return true;
                },
                cancellationToken).ConfigureAwait(false);
            if (written)
            {
                RaiseResources([resource]);
                return;
            }
        }
    }

    /// <summary>
    /// 投影的結果要寫入的本機內容：伺服器上沒有原文而意圖都套用失敗時保留原本的本機內容（等待建立的新資源一定要有內容，
    /// 送出時再列入需要處理），原本也沒有內容時在本機隱藏。
    /// </summary>
    private (string? Local, bool Deleted, PreparedContent Display) Displayed(StoredResource stored, ProjectedContent projection, CalendarIntentContext context)
    {
        if (!projection.KeepsStoredContent)
        {
            return (projection.Local, projection.Deleted, projection.Display);
        }

        return stored.LocalContent is { } local
            ? (local, false, CalendarResourceContent.Prepare(local, context.Identities, _spans))
            : (null, true, PreparedContent.Deleted);
    }

    /// <summary>寫入（新增或取代）一個伺服器的資源，傳回它的識別碼。</summary>
    private static long WriteResource(IWriteTransaction transaction, long calendar, string href, string etag, string? content, ProjectedContent projection, long now)
    {
        PreparedContent display = projection.Display;
        long? id = transaction.Int64OrNull("SELECT id FROM calendar_resource WHERE calendar_id = @Calendar AND href = @Href", ("@Calendar", calendar), ("@Href", href));
        if (id is null)
        {
            id = transaction.Int64(
                """
                INSERT INTO calendar_resource (calendar_id, href, etag, content, local_content, local_deleted, status, uid, size, updated_at)
                VALUES (@Calendar, @Href, @ETag, @Content, @Local, @Deleted, @Status, @Uid, @Size, @Now) RETURNING id
                """,
                ("@Calendar", calendar),
                ("@Href", href),
                ("@ETag", etag),
                ("@Content", content),
                ("@Local", projection.Local),
                ("@Deleted", projection.Deleted ? 1L : 0L),
                ("@Status", CalendarResourceStatusNames.Name(display.Status)),
                ("@Uid", display.Uid),
                ("@Size", display.Size),
                ("@Now", now));
            InsertEvents(transaction, id.Value, calendar, display);
            return id.Value;
        }

        transaction.Execute("UPDATE calendar_resource SET etag = @ETag, content = @Content WHERE id = @Id", ("@ETag", etag), ("@Content", content), ("@Id", id.Value));
        ReplaceDisplay(transaction, id.Value, calendar, projection.Local, projection.Deleted, display, now);
        return id.Value;
    }

    /// <summary>取代資源顯示的內容與事件元件，版次加一。</summary>
    private static void ReplaceDisplay(IWriteTransaction transaction, long resource, long calendar, string? local, bool deleted, PreparedContent display, long now)
    {
        transaction.Execute(
            """
            UPDATE calendar_resource SET local_content = @Local, local_deleted = @Deleted, status = @Status, uid = CASE WHEN @Deleted = 1 THEN uid ELSE @Uid END,
                                         size = @Size, revision = revision + 1, updated_at = @Now
            WHERE id = @Id
            """,
            ("@Local", local),
            ("@Deleted", deleted ? 1L : 0L),
            ("@Status", CalendarResourceStatusNames.Name(display.Status)),
            ("@Uid", display.Uid),
            ("@Size", display.Size),
            ("@Now", now),
            ("@Id", resource));
        transaction.Execute("DELETE FROM calendar_event WHERE resource_id = @Id", ("@Id", resource));
        InsertEvents(transaction, resource, calendar, display);
    }

    private static void InsertEvents(IWriteTransaction transaction, long resource, long calendar, PreparedContent display)
    {
        foreach (CalendarEventRow row in display.Events)
        {
            CalendarEventComponent e = row.Component;
            transaction.Execute(
                """
                INSERT INTO calendar_event (resource_id, calendar_id, uid, recurrence_id, this_and_future, start_time, end_time, time_zone, resolved_time_zone,
                                            summary, location, description, status, transparency, organizer, attendees, my_address, my_participation,
                                            sequence, stamp, is_recurring, span_start, span_end)
                VALUES (@Resource, @Calendar, @Uid, @RecurrenceId, @ThisAndFuture, @Start, @End, @TimeZone, @Resolved,
                        @Summary, @Location, @Description, @Status, @Transparency, @Organizer, @Attendees, @MyAddress, @MyParticipation,
                        @Sequence, @Stamp, @Recurring, @SpanStart, @SpanEnd)
                """,
                ("@Resource", resource),
                ("@Calendar", calendar),
                ("@Uid", e.Uid),
                ("@RecurrenceId", CalendarTimeText.Format(e.RecurrenceId)),
                ("@ThisAndFuture", e.IsThisAndFuture ? 1L : 0L),
                ("@Start", CalendarTimeText.Format(e.Start)),
                ("@End", CalendarTimeText.Format(e.End)),
                ("@TimeZone", e.TimeZone),
                ("@Resolved", e.ResolvedTimeZone),
                ("@Summary", e.Summary),
                ("@Location", e.Location),
                ("@Description", e.Description),
                ("@Status", CalendarResourceContent.StatusName(e.Status)),
                ("@Transparency", CalendarResourceContent.TransparencyName(e.Transparency)),
                ("@Organizer", CalendarResourceContent.Organizer(e.Organizer)),
                ("@Attendees", CalendarResourceContent.Attendees(e.Attendees)),
                ("@MyAddress", e.MyParticipation is null ? null : e.MyAddress),
                ("@MyParticipation", e.MyParticipation is { } participation && e.MyAddress is not null ? CalendarResourceContent.ParticipationName(participation) : null),
                ("@Sequence", (long)e.Sequence),
                ("@Stamp", e.Stamp?.ToUnixTimeMilliseconds()),
                ("@Recurring", e.IsRecurring ? 1L : 0L),
                ("@SpanStart", row.SpanStart),
                ("@SpanEnd", row.SpanEnd));
        }
    }

    /// <summary>資源的待送出的意圖（包括以它為分割的剩下的部分的），依建立的順序。</summary>
    private static List<long> PendingIds(IWriteTransaction transaction, long resource) =>
        transaction.Query(
            "SELECT id FROM calendar_change WHERE (resource_id = @Id OR related_resource_id = @Id) AND state = 'pending' ORDER BY id",
            reader => reader.GetInt64(0),
            ("@Id", resource));

    /// <summary>資源有待送出的事件編輯的意圖（它自己的，或以它為分割的剩下的部分）。</summary>
    private static bool HasEditingIntents(IWriteTransaction transaction, long resource) =>
        transaction.Int64(
            """
            SELECT EXISTS (SELECT 1 FROM calendar_change WHERE (resource_id = @Id OR related_resource_id = @Id) AND state = 'pending'
                                                         AND kind IN ('create', 'edit', 'delete', 'split', 'restore', 'cancel'))
            """,
            ("@Id", resource)) != 0;

    /// <summary>
    /// 資源在伺服器上已不存在、但還有待送出的事件編輯的意圖：去掉版本與原文，之後的投影與送出把它當成伺服器上沒有的資源。
    /// 沒有本機內容時先標示本機已刪除，交易之後再重新投影。
    /// </summary>
    private static void LeaveServer(IWriteTransaction transaction, long resource) =>
        transaction.Execute(
            """
            UPDATE calendar_resource SET etag = NULL, content = NULL, local_deleted = CASE WHEN local_content IS NULL THEN 1 ELSE local_deleted END
            WHERE id = @Id
            """,
            ("@Id", resource));

    /// <summary>行事曆中有待送出的意圖的資源（以網址為鍵），以及它們的意圖；分割的意圖也列在剩下的部分之下。</summary>
    private Task<Dictionary<string, (long Resource, List<StoredChange> Changes)>> PendingByHrefAsync(CalendarId calendar, CancellationToken cancellationToken) =>
        _reader.ReadAsync(
            (connection, transaction) =>
            {
                var result = new Dictionary<string, (long Resource, List<StoredChange> Changes)>(StringComparer.Ordinal);
                foreach (PendingRow row in connection.Query<PendingRow>(
                    """
                    SELECT x.id AS Id, x.account_id AS Account, x.calendar_id AS Calendar, x.resource_id AS Resource, x.kind AS Kind, x.payload AS Payload,
                           x.attempts AS Attempts, x.step AS Step, x.related_resource_id AS Related, x.base_etag AS BaseETag, x.written AS Written, r.id AS Target, r.href AS Href
                    FROM calendar_change x JOIN calendar_resource r ON r.id = x.resource_id OR r.id = x.related_resource_id
                    WHERE r.calendar_id = @Calendar AND x.state = 'pending'
                    ORDER BY x.id
                    """,
                    new { Calendar = calendar.Value },
                    transaction))
                {
                    if (!result.TryGetValue(row.Href, out (long Resource, List<StoredChange> Changes) entry))
                    {
                        entry = (row.Target, []);
                        result[row.Href] = entry;
                    }

                    entry.Changes.Add(new ChangeRow(row.Id, row.Account, row.Calendar, row.Resource, row.Kind, row.Payload, row.Attempts, row.Step, row.Related, row.BaseETag, row.Written).ToStored());
                }

                return result;
            },
            cancellationToken);

    private static StoredResource? ReadResource(SqliteConnection connection, SqliteTransaction? transaction, long id) =>
        connection.QuerySingleOrDefault<ResourceRow>(ResourceColumns + " WHERE id = @Id", new { Id = id }, transaction)?.ToStored();

    [LoggerMessage(Level = LogLevel.Debug, Message = "Calendar {CalendarId}: wrote {Readable} readable, {Unreadable} unreadable and {TooLarge} too large resources")]
    private static partial void ResourcesWritten(ILogger logger, long calendarId, int readable, int unreadable, int tooLarge);

    private sealed record PendingRow(long Id, long Account, long? Calendar, long? Resource, string Kind, string Payload, long Attempts, long Step, long? Related, string? BaseETag, long Written, long Target, string Href);

    private sealed record ResourceRow(long Id, long Calendar, string Href, string? ETag, string? Content, string? LocalContent, long Revision, long LocalDeleted)
    {
        public StoredResource ToStored() => new(new CalendarResourceId(Id), new CalendarId(Calendar), new Uri(Href), ETag, Content, LocalContent, Revision) { LocalDeleted = LocalDeleted != 0 };
    }
}
