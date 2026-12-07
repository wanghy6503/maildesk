using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Storage.Identities;

/// <summary>
/// 寄件身分的寫入：新增別名、修改與刪除，都在呼叫端提供的寫入交易中同步執行。
/// 「我的位址」改變時（新增、刪除、位址的等價形式改變）在同一個交易中要求郵件儲存重算該帳號的所有討論串。
/// </summary>
public sealed class IdentityStore
{
    private const string IdentityColumns =
        """
        SELECT id AS Id, account_id AS Account, address AS Address, display_name AS DisplayName, reply_to AS ReplyTo,
               signature_id AS Signature, is_account AS IsAccount, sort_order AS SortOrder, version AS Version
        FROM identity
        """;

    private readonly MailStore _mail;
    private readonly TimeProvider _time;

    /// <param name="mail">郵件儲存（討論串的重算）；必須是同一個寫入者登錄的交易參與者。</param>
    /// <param name="time">新增身分的建立時間。</param>
    public IdentityStore(MailStore mail, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(mail);
        ArgumentNullException.ThrowIfNull(time);
        _mail = mail;
        _time = time;
    }

    /// <summary>所有帳號（包含停用中的）與它們的身分，依帳號的排序，帳號內依身分的排序。</summary>
    public static IReadOnlyList<IdentityAccount> List(SqliteConnection connection, SqliteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ILookup<long, SendingIdentity> identities = connection.Query<IdentityRow>(IdentityColumns + " ORDER BY sort_order, id", transaction: transaction)
            .Select(ToIdentity)
            .ToLookup(identity => identity.Account.Value);
        return [.. connection.Query<(long Id, string Address, string DisplayName, long Enabled)>(
                "SELECT id, address, display_name, enabled FROM account WHERE kind = 'server' ORDER BY sort_order, id",
                transaction: transaction)
            .Select(account => new IdentityAccount(
                new AccountId(account.Id),
                account.Address,
                account.DisplayName,
                account.Enabled != 0,
                [.. identities[account.Id]]))];
    }

    /// <summary>為帳號新增一個別名身分，排在帳號所有身分之後；成功時重算帳號的討論串。</summary>
    public IdentityChangeResult Add(IWriteTransaction transaction, AccountId account, IdentityEdit edit)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(edit);
        if (transaction.Int64OrNull("SELECT id FROM account WHERE id = @id", ("@id", account.Value)) is null)
        {
            return new IdentityChangeResult(IdentityChangeStatus.NotFound);
        }

        IdentityEdit normalized = IdentityRules.Normalize(edit);
        IdentityChangeStatus status = Check(transaction, account, normalized, current: null);
        if (status != IdentityChangeStatus.Saved)
        {
            return new IdentityChangeResult(status);
        }

        long id = transaction.Int64(
            """
            INSERT INTO identity (account_id, address, display_name, reply_to, signature_id, is_account, sort_order, created_at)
            VALUES (@account, @address, @name, @replyTo, @signature, 0,
                    (SELECT coalesce(max(sort_order) + 1, 0) FROM identity WHERE account_id = @account), @now)
            RETURNING id
            """,
            ("@account", account.Value),
            ("@address", normalized.Address),
            ("@name", normalized.DisplayName),
            ("@replyTo", normalized.ReplyTo),
            ("@signature", normalized.DefaultSignature?.Value),
            ("@now", _time.GetUtcNow().ToUnixTimeMilliseconds()));
        _mail.RecomputeAccountThreads(transaction, account);
        return new IdentityChangeResult(IdentityChangeStatus.Saved, new IdentityId(id));
    }

    /// <summary>
    /// 修改一個身分。位址、顯示名稱或回覆地址改變時版本加一；位址的等價形式改變時重算帳號的討論串。
    /// </summary>
    public IdentityChangeResult Update(IWriteTransaction transaction, IdentityId identity, IdentityEdit edit)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(edit);
        if (Load(transaction, identity) is not { } current)
        {
            return new IdentityChangeResult(IdentityChangeStatus.NotFound);
        }

        IdentityEdit normalized = IdentityRules.Normalize(edit);
        IdentityChangeStatus status = Check(transaction, current.Account, normalized, current);
        if (status != IdentityChangeStatus.Saved)
        {
            return new IdentityChangeResult(status);
        }

        transaction.Execute(
            """
            UPDATE identity SET address = @address, display_name = @name, reply_to = @replyTo, signature_id = @signature,
                                version = version + @bump
            WHERE id = @id
            """,
            ("@address", normalized.Address),
            ("@name", normalized.DisplayName),
            ("@replyTo", normalized.ReplyTo),
            ("@signature", normalized.DefaultSignature?.Value),
            ("@bump", IdentityRules.ChangesVersion(current, normalized) ? 1 : 0),
            ("@id", identity.Value));
        if (IdentityRules.ChangesMyAddresses(current, normalized))
        {
            _mail.RecomputeAccountThreads(transaction, current.Account);
        }

        return new IdentityChangeResult(IdentityChangeStatus.Saved, identity);
    }

    /// <summary>
    /// 刪除一個別名身分：使用它的草稿（任何狀態）改用同一帳號的帳號身分，再刪除身分並重算帳號的討論串。
    /// 以它為寄件者的寄送的身分由資料庫設為空，提交前的檢查會擋下它們。帳號身分不能刪除。
    /// </summary>
    public IdentityChangeResult Delete(IWriteTransaction transaction, IdentityId identity)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (Load(transaction, identity) is not { } current)
        {
            return new IdentityChangeResult(IdentityChangeStatus.NotFound);
        }

        if (current.IsAccountIdentity)
        {
            return new IdentityChangeResult(IdentityChangeStatus.AccountIdentityRequired);
        }

        transaction.Execute(
            """
            UPDATE draft SET identity_id = (SELECT id FROM identity WHERE account_id = @account AND is_account = 1)
            WHERE identity_id = @id
            """,
            ("@account", current.Account.Value),
            ("@id", identity.Value));
        transaction.Execute("DELETE FROM identity WHERE id = @id", ("@id", identity.Value));
        _mail.RecomputeAccountThreads(transaction, current.Account);
        return new IdentityChangeResult(IdentityChangeStatus.Saved);
    }

    private static IdentityChangeStatus Check(IWriteTransaction transaction, AccountId account, IdentityEdit edit, SendingIdentity? current)
    {
        List<SendingIdentity> existing = [.. transaction.Connection.Query<IdentityRow>(
                IdentityColumns + " WHERE account_id = @account",
                new { account = account.Value },
                transaction.Transaction)
            .Select(ToIdentity)];
        IdentityChangeStatus status = IdentityRules.Validate(edit, existing, current);
        if (status == IdentityChangeStatus.Saved && edit.DefaultSignature is { } signature
            && transaction.Int64OrNull("SELECT id FROM signature WHERE id = @id", ("@id", signature.Value)) is null)
        {
            return IdentityChangeStatus.SignatureNotFound;
        }

        return status;
    }

    private static SendingIdentity? Load(IWriteTransaction transaction, IdentityId identity) =>
        transaction.Connection.Query<IdentityRow>(IdentityColumns + " WHERE id = @id", new { id = identity.Value }, transaction.Transaction)
            .Select(ToIdentity)
            .FirstOrDefault();

    private static SendingIdentity ToIdentity(IdentityRow row) =>
        new(
            new IdentityId(row.Id),
            new AccountId(row.Account),
            row.Address,
            row.DisplayName,
            row.ReplyTo,
            row.Signature is { } signature ? new SignatureId(signature) : null,
            row.IsAccount != 0,
            (int)row.SortOrder,
            row.Version);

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
