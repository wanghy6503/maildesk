using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Mailbox;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MailDesk.Infrastructure.Storage.Identities;

/// <summary>以郵件資料庫的身分表實作的寄件身分查詢。每次呼叫都重新讀取，所以身分的變更立即反映。</summary>
public sealed class StorageIdentityDirectory : IIdentityDirectory
{
    private const string ListSql =
        """
        SELECT i.id AS Id, i.account_id AS Account, i.address AS Address, i.display_name AS DisplayName, i.reply_to AS ReplyTo,
               i.signature_id AS Signature, i.is_account AS IsAccount, i.sort_order AS SortOrder, i.version AS Version
        FROM identity i JOIN account a ON a.id = i.account_id
        WHERE a.enabled = 1
        ORDER BY a.sort_order, a.id, i.sort_order, i.id
        """;

    private readonly IStorageReader _reader;

    /// <param name="reader">郵件資料庫的讀取。</param>
    public StorageIdentityDirectory(IStorageReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
    }

    public Task<IReadOnlyList<SendingIdentity>> ListAsync(CancellationToken cancellationToken = default) =>
        _reader.ReadAsync<IReadOnlyList<SendingIdentity>>(List, cancellationToken);

    private static List<SendingIdentity> List(SqliteConnection connection, SqliteTransaction transaction) =>
        [.. connection.Query<IdentityRow>(ListSql, transaction: transaction)
            .Select(row => new SendingIdentity(
                new IdentityId(row.Id),
                new AccountId(row.Account),
                row.Address,
                row.DisplayName,
                row.ReplyTo,
                row.Signature is { } signature ? new SignatureId(signature) : null,
                row.IsAccount != 0,
                (int)row.SortOrder,
                row.Version))];

#pragma warning disable CA1812 // 由 Dapper 以反射建立
    private sealed class IdentityRow
    {
        public long Id { get; init; }

        public long Account { get; init; }

        public string Address { get; init; } = string.Empty;

        public string DisplayName { get; init; } = string.Empty;

        public string? ReplyTo { get; init; }

        public long? Signature { get; init; }

        public long IsAccount { get; init; }

        public long SortOrder { get; init; }

        public long Version { get; init; }
    }
#pragma warning restore CA1812
}

/// <summary>寄件身分查詢的相依注入註冊。</summary>
public static class IdentityDirectoryServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IIdentityDirectory"/>（單一實例）。需要容器中已有 <see cref="IStorageReader"/>，它由郵件儲存的註冊提供。
    /// 已註冊過時不覆寫。
    /// </summary>
    public static IServiceCollection AddIdentityDirectory(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IIdentityDirectory>(provider => new StorageIdentityDirectory(provider.GetRequiredService<IStorageReader>()));
        return services;
    }
}
