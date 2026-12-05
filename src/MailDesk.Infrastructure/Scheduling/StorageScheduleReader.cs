using MailDesk.Core.Scheduling;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Scheduling;

/// <summary>以郵件資料庫的唯讀連線實作的排程讀取。</summary>
public sealed class StorageScheduleReader : IScheduleReader
{
    private readonly IStorageReader _reader;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    public StorageScheduleReader(IStorageReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ScheduleEntry>> ListAsync(string kind, long ownerId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(kind);
        return await _reader.ReadAsync(
            (connection, transaction) =>
            {
                using SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText =
                    """
                    SELECT id, kind, owner_id, due_at, state, created_at, fired_at
                    FROM schedule WHERE kind = @kind AND owner_id = @owner ORDER BY id
                    """;
                command.Parameters.AddWithValue("@kind", kind);
                command.Parameters.AddWithValue("@owner", ownerId);
                using SqliteDataReader rows = command.ExecuteReader();
                var entries = new List<ScheduleEntry>();
                while (rows.Read())
                {
                    entries.Add(new ScheduleEntry(
                        rows.GetInt64(0),
                        rows.GetString(1),
                        rows.GetInt64(2),
                        DateTimeOffset.FromUnixTimeMilliseconds(rows.GetInt64(3)),
                        ScheduleSql.Parse(rows.GetString(4)),
                        DateTimeOffset.FromUnixTimeMilliseconds(rows.GetInt64(5)),
                        rows.IsDBNull(6) ? null : DateTimeOffset.FromUnixTimeMilliseconds(rows.GetInt64(6))));
                }

                return entries;
            },
            cancellationToken).ConfigureAwait(false);
    }
}
