using System.Text.Json;
using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Calendar.Storage;

/// <summary>
/// 行事曆的儲存：帳號的同步設定、行事曆、資源與它們的事件元件、待送出的意圖。所有寫入經過唯一的寫入者，
/// 資源的原文、版本與事件元件在同一個交易中更新（一個資源恰好一列）；原文的解析與跨度的計算在交易之外進行。
/// 也是展開與查詢服務讀取資源的來源。
/// </summary>
/// <remarks>
/// 資源保存兩份內容：伺服器最後確認的原文（寫回的基礎）與套用待送出的意圖之後的本機內容；事件元件、狀態與快照都描述本機內容
/// （沒有時是原文）。本機內容每次改變時版次加一，快照的版本因此改變，展開的快取隨之失效。
/// 日誌只記錄識別碼與數量，不記錄網址、標題、地點、與會者與原文。
/// </remarks>
public sealed partial class CalendarStore : ICalendarResourceSource
{
    private readonly IStorageWriter _writer;
    private readonly IStorageReader _reader;
    private readonly ICalendarSeriesSpans _spans;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    public CalendarStore(IStorageWriter writer, IStorageReader reader, ICalendarSeriesSpans spans, TimeProvider time, ILogger<CalendarStore> logger)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(spans);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _writer = writer;
        _reader = reader;
        _spans = spans;
        _time = time;
        _logger = logger;
    }

    public event EventHandler<CalendarResourcesChangedEventArgs>? Changed;

    /// <summary>行事曆新增、刪除或屬性改變時引發；可能在任何執行緒上引發。</summary>
    public event EventHandler? CalendarsChanged;

    /// <summary>待送出或需要處理的意圖改變時引發；可能在任何執行緒上引發。</summary>
    public event EventHandler? ChangesChanged;

    public Task<IReadOnlyList<CalendarResourceSnapshot>> GetOverlappingAsync(
        CalendarWindow window,
        IReadOnlyCollection<CalendarId> calendars,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(calendars);
        if (calendars.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<CalendarResourceSnapshot>>([]);
        }

        string ids = MailSql.JsonArray(calendars.Select(calendar => calendar.Value));
        return _reader.ReadAsync<IReadOnlyList<CalendarResourceSnapshot>>(
            (connection, transaction) =>
            {
                List<SnapshotRow> rows = connection.Query<SnapshotRow>(
                    """
                    SELECT r.id AS Id, r.calendar_id AS Calendar, c.account_id AS Account, r.etag AS ETag, r.revision AS Revision,
                           coalesce(r.local_content, r.content) AS Text,
                           EXISTS (SELECT 1 FROM calendar_change x WHERE (x.resource_id = r.id OR x.related_resource_id = r.id) AND x.state = 'pending') AS Unsynced
                    FROM calendar_resource r JOIN calendar c ON c.id = r.calendar_id
                    WHERE r.status = 'readable' AND r.local_deleted = 0
                      AND r.calendar_id IN (SELECT value FROM json_each(@Ids))
                      AND EXISTS (SELECT 1 FROM calendar_event e
                                  WHERE e.resource_id = r.id AND e.span_start < @End AND (e.span_end IS NULL OR e.span_end >= @Start))
                    ORDER BY r.id
                    """,
                    new { Ids = ids, Start = window.Start.ToUnixTimeMilliseconds(), End = window.End.ToUnixTimeMilliseconds() },
                    transaction).AsList();
                var addresses = new Dictionary<long, IReadOnlyList<string>>();
                var snapshots = new List<CalendarResourceSnapshot>(rows.Count);
                foreach (SnapshotRow row in rows)
                {
                    if (!addresses.TryGetValue(row.Account, out IReadOnlyList<string>? mine))
                    {
                        mine = MyAddresses(connection, transaction, row.Account);
                        addresses[row.Account] = mine;
                    }

                    snapshots.Add(new CalendarResourceSnapshot(
                        new CalendarResourceId(row.Id),
                        new CalendarId(row.Calendar),
                        new AccountId(row.Account),
                        SnapshotETag(row.ETag, row.Revision),
                        row.Text,
                        mine,
                        row.Unsynced != 0));
                }

                return snapshots;
            },
            cancellationToken);
    }

    /// <summary>帳號的身分的位址，依身分的排列（帳號本身的位址在最前面）；用來在與會者中找出「我」。</summary>
    public Task<IReadOnlyList<string>> GetMyAddressesAsync(AccountId account, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync<IReadOnlyList<string>>((connection, transaction) => MyAddresses(connection, transaction, account.Value), cancellationToken);

    /// <summary>帳號的同步設定；帳號不存在時為 <see langword="null"/>。</summary>
    public Task<CalendarAccountSettings?> GetSettingsAsync(AccountId account, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync(
            (connection, transaction) => connection.QuerySingleOrDefault<string?>(
                "SELECT calendar_sync FROM account WHERE id = @Id",
                new { Id = account.Value },
                transaction) is { } json
                ? CalendarAccountSettings.Parse(json)
                : null,
            cancellationToken);

    /// <summary>帳號存在、有伺服器而且沒有停用；停用的帳號不同步，資料保留。</summary>
    public Task<bool> IsAccountActiveAsync(AccountId account, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync(
            (connection, transaction) => connection.ExecuteScalar<long>(
                "SELECT EXISTS (SELECT 1 FROM account WHERE id = @Id AND kind = 'server' AND enabled = 1)",
                new { Id = account.Value },
                transaction) != 0,
            cancellationToken);

    /// <summary>開啟了行事曆同步的帳號（不含本機封存）。</summary>
    public async Task<IReadOnlyList<AccountId>> GetEnabledAccountsAsync(CancellationToken cancellationToken = default)
    {
        List<(long Id, string Json)> rows = await _reader.ReadAsync(
            (connection, transaction) => connection.Query<(long, string)>(
                "SELECT id, calendar_sync FROM account WHERE kind = 'server' AND calendar_sync <> '{}' ORDER BY sort_order, id",
                transaction: transaction).AsList(),
            cancellationToken).ConfigureAwait(false);
        return [.. rows.Where(row => CalendarAccountSettings.Parse(row.Json).Enabled).Select(row => new AccountId(row.Id))];
    }

    /// <summary>快照的版本：伺服器的 ETag（新資源沒有）加上本機的版次，本機內容改變時也會改變。</summary>
    internal static string SnapshotETag(string? etag, long revision) => (etag ?? "local") + "#" + revision.ToString(System.Globalization.CultureInfo.InvariantCulture);

    internal static IReadOnlyList<string> MyAddresses(SqliteConnection connection, SqliteTransaction? transaction, long account)
    {
        List<string> identities = connection.Query<string>(
            "SELECT address FROM identity WHERE account_id = @Account ORDER BY is_account DESC, sort_order, id",
            new { Account = account },
            transaction).AsList();
        string? own = connection.QuerySingleOrDefault<string?>("SELECT address FROM account WHERE id = @Account", new { Account = account }, transaction);
        if (!string.IsNullOrEmpty(own) && !identities.Contains(own, StringComparer.OrdinalIgnoreCase))
        {
            identities.Insert(0, own);
        }

        return identities;
    }

    private void RaiseResources(IReadOnlyCollection<CalendarResourceId> resources)
    {
        if (resources.Count > 0)
        {
            Changed?.Invoke(this, new CalendarResourcesChangedEventArgs(resources));
        }
    }

    private void RaiseCalendars() => CalendarsChanged?.Invoke(this, EventArgs.Empty);

    private void RaiseChanges() => ChangesChanged?.Invoke(this, EventArgs.Empty);

    private long Now() => _time.GetUtcNow().ToUnixTimeMilliseconds();

    private static string Json(IEnumerable<string> values) => JsonSerializer.Serialize(values);

    // 以屬性對應欄位，不以建構函式：沒有任何一列時，計算出來的欄位（沒有宣告型別）回報的型別與建構函式的參數不符，
    // 以建構函式對應會在查詢沒有結果時擲出例外
#pragma warning disable CA1812 // 由 Dapper 以反射建立
    private sealed class SnapshotRow
    {
        public long Id { get; init; }

        public long Calendar { get; init; }

        public long Account { get; init; }

        public string? ETag { get; init; }

        public long Revision { get; init; }

        public string Text { get; init; } = string.Empty;

        public long Unsynced { get; init; }
    }
#pragma warning restore CA1812
}
