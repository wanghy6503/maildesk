using System.Globalization;
using System.Text.Json;
using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.OAuth;

/// <summary>
/// 以 <c>oauth_client</c> 資料表保存的 OAuth 用戶端登錄，每個供應者一列；用戶端密鑰是機密，資料表只有它的參照。
/// </summary>
/// <remarks>
/// 重新匯入的順序：先建立新的密鑰機密，再在一個交易中取代登錄，提交之後才刪除舊的密鑰。
/// 取代失敗時刪除剛建立的密鑰；所以登錄從不參照已刪除的密鑰，新的密鑰也不會在失敗後無人參照
/// （刪除本身失敗或程序在途中結束時留下的機密，由啟動後的機密清理處理）。
/// </remarks>
public sealed partial class OAuthClientRegistry : IOAuthClientRegistry
{
    /// <summary>用戶端設定檔的大小上限；真正的設定檔不到 1 KB。</summary>
    private const int MaxClientFileLength = 64 * 1024;

    private readonly IStorageWriter _writer;
    private readonly IStorageReader _reader;
    private readonly ISecretStore _secrets;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    public OAuthClientRegistry(IStorageWriter writer, IStorageReader reader, ISecretStore secrets, TimeProvider timeProvider, ILogger<OAuthClientRegistry> logger)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _writer = writer;
        _reader = reader;
        _secrets = secrets;
        _time = timeProvider;
        _logger = logger;
    }

    public async Task<OAuthClientRegistration?> GetAsync(OAuthProvider provider, CancellationToken cancellationToken = default)
    {
        string key = Key(provider);
        List<(string ClientId, string? ClientSecret, string? Tenant)> rows = await _reader.ReadAsync(
            (connection, transaction) => connection.Query<(string ClientId, string? ClientSecret, string? Tenant)>(
                "SELECT client_id, client_secret, tenant FROM oauth_client WHERE provider = @Provider",
                new { Provider = key },
                transaction).AsList(),
            cancellationToken).ConfigureAwait(false);
        if (rows.Count == 0)
        {
            return null;
        }

        (string clientId, string? clientSecret, string? tenant) = rows[0];
        return new OAuthClientRegistration(provider, clientId, clientSecret is null ? null : SecretId.Parse(clientSecret), tenant);
    }

    public async Task<OAuthClientImportResult> ImportGoogleAsync(string clientFileContent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(clientFileContent);
        (string? clientId, string? clientSecret, OAuthClientImportProblem? problem) = ParseGoogleClientFile(clientFileContent);
        if (problem is { } rejected)
        {
            ImportRejected(_logger, OAuthProvider.Google, rejected);
            return OAuthClientImportResult.Rejected(rejected);
        }

        cancellationToken.ThrowIfCancellationRequested();
        SecretId secret = _secrets.Create(clientSecret!);
        var registration = new OAuthClientRegistration(OAuthProvider.Google, clientId!, secret, null);
        await ReplaceAsync(registration, cancellationToken).ConfigureAwait(false);
        return OAuthClientImportResult.Imported(registration);
    }

    public async Task<OAuthClientImportResult> ImportMicrosoftAsync(string clientId, string? tenant, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(clientId);

        // 應用程式（用戶端）識別碼是 GUID；統一成小寫的標準格式，打錯時在匯入就發現，不必等到登入
        if (!Guid.TryParse(clientId.Trim(), out Guid applicationId))
        {
            OAuthClientImportProblem problem = clientId.Trim().Length == 0 ? OAuthClientImportProblem.MissingClientId : OAuthClientImportProblem.InvalidClientId;
            ImportRejected(_logger, OAuthProvider.Microsoft, problem);
            return OAuthClientImportResult.Rejected(problem);
        }

        string? normalizedTenant = string.IsNullOrWhiteSpace(tenant) ? null : tenant.Trim();
        OAuthClientRegistration registration;
        try
        {
            registration = new OAuthClientRegistration(OAuthProvider.Microsoft, applicationId.ToString("D", CultureInfo.InvariantCulture), null, normalizedTenant);
        }
        catch (ArgumentException)
        {
            // 識別碼已經檢查過，建構失敗只會是租用戶的格式
            ImportRejected(_logger, OAuthProvider.Microsoft, OAuthClientImportProblem.InvalidTenant);
            return OAuthClientImportResult.Rejected(OAuthClientImportProblem.InvalidTenant);
        }

        await ReplaceAsync(registration, cancellationToken).ConfigureAwait(false);
        return OAuthClientImportResult.Imported(registration);
    }

    public async Task<OAuthClientRegistration?> CopyForAccountAsync(OAuthProvider provider, CancellationToken cancellationToken = default)
    {
        OAuthClientRegistration? registered = await GetAsync(provider, cancellationToken).ConfigureAwait(false);
        if (registered?.ClientSecret is not { } secret)
        {
            return registered;
        }

        string value = _secrets.Read(secret) switch
        {
            SecretFound found => found.Value,
            SecretMissing => throw new MailErrorException(new MailError(MailErrorReason.SecretMissing, "registered-client-secret")),
            _ => throw new MailErrorException(new MailError(MailErrorReason.SecretUndecryptable, "registered-client-secret")),
        };
        SecretId copy = _secrets.Create(value);
        ClientCopied(_logger, provider, copy.LogPrefix);
        return new OAuthClientRegistration(provider, registered.ClientId, copy, registered.Tenant);
    }

    public async Task<IReadOnlySet<SecretId>> ListSecretsAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string> values = await _reader.ReadAsync(
            (connection, transaction) => (IReadOnlyList<string>)connection.Query<string>(
                "SELECT client_secret FROM oauth_client WHERE client_secret IS NOT NULL",
                transaction: transaction).AsList(),
            cancellationToken).ConfigureAwait(false);
        return values.Select(SecretId.Parse).ToHashSet();
    }

    private static string Key(OAuthProvider provider) => provider switch
    {
        OAuthProvider.Google => "google",
        OAuthProvider.Microsoft => "microsoft",
        _ => throw new ArgumentOutOfRangeException(nameof(provider), "The OAuth provider is not a defined value."),
    };

    /// <summary>
    /// 解析 Google 的用戶端設定檔，只取用 <c>installed</c> 中的 <c>client_id</c> 與 <c>client_secret</c>；
    /// 檔案中的端點網址一律忽略，端點只來自供應者描述。
    /// </summary>
    private static (string? ClientId, string? ClientSecret, OAuthClientImportProblem? Problem) ParseGoogleClientFile(string content)
    {
        if (content.Length > MaxClientFileLength)
        {
            return (null, null, OAuthClientImportProblem.NotClientFile);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(content, new JsonDocumentOptions { MaxDepth = 16, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException)
        {
            return (null, null, OAuthClientImportProblem.NotClientFile);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, null, OAuthClientImportProblem.NotClientFile);
            }

            if (!root.TryGetProperty("installed", out JsonElement installed) || installed.ValueKind != JsonValueKind.Object)
            {
                // 其他類型（例如 web）的設定檔也是一個以類型為名、含有 client_id 的物件
                bool otherClientType = root.EnumerateObject().Any(property => property.Value.ValueKind == JsonValueKind.Object && property.Value.TryGetProperty("client_id", out _));
                return (null, null, otherClientType ? OAuthClientImportProblem.NotDesktopClient : OAuthClientImportProblem.NotClientFile);
            }

            string? clientId = StringProperty(installed, "client_id")?.Trim();
            if (string.IsNullOrEmpty(clientId))
            {
                return (null, null, OAuthClientImportProblem.MissingClientId);
            }

            if (clientId.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            {
                return (null, null, OAuthClientImportProblem.InvalidClientId);
            }

            string? clientSecret = StringProperty(installed, "client_secret");
            return string.IsNullOrEmpty(clientSecret)
                ? (null, null, OAuthClientImportProblem.MissingClientSecret)
                : (clientId, clientSecret, null);
        }
    }

    private static string? StringProperty(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>
    /// 以 <paramref name="registration"/> 取代供應者的登錄，提交之後刪除舊的密鑰；取代失敗時刪除新的密鑰（若有）。
    /// </summary>
    private async Task ReplaceAsync(OAuthClientRegistration registration, CancellationToken cancellationToken)
    {
        string key = Key(registration.Provider);
        long importedAt = _time.GetUtcNow().ToUnixTimeMilliseconds();
        string? previousSecret;
        try
        {
            previousSecret = await _writer.ExecuteAsync(
                WritePriority.Interactive,
                ChangeOrigin.LocalAction,
                transaction =>
                {
                    string? previous = transaction.Connection.QuerySingleOrDefault<string?>(
                        "SELECT client_secret FROM oauth_client WHERE provider = @Provider",
                        new { Provider = key },
                        transaction.Transaction);
                    transaction.Connection.Execute(
                        """
                        INSERT INTO oauth_client (provider, client_id, client_secret, tenant, imported_at)
                        VALUES (@Provider, @ClientId, @ClientSecret, @Tenant, @ImportedAt)
                        ON CONFLICT (provider) DO UPDATE SET
                            client_id = excluded.client_id,
                            client_secret = excluded.client_secret,
                            tenant = excluded.tenant,
                            imported_at = excluded.imported_at
                        """,
                        new
                        {
                            Provider = key,
                            registration.ClientId,
                            ClientSecret = registration.ClientSecret?.Value,
                            registration.Tenant,
                            ImportedAt = importedAt,
                        },
                        transaction.Transaction);
                    return previous;
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (registration.ClientSecret is { } created)
            {
                TryDelete(created);
            }

            throw;
        }

        ClientImported(_logger, registration.Provider);
        if (previousSecret is not null && SecretId.TryParse(previousSecret, out SecretId previous) && previous != registration.ClientSecret)
        {
            TryDelete(previous);
        }
    }

    /// <summary>刪除不再被參照的密鑰；失敗只記錄，留給啟動後的機密清理。</summary>
    private void TryDelete(SecretId secret)
    {
        try
        {
            _secrets.Delete(secret);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SecretNotDeleted(_logger, secret.LogPrefix, exception.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Provider} OAuth client imported")]
    private static partial void ClientImported(ILogger logger, OAuthProvider provider);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Provider} OAuth client import rejected: {Problem}")]
    private static partial void ImportRejected(ILogger logger, OAuthProvider provider, OAuthClientImportProblem problem);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Provider} OAuth client copied for an account with client secret {SecretPrefix}")]
    private static partial void ClientCopied(ILogger logger, OAuthProvider provider, string secretPrefix);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unreferenced client secret {SecretPrefix} could not be deleted ({ExceptionType}); the secret cleanup removes it later")]
    private static partial void SecretNotDeleted(ILogger logger, string secretPrefix, string exceptionType);
}
