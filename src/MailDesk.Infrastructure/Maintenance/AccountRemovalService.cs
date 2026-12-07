using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Maintenance;
using MailDesk.Infrastructure.Backup;
using MailDesk.Infrastructure.Reminders;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Snooze;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Maintenance;

/// <summary>
/// <see cref="IAccountRemoval"/> 的實作：影響的數量讀自郵件資料庫與 AI 的設定，移除經由帳號的用例，
/// 之後刪除這個帳號留下的本機排程並清理設定檔中已不存在的帳號的設定。
/// </summary>
/// <remarks>
/// 本機排程以種類與擁有者的識別碼記錄，沒有外鍵。寄送與提醒的排程由資料庫的觸發程序隨擁有者刪除，稍後處理的排程沒有：
/// 帳號被刪除之後它會留下來，到期時處理常式找不到擁有者而不做任何事，但仍被算進「等待中或已錯過的排程」。
/// 所以移除之前記下這個帳號的所有排程，帳號刪除之後再刪除其中還留著的。
/// </remarks>
public sealed partial class AccountRemovalService : IAccountRemoval
{
    /// <summary>這個帳號的等待中或已錯過的本機排程：寄送、稍後處理與提醒各自以擁有者所屬的帳號判斷。</summary>
    private static readonly string AccountSchedules =
        $"""
        FROM schedule s
        WHERE s.state IN ('pending', 'missed') AND (
            (s.kind = '{SendScheduleHandler.ScheduleKind}' AND s.owner_id IN (SELECT id FROM submission WHERE account_id = @Account))
            OR (s.kind = '{SnoozeRows.ScheduleKind}' AND s.owner_id IN (SELECT thread_id FROM snooze WHERE account_id = @Account))
            OR (s.kind = '{ReminderRows.ScheduleKind}' AND s.owner_id IN (SELECT id FROM reminder WHERE account_id = @Account)))
        """;

    private readonly IAccountUseCases _accounts;
    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly AccountSettingsCleanup _settingsCleanup;
    private readonly ISmartTriageSettings? _triage;
    private readonly IMailboxAccessPolicy? _access;
    private readonly ILocalArchiveMessageCounter? _localArchive;
    private readonly ILogger<AccountRemovalService> _logger;

    /// <param name="accounts">帳號的用例：實際的移除。</param>
    /// <param name="reader">影響的數量與帳號的排程。</param>
    /// <param name="writer">刪除帳號留下的排程。</param>
    /// <param name="settingsCleanup">移除之後清理設定檔。</param>
    /// <param name="triage">智慧整理的設定；沒有時視為沒有啟用。</param>
    /// <param name="access">信箱存取的授權；沒有時視為沒有授權。</param>
    /// <param name="localArchive">本機封存的郵件數；沒有時是 0。</param>
    /// <param name="logger">日誌；只記錄帳號識別碼、數量與失敗的種類。</param>
    public AccountRemovalService(
        IAccountUseCases accounts,
        IStorageReader reader,
        IStorageWriter writer,
        AccountSettingsCleanup settingsCleanup,
        ISmartTriageSettings? triage,
        IMailboxAccessPolicy? access,
        ILocalArchiveMessageCounter? localArchive,
        ILogger<AccountRemovalService> logger)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(settingsCleanup);
        ArgumentNullException.ThrowIfNull(logger);
        _accounts = accounts;
        _reader = reader;
        _writer = writer;
        _settingsCleanup = settingsCleanup;
        _triage = triage;
        _access = access;
        _localArchive = localArchive;
        _logger = logger;
    }

    public async Task<AccountRemovalImpact?> GetImpactAsync(AccountId account, CancellationToken cancellationToken)
    {
        AccountRemovalImpact? impact = await _reader.ReadAsync((connection, transaction) => ReadImpact(connection, transaction, account), cancellationToken).ConfigureAwait(false);
        if (impact is null)
        {
            return null;
        }

        return impact with
        {
            SmartTriageEnabled = _triage?.ForAccount(account).Enabled == true,
            AssistantAccess = Grants(AiClientKind.Assistant, account),
            McpAccess = Grants(AiClientKind.Mcp, account),
        };
    }

    public async Task<AccountRemovalResult> RemoveAsync(AccountId account)
    {
        List<long> schedules = await _reader.ReadAsync(
            (connection, transaction) => connection.Query<long>("SELECT s.id " + AccountSchedules, new { Account = account.Value }, transaction).AsList(),
            CancellationToken.None).ConfigureAwait(false);

        AccountRemovalResult result = await _accounts.RemoveAccountAsync(account).ConfigureAwait(false);
        if (!result.Removed)
        {
            return result;
        }

        // 帳號已經刪除：之後的步驟失敗只記錄，結果仍是已移除
        int deletedSchedules = 0;
        try
        {
            deletedSchedules = await _writer.ExecuteAsync(
                WritePriority.Interactive,
                ChangeOrigin.LocalAction,
                transaction => transaction.Connection.Execute(
                    "DELETE FROM schedule WHERE id IN (SELECT value FROM json_each(@Ids)) AND state IN ('pending', 'missed')",
                    new { Ids = MailSql.JsonArray(schedules) },
                    transaction.Transaction),
                CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // 留下的排程到期時找不到擁有者，不做任何事；不影響移除的結果
        catch (Exception exception)
        {
            SchedulesNotDeleted(_logger, account.Value, exception.GetType().Name);
        }

        try
        {
            await _settingsCleanup.CleanUpAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            SettingsNotCleaned(_logger, account.Value, exception.GetType().Name);
        }
#pragma warning restore CA1031

        AccountRemoved(_logger, account.Value, deletedSchedules);
        return result;
    }

    private AccountRemovalImpact? ReadImpact(SqliteConnection connection, SqliteTransaction transaction, AccountId account)
    {
        var parameters = new { Account = account.Value };
        AccountRow? found = connection.QuerySingleOrDefault<AccountRow>(
            "SELECT display_name AS Name, address AS Address, kind AS Kind FROM account WHERE id = @Account",
            parameters,
            transaction);
        if (found is null)
        {
            return null;
        }

        int Count(string sql) => connection.ExecuteScalar<int>(sql, parameters, transaction);

        bool isLocalArchive = found.Kind == MailStore.LocalArchiveKind;
        return new AccountRemovalImpact(
            account,
            found.Name,
            found.Address,
            isLocalArchive,
            Drafts: Count("SELECT count(*) FROM draft WHERE account_id = @Account AND state = 'editing'"),
            Outbox: Count("SELECT count(*) FROM submission WHERE account_id = @Account"),
            ScheduledOutbox: Count($"SELECT count(*) FROM submission WHERE account_id = @Account AND state = '{SubmissionSql.Scheduled}'"),
            LocalSchedules: Count("SELECT count(*) " + AccountSchedules),
            Rules: Count("SELECT count(*) FROM mail_rule WHERE account_id = @Account"),
            SmartTriageEnabled: false,
            AssistantAccess: false,
            McpAccess: false,
            // 每個設定檔最多一個本機封存帳號，所以本機封存的郵件數就是這個帳號的郵件數
            LocalArchiveMessages: isLocalArchive ? _localArchive?.Count(connection, transaction) ?? 0 : 0);
    }

    private bool Grants(AiClientKind client, AccountId account) =>
        _access?.GetGrant(client).Accounts.Any(grant => grant.Account == account) == true;

    private sealed record AccountRow(string Name, string Address, string Kind);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId} removed with {Schedules} local schedule(s)")]
    private static partial void AccountRemoved(ILogger logger, long accountId, int schedules);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The local schedules of removed account {AccountId} could not be deleted ({ErrorKind}); they do nothing when due")]
    private static partial void SchedulesNotDeleted(ILogger logger, long accountId, string errorKind);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The settings of removed account {AccountId} could not be cleaned up ({ErrorKind}); the cleanup after the next start retries")]
    private static partial void SettingsNotCleaned(ILogger logger, long accountId, string errorKind);
}
