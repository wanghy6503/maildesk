using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Calendar.Storage;

public sealed partial class CalendarStore
{
    private const string CalendarColumns =
        """
        SELECT id AS Id, account_id AS Account, href AS Href, name AS Name, server_color AS ServerColor, is_read_only AS ReadOnly,
               ownership AS Ownership, capabilities AS Capabilities, sync_token AS SyncToken, ctag AS CTag, sync_report AS SyncReport,
               last_synced_at AS LastSyncedAt, sort_order AS SortOrder
        FROM calendar
        """;

    /// <summary>帳號的行事曆，依排列。</summary>
    public Task<IReadOnlyList<StoredCalendar>> GetCalendarsAsync(AccountId account, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync<IReadOnlyList<StoredCalendar>>(
            (connection, transaction) => [.. connection.Query<CalendarRow>(
                CalendarColumns + " WHERE account_id = @Account ORDER BY sort_order, id",
                new { Account = account.Value },
                transaction).Select(row => row.ToStored())],
            cancellationToken);

    /// <summary>一個行事曆；不存在時為 <see langword="null"/>。</summary>
    public Task<StoredCalendar?> GetCalendarAsync(CalendarId calendar, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync(
            (connection, transaction) => connection.QuerySingleOrDefault<CalendarRow>(
                CalendarColumns + " WHERE id = @Id",
                new { Id = calendar.Value },
                transaction)?.ToStored(),
            cancellationToken);

    /// <summary>所有帳號的行事曆，依帳號的排列與行事曆的排列（行事曆清單）。</summary>
    internal Task<IReadOnlyList<StoredCalendar>> GetAllCalendarsAsync(CancellationToken cancellationToken) =>
        _reader.ReadAsync<IReadOnlyList<StoredCalendar>>(
            (connection, transaction) => [.. connection.Query<CalendarRow>(
                """
                SELECT c.id AS Id, c.account_id AS Account, c.href AS Href, c.name AS Name, c.server_color AS ServerColor, c.is_read_only AS ReadOnly,
                       c.ownership AS Ownership, c.capabilities AS Capabilities, c.sync_token AS SyncToken, c.ctag AS CTag, c.sync_report AS SyncReport,
                       c.last_synced_at AS LastSyncedAt, c.sort_order AS SortOrder
                FROM calendar c JOIN account a ON a.id = c.account_id
                ORDER BY a.sort_order, a.id, c.sort_order, c.id
                """,
                transaction: transaction).Select(row => row.ToStored())],
            cancellationToken);

    /// <summary>關閉同步之前要確認的數量。</summary>
    public Task<CalendarDisableImpact> GetDisableImpactAsync(AccountId account, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync(
            (connection, transaction) => new CalendarDisableImpact(
                connection.ExecuteScalar<int>("SELECT count(*) FROM calendar WHERE account_id = @A", new { A = account.Value }, transaction),
                connection.ExecuteScalar<int>(
                    "SELECT count(*) FROM calendar_resource r JOIN calendar c ON c.id = r.calendar_id WHERE c.account_id = @A",
                    new { A = account.Value },
                    transaction),
                connection.ExecuteScalar<int>("SELECT count(*) FROM calendar_change WHERE account_id = @A AND state = 'pending'", new { A = account.Value }, transaction)),
            cancellationToken);

    /// <summary>
    /// 開啟同步：在一個交易中保存設定並建立探索到的行事曆（已存在的網址只更新屬性）。
    /// </summary>
    /// <returns>帳號不存在時為 <see langword="false"/>，不寫入任何東西。</returns>
    public async Task<bool> EnableAsync(AccountId account, CalendarAccountSettings settings, IReadOnlyList<ListedCalendar> calendars, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(calendars);
        long now = Now();
        bool enabled = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                // 已授予的 OAuth 範圍由漸進同意保存，開啟同步的設定沒有帶時沿用
                CalendarAccountSettings stored = settings.GrantedScopes.Count > 0 ? settings : settings with { GrantedScopes = StoredSettings(transaction, account).GrantedScopes };
                if (transaction.Execute("UPDATE account SET calendar_sync = @Settings WHERE id = @Id", ("@Settings", stored.Serialize()), ("@Id", account.Value)) == 0)
                {
                    return false;
                }

                Upsert(transaction, account, calendars, now);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
        if (enabled)
        {
            CalendarsEnabled(_logger, account.Value, calendars.Count);
            RaiseCalendars();
        }

        return enabled;
    }

    /// <summary>
    /// 關閉同步：在一個交易中刪除帳號的行事曆（連同資源與事件元件）、所有意圖（含需要處理的）與要寄的邀請，並保存關閉的設定。
    /// </summary>
    public async Task DisableAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        List<long> resources = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                List<long> removed = transaction.Query(
                    "SELECT r.id FROM calendar_resource r JOIN calendar c ON c.id = r.calendar_id WHERE c.account_id = @Account",
                    reader => reader.GetInt64(0),
                    ("@Account", account.Value));
                transaction.Execute("DELETE FROM calendar_change WHERE account_id = @Account", ("@Account", account.Value));
                transaction.Execute("DELETE FROM calendar_invitation WHERE account_id = @Account", ("@Account", account.Value));
                transaction.Execute("DELETE FROM calendar WHERE account_id = @Account", ("@Account", account.Value));
                // 關閉同步不撤銷授權：已授予的範圍保留
                CalendarAccountSettings disabled = CalendarAccountSettings.Disabled with { GrantedScopes = StoredSettings(transaction, account).GrantedScopes };
                transaction.Execute("UPDATE account SET calendar_sync = @Settings WHERE id = @Account", ("@Settings", disabled.Serialize()), ("@Account", account.Value));
                return removed;
            },
            cancellationToken).ConfigureAwait(false);
        CalendarsDisabled(_logger, account.Value, resources.Count);
        RaiseResources([.. resources.Select(id => new CalendarResourceId(id))]);
        RaiseCalendars();
        RaiseChanges();
    }

    /// <summary>交易中帳號目前的設定；帳號不存在或沒有設定時是關閉。</summary>
    private static CalendarAccountSettings StoredSettings(IWriteTransaction transaction, AccountId account) =>
        CalendarAccountSettings.Parse(transaction.Query(
            "SELECT calendar_sync FROM account WHERE id = @Id",
            reader => reader.IsDBNull(0) ? null : reader.GetString(0),
            ("@Id", account.Value)).FirstOrDefault());

    /// <summary>
    /// 保存帳號已授予的 OAuth 範圍（行事曆的區段，其他欄位不變），供漸進同意在取得授權之後呼叫。
    /// </summary>
    /// <returns>帳號不存在時為 <see langword="false"/>。</returns>
    public Task<bool> SetGrantedScopesAsync(AccountId account, IReadOnlyList<string> scopes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        string[] granted = [.. scopes.Where(scope => !string.IsNullOrWhiteSpace(scope)).Distinct(StringComparer.Ordinal)];
        return _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                CalendarAccountSettings current = StoredSettings(transaction, account);
                return transaction.Execute("UPDATE account SET calendar_sync = @Settings WHERE id = @Id", ("@Settings", (current with { GrantedScopes = granted }).Serialize()), ("@Id", account.Value)) > 0;
            },
            cancellationToken);
    }

    /// <summary>
    /// 以伺服器這一輪列出的行事曆更新本機：新的行事曆建立、既有的更新屬性，不再列出的刪除（連同資源）；
    /// 刪除的行事曆上還沒有送出的意圖列入需要處理。
    /// </summary>
    /// <returns>刪除的行事曆數。</returns>
    public async Task<int> ReconcileAsync(AccountId account, IReadOnlyList<ListedCalendar> listed, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(listed);
        long now = Now();
        HashSet<string> present = [.. listed.Select(calendar => calendar.Href.AbsoluteUri)];
        (List<long> removed, List<long> resources) = await _writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction =>
            {
                List<(long Id, string Href)> existing = transaction.Query(
                    "SELECT id, href FROM calendar WHERE account_id = @Account",
                    reader => (reader.GetInt64(0), reader.GetString(1)),
                    ("@Account", account.Value));
                List<long> gone = [.. existing.Where(row => !present.Contains(row.Href)).Select(row => row.Id)];
                List<long> goneResources = DeleteCalendars(transaction, gone, now);
                Upsert(transaction, account, listed, now);
                return (gone, goneResources);
            },
            cancellationToken).ConfigureAwait(false);
        if (removed.Count > 0)
        {
            CalendarsRemoved(_logger, account.Value, removed.Count);
            RaiseResources([.. resources.Select(id => new CalendarResourceId(id))]);
            RaiseChanges();
        }

        RaiseCalendars();
        return removed.Count;
    }

    /// <summary>行事曆在伺服器消失（集合回 404）：刪除它與它的資源，待送出的意圖列入需要處理。</summary>
    public async Task DeleteCalendarAsync(CalendarId calendar, CancellationToken cancellationToken = default)
    {
        long now = Now();
        List<long> resources = await _writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction => DeleteCalendars(transaction, [calendar.Value], now),
            cancellationToken).ConfigureAwait(false);
        RaiseResources([.. resources.Select(id => new CalendarResourceId(id))]);
        RaiseCalendars();
        RaiseChanges();
    }

    /// <summary>
    /// 這一輪的變更全部寫入之後保存新的同步權杖與 <c>getctag</c>（兩者都以這一輪的結果取代，沒有值時清除）與完成的時間。
    /// </summary>
    public async Task SaveSyncStateAsync(CalendarId calendar, string? syncToken, string? ctag, bool syncReport, CancellationToken cancellationToken = default)
    {
        long now = Now();
        await _writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction => transaction.Execute(
                "UPDATE calendar SET sync_token = @Token, ctag = @CTag, sync_report = @Report, last_synced_at = @Now WHERE id = @Id",
                ("@Token", syncToken),
                ("@CTag", ctag),
                ("@Report", syncReport ? 1L : 0L),
                ("@Now", now),
                ("@Id", calendar.Value)),
            cancellationToken).ConfigureAwait(false);
    }

    private static void Upsert(IWriteTransaction transaction, AccountId account, IReadOnlyList<ListedCalendar> calendars, long now)
    {
        long next = transaction.Int64("SELECT coalesce(max(sort_order) + 1, 0) FROM calendar WHERE account_id = @Account", ("@Account", account.Value));
        foreach (ListedCalendar calendar in calendars)
        {
            int updated = transaction.Execute(
                """
                UPDATE calendar SET name = @Name, description = @Description, server_color = @Color, is_read_only = @ReadOnly, ownership = @Ownership,
                       user_addresses = @Addresses, time_zone = @TimeZone, capabilities = @Capabilities
                WHERE account_id = @Account AND href = @Href
                """,
                Parameters(account, calendar));
            if (updated == 0)
            {
                transaction.Execute(
                    """
                    INSERT INTO calendar (account_id, href, name, description, server_color, is_read_only, ownership, user_addresses, time_zone,
                                          capabilities, sync_report, sort_order, created_at)
                    VALUES (@Account, @Href, @Name, @Description, @Color, @ReadOnly, @Ownership, @Addresses, @TimeZone, @Capabilities, @Report, @Order, @Now)
                    """,
                    [.. Parameters(account, calendar), ("@Report", calendar.SupportsSyncReport ? 1L : 0L), ("@Order", next++), ("@Now", now)]);
            }
        }
    }

    private static (string, object?)[] Parameters(AccountId account, ListedCalendar calendar) =>
    [
        ("@Account", account.Value),
        ("@Href", calendar.Href.AbsoluteUri),
        ("@Name", calendar.Name),
        ("@Description", calendar.Description),
        ("@Color", calendar.ServerColor),
        ("@ReadOnly", calendar.IsReadOnly ? 1L : 0L),
        ("@Ownership", OwnershipName(calendar.Ownership)),
        ("@Addresses", Json(calendar.UserAddresses)),
        ("@TimeZone", calendar.TimeZone),
        ("@Capabilities", calendar.Capabilities.Serialize()),
    ];

    /// <summary>刪除行事曆；它們還沒有送出的意圖先列入需要處理（行事曆已刪除），之後參照由資料庫設為 NULL。</summary>
    private static List<long> DeleteCalendars(IWriteTransaction transaction, List<long> calendars, long now)
    {
        if (calendars.Count == 0)
        {
            return [];
        }

        string ids = MailSql.JsonArray(calendars);
        List<long> resources = transaction.Query(
            "SELECT id FROM calendar_resource WHERE calendar_id IN (SELECT value FROM json_each(@Ids))",
            reader => reader.GetInt64(0),
            ("@Ids", ids));
        DropAwaitingOf(transaction, "calendar_id IN (SELECT value FROM json_each(@Ids)) AND state = 'pending'", ("@Ids", ids));
        transaction.Execute(
            """
            UPDATE calendar_change SET state = 'attention', attention_reason = 'calendar_deleted', attention_at = @Now, written = 0
            WHERE calendar_id IN (SELECT value FROM json_each(@Ids)) AND state = 'pending'
            """,
            ("@Now", now),
            ("@Ids", ids));
        transaction.Execute("DELETE FROM calendar WHERE id IN (SELECT value FROM json_each(@Ids))", ("@Ids", ids));
        return resources;
    }

    internal static string OwnershipName(CalendarOwnership ownership) => ownership switch
    {
        CalendarOwnership.Mine => "mine",
        CalendarOwnership.Others => "others",
        _ => "unknown",
    };

    internal static CalendarOwnership ParseOwnership(string name) => name switch
    {
        "mine" => CalendarOwnership.Mine,
        "others" => CalendarOwnership.Others,
        _ => CalendarOwnership.Unknown,
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar sync enabled for account {AccountId} with {Calendars} calendars")]
    private static partial void CalendarsEnabled(ILogger logger, long accountId, int calendars);

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar sync disabled for account {AccountId}; {Resources} resources removed")]
    private static partial void CalendarsDisabled(ILogger logger, long accountId, int resources);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Calendars} calendars of account {AccountId} disappeared from the server and were removed")]
    private static partial void CalendarsRemoved(ILogger logger, long accountId, int calendars);

    private sealed record CalendarRow(
        long Id,
        long Account,
        string Href,
        string Name,
        string? ServerColor,
        long ReadOnly,
        string Ownership,
        string Capabilities,
        string? SyncToken,
        string? CTag,
        long SyncReport,
        long? LastSyncedAt,
        long SortOrder)
    {
        public StoredCalendar ToStored() => new(
            new CalendarId(Id),
            new AccountId(Account),
            new Uri(Href),
            Name,
            ServerColor,
            ReadOnly != 0,
            ParseOwnership(Ownership),
            CalendarCapabilities.Parse(Capabilities),
            SyncToken,
            CTag,
            SyncReport != 0,
            LastSyncedAt is { } at ? DateTimeOffset.FromUnixTimeMilliseconds(at) : null,
            (int)SortOrder);
    }
}
