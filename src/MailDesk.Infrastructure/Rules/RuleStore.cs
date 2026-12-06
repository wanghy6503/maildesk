using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Rules;

/// <summary>
/// 規則的儲存：讀取走唯讀連線；新增、修改、刪除與排序各是一個互動優先級的寫入交易，與規則版本加一在同一個交易中。
/// 執行時的自動停用也經由這裡（在規則執行的交易中），事件在提交之後引發。
/// </summary>
/// <remarks>
/// 規則的改變不動到郵件，所以這些交易不發布變更集；介面以 <see cref="Changed"/> 得知。
/// </remarks>
public sealed class RuleStore : IMailRules
{
    private readonly IStorageWriter _writer;
    private readonly IStorageReader _reader;
    private readonly TimeProvider _time;

    /// <param name="writer">寫入者。</param>
    /// <param name="reader">唯讀的讀取。</param>
    /// <param name="timeProvider">建立與修改時間的來源。</param>
    public RuleStore(IStorageWriter writer, IStorageReader reader, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _writer = writer;
        _reader = reader;
        _time = timeProvider;
    }

    /// <inheritdoc />
    public event EventHandler<RulesChangedEventArgs>? Changed;

    /// <inheritdoc />
    public event EventHandler<RuleDisabledEventArgs>? RuleDisabled;

    /// <inheritdoc />
    public Task<RuleSet> GetRulesAsync(AccountId account, CancellationToken cancellationToken) =>
        _reader.ReadAsync((connection, transaction) => RuleRows.ReadSet(connection, transaction, account), cancellationToken);

    /// <inheritdoc />
    public async Task<MailRule> CreateAsync(AccountId account, RuleDefinition definition, CancellationToken cancellationToken)
    {
        RuleValidator.ThrowIfInvalid(definition);
        MailRule rule = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                bool usesLabels = UsesLabels(transaction, account) ?? throw new KeyNotFoundException($"Account {account.Value} does not exist.");
                ThrowIfDestinationsInvalid(transaction.Connection, transaction.Transaction, account, usesLabels, definition.Actions);
                long now = Now();
                long id = transaction.Int64(
                    """
                    INSERT INTO mail_rule (account_id, sort_order, name, enabled, match_mode, conditions, actions, stop_processing,
                                           disabled_reason, created_at, modified_at)
                    VALUES (@account, (SELECT count(*) FROM mail_rule WHERE account_id = @account), @name, @enabled, @mode, @conditions, @actions,
                            @stop, NULL, @now, @now)
                    RETURNING id
                    """,
                    ("@account", account.Value),
                    ("@name", definition.Name.Trim()),
                    ("@enabled", definition.Enabled ? 1L : 0L),
                    ("@mode", RuleRows.MatchMode(definition.MatchMode)),
                    ("@conditions", RuleRows.Conditions(definition.Conditions)),
                    ("@actions", RuleRows.Actions(definition.Actions)),
                    ("@stop", definition.StopProcessing ? 1L : 0L),
                    ("@now", now));
                BumpVersion(transaction, account);
                return RuleRows.ReadRule(transaction.Connection, transaction.Transaction, new RuleId(id))!;
            },
            cancellationToken).ConfigureAwait(false);
        Changed?.Invoke(this, new RulesChangedEventArgs(account));
        return rule;
    }

    /// <inheritdoc />
    public async Task<MailRule> UpdateAsync(RuleId rule, RuleDefinition definition, CancellationToken cancellationToken)
    {
        RuleValidator.ThrowIfInvalid(definition);
        MailRule updated = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                MailRule existing = RuleRows.ReadRule(transaction.Connection, transaction.Transaction, rule)
                    ?? throw new KeyNotFoundException($"Rule {rule.Value} does not exist.");
                bool usesLabels = UsesLabels(transaction, existing.Account)!.Value;
                ThrowIfDestinationsInvalid(transaction.Connection, transaction.Transaction, existing.Account, usesLabels, definition.Actions);

                // 改為啟用時清除自動停用的原因；仍是停用時保留，介面才能說明它為什麼停用
                transaction.Execute(
                    """
                    UPDATE mail_rule SET name = @name, enabled = @enabled, match_mode = @mode, conditions = @conditions, actions = @actions,
                                         stop_processing = @stop, disabled_reason = CASE WHEN @enabled = 1 THEN NULL ELSE disabled_reason END,
                                         modified_at = @now
                    WHERE id = @id
                    """,
                    ("@name", definition.Name.Trim()),
                    ("@enabled", definition.Enabled ? 1L : 0L),
                    ("@mode", RuleRows.MatchMode(definition.MatchMode)),
                    ("@conditions", RuleRows.Conditions(definition.Conditions)),
                    ("@actions", RuleRows.Actions(definition.Actions)),
                    ("@stop", definition.StopProcessing ? 1L : 0L),
                    ("@now", Now()),
                    ("@id", rule.Value));
                BumpVersion(transaction, existing.Account);
                return RuleRows.ReadRule(transaction.Connection, transaction.Transaction, rule)!;
            },
            cancellationToken).ConfigureAwait(false);
        Changed?.Invoke(this, new RulesChangedEventArgs(updated.Account));
        return updated;
    }

    /// <inheritdoc />
    public async Task DeleteAsync(RuleId rule, CancellationToken cancellationToken)
    {
        AccountId? account = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                long? owner = transaction.Int64OrNull("DELETE FROM mail_rule WHERE id = @id RETURNING account_id", ("@id", rule.Value));
                if (owner is not { } value)
                {
                    return (AccountId?)null;
                }

                var account = new AccountId(value);
                Renumber(transaction, account, [.. transaction.Query(
                    "SELECT id FROM mail_rule WHERE account_id = @account ORDER BY sort_order, id",
                    r => new RuleId(r.GetInt64(0)),
                    ("@account", value))]);
                BumpVersion(transaction, account);
                return account;
            },
            cancellationToken).ConfigureAwait(false);
        if (account is { } changed)
        {
            Changed?.Invoke(this, new RulesChangedEventArgs(changed));
        }
    }

    /// <inheritdoc />
    public async Task ReorderAsync(AccountId account, IReadOnlyList<RuleId> order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                HashSet<RuleId> existing = [.. transaction.Query(
                    "SELECT id FROM mail_rule WHERE account_id = @account", r => new RuleId(r.GetInt64(0)), ("@account", account.Value))];
                if (order.Count != existing.Count || !existing.SetEquals(order))
                {
                    throw new ArgumentException("The order must name every rule of the account exactly once.", nameof(order));
                }

                Renumber(transaction, account, order);
                BumpVersion(transaction, account);
            },
            cancellationToken).ConfigureAwait(false);
        Changed?.Invoke(this, new RulesChangedEventArgs(account));
    }

    /// <summary>
    /// 在呼叫端的交易中停用一條啟用中的規則並記下原因，規則版本加一。規則已經停用或不存在時不做任何事。
    /// 提交之後要以 <see cref="NotifyDisabled"/> 引發事件。
    /// </summary>
    /// <returns>規則被這次停用：它的帳號與名稱；否則為 <see langword="null"/>。</returns>
    internal RuleDisabledEventArgs? Disable(IWriteTransaction transaction, RuleId rule, RuleDisabledReason reason)
    {
        List<(long Account, string Name)> rows = transaction.Query(
            """
            UPDATE mail_rule SET enabled = 0, disabled_reason = @reason, modified_at = @now
            WHERE id = @id AND enabled = 1
            RETURNING account_id, name
            """,
            r => (r.GetInt64(0), r.GetString(1)),
            ("@reason", RuleRows.Reason(reason)),
            ("@now", Now()),
            ("@id", rule.Value));
        if (rows.Count == 0)
        {
            return null;
        }

        var account = new AccountId(rows[0].Account);
        BumpVersion(transaction, account);
        return new RuleDisabledEventArgs(account, rule, rows[0].Name, reason);
    }

    /// <summary>提交了自動停用之後引發 <see cref="RuleDisabled"/> 與每個帳號一次的 <see cref="Changed"/>。</summary>
    internal void NotifyDisabled(IReadOnlyCollection<RuleDisabledEventArgs> disabled)
    {
        foreach (RuleDisabledEventArgs args in disabled)
        {
            RuleDisabled?.Invoke(this, args);
        }

        foreach (AccountId account in disabled.Select(args => args.Account).Distinct())
        {
            Changed?.Invoke(this, new RulesChangedEventArgs(account));
        }
    }

    /// <summary>
    /// 動作的目的地的問題：使用標籤的帳號不能搬移到資料夾、使用資料夾的帳號不能加上標籤；
    /// 目的地必須是這個帳號中同種類（資料夾或標籤）的集合，而且不是寄件備份或草稿。沒有問題時為 <see langword="null"/>。
    /// </summary>
    internal static RuleValidationError? DestinationProblem(
        SqliteConnection connection,
        SqliteTransaction transaction,
        AccountId account,
        bool usesLabels,
        RuleAction action)
    {
        if (action.Kind is not (RuleActionKind.MoveToFolder or RuleActionKind.AddLabel))
        {
            return null;
        }

        bool wantsLabel = action.Kind == RuleActionKind.AddLabel;
        if (wantsLabel != usesLabels)
        {
            return RuleValidationError.ActionNotSupported;
        }

        bool exists = action.Folder is { } folder && connection.ExecuteScalar<long>(
            """
            SELECT count(*) FROM folder
            WHERE id = @folder AND account_id = @account AND kind = @kind AND role NOT IN ('sent', 'drafts')
            """,
            new { folder = folder.Value, account = account.Value, kind = wantsLabel ? MailSql.LabelKind : MailSql.FolderKind },
            transaction) > 0;
        return exists ? null : RuleValidationError.DestinationMissing;
    }

    private static void ThrowIfDestinationsInvalid(
        SqliteConnection connection,
        SqliteTransaction transaction,
        AccountId account,
        bool usesLabels,
        IReadOnlyList<RuleAction> actions)
    {
        var problems = new List<RuleValidationProblem>();
        for (int index = 0; index < actions.Count; index++)
        {
            if (DestinationProblem(connection, transaction, account, usesLabels, actions[index]) is RuleValidationError error)
            {
                problems.Add(new RuleValidationProblem(error, Action: index));
            }
        }

        if (problems.Count > 0)
        {
            throw new RuleValidationException(problems);
        }
    }

    private static bool? UsesLabels(IWriteTransaction transaction, AccountId account) =>
        transaction.Int64OrNull("SELECT uses_labels FROM account WHERE id = @id", ("@id", account.Value)) is { } value ? value != 0 : null;

    private static void BumpVersion(IWriteTransaction transaction, AccountId account) =>
        transaction.Execute("UPDATE account SET rules_version = rules_version + 1 WHERE id = @id", ("@id", account.Value));

    private static void Renumber(IWriteTransaction transaction, AccountId account, IReadOnlyList<RuleId> order)
    {
        for (int index = 0; index < order.Count; index++)
        {
            transaction.Execute(
                "UPDATE mail_rule SET sort_order = @order WHERE id = @id AND account_id = @account",
                ("@order", (long)index),
                ("@id", order[index].Value),
                ("@account", account.Value));
        }
    }

    private long Now() => _time.GetUtcNow().ToUnixTimeMilliseconds();
}
