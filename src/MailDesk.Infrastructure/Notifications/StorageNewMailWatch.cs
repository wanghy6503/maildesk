using MailDesk.Core.Mailbox;
using MailDesk.Core.Notifications;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Notifications;

/// <summary>
/// <see cref="INewMailWatch"/> 的實作：新到達的郵件由交易參與者在寫入它們的交易中回報（與規則、智慧整理同一個來源），
/// 之後的變動由變更集回報，事實在要判斷的那一刻以唯讀連線查出。
/// </summary>
/// <remarks>
/// <para>
/// 必須登錄在郵件儲存之後：事實中的未讀、副本與孤兒狀態讀取的是郵件儲存在提交前重算的結果。
/// </para>
/// <para>
/// 事件在寫入者的執行緒上引發，處理常式必須立即返回。
/// </para>
/// </remarks>
public sealed class StorageNewMailWatch : ITransactionParticipant, INewMailWatch, IDisposable
{
    // 帳號的收件匣（使用標籤的帳號是收件匣標籤）是唯一的；沒有收件匣的帳號不在結果中。
    // 在收件匣以副本或標籤判斷，與規則的新到達相同
    private const string FactsSql =
        """
        SELECT m.id, m.thread_id, m.account_id, a.display_name, a.address, a.kind, f.id, f.kind,
               m.addresses, m.subject, m.snippet, m.is_unread,
               EXISTS (SELECT 1 FROM placement p WHERE p.message_id = m.id AND p.folder_id = f.id)
               OR EXISTS (SELECT 1 FROM message_label l WHERE l.message_id = m.id AND l.label_id = f.id),
               EXISTS (SELECT 1 FROM folder d WHERE d.account_id = a.id AND d.role IN ('archive', 'all'))
        FROM message m
        JOIN account a ON a.id = m.account_id
        JOIN folder f ON f.account_id = a.id AND f.role = 'inbox'
        WHERE m.id IN (SELECT value FROM json_each(@ids)) AND m.orphaned_at IS NULL
        """;

    private const string OwnAddressesSql =
        """
        SELECT a.id, a.address FROM account a WHERE a.id IN (SELECT value FROM json_each(@accounts))
        UNION
        SELECT i.account_id, i.address FROM identity i WHERE i.account_id IN (SELECT value FROM json_each(@accounts))
        """;

    private const string LocalArchiveKind = "local_archive";

    private readonly IStorageReader _reader;
    private readonly Func<IChangeSetFeed> _feed;
    private readonly Lock _gate = new();
    private IDisposable? _changes;
    private EventHandler? _changed;
    private bool _disposed;

    /// <param name="reader">唯讀連線；事實在要判斷的那一刻由它讀取。</param>
    /// <param name="changes">
    /// 取得變更集；郵件或討論串變動時引發 <see cref="Changed"/>。第一次有人訂閱 <see cref="Changed"/> 時才取得並訂閱：
    /// 這個物件同時是寫入者的交易參與者，建構時寫入者本身還沒建好，變更集正是寫入者。
    /// </param>
    public StorageNewMailWatch(IStorageReader reader, Func<IChangeSetFeed> changes)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(changes);
        _reader = reader;
        _feed = changes;
    }

    /// <inheritdoc/>
    public event EventHandler<NewMailArrivedEventArgs>? Arrived;

    /// <inheritdoc/>
    public event EventHandler? Changed
    {
        add
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _changes ??= _feed().Subscribe(OnChanges);
                _changed += value;
            }
        }

        remove
        {
            lock (_gate)
            {
                _changed -= value;
            }
        }
    }

    /// <inheritdoc/>
    public void BeforeCommit(IWriteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        MailWriteLog log = transaction.State<MailWriteLog>();
        if (log.Arrived.Count == 0)
        {
            return;
        }

        Arrived?.Invoke(this, new NewMailArrivedEventArgs([.. log.Arrived]));
    }

    /// <inheritdoc/>
    public async ValueTask<IReadOnlyList<NewMailFacts>> ReadAsync(IReadOnlyList<MessageId> messages, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (messages.Count == 0)
        {
            return [];
        }

        string ids = MailSql.JsonArray(messages.Select(message => message.Value));
        Dictionary<MessageId, NewMailFacts> found = await _reader
            .ReadAsync((connection, transaction) => Read(connection, transaction, ids), cancellationToken)
            .ConfigureAwait(false);
        return [.. messages.Select(message => found.GetValueOrDefault(message)).OfType<NewMailFacts>()];
    }

    /// <summary>取消變更集的訂閱。</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _changes?.Dispose();
            _changes = null;
            _changed = null;
        }
    }

    private static Dictionary<MessageId, NewMailFacts> Read(SqliteConnection connection, SqliteTransaction transaction, string ids)
    {
        List<Row> rows = Query(connection, transaction, FactsSql, Row.Read, ("@ids", ids));
        if (rows.Count == 0)
        {
            return [];
        }

        ILookup<long, string> own = Query(
                connection,
                transaction,
                OwnAddressesSql,
                reader => (Account: reader.GetInt64(0), Address: reader.GetString(1)),
                ("@accounts", MailSql.JsonArray(rows.Select(row => row.Account).Distinct())))
            .ToLookup(row => row.Account, row => row.Address);

        var facts = new Dictionary<MessageId, NewMailFacts>(rows.Count);
        foreach (Row row in rows)
        {
            HashSet<string> self = new(own[row.Account], StringComparer.OrdinalIgnoreCase);
            IReadOnlyList<EmailAddress> from = MailJson.All(row.Addresses).From;
            facts[new MessageId(row.Message)] = new NewMailFacts(
                new MessageId(row.Message),
                new ThreadId(row.Thread),
                new AccountId(row.Account),
                row.AccountName.Length > 0 ? row.AccountName : row.AccountAddress,
                new FolderId(row.Inbox),
                row.InboxIsLabel,
                from.Count > 0 ? from[0] : new EmailAddress(null, string.Empty),
                row.Subject,
                row.Snippet,
                row.IsUnread,
                row.IsInInbox,
                from.Any(sender => self.Contains(sender.Address.Trim())),
                row.SupportsArchive,
                row.IsLocalArchive);
        }

        return facts;
    }

    private static List<T> Query<T>(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sql,
        Func<SqliteDataReader, T> map,
        params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // 只有這個類別中的常數 SQL，值一律以參數傳遞
        command.CommandText = sql;
#pragma warning restore CA2100
        foreach ((string name, object? value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        using SqliteDataReader reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add(map(reader));
        }

        return rows;
    }

    private void OnChanges(ChangeSet changes)
    {
        if (changes.Messages.Count > 0 || changes.Threads.Count > 0)
        {
            EventHandler? changed;
            lock (_gate)
            {
                changed = _changed;
            }

            changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed record Row(
        long Message,
        long Thread,
        long Account,
        string AccountName,
        string AccountAddress,
        bool IsLocalArchive,
        long Inbox,
        bool InboxIsLabel,
        string Addresses,
        string Subject,
        string? Snippet,
        bool IsUnread,
        bool IsInInbox,
        bool SupportsArchive)
    {
        public static Row Read(SqliteDataReader reader) => new(
            reader.GetInt64(0),
            reader.GetInt64(1),
            reader.GetInt64(2),
            reader.GetString(3),
            reader.GetString(4),
            string.Equals(reader.GetString(5), LocalArchiveKind, StringComparison.Ordinal),
            reader.GetInt64(6),
            string.Equals(reader.GetString(7), MailSql.LabelKind, StringComparison.Ordinal),
            reader.GetString(8),
            reader.GetString(9),
            reader.StringOrNull(10),
            reader.Boolean(11),
            reader.Boolean(12),
            reader.Boolean(13));
    }
}
