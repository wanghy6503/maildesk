using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Storage.Mail;

/// <summary>資料庫中的列舉值名稱與寫入交易上的命令輔助方法。</summary>
internal static class MailSql
{
    public const string ViewKind = "view";
    public const string FolderKind = "folder";
    public const string LabelKind = "label";

    public const string GeneralRole = "general";
    public const string DraftsRole = "drafts";
    public const string AllRole = "all";
    public const string JunkRole = "junk";
    public const string TrashRole = "trash";
    public const string StarredViewRole = "starred";
    public const string AllMailViewRole = "all_mail";

    public const string DetectedSource = "detected";
    public const string UserSource = "user";

    public const string BodyPartRole = "body";
    public const string AttachmentPartRole = "attachment";

    /// <summary>
    /// 每條連線上已準備好的命令，以 SQL 文字為鍵。準備敘述的成本是執行一次的數倍，而寫入一封郵件要十幾個敘述，
    /// 所以同一條連線重複使用命令；連線物件被回收時快取一併消失，命令持有的敘述由連線關閉時釋放。
    /// 一條連線同時只由一個執行緒使用，所以每條連線的快取不需要鎖。
    /// </summary>
    private static readonly ConditionalWeakTable<SqliteConnection, CommandCache> Commands = new();

    public static string Name(CollectionKind kind) => kind switch
    {
        CollectionKind.Folder => FolderKind,
        CollectionKind.Label => LabelKind,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static string Name(CollectionRole role) => role switch
    {
        CollectionRole.General => GeneralRole,
        CollectionRole.Inbox => "inbox",
        CollectionRole.Drafts => DraftsRole,
        CollectionRole.Sent => "sent",
        CollectionRole.Archive => "archive",
        CollectionRole.All => AllRole,
        CollectionRole.Junk => JunkRole,
        CollectionRole.Trash => TrashRole,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
    };

    public static string Name(AccountProvider provider) => provider switch
    {
        AccountProvider.Imap => "imap",
        AccountProvider.Gmail => "gmail",
        AccountProvider.Microsoft => "microsoft",
        _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, null),
    };

    public static string Name(PartRole role) => role switch
    {
        PartRole.Body => BodyPartRole,
        PartRole.Inline => "inline",
        PartRole.Attachment => AttachmentPartRole,
        PartRole.Other => "other",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
    };

    /// <summary>以 JSON 陣列傳遞一組識別碼，SQL 中以 <c>json_each</c> 展開，一個參數就能涵蓋整批。</summary>
    public static string JsonArray(IEnumerable<long> values) =>
        "[" + string.Join(',', values.Select(v => v.ToString(CultureInfo.InvariantCulture))) + "]";

    public static string JsonArray(IEnumerable<string> values) => MailJson.Strings(values);

    /// <summary>執行沒有結果列的敘述，傳回影響的列數。</summary>
    public static int Execute(this IWriteTransaction transaction, string sql, params (string Name, object? Value)[] parameters) =>
        Prepare(transaction, sql, parameters).ExecuteNonQuery();

    /// <summary>第一列第一欄的整數；沒有列或值是 NULL 時為 <see langword="null"/>。</summary>
    public static long? Int64OrNull(this IWriteTransaction transaction, string sql, params (string Name, object? Value)[] parameters) =>
        Prepare(transaction, sql, parameters).ExecuteScalar() is long value ? value : null;

    /// <summary>第一列第一欄的整數，必須存在。</summary>
    public static long Int64(this IWriteTransaction transaction, string sql, params (string Name, object? Value)[] parameters) =>
        transaction.Int64OrNull(sql, parameters) ?? throw new InvalidOperationException("The statement returned no value.");

    /// <summary>讀出所有結果列。讀取器在傳回前關閉，所以 <paramref name="map"/> 不得再執行其他命令。</summary>
    public static List<T> Query<T>(this IWriteTransaction transaction, string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] parameters)
    {
        using SqliteDataReader reader = Prepare(transaction, sql, parameters).ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add(map(reader));
        }

        return rows;
    }

    public static string? StringOrNull(this SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    public static long? Int64OrNull(this SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetInt64(ordinal);

    public static bool Boolean(this SqliteDataReader reader, int ordinal) => reader.GetInt64(ordinal) != 0;

    private static SqliteCommand Prepare(IWriteTransaction transaction, string sql, (string Name, object? Value)[] parameters)
    {
        SqliteConnection connection = transaction.Connection;
        CommandCache cache = Commands.GetOrCreateValue(connection);

        // 同一個連線物件關閉後重新開啟時是另一個資料庫控制代碼，先前準備的命令不再適用
        if (!ReferenceEquals(cache.Handle, connection.Handle))
        {
            foreach (SqliteCommand stale in cache.Commands.Values)
            {
                stale.Dispose();
            }

            cache.Commands.Clear();
            cache.Handle = connection.Handle;
        }

        if (!cache.Commands.TryGetValue(sql, out SqliteCommand? command))
        {
            command = connection.CreateCommand();
#pragma warning disable CA2100 // 所有 SQL 都是郵件儲存中的常數，值一律以參數傳遞
            command.CommandText = sql;
#pragma warning restore CA2100
            cache.Commands[sql] = command;
        }

        command.Transaction = transaction.Transaction;
        command.Parameters.Clear();
        foreach ((string name, object? value) in parameters)
        {
            command.Parameters.AddWithValue(name, value switch
            {
                null => DBNull.Value,
                bool flag => flag ? 1L : 0L,
                _ => value,
            });
        }

        return command;
    }

    /// <summary>一條連線的命令快取與準備這些命令時的資料庫控制代碼。</summary>
    private sealed class CommandCache
    {
        public object? Handle { get; set; }

        public Dictionary<string, SqliteCommand> Commands { get; } = new(StringComparer.Ordinal);
    }
}
