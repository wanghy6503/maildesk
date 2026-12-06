using Dapper;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Access;

/// <summary>
/// 信箱存取政策：兩種用戶端的授權保存在設定的 <see cref="SectionName"/> 區段，檢查讀取郵件資料庫目前的內容
/// （規則見 <see cref="MailboxAccessRules"/>）。每次檢查都重新讀取授權與資料，所以授權改變或郵件搬移之後立即生效。
/// </summary>
/// <remarks>
/// <para>
/// 設定檔中缺少的用戶端、無法辨識的等級，或帳號與排除清單有任何不正確的值時，那種用戶端的授權一律視為
/// <see cref="MailboxGrant.None"/>（不開放任何帳號），並記錄警告：無法確定的授權不放寬。
/// </para>
/// <para>可以從任何執行緒呼叫；<see cref="SetGrant"/> 以鎖保護「讀取整個區段、替換一種用戶端、寫回」的過程。</para>
/// </remarks>
public sealed partial class MailboxAccessPolicy : IMailboxAccessPolicy, IMailboxGrantDefaults
{
    /// <summary>設定檔中的區段名稱。</summary>
    public const string SectionName = "aiAccess";

    private readonly ISettingsStore _settings;
    private readonly IStorageReader _reader;
    private readonly ILogger<MailboxAccessPolicy> _logger;
    private readonly Lock _writeGate = new();

    /// <param name="settings">授權的保存位置。</param>
    /// <param name="reader">郵件資料庫的讀取。</param>
    /// <param name="logger">日誌；只記錄用戶端的種類與原因，不記錄帳號或資料夾。</param>
    public MailboxAccessPolicy(ISettingsStore settings, IStorageReader reader, ILogger<MailboxAccessPolicy> logger)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(logger);
        _settings = settings;
        _reader = reader;
        _logger = logger;
    }

    /// <inheritdoc/>
    public MailboxGrant GetGrant(AiClientKind client)
    {
        MailboxAccessSettings section = _settings.Read(SectionName, MailboxAccessSettings.Empty);
        ClientGrantSettings? stored = client switch
        {
            AiClientKind.Assistant => section.Assistant,
            AiClientKind.Mcp => section.Mcp,
            _ => null,
        };

        if (stored is null)
        {
            return MailboxGrant.None;
        }

        if (stored.ToGrant() is { } grant)
        {
            return grant;
        }

        GrantUnreadable(_logger, client);
        return MailboxGrant.None;
    }

    /// <inheritdoc/>
    /// <exception cref="ArgumentException">
    /// 等級不是定義的值、帳號或排除清單是 <see langword="null"/>、同一個帳號出現兩次，或識別碼不是正數；沒有保存。
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="client"/> 不是定義的值。</exception>
    public void SetGrant(AiClientKind client, MailboxGrant grant)
    {
        ArgumentNullException.ThrowIfNull(grant);
        if (!Enum.IsDefined(client))
        {
            throw new ArgumentOutOfRangeException(nameof(client), client, null);
        }

        ClientGrantSettings stored = ClientGrantSettings.From(grant);
        lock (_writeGate)
        {
            MailboxAccessSettings section = _settings.Read(SectionName, MailboxAccessSettings.Empty);
            section = client == AiClientKind.Assistant ? section with { Assistant = stored } : section with { Mcp = stored };
            _settings.Write(SectionName, section);
        }
    }

    /// <inheritdoc/>
    public async ValueTask<MailboxAccessResult> CheckThreadsAsync(
        AiClientKind client,
        MailboxAccessLevel required,
        IReadOnlyList<ThreadId> threads,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(threads);
        MailboxGrant grant = GetGrant(client);
        if (threads.Count == 0 || grant.Level < required || grant.Accounts.Count == 0)
        {
            return MailboxAccessResult.Denied;
        }

        long[] ids = [.. threads.Select(t => t.Value)];
        bool allowed = await _reader.ReadAsync(
            (connection, transaction) => MailboxAccessRules.AllThreadsAllowed(connection, transaction, grant, ids),
            cancellationToken).ConfigureAwait(false);
        return allowed ? MailboxAccessResult.Allowed : MailboxAccessResult.Denied;
    }

    /// <inheritdoc/>
    public async ValueTask<MailboxAccessResult> CheckAccountAsync(
        AiClientKind client,
        MailboxAccessLevel required,
        AccountId account,
        CancellationToken cancellationToken)
    {
        MailboxGrant grant = GetGrant(client);
        if (grant.Level < required || grant.Accounts.Count == 0)
        {
            return MailboxAccessResult.Denied;
        }

        bool allowed = await _reader.ReadAsync(
            (connection, transaction) => MailboxAccessRules.AccountAllowed(connection, transaction, grant, account),
            cancellationToken).ConfigureAwait(false);
        return allowed ? MailboxAccessResult.Allowed : MailboxAccessResult.Denied;
    }

    /// <inheritdoc/>
    public async ValueTask<AccountGrant> CreateAccountGrantAsync(AccountId account, CancellationToken cancellationToken)
    {
        List<FolderId> excluded = await _reader.ReadAsync(
            (connection, transaction) => connection.Query<long>(
                $"SELECT id FROM folder WHERE account_id = @account AND role IN ('{MailSql.JunkRole}', '{MailSql.TrashRole}') ORDER BY id",
                new { account = account.Value },
                transaction).Select(id => new FolderId(id)).ToList(),
            cancellationToken).ConfigureAwait(false);
        return new AccountGrant(account, excluded);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The stored mailbox access grant for {Client} is not valid; no account is open to that client")]
    private static partial void GrantUnreadable(ILogger logger, AiClientKind client);
}
