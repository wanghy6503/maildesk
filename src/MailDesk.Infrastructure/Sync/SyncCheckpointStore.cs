using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Sync;

/// <summary>規劃一個資料夾的一輪所需的本機事實。</summary>
/// <param name="CopyCount">檢查點的已同步範圍中、世代等於檢查點世代的副本數；沒有檢查點時為 0。</param>
/// <param name="HighestUid">世代等於檢查點世代的副本中最大的 UID（不限已同步範圍）；沒有時為 <see langword="null"/>。</param>
/// <param name="NewestUids">與 <paramref name="CopyCount"/> 同樣條件的副本中 UID 最大的 <c>min(400, 副本數)</c> 個，由大到小。</param>
public sealed record LocalFolderFacts(int CopyCount, uint? HighestUid, IReadOnlyList<uint> NewestUids);

/// <summary>
/// 同步檢查點（<c>folder_sync</c>）的讀寫，以及規劃與套用步驟時要讀的本機副本。
/// 讀取在唯讀連線的一個讀取交易中完成；寫入在呼叫端的寫入交易中，與它涵蓋的資料在同一個交易。
/// </summary>
public sealed class SyncCheckpointStore
{
    private readonly IStorageReader _reader;

    public SyncCheckpointStore(IStorageReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
    }

    /// <summary>讀取資料夾的檢查點；沒有時（初次同步）為 <see langword="null"/>。</summary>
    public Task<SyncCheckpoint?> ReadAsync(FolderId folder, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync((connection, transaction) => Read(connection, transaction, folder), cancellationToken);

    /// <summary>
    /// 在一個讀取交易中讀出檢查點與規劃需要的本機事實，兩者是同一份快照。
    /// </summary>
    public Task<(SyncCheckpoint? Checkpoint, LocalFolderFacts Facts)> ReadForPlanningAsync(FolderId folder, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync(
            (connection, transaction) =>
            {
                SyncCheckpoint? checkpoint = Read(connection, transaction, folder);
                return (checkpoint, Facts(connection, transaction, folder, checkpoint));
            },
            cancellationToken);

    /// <summary>範圍中、世代為 <paramref name="uidValidity"/> 的副本的 UID。</summary>
    public Task<IReadOnlyList<uint>> ReadLocalUidsAsync(FolderId folder, uint uidValidity, UidRange range, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync<IReadOnlyList<uint>>(
            (connection, transaction) => [.. connection.Query<long>(
                "SELECT uid FROM placement WHERE folder_id = @Folder AND uid_validity = @Validity AND uid BETWEEN @First AND @Last",
                new { Folder = folder.Value, Validity = (long)uidValidity, First = (long)range.First, Last = (long)range.Last },
                transaction).Select(uid => (uint)uid)],
            cancellationToken);

    /// <summary>範圍中、世代為 <paramref name="uidValidity"/> 的副本數。</summary>
    public Task<int> CountLocalAsync(FolderId folder, uint uidValidity, UidRange range, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync(
            (connection, transaction) => connection.ExecuteScalar<int>(
                "SELECT count(*) FROM placement WHERE folder_id = @Folder AND uid_validity = @Validity AND uid BETWEEN @First AND @Last",
                new { Folder = folder.Value, Validity = (long)uidValidity, First = (long)range.First, Last = (long)range.Last },
                transaction),
            cancellationToken);

    /// <summary>在寫入交易中寫入檢查點（新增或取代）。必須與它涵蓋的資料在同一個交易中。</summary>
    public static void Write(IWriteTransaction transaction, FolderId folder, SyncCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(checkpoint);
        transaction.Execute(
            """
            INSERT INTO folder_sync (folder_id, uid_validity, uid_next, synced_min_uid, highest_mod_seq, verified_at)
            VALUES (@folder, @validity, @next, @min, @modSeq, @verified)
            ON CONFLICT (folder_id) DO UPDATE SET
                uid_validity = excluded.uid_validity, uid_next = excluded.uid_next, synced_min_uid = excluded.synced_min_uid,
                highest_mod_seq = excluded.highest_mod_seq, verified_at = excluded.verified_at
            """,
            ("@folder", folder.Value),
            ("@validity", (long)checkpoint.UidValidity),
            ("@next", (long)checkpoint.UidNext),
            ("@min", (long)checkpoint.SyncedMinUid),
            ("@modSeq", checkpoint.HighestModSeq is { } modSeq ? (long)modSeq : null),
            ("@verified", checkpoint.VerifiedAt?.ToUnixTimeMilliseconds()));
    }

    /// <summary>在寫入交易中讀取檢查點；沒有時為 <see langword="null"/>。</summary>
    public static SyncCheckpoint? Read(IWriteTransaction transaction, FolderId folder)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return Read(transaction.Connection, transaction.Transaction, folder);
    }

    private static SyncCheckpoint? Read(SqliteConnection connection, SqliteTransaction transaction, FolderId folder)
    {
        CheckpointRow? row = connection.QuerySingleOrDefault<CheckpointRow>(
            """
            SELECT uid_validity AS UidValidity, uid_next AS UidNext, synced_min_uid AS SyncedMinUid,
                   highest_mod_seq AS HighestModSeq, verified_at AS VerifiedAt
            FROM folder_sync WHERE folder_id = @Folder
            """,
            new { Folder = folder.Value },
            transaction);
        return row is null
            ? null
            : new SyncCheckpoint(
                (uint)row.UidValidity,
                (uint)row.UidNext,
                (uint)row.SyncedMinUid,
                row.HighestModSeq is { } modSeq ? (ulong)modSeq : null,
                row.VerifiedAt is { } verified ? DateTimeOffset.FromUnixTimeMilliseconds(verified) : null);
    }

    private static LocalFolderFacts Facts(SqliteConnection connection, SqliteTransaction transaction, FolderId folder, SyncCheckpoint? checkpoint)
    {
        if (checkpoint is null)
        {
            return new LocalFolderFacts(0, null, []);
        }

        var parameters = new
        {
            Folder = folder.Value,
            Validity = (long)checkpoint.UidValidity,
            Min = (long)checkpoint.SyncedMinUid,
            Next = (long)checkpoint.UidNext,
            Limit = SyncPlanner.ShallowScanSize,
        };
        long? highest = connection.ExecuteScalar<long?>(
            "SELECT max(uid) FROM placement WHERE folder_id = @Folder AND uid_validity = @Validity", parameters, transaction);
        int count = connection.ExecuteScalar<int>(
            "SELECT count(*) FROM placement WHERE folder_id = @Folder AND uid_validity = @Validity AND uid >= @Min AND uid < @Next",
            parameters,
            transaction);

        // 與副本數相同的條件；同一個 UID 在一個資料夾與世代中只有一份副本
        uint[] newest = [.. connection.Query<long>(
            "SELECT uid FROM placement WHERE folder_id = @Folder AND uid_validity = @Validity AND uid >= @Min AND uid < @Next ORDER BY uid DESC LIMIT @Limit",
            parameters,
            transaction).Select(uid => (uint)uid)];
        return new LocalFolderFacts(count, highest is { } value ? (uint)value : null, newest);
    }

    private sealed record CheckpointRow(long UidValidity, long UidNext, long SyncedMinUid, long? HighestModSeq, long? VerifiedAt);
}
