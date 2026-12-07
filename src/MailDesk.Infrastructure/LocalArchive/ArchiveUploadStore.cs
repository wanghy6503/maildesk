using Dapper;
using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.LocalArchive;

/// <summary>一封郵件的上傳狀態。</summary>
public enum ArchiveUploadState
{
    /// <summary>等待附加（可能有下一次嘗試的時間）。</summary>
    Pending,

    /// <summary>已開始附加、結果尚未寫入；下一次執行開始時仍是這個狀態就是結果不明。</summary>
    Appending,

    /// <summary>結果不明：先以 Message-ID 在目的資料夾核對，找到就完成，找不到才再附加。</summary>
    Unknown,

    /// <summary>伺服器上已有這封郵件。</summary>
    Done,

    /// <summary>需要使用者重試或放棄。</summary>
    Failed,

    /// <summary>使用者放棄。</summary>
    Cancelled,
}

/// <summary>一封還沒結束的上傳：上傳的步驟需要的一切。</summary>
/// <param name="Id">上傳的識別碼。</param>
/// <param name="Request">所屬的上傳要求。</param>
/// <param name="Folder">目的資料夾或標籤；已被刪除時為 <see langword="null"/>。</param>
/// <param name="FolderPath">目的資料夾或標籤在伺服器上的完整路徑；已被刪除時為 <see langword="null"/>。</param>
/// <param name="Content">要附加的原始內容。</param>
/// <param name="MessageId">不含角括號的 Message-ID；沒有時結果不明就無法核對。</param>
/// <param name="SentAt">郵件的 Date 標頭，作為伺服器上的接收時間；沒有時由伺服器決定。</param>
/// <param name="State">目前的狀態：等待、附加中或結果不明。</param>
/// <param name="Failures">已經計入的明確失敗次數。</param>
/// <param name="NextAttemptAt">等待時下一次可以開始的時間；沒有時立即。</param>
public sealed record PendingArchiveUpload(
    long Id,
    long Request,
    FolderId? Folder,
    string? FolderPath,
    ContentHash Content,
    string? MessageId,
    DateTimeOffset? SentAt,
    ArchiveUploadState State,
    int Failures,
    DateTimeOffset? NextAttemptAt);

/// <summary>建立的上傳要求。</summary>
/// <param name="Request">要求的識別碼。</param>
/// <param name="Account">目的帳號。</param>
/// <param name="Messages">要上傳的郵件數。</param>
public sealed record CreatedArchiveUpload(long Request, AccountId Account, int Messages);

/// <summary>
/// 上傳的持久化狀態機：每個步驟一個以「目前的狀態」為條件的轉換，狀態已經不同時不寫入任何東西；
/// 以及上傳要求的建立、活動明細的讀取、重試與放棄。每個寫入方法都在呼叫端的寫入交易中執行。
/// </summary>
/// <remarks>
/// 只寫上傳自己的資料表，不改變本機封存的郵件（上傳之後它們保留不變）。上傳以記下的原始內容為準，
/// 來源的郵件被刪除之後仍然可以完成；還沒結束的上傳參照的內容檔案由本機封存的內容來源保留。
/// </remarks>
public sealed class ArchiveUploadStore
{
    /// <summary>本機封存中有完整原始內容的郵件。</summary>
    private const string ArchivedMessage =
        $"""
        m.raw_content_hash IS NOT NULL AND substr(m.identity_key, 1, 2) = '{MailStore.LocalArchiveKeyPrefix}'
          AND m.account_id IN (SELECT id FROM account WHERE kind = '{MailStore.LocalArchiveKind}')
        """;

    /// <summary>可以上傳到的集合：有伺服器的帳號的資料夾或標籤，草稿除外（草稿同步會把別人放進去的郵件當成草稿）。</summary>
    private const string DestinationSql =
        """
        SELECT f.account_id FROM folder f JOIN account a ON a.id = f.account_id
        WHERE f.id = @folder AND f.kind IN ('folder', 'label') AND f.role <> 'drafts' AND a.kind = 'server'
        """;

    private const string WorkSql =
        """
        SELECT u.id, u.request_id, r.folder_id, f.path, u.content_hash, u.header_message_id, u.sent_at, u.state, u.failures, u.next_attempt_at
        FROM archive_upload u JOIN archive_upload_request r ON r.id = u.request_id LEFT JOIN folder f ON f.id = r.folder_id
        WHERE r.account_id = @account AND u.state IN ('pending', 'appending', 'unknown')
        ORDER BY u.id
        """;

    private const string ActivitySql =
        """
        SELECT r.id AS Request, r.account_id AS Account, r.created_at AS CreatedAt, r.folder_id IS NOT NULL AS HasFolder,
               u.id AS Upload, u.state AS State, u.error_category AS ErrorCategory, u.error_reason AS ErrorReason
        FROM archive_upload_request r JOIN archive_upload u ON u.request_id = r.id
        WHERE u.state IN ('pending', 'appending', 'unknown', 'failed')
        ORDER BY r.account_id, r.id, u.id
        """;

    // 整個要求處理的討論串數：來源郵件已被刪除的每封各算一個
    private const string ThreadCountSql =
        """
        SELECT u.request_id, count(DISTINCT coalesce('t' || m.thread_id, 'u' || u.id)) FROM archive_upload u LEFT JOIN message m ON m.id = u.message_id
        WHERE u.request_id IN (SELECT value FROM json_each(@requests))
        GROUP BY u.request_id
        """;

    private readonly TimeProvider _time;

    /// <param name="timeProvider">建立、重試與結束時間的來源。</param>
    public ArchiveUploadStore(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _time = timeProvider;
    }

    /// <summary>
    /// 上傳之前的檢查：選取中本機封存（有完整原始內容）的郵件數，以及其中原始內容相同的郵件已經上傳到這個集合、
    /// 或正在上傳（不含放棄的）的封數。
    /// </summary>
    public static ArchiveUploadCheck Check(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyCollection<MessageId> messages, FolderId destination)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(messages);
        (long total, long uploaded) = connection.QuerySingle<(long, long)>(
            $"""
            SELECT count(*), coalesce(sum(EXISTS (
                SELECT 1 FROM archive_upload u JOIN archive_upload_request r ON r.id = u.request_id
                WHERE u.content_hash = m.raw_content_hash AND r.folder_id = @folder AND u.state <> 'cancelled')), 0)
            FROM message m WHERE m.id IN (SELECT value FROM json_each(@messages)) AND {ArchivedMessage}
            """,
            new { messages = MailSql.JsonArray(messages.Select(m => m.Value)), folder = destination.Value },
            transaction);
        return new ArchiveUploadCheck(checked((int)total), checked((int)uploaded));
    }

    /// <summary>
    /// 建立一個上傳要求：選取中本機封存的郵件各一個等待的上傳，依收信時間由舊到新（伺服器上的 UID 因此也依時間排列）。
    /// </summary>
    /// <returns>建立的要求；目的地不是有伺服器的帳號的資料夾或標籤（草稿除外），或沒有可以上傳的郵件時為 <see langword="null"/>，什麼都不寫。</returns>
    public CreatedArchiveUpload? CreateRequest(IWriteTransaction transaction, IReadOnlyCollection<MessageId> messages, FolderId destination)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(messages);
        if (transaction.Int64OrNull(DestinationSql, ("@folder", destination.Value)) is not { } account)
        {
            return null;
        }

        string ids = MailSql.JsonArray(messages.Select(m => m.Value));
        if (transaction.Int64($"SELECT count(*) FROM message m WHERE m.id IN (SELECT value FROM json_each(@messages)) AND {ArchivedMessage}", ("@messages", ids)) == 0)
        {
            return null;
        }

        long now = Now();
        long request = transaction.Int64(
            "INSERT INTO archive_upload_request (account_id, folder_id, created_at) VALUES (@account, @folder, @now) RETURNING id",
            ("@account", account),
            ("@folder", destination.Value),
            ("@now", now));
        int count = transaction.Execute(
            $"""
            INSERT INTO archive_upload (request_id, message_id, content_hash, header_message_id, sent_at, created_at)
            SELECT @request, m.id, m.raw_content_hash, m.header_message_id, m.sent_at, @now FROM message m
            WHERE m.id IN (SELECT value FROM json_each(@messages)) AND {ArchivedMessage}
            ORDER BY m.received_at, m.id
            """,
            ("@request", request),
            ("@messages", ids),
            ("@now", now));
        return new CreatedArchiveUpload(request, new AccountId(account), count);
    }

    /// <summary>帳號中還沒結束的上傳（等待、附加中、結果不明），依建立的順序。</summary>
    public static IReadOnlyList<PendingArchiveUpload> ReadWork(SqliteConnection connection, SqliteTransaction transaction, AccountId account)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = WorkSql;
        command.Parameters.AddWithValue("@account", account.Value);
        using SqliteDataReader r = command.ExecuteReader();
        var rows = new List<PendingArchiveUpload>();
        while (r.Read())
        {
            rows.Add(new PendingArchiveUpload(
                r.GetInt64(0),
                r.GetInt64(1),
                r.Int64OrNull(2) is { } folder ? new FolderId(folder) : null,
                r.StringOrNull(3),
                ContentHash.Parse(r.GetString(4)),
                r.StringOrNull(5),
                r.Int64OrNull(6) is { } sent ? DateTimeOffset.FromUnixTimeMilliseconds(sent) : null,
                ParseState(r.GetString(7)),
                checked((int)r.GetInt64(8)),
                r.Int64OrNull(9) is { } next ? DateTimeOffset.FromUnixTimeMilliseconds(next) : null));
        }

        return rows;
    }

    /// <summary>附加中的上傳沒有得到結果（失去回覆或當機）：改為結果不明，下一次先核對。</summary>
    public static bool MarkUnknown(IWriteTransaction transaction, long upload) =>
        Transition(transaction, upload, ArchiveUploadState.Appending, ArchiveUploadState.Unknown, "next_attempt_at = NULL");

    /// <summary>送出 APPEND 之前：等待或結果不明（核對沒有找到）的上傳改為附加中。</summary>
    public static bool BeginAppend(IWriteTransaction transaction, long upload, ArchiveUploadState expected)
    {
        if (expected is not (ArchiveUploadState.Pending or ArchiveUploadState.Unknown))
        {
            return false;
        }

        return Transition(transaction, upload, expected, ArchiveUploadState.Appending, "next_attempt_at = NULL");
    }

    /// <summary>
    /// 伺服器上已有這封郵件（附加成功，或核對找到）：上傳完成，記下伺服器回報或找到的副本。
    /// </summary>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="upload">上傳。</param>
    /// <param name="expected">附加中或結果不明。</param>
    /// <param name="copy">伺服器上的副本；伺服器沒有回報 UID 時為 <see langword="null"/>。</param>
    public bool Complete(IWriteTransaction transaction, long upload, ArchiveUploadState expected, AppendedCopy? copy)
    {
        if (expected is not (ArchiveUploadState.Appending or ArchiveUploadState.Unknown))
        {
            return false;
        }

        return Transition(
            transaction,
            upload,
            expected,
            ArchiveUploadState.Done,
            "finished_at = @now, next_attempt_at = NULL, error_category = NULL, error_reason = NULL, result_uid_validity = @validity, result_uid = @uid",
            ("@now", Now()),
            ("@validity", (long?)copy?.UidValidity),
            ("@uid", (long?)copy?.Uid));
    }

    /// <summary>伺服器以帳號層級的原因拒絕（確定沒有附加）：回到等待、不計入次數，帳號恢復之後立即再試。</summary>
    public static bool Abandon(IWriteTransaction transaction, long upload) =>
        Transition(transaction, upload, ArchiveUploadState.Appending, ArchiveUploadState.Pending, "next_attempt_at = NULL");

    /// <summary>
    /// 明確失敗（伺服器以 NO 拒絕：空間不足、資料夾不存在、沒有權限等）：次數加一，依 1、5、15 分鐘排定下一次；
    /// 超過重試次數時上傳失敗，由使用者重試或放棄。
    /// </summary>
    /// <returns>新的狀態（等待或失敗）；狀態已經改變時為 <see langword="null"/>。</returns>
    public ArchiveUploadState? RecordFailure(IWriteTransaction transaction, long upload, ArchiveUploadState expected, int failures, ActivityError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        int counted = failures + 1;
        TimeSpan? delay = ArchiveUploadRetry.Delay(counted);
        ArchiveUploadState next = delay is null ? ArchiveUploadState.Failed : ArchiveUploadState.Pending;
        bool written = Transition(
            transaction,
            upload,
            expected,
            next,
            "failures = @failures, next_attempt_at = @next, error_category = @category, error_reason = @reason",
            ("@failures", (long)counted),
            ("@next", delay is { } wait ? Now() + (long)wait.TotalMilliseconds : null),
            ("@category", error.Category),
            ("@reason", error.Reason));
        return written ? next : null;
    }

    /// <summary>重試也不會成功的失敗（資料夾已被刪除、原始內容不在、結果不明而無法核對）：上傳立即失敗。</summary>
    public static bool Fail(IWriteTransaction transaction, long upload, ArchiveUploadState expected, ActivityError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return Transition(
            transaction,
            upload,
            expected,
            ArchiveUploadState.Failed,
            "next_attempt_at = NULL, error_category = @category, error_reason = @reason",
            ("@category", error.Category),
            ("@reason", error.Reason));
    }

    /// <summary>
    /// 活動明細的「重試」：要求中失敗的上傳回到等待、次數歸零、立即可以開始。目的集合已被刪除，或原始內容已不在的上傳維持失敗。
    /// </summary>
    /// <returns>有上傳回到等待時是目的帳號（要喚醒它的工作）；否則為 <see langword="null"/>。</returns>
    public static AccountId? Retry(IWriteTransaction transaction, long request)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        int changed = transaction.Execute(
            $"""
            UPDATE archive_upload SET state = 'pending', failures = 0, next_attempt_at = NULL, error_category = NULL, error_reason = NULL
            WHERE request_id = @request AND state = 'failed' AND coalesce(error_reason, '') <> '{ArchiveUploads.ContentMissing}'
              AND EXISTS (SELECT 1 FROM archive_upload_request r WHERE r.id = @request AND r.folder_id IS NOT NULL)
            """,
            ("@request", request));
        return changed > 0 && transaction.Int64OrNull("SELECT account_id FROM archive_upload_request WHERE id = @request", ("@request", request)) is { } account
            ? new AccountId(account)
            : null;
    }

    /// <summary>活動明細的「放棄」：要求中還沒結束與失敗的上傳都放棄。已經完成的不變（伺服器上的郵件不刪除）。</summary>
    /// <returns>放棄的上傳數。</returns>
    public int Cancel(IWriteTransaction transaction, long request)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return transaction.Execute(
            """
            UPDATE archive_upload SET state = 'cancelled', finished_at = @now, next_attempt_at = NULL
            WHERE request_id = @request AND state IN ('pending', 'appending', 'unknown', 'failed')
            """,
            ("@request", request),
            ("@now", Now()));
    }

    /// <summary>
    /// 活動明細的列：每個有還沒結束或失敗的上傳的要求一列，依帳號、再依建立的順序。批次識別碼是要求識別碼的負數，
    /// 與操作日誌的批次（正數）不重疊。
    /// </summary>
    public static IReadOnlyList<ActivityBatch> ReadActivity(SqliteConnection connection, SqliteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        List<ActivityRow> rows = connection.Query<ActivityRow>(ActivitySql, transaction: transaction).AsList();
        if (rows.Count == 0)
        {
            return [];
        }

        Dictionary<long, long> threads = connection.Query<(long Request, long Threads)>(
                ThreadCountSql,
                new { requests = MailSql.JsonArray(rows.Select(row => row.Request).Distinct()) },
                transaction)
            .ToDictionary(row => row.Request, row => row.Threads);
        var batches = new List<ActivityBatch>();
        foreach (IGrouping<long, ActivityRow> request in rows.GroupBy(row => row.Request))
        {
            ActivityRow first = request.First();
            ActivityRow[] failed = [.. request.Where(row => row.State == "failed")];
            ActivityRow? last = failed.LastOrDefault() ?? request.LastOrDefault(row => row.ErrorReason is not null);
            batches.Add(new ActivityBatch(
                -request.Key,
                new AccountId(first.Account),
                ArchiveUploads.ActivityAction,
                checked((int)threads.GetValueOrDefault(request.Key, request.Count())),
                DateTimeOffset.FromUnixTimeMilliseconds(first.CreatedAt),
                failed.Length > 0 ? ActivityBatchState.Failed : ActivityBatchState.Pending,
                last is { ErrorReason: { } reason } ? new ActivityError(last.ErrorCategory ?? string.Empty, reason, null) : null,
                failed.Length > 0 && first.HasFolder != 0 && failed.Any(row => row.ErrorReason != ArchiveUploads.ContentMissing),
                []));
        }

        return batches;
    }

    /// <summary>帳號中還沒結束（等待、附加中、結果不明）的上傳數。</summary>
    public static int CountUnfinished(SqliteConnection connection, SqliteTransaction transaction, AccountId account)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.ExecuteScalar<int>(
            """
            SELECT count(*) FROM archive_upload u JOIN archive_upload_request r ON r.id = u.request_id
            WHERE r.account_id = @account AND u.state IN ('pending', 'appending', 'unknown')
            """,
            new { account = account.Value },
            transaction);
    }

    private static ArchiveUploadState ParseState(string value) => value switch
    {
        "pending" => ArchiveUploadState.Pending,
        "appending" => ArchiveUploadState.Appending,
        "unknown" => ArchiveUploadState.Unknown,
        "done" => ArchiveUploadState.Done,
        "failed" => ArchiveUploadState.Failed,
        "cancelled" => ArchiveUploadState.Cancelled,
        _ => throw new InvalidOperationException("Unknown archive upload state."),
    };

    private static string Name(ArchiveUploadState state) => state switch
    {
        ArchiveUploadState.Pending => "pending",
        ArchiveUploadState.Appending => "appending",
        ArchiveUploadState.Unknown => "unknown",
        ArchiveUploadState.Done => "done",
        ArchiveUploadState.Failed => "failed",
        ArchiveUploadState.Cancelled => "cancelled",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
    };

    private long Now() => _time.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>以「目前是 <paramref name="expected"/>」為條件寫入新狀態與 <paramref name="assignments"/>；狀態已經不同時不寫入。</summary>
    private static bool Transition(
        IWriteTransaction transaction,
        long upload,
        ArchiveUploadState expected,
        ArchiveUploadState next,
        string assignments,
        params (string Name, object? Value)[] parameters)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        // 指派的內容是這個類別中的常數，值一律以參數傳遞
        string sql = $"UPDATE archive_upload SET state = @newState, {assignments} WHERE id = @id AND state = @expected";
        return transaction.Execute(sql, [.. parameters, ("@id", upload), ("@newState", Name(next)), ("@expected", Name(expected))]) == 1;
    }

#pragma warning disable CA1812 // 由 Dapper 以反射建立
    private sealed class ActivityRow
    {
        public long Request { get; init; }

        public long Account { get; init; }

        public long CreatedAt { get; init; }

        public long HasFolder { get; init; }

        public long Upload { get; init; }

        public string State { get; init; } = string.Empty;

        public string? ErrorCategory { get; init; }

        public string? ErrorReason { get; init; }
    }
#pragma warning restore CA1812
}

/// <summary>上傳的明確失敗之後的重試：與寄件副本的附加相同，1、5、15 分鐘之後再試，第四次失敗時交給使用者。</summary>
public static class ArchiveUploadRetry
{
    private static readonly TimeSpan[] Delays = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)];

    /// <summary>失敗之前最多自動重試的次數。</summary>
    public static int MaxRetries => Delays.Length;

    /// <summary>第 <paramref name="failures"/> 次明確失敗之後到下一次嘗試的等待時間；超過重試次數時為 <see langword="null"/>（失敗）。</summary>
    /// <param name="failures">包含這一次的明確失敗次數，從 1 開始。</param>
    public static TimeSpan? Delay(int failures)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(failures, 1);
        return failures <= Delays.Length ? Delays[failures - 1] : null;
    }
}
