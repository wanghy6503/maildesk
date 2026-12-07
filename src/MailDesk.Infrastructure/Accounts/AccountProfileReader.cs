using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Accounts;

/// <summary><see cref="IAccountProfiles"/> 的實作：從郵件資料庫的帳號資料表讀取，順序與資料夾窗格相同。</summary>
public sealed class AccountProfileReader : IAccountProfiles
{
    // 與資料夾窗格相同的順序：排列順序，相同時依識別碼
    private const string Sql =
        "SELECT id, display_name, address, identity_color, kind = '" + MailStore.LocalArchiveKind + "', enabled, sending_paused"
        + " FROM account ORDER BY sort_order, id";

    private readonly IStorageReader _reader;

    public AccountProfileReader(IStorageReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
    }

    public async Task<IReadOnlyList<AccountProfile>> ListAsync(CancellationToken cancellationToken = default)
    {
        List<(long Id, string Name, string Address, long Color, long LocalArchive, long Enabled, long Paused)> rows = await _reader.ReadAsync(
            (connection, transaction) => connection.Query<(long, string, string, long, long, long, long)>(Sql, transaction: transaction).AsList(),
            cancellationToken).ConfigureAwait(false);
        return
        [
            .. rows.Select(row => new AccountProfile(
                new AccountId(row.Id),
                row.Name,
                row.Address,
                (int)row.Color,
                row.LocalArchive != 0,
                row.Enabled != 0,
                row.Paused != 0)),
        ];
    }
}
