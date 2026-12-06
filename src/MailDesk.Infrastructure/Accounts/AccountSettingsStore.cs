using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Accounts;

/// <summary>
/// 以 <c>account.settings</c> 欄位保存帳號連線設定（帶版本的 JSON，只有機密的參照）。
/// 只讀寫這個欄位；帳號列的建立與刪除不在這裡。
/// </summary>
/// <remarks>
/// 讀到無法解讀或較新版本的設定時回報需要重新設定，不改寫原本的內容：
/// 較新版本的應用程式日後仍能讀它，使用者也能看到原本的設定被保留。只有使用者重新設定後的寫入會取代它。
/// </remarks>
public sealed partial class AccountSettingsStore : IAccountSettingsStore
{
    private readonly IStorageWriter _writer;
    private readonly IStorageReader _reader;
    private readonly ILogger _logger;

    public AccountSettingsStore(IStorageWriter writer, IStorageReader reader, ILogger<AccountSettingsStore> logger)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(logger);
        _writer = writer;
        _reader = reader;
        _logger = logger;
    }

    public async Task<AccountSettingsReadResult> ReadAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        string? json = await ReadColumnAsync(account, cancellationToken).ConfigureAwait(false);
        if (json is null)
        {
            return AccountSettingsReadResult.Unavailable(AccountSettingsStatus.AccountNotFound);
        }

        AccountSettingsReadResult result = AccountSettingsDocument.Parse(json, out string? failurePath);
        if (result.Status is AccountSettingsStatus.Unreadable or AccountSettingsStatus.NewerVersion)
        {
            SettingsUnusable(_logger, account.Value, result.Status, failurePath ?? "-");
        }

        return result;
    }

    public Task<bool> WriteAsync(AccountId account, AccountConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string json = AccountSettingsDocument.Serialize(settings);
        return _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                string? previous = transaction.Connection.QuerySingleOrDefault<string?>(
                    "SELECT settings FROM account WHERE id = @Id",
                    new { Id = account.Value },
                    transaction.Transaction);
                if (previous is null)
                {
                    return false;
                }

                // 寄信的登入設定改變時寄件設定的版本加一：排程在改變之前的寄送因此在提交前被攔下、轉為需要處理，
                // 不會默默以另一組登入寄出。只換了機密（例如重新輸入密碼或重新授權）不算改變
                bool outgoingChanged = AccountSettingsDocument.Parse(previous, out _).Settings is not { } before
                    || !SameLogin(before.Outgoing, settings.Outgoing);
                transaction.Connection.Execute(
                    outgoingChanged
                        ? "UPDATE account SET settings = @Settings, outgoing_version = outgoing_version + 1 WHERE id = @Id"
                        : "UPDATE account SET settings = @Settings WHERE id = @Id",
                    new { Settings = json, Id = account.Value },
                    transaction.Transaction);
                transaction.Changes.AccountChanged(account);
                return true;
            },
            cancellationToken);
    }

    /// <summary>兩組寄信設定以同一個帳號登入同一部伺服器：主機、連接埠、加密方式、使用者名稱與驗證方式都相同。</summary>
    private static bool SameLogin(ServerSettings before, ServerSettings after) =>
        string.Equals(before.Host, after.Host, StringComparison.OrdinalIgnoreCase)
        && before.Port == after.Port
        && before.Security == after.Security
        && string.Equals(before.UserName, after.UserName, StringComparison.OrdinalIgnoreCase)
        && before.Authentication == after.Authentication;

    public async Task<IReadOnlySet<SecretId>> ListSecretsAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        string? json = await ReadColumnAsync(account, cancellationToken).ConfigureAwait(false);
        if (json is null)
        {
            return new HashSet<SecretId>();
        }

        AccountSettingsReadResult result = AccountSettingsDocument.Parse(json, out _);
        return result.IsLoaded
            ? result.Settings.SecretReferences
            : AccountSettingsDocument.FindSecretReferences(json).ToHashSet();
    }

    private Task<string?> ReadColumnAsync(AccountId account, CancellationToken cancellationToken) =>
        _reader.ReadAsync(
            (connection, transaction) => connection.QuerySingleOrDefault<string?>(
                "SELECT settings FROM account WHERE id = @Id",
                new { Id = account.Value },
                transaction),
            cancellationToken);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Connection settings of account {AccountId} cannot be used ({Status} at {JsonPath}); they are kept unchanged until the account is set up again")]
    private static partial void SettingsUnusable(ILogger logger, long accountId, AccountSettingsStatus status, string jsonPath);
}
