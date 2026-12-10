using System.Text.Json;
using Dapper;
using MailDesk.Core.Accounts.Providers;
using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Calendar.Editing;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Calendar.Storage;

/// <summary>編輯一個資源時看到的狀態：資源、所在的行事曆、資源中第一個事件的 <c>UID</c>、是否有待送出的意圖與套用意圖的情境。</summary>
/// <param name="Resource">資源。</param>
/// <param name="Calendar">所在的行事曆。</param>
/// <param name="Uid">資源中第一個事件的 <c>UID</c>；無法解讀時為 <see langword="null"/>。</param>
/// <param name="HasUnsyncedChange">有待送出的意圖。</param>
/// <param name="Context">套用意圖的情境。</param>
public sealed record CalendarResourceView(StoredResource Resource, StoredCalendar Calendar, string? Uid, bool HasUnsyncedChange, CalendarIntentContext Context)
{
    /// <summary>本機顯示的內容；本機已刪除時為 <see langword="null"/>。</summary>
    public string? Display => Resource.Display;
}

/// <summary>要在本機建立的新資源（分割的剩下的部分）：名稱與本機內容。</summary>
/// <param name="Name">資源的名稱（亂數產生）。</param>
/// <param name="Text">本機內容。</param>
public sealed record CalendarNewResource(string Name, string Text);

/// <summary>在資源上排入一筆事件編輯的決定：排入（種類與內容，分割另有剩下的部分），或不排入（結果說明原因）。</summary>
/// <param name="Outcome">結果；排入時是 <see cref="CalendarEditOutcome.Queued"/>。</param>
/// <param name="Kind">意圖的種類；不排入時為 <see langword="null"/>。</param>
/// <param name="Payload">意圖的內容；不排入時為 <see langword="null"/>。</param>
/// <param name="Remainder">分割的剩下的部分；其他種類為 <see langword="null"/>。</param>
public sealed record CalendarEditDecision(CalendarEditOutcome Outcome, string? Kind = null, string? Payload = null, CalendarNewResource? Remainder = null)
{
    public static CalendarEditDecision Refuse(CalendarEditOutcome outcome) => new(outcome);

    public static CalendarEditDecision Queue(string kind, string payload, CalendarNewResource? remainder = null) => new(CalendarEditOutcome.Queued, kind, payload, remainder);
}

/// <summary>排入事件編輯的結果：決定時看到的狀態、新的意圖，以及動作之後本機顯示的內容（復原堆疊的快照）。</summary>
/// <param name="Outcome">結果。</param>
/// <param name="View">決定時看到的狀態；資源不存在時為 <see langword="null"/>。</param>
public sealed record CalendarQueuedEdit(CalendarEditOutcome Outcome, CalendarResourceView? View)
{
    /// <summary>新的意圖；沒有排入時為 <see langword="null"/>。</summary>
    public CalendarChangeId? Change { get; init; }

    /// <summary>新的意圖所在的資源（新資源時是新的識別碼）。</summary>
    public CalendarResourceId? Resource { get; init; }

    /// <summary>動作之前本機顯示的內容；不存在時為 <see langword="null"/>。</summary>
    public string? Before { get; init; }

    /// <summary>動作之後本機顯示的內容；本機已刪除時為 <see langword="null"/>。</summary>
    public string? After { get; init; }

    /// <summary>分割的剩下的部分（新資源）；其他種類為 <see langword="null"/>。</summary>
    public CalendarResourceId? Remainder { get; init; }

    /// <summary>剩下的部分的網址；其他種類為 <see langword="null"/>。</summary>
    public Uri? RemainderHref { get; init; }

    /// <summary>剩下的部分的本機內容；其他種類為 <see langword="null"/>。</summary>
    public string? RemainderText { get; init; }
}

/// <summary>一筆事件編輯的寫入在伺服器上確認：資源在伺服器上的內容（刪除時為 <see langword="null"/>），復原堆疊以它更新快照。</summary>
public sealed class CalendarWriteConfirmedEventArgs(CalendarChangeId change, CalendarResourceId resource, Uri href, string? content) : EventArgs
{
    public CalendarChangeId Change { get; } = change;

    public CalendarResourceId Resource { get; } = resource;

    public Uri Href { get; } = href;

    public string? Content { get; } = content;
}

public sealed partial class CalendarStore
{
    /// <summary>提醒數量的上限沒有回報時使用的值。</summary>
    public const int DefaultMaxAlarms = 5;

    /// <summary>事件編輯的寫入（或早已套用）在伺服器上確認時引發；可能在任何執行緒上引發。</summary>
    public event EventHandler<CalendarWriteConfirmedEventArgs>? WriteConfirmed;

    /// <summary>確認寫入時記錄了要寄的邀請時引發（寄送服務據此處理待寄的記錄）；可能在任何執行緒上引發。</summary>
    public event EventHandler? InvitationsRecorded;

    /// <summary>行事曆的意圖情境；行事曆不存在時不可寫入。</summary>
    public Task<CalendarIntentContext> GetIntentContextAsync(CalendarId calendar, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync((connection, transaction) => IntentContext(connection, transaction, calendar.Value), cancellationToken);

    /// <summary>編輯一個資源時看到的狀態；資源不存在時為 <see langword="null"/>。</summary>
    public Task<CalendarResourceView?> GetResourceViewAsync(CalendarResourceId resource, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync((connection, transaction) => View(connection, transaction, resource.Value), cancellationToken);

    /// <summary>行事曆中網址是 <paramref name="href"/> 的資源；沒有時為 <see langword="null"/>。</summary>
    public Task<CalendarResourceId?> FindResourceAsync(CalendarId calendar, Uri href, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(href);
        return _reader.ReadAsync(
            (connection, transaction) => connection.ExecuteScalar<long?>(
                "SELECT id FROM calendar_resource WHERE calendar_id = @Calendar AND href = @Href",
                new { Calendar = calendar.Value, Href = href.AbsoluteUri },
                transaction) is { } id ? new CalendarResourceId(id) : (CalendarResourceId?)null,
            cancellationToken);
    }

    /// <summary>
    /// 新增以新資源開始的意圖（建立事件，或復原時重新建立已不在本機的資源）：在一個交易中建立等待建立的資源
    /// （網址是 <paramref name="href"/>，本機內容是意圖投影的結果）與一筆待送出的意圖。意圖沒有產生內容時不寫入。
    /// </summary>
    public async Task<CalendarQueuedEdit> QueueNewResourceAsync(StoredCalendar calendar, Uri href, string kind, string payload, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        ArgumentNullException.ThrowIfNull(href);
        CalendarIntentContext context = await GetIntentContextAsync(calendar.Id, cancellationToken).ConfigureAwait(false);
        var change = new StoredChange(long.MaxValue, calendar.Account, calendar.Id, null, kind, payload, 0);
        ProjectedContent projection = CalendarResourceContent.Project(default, null, false, [change], context, _spans);
        if (projection.Local is not { } text)
        {
            return new CalendarQueuedEdit(CalendarEditOutcome.UnsafeContent, null);
        }

        PreparedContent display = projection.Display;
        long now = Now();
        (long changeId, long resource) = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                long id = InsertUncreated(transaction, calendar.Id.Value, href.AbsoluteUri, text, display, now);
                return (InsertChange(transaction, calendar.Account, calendar.Id, new CalendarResourceId(id), kind, payload, null, null, now), id);
            },
            cancellationToken).ConfigureAwait(false);
        IntentQueued(_logger, changeId, calendar.Account.Value, kind);
        RaiseResources([new CalendarResourceId(resource)]);
        RaiseChanges();
        return new CalendarQueuedEdit(CalendarEditOutcome.Queued, null)
        {
            Change = new CalendarChangeId(changeId),
            Resource = new CalendarResourceId(resource),
            After = text,
        };
    }

    /// <summary>
    /// 在既有的資源上新增一筆事件編輯的意圖：<paramref name="decide"/> 在本機顯示的內容上決定要不要排入（每次嘗試以當時的內容重新決定），
    /// 排入時在一個交易中新增意圖（分割另外建立剩下的部分的新資源）並更新資源的本機內容（原文套用所有待送出的意圖，包含這一筆）。
    /// 期間資源被其他寫入改變時重新計算（最多 3 次）。資源不存在時是 <see cref="CalendarEditOutcome.EventNotFound"/>。
    /// </summary>
    public async Task<CalendarQueuedEdit> QueueEditAsync(CalendarResourceId resource, Func<CalendarResourceView, CalendarEditDecision> decide, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(decide);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            (CalendarResourceView? view, List<StoredChange> pending) = await _reader.ReadAsync(
                (connection, transaction) =>
                {
                    CalendarResourceView? found = View(connection, transaction, resource.Value);
                    return (found, found is null ? [] : PendingChanges(connection, transaction, resource.Value));
                },
                cancellationToken).ConfigureAwait(false);
            if (view is null)
            {
                return new CalendarQueuedEdit(CalendarEditOutcome.EventNotFound, null);
            }

            CalendarEditDecision decision = decide(view);
            if (decision is not { Outcome: CalendarEditOutcome.Queued, Kind: { } kind, Payload: { } payload })
            {
                return new CalendarQueuedEdit(decision.Outcome, view);
            }

            StoredResource stored = view.Resource;
            var added = new StoredChange(long.MaxValue, view.Calendar.Account, view.Calendar.Id, resource, kind, payload, 0)
            {
                RelatedResource = decision.Remainder is null ? null : new CalendarResourceId(-1),
            };
            ProjectedContent projection = CalendarResourceContent.Project(resource, stored.Content, false, [.. pending, added], view.Context, _spans);
            (string? local, bool deleted, PreparedContent display) = Displayed(stored, projection, view.Context);
            PreparedContent? remainderDisplay = decision.Remainder is { } remainder ? CalendarResourceContent.Prepare(remainder.Text, view.Context.Identities, _spans) : null;
            Uri? remainderHref = decision.Remainder is { } named ? NewResourceHref(view.Calendar.Href, named.Name) : null;
            long now = Now();
            (long Change, long? Related)? written = await _writer.ExecuteAsync(
                WritePriority.Interactive,
                ChangeOrigin.LocalAction,
                transaction =>
                {
                    long? revision = transaction.Int64OrNull("SELECT revision FROM calendar_resource WHERE id = @Id", ("@Id", resource.Value));
                    if (revision != stored.Revision || !PendingIds(transaction, resource.Value).SequenceEqual(projection.Pending.Take(pending.Count)))
                    {
                        return ((long, long?)?)null;
                    }

                    long? related = remainderHref is { } href && decision.Remainder is { } part && remainderDisplay is { } shown
                        ? InsertUncreated(transaction, view.Calendar.Id.Value, href.AbsoluteUri, part.Text, shown, now)
                        : null;
                    long id = InsertChange(
                        transaction,
                        view.Calendar.Account,
                        view.Calendar.Id,
                        resource,
                        kind,
                        payload,
                        stored.ETag,
                        null,
                        now,
                        related is { } value ? new CalendarResourceId(value) : null);
                    ReplaceDisplay(transaction, resource.Value, view.Calendar.Id.Value, local, deleted, display, now);
                    return (id, related);
                },
                cancellationToken).ConfigureAwait(false);
            if (written is { } done)
            {
                IntentQueued(_logger, done.Change, view.Calendar.Account.Value, kind);
                RaiseResources(done.Related is { } other ? [resource, new CalendarResourceId(other)] : [resource]);
                RaiseChanges();
                return new CalendarQueuedEdit(CalendarEditOutcome.Queued, view)
                {
                    Change = new CalendarChangeId(done.Change),
                    Resource = resource,
                    Before = view.Display,
                    After = deleted ? null : local ?? stored.Content,
                    Remainder = done.Related is { } created ? new CalendarResourceId(created) : null,
                    RemainderHref = remainderHref,
                    RemainderText = decision.Remainder?.Text,
                };
            }
        }

        throw new InvalidOperationException("The calendar resource kept changing while the edit was queued.");
    }

    /// <summary>
    /// 事件編輯的寫入已在伺服器上完成：在一個交易中以伺服器確認的網址、版本與原文更新資源、刪除意圖，並記錄 <paramref name="plan"/> 決定的邀請
    /// （在這個交易中呼叫），再重新投影其他待送出的意圖。意圖已不存在（例如同時被放棄）時不記錄邀請。
    /// </summary>
    public async Task ConfirmWrittenAsync(
        CalendarChangeId change,
        CalendarResourceId resource,
        Uri href,
        string etag,
        string content,
        Func<IReadOnlyList<CalendarInvitationPlan>>? plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(href);
        long now = Now();
        (long? related, bool relatedGone, int invitations) = await _writer.ExecuteAsync(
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
                return Settle(transaction, change, plan, now);
            },
            cancellationToken).ConfigureAwait(false);
        IntentSent(_logger, change.Value);
        await RecomputeAsync(resource, cancellationToken).ConfigureAwait(false);
        await AfterResourceChangeAsync(related, relatedGone, cancellationToken).ConfigureAwait(false);
        RaiseChanges();
        WriteConfirmed?.Invoke(this, new CalendarWriteConfirmedEventArgs(change, resource, href, content));
        RaiseInvitations(invitations);
    }

    /// <summary>
    /// 早已套用：伺服器上的內容已經是這筆意圖的結果，不寫入、不記錄邀請，只刪除意圖並重新投影。
    /// </summary>
    public async Task ConfirmUnchangedAsync(CalendarChangeId change, CalendarResourceId? resource, CancellationToken cancellationToken = default)
    {
        (long? related, bool relatedGone, _) = await _writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction => Settle(transaction, change, null, Now()),
            cancellationToken).ConfigureAwait(false);
        IntentSent(_logger, change.Value);
        StoredResource? stored = null;
        if (resource is { } id)
        {
            bool gone = await _writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, transaction => RemoveOrphan(transaction, id.Value), cancellationToken).ConfigureAwait(false);
            await AfterResourceChangeAsync(id.Value, gone, cancellationToken).ConfigureAwait(false);
            stored = gone ? null : await GetResourceAsync(id, cancellationToken).ConfigureAwait(false);
        }

        await AfterResourceChangeAsync(related, relatedGone, cancellationToken).ConfigureAwait(false);
        RaiseChanges();
        if (stored is not null)
        {
            WriteConfirmed?.Invoke(this, new CalendarWriteConfirmedEventArgs(change, stored.Id, stored.Href, stored.ETag is null ? null : stored.Content));
        }
    }

    /// <summary>
    /// 刪除資源已在伺服器上完成（或伺服器上已經沒有它）：在一個交易中刪除意圖並記錄邀請；資源還有其他待送出的意圖時保留它、
    /// 改為伺服器上沒有它（例如之後的復原要重新建立），否則刪除它。
    /// </summary>
    public async Task ConfirmDeletedAsync(CalendarChangeId change, CalendarResourceId resource, Func<IReadOnlyList<CalendarInvitationPlan>>? plan, CancellationToken cancellationToken = default)
    {
        long now = Now();
        (Uri? href, bool removed, long? related, bool relatedGone, int invitations) = await _writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction =>
            {
                string? address = transaction.Query("SELECT href FROM calendar_resource WHERE id = @Id", reader => reader.GetString(0), ("@Id", resource.Value)).FirstOrDefault();
                (long? other, bool otherGone, int recorded) = Settle(transaction, change, plan, now);
                bool keep = transaction.Int64(
                    "SELECT EXISTS (SELECT 1 FROM calendar_change WHERE (resource_id = @Id OR related_resource_id = @Id) AND state = 'pending')",
                    ("@Id", resource.Value)) != 0;
                if (keep)
                {
                    LeaveServer(transaction, resource.Value);
                }
                else
                {
                    transaction.Execute("DELETE FROM calendar_resource WHERE id = @Id", ("@Id", resource.Value));
                }

                return (address is null ? null : new Uri(address), !keep, other, otherGone, recorded);
            },
            cancellationToken).ConfigureAwait(false);
        IntentSent(_logger, change.Value);
        await AfterResourceChangeAsync(resource.Value, removed, cancellationToken).ConfigureAwait(false);
        await AfterResourceChangeAsync(related, relatedGone, cancellationToken).ConfigureAwait(false);
        RaiseChanges();
        if (href is not null)
        {
            WriteConfirmed?.Invoke(this, new CalendarWriteConfirmedEventArgs(change, resource, href, null));
        }

        RaiseInvitations(invitations);
    }

    /// <summary>
    /// 分割的第一步完成（剩下的部分已在伺服器上建立）：在一個交易中記錄步驟、以伺服器確認的網址、版本與原文更新剩下的部分並記錄它的邀請。
    /// </summary>
    public async Task RecordSplitCreatedAsync(
        CalendarChangeId change,
        CalendarResourceId remainder,
        Uri href,
        string etag,
        string content,
        Func<IReadOnlyList<CalendarInvitationPlan>>? plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(href);
        long now = Now();
        int invitations = await _writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction =>
            {
                transaction.Execute(
                    "UPDATE calendar_resource SET href = @Href, etag = @ETag, content = @Content WHERE id = @Id",
                    ("@Href", href.AbsoluteUri),
                    ("@ETag", etag),
                    ("@Content", content),
                    ("@Id", remainder.Value));
                long? account = transaction.Int64OrNull("UPDATE calendar_change SET step = 1, attempts = 0 WHERE id = @Id RETURNING account_id", ("@Id", change.Value));
                return account is { } owner ? RecordInvitations(transaction, owner, change, plan, now) : 0;
            },
            cancellationToken).ConfigureAwait(false);
        SplitCreated(_logger, change.Value);
        await RecomputeAsync(remainder, cancellationToken).ConfigureAwait(false);
        RaiseChanges();
        WriteConfirmed?.Invoke(this, new CalendarWriteConfirmedEventArgs(change, remainder, href, content));
        RaiseInvitations(invitations);
    }

    /// <summary>
    /// 資源在伺服器上已不存在（條件寫入回 404）：去掉版本與原文、保留資源，讓待送出的意圖以伺服器上沒有它繼續判斷，再重新投影。
    /// </summary>
    public async Task LeaveServerAsync(CalendarResourceId resource, CancellationToken cancellationToken = default)
    {
        await _writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction => LeaveServer(transaction, resource.Value),
            cancellationToken).ConfigureAwait(false);
        await RecomputeAsync(resource, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 已分歧的意圖改為以我的修改覆寫：內容帶上強制，回到待送出（連續衝突的輪數歸零）並重新投影。意圖不存在、不是已分歧，
    /// 或目標已不存在（衝突的欄位是空的，覆寫也不會重新建立）時不做任何事。
    /// </summary>
    /// <returns>回到待送出的意圖的帳號；沒有改變時為 <see langword="null"/>。</returns>
    public async Task<AccountId?> OverwriteAsync(CalendarChangeId change, CancellationToken cancellationToken = default)
    {
        StoredProblem? problem = (await GetProblemsAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(item => item.Change.Id == change.Value);
        if (problem is not { Reason: CalendarAttentionReason.Diverged, DivergedFields.Count: > 0 })
        {
            return null;
        }

        string? forced;
        try
        {
            forced = CalendarEditIntents.WithForce(problem.Change.Kind, problem.Change.Payload);
        }
        catch (JsonException)
        {
            return null;
        }

        if (forced is null)
        {
            return null;
        }

        bool updated = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => transaction.Execute(
                """
                UPDATE calendar_change SET payload = @Payload, state = 'pending', attention_reason = NULL, attention_at = NULL, diverged_fields = NULL, attempts = 0
                WHERE id = @Id AND state = 'attention' AND attention_reason = 'diverged'
                """,
                ("@Payload", forced),
                ("@Id", change.Value)) > 0,
            cancellationToken).ConfigureAwait(false);
        if (!updated)
        {
            return null;
        }

        IntentOverwriting(_logger, change.Value);
        await AfterResourceChangeAsync(problem.Change.Resource?.Value, false, cancellationToken).ConfigureAwait(false);
        await AfterResourceChangeAsync(problem.Change.RelatedResource?.Value, false, cancellationToken).ConfigureAwait(false);
        RaiseChanges();
        return problem.Change.Account;
    }

    /// <summary>
    /// 行事曆的意圖情境：帳號的身分；我的位址另加行事曆使用者位址；主辦人是帳號的身分（名稱與位址）；擁有者是自己、不是唯讀、
    /// 能力描述允許寫入時可寫入；提醒的上限取能力描述（沒有時 5 個）；Google 的行事曆移除所有提醒時寫入佔位。行事曆不存在時不可寫入。
    /// </summary>
    internal static CalendarIntentContext IntentContext(SqliteConnection connection, SqliteTransaction? transaction, long calendar)
    {
        ContextRow? row = connection.QuerySingleOrDefault<ContextRow>(
            """
            SELECT c.account_id AS Account, c.href AS Href, c.user_addresses AS UserAddresses, c.is_read_only AS ReadOnly, c.ownership AS Ownership,
                   c.capabilities AS Capabilities, a.address AS Address, a.display_name AS DisplayName,
                   (SELECT i.display_name FROM identity i WHERE i.account_id = a.id AND i.is_account = 1 ORDER BY i.id LIMIT 1) AS IdentityName
            FROM calendar c JOIN account a ON a.id = c.account_id
            WHERE c.id = @Id
            """,
            new { Id = calendar },
            transaction);
        if (row is null)
        {
            return new CalendarIntentContext([], new CalendarEditContext([], null, default, CalendarWritable: false));
        }

        IReadOnlyList<string> identities = MyAddresses(connection, transaction, row.Account);
        List<string> mine = [.. identities];
        foreach (string address in UserAddresses(row.UserAddresses))
        {
            if (!mine.Contains(address, StringComparer.OrdinalIgnoreCase))
            {
                mine.Add(address);
            }
        }

        CalendarCapabilities capabilities = CalendarCapabilities.Parse(row.Capabilities);
        bool writable = ParseOwnership(row.Ownership) == CalendarOwnership.Mine && row.ReadOnly == 0 && capabilities.CanWrite;
        string name = string.IsNullOrWhiteSpace(row.IdentityName) ? row.DisplayName : row.IdentityName;
        var organizer = new InvitePerson(string.IsNullOrWhiteSpace(name) ? null : name, row.Address);
        return new CalendarIntentContext(
            identities,
            new CalendarEditContext(mine, organizer, default, writable, capabilities.MaxAlarms ?? DefaultMaxAlarms, IsGoogle(new Uri(row.Href))));
    }

    /// <summary>Google 的行事曆：沒有提醒時伺服器會套用它自己的預設提醒，所以提醒全部移除時要寫入佔位。</summary>
    internal static bool IsGoogle(Uri calendar) =>
        MailProviders.Google.CalendarServer is { } server && string.Equals(calendar.Host, server.Host, StringComparison.OrdinalIgnoreCase);

    /// <summary>確認的共同部分：刪除意圖並記錄邀請，事件編輯的意圖的剩下的部分沒有人參照時刪除。</summary>
    private static (long? Related, bool RelatedGone, int Invitations) Settle(IWriteTransaction transaction, CalendarChangeId change, Func<IReadOnlyList<CalendarInvitationPlan>>? plan, long now)
    {
        (long Account, long? Related)? row = transaction.Query(
            "SELECT account_id, related_resource_id FROM calendar_change WHERE id = @Id",
            reader => ((long, long?)?)(reader.GetInt64(0), reader.Int64OrNull(1)),
            ("@Id", change.Value)).FirstOrDefault();
        if (row is not { } found)
        {
            return (null, false, 0);
        }

        transaction.Execute("DELETE FROM calendar_change WHERE id = @Id", ("@Id", change.Value));
        int invitations = RecordInvitations(transaction, found.Account, change, plan, now);
        return (found.Related, found.Related is { } related && RemoveOrphan(transaction, related), invitations);
    }

    /// <summary>在確認的交易中呼叫規劃者並記錄要寄的邀請（沒有收件者的略過）；傳回記錄的數量。</summary>
    private static int RecordInvitations(IWriteTransaction transaction, long account, CalendarChangeId change, Func<IReadOnlyList<CalendarInvitationPlan>>? plan, long now)
    {
        if (plan is null)
        {
            return 0;
        }

        int recorded = 0;
        foreach (CalendarInvitationPlan invitation in plan())
        {
            if (invitation.Recipients.Count == 0)
            {
                continue;
            }

            transaction.Execute(
                """
                INSERT INTO calendar_invitation (account_id, change_id, method, recipients, calendar_text, subject, summary, state, created_at)
                VALUES (@Account, @Change, @Method, @Recipients, @Calendar, @Subject, @Summary, 'pending', @Now)
                """,
                ("@Account", account),
                ("@Change", change.Value),
                ("@Method", MethodName(invitation.Method)),
                ("@Recipients", JsonSerializer.Serialize(invitation.Recipients)),
                ("@Calendar", invitation.CalendarText),
                ("@Subject", invitation.Subject),
                ("@Summary", invitation.Summary),
                ("@Now", now));
            recorded++;
        }

        return recorded;
    }

    /// <summary>邀請的方法在資料表中的名稱。</summary>
    internal static string MethodName(CalendarInvitationMethod method) => method switch
    {
        CalendarInvitationMethod.Request => "request",
        CalendarInvitationMethod.Cancel => "cancel",
        CalendarInvitationMethod.Counter => "counter",
        CalendarInvitationMethod.DeclineCounter => "declinecounter",
        _ => throw new ArgumentOutOfRangeException(nameof(method), method, null),
    };

    /// <summary>等待建立的新資源：網址、本機內容與它的事件元件；傳回識別碼。</summary>
    private static long InsertUncreated(IWriteTransaction transaction, long calendar, string href, string text, PreparedContent display, long now)
    {
        long id = transaction.Int64(
            """
            INSERT INTO calendar_resource (calendar_id, href, local_content, status, uid, size, updated_at)
            VALUES (@Calendar, @Href, @Local, @Status, @Uid, @Size, @Now) RETURNING id
            """,
            ("@Calendar", calendar),
            ("@Href", href),
            ("@Local", text),
            ("@Status", CalendarResourceStatusNames.Name(display.Status)),
            ("@Uid", display.Uid),
            ("@Size", display.Size),
            ("@Now", now));
        InsertEvents(transaction, id, calendar, display);
        return id;
    }

    private static CalendarResourceView? View(SqliteConnection connection, SqliteTransaction? transaction, long id)
    {
        StoredResource? resource = ReadResource(connection, transaction, id);
        if (resource is null)
        {
            return null;
        }

        StoredCalendar calendar = connection.QuerySingle<CalendarRow>(CalendarColumns + " WHERE id = @Id", new { Id = resource.Calendar.Value }, transaction).ToStored();
        string? uid = connection.ExecuteScalar<string?>("SELECT uid FROM calendar_resource WHERE id = @Id", new { Id = id }, transaction);
        bool unsynced = connection.ExecuteScalar<long>(
            "SELECT EXISTS (SELECT 1 FROM calendar_change WHERE (resource_id = @Id OR related_resource_id = @Id) AND state = 'pending')",
            new { Id = id },
            transaction) != 0;
        return new CalendarResourceView(resource, calendar, uid, unsynced, IntentContext(connection, transaction, calendar.Id.Value));
    }

    /// <summary>行事曆中名為 <paramref name="name"/> 的新資源的網址（名稱跳脫後成為集合下的單一路徑段）。</summary>
    internal static Uri NewResourceHref(Uri calendar, string name) => new(DavCollection(calendar), Uri.EscapeDataString(name));

    /// <summary>集合的網址（以斜線結尾），新資源的網址以它為基準。</summary>
    private static Uri DavCollection(Uri calendar) =>
        calendar.AbsoluteUri.EndsWith('/') ? calendar : new Uri(calendar.AbsoluteUri + "/");

    private static IEnumerable<string> UserAddresses(string? json)
    {
        try
        {
            return (json is null ? null : JsonSerializer.Deserialize<string[]>(json))?.Where(address => !string.IsNullOrWhiteSpace(address)) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private void RaiseInvitations(int recorded)
    {
        if (recorded > 0)
        {
            InvitationsRecorded?.Invoke(this, EventArgs.Empty);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar intent {ChangeId}: the remainder of the split was created")]
    private static partial void SplitCreated(ILogger logger, long changeId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar intent {ChangeId} will overwrite the diverged event")]
    private static partial void IntentOverwriting(ILogger logger, long changeId);

    // 以屬性對應欄位：有計算出來的欄位（主辦人的名稱），沒有任何一列時以建構函式對應會因型別不符而擲出例外
#pragma warning disable CA1812 // 由 Dapper 以反射建立
    private sealed class ContextRow
    {
        public long Account { get; init; }

        public string Href { get; init; } = string.Empty;

        public string? UserAddresses { get; init; }

        public long ReadOnly { get; init; }

        public string Ownership { get; init; } = string.Empty;

        public string Capabilities { get; init; } = "{}";

        public string Address { get; init; } = string.Empty;

        public string DisplayName { get; init; } = string.Empty;

        public string? IdentityName { get; init; }
    }
#pragma warning restore CA1812
}
