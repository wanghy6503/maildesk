using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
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
    /// 有待送出的意圖的資源，本機內容是新的原文套用這些意圖的結果。解析在交易之外進行。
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

        IReadOnlyList<string> addresses = await GetMyAddressesAsync(account, cancellationToken).ConfigureAwait(false);
        Dictionary<string, List<StoredChange>> pending = await PendingByHrefAsync(calendar, cancellationToken).ConfigureAwait(false);
        var prepared = new List<(ServerResource Resource, ProjectedContent Projection)>(resources.Count);
        foreach (ServerResource resource in resources)
        {
            List<StoredChange> changes = pending.TryGetValue(resource.Href.AbsoluteUri, out List<StoredChange>? found) ? found : [];
            prepared.Add((resource, CalendarResourceContent.Project(resource.Content, resource.Content is null, changes, addresses, _spans)));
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
                        projection.Local,
                        projection.Display,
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
    /// 在伺服器已消失的資源：在本機刪除。它們還沒有送出的意圖列入需要處理（副本已刪除）。等待建立的新資源不受影響。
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
        (List<long> removed, int abandoned) = await _writer.ExecuteAsync(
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
                    WHERE resource_id IN (SELECT value FROM json_each(@Ids)) AND state = 'pending'
                    """,
                    ("@Now", now),
                    ("@Ids", idList));
                transaction.Execute("DELETE FROM calendar_resource WHERE id IN (SELECT value FROM json_each(@Ids))", ("@Ids", idList));
                return (ids, marked);
            },
            cancellationToken).ConfigureAwait(false);
        RaiseResources([.. removed.Select(id => new CalendarResourceId(id))]);
        if (abandoned > 0)
        {
            RaiseChanges();
        }

        return removed.Count;
    }

    /// <summary>
    /// 以目前的原文與待送出的意圖重新計算資源的本機內容與事件元件。期間有其他寫入改變了資源時重新讀取再算（最多 3 次）。
    /// </summary>
    public async Task RecomputeAsync(CalendarResourceId resource, CancellationToken cancellationToken = default)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            (StoredResource? stored, List<StoredChange> pending, IReadOnlyList<string> addresses, bool tooLarge) = await _reader.ReadAsync(
                (connection, transaction) =>
                {
                    StoredResource? row = ReadResource(connection, transaction, resource.Value);
                    if (row is null)
                    {
                        return ((StoredResource?)null, new List<StoredChange>(), (IReadOnlyList<string>)[], false);
                    }

                    long account = connection.ExecuteScalar<long>("SELECT account_id FROM calendar WHERE id = @Id", new { Id = row.Calendar.Value }, transaction);
                    bool large = connection.ExecuteScalar<string>("SELECT status FROM calendar_resource WHERE id = @Id", new { Id = resource.Value }, transaction) == "too_large"
                        && row.Content is null && row.LocalContent is null;
                    return ((StoredResource?)row, PendingChanges(connection, transaction, "resource_id = @Key", resource.Value), MyAddresses(connection, transaction, account), large);
                },
                cancellationToken).ConfigureAwait(false);
            if (stored is null)
            {
                return;
            }

            ProjectedContent projection = CalendarResourceContent.Project(stored.Content, tooLarge, pending, addresses, _spans);

            // 等待建立的新資源一定要有本機內容：投影失敗時保留原本的內容，送出時再列入需要處理
            string? local = stored.Content is null && projection.Local is null ? stored.LocalContent : projection.Local;
            PreparedContent display = stored.Content is null && projection.Local is null && local is not null
                ? CalendarResourceContent.Prepare(local, addresses, _spans)
                : projection.Display;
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

                    ReplaceDisplay(transaction, resource.Value, stored.Calendar.Value, local, display, now);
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

    /// <summary>寫入（新增或取代）一個伺服器的資源，傳回它的識別碼。</summary>
    private static long WriteResource(IWriteTransaction transaction, long calendar, string href, string etag, string? content, string? local, PreparedContent display, long now)
    {
        long? id = transaction.Int64OrNull("SELECT id FROM calendar_resource WHERE calendar_id = @Calendar AND href = @Href", ("@Calendar", calendar), ("@Href", href));
        if (id is null)
        {
            id = transaction.Int64(
                """
                INSERT INTO calendar_resource (calendar_id, href, etag, content, local_content, status, uid, size, updated_at)
                VALUES (@Calendar, @Href, @ETag, @Content, @Local, @Status, @Uid, @Size, @Now) RETURNING id
                """,
                ("@Calendar", calendar),
                ("@Href", href),
                ("@ETag", etag),
                ("@Content", content),
                ("@Local", local),
                ("@Status", CalendarResourceStatusNames.Name(display.Status)),
                ("@Uid", display.Uid),
                ("@Size", display.Size),
                ("@Now", now));
            InsertEvents(transaction, id.Value, calendar, display);
            return id.Value;
        }

        transaction.Execute("UPDATE calendar_resource SET etag = @ETag, content = @Content WHERE id = @Id", ("@ETag", etag), ("@Content", content), ("@Id", id.Value));
        ReplaceDisplay(transaction, id.Value, calendar, local, display, now);
        return id.Value;
    }

    /// <summary>取代資源顯示的內容與事件元件，版次加一。</summary>
    private static void ReplaceDisplay(IWriteTransaction transaction, long resource, long calendar, string? local, PreparedContent display, long now)
    {
        transaction.Execute(
            """
            UPDATE calendar_resource SET local_content = @Local, status = @Status, uid = @Uid, size = @Size, revision = revision + 1, updated_at = @Now
            WHERE id = @Id
            """,
            ("@Local", local),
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

    private static List<long> PendingIds(IWriteTransaction transaction, long resource) =>
        transaction.Query("SELECT id FROM calendar_change WHERE resource_id = @Id AND state = 'pending' ORDER BY id", reader => reader.GetInt64(0), ("@Id", resource));

    private Task<Dictionary<string, List<StoredChange>>> PendingByHrefAsync(CalendarId calendar, CancellationToken cancellationToken) =>
        _reader.ReadAsync(
            (connection, transaction) =>
            {
                var result = new Dictionary<string, List<StoredChange>>(StringComparer.Ordinal);
                foreach (PendingRow row in connection.Query<PendingRow>(
                    """
                    SELECT x.id AS Id, x.account_id AS Account, x.calendar_id AS Calendar, x.resource_id AS Resource, x.kind AS Kind, x.payload AS Payload,
                           x.attempts AS Attempts, r.href AS Href
                    FROM calendar_change x JOIN calendar_resource r ON r.id = x.resource_id
                    WHERE r.calendar_id = @Calendar AND x.state = 'pending'
                    ORDER BY x.id
                    """,
                    new { Calendar = calendar.Value },
                    transaction))
                {
                    if (!result.TryGetValue(row.Href, out List<StoredChange>? list))
                    {
                        list = [];
                        result[row.Href] = list;
                    }

                    list.Add(new ChangeRow(row.Id, row.Account, row.Calendar, row.Resource, row.Kind, row.Payload, row.Attempts).ToStored());
                }

                return result;
            },
            cancellationToken);

    private static StoredResource? ReadResource(SqliteConnection connection, SqliteTransaction transaction, long id) =>
        connection.QuerySingleOrDefault<ResourceRow>(
            "SELECT id AS Id, calendar_id AS Calendar, href AS Href, etag AS ETag, content AS Content, local_content AS LocalContent, revision AS Revision FROM calendar_resource WHERE id = @Id",
            new { Id = id },
            transaction)?.ToStored();

    [LoggerMessage(Level = LogLevel.Debug, Message = "Calendar {CalendarId}: wrote {Readable} readable, {Unreadable} unreadable and {TooLarge} too large resources")]
    private static partial void ResourcesWritten(ILogger logger, long calendarId, int readable, int unreadable, int tooLarge);

    private sealed record PendingRow(long Id, long Account, long? Calendar, long? Resource, string Kind, string Payload, long Attempts, string Href);

    private sealed record ResourceRow(long Id, long Calendar, string Href, string? ETag, string? Content, string? LocalContent, long Revision)
    {
        public StoredResource ToStored() => new(new CalendarResourceId(Id), new CalendarId(Calendar), new Uri(Href), ETag, Content, LocalContent, Revision);
    }
}
