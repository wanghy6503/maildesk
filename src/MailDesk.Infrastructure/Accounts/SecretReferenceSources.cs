using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Storage;

namespace MailDesk.Infrastructure.Accounts;

/// <summary>
/// 所有帳號的連線設定參照的機密，在同一個讀取交易中取得。設定無法解讀時仍從原始內容中找出看得出來的參照，
/// 與移除帳號時的規則相同，所以讀不懂的設定參照的機密不會被當成無主的而刪除。
/// </summary>
public sealed class AccountSettingsSecretSource : ISecretReferenceSource
{
    private readonly IStorageReader _reader;

    public AccountSettingsSecretSource(IStorageReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
    }

    public async Task<IReadOnlySet<SecretId>> ListReferencedSecretsAsync(CancellationToken cancellationToken = default)
    {
        List<string> documents = await _reader.ReadAsync(
            (connection, transaction) => connection.Query<string>("SELECT settings FROM account", transaction: transaction).AsList(),
            cancellationToken).ConfigureAwait(false);
        var secrets = new HashSet<SecretId>();
        foreach (string json in documents)
        {
            AccountSettingsReadResult result = AccountSettingsDocument.Parse(json, out _);
            secrets.UnionWith(result.IsLoaded ? result.Settings.SecretReferences : AccountSettingsDocument.FindSecretReferences(json));
        }

        return secrets;
    }
}

/// <summary>OAuth 用戶端登錄參照的機密（用戶端密鑰）。</summary>
public sealed class OAuthClientSecretSource : ISecretReferenceSource
{
    private readonly IOAuthClientRegistry _registry;

    public OAuthClientSecretSource(IOAuthClientRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _registry = registry;
    }

    public Task<IReadOnlySet<SecretId>> ListReferencedSecretsAsync(CancellationToken cancellationToken = default) =>
        _registry.ListSecretsAsync(cancellationToken);
}
