using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Rules;

/// <summary>
/// 規則的資料列與模型之間的對應：條件與動作的 JSON、比對方式與停用原因的名稱，以及讀取一個帳號的規則清單。
/// 寫入交易與唯讀交易都以同一份 SQL 讀取。
/// </summary>
/// <remarks>列舉以小駝峰的名稱保存，列舉值的順序改變不影響已保存的資料。</remarks>
internal static class RuleRows
{
    public const string Columns =
        "id AS Id, account_id AS AccountId, sort_order AS SortOrder, name AS Name, enabled AS Enabled, match_mode AS MatchMode,"
        + " conditions AS Conditions, actions AS Actions, stop_processing AS StopProcessing, disabled_reason AS DisabledReason,"
        + " created_at AS CreatedAt, modified_at AS ModifiedAt";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    /// <summary>帳號的規則版本與依順序排列的規則；帳號不存在時是空的清單、版本 0。</summary>
    public static RuleSet ReadSet(SqliteConnection connection, SqliteTransaction transaction, AccountId account)
    {
        long version = connection.ExecuteScalar<long?>(
            "SELECT rules_version FROM account WHERE id = @account", new { account = account.Value }, transaction) ?? 0;
        List<MailRule> rules = connection.Query<Row>(
                $"SELECT {Columns} FROM mail_rule WHERE account_id = @account ORDER BY sort_order, id",
                new { account = account.Value },
                transaction)
            .Select(ToRule)
            .ToList();
        return new RuleSet(account, version, rules);
    }

    /// <summary>一條規則；不存在時為 <see langword="null"/>。</summary>
    public static MailRule? ReadRule(SqliteConnection connection, SqliteTransaction transaction, RuleId rule) =>
        connection.Query<Row>($"SELECT {Columns} FROM mail_rule WHERE id = @id", new { id = rule.Value }, transaction)
            .Select(ToRule)
            .SingleOrDefault();

    public static string Conditions(IEnumerable<RuleCondition> conditions) =>
        JsonSerializer.Serialize(conditions.Select(c => new ConditionData(c.Field, c.Comparison, c.Value)), Options);

    public static string Actions(IEnumerable<RuleAction> actions) =>
        JsonSerializer.Serialize(actions.Select(a => new ActionData(a.Kind, a.Folder?.Value)), Options);

    public static string MatchMode(RuleMatchMode mode) => mode == RuleMatchMode.Any ? "any" : "all";

    public static string Reason(RuleDisabledReason reason) => reason switch
    {
        RuleDisabledReason.RegexTimeout => "regexTimeout",
        RuleDisabledReason.RegexInvalid => "regexInvalid",
        RuleDisabledReason.DestinationMissing => "destinationMissing",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, null),
    };

    private static RuleDisabledReason? ReasonOf(string? name) => name switch
    {
        null => null,
        "regexTimeout" => RuleDisabledReason.RegexTimeout,
        "regexInvalid" => RuleDisabledReason.RegexInvalid,
        "destinationMissing" => RuleDisabledReason.DestinationMissing,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    private static MailRule ToRule(Row row) => new(
        new RuleId(row.Id),
        new AccountId(row.AccountId),
        (int)row.SortOrder,
        new RuleDefinition
        {
            Name = row.Name,
            Enabled = row.Enabled != 0,
            MatchMode = row.MatchMode == "any" ? RuleMatchMode.Any : RuleMatchMode.All,
            Conditions = [.. JsonSerializer.Deserialize<ConditionData[]>(row.Conditions, Options)!.Select(c => new RuleCondition(c.Field, c.Comparison, c.Value))],
            Actions = [.. JsonSerializer.Deserialize<ActionData[]>(row.Actions, Options)!.Select(a => new RuleAction(a.Kind, a.Folder is { } f ? new FolderId(f) : null))],
            StopProcessing = row.StopProcessing != 0,
        },
        ReasonOf(row.DisabledReason),
        DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedAt),
        DateTimeOffset.FromUnixTimeMilliseconds(row.ModifiedAt));

    private sealed record ConditionData(RuleField Field, RuleComparison Comparison, string Value);

    private sealed record ActionData(RuleActionKind Kind, long? Folder);

    private sealed record Row(
        long Id,
        long AccountId,
        long SortOrder,
        string Name,
        long Enabled,
        string MatchMode,
        string Conditions,
        string Actions,
        long StopProcessing,
        string? DisabledReason,
        long CreatedAt,
        long ModifiedAt);
}
